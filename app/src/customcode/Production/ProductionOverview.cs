namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public sealed class ProductionOverview
{
    public static bool CanSee(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        TenantModules.Enabled(db, ctx, TenantModules.Production) && (Access.Can(ctx, db, Permission.ProductionPlan)
            || Access.Can(ctx, db, Permission.OperationRun) || Access.Can(ctx, db, Permission.WarehouseView));

    public static ProductionOverview Page(AppDatabase db, IBusinessContext<UserProfile> ctx, long days = 30)
    {
        if (!CanSee(db, ctx)) return new ProductionOverview();
        var tenant = TenantContext.Current(db, ctx);
        var period = new OperationsPeriod(days);
        return FinanceQuery.Cached(db, $"production-overview:{tenant.Id}:{ctx.User?.Id}:{period.Days}", () => Build(db, ctx, tenant, period));
    }

    public OperationsPeriod Window = new(30);
    public OperationsAdvice Advice = new(Advisors.Production, 30, null);
    public readonly List<ProductionOrder> Created = new();
    public int NewJobs => Created.Count(o => o.DateCreated >= Window.Start);
    public int StillOpen => Created.Count(o => o.DateCreated >= Window.Start && o.Status != ProductionOrderStatus.COMPLETED);
    public int Collision => Open.Count(Slipping);
    private static bool Slipping(ProductionOrder o) => o.PromisedDate?.Date > o.DueDate?.Date
        || o.Items.Any(i => i.PromisedDate?.Date > o.DueDate?.Date);
    public string Verdict => string.Format(App.Translations.MovVerdict, Window.Days, Created.Count - NewJobs, NewJobs, StillOpen);
    private string Url => Fin.Relative(App.Urls.Pages.ProductionOverview.Generate()) + "?Days=" + Window.Days;
    public List<decimal> Trend(bool prior) => Window.Series(Created.Select(o => o.DateCreated), prior);
    public readonly Dictionary<Guid, List<ProductionOrder>> ByBom = new();
    private readonly Dictionary<Guid, BillOfMaterials> recipes = new();
    public IQueryable<BillOfMaterials> Boms() => recipes.Values.OrderByDescending(b => Behind(b.Id))
        .ThenByDescending(b => ByBom[b.Id].Count).ThenBy(b => b.Name).AsQueryable();
    public int Behind(Guid id) => ByBom[id].Count(o => o.DueDate?.Date < Clock.Today);
    public int Waiting(Guid id) => ByBom[id].Count(o => o.Status == ProductionOrderStatus.AWAITING_STOCK);
    public string Bottleneck
    {
        get
        {
            var bom = Boms().FirstOrDefault();
            return bom == null ? "" : string.Format(App.Translations.MovBottleneck,
                bom.Name, ByBom[bom.Id].Count, Behind(bom.Id), Waiting(bom.Id));
        }
    }
    public string QualityRange => string.Format(App.Translations.MovQualityRange, DeliveryCoverage.Day(Window.Previous));
    public string BomName(string filter) => Guid.TryParse(filter, out var id) && recipes.TryGetValue(id, out var bom)
        ? bom.Name : App.Translations.OvUnavailable;
    public IQueryable<ProductionOrder> Detail(string view, string filter)
    {
        if (view == "history") return Created.AsQueryable();
        if (view == "bom") return Guid.TryParse(filter, out var id) && ByBom.TryGetValue(id, out var jobs)
            ? jobs.OrderBy(o => o.DueDate ?? DateTime.MaxValue).AsQueryable() : Array.Empty<ProductionOrder>().AsQueryable();
        if (view == "blocked") return Open.Where(o => o.Status == ProductionOrderStatus.AWAITING_STOCK).AsQueryable();
        if (view == "slipping") return Open.Where(Slipping).AsQueryable();
        return Orders(view);
    }

    public IQueryable<ProductionOrder> Quality() => Open.Concat(Created.Where(o => o.Status == ProductionOrderStatus.COMPLETED))
        .Where(o => o.QuantityScrap > 0 || o.Items.Any(i => i.QuantityDone > i.QuantityReceived))
        .OrderBy(o => o.DueDate).AsQueryable();
    public string QualityStep(ProductionOrder o) => string.Join(" · ", new[] {
        o.QuantityScrap > 0 ? App.Translations.MovScrap : "",
        o.Items.Any(i => i.QuantityDone > i.QuantityReceived) ? App.Translations.MovReceive : ""
    }.Where(s => s.Length > 0));
    public string Scrap(ProductionOrder o) => o.QuantityScrap > 0 ? o.QuantityScrap.ToString("0.#####") : "–";
    public string Promise(ProductionOrder o) => DeliveryCoverage.Day(o.Items.Select(i => i.PromisedDate).Append(o.PromisedDate).Max());

    private DeliveryCoverage coverage = new();
    public bool Planner, Sales;
    public readonly List<QueueReservationItem> Queue = new();
    public readonly HashSet<Guid> NoBom = new();
    public readonly List<ProductionOrder> Open = new();
    public readonly Dictionary<Guid, string> Action = new();
    private readonly Dictionary<Guid, string> links = new();
    public int Late => Open.Count(o => o.DueDate?.Date < Clock.Today);
    public int Undated => Open.Count(o => !o.DueDate.HasValue);
    public int Blocked => Open.Count(o => o.Status == ProductionOrderStatus.AWAITING_STOCK);
    public int Risk => coverage.Risks.Count;
    public string Focus => Action.Count + NoBom.Count + Risk == 0 ? App.Translations.OvClear : App.Translations.OvReview;
    public string QueueCaption => string.Format(App.Translations.MovBom, NoBom.Count);
    public string Statuses => string.Format(App.Translations.MovStates, Open.Count(o => o.Status == ProductionOrderStatus.NEW),
        Blocked, Open.Count(o => o.Status == ProductionOrderStatus.IN_PRODUCTION));
    public string Dates => string.Format(App.Translations.MovDates, Undated);
    public string Missing(QueueReservationItem q) => coverage.Gaps[q.StockIssueItem.Id].Quantity;
    public string Step(QueueReservationItem q) => NoBom.Contains(q.Id) ? App.Translations.MovCheckBom : App.Translations.MovPlan;
    public string Reason(SalesOrder order) => coverage.Reasons[order.Id];
    public string Links(SalesOrder order) => links.GetValueOrDefault(order.Id, "");
    public IQueryable<SalesOrder> Deliveries() => coverage.Deliveries();
    public IQueryable<QueueReservationItem> Needs(string view) => Queue.Where(q => view == "queue" || NoBom.Contains(q.Id))
        .OrderByDescending(q => NoBom.Contains(q.Id)).AsQueryable();
    public IQueryable<ProductionOrder> Orders(string view) => Open.Where(o => view == "orders"
        || (view == "late" ? o.DueDate?.Date < Clock.Today : Action.ContainsKey(o.Id)))
        .OrderBy(o => o.DueDate ?? DateTime.MaxValue).ThenBy(o => o.Number).AsQueryable();
    public string Products(ProductionOrder order) => order.Items.Any()
        ? string.Join(", ", order.Items.Select(i => $"{i.Name} × {i.Quantity:0.#####}")) : App.Translations.MovEmpty;
    public IQueryable<ProductionOrder> MesOrders(string view) => Orders(view).Where(o => o.MesUpdatedAt.HasValue);
    public string Progress(ProductionOrder order) => string.Join(", ", order.Items.Select(i =>
        $"{i.Name} {i.QuantityDone:0.#####} / {i.QuantityReceived:0.#####} ({DeliveryCoverage.Day(i.PromisedDate)})"));

    private int Bucket(ProductionOrder order) => !order.DueDate.HasValue ? 5 : order.DueDate.Value.Date < Clock.Today ? 0
        : Math.Min(4, 1 + (order.DueDate.Value.Date - Clock.Today).Days / 7);
    public List<string> Labels => new() { App.Translations.MovOverdue, "0–6", "7–13", "14–20", "21+", App.Translations.OvUndated };
    public List<decimal> Series(ProductionOrderStatus status) => Enumerable.Range(0, 6)
        .Select(index => (decimal)Open.Count(o => o.Status == status && Bucket(o) == index)).ToList();

    private static ProductionOverview Build(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, OperationsPeriod period)
    {
        var r = new ProductionOverview { Window = period, Planner = Access.Can(ctx, db, Permission.ProductionPlan), coverage = DeliveryCoverage.Read(db, ctx).ForProduction() };
        r.Sales = r.coverage.Sales;
        r.Queue.AddRange(r.coverage.Pending(QueueReservationType.PRODUCTION));
        var ids = r.Queue.Select(q => q.Item.Id).Distinct().ToList();
        var outputs = Scope.BillOfMaterialsOutputs(db, ctx, db.BillOfMaterialsOutputSet)
            .Where(o => ids.Contains(o.Item.Id)).Select(o => o.Item.Id).ToHashSet();
        foreach (var q in r.Queue.Where(q => !outputs.Contains(q.Item.Id))) r.NoBom.Add(q.Id);
        r.Open.AddRange(Scope.Of(db, ctx, db.ProductionOrderSet)
            .Where(o => o.Status == ProductionOrderStatus.NEW || o.Status == ProductionOrderStatus.IN_PRODUCTION
                || o.Status == ProductionOrderStatus.AWAITING_STOCK).Include(o => o.Items).ThenInclude(i => i.BillOfMaterials).ToList());
        var from = period.Previous;
        var until = period.Until;
        r.Created.AddRange(Scope.Of(db, ctx, db.ProductionOrderSet)
            .Where(o => o.DateCreated >= from && o.DateCreated < until).Include(o => o.Items)
            .OrderByDescending(o => o.DateCreated).ToList());
        foreach (var o in r.Open)
        {
            foreach (var bom in o.Items.Select(i => i.BillOfMaterials).Where(b => b?.Tenant == tenant).DistinctBy(b => b.Id))
            {
                r.recipes[bom.Id] = bom;
                if (!r.ByBom.TryGetValue(bom.Id, out var jobs)) r.ByBom[bom.Id] = jobs = new();
                jobs.Add(o);
            }
            var steps = new List<string>();
            if (Slipping(o)) steps.Add(App.Translations.MovSlip);
            if (o.DueDate?.Date < Clock.Today) steps.Add(App.Translations.MovLate);
            if (!o.DueDate.HasValue) steps.Add(App.Translations.OvNoDate);
            if (o.Status == ProductionOrderStatus.AWAITING_STOCK) steps.Add(App.Translations.MovMaterial);
            if (o.MesUpdatedAt?.Date < Clock.Today.AddDays(-5)) steps.Add(App.Translations.MovMes);
            if (steps.Count > 0) r.Action[o.Id] = string.Join(" · ", steps);
        }

        if (r.Sales)
        {
            var openIds = r.Open.Select(o => o.Id).ToHashSet();
            foreach (var group in r.coverage.Gaps.Values.GroupBy(g => g.Issue.Order.Id))
            {
                var lines = group.SelectMany(g => g.Links).Where(q => q.Status == QueueReservationItemStatus.ORDERED
                    && q.Reservation.Type == QueueReservationType.PRODUCTION).Select(q => q.ProductionOrderItem)
                    .Where(i => i?.Order != null && openIds.Contains(i.Order.Id)).Distinct().ToList();
                r.links[group.Key] = lines.Count > 0
                    ? string.Join(", ", lines.Select(i => i.Order.Number + " · " + DeliveryCoverage.Day(i.PromisedDate)))
                    : group.Any(g => g.Links.Any(q => q.Reservation.Type == QueueReservationType.PRODUCTION && q.Status == QueueReservationItemStatus.NEW))
                        ? App.Translations.WovMake : App.Translations.WovLink;
            }
        }
        r.Advice = new OperationsAdvice(Advisors.Production, period.Days,
            r.Open.Count + r.Created.Count + r.Queue.Count + r.Risk == 0 ? null : new() {
                ["jobsCreated"] = r.NewJobs, ["previousJobsCreated"] = r.Created.Count - r.NewJobs,
                ["activeJobs"] = r.Open.Count, ["lateJobs"] = r.Late, ["jobsWaitingForStock"] = r.Blocked,
                ["promisesPastInternalDeadline"] = r.Collision, ["queueWithoutBom"] = r.NoBom.Count,
                ["qualityOrReceiptChecks"] = r.Quality().Count()
            });
        return r;
    }

    public object Summary() => new {
        Screen = "ProductionOverview", Url, Days = Window.Days, From = Window.Start, Through = Window.Until.AddDays(-1), Verdict, AsOf = Clock.Today,
        QueueLines = Queue.Count, MissingBom = NoBom.Count, Active = Open.Count, Late, Undated, Blocked,
        CreatedJobs = NewJobs, PreviousJobs = Created.Count - NewJobs, StillOpen, HistoryUrl = Url + "&View=history",
        BlockedUrl = Url + "&View=blocked", PromisedLate = Collision, PromisedLateUrl = Url + "&View=slipping",
        ByBom = Boms().Take(20).ToList().Select(b => new { b.Name, Active = ByBom[b.Id].Count, Late = Behind(b.Id),
            WaitingForStock = Waiting(b.Id), Url = Url + "&View=bom&Bom=" + b.Id }),
        QualityChecks = Quality().Count(), QualityRange, QualityUrl = Url + "&View=quality",
        Checks = Quality().Take(20).ToList().Select(o => new { o.Number, ReportedScrap = o.QuantityScrap, Reason = QualityStep(o),
            Url = Fin.Relative(App.Urls.Pages.Production_Order_detail.Generate(o.Id)) }),
        Deliveries = coverage.Summary(),
        NeedsReview = Needs("").Take(20).ToList().Select(q => new { Item = q.Item.Name, Missing = Missing(q), Reason = Step(q) }),
        Priorities = Orders("").Take(20).ToList().Select(o => new { o.Number, o.DueDate, Reason = Action[o.Id],
            Url = Fin.Relative(App.Urls.Pages.Production_Order_detail.Generate(o.Id)) })
    };
}
