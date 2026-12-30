namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public sealed class DeliveryCoverage
{
    internal sealed class Gap
    {
        public StockIssue Issue;
        public StockIssueItem Line;
        public decimal Missing;
        public List<QueueReservationItem> Links = new();
        public bool Collision;
        public string Unit => Line.Item?.UnitOfMeasure?.Symbol ?? Line.Item?.UnitOfMeasure?.Name ?? "";
        public string Quantity => $"{Missing:0.#####} {Unit}".Trim();
        public string Label => (Line.Item?.Name ?? Line.Name) + " · " + Quantity;
    }

    internal readonly List<StockIssue> Ready = new(), Check = new();
    internal readonly Dictionary<Guid, Gap> Gaps = new();
    internal readonly Dictionary<Guid, string> Reasons = new();
    internal readonly List<SalesOrder> Risks = new(), Undated = new();
    internal bool Sales;
    public static string Day(DateTime? date) => date?.ToString("d.M.yyyy") ?? "–";
    internal IEnumerable<QueueReservationItem> Pending(QueueReservationType type) =>
        Gaps.Values.SelectMany(g => g.Links).Where(q => q.Status == QueueReservationItemStatus.NEW && q.Reservation.Type == type);

    internal static DeliveryCoverage Read(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = TenantContext.Current(db, ctx);
        if (tenant == null || !TenantModules.Enabled(db, ctx, TenantModules.Warehouse)
            || !(WarehouseOverview.CanSee(db, ctx) || ProductionOverview.CanSee(db, ctx) || PurchaseOverview.CanSee(db, ctx)))
            return new DeliveryCoverage();
        return FinanceQuery.Cached(db, $"coverage:{tenant.Id}:{ctx.User?.Id}", () => Build(db, ctx, tenant));
    }

    private static DeliveryCoverage Build(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        var r = new DeliveryCoverage { Sales = SalesOverview.CanSee(db, ctx) };
        var production = ProductionOverview.CanSee(db, ctx);
        var issues = Scope.StockIssues(db, ctx, db.StockIssueSet)
            .Where(s => (s.Status == WarehouseDocumentStatus.RESERVED || s.Status == WarehouseDocumentStatus.AWAITING_STOCK)
                && (s.Order.Status == SalesOrderStatus.CONFIRMED || s.Order.Status == SalesOrderStatus.AWAITING_STOCK)
                && s.Order.Sale.Tenant == tenant && s.Order.Sale.Status != SaleStatus.CANCELED)
            .Include(s => s.Order).Include(s => s.Items).ThenInclude(i => i.Allocations)
            .Include(s => s.Items).ThenInclude(i => i.Item).ThenInclude(i => i.UnitOfMeasure).ToList();
        foreach (var issue in issues)
        {
            bool shortfall = false, invalid = !issue.Items.Any();
            foreach (var line in issue.Items)
            {
                if (line.Item != null && line.Item.Tenant != tenant) { invalid = true; continue; }
                var remainder = line.Quantity - line.Allocations.Sum(a => a.Quantity);
                if (remainder < 0) invalid = true;
                if (remainder <= 0) continue;
                shortfall = true;
                r.Gaps[line.Id] = new Gap { Line = line, Issue = issue, Missing = remainder };
            }
            if (invalid || shortfall != (issue.Status == WarehouseDocumentStatus.AWAITING_STOCK)) r.Check.Add(issue);
            else if (!shortfall) r.Ready.Add(issue);
        }
        if (r.Gaps.Count == 0) return r;
        var ids = r.Gaps.Keys.ToList();
        IQueryable<QueueReservationItem> queue = Scope.QueueItems(db, ctx, db.QueueReservationItemSet)
            .Where(q => q.StockIssueItem != null && ids.Contains(q.StockIssueItem.Id) && q.Item.Tenant == tenant)
            .Include(q => q.Reservation).ThenInclude(r => r.StockIssue)
            .Include(q => q.StockIssueItem).Include(q => q.Item);
        if (production) queue = queue.Include(q => q.ProductionOrderItem).ThenInclude(i => i.Order);
        if (PurchaseOverview.CanSee(db, ctx))
            queue = queue.Include(q => q.PurchaseOrderItem).ThenInclude(i => i.Order).Include(q => q.Suppliers);
        foreach (var q in queue.ToList())
        {
            var gap = r.Gaps[q.StockIssueItem.Id];
            if (q.Reservation.StockIssue != gap.Issue || q.Item != gap.Line.Item) continue;
            gap.Links.Add(q);
            if (!production || q.Status != QueueReservationItemStatus.ORDERED || q.Reservation.Type != QueueReservationType.PRODUCTION) continue;
            var line = q.ProductionOrderItem;
            if (line?.Order?.Tenant == tenant && line.Order.Status != ProductionOrderStatus.COMPLETED
                && line.PromisedDate?.Date > gap.Issue.Order.RequiredDate?.Date) gap.Collision = true;
        }
        r.FindRisks();
        return r;
    }

    internal DeliveryCoverage ForProduction()
    {
        var result = new DeliveryCoverage { Sales = Sales };
        foreach (var gap in Gaps.Values.Where(g => g.Links.Any(q => q.Reservation.Type == QueueReservationType.PRODUCTION)))
            result.Gaps[gap.Line.Id] = gap;
        result.FindRisks();
        return result;
    }

    private void FindRisks()
    {
        if (!Sales) return;
        foreach (var group in Gaps.Values.GroupBy(g => g.Issue.Order.Id))
        {
            var order = group.First().Issue.Order;
            if (!order.RequiredDate.HasValue) Undated.Add(order);
            else if (group.Any(g => g.Collision) || order.RequiredDate.Value.Date <= Clock.Today.AddDays(7)) Risks.Add(order);
            else continue;
            Reasons[order.Id] = (!order.RequiredDate.HasValue ? App.Translations.OvNoDate
                : group.Any(g => g.Collision) ? App.Translations.OvCollision : App.Translations.OvSoon)
                + " · " + string.Join(", ", group.Select(g => g.Label));
        }
    }

    internal IQueryable<SalesOrder> Deliveries() => Risks.OrderBy(o => o.RequiredDate).Concat(Undated).AsQueryable();
    internal object Summary() => !Sales ? null : new {
        AtRisk = Risks.Count, MissingDate = Undated.Count,
        Orders = Deliveries().Take(20).ToList().Select(o => new { o.Number, o.RequiredDate, Reason = Reasons[o.Id],
            Url = Fin.Relative(App.Urls.Pages.Sales_Order_detail.Generate(o.Id)) })
    };
}
