namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

public static class FinanceResultUi
{
    public const string RevenueTotal = "revenue", CostsTotal = "costs", Result = "result", Mrr = "mrr", Budget = "budget", AgainstBudget = "against-budget",
        Expected = "expected", WithExpected = "result-expected", PartActual = "actual";

    public enum Column { Past, NowActual, NowTotal, Plan }

    public static FinanceResult.Model ModelOf(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "finance-result", () => FinanceResult.Of(db, FinanceQuery.CanSee(db, ctx) ? Fin.Current(db, ctx) : null));

    public static FinanceResult.BudgetModel BudgetOf(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.CanSee(db, ctx) ? FinanceResult.BudgetOf(db, Fin.Current(db, ctx)) : null;

    public static bool HasData(AppDatabase db, IBusinessContext<UserProfile> ctx) => FinanceQuery.CanSee(db, ctx) && Fin.Current(db, ctx) != null;

    public static string Label(FinanceResult.Model model, string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return "";
        switch (line)
        {
            case RevenueTotal: return App.Translations.MresRevenueTotal;
            case CostsTotal: return App.Translations.MresCostsTotal;
            case Result: return App.Translations.MresResult;
            case Mrr: return App.Translations.MresMrr;
            case Budget: return App.Translations.MresBudget;
            case AgainstBudget: return App.Translations.MresAgainstBudget;
            case Expected: return App.Translations.MresExpected;
            case WithExpected: return App.Translations.MresWithExpected;
            case FinanceResult.Wages: return App.Translations.MresWages;
            case FinanceResult.Probable: return App.Translations.MresProbable;
            case FinanceResult.Labour: return App.Translations.MsgFinPnlOwnWork;
        }
        if (line.StartsWith(FinanceResult.RevenuePrefix, StringComparison.Ordinal))
        {
            var code = line.Substring(FinanceResult.RevenuePrefix.Length);
            if (code == FinanceResult.NoKind) return App.Translations.MsgFinNotClassified;
            if (code == FinanceResult.CaseKind) return App.Translations.MsgFinBusinessCases;
            return ProcessKind.AllEntries.ToList().FirstOrDefault(k => k.Code == code)?.Name ?? code;
        }
        if (line.StartsWith(FinanceResult.CostPrefix, StringComparison.Ordinal))
            return model.CategoryNames.TryGetValue(line, out var name) && !string.IsNullOrWhiteSpace(name) ? name : App.Translations.MsgFinNotClassified;
        return "";
    }

    private const int NarrowColumns = 16;

    public static readonly string Stylesheet = FinanceUi.Stylesheet
        + ".mres th,.mres td{padding:3px 5px}.finwrap .mres td:first-child,.finwrap .mres th:first-child{min-width:120px}"
        + ".fin th.now,.fin td.now{background:var(--jv-color-primary-lightest)}.fin th small{display:block;font-weight:400}"
        + ".fin th.now,.fin th.now small,.fin td.now.f,.fin tr.sub td.now,.fin tr.info td.now{color:var(--jv-surface-primary-secondaryText)}"
        + ".fin tr.head td,.finwrap .fin tr.head td:first-child{color:var(--jv-component-datagrid-header-color);background:var(--jv-component-datagrid-header-background)}"
        + ".fin tr.head td{font-size:11px;font-weight:700;text-transform:uppercase;letter-spacing:.04em}"
        + ".fin tr.info td{color:var(--jv-surface-primary-secondaryText);font-style:italic}"

        + ".fin tr.cat td{font-weight:700}.fin tr.det td.l{padding-left:20px}"
        + "@media (max-width:640px){.mres{display:block;width:max-content;min-width:100%}.mres tbody{display:block}"
        + ".mres tr{display:flex;width:max-content;min-width:100%}.mres th,.mres td{flex:0 0 5.5rem;box-sizing:border-box;padding:3px 5px}"
        + ".finwrap .mres td:first-child,.finwrap .mres th:first-child{flex:0 0 6.5rem;min-width:0}"
        + string.Concat(Enumerable.Range(1, NarrowColumns).Select(i => $".mres .o{i}{{order:{i}}}")) + "}";

    private static string ColumnUrl(DateTime month, Column c, string line) => Fin.Relative(App.Urls.Pages.FinanceResultItems.GenerateModal(
        new FinanceResultItemsModel { Month = MonthParam(month), Line = line, Part = c == Column.NowActual ? PartActual : null }));

    public static bool IsActualOnly(string month, string part) => part == PartActual && SelectedMonth(month) == Fin.ThisMonth;

    private static List<(DateTime Month, Column Column)> Columns(FinanceResult.Model model)
    {
        var list = new List<(DateTime, Column)>();
        foreach (var m in model.Months)
        {
            if (m.Part == FinanceResult.Part.Past) list.Add((m.Month, Column.Past));
            else if (m.Part == FinanceResult.Part.Plan) list.Add((m.Month, Column.Plan));
            else { list.Add((m.Month, Column.NowActual)); list.Add((m.Month, Column.NowTotal)); }
        }
        return list;
    }

    private static string ColClass(DateTime month, Column c) => "col-" + MonthParam(month) + "-" + c;
    private static string LineClass(string line) => "ln-" + line.Replace(':', '-');

    private static string DetailClass(string line) => "dl-" + line.Replace(':', '-');

    private const int MaxDetail = 25;

    private static string PartyName(FinanceResult.Model model, string key)
    {
        if (!model.Parties.TryGetValue(key, out var party)) return App.Translations.MsgFinOther;
        var name = party.RowName ? FinanceForecast.RowName(party.Name) : party.Name;
        return string.IsNullOrWhiteSpace(name) ? App.Translations.MsgFinOther : name;
    }

    private static decimal ValueOf(FinanceResult.ResultMonth m, Column c, string line)
    {
        var withPlan = c != Column.NowActual;
        switch (line)
        {
            case RevenueTotal: return m.RevenueOf(withPlan);
            case CostsTotal: return m.CostsOf(withPlan);
            case Result: return m.ResultOf(withPlan);
            default: return m.Value(line, withPlan);
        }
    }

    public static string Html(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!HasData(db, ctx)) return "";
        var model = ModelOf(db, ctx);
        var tenant = Fin.Current(db, ctx);
        var currency = Fin.BaseCode(db, tenant);
        var columns = Columns(model);
        var sb = new StringBuilder("<div class=\"finwrap\"><table class=\"fin mres\"><tr><th class=\"l\">").Append(Fin.H(Fin.CurrencyText(currency))).Append("</th>");
        var expected = model.Months.Count == 0 ? new Dictionary<DateTime, List<(FinanceItem Item, decimal Amount)>>() : FinanceResult.Expected(db, tenant, model.Months[0].Month);
        foreach (var (m, c) in columns)
        {
            var sub = c == Column.Past ? (FinanceResult.IsOpen(db, tenant, m) ? App.Translations.MresIncomplete : App.Translations.MresActual) : c == Column.NowActual ? App.Translations.MresNowActual
                : c == Column.NowTotal ? App.Translations.MresNowTotal : App.Translations.MresPlan;
            sb.Append($"<th class=\"{Css(model, m, c)} {ColClass(m, c)}\"><a href=\"{Fin.H(ColumnUrl(m, c, Result))}\">{Fin.H(Fin.MonthHead(m))}</a><small>{Fin.H(sub)}</small></th>");
        }
        sb.Append("</tr>");
        void Head(string label)
        {
            sb.Append("<tr class=\"head\"><td class=\"l\">").Append(Fin.H(label)).Append("</td>");
            foreach (var (m, c) in columns) sb.Append($"<td class=\"{Css(model, m, c)}\"></td>");
            sb.Append("</tr>");
        }
        void Row(string line, string css, bool link = true)
        {
            sb.Append($"<tr class=\"{css} {LineClass(line)}\"><td class=\"l\">{Fin.H(Label(model, line))}</td>");
            foreach (var (m, c) in columns)
            {
                var v = ValueOf(model.Of(m), c, line);
                var text = v == 0m ? "–" : Fin.N0(v);
                var cls = Css(model, m, c) + (line == Result && v < 0m ? " neg" : "");
                sb.Append($"<td class=\"{cls} {ColClass(m, c)}\">");
                sb.Append(link && v != 0m ? $"<a href=\"{Fin.H(ColumnUrl(m, c, line))}\">{Fin.H(text)}</a>" : Fin.H(text)).Append("</td>");
            }
            sb.Append("</tr>");
        }

        void Compared(string line, string css, Func<DateTime, Column, decimal?> value)
        {
            sb.Append($"<tr class=\"{css} {LineClass(line)}\"><td class=\"l\">{Fin.H(Label(model, line))}</td>");
            foreach (var (m, c) in columns)
            {
                var v = value(m, c);
                sb.Append($"<td class=\"{Css(model, m, c)}{(v < 0m ? " neg" : "")} {ColClass(m, c)}\">");
                sb.Append(v == null ? "" : Fin.H(v == 0m ? "–" : Fin.N0(v.Value))).Append("</td>");
            }
            sb.Append("</tr>");
        }
        void DetailCells(string line, string label, string url, Func<FinanceResult.ResultMonth, Column, decimal> value)
        {
            sb.Append($"<tr class=\"sub det {DetailClass(line)}\"><td class=\"l\">{FinanceBreakdown.Link(label, url)}</td>");
            foreach (var (m, c) in columns)
            {
                var v = value(model.Of(m), c);
                sb.Append($"<td class=\"{Css(model, m, c)} {ColClass(m, c)}\">{Fin.H(v == 0m ? "–" : Fin.N0(v))}</td>");
            }
            sb.Append("</tr>");
        }

        void Detail(string line)
        {
            var parties = model.PartiesOf(line).Select(p => (Key: p, Size: model.Months.Sum(m => Math.Abs(m.DetailValue(line, p)))))
                .Where(p => p.Size != 0m).ToList();
            var shown = parties.Where(p => p.Key != FinanceResult.OtherParty).OrderByDescending(p => p.Size)
                .ThenBy(p => PartyName(model, p.Key), StringComparer.CurrentCulture).Take(MaxDetail).Select(p => p.Key).ToList();
            var rest = parties.Select(p => p.Key).Except(shown).ToList();
            void DetailRow(string label, string url, Func<FinanceResult.ResultMonth, Column, decimal> value) => DetailCells(line, label, url, value);
            foreach (var p in shown)
            {
                model.Parties.TryGetValue(p, out var party);
                var url = party?.Company is Guid cid
                    ? Fin.Relative(App.Urls.Pages.Company_detail.Generate(cid))
                    : party?.Item is Guid iid
                        ? Fin.Relative(App.Urls.Pages.Finance_Item_detail.Generate(iid))
                        : "";
                DetailRow(PartyName(model, p), url,
                    (m, c) => m.DetailValue(line, p, c != Column.NowActual));
            }
            if (rest.Count == 0) return;
            var named = rest.Count(p => p != FinanceResult.OtherParty);
            DetailRow(named == 0 ? App.Translations.MsgFinOther : string.Format(App.Translations.MresDetailRest, named), "",
                (m, c) => rest.Sum(p => m.DetailValue(line, p, c != Column.NowActual)));
        }

        var costDetail = Access.Can(ctx, db, Permission.CostsView);
        var revenueLines = model.Lines(FinanceResult.RevenuePrefix).OrderBy(l => l.EndsWith(":" + FinanceResult.NoKind) ? 1 : 0).ThenBy(l => Label(model, l), StringComparer.CurrentCulture).ToList();
        var costLines = model.Lines(FinanceResult.CostPrefix).OrderBy(l => l.EndsWith(":" + FinanceResult.NoCategory) ? 1 : 0).ThenBy(l => Label(model, l), StringComparer.CurrentCulture).ToList();
        Head(App.Translations.MresRevenueHead);
        foreach (var l in revenueLines) { Row(l, "cat"); Detail(l); }
        Row(RevenueTotal, "sum");

        Head(App.Translations.MresCostsHead);
        Row(FinanceResult.Wages, costDetail ? "cat" : "");
        if (costDetail) Detail(FinanceResult.Wages);
        foreach (var l in costLines)
        {
            Row(l, costDetail ? "cat" : "sub");
            if (costDetail) Detail(l);
        }
        Row(CostsTotal, "sum");
        Row(Result, "sum");

        if (expected.Count > 0)
        {
            decimal? Missing(DateTime m) => expected.TryGetValue(m, out var list) ? list.Sum(x => x.Amount) : (decimal?)null;
            Compared(Expected, "info", (m, c) => Missing(m));
            if (costDetail)
                foreach (var item in expected.Values.SelectMany(l => l).Select(x => x.Item).Distinct().OrderBy(i => i.Name, StringComparer.CurrentCulture))
                    DetailCells(Expected, item.Name ?? "", Fin.Relative(App.Urls.Pages.Finance_Item_detail.Generate(item.Id)),
                        (m, c) => expected.TryGetValue(m.Month, out var list) ? list.Where(x => x.Item == item).Sum(x => x.Amount) : 0m);
            Compared(WithExpected, "info", (m, c) => Missing(m) is decimal missing ? ValueOf(model.Of(m), c, Result) - missing : (decimal?)null);
        }

        var budget = BudgetOf(db, ctx);
        if (budget != null)
        {
            Compared(Budget, "sub", (m, c) => budget.ResultOf(m));
            Compared(AgainstBudget, "", (m, c) => budget.ResultOf(m) is decimal b ? ValueOf(model.Of(m), c, Result) - b : (decimal?)null);
        }
        sb.Append("</table></div>");
        return sb.ToString();
    }

    private static string Css(FinanceResult.Model model, DateTime m, Column c) =>
        (m == model.Now ? "now" : "") + (c == Column.NowTotal || c == Column.Plan ? " f" : "") + " o" + NarrowOrder(model, m, c);

    private static int NarrowOrder(FinanceResult.Model model, DateTime m, Column c)
    {
        if (c == Column.NowActual) return 1;
        if (c == Column.NowTotal) return 2;
        var months = (m.Year - model.Now.Year) * 12 + m.Month - model.Now.Month;
        var past = model.Months.Count(x => x.Part == FinanceResult.Part.Past);
        return Math.Min(NarrowColumns, months < 0 ? 2 - months : 2 + past + months);
    }

    private static DateTime FirstMonth => Fin.ThisMonth.AddMonths(-FinanceResult.PastMonths);
    private static DateTime LastMonth => Fin.ThisMonth.AddMonths(FinanceResult.AheadMonths);

    public static DateTime SelectedMonth(string month) =>
        !string.IsNullOrWhiteSpace(month) && DateTime.TryParseExact(month.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)
            && Fin.MonthOf(m) >= FirstMonth && Fin.MonthOf(m) <= LastMonth
            ? Fin.MonthOf(m) : Fin.ThisMonth;

    public static string MonthParam(DateTime month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static string ItemsTitle(AppDatabase db, IBusinessContext<UserProfile> ctx, string month, string line, string part)
    {
        var label = string.IsNullOrWhiteSpace(line) || !HasData(db, ctx) ? "" : Label(ModelOf(db, ctx), line);
        var which = SelectedMonth(month) != Fin.ThisMonth ? "" : " (" + (IsActualOnly(month, part) ? App.Translations.MresNowActual : App.Translations.MresNowTotal) + ")";
        return string.Format(App.Translations.MresItemsTitle, Fin.MonthYear(SelectedMonth(month))) + which + (label == "" ? "" : " - " + label);
    }

    public static IQueryable<FinanceEntry> Items(IQueryable<FinanceEntry> set, AppDatabase db, IBusinessContext<UserProfile> ctx, string month, string section, string line, string part) =>
        FinanceResult.Items(set, db, ctx, SelectedMonth(month), section, line, IsActualOnly(month, part));

    public static string PaymentState(bool paid, DateTime? due, bool plan) =>
        paid ? App.Translations.MresPaid : plan ? App.Translations.MsgOutAssumption : IsOverdue(paid, due) ? App.Translations.MresOverdue : App.Translations.MresDue;

    public static bool IsOverdue(bool paid, DateTime? due) => !paid && due.HasValue && due.Value.Date < Clock.Today;

    public static bool IsCurrentOrLater(string month) => SelectedMonth(month) >= Fin.ThisMonth;
    public static bool IsCurrentOrEarlier(string month) => SelectedMonth(month) <= Fin.ThisMonth;

    public static string UnclassifiedText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!HasData(db, ctx)) return "";
        var model = ModelOf(db, ctx);
        return model.Unclassified == 0 ? "" : string.Format(App.Translations.MresUnclassified, model.Unclassified, Fin.N0(model.UnclassifiedAmount), Fin.CurrencyText(Fin.BaseCode(db, Fin.Current(db, ctx))));
    }

    public static string MissingInvoicesText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!HasData(db, ctx)) return "";
        var model = ModelOf(db, ctx);
        var missing = model.Months.Where(m => m.Part == FinanceResult.Part.Past && m.Month >= Fin.Start && !model.WithSupplierInvoices.Contains(m.Month)).Select(m => Fin.MonthYear(m.Month)).ToList();
        return missing.Count == 0 ? "" : string.Format(missing.Count == 1 ? App.Translations.MresMissingInvoicesOne : App.Translations.MresMissingInvoices, string.Join(", ", missing));
    }

    public static Dictionary<DateTime, (int Count, decimal Amount)> BankWithoutDocument(AppDatabase db, Tenant tenant, DateTime from, DateTime to) =>
        FinanceBank.Undocumented(db, tenant, from, to).GroupBy(c => Fin.MonthOf(c.Date)).ToDictionary(g => g.Key, g => (g.Count(), g.Sum(c => c.Amount)));

    public static string BankWithoutDocumentText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!HasData(db, ctx)) return "";
        var actual = ModelOf(db, ctx).Months.Where(m => m.Part != FinanceResult.Part.Plan).Select(m => m.Month).ToList();
        if (actual.Count == 0) return "";
        var tenant = Fin.Current(db, ctx);
        var bank = FinanceQuery.Cached(db, "finance-result-bank", () => BankWithoutDocument(db, tenant, actual.Min(), actual.Max()));
        var count = bank.Values.Sum(v => v.Count);
        return count == 0 ? "" : string.Format(App.Translations.MresBankWithoutDocument, count, Fin.N0(bank.Values.Sum(v => v.Amount)), Fin.CurrencyText(Fin.BaseCode(db, tenant)));
    }

    public static string NoWagesText(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        !HasData(db, ctx) || ModelOf(db, ctx).HasWages ? "" : App.Translations.MresNoWages;

    public static string NoPlanText(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        !HasData(db, ctx) || ModelOf(db, ctx).ComputedAt != null ? "" : App.Translations.MresNoPlan;
}
