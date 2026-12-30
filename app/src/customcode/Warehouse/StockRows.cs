namespace FlowERP;

public static class StockRows
{

    public static bool MayAddBillOfMaterialsInput(AppDatabase db, IBusinessContext<UserProfile> ctx, BillOfMaterials billOfMaterials, BillOfMaterialsInput input) =>
        input != null && TenantModules.Enabled(db, ctx, TenantModules.Production) && Scope.Belongs(db, ctx, billOfMaterials, input.Item);

    public static bool MayAddBillOfMaterialsOutput(AppDatabase db, IBusinessContext<UserProfile> ctx, BillOfMaterials billOfMaterials, BillOfMaterialsOutput output) =>
        output != null && TenantModules.Enabled(db, ctx, TenantModules.Production) && Scope.Belongs(db, ctx, billOfMaterials, output.Item);

    public static bool MayAddInventoryItem(AppDatabase db, IBusinessContext<UserProfile> ctx, InventoryItem stock) =>
        stock != null && TenantModules.Enabled(db, ctx, TenantModules.Warehouse) && Access.CanWrite(ctx, db)
        && Scope.Belongs(db, ctx, stock.Item, stock.Warehouse) && (stock.StockReceiptItem == null || Scope.CanView(db, ctx, stock.StockReceiptItem.StockReceipt))
        && AddsNoAllocations(db, stock);

    public static bool AddsNoAllocations(AppDatabase db, InventoryItem stock) =>
        stock == null || (Compositions.AddsNone(db, stock, stock.StockIssueItemAllocations, "InventoryItem")
                          && Compositions.AddsNone(db, stock, stock._StockTransferItemAllocations, "InventoryItem"));

    public static bool MayAddStockReceiptItem(AppDatabase db, IBusinessContext<UserProfile> ctx, StockReceipt receipt, StockReceiptItem line) =>
        line != null && TenantModules.Enabled(db, ctx, TenantModules.Warehouse) && Access.CanWrite(ctx, db)
        && Scope.KeepsReferences(db, line, TenantContext.Current(db, ctx)) && Scope.CanView(db, ctx, receipt)
        && Compositions.AddsOnly(db, line, line.InventoryItems, "StockReceiptItem", stock => MayAddInventoryItem(db, ctx, stock));

    public static bool MayAddStockIssueItem(AppDatabase db, IBusinessContext<UserProfile> ctx, StockIssue issue, StockIssueItem line) =>
        line != null && TenantModules.Enabled(db, ctx, TenantModules.Warehouse) && Access.CanWrite(ctx, db)
        && Scope.KeepsReferences(db, line, TenantContext.Current(db, ctx))
        && Compositions.AddsNone(db, line, line.Allocations, "StockIssueItem");

    public static bool MayAddStockTransferItem(AppDatabase db, IBusinessContext<UserProfile> ctx, StockTransfer transfer, StockTransferItem line) =>
        line != null && TenantModules.Enabled(db, ctx, TenantModules.Warehouse) && Access.CanWrite(ctx, db)
        && Scope.Belongs(db, ctx, transfer) && Scope.KeepsReferences(db, line, TenantContext.Current(db, ctx))
        && Compositions.AddsNone(db, line, line.Allocations, "StockTransferItem");

    public static bool MayAddStockIssue(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrder order, StockIssue issue) =>
        issue != null && TenantModules.Enabled(db, ctx, TenantModules.Warehouse) && Scope.MayWrite(db, ctx, issue)
        && Scope.CanChangeLine(db, ctx, issue.Order) && Scope.Belongs(db, ctx, issue.Customer) && Scope.KeepsLinks(db, issue, "ProductionOrder")
        && Compositions.AddsOnly(db, issue, issue.Items, "StockIssue", line => MayAddStockIssueItem(db, ctx, issue, line));
}
