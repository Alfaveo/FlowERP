namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

public static class FinanceQuery
{
    public static bool CanSee(AppDatabase db, IBusinessContext<UserProfile> ctx) => Access.Can(ctx, db, Permission.ReportsView);

    public static FinanceView View(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        SavedView(db, ctx) ?? new FinanceView { Period = FinancePeriod.LAST_12M };

    public static FinanceView ViewToSave(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = Fin.Current(db, ctx);
        var user = TenantContext.UserOf(ctx);
        var why = Access.Why(ctx, db, Permission.ReportsView);
        if (why != null || tenant == null || user == null)
            throw new BusinessException(why ?? string.Format(App.Translations.MsgTenancyNotMemberAny, string.Format(App.Translations.MsgTenancyPermissionOf, Permission.ReportsView)));
        var view = Scope.OfTenant(db, tenant, db.FinanceViewSet).Where(v => v.User == user).OrderBy(v => v.DateCreated).FirstOrDefault();
        if (view != null)
            return view;
        view = db.FinanceViewSet.Add(new FinanceView { Tenant = tenant, User = user, Period = FinancePeriod.LAST_12M });
        return view;
    }

    public static FinanceView SavedView(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = Fin.Current(db, ctx);
        var user = TenantContext.UserOf(ctx);
        if (tenant == null || user == null || !CanSee(db, ctx)) return null;
        return Scope.OfTenant(db, tenant, db.FinanceViewSet).Where(v => v.User == user).OrderBy(v => v.DateCreated).FirstOrDefault();
    }

    public static FinancePeriod SavedPeriod(AppDatabase db, IBusinessContext<UserProfile> ctx) => SavedView(db, ctx)?.Period ?? FinancePeriod.LAST_12M;
    public static DateTime? SavedFrom(AppDatabase db, IBusinessContext<UserProfile> ctx) => SavedView(db, ctx)?.ValidFrom;
    public static DateTime? SavedTo(AppDatabase db, IBusinessContext<UserProfile> ctx) => SavedView(db, ctx)?.ValidTo;

    public static (DateTime From, DateTime To) Range(FinanceView view)
    {
        var (from, to) = PeriodRange(view);
        if (from < Fin.Start) from = Fin.Start;
        return (from, to < from ? from : to);
    }

    private static (DateTime From, DateTime To) PeriodRange(FinanceView view)
    {
        var now = Fin.ThisMonth;
        switch (view?.Period?.Code)
        {
            case nameof(FinancePeriod.THIS_YEAR): return (new DateTime(now.Year, 1, 1), new DateTime(now.Year, 12, 1));
            case nameof(FinancePeriod.LAST_YEAR): return (new DateTime(now.Year - 1, 1, 1), new DateTime(now.Year - 1, 12, 1));
            case nameof(FinancePeriod.NEXT_12M): return (now, now.AddMonths(11));
            case nameof(FinancePeriod.CUSTOM):
                var from = Fin.MonthOf(Fin.RealOrNull(view.ValidFrom) ?? now.AddMonths(-11));
                var to = Fin.MonthOf(Fin.RealOrNull(view.ValidTo) ?? now);
                return to < from ? (from, from) : (from, to > from.AddMonths(59) ? from.AddMonths(59) : to);
            default: return (now.AddMonths(-11), now);
        }
    }

    public static List<DateTime> MonthsOf(FinanceView view)
    {
        var (from, to) = Range(view);
        return Fin.Months(from, to).ToList();
    }

    public static FinanceScenario ScenarioOf(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view) =>
        Realistic(db, Fin.Current(db, ctx));

    public static FinancePlan RollingPlan(AppDatabase db, Tenant tenant) =>
        Scope.OfTenant(db, tenant, db.FinancePlanSet).Where(p => p.Status == FinancePlanStatus.ROLLING).OrderBy(p => p.DateCreated).FirstOrDefault();

    public static FinanceScenario Realistic(AppDatabase db, Tenant tenant) => FinanceForecast.Realistic(RollingPlan(db, tenant));

    public static IQueryable<FinanceScenario> Scenarios(IQueryable<FinanceScenario> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Scope.OfTenant(db, Fin.Current(db, ctx), set).Where(s => s.Plan.Status != FinancePlanStatus.ARCHIVED && s.Type != FinanceScenarioType.WHAT_IF);

    public static string ViewText(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {
        var (from, to) = Range(view);
        var scenario = ScenarioOf(db, ctx, view);
        var tenant = Fin.Current(db, ctx);
        return string.Format(App.Translations.MsgFinViewText, Fin.MonthYear(from), Fin.MonthYear(to), Fin.CurrencyText(Fin.BaseCode(db, tenant))) + " "
            + (scenario?.ComputedAt is DateTime at ? string.Format(App.Translations.MsgFinViewComputed, Fin.Date(at), at.ToString("HH:mm")) : App.Translations.MsgFinViewNotComputed);
    }

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<string, object>> Cache = new ConditionalWeakTable<AppDatabase, Dictionary<string, object>>();

    public static T Cached<T>(AppDatabase db, string key, Func<T> make)
    {
        var c = Cache.GetOrCreateValue(db);
        if (c.TryGetValue(key, out var v) && v is T t) return t;
        var made = make();
        c[key] = made;
        return made;
    }

    public static List<FinanceEntry> Actual(AppDatabase db, Tenant tenant, DateTime from, DateTime to) =>
        Cached(db, $"a:{tenant?.Id}:{from:yyyyMM}:{to:yyyyMM}", () =>
            Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => e.Scenario == null && e.Month >= from && e.Month <= to).ToList());

    public static List<FinanceEntry> Planned(AppDatabase db, FinanceScenario scenario, DateTime from, DateTime to) =>
        scenario == null ? new List<FinanceEntry>() : Cached(db, $"p:{scenario.Id}:{from:yyyyMM}:{to:yyyyMM}", () =>

            FinanceForecast.Counted(scenario, db.FinanceEntrySet.Where(e => e.Scenario == scenario).Where(FinanceManual.InMonths(from, to)).ToList()));

    public static List<FinanceEntry> Combined(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {
        var (from, to) = Range(view);
        var tenant = Fin.Current(db, ctx);
        var scenario = ScenarioOf(db, ctx, view);
        var now = Fin.ThisMonth;
        var list = new List<FinanceEntry>();

        var skip = to >= now ? FinanceForecast.JournalRowsItWrites(db, tenant, scenario) : FinanceForecast.JournalSkip.None;
        if (from <= now) list.AddRange(Actual(db, tenant, from, to < now ? to : now).Where(e => !FinanceResult.OnlyExpected(db, tenant, e))
            .Where(e => !skip.Any || Fin.MonthOf(e.Month) != skip.Month || !skip.Skips(false, e.Source?.Code, e.PlanItem?.Id, e.Month)));

        if (to >= now) list.AddRange(Planned(db, scenario, from > now ? from : now, to).Where(e => !IsBudgetOnly(e)));
        return list;
    }

    public static bool IsBudgetOnly(FinanceEntry e) =>
        e.Scenario != null && e.Kind == FinanceEntryKind.COST && e.CashDate == null && e.Month <= Fin.ThisMonth;

    public static string CategoryName(FinanceEntry e) =>
        e.CostCategory?.Name ?? (IsHire(e) ? "Salaries" : "Not classified");

    public static string CategoryLabel(FinanceEntry e) =>
        e.CostCategory?.Name ?? (IsHire(e) ? App.Translations.FinBdSalaries : App.Translations.MsgFinNotClassified);

    private static bool IsHire(FinanceEntry e) => e.PlanItem != null && e.PlanItem.Method == FinanceMethod.HIRE;

    public static decimal Revenue(IEnumerable<FinanceEntry> list) => list.Where(e => e.Kind == FinanceEntryKind.REVENUE).Sum(e => FinanceForecast.AmountOf(e));
    public static decimal Costs(IEnumerable<FinanceEntry> list) => list.Where(e => e.Kind == FinanceEntryKind.COST).Sum(e => FinanceForecast.AmountOf(e));
    public static decimal Labour(IEnumerable<FinanceEntry> list) => list.Where(e => e.Kind == FinanceEntryKind.LABOUR).Sum(e => e.AmountBase);

    public sealed class Totals
    {
        public decimal Revenue, Costs;
        public bool WithForecast;
    }

    public static Totals ActualTotalsOf(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {
        var tenant = Fin.Current(db, ctx);
        if (tenant == null) return new Totals();
        var (from, to) = Range(view);
        var actualTo = to < Fin.ThisMonth ? to : Fin.ThisMonth;
        if (from > actualTo) return new Totals();

        var actual = Actual(db, tenant, from, actualTo).Where(e => !FinanceResult.OnlyExpected(db, tenant, e) && !FinanceResult.IsPlannedIncome(e)).ToList();
        return new Totals { Revenue = Revenue(actual), Costs = Costs(actual), WithForecast = false };
    }

    public static decimal Mrr(AppDatabase db, Tenant tenant)
    {
        var rates = FinanceRates.Of(db, tenant);

        var currencyOf = Scope.OfTenant(db, tenant, db.SalesSubscriptionSet).Select(s => new { s.Id, Code = s.Sale.Currency.Code }).ToList()
            .ToDictionary(s => s.Id, s => s.Code);
        var canceled = SaleStatus.CANCELED;
        return Scope.OfTenant(db, tenant, db.SalesSubscriptionSet).Where(s => s.Sale == null || s.Sale.Status != canceled).ToList().Where(s => CaseLines.Running(s, Clock.Today)).Sum(s =>
        {
            var code = currencyOf.TryGetValue(s.Id, out var c) ? c : s.Sale?.Currency?.Code;
            return rates.ToBase(MonthlyNet(s), code ?? rates.BaseCode, Clock.Today);
        });
    }

    internal static decimal MonthlyNet(SalesSubscription s)
    {
        var f = Fin.FrequencyOf(s);
        var per = Fin.PerMonth(f);
        return CaseLines.PeriodNet(s) * (per != 1m ? per : 1m / FinanceLedger.StepMonths(f));
    }

    public static decimal Overdue(AppDatabase db, Tenant tenant) => OverdueOf(db, tenant).Amount;

    public sealed class OpenReceivable
    {
        public OutgoingInvoice Invoice;
        public string Currency = "";
        public decimal Remaining, InBase;
        public DateTime Due;
    }

    public static List<OpenReceivable> Receivables(AppDatabase db, Tenant tenant, bool? due)
    {
        if (tenant == null) return new List<OpenReceivable>();
        return Cached(db, $"receivables:{tenant.Id}:{due}", () =>
        {
            var rates = FinanceRates.Of(db, tenant);
            var today = Clock.Today;
            var soonTo = today.AddDays(14);
            var noDate = Fin.NoDate;

            var query = Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet)
                .Where(i => i.Status != OutgoingInvoiceStatus.DRAFT && i.Status != OutgoingInvoiceStatus.CANCELLED && i.Status != OutgoingInvoiceStatus.PAID);
            if (due == true) query = query.Where(i => i.DueDate < today);
            else if (due == false) query = query.Where(i => (i.DueDate >= today && i.DueDate < soonTo.AddDays(1)) || i.DueDate <= noDate);

            return query
                .Include(i => i.Items).ThenInclude(l => l.Item)
                .Include(i => i.Items).ThenInclude(l => l.Service)
                .Include(i => i.SaleInvoiceBridges).ThenInclude(b => b.Sale).ThenInclude(s => s.Customer).ThenInclude(c => c.Company)
                .Include(i => i.SaleOrders).ThenInclude(o => o.Sale).ThenInclude(s => s.Customer).ThenInclude(c => c.Company)
                .AsSplitQuery().ToList()
                .Select(i => (Invoice: i, Amounts: AmountsOf(db, i), Due: DueDayOf(i)))
                .Where(x => InvoiceAmounts.IsOpen(x.Invoice) && x.Amounts.Remaining > 0m
                    && (due == null || (due == true ? x.Due < today : x.Due >= today && x.Due <= soonTo)))
                .Select(x =>
                {
                    var code = string.IsNullOrWhiteSpace(x.Amounts.Currency) ? rates.BaseCode : x.Amounts.Currency.Trim().ToUpperInvariant();
                    var inBase = InvoiceAmounts.RemainingInBase(db, x.Invoice, (amount, c, day) => rates.ToBase(amount, string.IsNullOrEmpty(c) ? rates.BaseCode : c, day), x.Amounts);
                    return new OpenReceivable { Invoice = x.Invoice, Currency = code, Remaining = x.Amounts.Remaining, InBase = inBase, Due = x.Due };
                })
                .OrderBy(r => r.Due)
                .ToList();
        });
    }

    public static DateTime DueDayOf(OutgoingInvoice invoice) =>
        Fin.RealOrNull(invoice.DueDate) ?? (Fin.RealOrNull(invoice.IssueDate) ?? invoice.DateCreated.Date).AddDays(14);

    public static bool IsOverdue(AppDatabase db, OutgoingInvoice invoice) =>
        invoice != null && AmountsOf(db, invoice).Remaining > 0m && DueDayOf(invoice) < Clock.Today;

    public static decimal InBase(IEnumerable<OpenReceivable> receivables) =>
        Math.Round(receivables.Sum(r => r.InBase), 0, MidpointRounding.AwayFromZero);

    public sealed class OverdueSummary
    {
        public decimal Amount;
        public int Count;
        public int OldestDays;
    }

    public static OverdueSummary OverdueOf(AppDatabase db, Tenant tenant)
    {
        var summary = new OverdueSummary();
        var overdue = Receivables(db, tenant, true);
        summary.Amount = InBase(overdue);
        summary.Count = overdue.Count;
        summary.OldestDays = overdue.Count == 0 ? 0 : (int)(Clock.Today - overdue.Min(r => r.Due.Date)).TotalDays;
        return summary;
    }

    private static readonly FinanceCache<MonthSums> KeptMonths = new FinanceCache<MonthSums>();
    private static readonly FinanceCache<Parts> KeptCustomers = new FinanceCache<Parts>(), KeptCategories = new FinanceCache<Parts>();

    private static T KeptOfCombined<T>(FinanceCache<T> cache, AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view, Func<List<FinanceEntry>, T> make) where T : class
    {
        var tenant = Fin.Current(db, ctx);
        if (tenant == null) return make(Combined(db, ctx, view));
        var (from, to) = Range(view);
        var scenario = ScenarioOf(db, ctx, view);
        var key = $"overview|{Clock.Today:yyyyMMdd}|{from:yyyyMM}|{to:yyyyMM}|{scenario?.Id}|{scenario?.ComputedAt:yyyyMMddHHmmss}|{(FinanceForecast.WritesThisMonth(scenario) ? "writes" : "")}";
        return cache.Get(tenant, key, () => make(Combined(db, ctx, view)), db);
    }

    private sealed class MonthSums
    {
        public List<decimal>[] Series = new List<decimal>[4];
    }

    private sealed class Parts
    {
        public List<(string Name, bool Flag, decimal Value)> List = new List<(string, bool, decimal)>();
    }

    private static Parts PartsOf(IEnumerable<FinanceEntry> rows, Func<FinanceEntry, (string Name, bool Flag)> partOf, Func<FinanceEntry, decimal> value) =>
        new Parts { List = rows.GroupBy(partOf).Select(g => (g.Key.Name, g.Key.Flag, g.Sum(value))).ToList() };

    public static List<decimal> MonthSeries(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view, bool costs, bool forecast)
    {
        var sums = KeptOfCombined(KeptMonths, db, ctx, view, all =>
        {
            var made = new MonthSums();
            var months = MonthsOf(view);
            foreach (var c in new[] { false, true })
                foreach (var f in new[] { false, true })
                {
                    var list = all.Where(e => (e.Scenario != null || FinanceResult.IsPlannedIncome(e)) == f).ToList();
                    var kind = c ? FinanceEntryKind.COST : FinanceEntryKind.REVENUE;
                    made.Series[(c ? 2 : 0) + (f ? 1 : 0)] = months.Select(m => Math.Round(list.Where(e => FinanceForecast.MonthOf(e) == m && e.Kind == kind).Sum(e => FinanceForecast.AmountOf(e)))).ToList();
                }
            return made;
        });

        return sums.Series[(costs ? 2 : 0) + (forecast ? 1 : 0)].ToList();
    }

    public static List<decimal> CashSeries(AppDatabase db, IBusinessContext<UserProfile> ctx, bool cautious) =>
        CashSeries(db, ctx, null, cautious);

    public static List<decimal> CashSeries(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view, bool cautious)
    {
        var tenant = Fin.Current(db, ctx);
        var scenario = view != null ? ScenarioOf(db, ctx, view) : Realistic(db, tenant);
        if (scenario == null) return new List<decimal>();
        var position = FinancePosition.Of(db, tenant, scenario);
        var line = cautious ? position.Cautious : position.Expected;
        return FinancePosition.MonthEnds(Fin.ThisMonth, Fin.ThisMonth.AddMonths(11)).Select(d => Math.Round(line.BalanceAt(d))).ToList();
    }

    public static List<(string Label, decimal Value)> Top(IEnumerable<(string Label, decimal Value)> values, int top = 7)
    {
        var list = values.Where(v => v.Value > 0m).OrderByDescending(v => v.Value).ToList();
        var result = list.Take(top).Select(v => (v.Label, Math.Round(v.Value))).ToList();
        var rest = list.Skip(top).Sum(v => v.Value);
        if (rest > 0m) result.Add((App.Translations.MsgFinOther, Math.Round(rest)));
        return result;
    }

    public static List<(string Label, decimal Value)> RevenueByCustomer(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {

        var parts = KeptOfCombined(KeptCustomers, db, ctx, view, all =>
            PartsOf(all.Where(e => e.Kind == FinanceEntryKind.REVENUE), e => (e.Company?.Name, e.Company?.Name == null && e.Scenario != null), e => FinanceForecast.AmountOf(e)));
        return Top(parts.List.GroupBy(p => p.Name ?? (p.Flag ? App.Translations.MsgFinForecastNoCustomer : App.Translations.FinBdNoCustomer)).Select(g => (g.Key, g.Sum(p => p.Value))));
    }

    public static List<(string Label, decimal Value)> CostsByCategory(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {

        var parts = KeptOfCombined(KeptCategories, db, ctx, view, all =>
            PartsOf(all.Where(e => e.Kind == FinanceEntryKind.COST), e => (e.CostCategory?.Name, e.CostCategory?.Name == null && IsHire(e)), e => FinanceForecast.AmountOf(e)));
        return Top(parts.List.GroupBy(p => p.Name ?? (p.Flag ? App.Translations.FinBdSalaries : App.Translations.MsgFinNotClassified)).Select(g => (g.Key, g.Sum(p => p.Value))));
    }

    public static FinanceScenario BudgetScenario(AppDatabase db, Tenant tenant) =>
        FinanceForecast.Realistic(FinanceForecast.Budget(db, tenant, Clock.Today));

    public static List<FinanceEntry> BudgetCosts(AppDatabase db, FinanceScenario budget)
    {
        var from = budget.Plan.ValidFrom;
        return db.FinanceEntrySet.Where(e => e.Scenario == budget && e.Month >= from && e.Month <= Fin.ThisMonth && e.Kind == FinanceEntryKind.COST).ToList();
    }

    public static List<FinanceEntry> ActualCosts(AppDatabase db, Tenant tenant, DateTime from, DateTime to) =>
        Actual(db, tenant, from, to).Where(e => e.Kind == FinanceEntryKind.COST).ToList();

    public static List<IncomingInvoice> UnpaidReceived(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!CanSee(db, ctx)) return new List<IncomingInvoice>();
        var tenant = Fin.Current(db, ctx);
        return Cached(db, $"unpaid-received:{tenant?.Id}", () => InvoiceAmounts.UnpaidReceived(db, tenant));
    }

    public static InvoiceAmounts.Amounts AmountsOf(AppDatabase db, IncomingInvoice invoice) =>
        invoice == null ? InvoiceAmounts.Of(invoice) : Cached(db, $"amounts-in:{invoice.Id}", () => InvoiceAmounts.Of(invoice));

    public static IQueryable<IncomingInvoice> UnpaidReceived(IQueryable<IncomingInvoice> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var ids = UnpaidReceived(db, ctx).Select(i => i.Id).ToList();
        return ids.Count == 0 ? set.Where(i => false) : set.Where(i => ids.Contains(i.Id));
    }

    public static List<OutgoingInvoice> OpenIssued(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Receivables(db, ctx, null).Select(r => r.Invoice).ToList();

    public static List<OpenReceivable> Receivables(AppDatabase db, IBusinessContext<UserProfile> ctx, bool? due) =>
        CanSee(db, ctx) ? Receivables(db, Fin.Current(db, ctx), due) : new List<OpenReceivable>();

    public static IQueryable<OutgoingInvoice> OpenIssued(IQueryable<OutgoingInvoice> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var ids = OpenIssued(db, ctx).Select(i => i.Id).ToList();
        return ids.Count == 0 ? set.Where(i => false) : set.Where(i => ids.Contains(i.Id));
    }

    public static InvoiceAmounts.Amounts AmountsOf(AppDatabase db, OutgoingInvoice invoice) =>
        invoice == null ? InvoiceAmounts.Of(db, invoice) : Cached(db, $"amounts-out:{invoice.Id}", () => InvoiceAmounts.Of(db, invoice));

    public static IQueryable<InvoicePayment> Payments(IQueryable<InvoicePayment> set, AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice)
    {
        if (invoice == null || !CanSee(db, ctx)) return set.Where(p => false);
        var id = invoice.Id;
        return Scope.Of(db, ctx, set).Where(p => p.OutgoingInvoice != null && p.OutgoingInvoice.Id == id);
    }

    public static IQueryable<InvoicePayment> Payments(IQueryable<InvoicePayment> set, AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoice invoice)
    {
        if (invoice == null || !CanSee(db, ctx)) return set.Where(p => false);
        var id = invoice.Id;
        return Scope.Of(db, ctx, set).Where(p => p.IncomingInvoice != null && p.IncomingInvoice.Id == id);
    }

    public static IQueryable<FinanceEntry> Entries(IQueryable<FinanceEntry> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        CanSee(db, ctx) ? Scope.OfTenant(db, Fin.Current(db, ctx), set) : set.Where(e => false);

    public static IQueryable<FinanceItem> RecurringItems(IQueryable<FinanceItem> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        CanSee(db, ctx) ? Scope.OfTenant(db, Fin.Current(db, ctx), set).Where(i => i.Scenario == null) : set.Where(i => false);

    public static IQueryable<CashBalance> Balances(IQueryable<CashBalance> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        CanSee(db, ctx) ? Scope.OfTenant(db, Fin.Current(db, ctx), set) : set.Where(b => false);

    public static IQueryable<CostCategory> Categories(IQueryable<CostCategory> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Scope.OfTenant(db, Fin.Current(db, ctx), set).Where(c => !c.Archived);
}
