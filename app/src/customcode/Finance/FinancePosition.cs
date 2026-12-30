namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public sealed class FinancePosition
{

    public const string Receivables = "Receivables", Payables = "Payables", PlannedRevenue = "Planned revenue", PlannedCosts = "Planned costs",
        Recurring = "Salaries and recurring", Vat = "VAT", Other = "Other";

    public const int NoHistoryDays = 15;

    public const int RiskOverdueDays = 60;

    public sealed class Flow
    {
        public DateTime Date;
        public DateTime Month;
        public decimal Amount;
        public string Group = "", Label = "";

        public Guid? Entry;
        public string CashGroup = "";
        public Guid? Company;

        public Guid? Document;

        public bool Assumption;

        public bool Settled;
    }

    public const string PaidPart = "PAID_PART";

    private static readonly HashSet<string> IncomeGroups = new HashSet<string>
    {
        FinanceCashGroup.ISSUED_INVOICES.Code, FinanceCashGroup.INVOICE_DRAFTS.Code, FinanceCashGroup.ORDERS.Code,
        FinanceCashGroup.SUBSCRIPTIONS.Code, FinanceCashGroup.PIPELINE.Code,
    };

    private static readonly HashSet<string> PlannedGroups = new HashSet<string>
    {
        FinanceCashGroup.ONE_OFF.Code, FinanceCashGroup.RECURRING.Code, FinanceCashGroup.RUNNING_COSTS.Code,
    };

    public static bool IsPlannedIncome(Flow f) => f.Amount > 0m && PlannedGroups.Contains(f.CashGroup);

    public static bool IsIncome(Flow f) => IncomeGroups.Contains(f.CashGroup) || IsPlannedIncome(f);

    public sealed class Receivable
    {
        public Guid? Invoice, Company;

        public DateTime Due, Day;
        public decimal Amount;
    }

    internal sealed class Candidate
    {
        public string Kind = "";
        public DateTime Day, Due;
        public decimal Amount;
        public Guid? Invoice, Company, Item;
        public string Label = "";
    }

    public sealed class Bucket
    {
        public DateTime From, To;
        public decimal Opening, In, Out, Balance;
        public readonly Dictionary<string, decimal> Groups = new Dictionary<string, decimal>();
    }

    public readonly struct Delay
    {
        public readonly int Average, Late;
        public Delay(int average, int late) { Average = average; Late = late; }
    }

    public sealed class Line
    {
        private readonly decimal opening;
        private readonly DateTime[] days;
        private readonly decimal[] cumulative;
        private readonly List<Flow> Flows;

        private readonly decimal inOpening;

        internal Line(decimal opening, List<Flow> flows, DateTime? openingDate = null)
        {
            this.opening = opening;
            Flows = flows.OrderBy(f => f.Date).ToList();
            var byDay = Flows.GroupBy(f => f.Date).Select(g => (Day: g.Key, Amount: g.Sum(f => f.Amount))).ToList();
            days = byDay.Select(x => x.Day).ToArray();
            cumulative = new decimal[days.Length];
            decimal running = 0m;
            for (var i = 0; i < days.Length; i++) cumulative[i] = running += byDay[i].Amount;

            inOpening = openingDate.HasValue
                ? Cumulative(openingDate.Value) - Flows.Where(f => f.CashGroup == ExchangeDifference && f.Date <= openingDate.Value.Date).Sum(f => f.Amount)
                : 0m;
        }

        private decimal Cumulative(DateTime day)
        {
            day = day.Date;
            int lo = 0, hi = days.Length - 1, at = -1;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                if (days[mid] <= day) { at = mid; lo = mid + 1; } else hi = mid - 1;
            }
            return at < 0 ? 0m : cumulative[at];
        }

        public IEnumerable<Flow> Between(DateTime from, DateTime to) => Flows.Where(f => f.Date >= from.Date && f.Date <= to.Date);

        public IEnumerable<Flow> InMonth(DateTime month)
        {
            var m = Fin.MonthOf(month);
            return Flows.Where(f => f.Month == m);
        }

        public decimal BalanceAt(DateTime day) => opening + Cumulative(day) - inOpening;

        public (DateTime Day, decimal Balance) Lowest(DateTime from, DateTime to)
        {
            var best = (Day: from.Date, Balance: BalanceAt(from));
            foreach (var day in Checkpoints(from.Date, to.Date))
            {
                var balance = BalanceAt(day);
                if (balance < best.Balance) best = (day, balance);
            }
            return best;
        }

        public List<Bucket> Buckets(IEnumerable<(DateTime From, DateTime To)> periods)
        {
            var result = new List<Bucket>();
            foreach (var (from, to) in periods)
            {
                var b = new Bucket { From = from, To = to, Opening = BalanceAt(from.AddDays(-1)) };
                foreach (var f in Flows.Where(f => f.Date >= from && f.Date <= to))
                {
                    if (IsIncome(f)) b.In += f.Amount; else b.Out -= f.Amount;
                    Fin.Add(b.Groups, f.Group, f.Amount);
                }
                b.Balance = BalanceAt(to);
                result.Add(b);
            }
            return result;
        }

        public List<Bucket> Monthly(DateTime from, DateTime to) => Buckets(Fin.Months(from, to).Select(m => (m, Fin.EndOf(m))));

        public List<Bucket> Weekly(int weeks)
        {
            var tomorrow = Clock.Today.AddDays(1);
            var monday = tomorrow.AddDays(-(((int)tomorrow.DayOfWeek + 6) % 7));
            var periods = Enumerable.Range(0, Math.Max(1, weeks)).Select(i => (From: monday.AddDays(7 * i), To: monday.AddDays(7 * i + 6))).ToList();
            periods[0] = (tomorrow, periods[0].To);
            return Buckets(periods);
        }
    }

    public DateTime OpeningDate { get; private set; }
    public decimal Opening { get; private set; }
    public int Accounts { get; private set; }
    public bool HasBalance => Accounts > 0;

    public DateTime Today { get; private set; }
    public decimal Cash => Expected.BalanceAt(Today);

    public DateTime AheadFrom { get; private set; }
    public DateTime AheadTo { get; private set; }

    public string Key { get; private set; } = "";

    public Line Expected { get; private set; }
    public Line Cautious { get; private set; }

    private List<Candidate> candidates = new List<Candidate>();

    public IReadOnlyList<Receivable> Owed { get; private set; } = new List<Receivable>();

    public decimal AtRiskOverdue { get; private set; }
    public int AtRiskOverdueCount { get; private set; }

    private string balancesStamp = "";

    private Dictionary<DateTime, decimal> minimum = new Dictionary<DateTime, decimal>();

    public decimal MinimumOf(DateTime month) => minimum.TryGetValue(Fin.MonthOf(month), out var v) ? v : 0m;

    public (DateTime Day, decimal Balance) LowestAhead() => Expected.Lowest(AheadFrom, AheadTo);

    public decimal EndBalance => Expected.BalanceAt(AheadTo);

    internal static IEnumerable<DateTime> Checkpoints(DateTime from, DateTime to) => EachDay(from, to);

    private static IEnumerable<DateTime> EachDay(DateTime from, DateTime to)
    {
        for (var d = from; d <= to; d = d.AddDays(1))
            yield return d;
    }

    public static IEnumerable<DateTime> MonthEnds(DateTime from, DateTime to) =>
        Fin.Months(from, to).Select(Fin.EndOf).Where(d => d >= from.Date && d <= Fin.EndOf(Fin.MonthOf(to)));

    private static readonly FinanceCache<FinancePosition> Positions = new FinanceCache<FinancePosition>();
    private static readonly FinanceCache<Dictionary<Guid, Delay>> Delays = new FinanceCache<Dictionary<Guid, Delay>>();

    public static FinancePosition Of(AppDatabase db, Tenant tenant, FinanceScenario scenario, DateTime? to = null)
    {
        var (aheadFrom, aheadTo) = Ahead(scenario);
        var end = aheadTo;
        if (to.HasValue && to.Value.Date > end) end = to.Value.Date;
        var paysVat = Fin.PaysVat(db, tenant);
        var quarterly = paysVat && VatQuarterly(db, tenant);
        var key = $"{Clock.Today:yyyyMMdd}|{scenario?.Id}|{scenario?.PaymentDelayDays}|{end:yyyyMMdd}|{(paysVat ? quarterly ? "vatq" : "vat" : "novat")}|{(CountsAsBase(scenario) ? "base" : "own")}|r{db.ExchangeRateSet.Count()}|o{FinanceAssumptions.OpenFrom(db, tenant):yyyyMM}";
        var stamp = BalancesStamp(db, tenant);
        FinancePosition Make() { var p = Build(db, tenant, scenario, end, stamp, paysVat, quarterly); p.Key = key; return p; }
        var position = Positions.Get(tenant, key, Make, db);
        if (position.balancesStamp == stamp) return position;

        FinanceCache.Invalidate(tenant);
        return Positions.Get(tenant, key, Make, db);
    }

    private static (DateTime From, DateTime To) Ahead(FinanceScenario scenario)
    {
        var today = Clock.Today;
        var plan = scenario?.Plan;
        if (plan == null) return (today, Fin.EndOf(Fin.ThisMonth.AddMonths(11)));
        var first = plan.ValidFrom < Fin.ThisMonth ? Fin.ThisMonth : Fin.MonthOf(plan.ValidFrom);
        var last = Fin.MonthOf(plan.ValidFrom).AddMonths((int)Math.Max(1, plan.Months) - 1);
        var from = first > today ? first : today;
        var to = Fin.EndOf(last);
        return (from, to < from ? from : to);
    }

    private static string BalancesStamp(AppDatabase db, Tenant tenant)
    {

        var all = Scope.OfTenant(db, tenant, db.CashBalanceSet).Select(b => new { b.DateModified, b.Amount, b.Date }).ToList();
        var bm = Scope.OfTenant(db, tenant, db.BankMovementSet).Select(m => new { m.DateModified, m.Date }).ToList();
        var bPart = all.Count == 0 ? "0" : $"{all.Count}:{all.Max(b => b.DateModified).Ticks}:{all.Sum(b => b.Amount)}:{all.Max(b => b.Date).Ticks}";
        var mPart = bm.Count == 0 ? "0" : $"{bm.Count}:{bm.Max(m => m.DateModified).Ticks}:{bm.Max(m => m.Date).Ticks}";
        return bPart + "|" + mPart;
    }

    public static decimal ExpectedAt(AppDatabase db, Tenant tenant, (DateTime Date, decimal Amount, int Accounts) opening, DateTime day,
        Func<string, bool> currencyIn = null, bool withVat = true, bool inCurrency = false) =>
        Build(db, tenant, null, day.Date, "", Fin.PaysVat(db, tenant) && withVat, VatQuarterly(db, tenant), opening, currencyIn, inCurrency).Expected.BalanceAt(day.Date);

    public static bool VatQuarterly(AppDatabase db, Tenant tenant) => Fin.SettingsOf(db, tenant)?.FinanceVatPeriod == FinanceVatPeriod.QUARTERLY;

    public static DateTime VatPeriodOf(DateTime month, bool quarterly) =>
        quarterly ? new DateTime(month.Year, (month.Month - 1) / 3 * 3 + 1, 1) : Fin.MonthOf(month);

    public static DateTime ExpectedDay(DateTime due, int delayDays)
    {
        var today = Clock.Today;
        var tomorrow = today.AddDays(1);
        var day = due.Date.AddDays(delayDays);

        if (delayDays > 0 && due.Date < today && day < tomorrow)
            return today.AddDays(Math.Max(delayDays, 14));
        return day < tomorrow ? tomorrow : day;
    }

    public static DateTime PayDay(DateTime day)
    {
        var tomorrow = Clock.Today.AddDays(1);
        return day.Date < tomorrow ? tomorrow : day.Date;
    }

    public static IReadOnlyDictionary<Guid, Delay> CustomerDelays(AppDatabase db, Tenant tenant) =>
        Delays.Get(tenant, $"{Clock.Today:yyyyMMdd}", () => BuildDelays(db, tenant), db);

    private static Dictionary<Guid, Delay> BuildDelays(AppDatabase db, Tenant tenant)
    {
        var since = Clock.Today.AddYears(-1);

        var paid = Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Where(i => i.Status == OutgoingInvoiceStatus.PAID && i.PaidDate != null && i.PaidDate >= since)
            .Select(i => new
            {
                i.PaidDate,
                i.DueDate,
                Linked = i.SaleInvoiceBridges.Any(b => b.Sale != null),
                ByLink = i.SaleInvoiceBridges.Where(b => b.Sale != null).Select(b => (Guid?)b.Sale.Customer.Company.Id).FirstOrDefault(),
                ByOrder = i.SaleOrders.Where(o => o.Sale != null).Select(o => (Guid?)o.Sale.Customer.Company.Id).FirstOrDefault(),
            }).ToList();

        return paid.Where(i => Fin.Real(i.DueDate)).Select(i => (Company: i.Linked ? i.ByLink : i.ByOrder, Days: (i.PaidDate.Value.Date - i.DueDate.Date).TotalDays))
            .Where(x => x.Company.HasValue)
            .GroupBy(x => x.Company.Value)
            .ToDictionary(g => g.Key, g =>
            {
                var days = g.Select(x => x.Days).OrderBy(d => d).ToList();

                var median = (int)Math.Max(0, Math.Round(Percentile(days, 0.5)));
                return new Delay(median, Math.Max(median, (int)Math.Max(0, Math.Round(Percentile(days, 0.8)))));
            });
    }

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 1) return sorted[0];
        var rank = p * (sorted.Count - 1);
        var lo = (int)Math.Floor(rank);
        var hi = Math.Min(sorted.Count - 1, lo + 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (rank - lo);
    }

    private sealed class Entry
    {
        public Guid Id { get; set; }
        public bool Planned { get; set; }
        public string Kind { get; set; }
        public string Source { get; set; }
        public DateTime Month { get; set; }
        public DateTime? CashDate { get; set; }
        public bool Paid { get; set; }

        public decimal Amount { get; set; }
        public decimal AmountBase { get; set; }
        public decimal VatBase { get; set; }
        public string Name { get; set; }
        public Guid? Company { get; set; }
        public string CompanyName { get; set; }

        public string Currency { get; set; }

        public bool RecurringItem { get; set; }

        public string Layer { get; set; }

        public decimal? AmountHigh { get; set; }

        public string Group { get; set; }
        public string ItemMethod { get; set; }

        public bool Uncertain { get; set; }

        public decimal? ManualAmount { get; set; }
        public DateTime? ManualMonth { get; set; }

        public Guid? Invoice { get; set; }
        public Guid? Item { get; set; }

        public Guid? Order { get; set; }
        public Guid? Subscription { get; set; }
    }

    private static readonly string GroupSalaries = FinanceCashGroup.SALARIES.Code, MethodHire = FinanceMethod.HIRE.Code;

    private static bool IsItem(Entry e) => e.Source == SourceRecurring || (e.Planned && e.Item.HasValue);

    private static Dictionary<DateTime, decimal> Minimums(List<Entry> rows)
    {
        var salaries = rows.Where(e => e.Kind == KindCost && (e.Group == GroupSalaries || e.ItemMethod == MethodHire)).ToList();
        return salaries.GroupBy(e => Fin.MonthOf(e.Month)).ToDictionary(g => g.Key, g =>
        {
            var planned = g.Where(e => e.Planned).ToList();
            return Fin.R2((planned.Count > 0 ? planned : g.ToList()).Sum(e => e.AmountBase));
        });
    }

    private static void Manual(Entry row)
    {
        if (row.ManualAmount.HasValue)
        {
            (row.AmountBase, row.VatBase) = FinanceManual.Split(row.AmountBase, row.VatBase, row.ManualAmount);
            row.AmountHigh = null;
        }
        if (row.ManualMonth.HasValue)
        {
            row.CashDate = FinanceManual.DayOf(row.CashDate, row.ManualMonth);
            row.Month = FinanceManual.MonthOf(row.Month, row.ManualMonth);
        }
    }

    private static readonly string KindRevenue = FinanceEntryKind.REVENUE.Code, KindCost = FinanceEntryKind.COST.Code, KindCashOther = FinanceEntryKind.CASH_OTHER.Code,
        SourceRecurring = FinanceSource.RECURRING.Code, SourceInvoice = FinanceSource.IN_INVOICE.Code, SourceOrderCost = FinanceSource.ORDER_COST.Code, MethodOneOff = FinanceMethod.ONE_OFF.Code, LayerExpected = FinanceLayer.EXPECTED.Code, LayerProbable = FinanceLayer.PROBABLE.Code,
        LayerActual = FinanceLayer.ACTUAL.Code;

    public static FinancePosition Build(AppDatabase db, Tenant tenant, FinanceScenario scenario) =>
        Build(db, tenant, scenario, Ahead(scenario).To, BalancesStamp(db, tenant), Fin.PaysVat(db, tenant), VatQuarterly(db, tenant));

    private static FinancePosition Build(AppDatabase db, Tenant tenant, FinanceScenario scenario, DateTime end, string stamp, bool paysVat, bool quarterly,
        (DateTime Date, decimal Amount, int Accounts)? openingAs = null, Func<string, bool> currencyIn = null, bool inCurrency = false)
    {
        var today = Clock.Today;
        var tomorrow = today.AddDays(1);
        var (aheadFrom, aheadTo) = Ahead(scenario);

        IReadOnlyDictionary<string, CashBalances.ForeignBalance> foreign = null;
        (DateTime Date, decimal Amount, int Accounts) opening;
        if (openingAs.HasValue) opening = openingAs.Value;
        else
        {
            var o = CashBalances.Opening(db, tenant);
            opening = (o.Date, o.Amount, o.Accounts);
            foreign = o.Foreign;
        }
        var p = new FinancePosition
        {
            OpeningDate = opening.Date, Opening = opening.Amount, Accounts = opening.Accounts, Today = today,
            AheadFrom = aheadFrom, AheadTo = aheadTo, balancesStamp = stamp,
        };
        var delays = CustomerDelays(db, tenant);

        var extra = scenario?.Plan != null && scenario.Plan.Status == FinancePlanStatus.ROLLING ? 0 : (int)(scenario?.PaymentDelayDays ?? 0);
        var openingDate = opening.Date;
        var baseOutlook = CountsAsBase(scenario);

        var backFrom = Fin.ThisMonth.AddMonths(-1);

        var paidFrom = openingDate.AddDays(1) < backFrom ? openingDate.AddDays(1) : backFrom;

        var vatFrom = VatPeriodOf(Fin.MonthOf(paidFrom).AddMonths(-1), paysVat && quarterly);

        var scenarioFrom = Fin.ThisMonth;
        var openFrom = FinanceAssumptions.OpenFrom(db, tenant);
        var cost = FinanceEntryKind.COST;

        var recurring = FinanceSource.RECURRING;
        var query = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
            .Where(e => e.Kind != FinanceEntryKind.LABOUR && !e.SourceKey.StartsWith("run:") && !e.SourceKey.StartsWith("sup:"));
        query = scenario == null
            ? query.Where(e => e.Scenario == null && (e.Month >= vatFrom || (!e.Paid && e.Source != recurring) || e.CashDate >= paidFrom))
            : query.Where(e => (e.Scenario == null && (e.Month >= vatFrom || (!e.Paid && e.Source != recurring) || e.CashDate >= paidFrom)) || (e.Scenario == scenario
                && (e.Month >= scenarioFrom || (e.Month >= openFrom && e.Kind == cost && e.PlanItem != null && e.PlanItem.EstimateOnly && e.PlanItem.Scenario == null))));
        var rows = query.Select(e => new Entry
        {
            Id = e.Id,
            Planned = e.Scenario != null,
            Kind = e.Kind.Code,
            Source = e.Source.Code,
            Month = e.Month,
            CashDate = e.CashDate,
            Paid = e.Paid,
            Amount = e.Amount,
            AmountBase = e.AmountBase,
            VatBase = e.VatBase,
            Name = e.Name,
            Company = (Guid?)e.Company.Id,
            CompanyName = e.Company.Name,
            Currency = e.Currency.Code,
            RecurringItem = e.PlanItem != null && e.PlanItem.Scenario == null && !e.PlanItem.EstimateOnly,
            Layer = e.Layer.Code,
            AmountHigh = e.AmountHigh,
            Group = e.CashGroup.Code,
            ItemMethod = e.PlanItem.Method.Code,
            Uncertain = e.Uncertain,
            ManualAmount = e.ManualAmount,
            ManualMonth = e.ManualMonth,
            Invoice = (Guid?)e.OutgoingInvoice.Id,
            Item = (Guid?)e.PlanItem.Id,
            Order = (Guid?)e.SalesOrder.Id,
            Subscription = (Guid?)e.Subscription.Id,
        }).ToList();

        foreach (var row in rows) if (row.Planned || IsItem(row)) Manual(row);

        var skip = FinanceForecast.JournalRowsItWrites(db, tenant, scenario);
        if (skip.Any) rows.RemoveAll(e => skip.Skips(e.Planned, e.Source, e.Item, e.Month));
        p.minimum = Minimums(rows);

        var flowRows = currencyIn == null ? rows : rows.Where(e => currencyIn((e.Currency ?? "").Trim().ToUpperInvariant())).ToList();

        var expected = new List<Flow>();
        var cautious = new List<Flow>();
        var cautiousRows = new List<Entry>();
        var candidates = new List<Candidate>();
        var receivables = new List<Receivable>();
        var atRiskInvoices = new HashSet<Guid>();
        var atRiskOverdue = 0m;

        var expectedFx = new Dictionary<string, decimal>();
        var cautiousFx = new Dictionary<string, decimal>();
        string CashGroupOf(Entry e) => string.IsNullOrEmpty(e.Group) ? GroupOtherCode : e.Group;
        DateTime Earliest(DateTime d) => d < tomorrow ? tomorrow : d;

        bool Due(Entry e) => IsItem(e) && e.CashDate != null && Fin.MonthOf(e.CashDate.Value) <= Fin.ThisMonth;

        var documents = new HashSet<(Guid, DateTime)>(rows.Where(e => !e.Planned && e.Kind == KindCost && e.Company.HasValue && (e.Source == SourceInvoice || e.Source == SourceOrderCost))
            .Select(e => (e.Company.Value, Fin.MonthOf(e.Month))));
        bool Netted(Entry e) => e.Kind == KindCost && e.Company.HasValue && e.ItemMethod != MethodOneOff;
        var assumptions = openingAs.HasValue ? null : FinanceAssumptions.Of(db, tenant, openingDate, flowRows.Where(Due).Select(e => new FinanceAssumptions.Row
        {
            Id = e.Id, Income = Sign(e) * (e.AmountBase + e.VatBase) > 0m, Salary = e.Group == GroupSalaries || e.ItemMethod == MethodHire, Company = e.Company,
            Netted = Netted(e), Replaced = Netted(e) && documents.Contains((e.Company.Value, Fin.MonthOf(e.Month))),
            Day = e.CashDate.Value.Date, Month = e.Month, Gross = Math.Abs(e.AmountBase + e.VatBase),
        }));
        foreach (var e in flowRows)
        {
            var revenue = e.Kind == KindRevenue;

            var inItsCurrency = Fin.R2(e.Amount + (e.AmountBase != 0m ? e.VatBase * e.Amount / e.AmountBase : 0m));
            var gross = Sign(e) * (inCurrency ? inItsCurrency : e.AmountBase + e.VatBase);
            var code = (e.Currency ?? "").Trim().ToUpperInvariant();
            decimal? revalued = foreign != null && foreign.TryGetValue(code, out var fb) ? Sign(e) * inItsCurrency * fb.Rate - gross : (decimal?)null;
            var group = GroupOf(e);
            Delay? known = e.Company.HasValue && delays.TryGetValue(e.Company.Value, out var d) ? d : (Delay?)null;

            if (Due(e))
            {
                var payDay = e.CashDate.Value.Date;
                var state = assumptions == null ? payDay <= today ? FinanceAssumptions.State.Paid : FinanceAssumptions.State.Open : assumptions.Of(e.Id);
                if (state != FinanceAssumptions.State.Open || payDay <= today)
                {
                    var unsure = e.Planned && revenue && (Uncertain(e) || e.Uncertain);
                    if (!unsure) cautiousRows.Add(e);
                    var open = state == FinanceAssumptions.State.Open;

                    var on = open ? tomorrow : assumptions != null && payDay > openingDate ? openingDate : payDay;
                    if (state == FinanceAssumptions.State.Closed && payDay > openingDate) continue;
                    if (on < paidFrom || on > end) continue;
                    Flow Item(decimal amount) => new Flow { Date = on, Month = Fin.MonthOf(e.Month), Amount = amount, Group = group, Label = e.Name, Entry = e.Id, CashGroup = CashGroupOf(e), Company = e.Company, Document = e.Invoice ?? e.Order ?? e.Subscription, Assumption = open, Settled = !open };
                    if (!(baseOutlook && OutOfRealistic(e))) expected.Add(Item(gross));

                    if (!unsure && !(open && revenue)) cautious.Add(Item(open && !revenue && e.AmountHigh is decimal top && top > e.AmountBase ? Sign(e) * (top + e.VatBase) : gross));
                    continue;
                }
            }
            var paidUnsure = e.Planned && e.Paid && revenue && (Uncertain(e) || e.Uncertain);
            if (!e.Planned || e.Paid)
            {
                if (!paidUnsure) cautiousRows.Add(e);
                if (e.CashDate == null) continue;
                var due = e.CashDate.Value.Date;
                if (e.Paid)
                {
                    if (due < paidFrom || due > end) continue;
                    var paid = new Flow { Date = due, Month = Fin.MonthOf(e.Month), Amount = gross, Group = group, Label = e.Name, Entry = e.Id, CashGroup = CashGroupOf(e), Company = e.Company, Document = e.Invoice ?? e.Order ?? e.Subscription };

                    var revalue = revalued.HasValue && due > openingDate && due <= today;
                    if (!(baseOutlook && OutOfRealistic(e)))
                    {
                        expected.Add(paid);
                        if (revalue) Fin.Add(expectedFx, code, revalued.Value);
                    }
                    if (!paidUnsure)
                    {
                        cautious.Add(paid);
                        if (revalue) Fin.Add(cautiousFx, code, revalued.Value);
                    }
                    continue;
                }

                var date = revenue ? ExpectedDay(due, extra) : Earliest(due);
                if (date <= end) expected.Add(new Flow { Date = date, Month = Fin.MonthOf(e.Month), Amount = gross, Group = group, Label = e.Name, Entry = e.Id, CashGroup = CashGroupOf(e), Company = e.Company, Document = e.Invoice ?? e.Order ?? e.Subscription });
                if (revenue && gross > 0m) receivables.Add(new Receivable { Invoice = e.Invoice, Company = e.Company, Due = due, Day = date, Amount = gross });
                var atRisk = revenue && gross > 0m && (today - due).TotalDays > RiskOverdueDays;
                if (atRisk)
                {
                    atRiskOverdue += gross;
                    if (e.Invoice.HasValue) atRiskInvoices.Add(e.Invoice.Value);
                }
                else
                {
                    var late = revenue
                        ? ExpectedDay(due, (known?.Late ?? NoHistoryDays) + extra)
                        : Earliest(due);
                    if (late <= end) cautious.Add(new Flow { Date = late, Month = Fin.MonthOf(e.Month), Amount = gross, Group = group, Label = e.Name, Entry = e.Id, CashGroup = CashGroupOf(e), Company = e.Company, Document = e.Invoice ?? e.Order ?? e.Subscription });
                }
                if (revenue && gross > 0m && due < today)
                    candidates.Add(new Candidate { Kind = FinanceAnswer.HelpRemind, Day = date, Due = due, Amount = gross, Invoice = e.Invoice, Company = e.Company, Label = !string.IsNullOrWhiteSpace(e.CompanyName) ? e.CompanyName : (e.Name ?? "") });
                else if (!revenue && gross < 0m && (e.Group == GroupOneOff || e.Group == GroupRecurring))
                    candidates.Add(new Candidate { Kind = FinanceAnswer.HelpPostpone, Day = date, Due = due, Amount = -gross, Item = e.Item, Company = e.Company, Label = e.Name ?? "" });
                continue;
            }

            var uncertain = revenue && (Uncertain(e) || e.Uncertain);
            if (!uncertain) cautiousRows.Add(e);
            if (e.CashDate == null) continue;
            var day = Earliest(e.CashDate.Value.Date);
            if (day <= openingDate || day > end) continue;
            if (baseOutlook && OutOfRealistic(e)) continue;
            expected.Add(new Flow { Date = day, Month = Fin.MonthOf(e.Month), Amount = gross, Group = group, Label = e.Name, Entry = e.Id, CashGroup = CashGroupOf(e), Company = e.Company, Document = e.Invoice ?? e.Order ?? e.Subscription });
            if (revenue && gross > 0m && e.Group == GroupDrafts)
                candidates.Add(new Candidate { Kind = FinanceAnswer.HelpDraft, Day = day, Due = day, Amount = gross, Invoice = e.Invoice, Company = e.Company, Label = e.Name ?? "" });
            else if (!revenue && gross < 0m && (e.Group == GroupOneOff || e.Group == GroupRecurring))
                candidates.Add(new Candidate { Kind = FinanceAnswer.HelpPostpone, Day = day, Due = day, Amount = -gross, Item = e.Item, Company = e.Company, Label = e.Name ?? "" });
            if (uncertain) continue;
            var shift = revenue ? (known.HasValue ? known.Value.Late : NoHistoryDays) : 0;
            var later = Earliest(day.AddDays(shift));

            var cautiousAmount = !revenue && e.AmountHigh is decimal high && high > e.AmountBase ? Sign(e) * (high + e.VatBase) : gross;
            if (later <= end) cautious.Add(new Flow { Date = later, Month = Fin.MonthOf(e.Month), Amount = cautiousAmount, Group = group, Label = e.Name, Entry = e.Id, CashGroup = CashGroupOf(e), Company = e.Company, Document = e.Invoice ?? e.Order ?? e.Subscription });
        }
        if (assumptions != null)
            foreach (var part in assumptions.Parts)
            {
                var flow = new Flow { Date = Earliest(part.Day), Month = Fin.MonthOf(part.Day), Amount = part.Amount, Group = Recurring, Label = "Paid by the bank", CashGroup = PaidPart };
                if (flow.Date > end) continue;
                expected.Add(flow);
                cautious.Add(flow);
            }
        if (paysVat)
        {

            var bankVatDates = Scope.OfTenant(db, tenant, db.BankMovementSet)
                .Where(m => m.Date <= openingDate && (m.ClassManual == FinanceBank.Vat || (string.IsNullOrEmpty(m.ClassManual) && m.Class == FinanceBank.Vat)))
                .Select(m => m.Date).ToList();
            DateTime? skipVatUntil = bankVatDates.Count > 0 ? bankVatDates.Max().Date : (DateTime?)null;

            expected.AddRange(VatFlows(rows.Where(e => !baseOutlook || !e.Planned || !OutOfRealistic(e)).ToList(), paidFrom, end, quarterly, cautious: false, today, skipVatUntil));
            cautious.AddRange(VatFlows(cautiousRows, paidFrom, end, quarterly, cautious: true, today, skipVatUntil));
        }

        if (foreign != null)
            foreach (var kv in foreign.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var balance = kv.Value.Amount * kv.Value.Rate - kv.Value.AmountBase;
                expected.AddRange(RateDifference(kv.Key, balance + Fin.Get(expectedFx, kv.Key), today));
                cautious.AddRange(RateDifference(kv.Key, balance + Fin.Get(cautiousFx, kv.Key), today));
            }
        p.Expected = new Line(opening.Amount, expected, openingDate);
        p.Cautious = new Line(opening.Amount, cautious, openingDate);

        if (RollingVariant(scenario) == Variant.Cautious) p.Expected = p.Cautious;
        p.candidates = candidates;
        p.Owed = receivables;
        p.AtRiskOverdue = Fin.R2(atRiskOverdue);
        p.AtRiskOverdueCount = atRiskInvoices.Count;
        return p;
    }

    public const string ExchangeDifference = "EXCHANGE_DIFFERENCE";

    private static IEnumerable<Flow> RateDifference(string code, decimal amount, DateTime today) =>
        amount == 0m ? Enumerable.Empty<Flow>()
        : new[] { new Flow { Date = today, Amount = amount, Group = Other, Label = "Exchange rate difference " + code, CashGroup = ExchangeDifference } };

    private static readonly string GroupOtherCode = FinanceCashGroup.OTHER.Code, GroupVatCode = FinanceCashGroup.VAT.Code;
    private static readonly string GroupOrders = FinanceCashGroup.ORDERS.Code, GroupIssued = FinanceCashGroup.ISSUED_INVOICES.Code;
    private static readonly string GroupDrafts = FinanceCashGroup.INVOICE_DRAFTS.Code, GroupOneOff = FinanceCashGroup.ONE_OFF.Code,
        GroupRecurring = FinanceCashGroup.RECURRING.Code, GroupSubscriptions = FinanceCashGroup.SUBSCRIPTIONS.Code;

    public static bool IsBaseOutlook(FinanceScenario scenario) =>
        scenario != null && scenario.Type == FinanceScenarioType.REALISTIC && scenario.Plan != null && scenario.Plan.Status == FinancePlanStatus.ROLLING;

    public static bool CountsAsBase(FinanceScenario scenario) => CountsAsBase(scenario, 0);

    private static bool CountsAsBase(FinanceScenario scenario, int depth) =>
        scenario != null && depth <= 10
        && (IsBaseOutlook(scenario) || (scenario.Type == FinanceScenarioType.WHAT_IF && CountsAsBase(scenario.Base, depth + 1)));

    public enum Variant { None, Optimistic, Cautious }

    public static Variant RollingVariant(FinanceScenario scenario) => RollingVariant(scenario, 0);

    private static Variant RollingVariant(FinanceScenario scenario, int depth) =>
        scenario?.Plan == null || scenario.Plan.Status != FinancePlanStatus.ROLLING || depth > 10 ? Variant.None
        : scenario.Type == FinanceScenarioType.WHAT_IF ? RollingVariant(scenario.Base, depth + 1)
        : scenario.Type == FinanceScenarioType.OPTIMISTIC ? Variant.Optimistic : scenario.Type == FinanceScenarioType.PESSIMISTIC ? Variant.Cautious : Variant.None;

    public static bool OutOfCautious(FinanceEntry e) =>
        e.Scenario != null && e.Kind?.Code == KindRevenue && (e.Uncertain || Uncertain(new Entry { Layer = e.Layer?.Code, Name = e.Name }));

    private static bool OutOfRealistic(Entry e) => OutOfRealistic(e.Kind, e.Uncertain, e.Layer, e.Name);

    public static bool OutOfBase(FinanceEntry e) => e.Scenario != null && OutOfRealistic(e.Kind?.Code, e.Uncertain, e.Layer?.Code, e.Name);

    public static bool OutOfBase(string kind, bool uncertain, string layer, string name) => OutOfRealistic(kind, uncertain, layer, name);

    private static bool OutOfRealistic(string kind, bool uncertain, string layer, string name)
    {
        if (kind != KindRevenue) return false;
        if (uncertain) return true;
        if (!string.IsNullOrEmpty(layer) && layer != LayerActual) return layer == LayerProbable;
        var n = name ?? "";
        return n.StartsWith("Pipeline ", StringComparison.Ordinal) || n.StartsWith("New business", StringComparison.Ordinal);
    }

    private static bool Uncertain(Entry e)
    {
        if (!string.IsNullOrEmpty(e.Layer) && e.Layer != LayerActual) return e.Layer == LayerExpected || e.Layer == LayerProbable;
        var n = e.Name ?? "";
        return n.StartsWith("Order ", StringComparison.Ordinal) || n.StartsWith("Pipeline ", StringComparison.Ordinal) || n.StartsWith("New business", StringComparison.Ordinal);
    }

    private static decimal Sign(Entry e) => e.Kind == KindRevenue || e.Kind == KindCashOther ? 1m : -1m;

    private static string GroupOf(Entry e)
    {
        if (e.Planned)
        {

            if (e.Kind == KindRevenue) return PlannedRevenue;
            if (e.Kind == KindCashOther) return Other;
            return e.Source == SourceRecurring || e.RecurringItem ? Recurring : PlannedCosts;
        }
        if (e.Source == SourceRecurring && e.Kind != KindRevenue) return Recurring;
        if (e.Kind == KindCashOther) return Other;
        return e.Kind == KindRevenue ? Receivables : Payables;
    }

    private static IEnumerable<Flow> VatFlows(List<Entry> rows, DateTime from, DateTime end, bool quarterly, bool cautious, DateTime today, DateTime? skipUntil = null)
    {
        var months = quarterly ? 3 : 1;
        var byPeriod = rows.Where(e => e.Kind == KindRevenue || e.Kind == KindCost)
            .GroupBy(e => VatPeriodOf(e.Month, quarterly)).ToDictionary(g => g.Key, g => g.Sum(e => e.Kind == KindRevenue ? e.VatBase : -e.VatBase));
        for (var m = VatPeriodOf(Fin.MonthOf(from).AddMonths(-1), quarterly); m <= Fin.MonthOf(end); m = m.AddMonths(months))
        {
            var net = byPeriod.TryGetValue(m, out var v) ? v : 0m;
            if (net == 0m) continue;
            var date = Fin.DayIn(m.AddMonths(months), 25);
            if (skipUntil.HasValue && date <= skipUntil.Value) continue;
            if (net < 0m && date > today)
            {
                if (cautious) continue;
                date = date.AddDays(30);
            }
            if (date < from.Date || date > end) continue;
            var label = quarterly ? $"VAT Q{(m.Month - 1) / 3 + 1}/{m.Year}" : "VAT " + Fin.MonthYear(m);
            yield return new Flow { Date = date, Amount = -net, Group = Vat, Label = label, CashGroup = GroupVatCode };
        }
    }

    public static ToInvoice ToInvoiceOf(AppDatabase db, Tenant tenant, DateTime month)
    {
        if (tenant == null) return null;
        month = Fin.MonthOf(month);
        var to = Fin.EndOf(month);
        var horizon = Fin.EndOf(Fin.ThisMonth.AddMonths(4));
        var p = Of(db, tenant, FinanceQuery.Realistic(db, tenant), to > horizon ? to : horizon);
        var flows = p.Expected.InMonth(month).Where(f => f.CashGroup == GroupDrafts || f.CashGroup == GroupOrders || f.CashGroup == GroupSubscriptions).ToList();
        var issued = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
            .Where(e => e.Scenario == null && e.Month == month && e.CashGroup.Code == GroupIssued && e.Kind != FinanceEntryKind.LABOUR)
            .Select(e => new { Kind = e.Kind.Code, e.AmountBase, e.VatBase }).ToList();
        return new ToInvoice
        {
            Month = month,
            Amount = flows.Sum(f => f.Amount),
            Count = flows.Where(f => f.Document.HasValue).Select(f => f.Document.Value).Distinct().Count(),
            Issued = issued.Sum(e => (e.Kind == KindRevenue || e.Kind == KindCashOther ? 1m : -1m) * (e.AmountBase + e.VatBase)),
        };
    }

    public sealed class ToInvoice
    {
        public DateTime Month;
        public decimal Amount, Issued;
        public int Count;
    }

    public static FinanceAnswer AnswerOf(AppDatabase db, Tenant tenant) => AnswerOf(db, tenant, null);

    public static FinanceAnswer AnswerOf(AppDatabase db, Tenant tenant, FinanceScenario variant)
    {
        var scenario = variant ?? FinanceQuery.Realistic(db, tenant);
        var month = Fin.ThisMonth.AddMonths(1);
        var end = Fin.EndOf(month) > HorizonEnd ? Fin.EndOf(month) : HorizonEnd;
        var a = Of(db, tenant, scenario, end).Answer(month, scenario != null && scenario.ComputedAt != null, HorizonEnd);

        var old = FinanceForecast.OldOrders(db, tenant);
        a.OldOrders = old.Select(o => o.Order.Id).Distinct().ToList();
        a.OldOrdersAmount = old.Sum(o => o.Amount);
        a.Written = Scope.OfTenant(db, tenant, db.CashBalanceSet).Select(b => (DateTime?)b.Date).Max();
        return a;
    }

    public const int HorizonDays = 90;
    public static DateTime HorizonEnd => Clock.Today.AddDays(HorizonDays);

    private FinanceAnswer.Dip WorstOf(Line line, DateTime to)
    {
        FinanceAnswer.Dip worst = null;
        var from = Today.AddDays(1);
        for (var m = Fin.MonthOf(from); m <= to; m = m.AddMonths(1))
        {
            var low = line.Lowest(m < from ? from : m, Fin.EndOf(m) > to ? to : Fin.EndOf(m));
            var dip = new FinanceAnswer.Dip { Day = low.Day, Balance = low.Balance, Minimum = MinimumOf(m) };
            if (worst == null || dip.Missing > worst.Missing) worst = dip;
        }
        return worst ?? new FinanceAnswer.Dip { Day = to, Balance = line.BalanceAt(to), Minimum = MinimumOf(to) };
    }

    private FinanceAnswer.Dip LowestOf(Line line, DateTime to)
    {
        var low = line.Lowest(Today.AddDays(1), to);
        return new FinanceAnswer.Dip { Day = low.Day, Balance = low.Balance, Minimum = MinimumOf(low.Day) };
    }

    public FinanceAnswer Answer(DateTime month, bool forecast, DateTime? horizon = null)
    {
        month = Fin.MonthOf(month);
        var to = Fin.EndOf(month);
        var last = horizon ?? to;
        var expWorst = WorstOf(Expected, last);
        var cautWorst = WorstOf(Cautious, last);
        var a = new FinanceAnswer
        {
            Month = month, From = Today, To = to, HorizonTo = last, Realistic = expWorst, Careful = cautWorst,
            Cash = Cash, HasBalance = HasBalance, Accounts = Accounts, OpeningDate = OpeningDate,
            BalanceAgeDays = HasBalance ? (int)(Today - OpeningDate.Date).TotalDays : 0,
            Lowest = LowestOf(Expected, last), CautiousLowest = LowestOf(Cautious, last), EndMinimum = MinimumOf(month),
            End = Expected.BalanceAt(to), CautiousEnd = Cautious.BalanceAt(to),
            AtRiskOverdue = AtRiskOverdue, AtRiskOverdueCount = AtRiskOverdueCount,
        };

        var bucket = Expected.Buckets(new[] { (Today.AddDays(1), to) })[0];
        a.In = bucket.In;
        a.Out = bucket.Out;

        a.OverdueIn = Owed.Where(r => r.Due < Today && r.Day > Today && r.Day <= to).Sum(r => r.Amount);
        if (!HasBalance) a.Missing.Add(FinanceAnswer.MissingBalance);
        else if (a.BalanceAgeDays > FinanceAnswer.StaleDays) a.Missing.Add(FinanceAnswer.MissingStale);
        if (!forecast) a.Missing.Add(FinanceAnswer.MissingForecast);
        a.Verdict = a.Missing.Count > 0 ? FinanceAnswer.UNKNOWN
            : expWorst.Missing > 0m ? FinanceAnswer.NO
            : cautWorst.Missing > 0m ? FinanceAnswer.TIGHT
            : FinanceAnswer.YES;
        if (a.Verdict == FinanceAnswer.TIGHT || a.Verdict == FinanceAnswer.NO) a.Helps.AddRange(HelpsOf(last));
        return a;
    }

    private List<FinanceAnswer.Help> HelpsOf(DateTime to)
    {
        var drafts = candidates.Where(c => c.Kind == FinanceAnswer.HelpDraft && c.Invoice.HasValue)
            .GroupBy(c => c.Invoice.Value)
            .Select(g => new FinanceAnswer.Help { Kind = FinanceAnswer.HelpDraft, Id = g.Key, Company = g.First().Company, Amount = g.Sum(c => c.Amount), Day = g.Min(c => c.Day), Count = 1, Label = g.First().Label ?? "" })
            .OrderByDescending(h => h.Amount).Take(2);
        var overdue = candidates.Where(c => c.Kind == FinanceAnswer.HelpRemind && c.Company.HasValue)
            .GroupBy(c => c.Company.Value)
            .Select(g => new FinanceAnswer.Help { Kind = FinanceAnswer.HelpRemind, Id = g.Key, Company = g.Key, Amount = g.Sum(c => c.Amount), Day = g.Min(c => c.Due),
                Count = g.Select(c => c.Invoice).Distinct().Count(), Label = g.Select(c => c.Label).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "" })
            .OrderByDescending(h => h.Amount).Take(2);
        var cost = candidates.Where(c => c.Kind == FinanceAnswer.HelpPostpone && c.Item.HasValue && c.Day >= Today && c.Day <= to)
            .OrderByDescending(c => c.Amount).ThenBy(c => c.Day)
            .Select(c => new FinanceAnswer.Help { Kind = FinanceAnswer.HelpPostpone, Id = c.Item.Value, Company = c.Company, Amount = c.Amount, Day = c.Day, Count = 1, Label = c.Label })
            .Take(1);
        return drafts.Concat(overdue).Concat(cost).OrderByDescending(h => h.Amount).Take(FinanceAnswer.MaxHelps).ToList();
    }
}

public sealed class FinanceAnswer
{
    public const string YES = "YES", TIGHT = "TIGHT", NO = "NO", UNKNOWN = "UNKNOWN";

    public const string MissingBalance = "BALANCE", MissingStale = "STALE_BALANCE", MissingForecast = "FORECAST";

    public const string HelpDraft = "DRAFT", HelpRemind = "REMIND", HelpPostpone = "POSTPONE";

    public const int StaleDays = 14, OldBalanceDays = 3, MaxHelps = 3;

    public sealed class Dip
    {
        public DateTime Day;
        public decimal Balance, Minimum;
        public decimal Missing => Minimum - Balance;
    }

    public sealed class Help
    {
        public string Kind = "", Label = "";

        public Guid Id;
        public Guid? Company;
        public decimal Amount;
        public DateTime Day;

        public int Count;
    }

    public string Verdict = UNKNOWN;

    public DateTime Month, From, To, HorizonTo;

    public Dip Realistic = new Dip(), Careful = new Dip();

    public decimal Minimum => Deciding.Minimum;

    public Dip Lowest = new Dip(), CautiousLowest = new Dip();

    public decimal End, CautiousEnd, In, Out;

    public decimal EndMinimum;

    public decimal Cash;
    public bool HasBalance;
    public int Accounts, BalanceAgeDays;
    public DateTime OpeningDate;

    public DateTime? Written;
    public readonly List<string> Missing = new List<string>();
    public readonly List<Help> Helps = new List<Help>();

    public List<Guid> OldOrders = new List<Guid>();
    public decimal OldOrdersAmount;

    public decimal OverdueIn;

    public decimal AtRiskOverdue;
    public int AtRiskOverdueCount;

    public bool CautiousDecides => Verdict == YES || Verdict == TIGHT;
    public Dip Deciding => CautiousDecides ? Careful : Realistic;
    public Dip Decisive => CautiousDecides ? CautiousLowest : Lowest;
    public Dip Other => CautiousDecides ? Lowest : CautiousLowest;
}
