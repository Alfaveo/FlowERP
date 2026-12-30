namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class ActivityTriage
{

    public static DateTime Tomorrow() => Clock.Today.AddDays(1);

    public static DateTime NextMonday()
    {
        var today = Clock.Today;
        var days = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        return today.AddDays(days == 0 ? 7 : days);
    }

    public static bool IsSnoozeDay(DateTime? day) => day != null && day.Value.Date > Clock.Today;

    public static string TomorrowLabel() => string.Format(App.Translations.TodaySnoozeTomorrow, Day(Tomorrow()));

    public static string NextMondayLabel() => string.Format(App.Translations.TodaySnoozeMonday, Day(NextMonday()));

    private static string Day(DateTime d) => TodayFormat.Day(d).Replace(' ', ' ');

    private static List<Activity> Rows(IEnumerable<Activity> selection) =>
        selection == null ? new List<Activity>() : selection.Where(a => a != null).GroupBy(a => a.Id).Select(g => g.First()).ToList();

    public static string Snooze(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<Activity> selection, DateTime? until)
    {
        if (!IsSnoozeDay(until))
            throw new BusinessException(App.Translations.MsgActivitySnoozeDay);
        var day = until.Value.Date;
        var user = TenantContext.UserOf(ctx);
        if (user == null)
            throw new BusinessException(App.Translations.MsgActivityNoneSelected);

        var judged = Required(db, ctx, selection, true);
        var rows = judged.Rows;
        var done = 0;
        foreach (var activity in rows)
        {
            try
            {
                using (TenantContext.WorkingIn(db, Scope.TenantOf(db, activity)))
                {
                    if (activity.Owner == null)
                        activity.Owner = user;
                    activity.SnoozedUntil = day;
                    db.SaveChanges();
                }
            }
            catch (Exception e) { throw Stopped(done, rows.Count, activity, e); }
            done++;
        }
        App.Log.Info($"[Activities] {rows.Count} task(s) snoozed until {day:yyyy-MM-dd}, {judged.Skipped} skipped.");
        return judged.Message();
    }

    public sealed class Judgment
    {
        public int Selected;
        public List<Activity> Rows = new List<Activity>();
        public int Closed;
        public int NotApplicable;
        public Activity Refuses;

        public Refused Why;
        public int Skipped => Closed + NotApplicable;

        public void Refuse(Activity activity, Refused why)
        {
            if (Refuses != null)
                return;
            Refuses = activity;
            Why = why;
        }

        public string Said() => Skipped == 0 ? "" : string.Format(App.Translations.MsgActivityBatchSkipped, Skipped, Selected, Closed, NotApplicable);

        public string Message() => Skipped == 0 ? null : Said();

        public string RefusedText(AppDatabase db)
        {
            if (Refuses == null)
                return "";
            if (Why == Refused.Unseen)
                return App.Translations.MsgActivityBatchRefusedUnseen;
            var why = Why == Refused.ReadOnly ? App.Translations.MsgActivityRefusedReadOnly
                : Why == Refused.Take ? App.Translations.MsgActivityRefusedTake
                : App.Translations.MsgActivityRefusedKind;
            var company = ActivityInbox.TenantLabel(db, Refuses);
            return string.Format(App.Translations.MsgActivityBatchRefused, ActivityInbox.InboxTitle(Refuses), string.IsNullOrWhiteSpace(company) ? "" : " (" + company + ")", why);
        }
    }

    public enum Refused { None, Unseen, ReadOnly, Kind, Take }

    public static Judgment Judge(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<Activity> selection, bool snooze)
    {
        var judged = new Judgment();
        var rows = Rows(selection);
        judged.Selected = rows.Count;
        if (rows.Count == 0)
            return judged;
        TenantContext.Bind(db, ctx);
        foreach (var activity in rows)
        {
            using (TenantContext.WorkingIn(db, Scope.TenantOf(db, activity)))
            {

                var refused = !Scope.CanView(db, ctx, activity) ? Refused.Unseen
                    : !Scope.MayWriteIn(db, ctx, activity) ? Refused.ReadOnly
                    : !ActivityKinds.MayHandle(db, ctx, activity) ? Refused.Kind
                    : Refused.None;
                if (refused != Refused.None)
                {
                    judged.Refuse(activity, refused);
                    continue;
                }

                if (activity.Status != ActivityState.NEW) { judged.Closed++; continue; }

                if (snooze && !ActivityKinds.MayTake(db, ctx, activity))
                {
                    judged.Refuse(activity, Refused.Take);
                    continue;
                }

                if (!ActivityInbox.MayDismiss(db, ctx, activity)) { judged.NotApplicable++; continue; }
                judged.Rows.Add(activity);
            }
        }
        return judged;
    }

    public static bool MayRun(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<Activity> selection, bool snooze)
    {
        try
        {
            var judged = Judge(db, ctx, selection, snooze);
            return judged.Refuses == null && judged.Rows.Count > 0;
        }
        catch (Exception) { return false; }
    }

    public static string SkipText(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<Activity> selection, bool snooze)
    {
        try
        {
            var judged = Judge(db, ctx, selection, snooze);
            return judged.Refuses == null ? judged.Said() : "";
        }
        catch (Exception) { return ""; }
    }

    public static string RefuseText(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<Activity> selection, bool snooze)
    {
        try
        {
            return Judge(db, ctx, selection, snooze).RefusedText(db);
        }
        catch (Exception) { return ""; }
    }

    private static Judgment Required(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<Activity> selection, bool snooze)
    {
        var judged = Judge(db, ctx, selection, snooze);
        if (judged.Selected == 0)
            throw new BusinessException(App.Translations.MsgActivityNoneSelected);
        if (judged.Refuses != null)
            throw new BusinessException(judged.RefusedText(db));
        if (judged.Rows.Count == 0)
            throw new BusinessException(App.Translations.MsgActivityNoneApplies + " " + judged.Said());
        return judged;
    }

    public static string WhyNotReason(DismissReason reason, string text)
    {
        var none = reason == null || reason.Code == DismissReason.NONE.Code;
        var other = !none && reason.Code == DismissReason.OTHER.Code;
        if ((none || other) && string.IsNullOrWhiteSpace(text))
            return App.Translations.MsgActivityDismissReasonText;
        return null;
    }

    public static bool ReasonGiven(DismissReason reason, string text) => WhyNotReason(reason, text) == null;

    public static IEnumerable<DismissReason> Reasons() => DismissReason.AllEntries.Where(e => e.Code != DismissReason.NONE.Code);

    public static void Dismiss(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, DismissReason reason, string text)
    {
        var why = WhyNotReason(reason, text);
        if (why != null)
            throw new BusinessException(why);

        TenantContext.WorkIn(db, ctx, Scope.TenantOf(db, activity));
        Close(db, ctx, activity, reason, text);
    }

    public static string DismissMany(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<Activity> selection, DismissReason reason, string text)
    {
        var why = WhyNotReason(reason, text);
        if (why != null)
            throw new BusinessException(why);

        var judged = Required(db, ctx, selection, false);
        var rows = judged.Rows;
        var done = 0;
        foreach (var activity in rows)
        {
            try
            {
                using (TenantContext.WorkingIn(db, Scope.TenantOf(db, activity)))
                {
                    Close(db, ctx, activity, reason, text);
                    db.SaveChanges();
                }
            }
            catch (Exception e) { throw Stopped(done, rows.Count, activity, e); }
            done++;
        }
        App.Log.Info($"[Activities] {rows.Count} task(s) dismissed ({ReasonOf(reason).Code}), {judged.Skipped} skipped.");
        return judged.Message();
    }

    private static BusinessException Stopped(int done, int count, Activity at, Exception e)
    {
        App.Log.Error($"[Activities] a batch stopped at '{at?.Name}' after {done} of {count} task(s)", e);
        var why = e is BusinessException ? e.Message : App.Translations.MsgActivityBatchError;
        return new BusinessException(string.Format(App.Translations.MsgActivityBatchStopped, done, count, at?.Name ?? "", why));
    }

    private static DismissReason ReasonOf(DismissReason reason) =>
        reason == null || reason.Code == DismissReason.NONE.Code ? DismissReason.OTHER : reason;

    private static void Close(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, DismissReason reason, string text)
    {
        var entry = ReasonOf(reason);
        activity.DismissReason = entry;
        var closing = string.IsNullOrWhiteSpace(text) ? entry.Name : text;

        if (AiSuggestions.Is(activity))
            AiSuggestions.Dismissed(db, ctx, activity, closing);
        ActivityEngine.Close(db, activity, ActivityOutcome.DISMISSED, closing);
    }
}
