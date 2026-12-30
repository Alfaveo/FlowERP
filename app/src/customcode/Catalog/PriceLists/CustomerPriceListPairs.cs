namespace FlowERP;

public static class CustomerPriceListPairs
{

    public static bool ShowsItems(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        TenantModules.IsOn(db, ctx, TenantModules.Goods);

    public static CustomerItemPriceList ItemListOf(AppDatabase db, IBusinessContext<UserProfile> ctx, CustomerServicePriceList list)
    {
        if (list == null) return null;
        var pair = Pairs(db, ctx).FirstOrDefault(p => p.Value == list.Id);
        if (pair.Value != list.Id) return null;
        var item = db.CustomerItemPriceListSet.FirstOrDefault(l => l.Id == pair.Key);
        return Scope.CanView(db, ctx, item) ? item : null;
    }

    public static CustomerServicePriceList ServiceListOf(AppDatabase db, IBusinessContext<UserProfile> ctx, CustomerItemPriceList list)
    {
        if (list == null) return null;
        var pairs = Pairs(db, ctx);
        if (!pairs.TryGetValue(list.Id, out var serviceId)) return null;
        var service = db.CustomerServicePriceListSet.FirstOrDefault(l => l.Id == serviceId);
        return Scope.CanView(db, ctx, service) ? service : null;
    }

    static Dictionary<Guid, Guid> Pairs(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var pairs = new Dictionary<Guid, Guid>();
        var tenant = TenantContext.Current(db, ctx);
        var defaultItem = PricingQuery.DefaultItemPriceListOf(db, tenant);
        var defaultService = PricingQuery.DefaultServicePriceListOf(db, tenant, Currencies.DefaultOf(db, tenant)?.Id);
        if (defaultItem != null && defaultService != null)
            pairs[defaultItem.Id] = defaultService.Id;

        var items = Scope.Of(db, ctx, db.CustomerItemPriceListSet).Where(l => !l.IsDefault).Select(l => l.Id).ToList();
        var services = Scope.Of(db, ctx, db.CustomerServicePriceListSet).Where(l => !l.IsDefault).Select(l => l.Id).ToList();
        var links = Scope.Customers(db, ctx, db.CustomerSet)
            .Where(c => c.ItemPriceList != null || c.ServicePriceList != null)
            .Select(c => new
            {
                Item = c.ItemPriceList == null ? (Guid?)null : c.ItemPriceList.Id,
                Service = c.ServicePriceList == null ? (Guid?)null : c.ServicePriceList.Id,
            })
            .ToList();
        foreach (var item in items)
        {
            var withItem = links.Where(l => l.Item == item).Select(l => l.Service).Distinct().ToList();
            if (withItem.Count != 1 || withItem[0] is not Guid service || !services.Contains(service)) continue;
            if (links.Any(l => l.Service == service && l.Item != item)) continue;
            pairs[item] = service;
        }
        return pairs;
    }
}
