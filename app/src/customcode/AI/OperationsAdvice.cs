namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public sealed class OperationsPeriod
{
    public readonly int Days;
    public readonly DateTime Start, Previous, Until;
    public OperationsPeriod(long days)
    {
        Days = days == 90 ? 90 : 30;
        Until = Clock.Today;
        Start = Until.AddDays(-Days);
        Previous = Start.AddDays(-Days);
    }

    public string Range => string.Format(App.Translations.OvRange, DeliveryCoverage.Day(Start), DeliveryCoverage.Day(Until.AddDays(-1)),
        DeliveryCoverage.Day(Previous), DeliveryCoverage.Day(Start.AddDays(-1)));
    public string Period(DateTime created) => created >= Start ? App.Translations.SovCurrent : App.Translations.SovPrevious;
    public List<string> Labels => Enumerable.Range(0, 6).Select(i => $"{1 + i * Days / 6}–{(i + 1) * Days / 6}").ToList();
    public List<decimal> Series(IEnumerable<DateTime> dates, bool prior)
    {
        var start = prior ? Previous : Start;
        var end = start.AddDays(Days);
        var counts = new decimal[6];
        foreach (var date in dates.Where(d => d >= start && d < end))
            counts[(date.Date - start).Days * 6 / Days]++;
        return counts.ToList();
    }
}

public sealed class OperationsAdvice
{
    private readonly string advisor;
    private readonly int days;
    private readonly Dictionary<string, object> facts;
    internal OperationsAdvice(string advisor, int days, Dictionary<string, object> facts)
    {
        this.advisor = advisor;
        this.days = days;
        this.facts = facts;
    }

    public bool CanExplain(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (facts == null || !Advisors.IsOnHere(db, ctx, advisor)) return false;
        using var scope = AiGateway.Scope(db, ctx);
        return AdvisorComment.MayAsk();
    }

    public string Explain(AppDatabase db, IBusinessContext<UserProfile> ctx, string view)
    {
        if (view != "advice" || !CanExplain(db, ctx)) return "";
        var tenant = TenantContext.Current(db, ctx);
        using var scope = AiGateway.Scope(db, tenant);
        var input = new Dictionary<string, object>(facts) {
            ["language"] = Languages.Code(tenant.DefaultLanguage, "cs"), ["daysPerPeriod"] = days
        };
        const string prompt = "Suggest one concrete operational check in the requested language from these aggregates only. "
            + "Created counts are arrivals, never completions. A change in purchase spend is not proof of a price change. "
            + "Do not infer causes, capacity or forecasts. No numbers, links, addresses or names. Return JSON {\"sentences\":[\"...\"]}.";
        var text = AdvisorComment.CachedWhy(tenant, advisor.Substring("ADVISOR:".Length).ToLowerInvariant() + "-overview",
            days.ToString(), prompt, input);
        return string.IsNullOrWhiteSpace(text) || text.Any(char.IsDigit) ? App.Translations.SovNoAi : text;
    }
}
