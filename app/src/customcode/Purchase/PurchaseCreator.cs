namespace FlowERP;

public class PurchaseCreator
{

    public static Supplier GetBestSupplierForItem(AppDatabase db, Tenant tenant, Item item)
    {
        Supplier bestSupplier = null;
        decimal bestPrice = decimal.MaxValue;

        foreach (var pl in Scope.OfTenant(db, tenant, db.SupplierPriceListSet))
        {
            var priceItem = pl.Items.FirstOrDefault(pi => pi.Item.Id == item.Id);
            if (priceItem == null) continue;

            var price = priceItem.Price * (1 - pl.Supplier.DefaultDiscountPercent / 100);
            if (price < bestPrice)
            {
                bestPrice = price;
                bestSupplier = pl.Supplier;
            }
        }

        return bestSupplier;
    }

    public static decimal GetBestSupplierPriceForItem(AppDatabase db, Tenant tenant, Item item)
    {
        var bestSupplier = GetBestSupplierForItem(db, tenant, item);
        if (bestSupplier == null) return 0m;
        return GetSupplierPriceForItem(db, bestSupplier, item);
    }

    private static decimal GetSupplierPriceForItem(AppDatabase db, Supplier supplier, Item item)
    {
        var priceList = db.SupplierPriceListSet
            .FirstOrDefault(pl => pl.Supplier == supplier &&
                                  pl.Items.Any(pi => pi.Item == item));

        if (priceList == null) return 0m;

        var priceItem = priceList.Items.FirstOrDefault(pi => pi.Item.Id == item.Id);
        return priceItem == null ? 0m : priceItem.Price * (1 - supplier.DefaultDiscountPercent / 100);
    }
}
