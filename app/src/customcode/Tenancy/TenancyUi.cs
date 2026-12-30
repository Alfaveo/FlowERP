namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class TenancyUi
{
    public static bool IsDeveloper(IBusinessContext<UserProfile> ctx)
    {
        try { return ctx?.User != null && ctx.User.HasClaim(App.Security.Claims.Superadmin); }
        catch (Exception) { return false; }
    }

    public static bool IsSuperadmin(IBusinessContext<UserProfile> ctx) => IsDeveloper(ctx);

    public static bool ReadsEntityAudit(object db, IBusinessContext<UserProfile> ctx) => false;

    public static bool IsScheduler(IBusinessContext<UserProfile> ctx)
    {
        var user = TenantContext.UserOf(ctx);
        if (TenantContext.IsScheduler(user))
            return true;

        if (TenantContext.IsTechnical(user) && TenantContext.PayloadOf(user) == null)
            App.Log.Warning($"[Tenancy] the technical user {SafeName(user)} is not the Scheduler: a job of the Scheduler refused it.");
        return false;
    }

    private static string SafeName(BusinessUser<UserProfile> user)
    {
        try { return user?.Name ?? ""; }
        catch (Exception) { return ""; }
    }

    public static bool CanManage(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        if (IsDeveloper(ctx))
            return true;
        var user = TenantContext.UserOf(ctx);
        if (user == null || tenant == null)
            return false;
        if (TenantContext.IsTechnical(user))
            return false;
        var m = TenantContext.ActiveMemberships(db, user).FirstOrDefault(x => TenantContext.Same(x.Tenant, tenant));
        return m != null && (m.Role?.Code == TenantRole.OWNER.Code || m.Role?.Code == TenantRole.ADMIN.Code);
    }

    public static bool CanGrantOwner(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        if (IsDeveloper(ctx))
            return true;
        return TenantContext.Membership(db, ctx, tenant)?.Role?.Code == TenantRole.OWNER.Code;
    }

    public static bool CanGiveTenantRole(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, TenantRole role)
    {
        if (role?.Code == TenantRole.OWNER.Code)
            return CanGrantOwner(db, ctx, tenant);
        if (role?.Code == TenantRole.ADMIN.Code)
            return CanManage(db, ctx, tenant);
        return true;
    }

    public static IEnumerable<TenantRole> GrantableRoles(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant) =>
        TenantRole.AllEntries.ToList().Where(r =>
            r.Code != TenantRole.READONLY.Code && r.Code != TenantRole.EXTERNAL.Code
            && CanGiveTenantRole(db, ctx, tenant, r));

    public static bool CanSaveMembership(AppDatabase db, IBusinessContext<UserProfile> ctx, TenantMembership membership)
    {
        if (membership == null)
            return true;
        if (!CanGiveTenantRole(db, ctx, membership.Tenant, membership.Role))
            return false;
        var id = membership.Id;
        var owner = TenantRole.OWNER;
        var admin = TenantRole.ADMIN;
        var stored = db.TenantMembershipSet.Where(m => m.Id == id).Select(m => m.Tenant).FirstOrDefault();
        if (db.TenantMembershipSet.Any(m => m.Id == id && m.Role == owner) && !CanGiveTenantRole(db, ctx, stored, owner))
            return false;
        if (db.TenantMembershipSet.Any(m => m.Id == id && m.Role == admin) && !CanGiveTenantRole(db, ctx, stored, admin))
            return false;
        return true;
    }

    public static IQueryable<Tenant> Tenants(IQueryable<Tenant> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (IsDeveloper(ctx))
            return set;
        var user = TenantContext.UserOf(ctx);
        var current = TenantContext.Current(db, ctx);
        var ids = TenantContext.ActiveMemberships(db, user)
            .Where(m => m.Role?.Code == TenantRole.OWNER.Code || m.Role?.Code == TenantRole.ADMIN.Code)
            .Where(m => TenantContext.Same(m.Tenant, current))
            .Select(m => m.Tenant.Id).ToList();
        return set.Where(t => ids.Contains(t.Id));
    }

    public static IQueryable<TenantMembership> MyMemberships(IQueryable<TenantMembership> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var user = TenantContext.UserOf(ctx);
        return set.Where(m => m.User == user && m.Active && m.Tenant.Active);
    }

    public static bool IsCurrent(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant) =>
        TenantContext.Same(TenantContext.Current(db, ctx), tenant);

    public static string SafeReturn(string returnTo)
    {
        var r = (returnTo ?? "").Trim();
        if (r.Length == 0 || r.Length > 300 || !r.StartsWith("/app/", StringComparison.Ordinal)) return "";
        return r.Contains("//") || r.Contains("\\") || r.Contains(":") || r.Any(char.IsControl) ? "" : r;
    }

    public static bool HasCurrent(AppDatabase db, IBusinessContext<UserProfile> ctx) => TenantContext.Current(db, ctx) != null;

    public static string CurrentTitle(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var current = TenantContext.Current(db, ctx);
        return current == null ? "" : string.Format(App.Translations.MsgTenancyCurrentTitle, current.Name, current.Code);
    }

    public static string CurrentRoleText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var current = TenantContext.Current(db, ctx);
        if (current == null) return "";
        var membership = TenantContext.Membership(db, ctx, current);
        return membership == null ? App.Translations.MsgTenancyNoMembership : string.Format(App.Translations.MsgTenancyYourRole, membership.Role?.Name);
    }

    public static string MembershipsText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (TenantContext.Current(db, ctx) == null) return "";
        var count = TenantContext.Mine(db, ctx).Count;
        return count <= 1 ? App.Translations.MsgTenancyMemberOfOne : string.Format(App.Translations.MsgTenancyMemberOfMany, count);
    }

    public static string BarText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var current = TenantContext.Current(db, ctx);
        var text = App.Translations.TenantBarCompany + ": " + (current == null ? App.Translations.TenantBarNone : current.Name);
        if (current != null)
            text += " · " + AccessLabel(TenantContext.Membership(db, ctx, current));
        return text;
    }

    public static bool CanSwitch(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        TenantContext.Mine(db, ctx).Count > 1;

    public static string AccessLabel(TenantMembership membership)
    {
        var code = membership?.Role?.Code;
        if (code == null) return App.Translations.TenantBarNoMembership;
        if (code == TenantRole.OWNER.Code) return App.Translations.AccessOwner;
        if (code == TenantRole.ADMIN.Code) return App.Translations.AccessAdmin;
        if (code == TenantRole.MEMBER.Code) return App.Translations.AccessMember;
        if (code == TenantRole.READONLY.Code) return App.Translations.AccessReadOnly;
        if (code == TenantRole.EXTERNAL.Code) return App.Translations.AccessExternal;
        return membership.Role.Name ?? "";
    }

    public static Tenant CurrentTenant(AppDatabase db, IBusinessContext<UserProfile> ctx) => TenantContext.Current(db, ctx);

    private static readonly Permission[] SettingsPermissions = { Permission.TenantManage, Permission.MembersManage, Permission.IntegrationsManage, Permission.ConfigImport };

    public static bool CanOpenSettings(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (CanManage(db, ctx, TenantContext.Current(db, ctx)))
            return true;
        return SettingsPermissions.Any(p => Access.Can(ctx, db, p));
    }

    public static bool Can(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, Permission permission) =>
        CanManage(db, ctx, tenant) || (IsCurrent(db, ctx, tenant) && Access.Can(ctx, db, permission));

    public static Tenant AskedOrCurrent(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant asked, Permission permission) =>
        asked != null && Can(db, ctx, asked, permission) ? asked : TenantContext.Current(db, ctx);

    public static IQueryable<TenantMembership> Members(IQueryable<TenantMembership> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        MembersOf(set, db, ctx, CurrentTenant(db, ctx));

    public static IQueryable<TenantMembership> MembersOf(IQueryable<TenantMembership> set, AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        if (tenant == null || !Can(db, ctx, tenant, Permission.MembersManage))
            return set.Where(m => false);
        var id = tenant.Id;
        return set.Where(m => m.Tenant.Id == id);
    }

    public static string MemberAreasText(AppDatabase db, TenantMembership membership)
    {
        if (membership == null)
            return "";
        if (membership.Role?.Code == TenantRole.OWNER.Code)
            return "";
        var id = membership.Id;
        var parts = db.TenantMembershipRoleSet
            .Where(r => r.Membership.Id == id && r.Area != null)
            .ToList()
            .OrderBy(r => r.Area.Name, StringComparer.CurrentCulture)
            .Select(r => r.ReadOnly ? $"{r.Area.Name} ({App.Translations.AccessReadOnly})" : r.Area.Name);
        return string.Join(", ", parts);
    }

    public static IQueryable<ApiToken> Tokens(IQueryable<ApiToken> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = CurrentTenant(db, ctx);
        if (tenant == null || !Can(db, ctx, tenant, Permission.IntegrationsManage))
            return set.Where(x => false);
        var id = tenant.Id;
        return set.Where(x => x.Tenant.Id == id);
    }

    public static IQueryable<Tenant> TokenTenants(IQueryable<Tenant> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var ids = Tenants(db.TenantSet, db, ctx).Select(t => t.Id).ToList();
        var current = TenantContext.Current(db, ctx);
        if (current != null && Access.Can(ctx, db, Permission.IntegrationsManage))
            ids.Add(current.Id);
        return set.Where(t => ids.Contains(t.Id));
    }

    public static IQueryable<TenantIntegration> KeyIntegrations(IQueryable<TenantIntegration> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var ids = TokenTenants(db.TenantSet, db, ctx).Select(t => t.Id).ToList();
        return set.Where(i => i.Tenant != null && ids.Contains(i.Tenant.Id));
    }

    private static bool Set(string value) => !string.IsNullOrWhiteSpace(value);
}
