namespace FlowERP;

using System.Collections.Generic;
using System.Linq;
using lib = Alfaveo.FlowErp.Client;

public class V1EntityResolver
{
    public sealed class ResolvedSaleDocumentRequest
    {
        public Sale ExistingSale { get; set; }
        public Customer CustomerForNewSale { get; set; }
        public Currency CurrencyForNewSale { get; set; }
        public List<ResolvedDocumentLine> Lines { get; set; }
    }

    public sealed class ResolvedDocumentLine
    {
        public Item Item { get; set; }
        public Service Service { get; set; }
        public UnitOfMeasure UnitOfMeasure { get; set; }
    }

    public sealed class ResolvedPriceListRequest
    {
        public CustomerServicePriceList ExistingPriceList { get; set; }
        public CustomerServicePriceList OriginPriceList { get; set; }
        public Dictionary<System.Guid, Service> ServicesByServiceId { get; set; }
        public List<Customer> Customers { get; set; }
    }

    public static ResolvedSaleDocumentRequest ResolveOfferRequest(AppDatabase db, lib.Models.SaleDocuments.SaleOffer offerRequest) =>
        ResolveDocumentRequest(db, "offer", offerRequest, offerRequest?.Sale, offerRequest?.Items, offerRequest?.DeliveryApp, offerRequest?.ExternalId,
            line => (line.ItemId, line.ServiceId, line.UnitOfMeasure, line.UnitPrice, line.ExternalId), (line, resolved, n, problems) => { });

    public static ResolvedSaleDocumentRequest ResolveOrderRequest(AppDatabase db, lib.Models.SaleDocuments.SaleOrder orderRequest) =>
        ResolveDocumentRequest(db, "order", orderRequest, orderRequest?.Sale, orderRequest?.Items, orderRequest?.DeliveryApp, orderRequest?.ExternalId,
            line => (line.ItemId, line.ServiceId, line.UnitOfMeasure, line.UnitPrice, line.ExternalId), CheckSubscriptionTerms);

    private static ResolvedSaleDocumentRequest ResolveDocumentRequest<TLine>(AppDatabase db, string what, object request, lib.Models.SaleDocuments.Sale sale, IEnumerable<TLine> lines,
        string deliveryApp, string documentExternalId,
        System.Func<TLine, (System.Guid? ItemId, System.Guid? ServiceId, string Unit, decimal UnitPrice, string ExternalId)> refs,
        System.Action<TLine, ResolvedDocumentLine, int, List<string>> check)
        where TLine : class
    {
        if (request == null)
            throw new BusinessException($"No {what} payload provided.");
        var resolved = ResolveSaleForDocumentRequest(db, sale);
        var customer = resolved.ExistingSale?.Customer ?? resolved.CustomerForNewSale;
        var saleDeliveryApp = deliveryApp ?? resolved.ExistingSale?.DeliveryApp;
        var currency = resolved.ExistingSale?.Currency ?? resolved.CurrencyForNewSale;
        var problems = new List<string>();
        var resolvedLines = new List<ResolvedDocumentLine>();

        var sellsGoods = GoodsSales.Sells(resolved.ExistingSale?.Tenant ?? TenantContext.Current(db), resolved.ExistingSale);
        var lineNumber = 0;
        foreach (var line in lines ?? Enumerable.Empty<TLine>())
        {
            lineNumber++;
            if (line == null)
                throw new BusinessException($"An {what} line was null.");
            var (itemId, serviceId, unit, unitPrice, lineExternalId) = refs(line);
            if (itemId.HasValue && !sellsGoods)
                problems.Add($"line {lineNumber}: {App.Translations.MsgSalesGoodsNeedWarehouse}");
            var resolvedLine = ResolveDocumentLine(db, itemId, serviceId, unit, lineNumber, problems);

            if ((serviceId == null || resolvedLine.Service != null) && (itemId == null || resolvedLine.Item != null))
                CheckCustomerPrices(db, customer, currency, resolvedLine, unitPrice, MakejRates.IsFromMakej(saleDeliveryApp, documentExternalId, lineExternalId), lineNumber, problems);
            check(line, resolvedLine, lineNumber, problems);
            resolvedLines.Add(resolvedLine);
        }
        if (problems.Count > 0)
            throw new BusinessException($"The {what} payload could not be resolved: " + string.Join("; ", problems) + ".");
        resolved.Lines = resolvedLines;
        return resolved;
    }

    public static ResolvedPriceListRequest ResolvePriceListCreateRequest(AppDatabase db, lib.Models.PriceLists.CustomerServicePriceList priceListRequest) =>
        ResolvePriceListRequest(db, priceListRequest, findPriceListToUpdate: false);

    public static ResolvedPriceListRequest ResolvePriceListUpdateRequest(AppDatabase db, lib.Models.PriceLists.CustomerServicePriceList priceListRequest) =>
        ResolvePriceListRequest(db, priceListRequest, findPriceListToUpdate: true);

    public static SalesOffer FindOfferByIdOrNumber(AppDatabase db, lib.Models.SaleDocuments.SaleOffer offerRequest)
    {
        var offers = Scope.Of(db, db.SalesOfferSet);
        var offer = offerRequest?.Id is System.Guid offerId ? offers.FirstOrDefault(o => o.Id == offerId) : null;

        var external = offerRequest?.ExternalId?.Trim();
        if (offer == null && !string.IsNullOrWhiteSpace(external))
            offer = offers.FirstOrDefault(o => o.CrmId == external);
        var number = offerRequest?.Number;
        if (offer == null && !string.IsNullOrWhiteSpace(number))
            offer = offers.FirstOrDefault(o => o.Number == number);
        return offer ?? throw new BusinessException("Offer not found: supply a known Id, ExternalId or Number.");
    }

    public static SalesOrder FindOrderByIdOrNumber(AppDatabase db, lib.Models.SaleDocuments.SaleOrder orderRequest)
    {
        var orders = Scope.Of(db, db.SalesOrderSet);
        var order = orderRequest?.Id is System.Guid orderId ? orders.FirstOrDefault(o => o.Id == orderId) : null;
        var number = orderRequest?.Number;
        if (order == null && !string.IsNullOrWhiteSpace(number))
            order = orders.FirstOrDefault(o => o.Number == number);
        return order ?? throw new BusinessException("Order not found: supply a known Id or Number.");
    }

    public static SalesOrder FindOrderByIdOrExternalId(AppDatabase db, System.Guid? id, string externalId)
    {
        var orders = Scope.Of(db, db.SalesOrderSet);
        var orderId = id ?? System.Guid.Empty;
        var order = orderId != System.Guid.Empty ? orders.FirstOrDefault(o => o.Id == orderId) : null;
        var external = externalId?.Trim();
        if (order == null && !string.IsNullOrWhiteSpace(external))
            order = orders.FirstOrDefault(o => o.CrmId == external);
        return order ?? throw new BusinessException("Order not found - supply a known id or externalId.");
    }

    public static Service ServiceOf(AppDatabase db, System.Guid id)
    {
        var own = Scope.Of(db, db.ServiceSet);
        if (own.FirstOrDefault(s => s.Id == id) is { } found) return found;
        var original = db.ServiceSet.FirstOrDefault(s => s.Id == id);
        return original == null ? null : own.FirstOrDefault(s => s.Code == original.Code && s.CrmId == original.CrmId && s.Name == original.Name);
    }

    public static Item ItemOf(AppDatabase db, System.Guid id)
    {
        var own = Scope.Of(db, db.ItemSet);
        if (own.FirstOrDefault(i => i.Id == id) is { } found) return found;
        var original = db.ItemSet.FirstOrDefault(i => i.Id == id);
        return original == null ? null : own.FirstOrDefault(i => i.Code == original.Code && i.EAN == original.EAN && i.Name == original.Name);
    }

    public static CustomerServicePriceList PriceListOf(AppDatabase db, System.Guid id)
    {
        var own = Scope.Of(db, db.CustomerServicePriceListSet);
        if (own.FirstOrDefault(l => l.Id == id) is { } found) return found;
        var original = db.CustomerServicePriceListSet.FirstOrDefault(l => l.Id == id);
        return original == null ? null : own.FirstOrDefault(l => l.CrmId == original.CrmId && l.Name == original.Name);
    }

    public static CustomerServicePriceList FindUpdatablePriceListById(AppDatabase db, lib.Models.PriceLists.CustomerServicePriceList priceListRequest)
    {
        if (!priceListRequest.Id.HasValue)
            throw new BusinessException("Price list update needs the price list Id: there is no lookup by name, and Name is one of the values this call writes.");
        var priceListId = priceListRequest.Id.Value;
        var priceList = PriceListOf(db, priceListId)
            ?? throw new BusinessException($"Customer service price list {priceListId} does not exist.");

        if (!Scope.CanWrite(db, priceList))
            throw new BusinessException($"Price list '{priceList.Name}' belongs to another company.");

        if (priceList.IsDefault && string.IsNullOrEmpty(priceList.CrmId))
            throw new BusinessException($"Price list '{priceList.Name}' is the instance default and cannot be updated through the API: "
                + "every customer without a price list of their own is priced from it.");
        return priceList;
    }

    public static Currency ResolveCurrency(AppDatabase db, string codeSymbolOrName)
    {
        if (string.IsNullOrWhiteSpace(codeSymbolOrName))
            return null;
        var label = codeSymbolOrName.Trim();
        var currencies = db.CurrencySet.ToList();
        return currencies.FirstOrDefault(c => Same(c.Code, label)) ?? currencies.FirstOrDefault(c => Same(c.Symbol, label)) ?? currencies.FirstOrDefault(c => Same(c.Name, label));
    }

    public static UnitOfMeasure ResolveUnitOfMeasure(AppDatabase db, string nameOrSymbol)
    {
        if (string.IsNullOrWhiteSpace(nameOrSymbol))
            return null;
        var label = nameOrSymbol.Trim();
        var units = db.UnitOfMeasureSet.ToList();
        return units.FirstOrDefault(u => Same(u.Name, label)) ?? units.FirstOrDefault(u => Same(u.Symbol, label))
            ?? db.UnitOfMeasureSet.Add(new UnitOfMeasure { Symbol = label });
    }

    private static bool Same(string a, string b) => string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase);

    public static Company ResolveCompanyReference(AppDatabase db, lib.Models.Common.Company companyReference)
    {
        if (companyReference == null)
            return null;
        var companies = Scope.Of(db, db.CompanySet);
        var byId = companyReference.Id is System.Guid companyId ? companies.FirstOrDefault(c => c.Id == companyId) : null;
        if (byId != null)
            return byId;
        var ico = companyReference.IdentificationNumber;
        var byIco = !string.IsNullOrWhiteSpace(ico) ? companies.FirstOrDefault(c => c.IdentificationNumber == ico) : null;
        if (byIco != null)
            return byIco;
        var name = companyReference.Name;
        return !string.IsNullOrWhiteSpace(name) ? companies.FirstOrDefault(c => c.Name == name) : null;
    }

    public static void RefuseOwnCompany(AppDatabase db, Company company, Tenant tenant)
    {
        if (company == null)
            return;
        string Digits(string s) => new string((s ?? "").Where(char.IsDigit).ToArray());

        var settings = TenantSettings.Of(db, tenant ?? TenantContext.Current(db), warn: false);
        var own = Digits(settings?.IdentificationNumber);
        var theirs = Digits(company.IdentificationNumber);
        if (own.Length == 0 || own != theirs)
            return;
        App.Log.Warning($"[Api] offer or order for {company.Name} refused: it is the tenant's own company (ICO {theirs}).");
        throw new BusinessException(
            $"'{company.Name}' is this company itself (ICO {theirs}): FlowERP makes no offer or order to its own company - internal work is not invoiced.");
    }

    private static ResolvedSaleDocumentRequest ResolveSaleForDocumentRequest(AppDatabase db, lib.Models.SaleDocuments.Sale saleRequest)
    {

        var externalId = saleRequest?.ExternalId?.Trim();
        if (saleRequest?.Id == null && !string.IsNullOrWhiteSpace(externalId))
        {
            var byExternalId = Scope.Of(db, db.SaleSet).FirstOrDefault(s => s.CrmId == externalId);
            if (byExternalId != null)
                saleRequest.Id = byExternalId.Id;
        }

        return saleRequest?.Id != null ? ResolveExistingSale(db, saleRequest) : ResolveNewSale(db, saleRequest);
    }

    private static ResolvedSaleDocumentRequest ResolveExistingSale(AppDatabase db, lib.Models.SaleDocuments.Sale saleRequest)
    {
        var saleId = saleRequest.Id.Value;
        var existingSale = Scope.Of(db, db.SaleSet).FirstOrDefault(s => s.Id == saleId)
            ?? throw new BusinessException($"Sale {saleId} does not exist.");
        if (saleRequest.Company != null)
        {
            var claimed = ResolveCompanyReference(db, saleRequest.Company)
                ?? throw new BusinessException("Sale.Company does not match any company: send its Id, IdentificationNumber or Name, or leave it out to use the sale's own.");
            if (existingSale.Customer?.Company?.Id != claimed.Id)
                throw new BusinessException($"Sale {existingSale.Id} belongs to '{existingSale.Customer?.Company?.Name}', not to '{claimed.Name}'.");
        }
        RefuseOwnCompany(db, existingSale.Customer?.Company, existingSale.Tenant);
        return new ResolvedSaleDocumentRequest { ExistingSale = existingSale };
    }

    private static ResolvedSaleDocumentRequest ResolveNewSale(AppDatabase db, lib.Models.SaleDocuments.Sale saleRequest)
    {
        var customer = ResolveCustomerForCompanyReference(db, saleRequest?.Company)
            ?? throw new BusinessException("Cannot create a sale: supply Sale.Company (id, ICO or name) for a company that is a customer.");
        RefuseOwnCompany(db, customer.Company, null);

        var requestedCurrency = ResolveCurrency(db, saleRequest?.Currency);
        if (requestedCurrency == null && !string.IsNullOrWhiteSpace(saleRequest?.Currency))
            throw new BusinessException($"Unknown currency '{saleRequest.Currency}' on Sale.Currency: send a currency code FlowERP has (see /api/currency).");

        return new ResolvedSaleDocumentRequest
        {
            CustomerForNewSale = customer,
            CurrencyForNewSale = requestedCurrency ?? customer.Currency ?? db.CurrencySet.FirstOrDefault(),
        };
    }

    private static ResolvedDocumentLine ResolveDocumentLine(AppDatabase db, System.Guid? itemId, System.Guid? serviceId, string unitOfMeasureNameOrSymbol,
        int lineNumber, List<string> payloadProblems)
    {
        var resolvedLine = new ResolvedDocumentLine();
        if (itemId.HasValue)
        {
            var id = itemId.Value;
            resolvedLine.Item = ItemOf(db, id);
            if (resolvedLine.Item == null)
                payloadProblems.Add($"line {lineNumber}: no such item {id}");
        }
        if (serviceId.HasValue)
        {
            var id = serviceId.Value;
            resolvedLine.Service = ServiceOf(db, id);
            if (resolvedLine.Service == null)
                payloadProblems.Add($"line {lineNumber}: no such service {id}");
        }

        resolvedLine.UnitOfMeasure = ResolveUnitOfMeasure(db, unitOfMeasureNameOrSymbol);
        return resolvedLine;
    }

    private static void CheckCustomerPrices(AppDatabase db, Customer customer, Currency currency, ResolvedDocumentLine line, decimal unitPrice, bool fromMakej, int lineNumber, List<string> payloadProblems)
    {
        if (customer == null)
            return;
        if (line.Service != null)
        {
            if (line.Item == null && unitPrice == 0m && MakejRates.PriceOf(db, customer, line.Service, currency) == null)
                payloadProblems.Add($"line {lineNumber}: service '{line.Service.Name}' ({line.Service.Id}) has no price in the customer's price list - send its unitPrice");
            return;
        }
        if (line.Item != null || unitPrice != 0m || !fromMakej)
            return;
        var rates = MakejRates.For(db, customer, currency: currency);
        if (rates.Count > 1)
            payloadProblems.Add($"line {lineNumber}: no serviceId, and the customer has {rates.Count} hourly rate services - send the serviceId of one of them: "
                + string.Join(", ", rates.Select(r => $"'{r.Service.Name}' ({r.Service.Id})")));
    }

    private static void CheckSubscriptionTerms(lib.Models.SaleDocuments.SaleOrderItem line, ResolvedDocumentLine resolvedLine, int lineNumber, List<string> payloadProblems)
    {
        var hasTerms = line.ValidFrom.HasValue || line.BillingStart.HasValue || line.LastDayOfMonth == true || line.ValidTo.HasValue
            || (line.BillingFrequency.HasValue && line.BillingFrequency.Value != lib.Models.Enums.BillingFrequency.UNKNOWN);
        if (!hasTerms)
            return;
        if (resolvedLine.Service == null)
        {
            payloadProblems.Add($"line {lineNumber}: billing terms need a serviceId of a SUBSCRIPTION service");
            return;
        }
        if (resolvedLine.Service.Type != ServiceType.SUBSCRIPTION)
            payloadProblems.Add($"line {lineNumber}: billing terms on '{resolvedLine.Service.Name}', which is not a SUBSCRIPTION service and raises no subscription");

        if (line.BillingStart.HasValue && line.BillingStart.Value.Date < DateTime.Today)
            payloadProblems.Add($"line {lineNumber}: billingStart {line.BillingStart.Value:yyyy-MM-dd} is in the past and would never be billed");
        var start = line.ValidFrom ?? DateTime.Today;
        if (line.ValidTo.HasValue && line.ValidTo.Value.Date < start.Date)
            payloadProblems.Add($"line {lineNumber}: validTo {line.ValidTo.Value:yyyy-MM-dd} is before the start {start:yyyy-MM-dd}");
        if (line.BillingStart.HasValue && line.ValidTo.HasValue && line.BillingStart.Value.Date > line.ValidTo.Value.Date)
            payloadProblems.Add($"line {lineNumber}: billingStart is after validTo");
    }

    private static ResolvedPriceListRequest ResolvePriceListRequest(AppDatabase db, lib.Models.PriceLists.CustomerServicePriceList priceListRequest, bool findPriceListToUpdate)
    {
        if (priceListRequest == null)
            throw new BusinessException("No price list payload provided.");
        var problems = new List<string>();

        if (!findPriceListToUpdate && string.IsNullOrWhiteSpace(priceListRequest.Name))
            problems.Add("the price list needs a name");
        if (priceListRequest.ValidFrom.HasValue && priceListRequest.ValidTo.HasValue && priceListRequest.ValidFrom.Value > priceListRequest.ValidTo.Value)
            problems.Add($"validFrom ({priceListRequest.ValidFrom.Value:yyyy-MM-dd}) is after validTo ({priceListRequest.ValidTo.Value:yyyy-MM-dd})");

        var resolved = new ResolvedPriceListRequest
        {
            ServicesByServiceId = ResolveRequestedServicesByServiceId(db, priceListRequest.Items, problems),
            Customers = ResolveRequestedCustomers(db, priceListRequest.Companies, problems),
            OriginPriceList = ResolveOriginPriceList(db, priceListRequest, problems),
        };
        if (problems.Count > 0)
            throw new BusinessException("The price list payload could not be resolved: " + string.Join("; ", problems) + ".");
        LogResolvedPriceList(resolved);
        if (findPriceListToUpdate)
            resolved.ExistingPriceList = FindUpdatablePriceListById(db, priceListRequest);
        return resolved;
    }

    private static CustomerServicePriceList ResolveOriginPriceList(AppDatabase db, lib.Models.PriceLists.CustomerServicePriceList priceListRequest, List<string> problems)
    {
        if (!priceListRequest.OriginPriceListId.HasValue)
            return null;
        var originId = priceListRequest.OriginPriceListId.Value;
        var origin = PriceListOf(db, originId);
        if (origin == null)
            problems.Add($"originPriceListId {originId} is not a service price list");
        else if (priceListRequest.Id.HasValue && originId == priceListRequest.Id.Value)
            problems.Add("a price list cannot fall back to itself");
        return origin;
    }

    private static void LogResolvedPriceList(ResolvedPriceListRequest resolved)
    {
        App.Log.Debug("price-list-services-resolved", resolved.ServicesByServiceId.Count.ToString());
        App.Log.Debug("price-list-customers-resolved", resolved.Customers.Count.ToString());
        if (resolved.ServicesByServiceId.Count == 0)
            App.Log.Warning("Price list payload carries no items: the list will have no prices on it.");
        if (resolved.Customers.Count == 0)
            App.Log.Warning("Price list payload carries no companies: the list will have no customers on it.");
    }

    private static Dictionary<System.Guid, Service> ResolveRequestedServicesByServiceId(AppDatabase db, IList<lib.Models.PriceLists.CustomerServicePriceListItem> rowRequests,
        List<string> payloadProblems)
    {
        var servicesByServiceId = new Dictionary<System.Guid, Service>();
        if (rowRequests == null)
            return servicesByServiceId;
        var rowsWithoutServiceId = 0;
        var duplicateServiceIds = new List<string>();
        var unknownServiceIds = new List<string>();
        foreach (var rowRequest in rowRequests)
        {
            if (rowRequest == null || !rowRequest.ServiceId.HasValue) { rowsWithoutServiceId++; continue; }
            var id = rowRequest.ServiceId.Value;
            if (servicesByServiceId.ContainsKey(id)) { duplicateServiceIds.Add(id.ToString()); continue; }
            var service = ServiceOf(db, id);
            if (service == null) unknownServiceIds.Add(id.ToString());
            else servicesByServiceId.Add(id, service);
        }
        if (rowsWithoutServiceId > 0)
            payloadProblems.Add($"{rowsWithoutServiceId} item(s) in items[] carry no serviceId: every row prices one service");
        if (duplicateServiceIds.Count > 0)
            payloadProblems.Add("service(s) listed more than once in items[], and a list holds one row per service: " + string.Join(", ", duplicateServiceIds.Distinct()));
        if (unknownServiceIds.Count > 0)
            payloadProblems.Add("no such service, create it through /api/v1/services first: " + string.Join(", ", unknownServiceIds));
        return servicesByServiceId;
    }

    private static List<Customer> ResolveRequestedCustomers(AppDatabase db, IList<lib.Models.Common.Company> companyReferences, List<string> payloadProblems)
    {
        var customers = new List<Customer>();
        if (companyReferences == null)
            return customers;
        var unidentifiedCompanyEntries = 0;
        var unknownCompanyLabels = new List<string>();
        var companiesWithoutCustomerRecord = new List<string>();
        foreach (var companyReference in companyReferences)
        {
            if (companyReference == null || (!companyReference.Id.HasValue && string.IsNullOrWhiteSpace(companyReference.IdentificationNumber)
                && string.IsNullOrWhiteSpace(companyReference.Name)))
            {
                unidentifiedCompanyEntries++;
                continue;
            }
            var companyLabel = DescribeCompanyReference(companyReference);
            var company = ResolveCompanyReference(db, companyReference);
            if (company == null) { unknownCompanyLabels.Add(companyLabel); continue; }

            var customer = company.Customer;
            App.Log.Debug("price-list-company", $"{company.Name} id={company.Id} isCustomer={company.IsCustomer} customer={customer?.Id.ToString() ?? "NULL"}");
            if (customer == null) companiesWithoutCustomerRecord.Add($"'{company.Name}' ({companyLabel})");
            else if (!customers.Any(c => c.Id == customer.Id)) customers.Add(customer);
        }
        AddCustomerProblems(unidentifiedCompanyEntries, unknownCompanyLabels, companiesWithoutCustomerRecord, payloadProblems);
        return customers;
    }

    private static void AddCustomerProblems(int unidentifiedCompanyEntries, List<string> unknownCompanyLabels, List<string> companiesWithoutCustomerRecord, List<string> payloadProblems)
    {
        if (unidentifiedCompanyEntries > 0)
            payloadProblems.Add($"{unidentifiedCompanyEntries} entr{(unidentifiedCompanyEntries == 1 ? "y" : "ies")} in companies[] identify no company: "
                + "send an id, an identificationNumber or a name");
        if (unknownCompanyLabels.Count > 0)
            payloadProblems.Add("no such company: " + string.Join(", ", unknownCompanyLabels));
        if (companiesWithoutCustomerRecord.Count > 0)
        {
            var one = companiesWithoutCustomerRecord.Count == 1;
            payloadProblems.Add($"{string.Join(", ", companiesWithoutCustomerRecord)} exist{(one ? "s" : "")} but {(one ? "is" : "are")} not registered as a customer, "
                + "so there is no customer record to price: create it in FlowERP first (setting isCustomer on the company is not enough)");
        }
    }

    private static Customer ResolveCustomerForCompanyReference(AppDatabase db, lib.Models.Common.Company companyReference)
    {
        var company = ResolveCompanyReference(db, companyReference);
        App.Log.Debug("resolved-company", company?.Id.ToString() ?? "NULL");
        App.Log.Debug("company-is-customer", company?.IsCustomer.ToString() ?? "n/a");
        App.Log.Debug("resolved-customer", company?.Customer?.Id.ToString() ?? "NULL");
        return company?.Customer;
    }

    private static string DescribeCompanyReference(lib.Models.Common.Company companyReference) =>
        companyReference == null ? "(null)"
        : companyReference.Id.HasValue ? $"id={companyReference.Id.Value}"
        : !string.IsNullOrWhiteSpace(companyReference.IdentificationNumber) ? $"ico={companyReference.IdentificationNumber}"
        : $"name={companyReference.Name}";
}
