namespace FlowERP;

using System.Linq;

public static class GoodsSales
{

    public static bool Sells(Tenant documentTenant, Sale sale)
    {
        var tenant = documentTenant ?? sale?.Tenant;
        return tenant != null && TenantModules.Parse(tenant.Modules).Contains(TenantModules.Warehouse);
    }

    public static bool Sells(SalesOffer offer) => offer != null && Sells(offer.Tenant, offer.Sale);

    public static bool Sells(SalesOrder order) => order != null && Sells(order.Tenant, order.Sale);

    public static bool Sells(SaleBuilder builder) => builder != null && Sells(builder.Tenant ?? builder.Customer?.Company?.Tenant, null);

    public static bool HasGoods(SalesOffer offer) => offer?.Items != null && offer.Items.Any(i => i.Item != null);

    public static bool HasGoods(SalesOrder order) => order?.Items != null && order.Items.Any(i => i.Item != null);

    public static void Require(bool goods, bool sells, string what)
    {
        if (!goods || sells)
            return;
        App.Log.Warning($"[Modules] {what}: goods refused, the company has no module warehouse.");
        throw new BusinessException(App.Translations.MsgSalesGoodsNeedWarehouse);
    }

    public static void RequireForOffer(SalesOffer offer) => Require(HasGoods(offer), Sells(offer), $"offer {offer?.Number}");

    public static void RequireForOrder(SalesOrder order, bool awaitingStock) =>
        Require(awaitingStock || HasGoods(order), Sells(order), $"order {order?.Number}{(awaitingStock ? " (awaiting stock)" : "")}");

    public static bool LineAllowed(AppDatabase db, SalesOfferItem line) =>
        line == null || line.Item == null || Sells(line.Offer) || Scope.HoldsStored(db, line, "Item");

    public static bool LineAllowed(AppDatabase db, SalesOrderItem line) =>
        line == null || line.Item == null || Sells(line.Order) || Scope.HoldsStored(db, line, "Item");

    public static bool LineAllowed(AppDatabase db, SalesEnquiryItem line) =>
        line == null || line.Item == null || Sells(line.Enquiry?.Tenant, line.Enquiry?.Sale) || Scope.HoldsStored(db, line, "Item");

    public static bool LineAllowed(AppDatabase db, OutgoingInvoiceItem line) =>
        line == null || line.Item == null || Sells(line.Invoice?.Tenant, null) || Scope.HoldsStored(db, line, "Item");

    public static bool MayConfirm(SalesOffer offer) => !HasGoods(offer) || Sells(offer);

    public static bool MayConfirm(SalesOrder order) => !HasGoods(order) || Sells(order);

    public static bool MayAwaitStock(SalesOrder order) => Sells(order);
}
