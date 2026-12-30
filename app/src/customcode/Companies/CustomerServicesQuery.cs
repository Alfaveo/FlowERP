namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using lib = Alfaveo.FlowErp.Client;

public static class CustomerServicesQuery
{
    public static lib.Models.Customers.CustomerServices ReadHandler(AppDatabase db, string requestBody)
    {
        var request = V1RequestMapper.ReadRequestBody<lib.Models.Customers.CustomerServicesRequest>(requestBody);
        var company = FindCompany(db, request)
            ?? throw new BusinessException("No such company - send its companyId, externalId (the partner's id) or identificationNumber (IČO).");
        return For(db, company);
    }

    public static Company FindCompany(AppDatabase db, lib.Models.Customers.CustomerServicesRequest request)
    {
        if (request.CompanyId.HasValue)
            return Scope.Of(db, db.CompanySet).FirstOrDefault(c => c.Id == request.CompanyId.Value);
        if (!string.IsNullOrWhiteSpace(request.ExternalId))
        {
            var externalId = request.ExternalId.Trim();
            return Scope.Of(db, db.CompanySet).FirstOrDefault(c => c.CrmId == externalId);
        }
        if (!string.IsNullOrWhiteSpace(request.IdentificationNumber))
        {
            var ico = request.IdentificationNumber.Trim();
            var matches = Scope.Of(db, db.CompanySet).Where(c => c.IdentificationNumber == ico).Take(2).ToList();
            if (matches.Count > 1)
                throw new BusinessException($"IČO {ico} belongs to more than one company in FlowERP - ask by companyId.");
            return matches.FirstOrDefault();
        }
        return null;
    }

    public static lib.Models.Customers.CustomerServices For(AppDatabase db, Company company)
    {
        var customer = company.Customer;
        var result = new lib.Models.Customers.CustomerServices
        {
            CompanyId = company.Id,
            CompanyName = company.Name,
            CustomerId = customer?.Id,
            Currency = customer?.Currency?.Code,
            ServicePriceListId = customer?.ServicePriceList?.Id,
        };
        if (customer == null)
            return result;

        result.Prices = Prices(db, customer);

        var sales = Scope.Of(db, db.SaleSet).Where(s => s.Customer == customer).ToList();
        foreach (var sale in sales)
        {
            result.Sales.Add(new lib.Models.Customers.CustomerSale { Id = sale.Id, ExternalId = Null(sale.CrmId), Number = V1ResponseMapper.SaleNumberForResponse(sale), Name = sale.Name, Status = sale.Status?.Code });

            foreach (var order in sale.Orders)
            {
                var live = order.Status == SalesOrderStatus.CONFIRMED || order.Status == SalesOrderStatus.PROCESSED || order.Status == SalesOrderStatus.AWAITING_STOCK;
                if (live)
                    foreach (var line in order.Items.Where(i => i.Quantity == 0m && i.UnitPrice != 0m))
                        result.Rates.Add(new lib.Models.Customers.CustomerRate
                        {
                            OrderItemId = line.Id,
                            ExternalId = Null(line.CrmId),
                            ServiceId = line.Service?.Id,
                            Name = line.Name,
                            Unit = UnitText(line.UnitOfMeasure ?? line.Service?.UnitOfMeasure),
                            UnitPrice = line.UnitPrice,
                            SaleId = sale.Id,
                            OrderNumber = order.Number,
                        });

                var open = order.Status == SalesOrderStatus.NEW || order.Status == SalesOrderStatus.CONFIRMED || order.Status == SalesOrderStatus.AWAITING_STOCK
                    || (order.Status == SalesOrderStatus.PROCESSED && order.OutgoingInvoice == null && order.Items.Any(i => i.Service != null && i.Service.Type == ServiceType.SERVICE && i.Quantity > 0m));
                if (open)
                    result.OpenOrders.Add(V1ChangesHandler.OrderToState(order));
            }

            foreach (var offer in sale.Offers.Where(o => o.Status == SalesOfferStatus.NEW || o.Status == SalesOfferStatus.SENT))
                result.OpenOffers.Add(V1ChangesHandler.OfferToState(offer));
        }

        var today = DateTime.Today;
        foreach (var subscription in Scope.Of(db, db.SalesSubscriptionSet).Where(s => s.Customer == customer).ToList()
                     .Where(s => !s.ValidTo.HasValue || s.ValidTo.Value.Date >= today))
            result.Subscriptions.Add(V1ChangesHandler.SubscriptionToState(subscription));

        var saleIds = sales.Select(s => s.Id).ToList();
        var unpaid = db.SaleInvoiceBridgeSet.Where(b => saleIds.Contains(b.Sale.Id)).Select(b => b.OutgoingInvoice).ToList()
            .Where(i => i != null && (i.Status == OutgoingInvoiceStatus.ISSUED || i.Status == OutgoingInvoiceStatus.PARTIALLY_PAID || i.Status == OutgoingInvoiceStatus.OVERDUE))
            .GroupBy(i => i.Id).Select(g => g.First());
        foreach (var invoice in unpaid)
            result.UnpaidInvoices.Add(V1ChangesHandler.InvoiceToState(invoice));

        return result;
    }

    private static List<lib.Models.Customers.CustomerPrice> Prices(AppDatabase db, Customer customer) =>
        PriceRows(db, customer)
            .Select(p => new lib.Models.Customers.CustomerPrice
            {
                ServiceId = p.Row.Service.Id,
                Code = p.Row.Service.Code,
                Name = PriceName(p.Row),
                Type = p.Row.Service.Type?.Code,
                Unit = UnitText(p.Row.Service.UnitOfMeasure),
                Price = p.Row.Price,
                PriceListId = p.List.Id,
                PriceListName = p.List.Name,
                Agreed = p.Agreed,
            })
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    private static string PriceName(CustomerServicePriceListItem row) => string.IsNullOrWhiteSpace(row.Name) ? row.Service.Name : row.Name;

    private static List<(CustomerServicePriceListItem Row, CustomerServicePriceList List, bool Agreed)> PriceRows(AppDatabase db, Customer customer)
    {
        var own = customer.ServicePriceList;
        var prices = new List<(CustomerServicePriceListItem Row, CustomerServicePriceList List, bool Agreed)>();
        var seen = new HashSet<Guid>();
        var visited = new HashSet<Guid>();
        CustomerServicePriceList defaultList = null;
        HashSet<Guid> used = null;
        var list = own ?? (defaultList = PricingQuery.DefaultServicePriceList(db, customer));
        var agreed = true;
        while (list != null && visited.Add(list.Id))
        {
            var standard = !(agreed && own != null);
            if (standard && used == null)
            {
                var customerId = customer.Id;
                used = db.SalesOrderItemSet.Where(i => i.Service != null && i.Order.Sale.Customer.Id == customerId).Select(i => i.Service.Id).ToList().ToHashSet();
            }
            foreach (var row in list.Items.Where(r => r.Service != null))
            {
                if (standard && !used.Contains(row.Service.Id))
                    continue;
                if (!seen.Add(row.Service.Id))
                    continue;
                prices.Add((row, list, agreed && own != null));
            }
            agreed = false;
            list = list.OriginPriceList;
            if (list == null && defaultList == null)
                list = defaultList = PricingQuery.DefaultServicePriceList(db, customer);
        }
        return prices;
    }

    public static string UnitText(UnitOfMeasure unit) => unit == null ? null : (string.IsNullOrWhiteSpace(unit.Symbol) ? unit.Name : unit.Symbol);

    private static string Null(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static List<Guid> SaleIds(AppDatabase db, Customer customer) =>
        customer == null ? new List<Guid>() : Scope.Of(db, db.SaleSet).Where(s => s.Customer == customer).Select(s => s.Id).ToList();

    public static IQueryable<SalesSubscription> Subscriptions(AppDatabase db, Company company)
    {
        var customer = company?.Customer;
        if (customer == null)
            return db.SalesSubscriptionSet.Where(s => false);
        var today = DateTime.Today;
        return Scope.Of(db, db.SalesSubscriptionSet).Where(s => s.Customer == customer && (!s.ValidTo.HasValue || s.ValidTo.Value >= today));
    }

    public static IQueryable<SalesOrderItem> Rates(AppDatabase db, Company company)
    {
        var saleIds = SaleIds(db, company?.Customer);
        return db.SalesOrderItemSet.Where(i => saleIds.Contains(i.Order.Sale.Id)
            && (i.Order.Status == SalesOrderStatus.CONFIRMED || i.Order.Status == SalesOrderStatus.PROCESSED || i.Order.Status == SalesOrderStatus.AWAITING_STOCK)
            && i.Quantity == 0m && i.UnitPrice != 0m);
    }

    public static IQueryable<SalesOffer> OpenOffers(AppDatabase db, Company company)
    {
        var saleIds = SaleIds(db, company?.Customer);
        return db.SalesOfferSet.Where(o => saleIds.Contains(o.Sale.Id) && (o.Status == SalesOfferStatus.NEW || o.Status == SalesOfferStatus.SENT));
    }

    public static IQueryable<SalesOrder> OpenOrders(AppDatabase db, Company company)
    {
        var saleIds = SaleIds(db, company?.Customer);
        return db.SalesOrderSet.Where(o => saleIds.Contains(o.Sale.Id)
            && (o.Status == SalesOrderStatus.NEW || o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.AWAITING_STOCK
                || (o.Status == SalesOrderStatus.PROCESSED && o.OutgoingInvoice == null
                    && o.Items.Any(i => i.Service != null && i.Service.Type == ServiceType.SERVICE && i.Quantity > 0m))));
    }

    public static IQueryable<OutgoingInvoice> UnpaidInvoices(AppDatabase db, Company company)
    {
        var saleIds = SaleIds(db, company?.Customer);
        var invoiceIds = db.SaleInvoiceBridgeSet.Where(b => saleIds.Contains(b.Sale.Id) && b.OutgoingInvoice != null)
            .Select(b => b.OutgoingInvoice.Id).Distinct().ToList();
        return db.OutgoingInvoiceSet.Where(i => invoiceIds.Contains(i.Id)
            && (i.Status == OutgoingInvoiceStatus.ISSUED || i.Status == OutgoingInvoiceStatus.PARTIALLY_PAID || i.Status == OutgoingInvoiceStatus.OVERDUE));
    }

    public static string LineUnit(SalesOrderItem line) => UnitText(line.UnitOfMeasure ?? line.Service?.UnitOfMeasure);

    public static string OrderInvoice(SalesOrder order) =>
        order.OutgoingInvoice == null
            ? (order.InvoiceOnCompletion ? "when done" : "-")
            : $"{order.OutgoingInvoice.Status?.Name} {order.OutgoingInvoice.Number}";

    public static decimal InvoiceTotal(OutgoingInvoice invoice) => InvoiceAmounts.Net(invoice);

    public static string Num(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    public static string Money(decimal value, Company company)
    {
        var currency = company?.Customer?.Currency?.Code;
        return Currencies.Format(value) + (string.IsNullOrEmpty(currency) ? "" : " " + currency);
    }
    public static string Date(DateTime? value) => value.HasValue ? value.Value.ToString("d.M.yyyy", CultureInfo.InvariantCulture) : "";
}
