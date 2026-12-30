namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using P = Alfaveo.FlowErp.Client.Models.Partners;

public static class MakejRates
{
    public sealed class Rate
    {
        public Service Service;
        public decimal Price;

        public CustomerServicePriceList List;
        public Currency Currency;
    }

    public static bool IsRateService(Service service)
    {
        if (service == null) return false;
        try { return service.Delivery != null && service.Delivery.Code == P.DeliveryKinds.Rate; }
        catch (Exception) { return false; }
    }

    public static List<CustomerServicePriceList> Chain(AppDatabase db, Customer customer)
    {
        var chain = new List<CustomerServicePriceList>();
        if (customer == null) return chain;
        var tenant = PricingQuery.TenantOf(db, customer);
        bool Allowed(CustomerServicePriceList l) => Scope.Belongs(db, l, tenant);
        bool Usable(CustomerServicePriceList l) =>
            Allowed(l) && (l.Type != PriceListType.GLOBAL_PERCENTAGE || l.OriginPriceList == null || Allowed(l.OriginPriceList));
        var seen = new HashSet<Guid>();
        for (var list = customer.ServicePriceList; list != null && seen.Add(list.Id); list = list.OriginPriceList)
            if (Usable(list))
                chain.Add(list);
        var fallback = PricingQuery.DefaultServicePriceList(db, customer);
        if (fallback != null && seen.Add(fallback.Id))
            for (var list = fallback; list != null; list = list.OriginPriceList)
            {
                if (Usable(list))
                    chain.Add(list);
                if (list.OriginPriceList == null || !seen.Add(list.OriginPriceList.Id)) break;
            }
        return chain;
    }

    private static Rate CurrentRate(AppDatabase db, Customer customer, Currency currency)
    {
        var nearest = PricingQuery.AvailableOffers(db, customer, currency)
            .Where(o => o.Price != 0m && IsRateService(o.Service))
            .GroupBy(o => o.PriceList?.Id)
            .FirstOrDefault();
        var services = nearest?.Select(o => o.Service).GroupBy(s => s.Id).Select(g => g.First()).ToList();
        return services?.Count == 1 ? CurrentPriceOf(db, customer, services[0], currency) : null;
    }

    private static Rate CurrentPriceOf(AppDatabase db, Customer customer, Service service, Currency currency)
    {
        var price = PricingQuery.TryServicePrice(db, customer, service, currency);
        return price == null ? null : new Rate { Service = service, Price = price.Value, Currency = currency ?? customer.Currency };
    }

    public static Rate PriceOf(AppDatabase db, Customer customer, Service service, Currency currency = null)
    {
        var current = CurrentPriceOf(db, customer, service, currency);
        if (current != null) return current;
        foreach (var list in Chain(db, customer))
        {
            var rate = PriceIn(list, service);
            if (rate != null) return rate;
        }
        return null;
    }

    private static Rate PriceIn(CustomerServicePriceList list, Service service)
    {
        if (list.Type == PriceListType.GLOBAL_PERCENTAGE)
        {
            var origin = list.OriginPriceList?.Items.FirstOrDefault(i => i.Service == service);
            return origin == null ? null : new Rate { Service = service, List = list, Price = origin.Price - origin.Price * (list.DiscountPercent / 100m) };
        }
        var row = list.Items.FirstOrDefault(i => i.Service == service);
        return row == null ? null : new Rate { Service = service, List = list, Price = row.Price };
    }

    public static List<Rate> For(AppDatabase db, Customer customer, IEnumerable<Service> named = null, Currency currency = null)
    {
        var explicitServices = (named ?? Enumerable.Empty<Service>()).Where(IsRateService).GroupBy(s => s.Id).Select(g => g.First()).ToList();
        if (explicitServices.Count > 0)
            return explicitServices.Select(s => PriceOf(db, customer, s, currency)).Where(r => r != null && r.Price != 0m).ToList();
        var current = CurrentRate(db, customer, currency);
        if (current != null) return new List<Rate> { current };
        foreach (var list in Chain(db, customer))
        {
            var rows = (list.Type == PriceListType.GLOBAL_PERCENTAGE ? list.OriginPriceList?.Items : list.Items) ?? new List<CustomerServicePriceListItem>();
            var rates = rows.Where(i => IsRateService(i.Service)).Select(i => PriceIn(list, i.Service)).Where(r => r != null && r.Price != 0m).ToList();

            if (list.IsDefault && rates.Select(r => r.Service.Id).Distinct().Count() > 1) return new List<Rate>();
            if (rates.Count > 0) return rates.Select(r => CurrentPriceOf(db, customer, r.Service, currency) ?? r).Where(r => r.Price != 0m).ToList();
        }
        return new List<Rate>();
    }

    public static string ExternalId(Sale sale, Service service) => $"flowerp:rate:{sale.Id}:{service.Id}";

    public static readonly bool SendRatesToMakej = false;

    public static bool IsFromMakej(string deliveryApp, params string[] crmIds) =>
        PartnerEvents.IsMakej(deliveryApp) || (crmIds ?? new string[0]).Any(c => (c ?? "").Trim().StartsWith("makej:", StringComparison.OrdinalIgnoreCase));

    public static Rate ForUnpricedLine(AppDatabase db, Customer customer, bool fromMakej, Item item, Service service, decimal unitPrice, string what, Currency currency = null)
    {
        if (item != null || unitPrice != 0m)
            return null;
        if (service != null)
            return PriceOf(db, customer, service, currency);
        if (!fromMakej)
            return null;
        var rates = For(db, customer, currency: currency);
        if (rates.Count == 0)
        {
            App.Log.Warning($"[Partner] {what}: a Makej line without a price, and customer '{customer?.Company?.Name}' has none or more than one hourly rate in its price lists - left at 0 to price by hand.");
            return null;
        }
        if (rates.Count > 1)
            App.Log.Info($"[Partner] {what}: customer '{customer?.Company?.Name}' has {rates.Count} hourly rates - the line takes '{rates[0].Service.Name}'.");
        return rates[0];
    }

    public static List<(Sale Sale, SalesOrder Order)> DeliveredSales(AppDatabase db, Customer customer)
    {
        var result = new List<(Sale, SalesOrder)>();
        if (customer == null) return result;
        var id = customer.Id;
        foreach (var sale in db.SaleSet.Where(s => s.Customer.Id == id).ToList())
        {
            if (!PartnerEvents.IsMakej(sale.DeliveryApp)) continue;
            var saleId = sale.Id;
            var order = db.SalesOrderSet.Where(o => o.Sale.Id == saleId && (o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.PROCESSED))
                .ToList().OrderByDescending(o => o.DateCreated).FirstOrDefault();
            if (order != null) result.Add((sale, order));
        }
        return result;
    }

    public static List<Customer> CustomersOf(AppDatabase db, CustomerServicePriceList list)
    {
        if (list == null) return new List<Customer>();
        var customers = db.SaleSet.Where(s => s.DeliveryApp == P.DeliveryApps.Makej).Select(s => s.Customer).Distinct().ToList();
        return customers.Where(c => c != null && Chain(db, c).Any(l => l.Id == list.Id)).ToList();
    }

    public static int Repush(AppDatabase db, IEnumerable<Customer> customers)
    {

        if (!SendRatesToMakej)
            return 0;
        var queued = 0;
        foreach (var customer in (customers ?? Enumerable.Empty<Customer>()).Where(c => c != null).GroupBy(c => c.Id).Select(g => g.First()))
            foreach (var (sale, order) in DeliveredSales(db, customer))
            {
                var target = PartnerEvents.Target(db, order.Tenant ?? sale.Tenant);
                if (!target.Enabled) continue;
                foreach (var e in PartnerEvents.RateEntitlementsOf(db, order))
                {
                    PartnerEvents.Enqueue(db, P.PartnerEventPaths.EntitlementUpsert, e, "entitlement " + e.ExternalId, target);
                    queued++;
                }
            }
        if (queued > 0)
            App.Log.Info($"[Partner] {queued} hourly rate(s) re-sent to the delivery app after a price list change.");
        return queued;
    }
}
