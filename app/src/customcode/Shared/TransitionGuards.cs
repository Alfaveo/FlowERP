namespace FlowERP;

using System;
using System.Linq;

public static class TransitionGuards
{

    public static bool May(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, ActivityState from, ActivityState to) =>
        from != ActivityState.NEW || (ActivityInbox.MayClose(db, ctx, activity) && ActivityInbox.MayLeave(db, ctx, activity, to));

    public static bool Keeps(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity,
        Func<AppDatabase, IBusinessContext<UserProfile>, Activity, ActivityState, ActivityState, bool> rule)
    {
        if (activity == null || activity.Id == Guid.Empty)
            return true;
        var id = activity.Id;
        var to = activity.Status ?? ActivityState.NEW;
        if (db.ActivitySet.Any(a => a.Id == id && a.Status == to))
            return true;
        foreach (var from in new[] { ActivityState.NEW, ActivityState.CLOSE, ActivityState.CANCELLED })
        {
            var candidate = from;
            if (db.ActivitySet.Any(a => a.Id == id && a.Status == candidate))
                return rule(db, ctx, activity, candidate, to);
        }

        if (!db.ActivitySet.Any(a => a.Id == id))
            return true;
        if (db.ActivitySet.Any(a => a.Id == id && a.Status == null))
            return rule(db, ctx, activity, ActivityState.NEW, to);
        return false;
    }
}
