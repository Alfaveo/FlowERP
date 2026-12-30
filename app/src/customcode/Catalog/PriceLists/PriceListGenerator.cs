namespace FlowERP;

public static class PriceListGenerator
{
    public static void GenerateCustomerItemPriceListItems(AppDatabase db, CustomerItemPriceList list)
    {
        if (list.IsDefault || !TakesOrigin(list.Type)) return;
        var origin = list.OriginPriceList ?? DefaultOrigin(db, list);
        if (origin == null) return;
        foreach (var line in origin.Items.Where(o => !list.Items.Select(i => i.Item).Contains(o.Item)))
        {
            var (price, discount, amount) = Derived(line.Price, list.Type, list.DiscountPercent);
            list.Items.Add(new CustomerItemPriceListItem
            {
                Item = line.Item, Name = line.Item.Name, Price = price, DiscountPercent = discount, DiscountAmount = amount, PriceList = list,
            });
        }
    }

    public static void GenerateCustomerServicePriceListItems(AppDatabase db, CustomerServicePriceList list)
    {
        if (list.IsDefault || !TakesOrigin(list.Type)) return;
        var origin = list.OriginPriceList ?? DefaultOrigin(db, list);
        if (origin == null) return;
        foreach (var line in origin.Items.Where(o => !list.Items.Select(i => i.Service).Contains(o.Service)))
        {
            var (price, discount, amount) = Derived(line.Price, list.Type, list.DiscountPercent);
            list.Items.Add(new CustomerServicePriceListItem
            {
                Service = line.Service, Name = line.Service.Name, Price = price, DiscountPercent = discount, DiscountAmount = amount, PriceList = list,
            });
        }
    }

    private static bool TakesOrigin(PriceListType type) => type == PriceListType.ITEM_FIXED || type == PriceListType.ITEM_PERCENTAGE;

    private static (decimal price, decimal discount, decimal amount) Derived(decimal originPrice, PriceListType type, decimal discount)
    {
        if (type != PriceListType.ITEM_PERCENTAGE) return (originPrice, 0, 0);
        var price = originPrice * ((100 - discount) / 100);
        return (price, discount, originPrice - price);
    }

    private static CustomerItemPriceList DefaultOrigin(AppDatabase db, CustomerItemPriceList list) =>
        PricingQuery.DefaultItemPriceListOf(db, list.Tenant ?? TenantContext.Current(db));

    private static CustomerServicePriceList DefaultOrigin(AppDatabase db, CustomerServicePriceList list) =>
        PricingQuery.DefaultServicePriceListOf(db, list.Tenant ?? TenantContext.Current(db), list.Currency?.Id);
}
