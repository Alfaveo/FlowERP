namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinanceChanges
{

    public const string Group = "CHANGED";

    public static bool IsChanged(string group) => (group ?? "").Trim().ToUpperInvariant() == Group;

    public static (DateTime At, decimal End)? Stamp(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var view = FinanceQuery.SavedView(db, ctx);
        if (view == null || view.SeenAt == null) return null;
        return (view.SeenAt.Value, view.SeenEnd ?? 0m);
    }

    public static List<Guid> ChangedIds(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "outlook:changed:" + Fin.Current(db, ctx)?.Id, () =>
        {
            var stamp = Stamp(db, ctx);
            var p = FinanceOutlook.PositionOf(db, ctx);
            var tenant = Fin.Current(db, ctx);
            if (stamp == null || p == null || tenant == null) return new List<Guid>();
            var from = Fin.ThisMonth;
            var to = Fin.EndOf(Fin.ThisMonth.AddMonths(4));
            var ids = p.Expected.Between(from, to).Where(f => f.Entry.HasValue && f.CashGroup != FinanceOutlook.Subscriptions).Select(f => f.Entry.Value).Distinct().ToList();
            var at = stamp.Value.At;
            var changed = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
                .Where(e => ids.Contains(e.Id) && (e.DateCreated > at || (e.DateModified != null && e.DateModified > at) || (e.ManualAt != null && e.ManualAt > at)))
                .Select(e => e.Id).ToList();

            var realistic = FinanceQuery.Realistic(db, tenant);
            if (realistic != null)
            {
                var scenarioId = realistic.Id;
                var revenue = FinanceEntryKind.REVENUE;
                changed.AddRange(Scope.OfTenant(db, tenant, db.FinanceEntrySet)
                    .Where(e => e.Scenario != null && e.Scenario.Id == scenarioId && e.Uncertain && e.Kind == revenue && e.ManualAt != null && e.ManualAt > at)
                    .Where(FinanceManual.InMonths(from, to))
                    .Select(e => e.Id).ToList());
            }
            return changed.Distinct().ToList();
        });

    private static decimal? EndChange(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var stamp = Stamp(db, ctx);
        var a = FinanceOutlook.AnswerOf(db, ctx);

        if (stamp == null || a == null || !Clock.IsThisMonth(stamp.Value.At)) return null;
        var d = Math.Round(a.End) - Math.Round(stamp.Value.End);
        return d == 0m ? (decimal?)null : d;
    }

    public static bool Shows(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) =>
        Stamp(db, ctx) != null && (EndChange(db, ctx) != null || ChangedIds(db, ctx).Count > 0);

    public static bool Offers(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) =>
        FinanceOutlook.AnswerOf(db, ctx) != null && Stamp(db, ctx) == null;

    public static string Text(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var stamp = Stamp(db, ctx);
        var a = FinanceOutlook.AnswerOf(db, ctx);
        if (stamp == null || a == null) return "";
        var parts = new List<string>();
        if (EndChange(db, ctx) is decimal d)
            parts.Add(string.Format(App.Translations.MsgOutChangedEnd, FinanceOutlook.MonthOf(a.Month), (d > 0m ? "+" : "") + FinanceOutlook.MoneyText(db, ctx, d),
                FinanceOutlook.MoneyText(db, ctx, stamp.Value.End), FinanceOutlook.MoneyText(db, ctx, a.End)));
        var count = ChangedIds(db, ctx).Count;
        if (count > 0) parts.Add(string.Format(App.Translations.MsgOutChangedItems, count));
        return string.Format(App.Translations.MsgOutChangedSince, When(stamp.Value.At), string.Join("; ", parts));
    }

    public static IQueryable<FinanceEntry> Rows(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = Fin.Current(db, ctx);
        if (tenant == null || !FinanceQuery.CanSee(db, ctx)) return db.FinanceEntrySet.Where(e => false);
        var ids = ChangedIds(db, ctx);
        return Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => ids.Contains(e.Id));
    }

    public static string Title(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var stamp = Stamp(db, ctx);
        return stamp.HasValue ? string.Format(App.Translations.MsgOutChangedTitle, When(stamp.Value.At)) : App.Translations.MsgOutChangedTitleNone;
    }

    private static string When(DateTime at) => Fin.Date(at) + " " + at.ToString("H:mm", System.Globalization.CultureInfo.InvariantCulture);

    public static RedirectResult Seen(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        Access.Require(ctx, db, Permission.ReportsView);
        var view = FinanceQuery.ViewToSave(db, ctx);
        view.SeenAt = DateTime.Now;
        view.SeenEnd = FinanceOutlook.AnswerOf(db, ctx)?.End;
        db.SaveChanges();
        return new RedirectResult(FinanceOutlook.OutlookUrl, RedirectResult.Target.SameTab);
    }
}
