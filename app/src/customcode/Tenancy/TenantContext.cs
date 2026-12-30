namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

public sealed class TenantPayload
{
    public Guid TenantId { get; set; }
    public string TenantCode { get; set; } = "";
    public Guid? TokenId { get; set; }
}

public static class TenantContext
{

    private sealed class Cache
    {
        public readonly Dictionary<Guid, Tenant> CurrentByUser = new Dictionary<Guid, Tenant>();
    }

    private static readonly ConditionalWeakTable<AppDatabase, Cache> Caches = new ConditionalWeakTable<AppDatabase, Cache>();
    private static Cache Of(AppDatabase db) => Caches.GetValue(db, _ => new Cache());

    public static void Reset(AppDatabase db)
    {
        Caches.Remove(db);
        ActingIn.Remove(db);
    }

    public static Tenant ByCode(AppDatabase db, string code)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        return c.Length == 0 ? null : db.TenantSet.FirstOrDefault(t => t.Code == c);
    }

    public static bool Same(Tenant a, Tenant b) => a != null && b != null && a.Id == b.Id;

    public static Tenant Current(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        Bind(db, ctx);
        return ForUser(db, UserOf(ctx));
    }

    public static Guid CurrentId(AppDatabase db, IBusinessContext<UserProfile> ctx) => Current(db, ctx)?.Id ?? Guid.Empty;

    public static Tenant Current(AppDatabase db) => ForUser(db, ExecutingUser(db));

    public static Tenant ForUser(AppDatabase db, BusinessUser<UserProfile> user)
    {
        if (user == null)
            return null;
        var payload = PayloadOf(user);
        if (payload != null && payload.TenantId != Guid.Empty)
            return db.TenantSet.FirstOrDefault(t => t.Id == payload.TenantId);
        if (IsTechnical(user))
            return null;
        if (ActingIn.TryGetValue(db, out var acting) && acting.UserId == user.Id)
        {
            if (acting.Membership.Active && acting.Membership.Tenant != null && acting.Membership.Tenant.Active)
                return acting.Membership.Tenant;
            App.Log.Warning($"[Tenancy] {user.Name} no longer works in tenant {acting.Membership.Tenant?.Code}: the membership ended.");
            return null;
        }

        var cache = Of(db);
        if (cache.CurrentByUser.TryGetValue(user.Id, out var known))
            return known;

        var memberships = ActiveMemberships(db, user);
        var current = user.Profile?.CurrentTenant;
        var chosen = current != null && memberships.Any(m => Same(m.Tenant, current))
            ? current
            : memberships.Select(m => m.Tenant).OrderBy(t => t.Code).FirstOrDefault();
        cache.CurrentByUser[user.Id] = chosen;
        return chosen;
    }

    public static Tenant RequireCurrent(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var t = Current(db, ctx);
        if (t == null)
            throw new BusinessException(App.Translations.MsgTenancyChooseTenant);
        return t;
    }

    public static IReadOnlyList<Tenant> Mine(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var user = UserOf(ctx);
        if (user == null)
            return new List<Tenant>();
        if (IsTechnical(user))
        {
            var current = ForUser(db, user);
            return current == null ? new List<Tenant>() : new List<Tenant> { current };
        }
        return ActiveMemberships(db, user).Select(m => m.Tenant).OrderBy(t => t.Code).ToList();
    }

    public static TenantMembership Membership(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        var user = UserOf(ctx);
        if (user == null || tenant == null)
            return null;
        return ActiveMemberships(db, user).FirstOrDefault(m => Same(m.Tenant, tenant));
    }

    public static List<TenantMembership> ActiveMemberships(AppDatabase db, BusinessUser<UserProfile> user)
    {
        if (user == null)
            return new List<TenantMembership>();
        return db.TenantMembershipSet
            .Where(m => m.User == user && m.Active && m.Tenant.Active)
            .ToList();
    }

    private sealed class Acting
    {
        public Guid UserId;
        public TenantMembership Membership;
    }

    private static readonly ConditionalWeakTable<AppDatabase, Acting> ActingIn = new ConditionalWeakTable<AppDatabase, Acting>();

    public static Tenant WorkIn(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        var user = UserOf(ctx);
        Bind(db, ctx);
        if (db == null || user == null || IsTechnical(user))
            return Current(db, ctx);
        var membership = Membership(db, ctx, tenant);
        if (membership == null)
        {
            App.Log.Warning($"[Tenancy] {user.Name} refused work in tenant {tenant?.Code}: no active membership.");
            throw new BusinessException(string.Format(App.Translations.MsgTenancyNotMemberAskOwner, tenant?.Code));
        }
        ActingIn.AddOrUpdate(db, new Acting { UserId = user.Id, Membership = membership });
        return tenant;
    }

    public static IDisposable WorkingIn(AppDatabase db, Tenant tenant)
    {
        var user = ExecutingUser(db);
        if (db == null || user == null || tenant == null || IsTechnical(user) || Same(ForUser(db, user), tenant))
            return Restore.None;
        var membership = ActiveMemberships(db, user).FirstOrDefault(m => Same(m.Tenant, tenant));
        if (membership == null)
            return Restore.None;
        var previous = ActingIn.TryGetValue(db, out var acting) ? acting : null;
        ActingIn.AddOrUpdate(db, new Acting { UserId = user.Id, Membership = membership });
        return new Restore(db, previous);
    }

    private sealed class Restore : IDisposable
    {
        public static readonly IDisposable None = new Restore(null, null);
        private AppDatabase db;
        private readonly Acting previous;

        public Restore(AppDatabase db, Acting previous)
        {
            this.db = db;
            this.previous = previous;
        }

        public void Dispose()
        {
            if (db == null)
                return;
            if (previous != null)
                ActingIn.AddOrUpdate(db, previous);
            else
                ActingIn.Remove(db);
            db = null;
        }
    }

    public static bool CanSwitch(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant) =>
        tenant != null && tenant.Active && Membership(db, ctx, tenant) != null;

    public static string Switch(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        var user = UserOf(ctx);
        if (user == null || IsTechnical(user) || user.Profile == null)
            throw new BusinessException(App.Translations.MsgTenancyOnlyPersonSwitches);
        if (!CanSwitch(db, ctx, tenant))
            throw new BusinessException(string.Format(App.Translations.MsgTenancyNotMemberAskOwner, tenant?.Code));
        App.Log.Info($"[Tenancy] {user.Name} switched to tenant {tenant.Code}");
        return string.Format(App.Translations.MsgTenancySwitched, tenant.Name, tenant.Code);
    }

    [ThreadStatic] private static Tenant explicitStampTenant;

    public static IDisposable ForStamp(Tenant tenant)
    {
        var previous = explicitStampTenant;
        explicitStampTenant = tenant;
        return new StampScope(previous);
    }

    private sealed class StampScope : IDisposable
    {
        private readonly Tenant previous;
        private bool disposed;
        public StampScope(Tenant previous) { this.previous = previous; }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            explicitStampTenant = previous;
        }
    }

    public static Tenant StampTenant(ITenantOwned item, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        Bind(db, ctx);
        if (item == null)
            return null;
        if (item.Tenant != null)
        {
            if (string.IsNullOrEmpty(item.TenantCode))
                item.TenantCode = item.Tenant.Code ?? "";
            return item.Tenant;
        }
        try
        {
            var resolved = explicitStampTenant ?? ParentTenant(item);
            if (resolved == null)
            {
                var user = ctx?.User;
                var partner = user?.Payload is TenantPayload;
                var technical = user != null && user.Type == BusinessUserType.TechnicalUser;
                var creator = ForUser(db, user);
                if (partner && creator == null)
                {
                    App.Log.Warning($"[Tenancy] refused a new {item.GetType().Name} of {UserOf(ctx)?.Name}: a partner call whose token names no tenant creates nothing.");
                    throw new BusinessException(App.Translations.MsgTenancyNothingCreated);
                }
                if (creator == null && user != null && !technical)
                {
                    App.Log.Warning($"[Tenancy] refused a new {item.GetType().Name} of {UserOf(ctx)?.Name}: a person of no tenant creates nothing.");
                    throw new BusinessException(App.Translations.MsgTenancyNothingCreated);
                }
                resolved = creator;
            }
            if (resolved == null)
                return null;
            item.Tenant = resolved;
            item.TenantCode = resolved.Code ?? "";
            return resolved;
        }
        catch (BusinessException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Log.Error($"[Tenancy] stamp of a new {item.GetType().Name} failed, the record is not created: {ex.Message}", ex);
            throw;
        }
    }

    public static string Stamp(ITenantOwned item, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (item == null)
            return "";
        var tenant = StampTenant(item, db, ctx);
        return tenant?.Code ?? "";
    }

    public static Tenant ParentTenant(ITenantOwned item)
    {
        switch (item)
        {
            case Sale s: return s.Customer?.Company?.Tenant;
            case SalesEnquiry e: return e.Sale?.Tenant;
            case SalesOffer o: return o.Sale?.Tenant;
            case SalesOrder o: return o.Sale?.Tenant ?? o.OriginOrder?.Tenant ?? o.Offer?.Tenant;
            case SalesDeliveryNote d: return d.Sale?.Tenant;
            case OutgoingInvoice i: return i.DeliveryNote?.Tenant;
            case Purchase p: return p.Supplier?.Company?.Tenant;
            case PurchaseEnquiry e: return e.Purchase?.Tenant;
            case PurchaseOffer o: return o.Purchase?.Tenant;
            case PurchaseOrder o: return o.Purchase?.Tenant;
            case PurchaseDeliveryNote d: return d.Purchase?.Tenant;
            case IncomingInvoice i: return i.Purchase?.Tenant ?? i.Sale?.Tenant ?? i.Supplier?.Company?.Tenant;
            case SupplierPriceList l: return l.Supplier?.Company?.Tenant;
            case InvoicingSettings s: return s.Company?.Tenant ?? s.Sale?.Tenant;
            case SalesSubscription s: return s.Sale?.Tenant ?? s.Customer?.Company?.Tenant;
            case Purpose p: return p.Parent?.Tenant;
            case CostPurposeShare s: return s.Item?.Invoice?.Tenant;
            case ActivityRule r: return r.Template?.Process?.Tenant;
            case StockTransfer st: return st.SourceWarehouse?.Tenant ?? st.DestinationWarehouse?.Tenant;
            case ProductionOrder po: return po.Production?.Tenant;
            case Activity a:
                return a.IncomingInvoice?.Tenant ?? a.Sale?.Tenant ?? a.SalesOrder?.Tenant ?? a.SalesOffer?.Tenant ?? a.OutgoingInvoice?.Tenant
                    ?? a.SalesSubscription?.Tenant ?? a.Company?.Tenant
                    ?? a.Purchase?.Tenant ?? a.FinancePlan?.Tenant ?? a.PreviousActivity?.Tenant;
            default: return null;
        }
    }

    public static BusinessUser<UserProfile> UserOf(IBusinessContext<UserProfile> ctx)
    {
        try { return ctx?.User; }
        catch (Exception) { return null; }
    }

    public static TenantPayload PayloadOf(BusinessUser<UserProfile> user)
    {
        try { return user?.Payload as TenantPayload; }
        catch (Exception) { return null; }
    }

    public static bool IsTechnical(BusinessUser<UserProfile> user)
    {
        try { return user != null && user.Type == BusinessUserType.TechnicalUser; }
        catch (Exception) { return false; }
    }

    public static bool IsPartnerCall(IBusinessContext<UserProfile> ctx) => PayloadOf(UserOf(ctx)) != null;

    public static bool IsScheduler(BusinessUser<UserProfile> user)
    {
        if (!IsTechnical(user) || PayloadOf(user) != null)
            return false;
        try
        {
            var scheduler = App.Security.TechnicalUsers.Scheduler;
            return (scheduler != null && user.Id == scheduler.Id) || string.Equals(user.Name, "Scheduler", StringComparison.Ordinal);
        }
        catch (Exception) { return false; }
    }

    public static bool IsPublic(BusinessUser<UserProfile> user)
    {
        if (!IsTechnical(user) || PayloadOf(user) != null)
            return false;
        try
        {
            var known = App.Security.TechnicalUsers.Public;
            return known != null ? user.Id == known.Id : string.Equals(user.Name, "Public", StringComparison.Ordinal);
        }
        catch (Exception) { return false; }
    }

    private static readonly ConditionalWeakTable<AppDatabase, BusinessUser<UserProfile>> Users = new ConditionalWeakTable<AppDatabase, BusinessUser<UserProfile>>();
    private static readonly ConditionalWeakTable<AppDatabase, IBusinessContext<UserProfile>> Contexts = new ConditionalWeakTable<AppDatabase, IBusinessContext<UserProfile>>();

    public static void Bind(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var user = UserOf(ctx);
        if (db != null && user != null)
        {
            Users.AddOrUpdate(db, user);
            Contexts.AddOrUpdate(db, ctx);
        }
    }

    public static BusinessUser<UserProfile> ExecutingUser(AppDatabase db) =>
        db != null && Users.TryGetValue(db, out var user) ? user : null;

    public static IBusinessContext<UserProfile> ExecutingContext(AppDatabase db) =>
        db != null && Contexts.TryGetValue(db, out var ctx) ? ctx : null;
}
