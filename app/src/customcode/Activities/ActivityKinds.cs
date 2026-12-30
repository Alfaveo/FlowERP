namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

public static class ActivityKinds
{

    public static readonly IReadOnlyDictionary<string, Permission> PermissionByTrigger = new Dictionary<string, Permission>(StringComparer.Ordinal)
    {
        [ActivityEngine.CostClassify] = Permission.CostsView,
        [ActivityEngine.OrderProcessed] = Permission.InvoiceIssue,
        [ActivityEngine.InvoiceIssued] = Permission.InvoiceIssue,
        [ActivityEngine.InvoiceOverdue] = Permission.InvoiceIssue,
        [ActivityEngine.OrderNotInvoiced] = Permission.InvoiceIssue,
        [ActivityEngine.FaktAppCheck] = Permission.InvoiceIssue,
        [ActivityEngine.InvoicingWaits] = Permission.InvoiceIssue,
        [ActivityEngine.PayConfirm] = Permission.InvoiceIssue,
        [ActivityEngine.OfferNew] = Permission.OfferSend,
        [ActivityEngine.OfferExpired] = Permission.OfferSend,
        [ActivityEngine.CashLow] = Permission.ReportsView,
        [ActivityEngine.BudgetOver] = Permission.ReportsView,
        [ActivityEngine.FinanceMonthly] = Permission.ReportsView,

        [FinanceWatchers.DataMissing] = Permission.ReportsView,
        [FinanceWatchers.OutlookLow] = Permission.ReportsView,
        [FinanceWatchers.WagesHigh] = Permission.ReportsView,
        [FinanceWatchers.DraftCheck] = Permission.InvoiceIssue,
        [FinanceWatchers.BillingConflict] = Permission.InvoiceIssue,
        [FinanceWatchers.CloseMonth] = Permission.TenantManage,

        [NightWork.Failed] = Permission.TenantManage,

        [AiSuggestions.Kind] = Permission.CostsView,

        [AiSuggestions.InvoiceKind] = Permission.InvoiceDraftEdit,

        [AiSuggestions.FinanceKind] = Permission.ReportsView,
    };

    public static Permission? PermissionOf(DefaultActivity template)
    {
        var trigger = template?.TriggerEvent;
        return !string.IsNullOrEmpty(trigger) && PermissionByTrigger.TryGetValue(trigger, out var p) ? p : (Permission?)null;
    }

    public static string JournalReadPermission(Activity task) => PermissionOf(task?.Template)?.ToString() ?? Journal.EveryMember;

    public static bool MayHandle(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        try
        {
            return activity != null && MayHandleAs(db, ctx, activity, activity.Owner?.Id);
        }
        catch (Exception) { return false; }
    }

    private static readonly List<string> ReportsKinds =
        PermissionByTrigger.Where(kv => kv.Value == Permission.ReportsView).Select(kv => kv.Key).ToList();

    public static IQueryable<Activity> Listed(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Activity> set) =>
        ListedIn(db, ctx, set, null);

    public static IQueryable<Activity> ListedFor(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, IQueryable<Activity> set) =>
        ListedIn(db, ctx, set, activity == null ? null : Scope.TenantOf(db, activity));

    private static IQueryable<Activity> ListedIn(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Activity> set, Tenant tenant)
    {
        var user = TenantContext.UserOf(ctx);
        if (user == null)
            return set.Where(a => false);
        tenant ??= TenantContext.Current(db, ctx);
        if (tenant != null && Access.CanIn(ctx, db, Permission.ReportsView, tenant))
            return set;
        var hidden = ReportsKinds.ToList();
        var me = user.Id;
        return set.Where(a => a.Template == null || !hidden.Contains(a.Template.TriggerEvent) || (a.Owner != null && a.Owner.Id == me));
    }

    public static bool MaySee(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        try
        {
            if (activity == null || PermissionOf(activity.Template) != Permission.ReportsView)
                return true;
            return MayHandle(db, ctx, activity);
        }
        catch (Exception) { return false; }
    }

    public static bool MayCreate(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        try
        {
            if (activity == null || MayHandleAs(db, ctx, activity, null))
                return true;
            App.Log.Warning($"[Activities] a new task '{activity.Name}' of a kind whose permission the person does not hold in its company: refused.");
            return false;
        }
        catch (Exception e)
        {
            App.Log.Warning($"[Activities] MayCreate failed, the new task is refused: {e.Message}");
            return false;
        }
    }

    private static bool MayHandleAs(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, Guid? ownerId)
    {
        var permission = PermissionOf(activity.Template);
        if (permission == null)
            return true;
        var user = TenantContext.UserOf(ctx);
        if (user == null)
            return false;
        if (ownerId != null && ownerId.Value == user.Id)
            return true;
        return Access.CanIn(ctx, db, permission.Value, Scope.TenantOf(db, activity));
    }

    public static bool KeepsHandler(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        try
        {
            if (activity == null || activity.Id == Guid.Empty)
                return true;
            var id = activity.Id;
            var stored = db.ActivitySet.Where(a => a.Id == id)
                .Select(a => new { OwnerId = a.Owner == null ? (Guid?)null : a.Owner.Id, a.Team })
                .Take(1).ToList().FirstOrDefault();
            if (stored == null)
                return true;
            var ownerId = activity.Owner?.Id;
            var visibility = activity.Visibility;
            var changesVisibility = visibility == null
                ? db.ActivitySet.Any(a => a.Id == id && a.Visibility != null)
                : !db.ActivitySet.Any(a => a.Id == id && a.Visibility == visibility);
            var handsOver = ownerId != stored.OwnerId || (activity.Team ?? "").Trim() != (stored.Team ?? "").Trim() || changesVisibility;
            var leavesNew = activity.Status?.Code != ActivityState.NEW.Code && db.ActivitySet.Any(a => a.Id == id && a.Status == ActivityState.NEW);
            if (!handsOver && !leavesNew)
                return true;
            if (!MayHandleAs(db, ctx, activity, stored.OwnerId))
            {
                App.Log.Warning($"[Activities] a save of '{activity.Name}' {(handsOver ? "hands it over" : "closes it")} by a person who may not handle its kind: refused.");
                return false;
            }
            var roleless = PermissionOf(activity.Template) == null && stored.OwnerId == null && string.IsNullOrWhiteSpace(stored.Team);
            if (handsOver && roleless && !IsOwnerOf(db, ctx, Scope.TenantOf(db, activity)))
            {
                App.Log.Warning($"[Activities] a save of '{activity.Name}' hands over a task without a role: only the company's OWNER does (MOD-04): refused.");
                return false;
            }
            return true;
        }
        catch (Exception e)
        {
            App.Log.Warning($"[Activities] KeepsHandler failed, the save is refused: {e.Message}");
            return false;
        }
    }

    public static bool MayDelete(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        try
        {
            if (activity == null || activity.Status?.Code != ActivityState.NEW.Code)
                return true;
            if (!MayHandle(db, ctx, activity))
            {
                App.Log.Warning($"[Activities] a delete of '{activity.Name}' by a person who may not handle its kind: refused.");
                return false;
            }
            var roleless = PermissionOf(activity.Template) == null && activity.Owner == null && string.IsNullOrWhiteSpace(activity.Team);
            if (roleless && !IsOwnerOf(db, ctx, Scope.TenantOf(db, activity)))
            {
                App.Log.Warning($"[Activities] a delete of '{activity.Name}', a task without a role: only the company's OWNER does (MOD-04): refused.");
                return false;
            }
            return true;
        }
        catch (Exception e)
        {
            App.Log.Warning($"[Activities] MayDelete failed, the delete is refused: {e.Message}");
            return false;
        }
    }

    public static bool MayTake(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        try
        {
            if (activity == null)
                return false;
            if (activity.Owner != null)
                return true;
            if (!MayHandle(db, ctx, activity))
                return false;
            var roleless = PermissionOf(activity.Template) == null && string.IsNullOrWhiteSpace(activity.Team);
            return !roleless || IsOwnerOf(db, ctx, Scope.TenantOf(db, activity));
        }
        catch (Exception) { return false; }
    }

    private static bool IsOwnerOf(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant) =>
        tenant != null && TenantContext.Membership(db, ctx, tenant)?.Role?.Code == TenantRole.OWNER.Code;

    private sealed class TenantRule
    {
        public Tenant Tenant;
        public bool IsOwner;

        public List<string> Denied = new List<string>();
    }

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<Guid, List<TenantRule>>> RulesCache =
        new ConditionalWeakTable<AppDatabase, Dictionary<Guid, List<TenantRule>>>();

    private static List<TenantRule> Rules(AppDatabase db, IBusinessContext<UserProfile> ctx, BusinessUser<UserProfile> user)
    {
        var cache = RulesCache.GetOrCreateValue(db);
        if (cache.TryGetValue(user.Id, out var kept))
            return kept;
        var rules = new List<TenantRule>();
        var permissions = PermissionByTrigger.Values.Distinct().ToList();
        foreach (var tenant in Scope.MemberTenants(db, ctx).Where(t => t != null))
        {

            if (!Access.CanWriteIn(ctx, db, tenant))
                continue;
            var held = new HashSet<Permission>(permissions.Where(p => Access.CanIn(ctx, db, p, tenant)));
            var denied = PermissionByTrigger.Where(kv => !held.Contains(kv.Value)).Select(kv => kv.Key).ToList();
            rules.Add(new TenantRule
            {
                Tenant = tenant,
                IsOwner = TenantContext.Membership(db, ctx, tenant)?.Role?.Code == TenantRole.OWNER.Code,
                Denied = denied,
            });
        }
        cache[user.Id] = rules;
        return rules;
    }

    public static IQueryable<Activity> Routed(IQueryable<Activity> query, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var user = TenantContext.UserOf(ctx);
        if (user == null)
            return query.Where(a => false);
        var me = ctx.User;
        var mapped = PermissionByTrigger.Keys.ToList();
        Expression<Func<Activity, bool>> any = null;
        foreach (var rule in Rules(db, ctx, user))
        {
            var tenant = rule.Tenant;
            var denied = rule.Denied;
            Expression<Func<Activity, bool>> inTenant = a => a.Tenant == tenant;
            Expression<Func<Activity, bool>> routed = rule.IsOwner
                ? a => a.Owner == me || (a.Owner == null && (a.Template == null || !denied.Contains(a.Template.TriggerEvent)))
                : a => a.Owner == me || (a.Owner == null && (a.Template == null || !denied.Contains(a.Template.TriggerEvent))
                    && ((a.Template != null && mapped.Contains(a.Template.TriggerEvent)) || (a.Team != null && a.Team != "")));
            var one = And(inTenant, routed);
            any = any == null ? one : Or(any, one);
        }
        return any == null ? query.Where(a => false) : query.Where(any);
    }

    private static Expression<Func<Activity, bool>> And(Expression<Func<Activity, bool>> a, Expression<Func<Activity, bool>> b) =>
        Combine(a, b, Expression.AndAlso);

    private static Expression<Func<Activity, bool>> Or(Expression<Func<Activity, bool>> a, Expression<Func<Activity, bool>> b) =>
        Combine(a, b, Expression.OrElse);

    private static Expression<Func<Activity, bool>> Combine(Expression<Func<Activity, bool>> a, Expression<Func<Activity, bool>> b,
        Func<Expression, Expression, BinaryExpression> join)
    {
        var x = a.Parameters[0];
        var right = new Rebind(b.Parameters[0], x).Visit(b.Body);
        return Expression.Lambda<Func<Activity, bool>>(join(a.Body, right), x);
    }

    private sealed class Rebind : ExpressionVisitor
    {
        private readonly ParameterExpression from, to;
        public Rebind(ParameterExpression from, ParameterExpression to) { this.from = from; this.to = to; }
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
