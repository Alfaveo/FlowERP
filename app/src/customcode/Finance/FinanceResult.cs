namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinanceResult
{
    public const string Wages = "wages", Probable = "probable", Labour = "labour", RevenuePrefix = "rev:", CostPrefix = "cost:",
        NoKind = "none", CaseKind = "case", NoCategory = "none";

    public enum Part { Past, Current, Plan }

    public sealed class ResultMonth
    {
        public DateTime Month;
        public Part Part;
        public readonly Dictionary<string, decimal> Actual = new Dictionary<string, decimal>();
        public readonly Dictionary<string, decimal> Plan = new Dictionary<string, decimal>();
        public readonly Dictionary<(Guid Company, string Line), decimal> ByCompany = new Dictionary<(Guid, string), decimal>();

        public readonly Dictionary<(string Line, string Party), decimal> ActualDetail = new Dictionary<(string, string), decimal>();
        public readonly Dictionary<(string Line, string Party), decimal> PlanDetail = new Dictionary<(string, string), decimal>();

        public decimal Value(string line, bool withPlan = true) => Fin.Get(Actual, line) + (withPlan ? Fin.Get(Plan, line) : 0m);
        public decimal DetailValue(string line, string party, bool withPlan = true) =>
            Fin.Get(ActualDetail, (line, party)) + (withPlan ? Fin.Get(PlanDetail, (line, party)) : 0m);
        private decimal Sum(string prefix, bool withPlan) =>
            Actual.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal)).Sum(kv => kv.Value)
            + (withPlan ? Plan.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal)).Sum(kv => kv.Value) : 0m);

        public decimal RevenueOf(bool withPlan = true) => Sum(RevenuePrefix, withPlan);
        public decimal CostsOf(bool withPlan = true) => Sum(CostPrefix, withPlan);
        public decimal WagesOf(bool withPlan = true) => Value(Wages, withPlan);
        public decimal ResultOf(bool withPlan = true) => RevenueOf(withPlan) - WagesOf(withPlan) - CostsOf(withPlan);

        public decimal Revenue => RevenueOf();
        public decimal Costs => CostsOf();
        public decimal WagesTotal => WagesOf();
        public decimal Result => ResultOf();
        public decimal RevenueProbable => Value(Probable);
        public decimal LabourInfo => Value(Labour);
    }

    public sealed class Model
    {
        public List<ResultMonth> Months = new List<ResultMonth>();
        public DateTime Now;
        public Guid? Scenario;
        public DateTime? ComputedAt;

        public readonly Dictionary<string, string> CategoryNames = new Dictionary<string, string>();

        public int Unclassified;
        public decimal UnclassifiedAmount;

        public readonly HashSet<DateTime> WithSupplierInvoices = new HashSet<DateTime>();
        public bool HasWages;

        public readonly Dictionary<string, Party> Parties = new Dictionary<string, Party>();

        public readonly Dictionary<Guid, string> RevenueLines = new Dictionary<Guid, string>();

        public IEnumerable<string> PartiesOf(string line) =>
            Months.SelectMany(m => m.ActualDetail.Keys.Concat(m.PlanDetail.Keys)).Where(k => k.Line == line).Select(k => k.Party).Distinct();

        public IEnumerable<string> Lines(string prefix) => Months.SelectMany(m => m.Actual.Keys.Concat(m.Plan.Keys)).Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Distinct();
        public ResultMonth Of(DateTime month) => Months.FirstOrDefault(m => m.Month == month);
    }

    public sealed class Party
    {
        public Guid? Company;
        public Guid? Item;
        public string Name = "";
        public bool RowName;
    }

    public const string OtherParty = "";

    public static bool HasDetail(string line) =>
        line == Wages || line.StartsWith(RevenuePrefix, StringComparison.Ordinal) || line.StartsWith(CostPrefix, StringComparison.Ordinal);

    private sealed class Row
    {
        public Guid Id { get; set; }
        public string SourceKey { get; set; }
        public bool OfSubscription { get; set; }
        public Guid? Sale { get; set; }
        public Guid? Service { get; set; }
        public bool Planned { get; set; }
        public string Kind { get; set; }
        public string Source { get; set; }
        public DateTime Month { get; set; }
        public DateTime? CashDate { get; set; }
        public decimal AmountBase { get; set; }
        public decimal VatBase { get; set; }
        public decimal? ManualAmount { get; set; }
        public DateTime? ManualMonth { get; set; }
        public string Layer { get; set; }
        public bool Uncertain { get; set; }
        public string Name { get; set; }
        public string Group { get; set; }
        public string ItemMethod { get; set; }
        public Guid? Category { get; set; }
        public string CategoryName { get; set; }
        public string ProcessKind { get; set; }
        public bool HasSale { get; set; }
        public Guid? Company { get; set; }
        public string CompanyName { get; set; }
        public Guid? Item { get; set; }
        public string ItemName { get; set; }
    }

    private static string PartyOf(Row e, Model model)
    {
        string key;
        Party party;
        if (e.Company.HasValue) { key = "c:" + e.Company.Value.ToString("N"); party = new Party { Company = e.Company, Name = e.CompanyName ?? "" }; }
        else if (e.Item.HasValue) { key = "i:" + e.Item.Value.ToString("N"); party = new Party { Item = e.Item, Name = e.ItemName ?? e.Name ?? "" }; }
        else if (e.Planned && !string.IsNullOrWhiteSpace(e.Name)) { key = "n:" + e.Name; party = new Party { Name = e.Name, RowName = true }; }
        else return OtherParty;
        if (!model.Parties.ContainsKey(key)) model.Parties[key] = party;
        return key;
    }

    private static readonly string KindRevenue = FinanceEntryKind.REVENUE.Code, KindCost = FinanceEntryKind.COST.Code, KindLabour = FinanceEntryKind.LABOUR.Code,
        LayerProbable = FinanceLayer.PROBABLE.Code, GroupSalaries = FinanceCashGroup.SALARIES.Code, MethodHire = FinanceMethod.HIRE.Code,
        SourceInInvoice = FinanceSource.IN_INVOICE.Code, SourceRecurring = FinanceSource.RECURRING.Code;

    private static readonly FinanceCache<Model> Models = new FinanceCache<Model>();

    public const int PastMonths = 6;
    public const int AheadMonths = 3;

    public static Model Of(AppDatabase db, Tenant tenant, int past = PastMonths, int ahead = AheadMonths) =>
        Of(db, tenant, Fin.ThisMonth.AddMonths(-past), Fin.ThisMonth.AddMonths(ahead));

    public static Model Of(AppDatabase db, Tenant tenant, DateTime from, DateTime to)
    {
        if (tenant == null) return new Model { Now = Fin.ThisMonth };
        from = Fin.MonthOf(from);
        to = Fin.MonthOf(to);
        var scenario = to >= Fin.ThisMonth ? FinanceQuery.Realistic(db, tenant) : null;
        var key = $"result|{Clock.Today:yyyyMMdd}|{scenario?.Id}|{scenario?.ComputedAt:yyyyMMddHHmmss}|{from:yyyyMM}|{to:yyyyMM}";
        return Models.Get(tenant, key, () => Build(db, tenant, scenario, from, to));
    }

    private static string LineOf(Row e, DateTime now)
    {

        if (e.Kind == KindRevenue)
            return e.Planned && FinancePosition.OutOfBase(e.Kind, e.Uncertain, e.Layer, e.Name) ? Probable : RevenuePrefix + (e.ProcessKind ?? (e.HasSale ? CaseKind : NoKind));

        if (e.Planned && e.Layer == LayerProbable) return null;
        if (e.Kind == KindLabour) return Labour;
        if (e.Kind != KindCost) return null;

        if (e.Planned && e.CashDate == null && e.Month <= now) return null;
        if (e.Group == GroupSalaries || e.ItemMethod == MethodHire) return Wages;
        return CostPrefix + (e.Category.HasValue ? e.Category.Value.ToString("N") : NoCategory);
    }

    private static Model Build(AppDatabase db, Tenant tenant, FinanceScenario scenario, DateTime from, DateTime to)
    {
        var now = Fin.ThisMonth;
        var model = new Model { Now = now, Scenario = scenario?.Id, ComputedAt = scenario?.ComputedAt };
        foreach (var m in Fin.Months(from, to))
            model.Months.Add(new ResultMonth { Month = m, Part = m < now ? Part.Past : m == now ? Part.Current : Part.Plan });
        if (model.Months.Count == 0) return model;
        var actualTo = to < now ? to : now;
        var planFrom = from > now ? from : now;
        var query = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
            .Where(e => !e.SourceKey.StartsWith("run:") && !e.SourceKey.StartsWith("sup:"));

        query = scenario == null
            ? query.Where(e => e.Scenario == null && e.Month >= from && e.Month <= actualTo)
            : query.Where(e => (e.Scenario == null && e.Month >= from && e.Month <= actualTo) || (e.Scenario == scenario && e.Month >= planFrom && e.Month <= to));
        var subscriptionService = ServiceType.SUBSCRIPTION;
        var subscriptionGroup = FinanceCashGroup.SUBSCRIPTIONS;
        var rows = query.Select(e => new Row
        {
            Id = e.Id,
            SourceKey = e.SourceKey,
            OfSubscription = e.Subscription != null || e.CashGroup == subscriptionGroup || (e.Service != null && e.Service.Type == subscriptionService),
            Sale = (Guid?)e.Sale.Id,
            Service = (Guid?)e.Service.Id,
            Planned = e.Scenario != null,
            Kind = e.Kind.Code,
            Source = e.Source.Code,
            Month = e.Month,
            CashDate = e.CashDate,
            AmountBase = e.AmountBase,
            VatBase = e.VatBase,
            ManualAmount = e.ManualAmount,
            ManualMonth = e.ManualMonth,
            Layer = e.Layer.Code,
            Uncertain = e.Uncertain,
            Name = e.Name,
            Group = e.CashGroup.Code,
            ItemMethod = e.PlanItem.Method.Code,
            Category = (Guid?)e.CostCategory.Id,
            CategoryName = e.CostCategory.Name,
            ProcessKind = e.Sale.Process.Kind.Code,
            HasSale = e.Sale != null,
            Company = (Guid?)e.Company.Id,
            CompanyName = e.Company.Name,
            Item = (Guid?)e.PlanItem.Id,
            ItemName = e.PlanItem.Name,
        }).ToList();

        var expected = ExpectedItems(db, tenant);
        rows.RemoveAll(e => !e.Planned && e.Month < now && e.Source == SourceRecurring && e.Item.HasValue && expected.ContainsKey(e.Item.Value));

        var skip = FinanceForecast.JournalRowsItWrites(db, tenant, scenario);
        if (skip.Any) rows.RemoveAll(e => skip.Skips(e.Planned, e.Source, e.Item, e.Month));

        foreach (var e in rows.Where(e => !e.Planned && e.Month == now && e.Kind == KindRevenue && e.Source == SourceRecurring)) e.Planned = true;

        RevenueKinds(db, tenant, rows);
        var byMonth = model.Months.ToDictionary(m => m.Month);
        foreach (var e in rows)
        {
            var line = LineOf(e, now);
            if (line == null || !byMonth.TryGetValue(Fin.MonthOf(e.Month), out var month)) continue;

            if (e.Planned ? month.Month < now : month.Month > now) continue;
            Fin.Add(e.Planned ? month.Plan : month.Actual, line, e.AmountBase);
            if (line.StartsWith(RevenuePrefix, StringComparison.Ordinal)) model.RevenueLines[e.Id] = line;
            if (HasDetail(line)) Fin.Add(e.Planned ? month.PlanDetail : month.ActualDetail, (line, PartyOf(e, model)), e.AmountBase);
            if (line.StartsWith(CostPrefix, StringComparison.Ordinal) && e.Category.HasValue) model.CategoryNames[line] = e.CategoryName ?? "";
            if (e.Planned) continue;
            if (line == Wages) model.HasWages = true;
            if (e.Company.HasValue && (line.StartsWith(RevenuePrefix, StringComparison.Ordinal) || line.StartsWith(CostPrefix, StringComparison.Ordinal)))
                Fin.Add(month.ByCompany, (e.Company.Value, line), e.AmountBase);
            if (e.Source == SourceInInvoice)
            {
                model.WithSupplierInvoices.Add(month.Month);
                if (!e.Category.HasValue) { model.Unclassified++; model.UnclassifiedAmount += e.AmountBase; }
            }
        }
        return model;
    }

    private static readonly string KindSubscription = ProcessKind.SUBSCRIPTION.Code, KindService = ProcessKind.SERVICE.Code, KindProject = ProcessKind.PROJECT.Code;

    private static void RevenueKinds(AppDatabase db, Tenant tenant, List<Row> rows)
    {
        var revenue = rows.Where(r => r.Kind == KindRevenue).ToList();
        if (revenue.Count == 0) return;
        var subs = Scope.OfTenant(db, tenant, db.SalesSubscriptionSet)
            .Select(s => new { Sale = (Guid?)s.Sale.Id, Service = (Guid?)s.Service.Id, s.Name, ServiceName = s.Service.Name, SaleName = s.Sale.Name }).ToList();
        var cases = new HashSet<(Guid?, Guid?)>(subs.Where(s => s.Service.HasValue).Select(s => (s.Sale, s.Service)));
        var words = FinanceProducts.Of(db, tenant);
        var products = new HashSet<string>(subs.Select(s => words.ProductOfLine(s.Name ?? "", (s.ServiceName ?? "") + "\n" + (s.SaleName ?? ""))));
        products.Remove(FinanceProducts.ProductOther);
        var ids = revenue.Select(r => KeyPart(r.SourceKey, 2, "out", "draft")).Where(i => i.HasValue).Select(i => i.Value).Distinct().ToList();
        var linked = ids.Count == 0 ? new HashSet<Guid>() : new HashSet<Guid>(db.OutgoingInvoiceItemSet
            .Where(i => ids.Contains(i.Id) && (i.SalesSubscription != null || i.SalesOrderItems.Any(o => o.SalesSubscription != null))).Select(i => i.Id).ToList());

        var notes = revenue.Select(r => KeyPart(r.SourceKey, 1, "cn")).Where(i => i.HasValue).Select(i => i.Value).Distinct().ToList();
        if (notes.Count > 0)
        {
            linked.UnionWith(db.CreditNoteItemSet.Where(i => notes.Contains(i.CreditNote.Id) && i.InvoiceItem != null
                && (i.InvoiceItem.SalesSubscription != null || i.InvoiceItem.SalesOrderItems.Any(o => o.SalesSubscription != null))).Select(i => i.Id).ToList());
            var subscription = ServiceType.SUBSCRIPTION;
            linked.UnionWith(db.CreditNoteSet.Where(n => notes.Contains(n.Id) && !n.Items.Any() && n.Invoice.Items.Any()
                && n.Invoice.Items.All(i => i.SalesSubscription != null || (i.Service != null && i.Service.Type == subscription) || i.SalesOrderItems.Any(o => o.SalesSubscription != null))).Select(n => n.Id).ToList());
        }
        foreach (var e in revenue)
        {
            var source = KeyPart(e.SourceKey, 2, "out", "draft", "cn") ?? KeyPart(e.SourceKey, 1, "cn") ?? Guid.Empty;
            if (e.OfSubscription || linked.Contains(source) || (e.Sale.HasValue && cases.Contains((e.Sale, e.Service))))
                e.ProcessKind = KindSubscription;
            else if (e.ProcessKind == KindProject || e.ProcessKind == KindSubscription) e.ProcessKind = KindService;
            else if (!e.HasSale && e.Planned) e.ProcessKind = products.Contains(words.ProductOf(e.ItemName, e.Name)) ? KindSubscription : KindService;
        }
    }

    private static Guid? KeyPart(string key, int place, params string[] prefixes)
    {
        var parts = (key ?? "").Split(':');
        return parts.Length > place && prefixes.Contains(parts[0]) && Guid.TryParse(parts[place], out var id) ? id : (Guid?)null;
    }

    public static bool IsExpected(FinanceItem item) =>
        item != null && item.Scenario == null && item.Method != FinanceMethod.HIRE && item.Method != FinanceMethod.MARKETING && !FinanceBalance.IsOwner(item)
        && (item.Kind == FinanceEntryKind.REVENUE || item.Method == FinanceMethod.ONE_OFF || FinanceForecast.SupplierOfItem(item) != null);

    public static bool OnlyExpected(AppDatabase db, Tenant tenant, FinanceEntry e) =>
        e.Scenario == null && e.Month < Fin.ThisMonth && e.Source == FinanceSource.RECURRING && e.PlanItem != null && ExpectedItems(db, tenant).ContainsKey(e.PlanItem.Id);

    public static bool IsPlannedIncome(FinanceEntry e) =>
        e.Scenario == null && Fin.MonthOf(e.Month) == Fin.ThisMonth && e.Kind == FinanceEntryKind.REVENUE && e.Source == FinanceSource.RECURRING;

    public static Dictionary<Guid, FinanceItem> ExpectedItems(AppDatabase db, Tenant tenant) =>
        FinanceQuery.Cached(db, $"result-expected-items:{tenant?.Id}", () =>
            Scope.OfTenant(db, tenant, db.FinanceItemSet).Where(i => i.Scenario == null).ToList().Where(IsExpected).ToDictionary(i => i.Id));

    public static bool IsOpen(AppDatabase db, Tenant tenant, DateTime month) =>
        month >= Fin.Start && month < Fin.ThisMonth && !(Fin.SettingsOf(db, tenant)?.FinanceClosedThrough is DateTime closed && Fin.MonthOf(closed) >= month);

    public static Dictionary<DateTime, List<(FinanceItem Item, decimal Amount)>> Expected(AppDatabase db, Tenant tenant, DateTime from)
    {
        var result = new Dictionary<DateTime, List<(FinanceItem, decimal)>>();
        var to = Fin.ThisMonth.AddMonths(-1);
        var months = tenant == null ? new List<DateTime>() : Fin.Months(from, to).Where(m => IsOpen(db, tenant, m)).ToList();
        if (months.Count == 0) return result;
        var items = ExpectedItems(db, tenant).Values.Where(i => i.Kind != FinanceEntryKind.REVENUE).OrderByDescending(i => Math.Abs(i.Amount)).ThenBy(i => i.Id)
            .Select(i => (Item: i, Supplier: FinanceForecast.SupplierOfItem(i)?.Id, Months: new HashSet<DateTime>(FinanceLedger.Occurrences(i, from, to)))).ToList();
        var documents = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
            .Where(e => e.Scenario == null && e.Kind == FinanceEntryKind.COST && e.Company != null && e.Month >= from && e.Month <= to
                && (e.Source == FinanceSource.IN_INVOICE || e.Source == FinanceSource.ORDER_COST))
            .Select(e => new { Company = e.Company.Id, e.Month, e.AmountBase, Invoice = (Guid?)e.IncomingInvoice.Id, e.Id }).ToList();
        var amounts = documents.GroupBy(e => e.Invoice ?? e.Id).Select(g => (Month: Fin.MonthOf(g.First().Month), Amount: g.Sum(e => e.AmountBase))).ToList();
        var left = documents.GroupBy(e => (e.Company, Fin.MonthOf(e.Month))).ToDictionary(g => g.Key, g => g.Sum(e => e.AmountBase));
        var rates = FinanceRates.Of(db, tenant);
        bool Inside(FinanceItem inner, FinanceItem outer)
        {
            var (a, b) = (Fin.MonthOf(Fin.RealOrNull(inner.ValidFrom) ?? Clock.Today), Fin.MonthOf(Fin.RealOrNull(outer.ValidFrom) ?? Clock.Today));
            var (c, d) = (Fin.RealOrNull(inner.ValidTo) ?? DateTime.MaxValue, Fin.RealOrNull(outer.ValidTo) ?? DateTime.MaxValue);
            return inner.Method != FinanceMethod.ONE_OFF && outer.Method != FinanceMethod.ONE_OFF && a >= b && c <= d && (a > b || c < d);
        }
        foreach (var m in months)
        {
            var missing = new List<(FinanceItem, decimal)>();
            foreach (var i in items.Where(i => i.Months.Contains(m)))
            {
                if (i.Supplier.HasValue && items.Any(o => o.Item != i.Item && o.Supplier == i.Supplier && o.Months.Contains(m) && o.Item.CostCategory?.Id == i.Item.CostCategory?.Id
                    && FinanceLedger.StepMonths(o.Item.Frequency) == FinanceLedger.StepMonths(i.Item.Frequency) && Inside(o.Item, i.Item))) continue;
                var amount = rates.ToBase(i.Item.Amount, i.Item.Currency?.Code ?? rates.BaseCode, m);
                if (!i.Supplier.HasValue)
                {
                    if (!amounts.Any(a => a.Month == m && Math.Abs(a.Amount - amount) <= Math.Max(1m, amount * 0.01m))) missing.Add((i.Item, Fin.R2(amount)));
                    continue;
                }
                var take = Math.Min(Math.Max(0m, Fin.Get(left, (i.Supplier.Value, m))), amount);
                if (take > 0m) left[(i.Supplier.Value, m)] -= take;
                if (amount - take > 0m) missing.Add((i.Item, Fin.R2(amount - take)));
            }
            if (missing.Count > 0) result[m] = missing;
        }
        return result;
    }

    public sealed class BudgetModel
    {
        public Guid Scenario;
        public DateTime From, To;
        public readonly Dictionary<DateTime, decimal> Results = new Dictionary<DateTime, decimal>();

        public decimal? ResultOf(DateTime month) => month >= From && month <= To ? Fin.Get(Results, month) : (decimal?)null;
    }

    private sealed class BudgetRow
    {
        public string Kind { get; set; }
        public string Layer { get; set; }
        public bool Uncertain { get; set; }
        public string Name { get; set; }
        public DateTime Month { get; set; }
        public decimal AmountBase { get; set; }
    }

    private static readonly FinanceCache<BudgetModel> Budgets = new FinanceCache<BudgetModel>();

    public static BudgetModel BudgetOf(AppDatabase db, Tenant tenant, int past = PastMonths, int ahead = AheadMonths)
    {
        if (tenant == null) return null;
        var budget = FinanceQuery.BudgetScenario(db, tenant);
        if (budget == null) return null;
        var from = Fin.ThisMonth.AddMonths(-past);
        var to = Fin.ThisMonth.AddMonths(ahead);
        var key = $"budget|{Clock.Today:yyyyMMdd}|{budget.Id}|{budget.ComputedAt:yyyyMMddHHmmss}|{budget.Plan.ValidFrom:yyyyMMdd}|{budget.Plan.Months}|{from:yyyyMM}|{to:yyyyMM}";
        return Budgets.Get(tenant, key, () => BuildBudget(db, tenant, budget, from, to));
    }

    private static BudgetModel BuildBudget(AppDatabase db, Tenant tenant, FinanceScenario budget, DateTime from, DateTime to)
    {
        var first = Fin.MonthOf(budget.Plan.ValidFrom);
        var model = new BudgetModel { Scenario = budget.Id, From = first, To = first.AddMonths((int)Math.Max(1, budget.Plan.Months) - 1) };
        var lo = from > model.From ? from : model.From;
        var hi = to < model.To ? to : model.To;
        if (lo > hi) return model;
        var rows = Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => e.Scenario == budget && e.Month >= lo && e.Month <= hi)
            .Select(e => new BudgetRow { Kind = e.Kind.Code, Layer = e.Layer.Code, Uncertain = e.Uncertain, Name = e.Name, Month = e.Month, AmountBase = e.AmountBase }).ToList();
        foreach (var e in rows)
        {

            if (e.Kind == KindRevenue ? FinancePosition.OutOfBase(e.Kind, e.Uncertain, e.Layer, e.Name) : e.Layer == LayerProbable) continue;
            if (e.Kind == KindRevenue) Fin.Add(model.Results, Fin.MonthOf(e.Month), e.AmountBase);
            else if (e.Kind == KindCost) Fin.Add(model.Results, Fin.MonthOf(e.Month), -e.AmountBase);
        }
        return model;
    }

    private static IQueryable<FinanceEntry> ItemsOfThisMonth(IQueryable<FinanceEntry> rows, AppDatabase db, Tenant tenant, FinanceScenario scenario)
    {
        var skip = FinanceForecast.JournalRowsItWrites(db, tenant, scenario);
        return skip.Any ? WithoutItems(rows, skip.Items.ToList(), skip.Month) : rows;
    }

    private static IQueryable<FinanceEntry> WithoutItems(IQueryable<FinanceEntry> rows, List<Guid> items, DateTime month)
    {
        var recurring = FinanceSource.RECURRING;
        return rows.Where(e => !(e.Scenario == null && e.Source == recurring && e.Month == month && e.PlanItem != null && items.Contains(e.PlanItem.Id)));
    }

    public const string ItemsInvoices = "invoices", ItemsPlanRevenue = "plan-revenue", ItemsCosts = "costs";

    public static bool HasRevenue(string line) => line == "result" || line == "revenue" || line == Probable || (line ?? "").StartsWith(RevenuePrefix, StringComparison.Ordinal);
    public static bool HasCosts(string line) => line == "result" || line == "costs" || line == Wages || (line ?? "").StartsWith(CostPrefix, StringComparison.Ordinal);

    public static IQueryable<FinanceEntry> Items(IQueryable<FinanceEntry> set, AppDatabase db, IBusinessContext<UserProfile> ctx, DateTime month, string section, string line, bool actualOnly = false)
    {
        var rows = FinanceQuery.Entries(set, db, ctx).Where(e => !e.SourceKey.StartsWith("run:") && !e.SourceKey.StartsWith("sup:"));
        var tenant = Fin.Current(db, ctx);
        if (tenant == null || !(section == ItemsCosts ? HasCosts(line) : HasRevenue(line))) return set.Where(e => false);
        if (line == "result" && section != ItemsCosts) line = "revenue";
        month = Fin.MonthOf(month);
        var now = Fin.ThisMonth;
        var scenario = FinanceQuery.Realistic(db, tenant);
        var revenue = FinanceEntryKind.REVENUE;
        var cost = FinanceEntryKind.COST;
        var recurring = FinanceSource.RECURRING;
        switch (section)
        {
            case ItemsInvoices:
                if (month > now) return set.Where(e => false);
                rows = rows.Where(e => e.Scenario == null && e.Month == month && e.Kind == revenue);
                rows = month < now ? WithoutItems(rows, ExpectedItems(db, tenant).Keys.ToList(), month) : rows.Where(e => e.Source != recurring);
                break;
            case ItemsPlanRevenue:
                if (month < now || scenario == null || actualOnly) return set.Where(e => false);
                rows = rows.Where(e => (e.Scenario == scenario || (e.Scenario == null && month == now && e.Source == recurring)) && e.Month == month && e.Kind == revenue);
                break;
            case ItemsCosts:

                if (month > now && scenario == null) return set.Where(e => false);
                var probableLayer = FinanceLayer.PROBABLE;
                rows = rows.Where(e => e.Month == month && e.Kind == cost && !(e.Scenario != null && e.Layer == probableLayer));
                rows = month < now ? WithoutItems(rows.Where(e => e.Scenario == null), ExpectedItems(db, tenant).Keys.ToList(), month)
                    : month > now ? rows.Where(e => e.Scenario == scenario)
                    : scenario == null || actualOnly ? ItemsOfThisMonth(rows.Where(e => e.Scenario == null), db, tenant, scenario)
                    : ItemsOfThisMonth(rows, db, tenant, scenario).Where(e => e.Scenario == null || (e.Scenario == scenario && e.CashDate != null));
                break;
            default:
                return set.Where(e => false);
        }

        if (line != null && line.StartsWith(RevenuePrefix, StringComparison.Ordinal))
        {
            var ids = Of(db, tenant, month, month).RevenueLines.Where(kv => kv.Value == line).Select(kv => kv.Key).ToList();
            return rows.Where(e => ids.Contains(e.Id));
        }
        return OfLine(rows, line);
    }

    private static IQueryable<FinanceEntry> OfLine(IQueryable<FinanceEntry> rows, string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line == "result") return rows;
        var probable = FinanceLayer.PROBABLE;
        var salaries = FinanceCashGroup.SALARIES;
        var hire = FinanceMethod.HIRE;
        var revenue = FinanceEntryKind.REVENUE;

        if (line == "revenue") return rows.Where(e => e.Kind == revenue && !(e.Scenario != null && (e.Layer == probable || e.Uncertain)));
        if (line == Probable) return rows.Where(e => e.Kind == revenue && e.Scenario != null && (e.Layer == probable || e.Uncertain));
        if (line == Wages) return rows.Where(e => e.CashGroup == salaries || (e.PlanItem != null && e.PlanItem.Method == hire));
        if (line == "costs") return rows.Where(e => e.Kind != revenue && e.CashGroup != salaries && (e.PlanItem == null || e.PlanItem.Method != hire));
        if (line.StartsWith(CostPrefix, StringComparison.Ordinal))
        {
            var key = line.Substring(CostPrefix.Length);
            rows = rows.Where(e => e.CashGroup != salaries && (e.PlanItem == null || e.PlanItem.Method != hire));
            if (key == NoCategory) return rows.Where(e => e.CostCategory == null);
            return Guid.TryParseExact(key, "N", out var id) ? rows.Where(e => e.CostCategory != null && e.CostCategory.Id == id) : rows.Where(e => false);
        }
        return rows.Where(e => false);
    }
}
