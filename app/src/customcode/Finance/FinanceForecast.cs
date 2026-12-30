namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinanceForecast
{
    private const string RollingName = "Rolling forecast";
    private const int RollingMonths = 24;

    private static readonly (FinanceScenarioType Type, string Name, decimal NewSales, decimal Win, decimal Churn, int Delay, decimal Cost)[] Standard =
    {
        (FinanceScenarioType.REALISTIC, "Realistic", 100m, 30m, 1m, 0, 100m),
        (FinanceScenarioType.OPTIMISTIC, "Optimistic", 120m, 50m, 0.5m, 0, 100m),
        (FinanceScenarioType.PESSIMISTIC, "Pessimistic", 70m, 15m, 2m, 15, 105m),
    };

    public static FinancePlan Rolling(AppDatabase db, Tenant tenant)
    {
        var plan = Scope.OfTenant(db, tenant, db.FinancePlanSet).Where(p => p.Status == FinancePlanStatus.ROLLING).OrderBy(p => p.DateCreated).FirstOrDefault();
        if (plan == null)
        {

            plan = NewPlan(db, tenant, RollingName, Fin.ThisMonth, RollingMonths, Origins.RollingForecast);
            plan.Status = FinancePlanStatus.ROLLING;
        }
        if (plan.ValidFrom != Fin.ThisMonth) plan.ValidFrom = Fin.ThisMonth;
        if (plan.Months != RollingMonths) plan.Months = RollingMonths;
        return plan;
    }

    private static FinancePlan NewPlan(AppDatabase db, Tenant tenant, string name, DateTime from, long months, string actor)
    {
        using var origin = Origins.As(Origin.RULE, actor);
        if (months < 1 || months > 60) throw new BusinessException(App.Translations.MsgFinPlanMonths);
        var plan = db.FinancePlanSet.Add(new FinancePlan
        {
            Tenant = tenant,
            Name = string.IsNullOrWhiteSpace(name) ? "Plan " + from.Year : name.Trim(),
            Status = FinancePlanStatus.DRAFT,
            ValidFrom = Fin.MonthOf(Fin.RealOrNull(from) ?? Clock.Today),
            Months = months,
            Note = "",
        });
        foreach (var s in Standard)
            AddScenario(db, plan, s.Type, s.Name, null);
        App.Log.Info($"[Finance] plan '{plan.Name}' ({tenant?.Code}) created from {plan.ValidFrom:yyyy-MM} for {months} months.");
        return plan;
    }

    private static FinanceScenario AddScenario(AppDatabase db, FinancePlan plan, FinanceScenarioType type, string name, FinanceScenario basedOn)
    {
        var d = Standard.Where(x => x.Type == type).DefaultIfEmpty(Standard[0]).First();
        var scenario = db.FinanceScenarioSet.Add(new FinanceScenario
        {
            Tenant = plan.Tenant,
            Plan = plan,
            Name = name,
            Type = type,
            Base = basedOn,
            NewSalesPercent = basedOn?.NewSalesPercent ?? d.NewSales,
            PipelineWinPercent = basedOn?.PipelineWinPercent ?? d.Win,
            ChurnPercent = basedOn?.ChurnPercent ?? d.Churn,
            PaymentDelayDays = basedOn?.PaymentDelayDays ?? d.Delay,
            CostPercent = basedOn?.CostPercent ?? d.Cost,
            Summary = "",
        });
        plan.Scenarios.Add(scenario);
        return scenario;
    }

    public static FinanceScenario Realistic(FinancePlan plan) =>
        plan?.Scenarios.Where(s => s.Type == FinanceScenarioType.REALISTIC).OrderBy(s => s.DateCreated).FirstOrDefault();

    public static FinancePlan Budget(AppDatabase db, Tenant tenant, DateTime day) =>
        Scope.OfTenant(db, tenant, db.FinancePlanSet).Where(p => p.Status == FinancePlanStatus.BUDGET).ToList()
            .Where(p => p.ValidFrom <= day && p.ValidFrom.AddMonths((int)p.Months) > day).OrderByDescending(p => p.DateCreated).FirstOrDefault();

    private static IEnumerable<FinanceScenario> Chain(FinanceScenario scenario)
    {
        var count = 0;
        for (var s = scenario; s != null && count < 10; s = s.Base, count++)
            yield return s;
    }

    public static string ComputePlan(AppDatabase db, FinancePlan plan) =>
        string.Join("; ", plan.Scenarios.Where(s => s.Type != FinanceScenarioType.WHAT_IF).OrderBy(s => s.DateCreated).ToList()
            .Select(s => s.Name + ": " + Compute(db, s)).ToList());

    public static string RecomputeRolling(AppDatabase db, Tenant tenant)
    {
        var plan = Rolling(db, tenant);
        db.SaveChanges();
        var undated = UndatedOrders(db, tenant);
        if (undated > 0)
            App.Log.Warning($"[Finance] {tenant?.Code}: {undated} approved order(s) without a day of confirmation: old, counted nowhere, named by the outlook's notice (no path of the app leaves one: the release query orders-without-confirmed-date finds them).");
        return ComputePlan(db, plan);
    }

    public static string Compute(AppDatabase db, FinanceScenario scenario)
    {
        if (scenario == null) return "";
        if (scenario.Frozen) return App.Translations.MsgFinFrozen;
        var ctx = new Context(db, scenario);
        var rows = ctx.Build();
        FinanceLedger.Upsert(db, ctx.Tenant, scenario, rows, e => true);

        scenario.ComputedAt = null;
        db.SaveChanges();

        FinanceManual.CopyFromBase(db, scenario);
        Results(db, scenario, ctx);

        scenario.ComputedAt = DateTime.Now;
        db.SaveChanges();
        return string.Format(App.Translations.MsgFinComputed, rows.Count, Fin.N0(scenario.Profit), Fin.N0(scenario.EndCash));
    }

    private static void Results(AppDatabase db, FinanceScenario scenario, Context ctx)
    {
        var rows = Entries(db, scenario);

        var counted = Counted(scenario, rows);
        scenario.Revenue = Fin.R2(Total(scenario, counted, FinanceEntryKind.REVENUE));
        scenario.Cost = Fin.R2(Total(scenario, counted, FinanceEntryKind.COST));
        scenario.Profit = scenario.Revenue - scenario.Cost;

        var cash = FinancePosition.Build(db, ctx.Tenant, scenario);
        var low = cash.LowestAhead();
        scenario.LowestCash = Fin.R2(low.Balance);
        scenario.LowestCashMonth = low.Day;
        scenario.EndCash = Fin.R2(cash.EndBalance);
        scenario.BreakEvenMonth = null;
        scenario.Summary = "";

        FinanceCache.Invalidate(ctx.Tenant);
    }

    public static void OnOrderChanged(AppDatabase db, SalesOrder order) => Safely(() => $"{order?.Tenant?.Code} order {order?.Number}", () =>
    {
        if (order == null) return;

        var id = order.Id;
        var keys = order.Items.Select(l => "ord:" + l.Id).ToList();
        var invoices = order.Items.Select(l => l.OutgoingInvoiceItem?.Invoice)
            .Concat(order.Sale?.SaleInvoiceBridges.Select(b => b.OutgoingInvoice) ?? Enumerable.Empty<OutgoingInvoice>())
            .Where(i => i != null).Distinct().ToList();
        var drafts = invoices.Where(i => i.Status == OutgoingInvoiceStatus.DRAFT).ToList();
        var invoiceIds = invoices.Select(i => i.Id).ToList();
        var produces = Live(order) || drafts.Count > 0;
        Refresh(db, order.Tenant, produces ? c => c.OfOrder(order, drafts) : (Func<Context, List<FinanceLedger.Row>>)null,
            e => e.SalesOrder.Id == id || keys.Contains(e.SourceKey) || invoiceIds.Contains(e.OutgoingInvoice.Id),
            e => (e.SalesOrder != null && e.SalesOrder.Id == id) || keys.Contains(e.SourceKey) || (e.OutgoingInvoice != null && invoiceIds.Contains(e.OutgoingInvoice.Id)));

        if (!Live(order) || OldOrder(order)) FinanceCache.Changed(db, order.Tenant);
    });

    public static void OnSubscriptionChanged(AppDatabase db, SalesSubscription subscription) => Safely(() => $"{subscription?.Tenant?.Code} subscription {subscription?.Name}", () =>
    {
        if (subscription == null) return;
        var prefix = $"sub:{subscription.Id}:";
        Refresh(db, subscription.Tenant, c => c.OfSubscription(subscription), e => e.SourceKey.StartsWith(prefix), e => e.SourceKey.StartsWith(prefix, StringComparison.Ordinal));
    });

    public static void OnItemChanged(AppDatabase db, FinanceItem item) => Safely(() => $"{item?.Tenant?.Code} item {item?.Name}", () =>
    {
        if (item == null || item.Scenario != null) return;
        var rec = $"rec:{item.Id}:";
        var income = $"item:{item.Id}:";
        Refresh(db, item.Tenant, c => c.OfItem(item), e => e.SourceKey.StartsWith(rec) || e.SourceKey.StartsWith(income),
            e => e.SourceKey.StartsWith(rec, StringComparison.Ordinal) || e.SourceKey.StartsWith(income, StringComparison.Ordinal));

        if (item.Method != FinanceMethod.ONE_OFF || FinanceLedger.EstimateOnly(item) || item.Tenant == null || !Fin.On(item.Tenant)) return;
        FinanceLedger.Upsert(db, item.Tenant, FinanceLedger.RecurringRows(db, item, Fin.SettingsOf(db, item.Tenant), FinanceRates.Of(db, item.Tenant), Fin.ThisMonth, Fin.ThisMonth),
            $"rec:{item.Id}:{Fin.ThisMonth:yyyy-MM}");
        FinanceCache.Changed(db, item.Tenant);
    });

    public static void OnInvoiceLeftDraft(AppDatabase db, OutgoingInvoice invoice) => Safely(() => $"{invoice?.Tenant?.Code} invoice {invoice?.Number}", () =>
    {
        if (invoice == null || invoice.Id == Guid.Empty || invoice.Status == OutgoingInvoiceStatus.DRAFT) return;
        var id = invoice.Id;
        var prefix = $"draft:{id}:";
        Refresh(db, invoice.Tenant, null, e => e.OutgoingInvoice.Id == id || e.SourceKey.StartsWith(prefix),
            e => (e.OutgoingInvoice != null && e.OutgoingInvoice.Id == id) || e.SourceKey.StartsWith(prefix, StringComparison.Ordinal));
    });

    public static void OnDraftChanged(AppDatabase db, OutgoingInvoice invoice) => Safely(() => $"{invoice?.Tenant?.Code} draft {invoice?.Number}", () =>
    {
        if (invoice == null || invoice.Id == Guid.Empty || invoice.Status != OutgoingInvoiceStatus.DRAFT) return;
        var prefix = $"draft:{invoice.Id}:";
        Refresh(db, invoice.Tenant, c => c.OfDraft(invoice), e => e.SourceKey.StartsWith(prefix), e => e.SourceKey.StartsWith(prefix, StringComparison.Ordinal));
    });

    public static Func<string, bool> FailFor;

    private static void Safely(Func<string> describe, Action work)
    {
        var what = "a record";
        try
        {

            what = describe();
            if (FailFor != null && FailFor(what)) throw new InvalidOperationException("a failure the test instance forces");
            work();
        }
        catch (Exception ex)
        {
            App.Log.Warning($"[Finance] {what}: the outlook not followed ({ex.Message}) - the night computes it again.");
        }
    }

    private sealed class Written
    {
        public readonly Dictionary<(Guid, string), FinanceEntry> Added = new Dictionary<(Guid, string), FinanceEntry>();

        private readonly HashSet<object> deletedRows = new HashSet<object>(ReferenceEqualityComparer.Instance);
        private readonly HashSet<Guid> deletedIds = new HashSet<Guid>();
        public void Deleted(FinanceEntry e) { deletedRows.Add(e); if (e.Id != Guid.Empty) deletedIds.Add(e.Id); }
        public bool IsDeleted(FinanceEntry e) => deletedRows.Contains(e) || (e.Id != Guid.Empty && deletedIds.Contains(e.Id));
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Written> WrittenBy = new System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Written>();

    private static void Refresh(AppDatabase db, Tenant tenant, Func<Context, List<FinanceLedger.Row>> produce,
        System.Linq.Expressions.Expression<Func<FinanceEntry, bool>> part, Func<FinanceEntry, bool> inMemory)
    {
        if (tenant == null || !Fin.On(tenant)) return;
        {
            var plan = Scope.Stamped(tenant, db.FinancePlanSet).Where(p => p.Status == FinancePlanStatus.ROLLING).OrderBy(p => p.DateCreated).FirstOrDefault();
            var basis = Realistic(plan);

            if (basis == null || basis.Frozen || plan.Tenant == null || plan.Tenant.Id != tenant.Id) return;
            foreach (var scenario in new[] { basis })
            {
                var entries = Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => e.Scenario == scenario);
                if (entries.Any(e => !e.SourceKey.Contains(":"))) continue;
                var rows = produce == null ? new List<FinanceLedger.Row>() : produce(new Context(db, scenario));
                var written = WrittenBy.GetOrCreateValue(db);

                var existing = entries.Where(part).ToList()
                    .Concat(written.Added.Where(a => a.Key.Item1 == scenario.Id).Select(a => a.Value).Where(inMemory))
                    .Where(e => !written.IsDeleted(e)).Distinct((IEqualityComparer<FinanceEntry>)ReferenceEqualityComparer.Instance).ToList();
                var byKey = new Dictionary<string, FinanceEntry>();
                var changed = false;
                foreach (var e in existing)
                {
                    if (string.IsNullOrEmpty(e.SourceKey) || byKey.ContainsKey(e.SourceKey)) { Delete(e); continue; }
                    byKey[e.SourceKey] = e;
                }
                var seen = new HashSet<string>();
                foreach (var row in rows)
                {
                    if (!seen.Add(row.Key)) continue;
                    if (!byKey.TryGetValue(row.Key, out var entry) && !written.Added.TryGetValue((scenario.Id, row.Key), out entry))
                    {
                        entry = db.FinanceEntrySet.Add(new FinanceEntry { Tenant = tenant, TenantCode = tenant?.Code ?? "", Scenario = scenario, SourceKey = row.Key });
                        written.Added[(scenario.Id, row.Key)] = entry;
                        changed = true;
                    }
                    var before = Signature(entry);
                    var money = FinanceLedger.MoneyOf(entry);
                    FinanceLedger.Fill(entry, row);
                    changed |= before != Signature(entry);

                    FinanceLedger.StampMoney(entry, money);
                }
                foreach (var gone in byKey.Values.Where(e => !seen.Contains(e.SourceKey)))
                    Delete(gone);

                if (changed)
                    FinanceCache.Changed(db, tenant);

                void Delete(FinanceEntry e)
                {
                    written.Deleted(e);

                    if (!string.IsNullOrEmpty(e.SourceKey)) written.Added.Remove((scenario.Id, e.SourceKey));
                    db.FinanceEntrySet.Delete(e);
                    changed = true;
                }
            }
        }
    }

    private static string Signature(FinanceEntry e) =>
        $"{e.Kind?.Code}|{e.Month:yyyyMMdd}|{e.CashDate:yyyyMMdd}|{e.Paid}|{e.AmountBase}|{e.VatBase}|{e.AmountHigh}|{e.Layer?.Code}|{e.CashGroup?.Code}|{e.ExpectedDate:yyyyMMdd}|{e.LateDate:yyyyMMdd}|{e.Company?.Id}|{e.Name}|{e.CostCategory?.Id}|{e.PlanItem?.Id}";

    public static List<FinanceEntry> Counted(FinanceScenario scenario, IEnumerable<FinanceEntry> rows) =>
        FinancePosition.RollingVariant(scenario) == FinancePosition.Variant.Cautious ? rows.Where(r => !FinancePosition.OutOfCautious(r)).ToList()
        : FinancePosition.CountsAsBase(scenario) ? rows.Where(r => !FinancePosition.OutOfBase(r)).ToList() : rows.ToList();

    public static decimal AmountOf(FinanceScenario scenario, FinanceEntry r) =>
        r.ManualAmount.HasValue ? FinanceManual.NetOf(r)
        : r.Kind == FinanceEntryKind.COST && FinancePosition.RollingVariant(scenario) == FinancePosition.Variant.Cautious && r.AmountHigh is decimal high && high > r.AmountBase
            ? high : r.AmountBase;

    public static decimal AmountOf(FinanceEntry r) => r.Scenario == null ? r.AmountBase : AmountOf(r.Scenario, r);

    public static DateTime MonthOf(FinanceEntry r) => r.Scenario == null ? r.Month : FinanceManual.MonthOf(r.Month, r.ManualMonth);

    public static decimal Total(FinanceScenario scenario, IEnumerable<FinanceEntry> rows, FinanceEntryKind kind) =>
        rows.Where(r => r.Kind == kind).Sum(r => AmountOf(scenario, r));

    private static List<FinanceEntry> Entries(AppDatabase db, FinanceScenario scenario)
    {
        var id = scenario.Id;

        var since = Fin.ThisMonth;
        var kinds = FinanceEntryKind.AllEntries.ToList().ToDictionary(x => x.Id);
        var layers = FinanceLayer.AllEntries.ToList().ToDictionary(x => x.Id);
        return db.FinanceEntrySet.Where(e => e.Scenario.Id == id && e.Month >= since)
            .Select(e => new { Kind = (Guid?)e.Kind.Id, Layer = (Guid?)e.Layer.Id, e.Name, e.Uncertain, e.ManualAmount, e.AmountBase, e.VatBase, e.AmountHigh, e.Month, e.ManualMonth })
            .ToList().Select(r =>
            {
                var e = db.FinanceEntrySet.New();
                e.Scenario = scenario;
                e.Kind = r.Kind.HasValue && kinds.TryGetValue(r.Kind.Value, out var k) ? k : null;
                e.Layer = r.Layer.HasValue && layers.TryGetValue(r.Layer.Value, out var l) ? l : null;
                e.Name = r.Name;
                e.Uncertain = r.Uncertain;
                e.ManualAmount = r.ManualAmount;
                e.AmountBase = r.AmountBase;
                e.VatBase = r.VatBase;
                e.AmountHigh = r.AmountHigh;
                e.Month = r.Month;
                e.ManualMonth = r.ManualMonth;
                return e;
            }).ToList();
    }

    private static List<(SalesOrder Order, SalesOrderItem Line)> OpenOrderLines(AppDatabase db, Tenant tenant) =>
        Scope.OfTenant(db, tenant, db.SalesOrderSet)
            .Where(o => o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.AWAITING_STOCK || o.Status == SalesOrderStatus.PROCESSED).ToList()
            .SelectMany(OpenLines)
            .ToList();

    private static IEnumerable<(SalesOrder Order, SalesOrderItem Line)> OpenLines(SalesOrder o) =>
        Live(o) ? o.Items.Where(l => l.OutgoingInvoiceItem == null && l.SalesSubscription == null && !CaseLines.IsSubscriptionService(l.Service)).Select(l => (o, l))
            : Enumerable.Empty<(SalesOrder, SalesOrderItem)>();

    private static bool Live(SalesOrder o) =>
        o != null && (o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.AWAITING_STOCK || o.Status == SalesOrderStatus.PROCESSED);

    internal static bool Confirmed(SalesOrderStatus s) =>
        s == SalesOrderStatus.CONFIRMED || s == SalesOrderStatus.AWAITING_STOCK || s == SalesOrderStatus.PROCESSED || s == SalesOrderStatus.SPLIT;

    public static int OrdersCutoffDay(Settings settings) =>
        settings != null && Fin.OrdersCutoffDayValid(settings.FinanceOrdersCutoffDay) ? (int)settings.FinanceOrdersCutoffDay : 15;

    public static DateTime RuleMonth(DateTime confirmed, int cutoff)
    {
        var day = Math.Min(cutoff, DateTime.DaysInMonth(confirmed.Year, confirmed.Month));
        return confirmed.Day <= day ? Fin.MonthOf(confirmed) : Fin.MonthOf(confirmed).AddMonths(1);
    }

    private static (DateTime? Day, int Shifts) Billing(SalesOrder order, SalesOrderItem line, int cutoff)
    {
        var planned = Fin.RealOrNull(line.NextBilling);

        if (planned.HasValue && (planned.Value.Date >= Clock.Today || !OldOrder(order))) return (planned, 0);
        var required = Fin.RealOrNull(order.RequiredDate);
        if (required.HasValue && required.Value.Date >= Clock.Today) return (required, 0);
        var confirmed = Fin.RealOrNull(order.ConfirmedDate) ?? Fin.RealOrNull(order.DateCreated) ?? Clock.Today;

        if (confirmed.Date > Clock.Today) confirmed = Clock.Today;
        var month = RuleMonth(confirmed.Date, cutoff);
        var shifts = Math.Max(0, Fin.MonthsBetween(month, Fin.ThisMonth));

        if (OldOrder(order)) return (null, Math.Max(2, shifts));
        return (shifts > 0 ? Fin.ThisMonth : month, shifts);
    }

    public const int OrderMonths = 3;

    public static DateTime OrderBoundary => Clock.Today.AddMonths(-OrderMonths);

    public static bool OldOrder(SalesOrder order) =>
        order != null && (!(OrderAgeDay(order) is DateTime day) || day < OrderBoundary);

    public static DateTime? OrderAgeDay(SalesOrder order)
    {
        if (order == null) return null;
        var confirmed = Fin.RealOrNull(order.ConfirmedDate)?.Date;
        var invoiced = order.Items.Select(l => l.OutgoingInvoiceItem?.Invoice)
            .Where(i => i != null && i.Status != OutgoingInvoiceStatus.DRAFT && i.Status != OutgoingInvoiceStatus.CANCELLED)
            .Select(i => Fin.RealOrNull(i.IssueDate)?.Date).Where(d => d.HasValue).Select(d => d.Value).DefaultIfEmpty(DateTime.MinValue).Max();
        if (invoiced == DateTime.MinValue) return confirmed;
        return confirmed.HasValue && confirmed.Value > invoiced ? confirmed : invoiced;
    }

    public static List<(SalesOrder Order, decimal Amount)> OldOrders(AppDatabase db, Tenant tenant)
    {
        if (tenant == null) return new List<(SalesOrder, decimal)>();
        var cutoff = OrdersCutoffDay(Fin.SettingsOf(db, tenant));
        var old = OpenOrderLines(db, tenant).Where(x => !Billing(x.Order, x.Line, cutoff).Day.HasValue).ToList();
        if (old.Count == 0) return new List<(SalesOrder, decimal)>();

        var baseCode = Fin.BaseCode(db, tenant);
        FinanceRates.Table rates = null;
        var paysVat = Fin.PaysVat(db, tenant);
        decimal Gross(SalesOrder o, SalesOrderItem line)
        {
            var amount = CaseLines.Net(line);
            var code = ((o.Currency ?? o.Sale?.Currency)?.Code ?? baseCode).Trim().ToUpperInvariant();
            var net = Fin.R2(code == baseCode.Trim().ToUpperInvariant() ? amount : (rates ??= FinanceRates.Of(db, tenant)).ToBase(amount, code, Clock.Today));
            var tax = line.Service?.TaxType ?? line.Item?.TaxType;
            return net + (paysVat && tax != null ? Fin.R2(net * tax.VATRate / 100m) : 0m);
        }

        return old.Select(x => (x.Order, Gross: Gross(x.Order, x.Line), Net: Fin.R2(CaseLines.Net(x.Line)))).Where(x => x.Net != 0m)
            .GroupBy(x => x.Order.Id).Select(g => (g.First().Order, g.Sum(x => x.Gross))).ToList();
    }

    public static List<SalesOrder> StaleOrders(AppDatabase db, Tenant tenant) =>
        StaleLines(db, tenant).Select(x => x.Order).Distinct().ToList();

    public static List<(SalesOrder Order, SalesOrderItem Line)> StaleLines(AppDatabase db, Tenant tenant)
    {
        var cutoff = OrdersCutoffDay(Fin.SettingsOf(db, tenant));
        return OpenOrderLines(db, tenant).Where(x => Billing(x.Order, x.Line, cutoff).Shifts >= 2)
            .Where(x => Fin.R2(CaseLines.Net(x.Line)) != 0m && !BilledBySubscription(x.Order, x.Line)).ToList();
    }

    private static bool BilledBySubscription(SalesOrder order, SalesOrderItem line) =>
        ProcessQuery.Safe(order.Sale?.Subscriptions).Any(s => CaseLines.Running(s, Clock.Today) && s.UnitPrice == line.UnitPrice
            && ((s.Service != null && s.Service == line.Service) || string.Equals((s.Name ?? "").Trim(), (line.Name ?? "").Trim(), StringComparison.OrdinalIgnoreCase)));

    public static void StampConfirmed(SalesOrder order, bool created)
    {
        if (order == null || order.ConfirmedDate.HasValue || !Confirmed(order.Status)) return;
        var day = created && Fin.RealOrNull(order.DateCreated) is DateTime made && made.Date <= Clock.Today ? made.Date : Clock.Today;
        order.ConfirmedDate = day;
    }

    public static int UndatedOrders(AppDatabase db, Tenant tenant) =>
        OpenOrderLines(db, tenant).Select(x => x.Order).Where(o => !Fin.RealOrNull(o.ConfirmedDate).HasValue).Distinct().Count();

    public const string AboveItemSuffix = " (above the regular item)";

    public static bool InForecastThisMonth(FinanceItem item) =>
        item != null && !FinanceLedger.EstimateOnly(item) && Context.RegularCost(item) && Context.SupplierOf(item) != null;

    public static Company SupplierOfItem(FinanceItem item) => item == null ? null : Context.SupplierOf(item);

    public static void OnSupplierInvoiceOfThisMonth(AppDatabase db, Tenant tenant) => Safely(() => $"{tenant?.Code} costs of this month", () =>
    {
        var month = Fin.ThisMonth;
        var cost = FinanceEntryKind.COST;
        Refresh(db, tenant, c => c.Build().Where(r => r.Month == month && r.Kind == cost).ToList(), e => e.Month == month && e.Kind == cost,
            e => Fin.MonthOf(e.Month) == month && e.Kind == cost);
    });

    public static bool WritesThisMonth(FinanceScenario scenario) =>
        scenario != null && scenario.Plan != null && scenario.Plan.Status == FinancePlanStatus.ROLLING;

    public sealed class JournalSkip
    {
        public static readonly JournalSkip None = new JournalSkip(new HashSet<Guid>(), DateTime.MinValue);
        public readonly HashSet<Guid> Items;
        public readonly DateTime Month;
        public JournalSkip(HashSet<Guid> items, DateTime month) { Items = items; Month = month; }
        public bool Any => Items.Count > 0;

        public bool Skips(bool planned, string source, Guid? item, DateTime month) =>
            !planned && Items.Count > 0 && source == SourceRecurringCode && item.HasValue && Items.Contains(item.Value) && Fin.MonthOf(month) == Month;
    }

    public static JournalSkip JournalRowsItWrites(AppDatabase db, Tenant tenant, FinanceScenario scenario) =>
        !WritesThisMonth(scenario) || tenant == null ? JournalSkip.None
            : FinanceQuery.Cached(db, $"skip:{tenant.Id}:{scenario.Id}", () => new JournalSkip(
                new HashSet<Guid>(Scope.OfTenant(db, tenant, db.FinanceItemSet).Where(i => i.Scenario == null).ToList().Where(InForecastThisMonth).Select(i => i.Id)),
                Fin.ThisMonth));

    private static readonly string SourceRecurringCode = FinanceSource.RECURRING.Code;

    public static string RowName(string name)
    {
        var n = name ?? "";
        const string supplier = "Supplier: ", runRate = "Run-rate: ", subscription = "Subscription: ";
        if (n.StartsWith(supplier, StringComparison.Ordinal))
        {
            var rest = n.Substring(supplier.Length);
            var above = rest.EndsWith(AboveItemSuffix, StringComparison.Ordinal);
            if (above) rest = rest.Substring(0, rest.Length - AboveItemSuffix.Length);
            return App.Translations.MsgFinRowSupplier + ": " + rest + (above ? " " + App.Translations.MsgFinRowAboveItem : "");
        }
        if (n.StartsWith(runRate, StringComparison.Ordinal))
        {
            var rest = n.Substring(runRate.Length);
            return App.Translations.MsgFinRowRunRate + ": " + (rest == OtherCosts ? App.Translations.MsgFinRowOtherCosts : rest);
        }
        if (n.StartsWith(subscription, StringComparison.Ordinal)) return App.Translations.MsgFinRowSubscription + ": " + n.Substring(subscription.Length);

        const string draft = "Draft ", order = "Order ", pipeline = "Pipeline ";
        if (n.StartsWith(draft, StringComparison.Ordinal)) return App.Translations.MsgFinRowDraft + " " + n.Substring(draft.Length);
        if (n.StartsWith(order, StringComparison.Ordinal)) return App.Translations.MsgFinRowOrder + " " + n.Substring(order.Length);
        if (n.StartsWith(pipeline, StringComparison.Ordinal)) return App.Translations.MsgFinRowPipeline + " " + n.Substring(pipeline.Length);
        if (n == NewBusinessName) return App.Translations.MsgFinRowNewBusiness;

        const string salary = ": salary and contributions", saving = ": saving";
        if (n.EndsWith(salary, StringComparison.Ordinal)) return n.Substring(0, n.Length - salary.Length) + ": " + App.Translations.MsgFinRowSalary;
        if (n.EndsWith(saving, StringComparison.Ordinal)) return n.Substring(0, n.Length - saving.Length) + ": " + App.Translations.MsgFinRowSaving;
        return n;
    }

    private const string NewBusinessName = "New business (run-rate)";

    private const string OtherCosts = "Other costs";

    private sealed class Context
    {
        private readonly AppDatabase Db;
        public readonly Tenant Tenant;
        private readonly FinanceScenario Scenario;
        private readonly Settings Settings;
        private readonly FinanceProducts Products;
        private readonly FinanceRates.Table Rates;
        private readonly Currency BaseCurrency;
        public readonly DateTime From, To;
        private readonly DateTime Next, CostsFrom, DocsFrom;
        private readonly bool Rolling;
        private readonly int DueDays;
        private readonly bool PaysVat;
        private readonly IReadOnlyDictionary<Guid, FinancePosition.Delay> Delays;
        private readonly List<FinanceItem> Items;

        private readonly int Cutoff;
        private readonly List<FinanceLedger.Row> rows = new List<FinanceLedger.Row>();
        private int n;

        public Context(AppDatabase db, FinanceScenario scenario)
        {
            var plan = scenario.Plan;
            Db = db;
            Tenant = plan.Tenant;
            Scenario = scenario;
            Settings = Fin.SettingsOf(db, Tenant);
            Products = FinanceProducts.Of(db, Tenant);
            Rates = FinanceRates.Of(db, Tenant);
            BaseCurrency = Fin.BaseCurrency(db, Tenant);
            From = plan.ValidFrom < Fin.ThisMonth ? Fin.ThisMonth : Fin.MonthOf(plan.ValidFrom);
            To = Fin.MonthOf(plan.ValidFrom).AddMonths((int)Math.Max(1, plan.Months) - 1);
            Next = From > Fin.ThisMonth ? From : Fin.ThisMonth.AddMonths(1);

            Rolling = plan.Status == FinancePlanStatus.ROLLING;
            CostsFrom = From;
            DocsFrom = Rolling ? From : Next;
            DueDays = Fin.DueDays(db, Tenant);
            PaysVat = Fin.PaysVat(db, Tenant);
            Delays = FinancePosition.CustomerDelays(db, Tenant);
            Cutoff = OrdersCutoffDay(Settings);
            var chain = Chain(scenario).Select(s => s.Id).ToList();

            var root = Chain(scenario).Last();
            if (Rolling && (root.Type == FinanceScenarioType.OPTIMISTIC || root.Type == FinanceScenarioType.PESSIMISTIC) && Realistic(plan) is FinanceScenario realistic)
                chain.Add(realistic.Id);
            Items = Scope.OfTenant(db, Tenant, db.FinanceItemSet).Where(i => i.Scenario != null).ToList().Where(i => chain.Contains(i.Scenario.Id)).ToList();
        }

        public List<FinanceLedger.Row> Build()
        {
            HeldRevenue();
            Subscriptions();
            Drafts();
            Orders();

            if (!Rolling)
            {
                Pipeline();
                NewBusiness();
            }
            ScenarioItemsRevenue(Items);
            PrepareCosts();
            Recurring();
            EstimateOnly();

            ScenarioItemsCost(Items);
            return Finished();
        }

        public List<FinanceLedger.Row> OfOrder(SalesOrder order, List<OutgoingInvoice> drafts)
        {
            foreach (var (o, line) in OpenLines(order))
                OrderLine(o, line);
            foreach (var invoice in drafts.Where(i => i.Status == OutgoingInvoiceStatus.DRAFT && i.Tenant != null && i.Tenant.Id == Tenant.Id))
                Draft(invoice);
            return Finished();
        }

        public List<FinanceLedger.Row> OfDraft(OutgoingInvoice invoice)
        {
            if (invoice != null && invoice.Status == OutgoingInvoiceStatus.DRAFT && invoice.Tenant != null && invoice.Tenant.Id == Tenant.Id)
                Draft(invoice);
            return Finished();
        }

        public List<FinanceLedger.Row> OfSubscription(SalesSubscription s)
        {
            HeldRevenue();
            if (s != null && InHorizon(s)) Subscription(s);
            return Finished();
        }

        public List<FinanceLedger.Row> OfItem(FinanceItem item)
        {
            if (item == null || item.Scenario != null) return Finished();
            PrepareCosts(item);
            if (!FinanceLedger.EstimateOnly(item)) RecurringOf(item);
            else if (item.Method == FinanceMethod.MARKETING) NewCustomers(item);
            else Estimated(item);
            var rec = $"rec:{item.Id}:";
            var own = $"item:{item.Id}:";
            rows.RemoveAll(r => !r.Key.StartsWith(rec, StringComparison.Ordinal) && !r.Key.StartsWith(own, StringComparison.Ordinal));
            return Finished();
        }

        private List<FinanceLedger.Row> Finished()
        {
            foreach (var r in rows)
            {
                var revenue = r.Kind == FinanceEntryKind.REVENUE;

                if (r.Layer == null) r.Layer = FinanceLayer.CERTAIN;
                r.ExpectedDate = r.CashDate;
                var uncertain = r.Layer == FinanceLayer.EXPECTED || r.Layer == FinanceLayer.PROBABLE;
                r.LateDate = r.CashDate == null || uncertain ? null : !revenue ? r.CashDate
                    : r.CashDate.Value.AddDays(r.Company != null && Delays.TryGetValue(r.Company.Id, out var d) ? d.Late : FinancePosition.NoHistoryDays);
            }
            return rows;
        }

        private decimal Base(decimal amount, Currency c) => Rates.ToBase(amount, c?.Code ?? Rates.BaseCode, Clock.Today);

        private int PaymentDelayDays => Rolling ? 0 : (int)Scenario.PaymentDelayDays;

        private DateTime RevenueCash(DateTime month, DateTime? billed = null) => (billed ?? Fin.DayIn(month, 15)).AddDays(DueDays + PaymentDelayDays);

        private readonly Dictionary<(Guid?, string, bool), TaxType> rates = new Dictionary<(Guid?, string, bool), TaxType>();

        private TaxType RateFor(Company customer, TaxType baseRate, bool goods)
        {
            var key = (customer?.Id, baseRate?.Code, goods);
            if (!rates.TryGetValue(key, out var rate)) rates[key] = rate = VatRules.For(Db, customer, baseRate, goods);
            return rate;
        }

        private readonly Dictionary<Guid, int> saleDueDays = new Dictionary<Guid, int>();

        private int SaleDueDays(Sale sale)
        {
            if (sale == null) return DueDays;
            if (!saleDueDays.TryGetValue(sale.Id, out var days))
                saleDueDays[sale.Id] = days = InvoicingSettingsQuery.GetApplicableInvoicingSettings(Db, sale)?.StandardLeadTimesDays is long d && d > 0 ? (int)d : DueDays;
            return days;
        }
        private decimal Vat(decimal net, TaxType tax) => PaysVat && tax != null ? Fin.R2(net * tax.VATRate / 100m) : 0m;
        private static decimal ItemVat(FinanceItem item, decimal amount) => Fin.R2(amount * item.VatPercent / 100m);

        private DateTime MonthFrom(DateTime day) => Fin.MonthOf(day) < From ? From : Fin.MonthOf(day);
        private decimal RevenueOf(DateTime month) => rows.Where(r => r.Month == month && r.Kind == FinanceEntryKind.REVENUE).Sum(r => r.AmountBase);

        private FinanceLedger.Row Add(FinanceEntryKind kind, string name, DateTime month, decimal amountBase, decimal vatBase, DateTime? cash,
            Company company = null, Sale sale = null, Service service = null, CostCategory category = null, FinanceItem item = null,
            string key = null, FinanceLayer layer = null, FinanceCashGroup group = null, DateTime? since = null)
        {
            month = Fin.MonthOf(month);

            if (month < (since ?? From) || month > To || (amountBase == 0m && !(item?.Intention ?? false))) return null;
            var row = new FinanceLedger.Row
            {
                Kind = kind,
                Source = FinanceSource.PLAN,
                Key = key ?? "p" + (++n),
                Layer = layer,
                CashGroup = group,
                Name = name,
                Month = month,
                CashDate = cash.HasValue && cash.Value < Clock.Today ? Clock.Today : cash,
                Paid = false,
                Amount = amountBase,
                AmountBase = amountBase,
                VatBase = vatBase,
                Currency = BaseCurrency,
                Company = company,
                Sale = sale,
                Service = service,
                CostCategory = category,
                PlanItem = item,
            };
            rows.Add(row);
            return row;
        }

        private FinanceLedger.Row Budgeted(FinanceEntryKind kind, string name, DateTime month, decimal amount, decimal vat, DateTime? cash,
            Company company = null, Sale sale = null, CostCategory category = null, FinanceItem item = null, string key = null, FinanceCashGroup group = null, DateTime? since = null)
        {
            var thisMonth = Fin.MonthOf(month) < Next;
            var budgetOnly = thisMonth && !Rolling;
            var row = Add(kind, name, month, amount, budgetOnly ? 0m : vat, budgetOnly ? null : cash, company, sale, null, category, item, key, group: group, since: since);
            return OnItsDay(row, item, month, cash);
        }

        private FinanceLedger.Row OnItsDay(FinanceLedger.Row row, FinanceItem item, DateTime month, DateTime? cash)
        {
            if (row != null && item != null && Fin.MonthOf(month) < Next && Rolling && cash.HasValue && cash.Value.Date <= Clock.Today)
                row.CashDate = cash.Value.Date;
            return row;
        }

        private static string ItemKey(FinanceItem item, DateTime m, string part = "") => $"item:{item.Id}:{Fin.MonthOf(m):yyyy-MM}{part}";

        private static FinanceCashGroup GroupOf(FinanceItem item) =>
            item?.Method == FinanceMethod.HIRE ? FinanceCashGroup.SALARIES : item?.Method == FinanceMethod.ONE_OFF ? FinanceCashGroup.ONE_OFF
            : item != null && FinanceBalance.IsOwner(item) ? FinanceCashGroup.OTHER : FinanceCashGroup.RECURRING;

        private void ItemRevenue(FinanceItem item, string name, DateTime m, decimal amount, Company company = null, Sale sale = null, string part = "")
        {
            var cash = RevenueCash(m);
            var income = Add(FinanceEntryKind.REVENUE, name, m, Fin.R2(amount), ItemVat(item, amount), cash, company, sale, item: item,
                key: ItemKey(item, m, part), layer: FinanceLayer.CERTAIN, group: item.Method == FinanceMethod.ONE_OFF ? FinanceCashGroup.ONE_OFF : FinanceCashGroup.RECURRING);
            OnItsDay(income, item, m, cash);
        }

        private void ItemCost(FinanceItem item, FinanceEntryKind kind, string name, DateTime m, decimal amount, Company company = null, Sale sale = null, string part = "")
        {
            var cash = FinanceLedger.CashDateOf(item, m, Settings);
            var cost = Add(kind, name, m, Fin.R2(amount), ItemVat(item, amount), cash, company, sale, category: item.CostCategory, item: item,
                key: ItemKey(item, m, part), group: GroupOf(item));
            OnItsDay(cost, item, m, cash);
        }

        private IEnumerable<FinanceItem> ItemsOf(FinanceMethod method) => Items.Where(i => i.Method == method);

        private static bool Starts(FinanceItem i, DateTime month) =>
            Fin.MonthOf(Fin.RealOrNull(i.ValidFrom) ?? Clock.Today) <= month && (!Fin.Real(i.ValidTo) || Fin.MonthOf(i.ValidTo.Value) >= month);

        private static bool Same(Company a, Company b) => a != null && b != null && a.Id == b.Id;

        private decimal Factor(DateTime month, Company company)
        {
            if (ItemsOf(FinanceMethod.CUSTOMER_LOSS).Any(i => Starts(i, month) && Same(i.Company, company))) return 0m;
            var k = Math.Max(0, Fin.MonthsBetween(Fin.ThisMonth, month));
            var churn = Rolling ? 1m : (decimal)Math.Pow((double)(1m - Scenario.ChurnPercent / 100m), k);
            return ItemsOf(FinanceMethod.PRICE_CHANGE).Where(i => Starts(i, month) && (i.Company == null || Same(i.Company, company)))
                .Aggregate(churn, (f, i) => f * (1m + i.Percent / 100m));
        }

        private DateTime FirstMonth(FinanceItem item) => Fin.MonthOf(Fin.RealOrNull(item.ValidFrom) ?? Next);

        private IEnumerable<DateTime> Months(FinanceItem item, DateTime first)
        {
            var end = Fin.RealOrNull(item.ValidTo) is DateTime last && Fin.MonthOf(last) < To ? Fin.MonthOf(last) : To;
            for (var m = first; m <= end; m = m.AddMonths(1))
                yield return m;
        }

        private static decimal Amount(FinanceItem item, DateTime m, DateTime first) =>
            item.Method == FinanceMethod.GROWTH ? item.Amount * (decimal)Math.Pow((double)(1m + item.Percent / 100m), Math.Max(0, Fin.MonthsBetween(first, m))) : item.Amount;

        private static bool IsPlain(FinanceItem item) =>
            item.Method == FinanceMethod.MONTHLY || item.Method == FinanceMethod.ONE_OFF || item.Method == FinanceMethod.GROWTH;

        private void Subscriptions()
        {
            foreach (var s in Scope.OfTenant(Db, Tenant, Db.SalesSubscriptionSet).ToList().Where(InHorizon).ToList())
                Subscription(s);
        }

        private bool InHorizon(SalesSubscription s) => !Fin.Real(s.ValidTo) || s.ValidTo.Value.Date >= From;

        private void Subscription(SalesSubscription s)
        {
            var net = CaseLines.PeriodNet(s);
            if (net == 0m) return;
            var company = Fin.CustomerOf(s);
            var per = Fin.PerMonth(Fin.FrequencyOf(s));
            var product = Products.ProductOfLine(s.Name ?? "", (s.Service?.Name ?? "") + "\n" + (s.Sale?.Name ?? ""));

            HashSet<DateTime> invoiced = null;
            foreach (var day in BillingDays(s, per))
            {

                if (Fin.MonthOf(day) < From.AddMonths(-2)) continue;

                if (day.Date < Clock.Today && (invoiced ??= InvoicedMonths(s)).Contains(Fin.MonthOf(day))) continue;
                var month = MonthFrom(day);
                if (Held(company, product, month)) continue;
                var amount = Fin.R2(Base(net * per, s.Sale?.Currency) * Factor(month, company));
                var row = Add(FinanceEntryKind.REVENUE, "Subscription: " + (s.Name ?? ""), month, amount, Vat(amount, RateFor(company, s.TaxType ?? s.Service?.TaxType, s.Item != null)), RevenueCash(month, per == 1m ? day : (DateTime?)null),
                    company, s.Sale, s.Service, key: $"sub:{s.Id}:{Fin.MonthOf(day):yyyy-MM}", layer: FinanceLayer.CERTAIN, group: FinanceCashGroup.SUBSCRIPTIONS);
                if (row != null) row.Subscription = s;
            }
        }

        private HashSet<DateTime> InvoicedMonths(SalesSubscription s)
        {
            var invoices = Db.OutgoingInvoiceItemSet.Where(i => i.SalesSubscription == s).Select(i => i.Invoice).ToList();
            if (s.Sale != null && s.Service != null)
            {
                var ofCase = Db.SaleInvoiceBridgeSet.Where(b => b.Sale == s.Sale).Select(b => b.OutgoingInvoice).ToList();
                invoices.AddRange(ofCase.Where(inv => inv != null && inv.Items.Any(i => i.Service == s.Service)));
            }
            return invoices.Where(inv => inv != null && inv.Status != OutgoingInvoiceStatus.CANCELLED)
                .Select(inv => Fin.RealOrNull(inv.TaxPointDate) ?? Fin.RealOrNull(inv.IssueDate))
                .Where(d => d.HasValue).Select(d => Fin.MonthOf(d.Value)).ToHashSet();
        }

        private IEnumerable<DateTime> BillingDays(SalesSubscription s, decimal per)
        {
            var step = FinanceLedger.StepMonths(Fin.FrequencyOf(s));
            var end = Fin.RealOrNull(s.ValidTo);
            var day = Fin.RealOrNull(s.NextBilling) ?? Fin.RealOrNull(s.BillingStart) ?? Fin.RealOrNull(s.ValidFrom) ?? From;
            for (var guard = 0; day <= To.AddMonths(1) && guard < 400 && !(end.HasValue && day > end.Value); guard++)
            {
                yield return day;
                day = per != 1m ? Fin.MonthOf(day).AddMonths(1) : day.AddMonths(step);
            }
        }

        private void Drafts()
        {
            foreach (var invoice in Scope.OfTenant(Db, Tenant, Db.OutgoingInvoiceSet).Where(i => i.Status == OutgoingInvoiceStatus.DRAFT).ToList())
                Draft(invoice);
        }

        private void Draft(OutgoingInvoice invoice)
        {
            {
                var sale = FinanceLedger.SaleOf(invoice);
                var company = sale?.Customer?.Company;
                var month = MonthFrom(Fin.RealOrNull(invoice.IssueDate) ?? Fin.RealOrNull(invoice.TaxPointDate) ?? Clock.Today);

                var planned = Fin.RealOrNull(invoice.IssueDate) is DateTime issue && issue.Date >= Clock.Today && Fin.RealOrNull(invoice.DueDate) is DateTime due && due >= issue;
                var cash = planned ? invoice.DueDate.Date.AddDays(PaymentDelayDays) : RevenueCash(month);
                foreach (var item in invoice.Items)
                {
                    var net = Base(Fin.Net(item.Quantity, item.UnitPrice, item.DiscountPercent), invoice.Currency ?? sale?.Currency);
                    var row = Add(FinanceEntryKind.REVENUE, "Draft " + (invoice.Number ?? "") + " " + item.Name, month, Fin.R2(net), Vat(net, item.TaxType), cash,
                        company, sale, item.Service, key: $"draft:{invoice.Id}:{item.Id}", layer: FinanceLayer.CERTAIN, group: FinanceCashGroup.INVOICE_DRAFTS);
                    if (row != null) row.OutgoingInvoice = invoice;
                }
            }
        }

        private void Orders()
        {
            foreach (var (order, line) in OpenOrderLines(Db, Tenant))
                OrderLine(order, line);
        }

        private void OrderLine(SalesOrder order, SalesOrderItem line)
        {
            if (!(Billing(order, line, Cutoff).Day is DateTime day)) return;
            var sale = order.Sale;
            var company = sale?.Customer?.Company;
            var month = MonthFrom(day);
            var net = Base(CaseLines.Net(line), order.Currency ?? sale?.Currency);

            var planned = Fin.RealOrNull(line.NextBilling) is DateTime p && p.Date >= Clock.Today && p.Date == day.Date;
            var cash = planned ? day.Date.AddDays(SaleDueDays(sale) + PaymentDelayDays) : RevenueCash(month);
            var row = Add(FinanceEntryKind.REVENUE, "Order " + (order.Number ?? "") + ": " + line.Name, month, Fin.R2(net), Vat(net, line.Item != null ? RateFor(company, line.Item.TaxType, true) : RateFor(company, line.Service?.TaxType, false)), cash,
                company, sale, line.Service, key: $"ord:{line.Id}", layer: FinanceLayer.EXPECTED, group: FinanceCashGroup.ORDERS);
            if (row != null) row.SalesOrder = order;
        }

        private void Pipeline()
        {
            var win = Scenario.PipelineWinPercent / 100m;
            if (win <= 0m) return;
            foreach (var offer in Scope.OfTenant(Db, Tenant, Db.SalesOfferSet).Where(o => o.Status == SalesOfferStatus.NEW || o.Status == SalesOfferStatus.SENT).ToList())
            {
                var valid = Fin.RealOrNull(offer.ValidUntil);
                if (valid.HasValue && valid.Value < Clock.Today.AddDays(-30)) continue;
                var start = Fin.MonthOf(valid.HasValue && valid.Value > Clock.Today ? valid.Value : Clock.Today).AddMonths(1);
                foreach (var line in offer.Items)
                    Offered(offer, line, start, win);
            }
        }

        private void Offered(SalesOffer offer, SalesOfferItem line, DateTime start, decimal win)
        {
            var sale = offer.Sale;
            var company = sale?.Customer?.Company;
            var net = Base(Fin.Net(line.Quantity, line.UnitPrice, line.DiscountPercent), offer.Currency ?? sale?.Currency) * win;
            var product = Products.ProductOfLine(line.Name ?? "", (line.Service?.Name ?? "") + "\n" + (sale?.Name ?? ""));
            var subscription = CaseLines.IsSubscriptionService(line.Service);
            var months = subscription ? Stepped(start, FinanceLedger.StepMonths(line.Service.BillingFrequency)) : new[] { start };
            foreach (var m in months.Where(m => !Held(company, product, m)))
                Add(FinanceEntryKind.REVENUE, "Pipeline " + (offer.Number ?? "") + ": " + line.Name, m, Fin.R2(subscription ? net * Factor(m, company) : net), Vat(net, RateFor(company, line.Service?.TaxType, false)), RevenueCash(m),
                    company, sale, line.Service, key: $"pipe:{offer.Id}:{line.Id}" + (subscription ? $":{m:yyyy-MM}" : ""), layer: FinanceLayer.PROBABLE, group: FinanceCashGroup.PIPELINE);
        }

        private IEnumerable<DateTime> Stepped(DateTime start, int step)
        {
            for (var m = start; m <= To; m = m.AddMonths(step))
                yield return m;
        }

        private void NewBusiness()
        {
            var factor = Scenario.NewSalesPercent / 100m;
            if (factor <= 0m) return;
            var from = Fin.ThisMonth.AddMonths(-6);
            var subscriptionKeys = new HashSet<string>(Scope.OfTenant(Db, Tenant, Db.OutgoingInvoiceSet).Where(i => i.TaxPointDate >= from).ToList()
                .SelectMany(i => i.Items.Where(l => l.SalesSubscription != null).Select(l => $"out:{i.Id}:{l.Id}")));

            static string LineKey(string key) => string.Join(":", (key ?? "").Split(':').Take(3));
            var oneOff = Scope.OfTenant(Db, Tenant, Db.FinanceEntrySet)
                .Where(e => e.Scenario == null && e.Kind == FinanceEntryKind.REVENUE && e.Month >= from && e.Month < Fin.ThisMonth).ToList()
                .Where(e => e.Source == FinanceSource.OUT_INVOICE && !(e.Company != null && held.Any(h => h.Company == e.Company.Id && h.Product == Products.ProductOf(e.Name)))).ToList();
            var runRate = oneOff.Where(e => !subscriptionKeys.Contains(LineKey(e.SourceKey))).Sum(e => e.AmountBase) / 6m;
            if (runRate <= 0m) return;
            var total = oneOff.Sum(e => e.AmountBase);
            var vatShare = total == 0m ? 0m : oneOff.Sum(e => e.VatBase) / total;
            foreach (var m in Fin.Months(From, To))
            {
                var k = Fin.MonthsBetween(Fin.ThisMonth, m);
                var ramp = k < 2 ? 0m : k == 2 ? 0.5m : 1m;
                var amount = Fin.R2(runRate * factor * ramp);
                Add(FinanceEntryKind.REVENUE, NewBusinessName, m, amount, Fin.R2(amount * vatShare), RevenueCash(m),
                    key: $"new:{m:yyyy-MM}", layer: FinanceLayer.PROBABLE, group: FinanceCashGroup.PIPELINE);
            }
        }

        private void ScenarioItemsRevenue(IEnumerable<FinanceItem> items)
        {
            foreach (var item in items)
            {
                var first = FirstMonth(item);
                if (IsPlain(item) && item.Kind == FinanceEntryKind.REVENUE)
                    foreach (var m in FinanceLedger.Occurrences(item, From, To))
                        ItemRevenue(item, item.Name, m, Base(Amount(item, m, first), item.Currency), item.Company, item.Sale);
                else if (item.Method == FinanceMethod.HIRE && item.BillableHours > 0m && item.HourlyRate > 0m)
                    HireRevenue(item, first);
                else if (item.Method == FinanceMethod.MARKETING && item.CostPerLead > 0m)
                    MarketingRevenue(item, first);
            }
        }

        private void HireRevenue(FinanceItem item, DateTime first)
        {
            foreach (var m in Months(item, first))
            {
                var k = Fin.MonthsBetween(first, m);
                var util = item.UtilizationPercent / 100m * Math.Min(1m, (k + 1m) / (item.RampUpMonths + 1m));
                ItemRevenue(item, item.Name + ": billed work", m, Base(item.BillableHours * item.HourlyRate * util, item.Currency), item.Company, item.Sale, ":work");
            }
        }

        private void MarketingRevenue(FinanceItem item, DateTime first)
        {
            var customers = item.Amount / item.CostPerLead * item.ConversionPercent / 100m;
            var starts = Months(item, first).Select(m => m.AddMonths((int)item.LagMonths)).ToList();
            foreach (var m in Fin.Months(first, To))
            {
                var joined = starts.Where(start => m >= start).Select(start => Fin.MonthsBetween(start, m)).ToList();
                var monthly = joined.Sum(age => customers * item.CustomerMonthly * (decimal)Math.Pow((double)(1m - item.ChurnPercent / 100m), age));
                var oneOff = joined.Where(age => age == 0).Sum(age => customers * item.CustomerOneOff);
                ItemRevenue(item, item.Name + ": new customers", m, Base(monthly + oneOff, item.Currency), part: ":new");
            }
        }

        private bool costsPrepared;

        private readonly List<(FinanceItem Item, Company Company, string Merchant)> costItems = new List<(FinanceItem, Company, string)>();

        private readonly Dictionary<(Guid, DateTime), decimal> replaced = new Dictionary<(Guid, DateTime), decimal>();

        private Dictionary<Guid, List<FinanceEntry>> docs = new Dictionary<Guid, List<FinanceEntry>>();

        private readonly Dictionary<FinanceEntry, decimal> left = new Dictionary<FinanceEntry, decimal>();

        internal static bool RegularCost(FinanceItem i) =>
            i.Scenario == null && (i.Kind ?? FinanceEntryKind.COST) == FinanceEntryKind.COST && i.Method != FinanceMethod.ONE_OFF && i.Method != FinanceMethod.HIRE
            && i.Method != FinanceMethod.MARKETING && !FinanceBalance.IsOwner(i);

        internal static Company SupplierOf(FinanceItem i) => i.Company ?? i.Person?.Company;

        private void PrepareCosts(FinanceItem saving = null)
        {
            if (costsPrepared) return;
            costsPrepared = true;
            var items = Scope.OfTenant(Db, Tenant, Db.FinanceItemSet).Where(i => i.Scenario == null).ToList();

            if (saving != null && saving.Scenario == null && !items.Any(i => i.Id == saving.Id)) items.Add(saving);

            var netted = new List<(FinanceItem Item, Company Company, string Merchant)>();
            foreach (var item in items.Where(i => RegularCost(i) || OneOffEstimate(i)).OrderByDescending(i => Math.Abs(i.Amount)).ThenBy(i => i.Id))
            {
                var company = SupplierOf(item);

                var merchant = company == null && item.Person == null && FinanceLedger.EstimateOnly(item) ? FinanceBalance.KnownMerchant(item.Name) : "";
                if (company == null && merchant.Length == 0) continue;
                netted.Add((item, company, merchant));
                if (!RegularCost(item)) continue;
                costItems.Add((item, company, merchant));
                Cover(item, company, merchant);
            }
            var first = DocsFrom;
            var to = To;

            docs = FinanceLedger.WithUnsaved(Db, Tenant, Scope.OfTenant(Db, Tenant, Db.FinanceEntrySet)
                .Where(e => e.Scenario == null && e.Kind == FinanceEntryKind.COST && e.Company != null && e.Month >= first && e.Month <= To
                    && (e.Source == FinanceSource.IN_INVOICE || e.Source == FinanceSource.ORDER_COST)).ToList(),
                    e => e.Scenario == null && e.Kind == FinanceEntryKind.COST && e.Company != null && e.Month >= first && e.Month <= to
                        && (e.Source == FinanceSource.IN_INVOICE || e.Source == FinanceSource.ORDER_COST))
                .GroupBy(e => e.Company.Id).ToDictionary(g => g.Key, g => g.OrderBy(e => e.Month).ThenBy(e => e.SourceKey, StringComparer.Ordinal).ToList());
            foreach (var (item, company, merchant) in netted)
                foreach (var m in FinanceLedger.Occurrences(item, DocsFrom, To).Where(m => !RegularCost(item) || !Shadowed(item, company, merchant, m)))
                {
                    var amount = PlannedOf(item, m);
                    if (amount > 0m) replaced[(item.Id, m)] = Replacing(DocsOf(company, merchant, item.CostCategory, m), amount);
                }
        }

        private decimal Replacing(List<FinanceEntry> list, decimal want) => FinanceBalance.Take(left, list, e => e.AmountBase, want);

        private decimal PlannedOf(FinanceItem item, DateTime m) => FinanceLedger.EstimateOnly(item)
            ? Base(Math.Abs(item.Amount), item.Currency)
            : Rates.ToBase(item.Amount, item.Currency?.Code ?? Rates.BaseCode, m);

        private List<FinanceEntry> DocsOf(Company company, string merchant, CostCategory category, DateTime m)
        {
            if (company != null) return docs.TryGetValue(company.Id, out var list) ? list.Where(e => e.Month == m).ToList() : new List<FinanceEntry>();
            if (merchant.Length == 0) return new List<FinanceEntry>();
            return docs.Values.SelectMany(l => l).Where(e => e.Month == m && MerchantOf(e.Company) == merchant
                && (e.CostCategory == null || category != null && e.CostCategory.Id == category.Id)).ToList();
        }

        private bool Shadowed(FinanceItem item, Company company, string merchant, DateTime m) =>
            (company != null || merchant.Length > 0) && costItems.Any(o => o.Item.Id != item.Id
                && (company != null ? o.Company != null && o.Company.Id == company.Id : o.Company == null && o.Merchant == merchant) && Starts(o.Item, m)
                && o.Item.CostCategory?.Id == item.CostCategory?.Id && FinanceLedger.StepMonths(o.Item.Frequency) == FinanceLedger.StepMonths(item.Frequency)
                && Inside(o.Item, item));

        private static bool OneOffEstimate(FinanceItem i) =>
            i.Method == FinanceMethod.ONE_OFF && FinanceLedger.EstimateOnly(i) && (i.Kind ?? FinanceEntryKind.COST) == FinanceEntryKind.COST && !FinanceBalance.IsOwner(i);

        private static (DateTime From, DateTime To) Validity(FinanceItem i) =>
            (Fin.MonthOf(Fin.RealOrNull(i.ValidFrom) ?? Clock.Today), Fin.RealOrNull(i.ValidTo) is DateTime t ? Fin.MonthOf(t) : DateTime.MaxValue);

        private static bool Inside(FinanceItem inner, FinanceItem outer)
        {
            var a = Validity(inner);
            var b = Validity(outer);
            return a.From >= b.From && a.To <= b.To && (a.From > b.From || a.To < b.To);
        }

        private void Recurring()
        {
            foreach (var item in Scope.OfTenant(Db, Tenant, Db.FinanceItemSet).Where(i => i.Scenario == null).ToList().Where(i => !FinanceLedger.EstimateOnly(i)))
                RecurringOf(item);
        }

        private void RecurringOf(FinanceItem item)
        {
            var regular = costItems.FirstOrDefault(x => x.Item.Id == item.Id);
            foreach (var r in FinanceLedger.RecurringRows(Db, item, Settings, Rates, CostsFrom, To))
            {
                var m = Fin.MonthOf(r.Month);

                if (Rolling && m < Next && !InForecastThisMonth(item)) continue;
                var amount = r.AmountBase;
                var vat = r.VatBase;

                if (regular.Item != null)
                {
                    if (Shadowed(item, regular.Company, regular.Merchant, m)) continue;
                    var taken = replaced.TryGetValue((item.Id, m), out var x) ? x : 0m;
                    if (taken != 0m)
                    {
                        vat = amount == 0m ? 0m : Fin.R2(vat * (amount - taken) / amount);
                        amount = Fin.R2(amount - taken);
                    }
                }
                Budgeted(r.Kind, r.Name, r.Month, amount, vat, r.CashDate, r.Company, r.Sale, r.CostCategory, item, r.Key, GroupOf(item));
            }
        }

        private readonly HashSet<(Guid, DateTime)> covered = new HashSet<(Guid, DateTime)>();

        private readonly HashSet<(string, DateTime, Guid)> coveredMerchants = new HashSet<(string, DateTime, Guid)>();
        private readonly Dictionary<Guid, string> merchants = new Dictionary<Guid, string>();
        private string MerchantOf(Company c) => c == null ? "" : merchants.TryGetValue(c.Id, out var k) ? k : merchants[c.Id] = FinanceBalance.KnownMerchant(c.Name);
        private List<(Guid Company, string Product, DateTime From, DateTime To)> held = new List<(Guid, string, DateTime, DateTime)>();

        private bool Covered(FinanceEntry e, DateTime m)
        {
            if (e.Company == null) return false;
            if (covered.Contains((e.Company.Id, m))) return true;
            var k = MerchantOf(e.Company);
            return k.Length > 0 && (e.CostCategory == null ? coveredMerchants.Any(x => x.Item1 == k && x.Item2 == m) : coveredMerchants.Contains((k, m, e.CostCategory.Id)));
        }

        private void HeldRevenue()
        {
            held = Scope.OfTenant(Db, Tenant, Db.FinanceItemSet).Where(i => i.Scenario == null && i.EstimateOnly && i.Company != null).ToList()
                .Where(i => FinanceLedger.EstimateOnly(i) && i.Kind == FinanceEntryKind.REVENUE && i.Method != FinanceMethod.ONE_OFF && i.Method != FinanceMethod.MARKETING && !FinanceBalance.IsOwner(i))
                .Select(i => (i.Company.Id, Products.ProductOf(i.Name), Fin.MonthOf(Fin.RealOrNull(i.ValidFrom) ?? From), Fin.RealOrNull(i.ValidTo) is DateTime t ? Fin.MonthOf(t) : DateTime.MaxValue)).ToList();
        }

        private bool Held(Company company, string product, DateTime month) =>
            company != null && held.Any(h => h.Company == company.Id && h.Product == product && month >= h.From && month <= h.To);

        private void EstimateOnly()
        {
            foreach (var item in Scope.OfTenant(Db, Tenant, Db.FinanceItemSet).Where(i => i.Scenario == null && i.EstimateOnly).ToList().Where(FinanceLedger.EstimateOnly)
                .OrderByDescending(i => i.Amount).ThenBy(i => i.Id).ToList())
                if (item.Method == FinanceMethod.MARKETING) NewCustomers(item);
                else Estimated(item);
        }

        private void Estimated(FinanceItem item)
        {
            var revenue = item.Kind == FinanceEntryKind.REVENUE;
            var owner = FinanceBalance.IsOwner(item);
            var company = SupplierOf(item);
            var regular = costItems.FirstOrDefault(x => x.Item.Id == item.Id);

            var costsFrom = Rolling && FinanceAssumptions.OpenFrom(Db, Tenant) is var open && open < CostsFrom && CostsFrom == Fin.ThisMonth ? open : CostsFrom;
            foreach (var m in FinanceLedger.Occurrences(item, owner ? Fin.ThisMonth : revenue ? Next : costsFrom, To))
            {
                var cash = FinanceLedger.CashDateOf(item, m, Settings);
                var amount = Base(Math.Abs(item.Amount), item.Currency);
                if (amount <= 0m) continue;
                if (owner)
                {
                    if (Fin.MonthOf(cash) >= Next) Add(FinanceEntryKind.CASH_OTHER, item.Name, m, revenue ? amount : -amount, 0m, cash, company, null, null, item.CostCategory, item,
                        key: ItemKey(item, m), group: FinanceCashGroup.OTHER);
                }
                else if (revenue)
                    ItemRevenue(item, item.Name, m, amount, item.Company, item.Sale);
                else
                {
                    if (regular.Item != null && Shadowed(item, regular.Company, regular.Merchant, m)) continue;
                    var rest = Fin.R2(amount - (replaced.TryGetValue((item.Id, Fin.MonthOf(m)), out var x) ? x : 0m));
                    Budgeted(FinanceEntryKind.COST, item.Name, m, rest, ItemVat(item, rest), cash, company, item.Sale, item.CostCategory, item, ItemKey(item, m), GroupOf(item), since: costsFrom);
                }
            }
        }

        private void Cover(FinanceItem item, Company company, string merchant)
        {
            var validFrom = Fin.MonthOf(Fin.RealOrNull(item.ValidFrom) ?? CostsFrom);
            var validTo = Fin.RealOrNull(item.ValidTo) is DateTime vt ? Fin.MonthOf(vt) : DateTime.MaxValue;
            foreach (var m in Fin.Months(CostsFrom, To).Where(m => m >= validFrom && m <= validTo))
                if (company != null) covered.Add((company.Id, m));
                else coveredMerchants.Add((merchant, m, item.CostCategory?.Id ?? Guid.Empty));
        }

        private void NewCustomers(FinanceItem item)
        {
            var start = FirstMonth(item);
            if (start < Next) start = Next;
            foreach (var (m, won, joining, customers) in FinanceLedger.NewCustomers(item, start, To))
            {
                if (item.CostPerLead > 0m && won) ItemCost(item, FinanceEntryKind.COST, item.Name + ": spend", m, Fin.R2(Base(item.Amount, item.Currency)), part: ":spend");
                var rev = Base(customers * item.CustomerMonthly + joining * item.CustomerOneOff, item.Currency);
                if (rev > 0m) ItemRevenue(item, item.Name + ": new customers", m, rev, part: ":new");
            }
        }

        private readonly Dictionary<Guid, decimal> runRateByCategory = new Dictionary<Guid, decimal>();

        private static bool SupplierCost(FinanceEntry e) => e.Source == FinanceSource.IN_INVOICE || e.Source == FinanceSource.ORDER_COST;

        private static bool Advance(FinanceEntry e) => e.Source == FinanceSource.IN_INVOICE && FinanceLedger.IsAdvance(e.Name);

        private void RunRate()
        {
            var from = Fin.ThisMonth.AddMonths(-6);
            var actual = Scope.OfTenant(Db, Tenant, Db.FinanceEntrySet)
                .Where(e => e.Scenario == null && e.Month >= from && e.Month < Fin.ThisMonth).ToList();
            var revenue6 = actual.Where(e => e.Kind == FinanceEntryKind.REVENUE).Sum(e => e.AmountBase);
            var supplier = actual.Where(e => e.Kind == FinanceEntryKind.COST && SupplierCost(e)).ToList();
            var contractors = Contractors(supplier);
            var (costs, weight) = RunRateCosts(supplier.Where(e => e.Company == null || !contractors.ContainsKey(e.Company.Id)).ToList(), from);
            foreach (var g in costs.GroupBy(e => e.CostCategory?.Id ?? Guid.Empty))
                RunRateOf(g, weight, revenue6, new HashSet<Guid>(contractors.Keys));

            foreach (var c in contractors.Values.OrderBy(c => c.Company.Name).ThenBy(c => c.Company.Id))
                ContractorRows(c);
        }

        private sealed class Contractor
        {
            public Company Company;
            public CostCategory Category;
            public decimal Average, High, VatShare;
        }

        private Dictionary<Guid, Contractor> Contractors(List<FinanceEntry> costs)
        {
            var from5 = Fin.ThisMonth.AddMonths(-5);
            var from3 = Fin.ThisMonth.AddMonths(-3);
            var ended = Fin.EndedContractors(Db, Tenant, Next);
            var result = new Dictionary<Guid, Contractor>();
            CostCategory MainCategory(IEnumerable<FinanceEntry> docs) =>
                docs.Where(e => e.CostCategory != null).GroupBy(e => e.CostCategory.Id).OrderByDescending(x => x.Sum(e => e.AmountBase)).Select(x => x.First().CostCategory).FirstOrDefault();
            foreach (var g in costs.Where(e => e.Company != null && e.Month >= from5).GroupBy(e => e.Company.Id))
            {
                var all = g.ToList();
                var docsOf = all.Any(e => !Advance(e)) ? all.Where(e => !Advance(e)).ToList() : all;
                if (ended.Contains(g.Key) || docsOf.Select(e => e.Month).Distinct().Count() < 3) continue;
                var last = docsOf.Where(e => e.Month >= from3).ToList();
                var category = MainCategory(last) ?? MainCategory(docsOf);
                if (category != null && category.Variable) continue;
                var sums = Fin.Months(from3, Fin.ThisMonth.AddMonths(-1)).Select(m => last.Where(e => e.Month == m).Sum(e => e.AmountBase)).ToList();
                var total = last.Sum(e => e.AmountBase);
                result[g.Key] = new Contractor
                {
                    Company = all[0].Company,
                    Category = category,
                    Average = sums.Average(),
                    High = sums.Max(),
                    VatShare = total == 0m ? 0m : last.Sum(e => e.VatBase) / total,
                };
            }
            return result;
        }

        private void ContractorRows(Contractor c)
        {
            var factor = Scenario.CostPercent / 100m;
            var merchant = MerchantOf(c.Company);
            foreach (var m in Fin.Months(CostsFrom, To))
            {
                var viaMerchant = merchant.Length > 0 && (c.Category == null ? coveredMerchants.Any(x => x.Item1 == merchant && x.Item2 == m)
                    : coveredMerchants.Contains((merchant, m, c.Category.Id)));
                var above = covered.Contains((c.Company.Id, m)) || viaMerchant;
                var level = covered.Contains((c.Company.Id, m)) ? ItemLevel(c.Company, m) : 0m;
                if (viaMerchant) level += TakeMerchantLevel(merchant, c.Category, m, Math.Max(0m, c.Average * factor - level));
                var amount = c.Average * factor - level;
                if (m == Next) AddToCategory(c.Category, Math.Max(0m, amount));

                if (above && amount <= 0m) continue;
                var high = Math.Max(0m, c.High * factor - level);
                var taken = m >= DocsFrom ? Replacing(DocsOf(c.Company, "", null, m), high) : 0m;
                var rest = Fin.R2(Math.Max(0m, amount - taken));
                var restHigh = Fin.R2(Math.Max(0m, high - taken));
                var row = Budgeted(FinanceEntryKind.COST, "Supplier: " + (c.Company.Name ?? "") + (above ? AboveItemSuffix : ""), m, rest, Fin.R2(rest * c.VatShare), Fin.DayIn(m, 29),
                    c.Company, null, c.Category, null, $"sup:{c.Company.Id}:{m:yyyy-MM}", FinanceCashGroup.CONTRACTORS);
                if (row != null && restHigh > rest) row.AmountHigh = restHigh;
            }
        }

        private void AddToCategory(CostCategory category, decimal amount)
        {
            var key = category?.Id ?? Guid.Empty;
            runRateByCategory[key] = (runRateByCategory.TryGetValue(key, out var v) ? v : 0m) + amount;
        }

        private decimal ItemLevel(Company company, DateTime m) =>
            Level(costItems.Where(x => x.Company != null && x.Company.Id == company.Id && Starts(x.Item, m)).ToList(), m).Sum(x => x.Monthly);

        private List<(FinanceItem Item, decimal Monthly)> Level(List<(FinanceItem Item, Company Company, string Merchant)> valid, DateTime m) =>
            valid.Where(x => !valid.Any(o => o.Item.Id != x.Item.Id && o.Item.CostCategory?.Id == x.Item.CostCategory?.Id
                    && FinanceLedger.StepMonths(o.Item.Frequency) == FinanceLedger.StepMonths(x.Item.Frequency) && Inside(x.Item, o.Item)))
                .Select(x => (x.Item, PlannedOf(x.Item, m) / Math.Max(1, FinanceLedger.StepMonths(x.Item.Frequency)))).ToList();

        private readonly Dictionary<(Guid, DateTime), decimal> merchantLeft = new Dictionary<(Guid, DateTime), decimal>();

        private decimal TakeMerchantLevel(string merchant, CostCategory category, DateTime m, decimal want)
        {
            var taken = 0m;
            var items = costItems.Where(x => x.Company == null && x.Merchant == merchant && Starts(x.Item, m)
                && (category == null || x.Item.CostCategory?.Id == category.Id)).ToList();
            foreach (var (item, monthly) in Level(items, m))
            {
                var left = merchantLeft.TryGetValue((item.Id, m), out var l) ? l : monthly;
                var take = Math.Min(left, want - taken);
                merchantLeft[(item.Id, m)] = left - take;
                taken += take;
            }
            return taken;
        }

        private (List<FinanceEntry> Costs, Func<FinanceEntry, decimal> Weight) RunRateCosts(List<FinanceEntry> costs, DateTime from)
        {
            var advanceOnly = new HashSet<Guid>(costs.Where(e => e.Company != null).GroupBy(e => e.Company.Id).Where(g => g.All(Advance)).Select(g => g.Key));
            bool Doc(FinanceEntry e) => !Advance(e) || advanceOnly.Contains(e.Company.Id);
            var monthsOf = costs.Where(e => e.Company != null && Doc(e)).GroupBy(e => e.Company.Id).ToDictionary(g => g.Key, g => g.Select(e => e.Month).Distinct().ToList());
            var single = monthsOf.Where(kv => kv.Value.Count < 2).Select(kv => kv.Key).ToList();
            var earlierFrom = from.AddMonths(-12);
            var other = single.Count == 0 ? new List<FinanceEntry>() : Scope.OfTenant(Db, Tenant, Db.FinanceEntrySet)
                .Where(e => e.Scenario == null && e.Kind == FinanceEntryKind.COST && e.Company != null && e.Month >= earlierFrom && (e.Month < from || e.Month >= Fin.ThisMonth)
                    && single.Contains(e.Company.Id) && (e.Source == FinanceSource.IN_INVOICE || e.Source == FinanceSource.ORDER_COST)).ToList().Where(Doc).ToList();
            var weights = single.ToDictionary(id => id, id =>
            {
                var before = other.Where(e => e.Company.Id == id && e.Month < from).Select(e => e.Month).ToList();
                return before.Count > 0 ? Math.Min(1m, 6m / Math.Max(1, Fin.MonthsBetween(before.Max(), monthsOf[id][0]))) : other.Any(e => e.Company.Id == id) ? 1m : 0m;
            });
            var ended = Fin.EndedContractors(Db, Tenant, Next);
            decimal W(FinanceEntry e) => e.Company != null && weights.TryGetValue(e.Company.Id, out var w) ? w : 1m;
            return (costs.Where(e => e.Company == null || (monthsOf.ContainsKey(e.Company.Id) && W(e) > 0m && !ended.Contains(e.Company.Id))).ToList(), W);
        }

        private void RunRateOf(IGrouping<Guid, FinanceEntry> g, Func<FinanceEntry, decimal> w, decimal revenue6, HashSet<Guid> contractors)
        {
            var category = g.First().CostCategory;
            var all = g.Sum(e => e.AmountBase * w(e));
            if (all <= 0m) return;
            var vatShare = g.Sum(e => e.VatBase * w(e)) / all;
            var factor = Scenario.CostPercent / 100m;
            decimal Total(DateTime m) => g.Where(e => !Covered(e, m)).Sum(e => e.AmountBase * w(e));
            runRateByCategory[g.Key] = Total(Next) / 6m * factor;
            var key = g.Key == Guid.Empty ? "none" : g.Key.ToString();
            foreach (var m in Fin.Months(CostsFrom, To))
            {
                var total = Total(m);
                if (total <= 0m) continue;
                var amount = category != null && category.Variable && revenue6 > 0m ? total / revenue6 * RevenueOf(m) * factor : total / 6m * factor;
                if (m >= DocsFrom)
                    amount = Math.Max(0m, amount - Replacing(docs.Values.SelectMany(l => l).Where(e => e.Month == m && (e.CostCategory?.Id ?? Guid.Empty) == g.Key
                        && !contractors.Contains(e.Company.Id) && !Covered(e, m)).ToList(), amount));

                Budgeted(FinanceEntryKind.COST, "Run-rate: " + (category?.Name ?? OtherCosts), m, Fin.R2(amount), Fin.R2(amount * vatShare), Fin.DayIn(m, 29),
                    category: category, key: $"run:{key}:{m:yyyy-MM}", group: FinanceCashGroup.RUNNING_COSTS);
            }
        }

        private void ScenarioItemsCost(IEnumerable<FinanceItem> items)
        {
            foreach (var item in items)
            {
                var first = FirstMonth(item);
                if (IsPlain(item))
                {
                    if (item.Kind != FinanceEntryKind.REVENUE)
                        foreach (var m in FinanceLedger.Occurrences(item, From, To))
                            ItemCost(item, item.Kind ?? FinanceEntryKind.COST, item.Name, m, Base(Amount(item, m, first), item.Currency), item.Company, item.Sale);
                }
                else if (item.Method == FinanceMethod.PERCENT_OF_REVENUE)
                    foreach (var m in Months(item, first < From ? From : first))
                        ItemCost(item, item.Kind ?? FinanceEntryKind.COST, item.Name, m, Fin.R2(RevenueOf(m) * item.Percent / 100m), item.Company, item.Sale);
                else if (item.Method == FinanceMethod.HIRE)
                    foreach (var m in Months(item, first))
                    {
                        var payDay = FinanceLedger.CashDateOf(item, m, Settings);
                        OnItsDay(Add(FinanceEntryKind.COST, item.Name + ": salary and contributions", m, Fin.R2(Base(FinanceLedger.PersonCost(item, Settings) + (m == first ? item.OneOffCost : 0m), item.Currency)), 0m,
                            payDay, category: item.CostCategory, item: item, key: ItemKey(item, m, ":salary"), group: FinanceCashGroup.SALARIES), item, m, payDay);
                    }
                else if (item.Method == FinanceMethod.MARKETING)
                    foreach (var m in Months(item, first))
                        ItemCost(item, FinanceEntryKind.COST, item.Name + ": spend", m, Base(item.Amount, item.Currency), part: ":spend");
                else if (item.Method == FinanceMethod.COST_SAVING)
                    foreach (var m in Months(item, first < Next ? Next : first))
                        Saving(item, m);
            }
        }

        private void Saving(FinanceItem item, DateTime m)
        {
            var saving = Base(item.Amount, item.Currency);
            if (item.Percent > 0m && item.CostCategory != null && runRateByCategory.TryGetValue(item.CostCategory.Id, out var rr))
                saving += rr * item.Percent / 100m;
            var payDay = FinanceLedger.CashDateOf(item, m, Settings);
            OnItsDay(Add(FinanceEntryKind.COST, item.Name + ": saving", m, -Fin.R2(saving), -Fin.R2(saving * item.VatPercent / 100m), payDay,
                category: item.CostCategory, item: item, key: ItemKey(item, m, ":saving"), group: FinanceCashGroup.RUNNING_COSTS), item, m, payDay);
        }
    }
}
