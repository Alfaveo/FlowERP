namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public sealed record PriceOffer(
    long Priority,
    string Source,
    decimal Price,
    decimal? ListPrice,
    decimal? DiscountPercent,
    PriceList PriceList,
    PriceListItem PriceListItem,
    CustomerIndividualPrice IndividualPrice,
    Service Service,
    Item Item);

public class PricingQuery
{

    public static List<PriceList> ApplicablePriceLists(AppDatabase db, Customer customer, Currency currency = null, DateTime? asOf = null)
    {
        if (customer == null)
            return new List<PriceList>();
        var targetCurrency = currency ?? customer.Currency;
        if (targetCurrency == null)
            return new List<PriceList>();

        var tenant = TenantOf(db, customer);
        var today = (asOf ?? Clock.Today).Date;
        var customerId = customer.Id;
        var targetCurrencyId = targetCurrency.Id;

        return db.CustomerPriceListLinkSet
            .Where(l => l.Customer.Id == customerId)
            .Select(l => l.PriceList)
            .ToList()
            .Where(pl => pl != null
                && Usable(pl.Tenant, tenant)
                && !pl.Archived
                && pl.Currency != null && pl.Currency.Id == targetCurrencyId
                && (!pl.ValidFrom.HasValue || pl.ValidFrom.Value.Date <= today)
                && (!pl.ValidTo.HasValue || pl.ValidTo.Value.Date >= today))
            .GroupBy(pl => pl.Id)
            .Select(g => g.First())
            .OrderBy(pl => pl.Priority)
            .ThenBy(pl => pl.Code ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(pl => pl.Id)
            .ToList();
    }

    public static List<CustomerIndividualPrice> ApplicableIndividualPrices(AppDatabase db, Customer customer, Currency currency = null, DateTime? asOf = null)
    {
        if (customer == null)
            return new List<CustomerIndividualPrice>();
        var targetCurrency = currency ?? customer.Currency;
        if (targetCurrency == null)
            return new List<CustomerIndividualPrice>();

        var tenant = TenantOf(db, customer);
        var today = (asOf ?? Clock.Today).Date;
        var customerId = customer.Id;
        var targetCurrencyId = targetCurrency.Id;

        return db.CustomerIndividualPriceSet
            .Where(p => p.Customer.Id == customerId)
            .ToList()
            .Where(p => p != null
                && Scope.Belongs(db, p, tenant)
                && p.Currency != null && p.Currency.Id == targetCurrencyId
                && ((p.Service != null) != (p.Item != null))
                && (p.Price.HasValue != p.DiscountPercent.HasValue)
                && (!p.ValidFrom.HasValue || p.ValidFrom.Value.Date <= today)
                && (!p.ValidTo.HasValue || p.ValidTo.Value.Date >= today))
            .OrderBy(p => p.Price.HasValue ? 0 : 1)
            .ThenByDescending(p => p.DateModified)
            .ThenByDescending(p => p.DateCreated)
            .ThenBy(p => p.Id)
            .ToList();
    }

    public static List<PriceOffer> AvailableOffers(AppDatabase db, Customer customer, Item item, Currency currency = null, DateTime? asOf = null, decimal quantity = 1m)
    {
        var offers = new List<PriceOffer>();
        if (customer == null || item == null)
            return offers;

        var itemId = item.Id;
        var listOffers = new List<PriceOffer>();
        foreach (var pl in ApplicablePriceLists(db, customer, currency, asOf))
        {
            var row = BestItemRow(db, pl.Id, itemId, quantity);
            if (row != null)
                listOffers.Add(new PriceOffer(pl.Priority, pl.Name ?? pl.Code ?? "", row.Price, row.Price, null, pl, row, null, null, item));
        }

        var bestListPrice = listOffers.Count > 0 ? (decimal?)listOffers[0].Price : null;
        foreach (var ind in ApplicableIndividualPrices(db, customer, currency, asOf).Where(p => p.Item != null && p.Item.Id == itemId))
        {
            var offer = MakeIndividualOffer(ind, bestListPrice);
            if (offer != null)
                offers.Add(offer);
        }

        offers.AddRange(listOffers);
        return offers;
    }

    public static List<PriceOffer> AvailableOffers(AppDatabase db, Customer customer, Service service, Currency currency = null, DateTime? asOf = null, decimal quantity = 1m)
    {
        var offers = new List<PriceOffer>();
        if (customer == null || service == null)
            return offers;

        var serviceId = service.Id;
        var listOffers = new List<PriceOffer>();
        foreach (var pl in ApplicablePriceLists(db, customer, currency, asOf))
        {
            var row = BestServiceRow(db, pl.Id, serviceId, quantity);
            if (row != null)
                listOffers.Add(new PriceOffer(pl.Priority, pl.Name ?? pl.Code ?? "", row.Price, row.Price, null, pl, row, null, service, null));
        }

        var bestListPrice = listOffers.Count > 0 ? (decimal?)listOffers[0].Price : null;
        foreach (var ind in ApplicableIndividualPrices(db, customer, currency, asOf).Where(p => p.Service != null && p.Service.Id == serviceId))
        {
            var offer = MakeIndividualOffer(ind, bestListPrice);
            if (offer != null)
                offers.Add(offer);
        }

        offers.AddRange(listOffers);
        return offers;
    }

    public static List<PriceOffer> AvailableOffers(AppDatabase db, Customer customer, Currency currency = null, DateTime? asOf = null, decimal quantity = 1m)
    {
        var offers = new List<PriceOffer>();
        if (customer == null)
            return offers;

        var lists = ApplicablePriceLists(db, customer, currency, asOf);
        var listOffers = new List<PriceOffer>();
        var bestServicePrice = new Dictionary<Guid, decimal>();
        var bestItemPrice = new Dictionary<Guid, decimal>();

        foreach (var pl in lists)
        {
            var plId = pl.Id;
            var rows = db.PriceListItemSet
                .Where(i => i.PriceList.Id == plId)
                .ToList()
                .Where(i => !i.MinQuantity.HasValue || i.MinQuantity.Value <= quantity)
                .ToList();

            foreach (var group in rows.Where(r => r.Service != null).GroupBy(r => r.Service.Id))
            {
                var best = group.OrderByDescending(i => i.MinQuantity ?? 0m).ThenBy(i => i.Price).ThenBy(i => i.Id).First();
                bestServicePrice.TryAdd(group.Key, best.Price);
                listOffers.Add(new PriceOffer(pl.Priority, pl.Name ?? pl.Code ?? "", best.Price, best.Price, null, pl, best, null, best.Service, null));
            }
            foreach (var group in rows.Where(r => r.Item != null).GroupBy(r => r.Item.Id))
            {
                var best = group.OrderByDescending(i => i.MinQuantity ?? 0m).ThenBy(i => i.Price).ThenBy(i => i.Id).First();
                bestItemPrice.TryAdd(group.Key, best.Price);
                listOffers.Add(new PriceOffer(pl.Priority, pl.Name ?? pl.Code ?? "", best.Price, best.Price, null, pl, best, null, null, best.Item));
            }
        }

        foreach (var ind in ApplicableIndividualPrices(db, customer, currency, asOf))
        {
            decimal? bestList = null;
            if (ind.Service != null && bestServicePrice.TryGetValue(ind.Service.Id, out var sp))
                bestList = sp;
            else if (ind.Item != null && bestItemPrice.TryGetValue(ind.Item.Id, out var ip))
                bestList = ip;
            var offer = MakeIndividualOffer(ind, bestList);
            if (offer != null)
                offers.Add(offer);
        }

        offers.AddRange(listOffers);
        return offers;
    }

    public static (decimal Price, decimal? ListPrice, string Source)? FindItemPriceWithSource(AppDatabase db, Customer customer, Item item, Currency currency = null, DateTime? asOf = null, decimal quantity = 1m)
    {
        var top = AvailableOffers(db, customer, item, currency, asOf, quantity).FirstOrDefault();
        return Winner(db, customer, top, currency, asOf);
    }

    public static (decimal Price, decimal? ListPrice, string Source)? FindServicePriceWithSource(AppDatabase db, Customer customer, Service service, Currency currency = null, DateTime? asOf = null, decimal quantity = 1m)
    {
        var top = AvailableOffers(db, customer, service, currency, asOf, quantity).FirstOrDefault();
        return Winner(db, customer, top, currency, asOf);
    }

    private static (decimal Price, decimal? ListPrice, string Source)? Winner(AppDatabase db, Customer customer, PriceOffer top, Currency currency, DateTime? asOf)
    {
        if (top == null)
            return null;
        var own = OwnPrice(db, customer, top.Service, top.Item, currency, asOf, top.Price);
        return own == null ? (top.Price, top.ListPrice, top.Source) : (own.Value.Price, top.ListPrice, own.Value.Source);
    }

    public static (decimal Price, string Source)? OwnPrice(AppDatabase db, Customer customer, Service service, Item item, Currency currency, DateTime? asOf, decimal corePrice) =>
        CustomerExtensions.PriceOf(TenantOf(db, customer),
            new PriceQuestion(customer, service, item, currency ?? customer?.Currency, (asOf ?? Clock.Today).Date, corePrice));

    public static (decimal Price, decimal? ListPrice, string Source) GetItemPriceWithSource(AppDatabase db, Customer customer, Item item, Currency currency = null, DateTime? asOf = null, decimal quantity = 1m)
    {
        var hit = FindItemPriceWithSource(db, customer, item, currency, asOf, quantity);
        if (hit == null)
        {
            var cur = (currency ?? customer?.Currency)?.Code ?? "-";
            throw new BusinessException($"Item '{H(item?.Name)}' has no price in price list for customer '{H(customer?.Company?.Name)}' ({H(cur)}).");
        }
        return hit.Value;
    }

    public static (decimal Price, decimal? ListPrice, string Source) GetServicePriceWithSource(AppDatabase db, Customer customer, Service service, Currency currency = null, DateTime? asOf = null, decimal quantity = 1m)
    {
        var hit = FindServicePriceWithSource(db, customer, service, currency, asOf, quantity);
        if (hit == null)
        {
            var cur = (currency ?? customer?.Currency)?.Code ?? "-";
            throw new BusinessException($"Service '{H(service?.Name)}' has no price in price list for customer '{H(customer?.Company?.Name)}' ({H(cur)}).");
        }
        return hit.Value;
    }

    public static (decimal price, decimal discountAmount, decimal discountPercent) GetItemPriceAndDiscountValues(AppDatabase db, Customer customer, Item item, Currency currency = null)
    {
        var hit = GetItemPriceWithSource(db, customer, item, currency);
        return (hit.Price, 0m, 0m);
    }

    public static decimal? TryServicePrice(AppDatabase db, Customer customer, Service service, Currency currency = null)
    {
        if (customer == null || service == null)
            return null;
        return FindServicePriceWithSource(db, customer, service, currency)?.Price;
    }

    public static (decimal price, decimal discountAmount, decimal discountPercent) GetServicePriceAndDiscountValues(AppDatabase db, Customer customer, Service service, Currency currency = null)
    {
        var hit = GetServicePriceWithSource(db, customer, service, currency);
        return (hit.Price, 0m, 0m);
    }

    private static PriceListItem BestItemRow(AppDatabase db, Guid priceListId, Guid itemId, decimal quantity) =>
        db.PriceListItemSet
            .Where(i => i.PriceList.Id == priceListId && i.Item != null && i.Item.Id == itemId)
            .ToList()
            .Where(i => !i.MinQuantity.HasValue || i.MinQuantity.Value <= quantity)
            .OrderByDescending(i => i.MinQuantity ?? 0m)
            .ThenBy(i => i.Price)
            .ThenBy(i => i.Id)
            .FirstOrDefault();

    private static PriceListItem BestServiceRow(AppDatabase db, Guid priceListId, Guid serviceId, decimal quantity) =>
        db.PriceListItemSet
            .Where(i => i.PriceList.Id == priceListId && i.Service != null && i.Service.Id == serviceId)
            .ToList()
            .Where(i => !i.MinQuantity.HasValue || i.MinQuantity.Value <= quantity)
            .OrderByDescending(i => i.MinQuantity ?? 0m)
            .ThenBy(i => i.Price)
            .ThenBy(i => i.Id)
            .FirstOrDefault();

    private static PriceOffer MakeIndividualOffer(CustomerIndividualPrice ind, decimal? bestListPrice)
    {
        if (ind.Price.HasValue)
            return new PriceOffer(1L, App.Translations.IndividualPriceSource, ind.Price.Value, bestListPrice, null, null, null, ind, ind.Service, ind.Item);
        if (ind.DiscountPercent.HasValue && bestListPrice.HasValue)
        {
            var discounted = Math.Max(0m, Math.Round(bestListPrice.Value * (100m - ind.DiscountPercent.Value) / 100m, 2, MidpointRounding.AwayFromZero));
            return new PriceOffer(1L, App.Translations.IndividualPriceSource, discounted, bestListPrice.Value, ind.DiscountPercent.Value, null, null, ind, ind.Service, ind.Item);
        }
        return null;
    }

    private static bool Usable(Tenant listTenant, Tenant tenant) =>
        TenantContext.Same(listTenant, tenant);

    private static string H(string text) => System.Net.WebUtility.HtmlEncode(text ?? "");

    public static Tenant TenantOf(AppDatabase db, Customer customer) => customer?.Company?.Tenant;

    public static CustomerServicePriceList DefaultServicePriceList(AppDatabase db, Customer customer) =>
        DefaultServicePriceListOf(db, TenantOf(db, customer), customer?.Currency?.Id);

    public static CustomerServicePriceList DefaultServicePriceListOf(AppDatabase db, Tenant tenant, Guid? currencyId)
    {
        var defaults = Scope.Stamped(tenant, db.CustomerServicePriceListSet).Where(l => l.IsDefault).ToList();
        bool SameCurrency(CustomerServicePriceList l) => currencyId != null && l.Currency != null && l.Currency.Id == currencyId;
        bool NoCurrency(CustomerServicePriceList l) => l.Currency == null;
        return defaults.FirstOrDefault(SameCurrency)
            ?? defaults.FirstOrDefault(NoCurrency);
    }

    public static List<CustomerServicePriceList> OtherDefaults(AppDatabase db, CustomerServicePriceList list)
    {
        var currencyId = list.Currency?.Id;
        return Scope.Stamped(list.Tenant, db.CustomerServicePriceListSet)
            .Where(l => l.IsDefault && l.Id != list.Id).ToList()
            .Where(l => l.Currency?.Id == currencyId).ToList();
    }

    public static CustomerItemPriceList DefaultItemPriceList(AppDatabase db, Customer customer) =>
        DefaultItemPriceListOf(db, TenantOf(db, customer));

    public static CustomerItemPriceList DefaultItemPriceListOf(AppDatabase db, Tenant tenant) =>
        Scope.Stamped(tenant, db.CustomerItemPriceListSet).Where(l => l.IsDefault).FirstOrDefault();
}
