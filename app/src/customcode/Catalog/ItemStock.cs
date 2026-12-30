namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class ItemStock
{

    public sealed record Share(string Warehouse, decimal Quantity, int Percent)
    {
        public string Label => $"{Warehouse} ({Quantity:#,##0.##} ks, {Percent} %)";
    }

    private static readonly string[] Palette = { "#0f2044", "#1a3a6e", "#3a5a96", "#5b7bb8", "#7a9ad0", "#a0bce0", "#c5d6ec", "#e0e8f5" };

    private static IEnumerable<InventoryItem> Rows(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item) =>
        item != null && TenantModules.Enabled(db, ctx, TenantModules.Warehouse)
            ? item.InventoryItems ?? Enumerable.Empty<InventoryItem>()
            : Enumerable.Empty<InventoryItem>();

    public static decimal Total(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item) => Rows(db, ctx, item).Sum(i => i.QuantityAvailable + i.QuantityReserved);

    public static int WarehouseCount(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item) => Rows(db, ctx, item).Select(i => i.Warehouse).Distinct().Count();

    public static string TotalCaption(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item)
    {
        var count = WarehouseCount(db, ctx, item);
        return $"across {count} {(count == 1 ? "warehouse" : "warehouses")}";
    }

    public static decimal Available(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item) => Rows(db, ctx, item).Sum(i => i.QuantityAvailable);

    public static string AvailableCaption(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item)
    {
        var total = Total(db, ctx, item);
        var percent = total > 0 ? (int)Math.Round(Available(db, ctx, item) / total * 100) : 0;
        return $"{percent} % of stock";
    }

    public static decimal Reserved(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item) => Rows(db, ctx, item).Sum(i => i.QuantityReserved);

    public static string ReservedCaption(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item)
    {
        var count = Rows(db, ctx, item)
            .SelectMany(i => i.StockIssueItemAllocations)
            .Select(a => a.StockIssueItem?.StockIssue?.Order?.Id)
            .Where(id => id.HasValue)
            .Distinct()
            .Count();
        return $"for {count} {(count == 1 ? "order" : "orders")}";
    }

    public static int InTransit(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item) => Rows(db, ctx, item).Count(i => i.Status == InventoryItemStatus.INCOMING);

    public static string Pieces(decimal quantity) => $"{quantity:#,##0.##} ks";

    public static List<Share> Distribution(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item)
    {
        var groups = Rows(db, ctx, item)
            .GroupBy(i => i.Warehouse)
            .Select(g => new { Warehouse = g.Key, Quantity = g.Sum(x => x.QuantityAvailable + x.QuantityReserved) })
            .Where(x => x.Quantity > 0)
            .OrderByDescending(x => x.Quantity)
            .ToList();
        var total = groups.Sum(x => x.Quantity);
        if (total <= 0)
            return new List<Share>();
        return groups.Select(x => new Share(x.Warehouse?.Name ?? "", x.Quantity, (int)Math.Round(x.Quantity / total * 100))).ToList();
    }

    public static string Color(int index) => Palette[index % Palette.Length];

    public static bool MayAddStock(AppDatabase db, IBusinessContext<UserProfile> ctx, Item item, InventoryItem stock) =>
        item != null && stock != null && TenantModules.Enabled(db, ctx, TenantModules.Warehouse) && Access.CanWrite(ctx, db)
        && Scope.Belongs(db, ctx, item) && (stock.StockReceiptItem == null || Scope.CanView(db, ctx, stock.StockReceiptItem.StockReceipt))
        && StockRows.AddsNoAllocations(db, stock);
}
