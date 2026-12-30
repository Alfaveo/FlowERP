namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public static class MonthlyResultAdvisor
{
    public const string Operation = "monthly-advisor";
    public static readonly TimeSpan AskLimit = AdvisorComment.AskLimit;

    private sealed class Comment
    {
        public bool Shown;
        public string Title = "";
        public string Summary = "";
        public string Detail = "";
        public string Why = "";
        public string CaseUrl = "";
        public string CaseLabel = "";
    }

    private const string SystemPrompt =
        "You are a concise controller commenting on a company's monthly financial result. "
        + "From the JSON facts (revenue, costs, wages total, result vs previous month, biggest cost category move, weakest case), "
        + "write 1 to 2 short plain sentences explaining what drove the month's result and what to check. "
        + "Answer as JSON {\"sentences\":[\"...\"]} in the language of 'language'. "
        + "Use only numbers that appear in the JSON; use no links, e-mail addresses or individual salaries.";

    public static bool Shown(AppDatabase db, IBusinessContext<UserProfile> ctx, string month) => Of(db, ctx, month).Shown;
    public static string Title(AppDatabase db, IBusinessContext<UserProfile> ctx, string month) => Of(db, ctx, month).Title;
    public static string Summary(AppDatabase db, IBusinessContext<UserProfile> ctx, string month) => Of(db, ctx, month).Summary;
    public static string Detail(AppDatabase db, IBusinessContext<UserProfile> ctx, string month) => Of(db, ctx, month).Detail;
    public static bool HasDetail(AppDatabase db, IBusinessContext<UserProfile> ctx, string month) => Of(db, ctx, month).Detail.Length > 0;
    public static string Why(AppDatabase db, IBusinessContext<UserProfile> ctx, string month) => Of(db, ctx, month).Why;
    public static string CaseUrl(AppDatabase db, IBusinessContext<UserProfile> ctx, string month) => Of(db, ctx, month).CaseUrl;
    public static string CaseLabel(AppDatabase db, IBusinessContext<UserProfile> ctx, string month) => Of(db, ctx, month).CaseLabel;

    private static Comment Of(AppDatabase db, IBusinessContext<UserProfile> ctx, string month) =>
        FinanceQuery.Cached(db, "monthly-advisor:" + (month ?? ""), () => Build(db, ctx, month));

    private static Comment Build(AppDatabase db, IBusinessContext<UserProfile> ctx, string month)
    {
        var c = new Comment();
        if (!FinanceResultUi.HasData(db, ctx) || !Advisors.IsOnHere(db, ctx, Advisors.Monthly))
            return c;
        var tenant = Fin.Current(db, ctx);
        if (tenant == null) return c;
        var model = FinanceResultUi.ModelOf(db, ctx);

        var chosen = string.IsNullOrWhiteSpace(month) ? Fin.ThisMonth.AddMonths(-1) : FinanceResultUi.SelectedMonth(month);
        var cur = model.Of(chosen);
        if (cur == null || (cur.Part == FinanceResult.Part.Past && cur.RevenueOf(false) == 0m && cur.CostsOf(false) == 0m && cur.WagesOf(false) == 0m))
        {
            chosen = Fin.ThisMonth;
            cur = model.Of(chosen);
        }
        var prev = model.Of(chosen.AddMonths(-1));
        if (cur == null || prev == null) return c;
        var withPlan = cur.Part != FinanceResult.Part.Past;
        var prevWithPlan = prev.Part != FinanceResult.Part.Past;
        var rev = cur.RevenueOf(withPlan);
        var costs = cur.CostsOf(withPlan);
        var wages = cur.WagesOf(withPlan);
        var res = cur.ResultOf(withPlan);
        var prevRev = prev.RevenueOf(prevWithPlan);
        var prevCosts = prev.CostsOf(prevWithPlan);
        var prevWages = prev.WagesOf(prevWithPlan);
        var prevRes = prev.ResultOf(prevWithPlan);
        if (rev == 0m && costs == 0m && wages == 0m && prevRev == 0m && prevCosts == 0m) return c;

        var currency = Fin.BaseCode(db, tenant);
        var unit = Fin.CurrencyText(currency);
        var deltaRes = res - prevRes;
        var deltaRev = rev - prevRev;
        var deltaAllCosts = (costs + wages) - (prevCosts + prevWages);
        c.Shown = true;
        c.Title = string.Format(App.Translations.MresAdvisorTitle, Fin.MonthYear(chosen));
        c.Summary = string.Format(App.Translations.MresAdvisorSummary,
            Fin.N0(res), unit, Signed(deltaRes), Fin.MonthYear(prev.Month),
            Signed(deltaRev), Signed(deltaAllCosts));

        MarginLine weakCase = null;
        if (Access.Can(ctx, db, Permission.CostsView) && cur.Part != FinanceResult.Part.Plan)
        {
            var margin = FinanceMargin.Of(db, tenant, MarginBy.Case, chosen, chosen);
            weakCase = margin.Lines
                .Where(l => l.Id.HasValue && l.Direct > 0m && l.Revenue > 0m && (l.Percent ?? 100m) < 25m)
                .OrderBy(l => l.Margin)
                .FirstOrDefault();
        }

        var parts = new List<string>();
        if (weakCase != null)
        {
            parts.Add(string.Format(App.Translations.MresAdvisorWeakCase, weakCase.Label,
                Fin.N0(weakCase.Margin), unit, (weakCase.Percent ?? 0m).ToString("0.#", CultureInfo.InvariantCulture)));
            c.CaseUrl = weakCase.Url ?? "";
            c.CaseLabel = weakCase.Label;
        }
        c.Detail = string.Join(" ", parts);

        using var aiScope = AiGateway.Scope(db, tenant);
        if (AdvisorComment.MayAsk())
        {
            var facts = new Dictionary<string, object>
            {
                ["language"] = Languages.Code(tenant.DefaultLanguage, "cs"),
                ["month"] = Fin.MonthYear(chosen),
                ["previousMonth"] = Fin.MonthYear(prev.Month),
                ["currency"] = unit,
                ["result"] = Fin.N0(res),
                ["resultDelta"] = Signed(deltaRes),
                ["revenue"] = Fin.N0(rev),
                ["revenueDelta"] = Signed(deltaRev),
                ["costsAndWagesDelta"] = Signed(deltaAllCosts),
                ["detail"] = c.Detail,
            };
            c.Why = AdvisorComment.CachedWhy(tenant, Operation, chosen.ToString("yyyy-MM", CultureInfo.InvariantCulture), SystemPrompt, facts);
        }
        return c;
    }

    private static string Signed(decimal v) => (v > 0m ? "+" : "") + Fin.N0(v);
}
