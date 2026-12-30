namespace FlowERP;

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using lib = Alfaveo.FlowErp.Client;

public static class V1CustomerHandler
{
    public static lib.Models.Customers.CustomerState UpsertHandler(AppDatabase db, string requestBody)
    {
        var request = V1RequestMapper.ReadRequestBody<lib.Models.Customers.CustomerUpsert>(requestBody);
        App.Log.Debug("Customer upsert deserialized", request);
        var payloadProblems = new List<string>();

        var company = FindCompany(db, request);
        if (company == null && request.Data == null)
        {
            throw new BusinessException("Customer upsert: no such company - send its externalId, id, identificationNumber or exact name, or data to create it.");
        }
        if (company == null && string.IsNullOrWhiteSpace(request.Data?.Name))
        {
            payloadProblems.Add("a new company needs data.name");
        }

        var currency = RequestedCurrency(db, request.Currency, payloadProblems);
        var country = RequestedCountry(request.Country, payloadProblems);
        var language = RequestedLanguage(request.Language, payloadProblems);
        CheckPaymentDueDays(request.PaymentDueDays, payloadProblems);
        var priceList = RequestedPriceList(db, request.ServicePriceListId, payloadProblems);
        var contactRequests = ResolveContacts(db, company, company?.Name ?? request.Data?.Name, request.Contacts, payloadProblems);

        V1RequestMapper.RefuseProblems(payloadProblems, "The customer payload could not be resolved");

        var companyCreated = company == null;
        if (companyCreated)
        {
            company = db.CompanySet.Add(new Company { IsCustomer = true, Tenant = TenantContext.Current(db) });
        }

        PairWithCrmRecord(company, request.ExternalId);

        var writeCompanyData = companyCreated || request.UpdateExisting;
        if (writeCompanyData)
        {

            var sentFields = companyCreated ? null : SentDataFields(requestBody);

            WriteCompanyData(company, request.Data, sentFields, country,
                language ?? (companyCreated ? CompanyLanguage.ForCountry(country ?? company.BillingCountry) : null));
        }

        var created = V1CustomerService.EnsureCustomer(db, company, currency);
        var customer = company.Customer;
        ApplyCurrency(company, customer, currency);
        ApplyPriceList(company, customer, priceList);

        ApplyInvoicingTerms(db, company, customer, currency, writeCompanyData ? request.PaymentDueDays : null);

        var sentContactFields = contactRequests.Any(c => c.Existing != null && c.Request.UpdateExisting) ? SentContactDataFields(requestBody) : null;
        var contactResults = contactRequests.Select(contactRequest => WriteContact(db, company, contactRequest, sentContactFields)).ToList();

        db.SaveChanges();

        CompleteContactResults(contactRequests, contactResults);
        return StateOf(company, companyCreated, customer, created, contactResults);
    }

    private static void ApplyInvoicingTerms(AppDatabase db, Company company, Customer customer, Currency currency, int? paymentDueDays)
    {
        if (currency != null || paymentDueDays.HasValue)
        {
            V1CustomerService.EnsureInvoicingSettings(db, company, currency ?? customer.Currency, paymentDueDays);
        }
    }

    private static lib.Models.Customers.CustomerState StateOf(
        Company company,
        bool companyCreated,
        Customer customer,
        bool created,
        List<lib.Models.Customers.ContactResult> contactResults)
    {
        return new lib.Models.Customers.CustomerState
        {
            CompanyId = company.Id,
            CompanyCreated = companyCreated,
            CustomerId = customer.Id,
            Created = created,
            Currency = customer.Currency?.Code,
            ServicePriceListId = customer.ServicePriceList?.Id,
            Contacts = contactResults,
        };
    }

    private static Currency RequestedCurrency(AppDatabase db, string code, List<string> payloadProblems)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var currency = V1EntityResolver.ResolveCurrency(db, code);
        if (currency == null)
        {
            payloadProblems.Add($"unknown currency '{code}'");
        }
        return currency;
    }

    private static Country RequestedCountry(string text, List<string> payloadProblems)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var country = ResolveCountry(text);
        if (country == null)
        {
            payloadProblems.Add($"unknown country '{text}' - send an ISO code such as CZ or DE");
        }
        return country;
    }

    private static Language RequestedLanguage(string text, List<string> payloadProblems)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var language = Languages.Entry(text);
        if (language == null)
        {
            payloadProblems.Add($"unknown language '{text}' (known: {string.Join(", ", Language.AllEntries.ToList().Select(l => l.Code))})");
        }
        return language;
    }

    private static void CheckPaymentDueDays(int? paymentDueDays, List<string> payloadProblems)
    {
        if (paymentDueDays.HasValue && (paymentDueDays.Value < 0 || paymentDueDays.Value > 365))
        {
            payloadProblems.Add($"paymentDueDays {paymentDueDays} is not between 0 and 365");
        }
    }

    private static CustomerServicePriceList RequestedPriceList(AppDatabase db, Guid? servicePriceListId, List<string> payloadProblems)
    {
        if (!servicePriceListId.HasValue)
        {
            return null;
        }

        var priceListId = servicePriceListId.Value;
        var priceList = V1EntityResolver.PriceListOf(db, priceListId);
        if (priceList == null)
        {
            payloadProblems.Add($"servicePriceListId {priceListId} is not a service price list");
        }
        else if (priceList.IsDefault)
        {
            payloadProblems.Add($"'{priceList.Name}' is the instance default, which prices every customer without a list of its own - attach no one to it");
        }
        return priceList;
    }

    private static void PairWithCrmRecord(Company company, string requestExternalId)
    {
        if (string.IsNullOrWhiteSpace(requestExternalId))
        {
            return;
        }

        var externalId = requestExternalId.Trim();
        if (string.IsNullOrWhiteSpace(company.CrmId))
            company.CrmId = externalId;
        else if (company.CrmId != externalId)
            App.Log.Warning($"Customer upsert {externalId}: '{company.Name}' stays paired with the CRM record {company.CrmId} (the same IČO in two CRM records).");
    }

    private static void WriteCompanyData(Company company, lib.Models.Customers.CompanyData data, HashSet<string> sentFields, Country country, Language language)
    {
        if (data != null)
        {
            CopyCompanyData(data, company, field => sentFields == null || sentFields.Contains(field));
        }

        if (country != null)
        {
            company.BillingCountry = country;
            if (company.ShippingCountry == null || company.ShippingCountry.Code == Country.UNKNOWN.Code)
            {
                company.ShippingCountry = country;
            }
        }

        if (language != null)
        {
            company.Language = language;
        }
    }

    private static void ApplyCurrency(Company company, Customer customer, Currency currency)
    {
        if (currency != null && customer.Currency?.Id != currency.Id)
        {
            App.Log.Info($"Customer '{company.Name}': currency {customer.Currency?.Code} -> {currency.Code}.");
            customer.Currency = currency;
        }
    }

    private static void ApplyPriceList(Company company, Customer customer, CustomerServicePriceList priceList)
    {
        if (priceList == null || customer.ServicePriceList?.Id == priceList.Id)
        {
            return;
        }

        App.Log.Info($"Customer '{company.Name}' moves from price list '{customer.ServicePriceList?.Name ?? "(default)"}' to '{priceList.Name}'.");
        customer.ServicePriceList = priceList;
        if (!priceList.Customers.Any(c => c.Id == customer.Id))
        {
            priceList.Customers.Add(customer);
        }
    }

    private static lib.Models.Customers.ContactResult WriteContact(AppDatabase db, Company company, ContactRequest contactRequest, List<HashSet<string>> sentContactFields)
    {
        var contact = contactRequest.Existing;
        var contactCreated = contact == null;
        if (contactCreated)
        {
            contact = db.ContactSet.Add(new Contact { Company = company, Status = ContactPersonStatus.ACTIVE });
        }

        if (!string.IsNullOrWhiteSpace(contactRequest.Request.ExternalId))
        {
            contact.CrmId = contactRequest.Request.ExternalId.Trim();
        }

        if (contactRequest.Request.Data != null && (contactCreated || contactRequest.Request.UpdateExisting))
        {

            var sent = contactCreated || sentContactFields == null || contactRequest.Index >= sentContactFields.Count ? null : sentContactFields[contactRequest.Index];
            CopyContactData(contactRequest.Request.Data, contact, key => contactCreated || (sent != null && sent.Contains(key)));
        }

        ApplyRolesOrDocuments(contact, contactRequest);
        contactRequest.Saved = contact;
        return new lib.Models.Customers.ContactResult
        {
            ExternalId = contact.CrmId,
            Created = contactCreated,
        };
    }

    private static void ApplyRolesOrDocuments(Contact contact, ContactRequest contactRequest)
    {
        if (contactRequest.Roles != null)
        {

            ContactRoles.Set(contact, contactRequest.Roles);
            return;
        }

        if (contactRequest.Types == null)
        {
            return;
        }

        var current = contact.ReceivesCommunicationFor;
        foreach (var type in current.Where(t => !contactRequest.Types.Any(x => x.Id == t.Id)).ToList())
        {
            current.Remove(type);
        }

        foreach (var type in contactRequest.Types.Where(t => !current.Any(x => x.Id == t.Id)))
        {
            current.Add(type);
        }
    }

    private static void CompleteContactResults(List<ContactRequest> contactRequests, List<lib.Models.Customers.ContactResult> contactResults)
    {
        for (var i = 0; i < contactRequests.Count; i++)
        {
            contactResults[i].Id = contactRequests[i].Saved.Id;
            contactResults[i].ReceivesCommunicationFor = contactRequests[i].Saved.ReceivesCommunicationFor.Select(t => t.Code).OrderBy(c => c).ToList();
        }
    }

    private static Company FindCompany(AppDatabase db, lib.Models.Customers.CustomerUpsert request)
    {
        if (!string.IsNullOrWhiteSpace(request.ExternalId))
        {
            var externalId = request.ExternalId.Trim();
            var byExternalId = Scope.Of(db, db.CompanySet).FirstOrDefault(c => c.CrmId == externalId);
            if (byExternalId != null)
            {
                return byExternalId;
            }
        }

        if (request.Company != null)
            return V1EntityResolver.ResolveCompanyReference(db, request.Company);

        return PairByRegistration(db, request.Data?.IdentificationNumber, request.Data?.VatIdentificationNumber, request.ExternalId);
    }

    public static Company PairByRegistration(AppDatabase db, string ico, string vat, string externalId)
    {
        var candidates = new List<Company>();
        var icoKeys = IcoVariants(ico);
        if (icoKeys.Count > 0)
            candidates = Scope.Of(db, db.CompanySet).Where(c => icoKeys.Contains(c.IdentificationNumber)).ToList();
        var vatKey = (vat ?? "").Replace(" ", "").Trim().ToUpperInvariant();
        if (candidates.Count == 0 && vatKey.Length > 2)
            candidates = Scope.Of(db, db.CompanySet).Where(c => c.VATIdentificationNumber == vatKey).ToList();
        if (candidates.Count == 0)
            return null;

        var company = candidates
            .OrderByDescending(c => string.IsNullOrWhiteSpace(c.CrmId))
            .ThenByDescending(c => c.IsCustomer)
            .ThenBy(c => c.DateCreated)
            .First();
        if (candidates.Count > 1)
            App.Log.Warning($"Customer upsert {externalId}: {candidates.Count} companies with IČO {ico} / VAT {vat} - paired with '{company.Name}' ({company.Id}).");
        App.Log.Info($"Customer upsert {externalId}: paired with the existing company '{company.Name}' ({company.Id}) by {(icoKeys.Count > 0 && icoKeys.Contains(company.IdentificationNumber) ? "IČO " + company.IdentificationNumber : "VAT " + company.VATIdentificationNumber)}.");
        return company;
    }

    public static List<string> IcoVariants(string ico)
    {
        var raw = (ico ?? "").Replace(" ", "").Trim();
        if (raw.Length == 0)
            return new List<string>();
        var variants = new List<string> { raw };
        if (raw.All(char.IsDigit))
        {
            var bare = raw.TrimStart('0');
            if (bare.Length > 0 && !variants.Contains(bare)) variants.Add(bare);
            var padded = bare.PadLeft(8, '0');
            if (!variants.Contains(padded)) variants.Add(padded);
        }
        return variants;
    }

    public static Country ResolveCountry(string text)
    {
        var wanted = (text ?? "").Trim();
        if (wanted.Length == 0)
        {
            return null;
        }

        if (String.Equals(wanted, "UK", StringComparison.OrdinalIgnoreCase))
        {
            wanted = "GB";
        }

        var all = Country.AllEntries.ToList();
        return all.FirstOrDefault(c => String.Equals(c.CountryCode, wanted, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(c => String.Equals(c.Code, wanted, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(c => String.Equals(Countries.EnglishName(c), wanted, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(c => String.Equals(Countries.CzechName(c), wanted, StringComparison.OrdinalIgnoreCase));
    }

    private static HashSet<string> SentDataFields(string requestBody)
    {
        using var document = ParseBody(requestBody);
        return DataKeys(document.RootElement);
    }

    private static List<HashSet<string>> SentContactDataFields(string requestBody)
    {
        using var document = ParseBody(requestBody);
        var contacts = LastProperty(document.RootElement, "contacts");
        return contacts is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Select(DataKeys).ToList() : new List<HashSet<string>>();
    }

    private static JsonDocument ParseBody(string requestBody) =>
        JsonDocument.Parse(requestBody, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

    private static HashSet<string> DataKeys(JsonElement owner)
    {
        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (LastProperty(owner, "data") is { ValueKind: JsonValueKind.Object } data)
        {
            foreach (var field in data.EnumerateObject())
            {
                fields.Add(field.Name);
            }
        }
        return fields;
    }

    private static JsonElement? LastProperty(JsonElement owner, string name)
    {
        if (owner.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        JsonElement? found = null;
        foreach (var property in owner.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                found = property.Value;
            }
        }
        return found;
    }

    private static void CopyCompanyData(lib.Models.Customers.CompanyData data, Company company, Func<string, bool> sends)
    {
        company.Name = data.Name ?? company.Name ?? "";
        if (sends("identificationNumber")) company.IdentificationNumber = data.IdentificationNumber ?? "";
        if (sends("vatIdentificationNumber")) company.VATIdentificationNumber = data.VatIdentificationNumber ?? "";
        if (sends("email")) company.Email = data.Email ?? "";
        if (sends("phone")) company.Phone = data.Phone ?? "";
        if (sends("billingStreet")) company.BillingStreet = data.BillingStreet ?? "";
        if (sends("billingCity")) company.BillingCity = data.BillingCity ?? "";
        if (sends("billingPostalCode")) company.BillingPostalCode = data.BillingPostalCode ?? "";
    }

    private static void CopyContactData(lib.Models.Customers.ContactData data, Contact contact, Func<string, bool> sends)
    {
        contact.Name = data.Name ?? contact.Name ?? "";
        if (sends("title")) contact.Title = data.Title ?? "";
        if (sends("email")) contact.Email = data.Email ?? "";
        if (sends("phone")) contact.Phone = data.Phone ?? "";
    }

    private sealed class ContactRequest
    {
        public lib.Models.Customers.ContactRoles Request;
        public Contact Existing;
        public List<BusinessDocumentType> Types;
        public List<string> Roles;
        public Contact Saved;
        public int Index;
    }

    private static List<ContactRequest> ResolveContacts(
        AppDatabase db,
        Company company,
        string companyName,
        IList<lib.Models.Customers.ContactRoles> requested,
        List<string> payloadProblems)
    {
        var result = new List<ContactRequest>();
        if (requested == null)
        {
            return result;
        }

        var knownCodes = BusinessDocumentType.AllEntries.ToList();
        var entryNumber = 0;

        foreach (var entry in requested)
        {
            entryNumber++;
            if (entry == null)
            {
                payloadProblems.Add($"contacts[{entryNumber}] is null");
                continue;
            }

            var contactRequest = ResolveContact(db, company, companyName, entry, entryNumber, knownCodes, payloadProblems);
            if (contactRequest != null)
            {
                contactRequest.Index = entryNumber - 1;
                result.Add(contactRequest);
            }
        }

        return result;
    }

    private static ContactRequest ResolveContact(
        AppDatabase db,
        Company company,
        string companyName,
        lib.Models.Customers.ContactRoles entry,
        int entryNumber,
        List<BusinessDocumentType> knownCodes,
        List<string> payloadProblems)
    {
        if (!TryFindContact(db, company, entry, payloadProblems, out var contact))
        {
            return null;
        }

        var otherCompany = company == null || contact?.Company?.Id != company.Id;
        if (contact != null && otherCompany)
        {
            payloadProblems.Add(contact.Company == null
                ? $"contact '{contact.Name}' has no company, not '{companyName}'"
                : $"contact '{contact.Name}' belongs to '{contact.Company.Name}', not to '{companyName}'");
            return null;
        }

        if (contact == null && string.IsNullOrWhiteSpace(entry.Data?.Name))
        {
            payloadProblems.Add($"contacts[{entryNumber}] is not in FlowERP and carries no data.name to create it");
            return null;
        }

        var types = RequestedDocumentTypes(entry.ReceivesCommunicationFor, entryNumber, knownCodes, payloadProblems);
        var roles = RequestedRoles(entry.Roles, entryNumber, payloadProblems);
        return new ContactRequest { Request = entry, Existing = contact, Types = types, Roles = roles };
    }

    private static bool TryFindContact(
        AppDatabase db,
        Company company,
        lib.Models.Customers.ContactRoles entry,
        List<string> payloadProblems,
        out Contact contact)
    {
        contact = null;
        if (entry.Id.HasValue)
        {
            var contactId = entry.Id.Value;
            contact = Scope.Contacts(db, db.ContactSet).FirstOrDefault(c => c.Id == contactId);
            if (contact == null)
            {
                payloadProblems.Add($"no such contact {contactId}");
                return false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(entry.ExternalId))
        {
            var externalId = entry.ExternalId.Trim();
            contact = Scope.Contacts(db, db.ContactSet).FirstOrDefault(c => c.CrmId == externalId);
        }

        if (contact == null && !entry.Id.HasValue && company != null && !string.IsNullOrWhiteSpace(entry.Data?.Email))
        {
            contact = FindUnpairedContactByEmail(db, company, entry);
        }
        return true;
    }

    private static Contact FindUnpairedContactByEmail(AppDatabase db, Company company, lib.Models.Customers.ContactRoles entry)
    {
        var email = entry.Data.Email.Trim().ToLower();
        var contact = Scope.Contacts(db, db.ContactSet).FirstOrDefault(c => c.Company == company && c.Email.ToLower() == email && (c.CrmId == null || c.CrmId == ""));
        if (contact != null)
            App.Log.Info($"Customer upsert: contact {entry.ExternalId} paired with '{contact.Name}' of '{company.Name}' by e-mail.");
        return contact;
    }

    private static List<BusinessDocumentType> RequestedDocumentTypes(
        IList<string> codes,
        int entryNumber,
        List<BusinessDocumentType> knownCodes,
        List<string> payloadProblems)
    {
        if (codes == null)
        {
            return null;
        }

        var types = new List<BusinessDocumentType>();
        foreach (var code in codes)
        {
            var wanted = (code ?? "").Trim();
            var type = knownCodes.FirstOrDefault(t => String.Equals(t.Code, wanted, StringComparison.OrdinalIgnoreCase));
            if (type == null)
            {
                payloadProblems.Add($"contacts[{entryNumber}]: unknown document type '{code}' (known: {string.Join(", ", knownCodes.Select(t => t.Code))})");
            }
            else if (!types.Any(t => t.Id == type.Id))
            {
                types.Add(type);
            }
        }
        return types;
    }

    private static List<string> RequestedRoles(IList<string> codes, int entryNumber, List<string> payloadProblems)
    {
        if (codes == null)
        {
            return null;
        }

        var roles = new List<string>();
        foreach (var code in codes)
        {
            if (!ContactRoles.IsKnown(code))
                payloadProblems.Add($"contacts[{entryNumber}]: unknown role '{code}' (known: {string.Join(", ", ContactRoles.All)})");
            else
                roles.Add(code.Trim().ToUpperInvariant());
        }
        return roles;
    }
}

public static class V1CustomerService
{

    public static bool EnsureCustomer(AppDatabase db, Company company, Currency currency = null)
    {
        company.IsCustomer = true;
        if (company.Customer != null)
        {
            return false;
        }

        company.Customer = db.CustomerSet.Add(new Customer
        {
            Company = company,
            Currency = currency ?? Currencies.InstanceDefault(db),
        });
        return true;
    }

    public static void EnsureCustomerOrSupplier(AppDatabase db, Company company)
    {
        var currency = Currencies.InstanceDefault(db);

        if (company.IsSupplier && company.Supplier == null)
        {
            company.Supplier = db.SupplierSet.Add(new Supplier
            {
                Company = company,
                StandardDueDays = 14,
                StandardLeadTimeDays = 14,
                Currency = currency,
            });
        }

        if (company.IsCustomer && company.Customer == null)
        {
            company.Customer = db.CustomerSet.Add(new Customer
            {
                Company = company,
                Currency = currency,
            });
        }
    }

    public static InvoicingSettings EnsureInvoicingSettings(AppDatabase db, Company company, Currency currency, int? paymentDueDays)
    {
        var own = company.Id == Guid.Empty ? null : db.InvoicingSettingsSet.FirstOrDefault(s => s.Company == company && s.Sale == null);
        if (own == null)
        {
            var defaults = InvoicingSettingsQuery.GetDefaultSettings(db, company.Tenant ?? TenantContext.Current(db));
            own = db.InvoicingSettingsSet.Add(new InvoicingSettings
            {
                Company = company,
                IsDefault = false,
                Currency = currency ?? defaults?.Currency ?? Currencies.InstanceDefault(db),
                InvoiceNote = defaults?.InvoiceNote ?? "",
                PayVat = defaults?.PayVat ?? true,
                StandardDeliveryTimeDays = defaults?.StandardDeliveryTimeDays ?? 14,
                StandardLeadTimesDays = defaults?.StandardLeadTimesDays ?? 14,
                StandardRequiredDays = defaults?.StandardRequiredDays ?? 14,
            });
        }

        if (currency != null)
        {
            own.Currency = currency;
        }

        if (paymentDueDays.HasValue)
        {
            own.StandardLeadTimesDays = paymentDueDays.Value;
        }

        return own;
    }
}
