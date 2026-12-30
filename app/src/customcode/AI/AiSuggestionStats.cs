namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public static class AiSuggestionStats
{
    public const int Days = 30;
    public const int MinDecided = 5;
    public const int LowPercent = 40;
    public const int PromoteStreak = 10;
    public const int WeeklyDays = 7;

    public sealed class Kind
    {
        public string Action = "", Name = "", Reasons = "";
        public int Accepted, Rejected, Open;

        public Guid Sample;
        public int Decided => Accepted + Rejected;

        public int? Percent => Decided == 0 ? null : (int)Math.Round(100m * Accepted / Decided);
        public bool Low => Decided >= MinDecided && Percent < LowPercent;
    }

    private static string ActionOf(string key)
    {
        var i = (key ?? "").IndexOf('|');
        return i > 0 ? key.Substring(0, i) : "";
    }

    public static string NameOf(string action) => action switch
    {
        CostsAdvisor.Duplicate => App.Translations.AiKindCostDuplicate,
        CostsAdvisor.PriceUp => App.Translations.AiKindSupplierPriceUp,
        BusinessAdvisor.DataUnclassified => App.Translations.AiKindDataUnclassified,
        BusinessAdvisor.DataFaktAppStale => App.Translations.AiKindFaktAppStale,
        BusinessAdvisor.OfferStale => App.Translations.AiKindOfferStale,
        BusinessAdvisor.MarginLow => App.Translations.AiKindMarginLow,
        BusinessAdvisor.MrrDrop => App.Translations.AiKindMrrDrop,
        BusinessAdvisor.ConcentrationHigh => App.Translations.AiKindConcentration,
        _ => AiAction.AllEntries.ToList().FirstOrDefault(x => x.Code == action)?.Name ?? action,
    };

    public static List<Kind> Of(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "ai-suggestion-stats", () =>
        {
            var tenant = TenantContext.Current(db, ctx);
            if (tenant == null || !TrustLevels.CanChange(db, ctx)) return new List<Kind>();
            var tid = tenant.Id;
            var since = Clock.Today.AddDays(-Days);
            var tasks = Scope.OfTenant(db, tenant, db.ActivitySet)
                .Where(a => a.Tenant != null && a.Tenant.Id == tid && a.AiSuggestion != null && a.DateCreated >= since).ToList();
            return tasks.GroupBy(a => ActionOf(a.AiSuggestion)).Where(g => AiSuggestions.Known(g.Key)).Select(g =>
            {
                var rejected = g.Where(a => a.Outcome?.Code == ActivityOutcome.DISMISSED.Code).ToList();
                return new Kind
                {
                    Action = g.Key,
                    Name = NameOf(g.Key),
                    Accepted = g.Count(a => a.Outcome?.Code == ActivityOutcome.DONE.Code),
                    Rejected = rejected.Count,
                    Open = g.Count(a => a.Status?.Code == ActivityState.NEW.Code),
                    Reasons = string.Join(", ", rejected.GroupBy(a => a.DismissReason?.Name ?? DismissReason.OTHER.Name)
                        .OrderByDescending(r => r.Count()).ThenBy(r => r.Key).Select(r => $"{r.Key} {r.Count()}×")),
                    Sample = g.OrderByDescending(a => a.DateCreated).First().Id,
                };
            }).OrderByDescending(k => k.Accepted + k.Rejected + k.Open).ThenBy(k => k.Name).ToList();
        });

    public static IQueryable<Activity> Rows(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var ids = Of(db, ctx).Select(k => k.Sample).ToList();
        return db.ActivitySet.Where(a => ids.Contains(a.Id));
    }

    public static Kind KindOf(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity row) =>
        Of(db, ctx).FirstOrDefault(k => k.Action == ActionOf(row?.AiSuggestion)) ?? new Kind();

    public static string PercentText(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity row) =>
        KindOf(db, ctx, row).Percent is int p ? p + " %" : "";

    public static string LowText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var low = Of(db, ctx).Where(k => k.Low).ToList();
        return low.Count == 0 ? "" : string.Format(App.Translations.MsgAiStatsLow, string.Join(", ", low.Select(k => $"{k.Name} ({k.Percent} %)")), LowPercent, MinDecided);
    }

    public static bool HasLow(AppDatabase db, IBusinessContext<UserProfile> ctx) => Of(db, ctx).Any(k => k.Low);

    public static string PromoteText(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "ai-suggestion-promote", () =>
        {
            var tenant = TenantContext.Current(db, ctx);
            if (tenant == null || !TrustLevels.CanChange(db, ctx)) return "";
            var tid = tenant.Id;
            var ready = new List<string>();
            foreach (var action in new[] { TrustLevels.CostClassification, TrustLevels.PurposeAssignment })
            {
                if (TrustLevels.Effective(db, tenant, action) != TrustLevels.Suggest) continue;
                var head = action + "|";
                var recent = Scope.OfTenant(db, tenant, db.ActivitySet)
                    .Where(a => a.Tenant != null && a.Tenant.Id == tid && a.AiSuggestion != null && a.AiSuggestion.StartsWith(head)
                        && (a.Outcome == ActivityOutcome.DONE || a.Outcome == ActivityOutcome.DISMISSED))
                    .OrderByDescending(a => a.DateModified)
                    .Take(PromoteStreak)
                    .ToList();
                if (recent.Count >= PromoteStreak && recent.All(a => a.Outcome?.Code == ActivityOutcome.DONE.Code))
                    ready.Add(NameOf(action));
            }
            return ready.Count == 0 ? "" : string.Format(App.Translations.MsgAiStatsPromote, string.Join(", ", ready), PromoteStreak);
        });

    public static bool HasPromote(AppDatabase db, IBusinessContext<UserProfile> ctx) => PromoteText(db, ctx).Length > 0;

    public static string WeeklyText(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "ai-weekly-summary", () =>
        {
            var tenant = TenantContext.Current(db, ctx);
            if (tenant == null || (!TrustLevels.CanChange(db, ctx) && !Access.Can(ctx, db, Permission.ReportsView))) return "";
            var tid = tenant.Id;
            var since = Clock.Today.AddDays(-WeeklyDays);
            var tasks = Scope.OfTenant(db, tenant, db.ActivitySet)
                .Where(a => a.Tenant != null && a.Tenant.Id == tid && a.AiSuggestion != null && a.DateCreated >= since)
                .ToList();
            var done = tasks.Count(a => a.Outcome?.Code == ActivityOutcome.DONE.Code);
            var dismissed = tasks.Count(a => a.Outcome?.Code == ActivityOutcome.DISMISSED.Code);
            var open = tasks.Count(a => a.Status?.Code == ActivityState.NEW.Code);
            var auto = JournalAccess.Of(db, ctx, db.JournalEntrySet)
                .Count(e => e.At >= since && e.Action != Journal.State && (e.Origin == Origin.AI || e.Origin == Origin.RULE));
            if (tasks.Count == 0 && auto == 0) return "";
            return string.Format(App.Translations.MsgAiWeeklySummary, tasks.Count, done, dismissed, open, auto);
        });

    public static bool HasWeekly(AppDatabase db, IBusinessContext<UserProfile> ctx) => WeeklyText(db, ctx).Length > 0;
}
