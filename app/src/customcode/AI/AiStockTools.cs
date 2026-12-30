namespace FlowERP;

using System.Linq;

public static class AiStockTools
{

    public static bool Warehouse(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        AiTools.CanRead(db, ctx) && TenantModules.Enabled(db, ctx, TenantModules.Warehouse);

    public static bool WarehouseEdit(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        AiTools.CanEdit(db, ctx) && TenantModules.Enabled(db, ctx, TenantModules.Warehouse);

    public static bool Production(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        AiTools.CanRead(db, ctx) && TenantModules.Enabled(db, ctx, TenantModules.Production);

    public static bool ProductionEdit(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        AiTools.CanEdit(db, ctx) && TenantModules.Enabled(db, ctx, TenantModules.Production);

    public static bool ProductionPlan(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        ProductionEdit(db, ctx) && Access.Can(ctx, db, Permission.ProductionPlan);

    public static IQueryable<StockIssueItem> StockIssueItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<StockIssueItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(x => false) : set.Where(x => x.StockIssue.Order != null && x.StockIssue.Order.Tenant == t);
    }

    public static IQueryable<StockTransferItem> StockTransferItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<StockTransferItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(x => false) : set.Where(x => x.StockTransfer.Tenant == t && x.Item.Tenant == t);
    }

    public static IQueryable<ProductionOrderItem> ProductionOrderItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<ProductionOrderItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(x => false) : set.Where(x => x.Order.Tenant == t);
    }

    public static IQueryable<SalesDeliveryNoteItem> DeliveryNoteItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<SalesDeliveryNoteItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(x => false) : set.Where(x => x.DeliveryNote.Tenant == t);
    }
}
