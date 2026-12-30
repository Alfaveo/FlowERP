namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public sealed class WarehouseOverview
{
    public static bool CanSee(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        TenantModules.Enabled(db, ctx, TenantModules.Warehouse) && Access.Can(ctx, db, Permission.WarehouseView);

    public static WarehouseOverview Page(AppDatabase db, IBusinessContext<UserProfile> ctx, long days = 30)
    {
        if (!CanSee(db, ctx)) return new WarehouseOverview();
        var tenant = TenantContext.Current(db, ctx);
        var period = new OperationsPeriod(days);
        return FinanceQuery.Cached(db, $"warehouse-overview:{tenant.Id}:{ctx.User?.Id}:{period.Days}", () => Build(db, ctx, tenant, period));
    }

    public sealed class Shortage
    {
        public Item Item;
        public decimal Missing, Free, Incoming;
        public string OnWay => $"{Incoming:0.#####} {Unit}".Trim();
        public string Remaining => $"{Math.Max(0m, Missing - Free - Incoming):0.#####} {Unit}".Trim();
        public string Unit;
        public int Orders, Issues;
        public string Quantity => $"{Missing:0.#####} {Unit}".Trim();
        public string Available => $"{Free:0.#####} {Unit}".Trim();
    }
    public sealed class Balance
    {
        public Warehouse Warehouse;
        public decimal Free, Reserved, Incoming;
        public string Unit;
        public string Qty(decimal value) => $"{value:0.#####} {Unit}".Trim();
    }

    public OperationsPeriod Window = new(30);
    public OperationsAdvice Advice = new(Advisors.Warehouse, 30, null);
    public readonly List<StockIssue> Created = new();
    public readonly List<StockReceipt> Arrivals = new();
    public int NewIssues => Created.Count(i => i.DateCreated >= Window.Start);
    public int NewReceipts => Arrivals.Count(i => i.DateCreated >= Window.Start);
    public int OldReceipts => Receipts.Count(i => i.DateCreated.Date < Clock.Today.AddDays(-7));
    public int Coverable => Items.Values.Count(i => i.Free >= i.Missing);
    public int AfterReceipt => Items.Count - Coverable - Uncovered;
    public int Uncovered => Items.Values.Count(i => i.Free + i.Incoming < i.Missing);
    public string Verdict => string.Format(App.Translations.WovVerdict, Window.Days, Created.Count - NewIssues,
        NewIssues, Arrivals.Count - NewReceipts, NewReceipts);
    public string Supply => string.Format(App.Translations.WovSupply, Coverable, AfterReceipt, Uncovered);
    public string Stale => string.Format(App.Translations.WovStale, OldReceipts);
    private string Url => Fin.Relative(App.Urls.Pages.WarehouseOverview.Generate()) + "?Days=" + Window.Days;
    public List<decimal> Series(bool prior) => Window.Series(Created.Select(i => i.DateCreated), prior);
    public IQueryable<StockReceipt> ReceiptRows(string view) =>
        Receipts.Where(i => view != "stale" || i.DateCreated.Date < Clock.Today.AddDays(-7)).AsQueryable();
    public IQueryable<Item> SupplyRows(string view) => Missing().Where(i => view == "coverable" ? Items[i.Id].Free >= Items[i.Id].Missing
        : view == "incoming" ? Items[i.Id].Free < Items[i.Id].Missing && Items[i.Id].Free + Items[i.Id].Incoming >= Items[i.Id].Missing
        : view != "uncovered" || Items[i.Id].Free + Items[i.Id].Incoming < Items[i.Id].Missing);

    private DeliveryCoverage coverage = new();
    public int Ready => coverage.Ready.Count;
    public int CheckCount => coverage.Check.Count;
    public int Waiting => shortages.Count;
    public int Blocked => shortages.Select(s => s.Order.Id).Distinct().Count();
    public string Impact => string.Format(App.Translations.WovBlocked, Blocked);
    public string Focus => Waiting + coverage.Check.Count > 0 ? App.Translations.OvReview : App.Translations.WovClear;
    public string Stock => string.Format(App.Translations.WovFree, Items.Values.Count(i => i.Free > 0));
    private readonly List<StockIssue> shortages = new();
    public readonly Dictionary<Guid, Shortage> Items = new();
    public readonly Dictionary<Guid, string> Reasons = new(), Steps = new();
    public readonly List<StockReceipt> Receipts = new();
    private readonly Dictionary<Guid, List<Balance>> balances = new();
    public IQueryable<Item> Missing() => Items.Values.OrderByDescending(i => i.Orders).ThenByDescending(i => i.Issues)
        .ThenBy(i => i.Item.Name).Select(i => i.Item).AsQueryable();
    public IQueryable<StockIssue> Issues(string view, string item)
    {
        if (view == "ready") return coverage.Ready.AsQueryable();
        if (view == "waiting") return shortages.AsQueryable();
        if (view == "stock") return coverage.Gaps.Values.Where(g => g.Line.Item?.Id.ToString() == item)
            .Select(g => g.Issue).Distinct().AsQueryable();
        if (view == "check") return coverage.Check.AsQueryable();
        return coverage.Check.Concat(shortages).Distinct().Take(5).AsQueryable();
    }
    public string Title(string item) => Guid.TryParse(item, out var id) && Items.TryGetValue(id, out var shortage)
        ? shortage.Item.Name + " · " + shortage.Quantity : App.Translations.OvUnavailable;
    public List<Balance> StockOf(string item) => Guid.TryParse(item, out var id) && balances.TryGetValue(id, out var list) ? list : new();
    public IQueryable<Warehouse> Locations(string item) => StockOf(item).Select(b => b.Warehouse).AsQueryable();
    public Balance At(string item, Guid warehouse) => StockOf(item).First(b => b.Warehouse.Id == warehouse);
    public string Receipt(StockReceipt row) => string.Join(", ", row.Items.Select(i => $"{i.Name} · {i.Quantity:0.#####} {i.Unit?.Symbol}"));

    private static WarehouseOverview Build(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, OperationsPeriod period)
    {
        var r = new WarehouseOverview { Window = period, coverage = DeliveryCoverage.Read(db, ctx) };
        var gaps = r.coverage.Gaps.Values;
        var ids = gaps.Where(g => g.Line.Item != null).Select(g => g.Line.Item.Id).Distinct().ToList();
        var inventory = Scope.InventoryItems(db, ctx, db.InventoryItemSet).Where(i => ids.Contains(i.Item.Id)
            && (i.Status == InventoryItemStatus.STOCKED || i.Status == InventoryItemStatus.INCOMING))
            .Include(i => i.Item).Include(i => i.Warehouse).ToList().ToLookup(i => i.Item.Id);
        foreach (var group in gaps.Where(g => g.Line.Item != null).GroupBy(g => g.Line.Item.Id))
        {
            var first = group.First();
            var stock = inventory[group.Key].GroupBy(i => i.Warehouse.Id).Select(g => new Balance {
                Warehouse = g.First().Warehouse, Unit = first.Unit,
                Free = g.Where(i => i.Status == InventoryItemStatus.STOCKED).Sum(i => i.QuantityAvailable),
                Reserved = g.Where(i => i.Status == InventoryItemStatus.STOCKED).Sum(i => i.QuantityReserved),
                Incoming = g.Where(i => i.Status == InventoryItemStatus.INCOMING).Sum(i => i.InitialQuantity)
            }).OrderByDescending(b => b.Free).ToList();
            r.balances[group.Key] = stock;
            r.Items[group.Key] = new Shortage { Item = first.Line.Item, Unit = first.Unit, Missing = group.Sum(g => g.Missing),
                Issues = group.Select(g => g.Issue.Id).Distinct().Count(), Orders = group.Select(g => g.Issue.Order.Id).Distinct().Count(),
                Free = stock.Sum(b => b.Free), Incoming = stock.Sum(b => b.Incoming) };
        }
        bool purchasing = PurchaseOverview.CanSee(db, ctx), production = ProductionOverview.CanSee(db, ctx);
        string Route(QueueReservationItem q)
        {
            if (purchasing && q.Reservation.Type == QueueReservationType.PURCHASE)
            {
                if (q.Status == QueueReservationItemStatus.NEW) return App.Translations.WovBuy;
                var po = q.PurchaseOrderItem?.Order;
                if (po?.Tenant == tenant && po.Status != PurchaseOrderStatus.CANCELLED) return po.Number + " · " + po.Status?.Name;
                return App.Translations.WovLink;
            }
            if (production && q.Reservation.Type == QueueReservationType.PRODUCTION)
            {
                if (q.Status == QueueReservationItemStatus.NEW) return App.Translations.WovMake;
                var mo = q.ProductionOrderItem?.Order;
                if (mo?.Tenant == tenant) return mo.Number + " · " + mo.Status?.Name;
                return App.Translations.WovLink;
            }
            return "";
        }
        foreach (var group in gaps.GroupBy(g => g.Issue.Id).OrderByDescending(g => g.Any(x =>
            x.Line.Item != null && r.Items[x.Line.Item.Id].Free > 0)).ThenBy(g => g.Count()).ThenBy(g => g.First().Issue.Number))
        {
            var issue = group.First().Issue;
            r.shortages.Add(issue);
            r.Reasons[issue.Id] = string.Join(", ", group.Select(g => g.Label));
            var steps = group.SelectMany(g => g.Links).Select(Route).Where(s => s != "").Distinct().ToList();
            if (group.Count() == 1) steps.Insert(0, App.Translations.WovLast);
            if (group.Any(g => g.Line.Item != null && r.Items[g.Line.Item.Id].Free > 0)) steps.Insert(0, App.Translations.WovAllocate);
            if (group.Any(g => g.Links.Count == 0)) steps.Add(App.Translations.WovLink);
            r.Steps[issue.Id] = string.Join(" · ", steps);
        }
        foreach (var issue in r.coverage.Check)
            r.Steps[issue.Id] = App.Translations.WovCheck + " " + r.Steps.GetValueOrDefault(issue.Id);
        foreach (var issue in r.coverage.Ready) r.Steps[issue.Id] = App.Translations.WovIssue;
        r.Receipts.AddRange(Scope.StockReceipts(db, ctx, db.StockReceiptSet).Where(s => s.Status == WarehouseDocumentStatus.RESERVED)
            .Include(s => s.Items).ThenInclude(i => i.Unit).OrderBy(s => s.DateCreated).ToList());
        var from = period.Previous;
        var until = period.Until;
        r.Created.AddRange(Scope.StockIssues(db, ctx, db.StockIssueSet)
            .Where(s => s.DateCreated >= from && s.DateCreated < until && s.Status != WarehouseDocumentStatus.CANCELED
                && s.Order.Sale.Tenant == tenant && s.Order.Sale.Status != SaleStatus.CANCELED)
            .OrderByDescending(s => s.DateCreated).ToList());
        r.Arrivals.AddRange(Scope.StockReceipts(db, ctx, db.StockReceiptSet)
            .Where(s => s.DateCreated >= from && s.DateCreated < until && s.Status != WarehouseDocumentStatus.CANCELED)
            .OrderByDescending(s => s.DateCreated).ToList());
        r.Advice = new OperationsAdvice(Advisors.Warehouse, period.Days,
            r.Created.Count + r.Arrivals.Count + r.Waiting + r.Ready + r.CheckCount + r.Receipts.Count == 0 ? null : new() {
                ["issuesCreated"] = r.NewIssues, ["previousIssuesCreated"] = r.Created.Count - r.NewIssues,
                ["receiptsCreated"] = r.NewReceipts, ["previousReceiptsCreated"] = r.Arrivals.Count - r.NewReceipts,
                ["blockedOrders"] = r.Blocked, ["readyIssues"] = r.Ready, ["inconsistentIssues"] = r.CheckCount,
                ["itemsWithEnoughFreeStock"] = r.Coverable, ["itemsShortEvenWithIncoming"] = r.Uncovered,
                ["oldReservedReceipts"] = r.OldReceipts
            });
        return r;
    }

    public object Summary() => new {
        Screen = "WarehouseOverview", Url, Days = Window.Days, From = Window.Start, Through = Window.Until.AddDays(-1), Verdict, AsOf = Clock.Today,
        Ready, Waiting, Blocked, MissingItems = Items.Count, ExpectedReceipts = Receipts.Count, CheckStatus = coverage.Check.Count,
        CreatedIssues = NewIssues, PreviousIssues = Created.Count - NewIssues,
        CreatedReceipts = NewReceipts, PreviousReceipts = Arrivals.Count - NewReceipts, HistoryUrl = Url + "&View=history",
        Coverable, AfterReceipt, Uncovered, OldReceipts, IncomingUrl = Url + "&View=incoming",
        CoverableUrl = Url + "&View=coverable", UncoveredUrl = Url + "&View=uncovered",
        OldReceiptsUrl = Url + "&View=stale",
        Shortages = Missing().Take(20).ToList().Select(i => new { i.Name, Items[i.Id].Missing, Items[i.Id].Unit, Items[i.Id].Orders,
            Items[i.Id].Free, Items[i.Id].Incoming, Remaining = Math.Max(0m, Items[i.Id].Missing - Items[i.Id].Free - Items[i.Id].Incoming),
            Url = Url + "&View=stock&Item=" + i.Id }),
        Priorities = Issues("", "").ToList().Select(i => new { i.Number, Missing = Reasons.GetValueOrDefault(i.Id), Step = Steps[i.Id],
            Url = Fin.Relative(App.Urls.Pages.Stock_Issue_detail.Generate(i.Id)) })
    };
}
