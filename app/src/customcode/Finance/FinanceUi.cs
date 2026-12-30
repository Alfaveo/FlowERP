namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public static class FinanceUi
{

    public const string Stylesheet = ".fin{border-collapse:collapse;font-size:12.5px;width:100%;background:var(--jv-component-layout-surface-background);color:var(--jv-surface-primary-primaryText)}"
        + ".fin th,.fin td{padding:3px 8px;border-bottom:1px solid var(--jv-component-datagrid-row-borderColor);text-align:right;white-space:nowrap}"
        + ".fin th{color:var(--jv-surface-primary-secondaryText);font-weight:600;background:var(--jv-component-datagrid-header-background)}.fin td.l,.fin th.l{text-align:left;white-space:normal}"
        + ".fin tr.sum td{font-weight:700;border-top:2px solid color-mix(in srgb,var(--jv-surface-primary-secondaryText) 55%,transparent)}"
        + ".fin tr.sub td{color:var(--jv-surface-primary-secondaryText)}.fin .f{font-style:italic;color:var(--jv-surface-primary-secondaryText)}.fin .neg{color:var(--jv-color-danger-darkest)}"
        + ".fin .pos{color:var(--jv-color-success-tintText)}.fin a{color:var(--jv-color-primary-dark);text-decoration:none}"

        + ".finwrap{overflow-x:auto;max-width:100%}.finwrap .fin td:first-child,.finwrap .fin th:first-child{position:sticky;left:0;z-index:1;background:var(--jv-component-layout-surface-background);min-width:160px}"
        + ".finwrap .fin th:first-child{background:var(--jv-component-datagrid-header-background)}"

        + ".fin th.cur{scroll-initial-target:nearest;scroll-snap-align:end}";

    public const string OutlookWeeksStylesheet = ".fin{font-size:0.8125rem}.fin th,.fin td{padding:3px 4px}.fin thead th{white-space:normal}"
        + ".finwrap .fin td:first-child,.finwrap .fin th:first-child{min-width:0;width:7.5rem}"

        + ".fin th+th,.fin td+td{border-left:1px solid var(--jv-component-datagrid-row-borderColor)}"
        + ".fin tr>:nth-child(even):not(:first-child){background-color:color-mix(in srgb,var(--jv-color-secondary-lightest) 45%,var(--jv-component-layout-surface-background))}";

    private static string N(decimal v) => Fin.N0(v);
    private static string Cell(decimal v, bool forecast = false, bool colour = false) =>
        $"<td class=\"{(forecast ? "f" : "")}{(colour && v < 0m ? " neg" : "")}\">{(v == 0m ? "–" : N(v))}</td>";
    private static string Pct(decimal part, decimal whole) => whole == 0m ? "–" : Math.Round(part / whole * 100m, 1).ToString("0.0") + " %";
    private static string CompanyLink(Company c) => c == null ? "–" : $"<a href=\"{Fin.H(Fin.Relative(App.Urls.Pages.Company_detail.Generate(c)))}\">{Fin.H(c.Name)}</a>";

    public sealed class Kpi
    {
        public string Currency = "";
        public decimal Revenue, Costs, Mrr, CashToday, Overdue, PayablesDue30, LowestCash;
        public bool WithForecast, HasCash, HasLowest, FromBank;
        public int ToClassify;
        public DateTime OpeningDate;
        public string LowestCaption = "";

        public decimal Profit => Revenue - Costs;
        public string Money(decimal v) => Fin.Money(v, Currency);
        public string RevenueText => Money(Revenue);
        public string CostsText => Money(Costs);
        public string ProfitText => Money(Profit);
        public string MrrText => Money(Mrr);
        public string CashText => HasCash ? Money(CashToday) : "–";
        public string OverdueText => Money(Overdue);
        public string PayablesDue30Text => Money(PayablesDue30);
        public string LowestText => Money(LowestCash);
        public string RevenueCaption => App.Translations.MsgFinActualDocs;

        public string CostsCaption => ToClassify > 0 ? string.Format(App.Translations.MsgFinToClassify, ToClassify) : App.Translations.MsgFinWithoutOwnWork;
        public string ProfitCaption => string.Format(App.Translations.MsgFinMarginOf, Pct(Profit, Revenue));
        public string CashCaption => !HasCash ? App.Translations.MsgFinWriteBalance
            : string.Format(FromBank ? App.Translations.MsgFinBankAsOf : App.Translations.MsgFinCashSince, Fin.Date(OpeningDate));
    }

    public static Kpi Kpis(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view) =>
        FinanceQuery.Cached(db, "kpi:" + view?.Id, () => BuildKpis(db, ctx, view));

    private static Kpi BuildKpis(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {
        var kpi = new Kpi();
        if (!FinanceQuery.CanSee(db, ctx)) return kpi;
        var tenant = Fin.Current(db, ctx);
        kpi.Currency = Fin.BaseCode(db, tenant);

        var totals = FinanceQuery.ActualTotalsOf(db, ctx, view);
        kpi.Revenue = totals.Revenue;
        kpi.Costs = totals.Costs;
        kpi.WithForecast = false;
        kpi.ToClassify = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.Status != IncomingInvoiceStatus.CANCELLED).ToList()
            .Sum(i => i.Items.Count(l => !CostClassifier.IsDone(l)));
        kpi.Mrr = FinanceQuery.Mrr(db, tenant);

        var scenario = FinanceQuery.ScenarioOf(db, ctx, view);
        var position = FinancePosition.Of(db, tenant, scenario);
        kpi.HasCash = position.HasBalance;
        kpi.OpeningDate = position.OpeningDate;
        kpi.FromBank = kpi.HasCash && Scope.OfTenant(db, tenant, db.BankMovementSet).Any();
        if (kpi.HasCash) kpi.CashToday = position.Cash;
        kpi.Overdue = FinanceQuery.Overdue(db, tenant);

        var due30 = Clock.Today.AddDays(30);
        var rates = FinanceRates.Of(db, tenant);
        kpi.PayablesDue30 = Math.Round(FinanceQuery.UnpaidReceived(db, ctx)
            .Where(i => !Fin.Real(i.DueDate) || i.DueDate.Date <= due30)
            .Sum(i =>
            {
                var a = FinanceQuery.AmountsOf(db, i);
                var day = Fin.RealOrNull(i.TaxPointDate) ?? Fin.RealOrNull(i.IssueDate) ?? Clock.Today;
                return rates.ToBase(a.Remaining, a.Currency, day);
            }), 0, MidpointRounding.AwayFromZero);

        if (FinanceOutlook.AnswerOf(db, ctx) is FinanceAnswer a && a.HasBalance && !a.Missing.Contains(FinanceAnswer.MissingForecast))
        {
            kpi.HasLowest = true;
            kpi.LowestCash = a.Lowest.Balance;
            kpi.LowestCaption = string.Format(App.Translations.MsgFinLowestIn, FinancePosition.HorizonDays, Fin.Date(a.Lowest.Day));
        }
        return kpi;
    }

    public static (DateTime Day, decimal Balance, decimal Minimum)? BelowMinimum(FinancePosition position)
    {
        if (position == null) return null;
        for (var m = Fin.MonthOf(position.AheadFrom); m <= position.AheadTo; m = m.AddMonths(1))
        {
            var minimum = position.MinimumOf(m);
            if (minimum <= 0m) continue;
            var from = m < position.AheadFrom ? position.AheadFrom : m;
            var to = Fin.EndOf(m) > position.AheadTo ? position.AheadTo : Fin.EndOf(m);
            var low = position.Expected.Lowest(from, to);
            if (low.Balance < minimum) return (low.Day, low.Balance, minimum);
        }
        return null;
    }

    public static string Warnings(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return "";
        var tenant = Fin.Current(db, ctx);
        var w = new List<string>();
        var realistic = FinanceQuery.Realistic(db, tenant);
        if (realistic == null) w.Add(App.Translations.MsgFinWarnNotComputed);
        var position = FinancePosition.Of(db, tenant, realistic);

        if (FinanceOutlook.AnswerOf(db, ctx) is FinanceAnswer a && (a.Verdict == FinanceAnswer.NO || a.Verdict == FinanceAnswer.TIGHT))
            w.Add(FinanceOutlook.QuestionText(db, ctx) + " " + FinanceOutlook.VerdictText(db, ctx) + ". " + FinanceOutlook.ReasonText(db, ctx));
        if (!position.HasBalance) w.Add(App.Translations.MsgFinWarnNoBalance);
        var unclassified = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.Status != IncomingInvoiceStatus.CANCELLED).ToList().Sum(i => i.Items.Count(l => l.CostCategory == null));
        if (unclassified > 0) w.Add(string.Format(App.Translations.MsgFinWarnUnclassified, unclassified));
        if (!Scope.OfTenant(db, tenant, db.FinanceItemSet).Any(i => i.Scenario == null)) w.Add(App.Translations.MsgFinWarnNoRecurring);

        var missingRates = new HashSet<string>(FinanceBalance.Cached(db, tenant, new[] { Fin.ThisMonth }).MissingRates, StringComparer.OrdinalIgnoreCase);
        var rates = FinanceRates.Of(db, tenant);
        var foreignDocCurrencies = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
            .Where(e => e.Scenario == null && e.Currency != null && e.Month >= Fin.Start)
            .Select(e => e.Currency.Code).Distinct().ToList();
        foreach (var code in foreignDocCurrencies)
            if (!string.IsNullOrWhiteSpace(code) && !rates.Known(code)) missingRates.Add(code.Trim().ToUpperInvariant());
        if (missingRates.Count > 0)
            w.Add(string.Format(App.Translations.MsgFinWarnMissingRates, string.Join(", ", missingRates.OrderBy(c => c, StringComparer.Ordinal))));
        return string.Join(" ", w);
    }

    private static string HeadCells(string first, params string[] rest) =>
        "<tr><th class=\"l\">" + Fin.H(first) + "</th>" + string.Concat(rest.Select(r => "<th>" + Fin.H(r) + "</th>"));

    private static string Head(string first, params string[] rest) => HeadCells(first, rest) + "</tr>";

    private static (DateTime From, DateTime To) CostsRange(long months)
    {
        var (from, to) = FinanceMargin.Period(months);
        if (from < Fin.Start) from = Fin.Start;
        return (from, to < from ? from : to);
    }

    private static List<FinanceEntry> CostsOf(AppDatabase db, Tenant tenant, DateTime from, DateTime to) =>
        FinanceQuery.ActualCosts(db, tenant, from, to).Where(e => !FinanceResult.OnlyExpected(db, tenant, e)).ToList();

    private static DateTime? FirstCosts(AppDatabase db, Tenant tenant) =>
        Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => e.Scenario == null && e.Kind == FinanceEntryKind.COST && e.Source != FinanceSource.RECURRING)
            .Select(e => (DateTime?)e.Month).Min() is DateTime first ? first < Fin.Start ? Fin.Start : first : (DateTime?)null;

    private static bool ComparesPrevious(AppDatabase db, Tenant tenant, long months)
    {
        var (from, to) = CostsRange(months);
        return FirstCosts(db, tenant) is DateTime first && from.AddMonths(-Fin.Months(from, to).Count()) >= Fin.MonthOf(first);
    }

    public static string NoPreviousText(AppDatabase db, IBusinessContext<UserProfile> ctx, long months)
    {
        var tenant = FinanceQuery.CanSee(db, ctx) ? Fin.Current(db, ctx) : null;
        if (tenant == null || ComparesPrevious(db, tenant, months)) return "";
        return FirstCosts(db, tenant) is DateTime first ? string.Format(App.Translations.MsgFinNoPrevPeriod, Fin.MonthYear(first)) : "";
    }

    private static string ChangeCell(bool compares, decimal total, decimal prev) =>
        !compares ? "<td>–</td>"
            : $"<td class=\"{(total > prev * 1.1m && prev > 0m ? "neg" : "")}\">{(prev == 0m ? Fin.H(App.Translations.MsgFinNew) : Pct(total - prev, prev))}</td>";

    private static string Cat(FinanceEntry e) => FinanceQuery.CategoryLabel(e);

    public static string CostsByCategoryHtml(AppDatabase db, IBusinessContext<UserProfile> ctx, long period)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return "";
        var tenant = Fin.Current(db, ctx);
        var (from, to) = CostsRange(period);
        var months = Fin.Months(from, to).ToList();
        var span = months.Count;
        var compares = ComparesPrevious(db, tenant, period);
        var list = CostsOf(db, tenant, from, to);
        var before = CostsOf(db, tenant, from.AddMonths(-span), from.AddMonths(-1));
        var sb = new StringBuilder("<div class=\"finwrap\"><table class=\"fin\"><tr><th class=\"l\">").Append(Fin.H(App.Translations.MsgFinCategory)).Append("</th>");
        foreach (var m in months) sb.Append($"<th>{Fin.H(Fin.MonthHead(m))}</th>");
        sb.Append("<th>").Append(Fin.H(App.Translations.FinBdTotal)).Append("</th><th>").Append(Fin.H(App.Translations.MsgFinPrevPeriod)).Append("</th><th>").Append(Fin.H(App.Translations.MsgFinChange)).Append("</th></tr>");
        foreach (var c in list.Select(Cat).Union(before.Select(Cat)).Distinct().OrderByDescending(c => list.Where(e => Cat(e) == c).Sum(e => e.AmountBase)))
        {
            var total = list.Where(e => Cat(e) == c).Sum(e => e.AmountBase);
            var prev = before.Where(e => Cat(e) == c).Sum(e => e.AmountBase);
            sb.Append($"<tr><td class=\"l\">{Fin.H(c)}</td>");
            foreach (var m in months) sb.Append(Cell(list.Where(e => e.Month == m && Cat(e) == c).Sum(e => e.AmountBase)));
            sb.Append($"{Cell(total)}{Cell(prev)}{ChangeCell(compares, total, prev)}</tr>");
        }
        sb.Append("<tr class=\"sum\"><td class=\"l\">").Append(Fin.H(App.Translations.FinBdTotal)).Append("</td>");
        foreach (var m in months) sb.Append(Cell(list.Where(e => e.Month == m).Sum(e => e.AmountBase)));
        sb.Append($"{Cell(list.Sum(e => e.AmountBase))}{Cell(before.Sum(e => e.AmountBase))}{ChangeCell(compares, list.Sum(e => e.AmountBase), before.Sum(e => e.AmountBase))}</tr></table></div>");
        return sb.ToString();
    }

    public static string CostSuppliersHtml(AppDatabase db, IBusinessContext<UserProfile> ctx, long period)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return "";
        var tenant = Fin.Current(db, ctx);
        var (from, to) = CostsRange(period);
        var span = Fin.Months(from, to).Count();
        var compares = ComparesPrevious(db, tenant, period);
        var list = CostsOf(db, tenant, from, to);
        var before = CostsOf(db, tenant, from.AddMonths(-span), from.AddMonths(-1));
        var suppliers = list.Where(e => e.Source == FinanceSource.IN_INVOICE && e.Company != null).GroupBy(e => e.Company.Id)
            .Select(g => (Company: g.First().Company, Total: g.Sum(e => e.AmountBase), Prev: before.Where(e => e.Company != null && e.Company.Id == g.Key).Sum(e => e.AmountBase), Months: g.Select(e => e.Month).Distinct().Count()))
            .OrderByDescending(x => x.Total).Take(20).ToList();
        var sb = new StringBuilder("<div class=\"finwrap\"><table class=\"fin\">").Append(Head(App.Translations.FinBdSupplier, App.Translations.MsgFinThisPeriod, App.Translations.MsgFinPrevPeriod, App.Translations.MsgFinChange, App.Translations.MsgFinMonthsWithInvoice));
        foreach (var s in suppliers)
            sb.Append($"<tr><td class=\"l\">{CompanyLink(s.Company)}</td>{Cell(s.Total)}{Cell(s.Prev)}{ChangeCell(compares, s.Total, s.Prev)}<td>{s.Months} / {span}</td></tr>");
        sb.Append("</table></div>");
        return sb.ToString();
    }

    private static (decimal Salaries, decimal Labour, decimal Hours) Utilization(AppDatabase db, IBusinessContext<UserProfile> ctx, long months)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return (0m, 0m, 0m);
        var tenant = Fin.Current(db, ctx);
        var (from, to) = CostsRange(months);
        var total = FinanceMargin.Of(db, tenant, MarginBy.Case, from, to).Total;
        var salaries = FinanceQuery.ActualCosts(db, tenant, from, to).Where(e => e.PlanItem != null && e.PlanItem.Method == FinanceMethod.HIRE).Sum(e => e.AmountBase);
        return (salaries, total.Labour, total.Hours);
    }

    public static bool HasUtilization(AppDatabase db, IBusinessContext<UserProfile> ctx, long months)
    {
        var (salaries, labour, hours) = Utilization(db, ctx, months);
        return salaries > 0m && labour > 0m && hours > 0m;
    }

    public static string UtilizationText(AppDatabase db, IBusinessContext<UserProfile> ctx, long months)
    {
        var (salaries, labour, _) = Utilization(db, ctx, months);
        return string.Format(App.Translations.MsgFinUtilization, N(salaries), N(labour), Pct(labour, salaries), N(salaries - labour));
    }

    private static string ListTitle(string format, int count, List<(string Code, decimal Amount)> sums)
    {
        var title = string.Format(format, count);
        var amounts = string.Join(" + ", sums.Select(s => Fin.Money2(s.Amount, s.Code)));
        return amounts.Length == 0 ? title : $"{title}, {amounts}";
    }

    public static string ReceivablesTitle(AppDatabase db, IBusinessContext<UserProfile> ctx) => ReceivablesTitle(db, ctx, null);

    public static string ReceivablesTitle(AppDatabase db, IBusinessContext<UserProfile> ctx, string due)
    {
        var list = FinanceQuery.Receivables(db, ctx, DueOf(due));
        var baseCode = list.Count == 0 ? "" : Fin.BaseCode(db, Fin.Current(db, ctx));
        var format = DueOf(due) switch
        {
            true => App.Translations.MsgFinReceivablesOverdueTitle,
            false => App.Translations.MsgFinReceivablesSoonTitle,
            _ => App.Translations.MsgFinReceivablesTitle,
        };
        var title = ListTitle(format, list.Count, Currencies.SumPerCurrency(list, r => r.Currency, r => r.Remaining, baseCode));
        return list.Any(r => r.Currency != baseCode)
            ? string.Format(App.Translations.MsgFinReceivablesTodayTotal, title, Fin.Money(FinanceQuery.InBase(list), baseCode))
            : title;
    }

    public static string PayablesTitle(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var list = FinanceQuery.UnpaidReceived(db, ctx);
        var first = list.Count == 0 ? "" : Fin.BaseCode(db, Fin.Current(db, ctx));
        return ListTitle(App.Translations.MsgFinPayablesTitle, list.Count,
            Currencies.SumPerCurrency(list.Select(i => FinanceQuery.AmountsOf(db, i)), a => a.Currency, a => a.Remaining, first));
    }

    public static string Remaining(AppDatabase db, IncomingInvoice invoice)
    {
        var a = FinanceQuery.AmountsOf(db, invoice);
        return Fin.Money2(a.Remaining, a.Currency);
    }

    public static string Remaining(AppDatabase db, OutgoingInvoice invoice)
    {
        var a = FinanceQuery.AmountsOf(db, invoice);
        return Fin.Money2(a.Remaining, a.Currency);
    }

    public static bool? DueOf(string due) => (due ?? "").Trim().ToLowerInvariant() switch
    {
        "overdue" => true,
        "soon" => false,
        _ => (bool?)null,
    };

    public static List<OutgoingInvoice> OpenIssued(AppDatabase db, IBusinessContext<UserProfile> ctx, string due) =>
        FinanceQuery.Receivables(db, ctx, DueOf(due)).Select(r => r.Invoice).ToList();

    public static IQueryable<OutgoingInvoice> OpenIssued(IQueryable<OutgoingInvoice> set, AppDatabase db, IBusinessContext<UserProfile> ctx, string due)
    {
        var ids = OpenIssued(db, ctx, due).Select(i => i.Id).ToList();
        return ids.Count == 0 ? set.Where(i => false) : set.Where(i => ids.Contains(i.Id));
    }

    public static string DueText(AppDatabase db, OutgoingInvoice invoice) =>
        DueText(FinanceQuery.DueDayOf(invoice), FinanceQuery.IsOverdue(db, invoice));

    public static string DueText(AppDatabase db, IncomingInvoice invoice) =>
        DueText(invoice.DueDate, FinanceQuery.AmountsOf(db, invoice).Overdue);

    private static string DueText(DateTime due, bool overdue) =>
        overdue ? string.Format(App.Translations.MsgFinDueOverdue, Day(due)) : Day(due);

    public static Company CustomerOf(OutgoingInvoice invoice) => FinanceLedger.SaleOf(invoice)?.Customer?.Company;

    public static string CustomerName(OutgoingInvoice invoice) => CustomerOf(invoice)?.Name ?? "";

    public static string Day(DateTime date) => Fin.Real(date) ? Fin.Date(date) : "–";

    public static string PaymentAmount(InvoicePayment payment) =>
        payment == null ? "" : Currencies.Format(payment.Amount, payment.Currency?.Code
            ?? (payment.OutgoingInvoice != null ? payment.OutgoingInvoice.Currency?.Code : payment.IncomingInvoice?.Currency?.Code));

    public static string PaymentCancelled(InvoicePayment payment)
    {
        if (payment?.CancelledAt == null) return "";
        var by = payment.CancelledBy?.Name;
        var text = Fin.Date(payment.CancelledAt.Value) + (string.IsNullOrWhiteSpace(by) ? "" : ", " + by);
        return string.IsNullOrWhiteSpace(payment.CancelReason) ? text : $"{text}: {payment.CancelReason.Trim()}";
    }

    public static string EntrySource(FinanceEntry e) =>
        e == null ? "" : string.Format(App.Translations.MsgFinEntrySource, e.Kind?.Name, e.Source?.Name, Fin.MonthYear(e.Month), N(e.AmountBase), N(e.VatBase));

    public static string SourceText(string what, string name) => string.IsNullOrWhiteSpace(name) ? what : what + " " + name;

    public static string SaleText(Sale s) =>
        s == null ? "" : string.IsNullOrWhiteSpace(s.RunningNumber) ? s.Name : s.RunningNumber + " " + s.Name;
}
