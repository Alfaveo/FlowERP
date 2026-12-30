namespace FlowERP;

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

public static class V1SubscriptionHandler
{
    public sealed class SubscriptionUpsert
    {
        public string ExternalId { get; set; }
        public SubscriptionCustomer Customer { get; set; }
        public SubscriptionPlan Plan { get; set; }
        public decimal? UnitPrice { get; set; }
        public string Currency { get; set; }
        public string Interval { get; set; }
        public string Status { get; set; }
        public DateTime? ValidFrom { get; set; }
        public DateTime? NextBilling { get; set; }
        public DateTime? ValidTo { get; set; }
        public string Payment { get; set; }
    }

    public sealed class SubscriptionCustomer
    {
        public string IdentificationNumber { get; set; }
        public string VatIdentificationNumber { get; set; }
        public string Name { get; set; }
        public string Email { get; set; }
        public string Street { get; set; }
        public string City { get; set; }
        public string PostalCode { get; set; }
        public string Country { get; set; }
    }

    public sealed class SubscriptionPlan
    {
        public string Code { get; set; }
        public string Name { get; set; }
    }

    public sealed class SubscriptionUpsertResult
    {
        public Guid SubscriptionId { get; set; }
        public string SaleNumber { get; set; }
        public bool Created { get; set; }
    }

    public const string DefaultServiceCode = "FAKTAPP";

    public static SubscriptionUpsertResult UpsertHandler(AppDatabase db, IBusinessContext<UserProfile> ctx, string requestBody)
    {
        var request = V1RequestMapper.ReadRequestBody<SubscriptionUpsert>(requestBody);
        var problems = new List<string>();

        var externalId = (request.ExternalId ?? "").Trim();
        if (externalId.Length == 0)
            problems.Add("externalId is missing");
        var frequency = (request.Interval ?? "").Trim().ToLowerInvariant() switch { "month" => BillingFrequency.MONTHLY, "year" => BillingFrequency.YEARLY, _ => null };
        if (frequency == null)
            problems.Add($"interval '{request.Interval}' is neither month nor year");
        var payment = (request.Payment ?? "").Trim().ToLowerInvariant() switch { "card" => SubscriptionPayment.CARD, "transfer" => SubscriptionPayment.TRANSFER, _ => null };
        if (payment == null)
            problems.Add($"payment '{request.Payment}' is neither Card nor Transfer");
        if (request.UnitPrice is not decimal unitPrice || unitPrice < 0m)
            problems.Add("unitPrice is missing or negative");
        if (string.IsNullOrWhiteSpace(request.Plan?.Name))
            problems.Add("plan.name is missing");
        if (request.ValidFrom.HasValue && request.ValidTo.HasValue && request.ValidTo.Value.Date < request.ValidFrom.Value.Date)
            problems.Add($"validTo {request.ValidTo:yyyy-MM-dd} is before validFrom {request.ValidFrom:yyyy-MM-dd}");
        var currency = V1EntityResolver.ResolveCurrency(db, request.Currency);
        if (currency == null && !string.IsNullOrWhiteSpace(request.Currency))
            problems.Add($"unknown currency '{request.Currency}'");
        var service = FindService(db, request.Plan?.Code) ?? FindService(db, DefaultServiceCode);
        if (service == null)
            problems.Add($"no service of type SUBSCRIPTION with the code '{request.Plan?.Code}' or '{DefaultServiceCode}' - create a subscription service with the code {DefaultServiceCode} (or the plan's code) in FlowERP");

        var subscription = externalId.Length == 0 ? null : Scope.Of(db, db.SalesSubscriptionSet).FirstOrDefault(s => s.ExternalId == externalId);
        Company company = null;
        if (subscription == null)
        {
            company = FindCompany(db, request.Customer, problems);
            if (company == null && string.IsNullOrWhiteSpace(request.Customer?.Name))
                problems.Add("a new customer needs customer.name");
            if (company == null && !string.IsNullOrWhiteSpace(request.Customer?.Country) && V1CustomerHandler.ResolveCountry(request.Customer.Country) == null)
                problems.Add($"unknown country '{request.Customer.Country}' - send an ISO code such as CZ or DE");
        }
        V1RequestMapper.RefuseProblems(problems, "The subscription payload could not be resolved");

        App.Log.Info($"[Api] subscription upsert {externalId}: partner status '{request.Status}', payment {payment.Code}.");
        using var origin = Origins.As(Origin.INTEGRATION, Origins.FaktApp);
        var created = subscription == null;
        if (created)
        {
            var customer = CustomerFor(db, company, request);
            var sale = ProcessUi.CreateCase(db, ctx, customer, request.Plan.Name.Trim(), null, currency);
            subscription = db.SalesSubscriptionSet.Add(new SalesSubscription
            {
                Tenant = sale.Tenant,
                Sale = sale,
                Customer = customer,
                Service = service,
                ExternalId = externalId,
                Description = "",
                InvoiceText = "",
                UnitStringToResolve = "",
                Quantity = 1m,
                DiscountPercent = 0m,
                ValidFrom = (request.ValidFrom ?? Clock.Today).Date,
                TaxType = service.TaxType ?? TaxType.STANDARD_RATE_21,
                UnitOfMeasure = service.UnitOfMeasure ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.Symbol == "ks") ?? db.UnitOfMeasureSet.FirstOrDefault(),
            });
        }

        if (Apply(subscription, request.Plan.Name.Trim(), request.UnitPrice.Value, frequency, payment, request.NextBilling?.Date, request.ValidTo?.Date) || created)
        {
            db.SaveChanges();
            SubscriptionReview.Forget(subscription.Tenant);
        }

        return new SubscriptionUpsertResult
        {
            SubscriptionId = subscription.Id,

            SaleNumber = string.IsNullOrWhiteSpace(subscription.Sale?.RunningNumber) ? null : subscription.Sale.RunningNumber,
            Created = created,
        };
    }

    private static bool Apply(SalesSubscription s, string name, decimal unitPrice, BillingFrequency frequency, SubscriptionPayment payment, DateTime? nextBilling, DateTime? validTo)
    {
        var changed = false;
        if (s.Name != name) { s.Name = name; changed = true; }
        if (s.UnitPrice != unitPrice) { s.UnitPrice = unitPrice; changed = true; }
        if (s.BillingFrequency != frequency) { s.BillingFrequency = frequency; changed = true; }
        if (s.Payment != payment) { s.Payment = payment; changed = true; }
        if (s.NextBilling?.Date != nextBilling) { s.NextBilling = nextBilling; changed = true; }
        var ends = s.ValidTo?.Date != validTo;
        if (ends) { s.ValidTo = validTo; changed = true; }
        if (changed && s.Sale != null)
        {
            s.Sale.DateModified = DateTime.Now;
            if (ends) CaseState.Sync(s.Sale);
        }
        return changed;
    }

    private static Service FindService(AppDatabase db, string code)
    {
        var wanted = (code ?? "").Trim();
        if (wanted.Length == 0)
            return null;
        var services = Scope.Of(db, db.ServiceSet).Where(s => s.Type == ServiceType.SUBSCRIPTION && !s.Archived && (s.CrmId == wanted || s.Code == wanted)).ToList();
        return services.OrderByDescending(s => s.CrmId == wanted).ThenByDescending(s => s.Tenant != null).FirstOrDefault();
    }

    private static Company FindCompany(AppDatabase db, SubscriptionCustomer customer, List<string> problems)
    {
        var icoKeys = V1CustomerHandler.IcoVariants(customer?.IdentificationNumber);
        var name = (customer?.Name ?? "").Trim();
        var matches = icoKeys.Count > 0 ? Scope.Of(db, db.CompanySet).Where(c => icoKeys.Contains(c.IdentificationNumber)).ToList()
            : name.Length > 0 ? Scope.Of(db, db.CompanySet).Where(c => c.Name == name).ToList()
            : new List<Company>();
        if (matches.Count > 1)
            problems.Add($"{matches.Count} companies match {(icoKeys.Count > 0 ? "IČO " + customer.IdentificationNumber : "the name '" + name + "'")}: {string.Join(", ", matches.Select(c => $"'{c.Name}' ({c.Id})"))} - merge them in FlowERP first");
        return matches.Count == 1 ? matches[0] : null;
    }

    private static Customer CustomerFor(AppDatabase db, Company company, SubscriptionUpsert request)
    {
        if (company != null)
        {
            V1CustomerService.EnsureCustomer(db, company, V1EntityResolver.ResolveCurrency(db, request.Currency));
            return company.Customer;
        }

        var c = request.Customer;
        var body = JsonSerializer.Serialize(new
        {
            data = new
            {
                name = c.Name.Trim(),
                identificationNumber = c.IdentificationNumber,
                vatIdentificationNumber = c.VatIdentificationNumber,
                email = c.Email,
                billingStreet = c.Street,
                billingCity = c.City,
                billingPostalCode = c.PostalCode,
            },
            currency = request.Currency,
            country = c.Country,
        });
        var state = V1CustomerHandler.UpsertHandler(db, body);
        var companyId = state.CompanyId;
        return Scope.Of(db, db.CompanySet).First(x => x.Id == companyId).Customer;
    }
}
