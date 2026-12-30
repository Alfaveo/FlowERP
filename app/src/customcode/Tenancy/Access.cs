namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public enum Permission
{
    TenantManage, MembersManage, IntegrationsManage, ConfigImport,
    InvoiceIssue, InvoiceCancel, OrderConfirm, OrderCancel, OfferSend, ErpExport, ApiStepConfirm, EstimateApprove,
    ProjectClose, PricesView, CostsView, SecretsView, ReportsView, ProductionPlan, OperationRun, DeviationApprove,
    DataExport, DataImport,
    HrView,
    InvoiceDraftEdit,
    TrustChange,
    SalesView, PurchasingView, InvoicingView, WarehouseView,
}

public static class Access
{

    private static readonly HashSet<Permission> AdminPermissions = new HashSet<Permission>
    {
        Permission.TenantManage, Permission.MembersManage, Permission.IntegrationsManage,
        Permission.ConfigImport, Permission.DataImport, Permission.DataExport,
        Permission.SecretsView, Permission.TrustChange,
    };

    private static readonly HashSet<Permission> ReadPermissions = new HashSet<Permission>
    {
        Permission.ReportsView, Permission.CostsView, Permission.HrView, Permission.PricesView,
        Permission.SalesView, Permission.PurchasingView, Permission.InvoicingView, Permission.WarehouseView,
    };

    private static readonly Dictionary<string, HashSet<Permission>> AreaPermissions = new Dictionary<string, HashSet<Permission>>(StringComparer.OrdinalIgnoreCase)
    {
        [AccessArea.SALES.Code] = new HashSet<Permission>
        {
            Permission.SalesView, Permission.PricesView, Permission.OfferSend, Permission.OrderConfirm,
            Permission.OrderCancel, Permission.ProjectClose, Permission.EstimateApprove, Permission.ErpExport,
        },
        [AccessArea.INVOICING.Code] = new HashSet<Permission>
        {
            Permission.InvoicingView, Permission.InvoiceDraftEdit, Permission.InvoiceIssue, Permission.InvoiceCancel,
        },
        [AccessArea.FINANCE.Code] = new HashSet<Permission>
        {
            Permission.ReportsView, Permission.CostsView, Permission.PricesView,
        },
        [AccessArea.PURCHASING.Code] = new HashSet<Permission>
        {
            Permission.PurchasingView, Permission.CostsView,
        },
        [AccessArea.HR.Code] = new HashSet<Permission>
        {
            Permission.HrView,
        },
        [AccessArea.PRODUCTION.Code] = new HashSet<Permission>
        {
            Permission.WarehouseView, Permission.ProductionPlan, Permission.OperationRun, Permission.DeviationApprove,
        },
    };

    public static string DescribeArea(AccessArea area, bool readOnly)
    {
        if (area == null || !AreaPermissions.TryGetValue(area.Code ?? "", out var perms))
            return "";
        var effective = readOnly ? perms.Where(p => ReadPermissions.Contains(p)) : perms;
        return string.Join(", ", effective.Select(p => p.ToString()));
    }

    public static bool Can(IBusinessContext<UserProfile> ctx, AppDatabase db, Permission permission) => Why(ctx, db, permission) == null;

    public static void Require(IBusinessContext<UserProfile> ctx, AppDatabase db, Permission permission)
    {
        var why = Why(ctx, db, permission);
        if (why != null)
        {
            App.Log.Warning($"[Access] refused {permission}: {why}");
            throw new BusinessException(why);
        }
    }

    public static string Why(IBusinessContext<UserProfile> ctx, AppDatabase db, Permission permission) => Refusal(ctx, db, permission);

    public static bool CanWrite(IBusinessContext<UserProfile> ctx, AppDatabase db) => Refusal(ctx, db, null) == null;

    public static bool CanWriteIn(IBusinessContext<UserProfile> ctx, AppDatabase db, Tenant tenant) => Refusal(ctx, db, null, tenant, true) == null;

    public static bool CanIn(IBusinessContext<UserProfile> ctx, AppDatabase db, Permission permission, Tenant tenant) => WhyIn(ctx, db, permission, tenant) == null;

    public static string WhyIn(IBusinessContext<UserProfile> ctx, AppDatabase db, Permission permission, Tenant tenant) => Refusal(ctx, db, permission, tenant, true);

    private static string Refusal(IBusinessContext<UserProfile> ctx, AppDatabase db, Permission? permission, Tenant of = null, bool inTenant = false)
    {
        var what = permission == null ? App.Translations.MsgTenancyChangingData : string.Format(App.Translations.MsgTenancyPermissionOf, permission);
        var user = TenantContext.UserOf(ctx);
        if (user == null)
            return string.Format(App.Translations.MsgTenancyNoUser, what);
        if (TenantContext.IsTechnical(user))
            return TechnicalWhy(user, permission);

        var tenant = inTenant ? of : TenantContext.Current(db, ctx);
        if (tenant == null)
            return inTenant ? string.Format(App.Translations.MsgTenancyRecordWithoutTenant, what) : string.Format(App.Translations.MsgTenancyNotMemberAny, what);
        var membership = TenantContext.Membership(db, ctx, tenant);
        if (membership == null)
            return string.Format(App.Translations.MsgTenancyNotMemberOf, what, tenant.Code);

        var role = membership.Role?.Code;
        if (role == TenantRole.READONLY.Code || role == TenantRole.EXTERNAL.Code)
            return string.Format(App.Translations.MsgTenancyNotForRole, what, membership.Role.Name, tenant.Code);
        if (role == TenantRole.OWNER.Code)
            return null;
        if (permission == null)
        {
            if (HasWritableRole(db, membership))
                return null;
            return string.Format(App.Translations.MsgTenancyNotForRole, what, membership.Role?.Name, tenant.Code);
        }
        if (role == TenantRole.ADMIN.Code && AdminPermissions.Contains(permission.Value))
            return null;

        if (RolesGrant(db, membership, permission.Value))
            return null;
        return $"Permission {permission} is required in tenant {tenant.Code} (the role OWNER or an assigned role grants it).";
    }

    private static readonly Dictionary<string, Permission[]> TechnicalGrants = new Dictionary<string, Permission[]>(StringComparer.Ordinal)
    {
        ["Robot"] = new[] { Permission.InvoiceIssue, Permission.InvoiceCancel },
        ["Public"] = new[] { Permission.OrderConfirm },
    };

    private static string TechnicalWhy(BusinessUser<UserProfile> user, Permission? permission)
    {
        if (TenantContext.PayloadOf(user) != null || TenantContext.IsScheduler(user))
            return null;
        var name = SafeName(user);
        if (permission != null && TechnicalGrants.TryGetValue(name, out var grants) && grants.Contains(permission.Value) && IsProjectTechnicalUser(user, name))
            return null;
        App.Log.Warning($"[Access] the technical user {name} (no partner token) refused {permission?.ToString() ?? "a change of data"}.");
        return string.Format(App.Translations.MsgTenancyNotForTechnicalUser, permission == null ? App.Translations.MsgTenancyChangingData : string.Format(App.Translations.MsgTenancyPermissionOf, permission), name);
    }

    private static bool IsProjectTechnicalUser(BusinessUser<UserProfile> user, string name)
    {
        try
        {
            var known = name == "Robot" ? App.Security.TechnicalUsers.Robot : name == "Public" ? App.Security.TechnicalUsers.Public : null;
            return known == null || user.Id == known.Id;
        }
        catch (Exception) { return false; }
    }

    private static string SafeName(BusinessUser<UserProfile> user)
    {
        try { return user?.Name ?? ""; }
        catch (Exception) { return ""; }
    }

    public static bool UserCanIn(AppDatabase db, BusinessUser<UserProfile> user, Permission permission, Tenant tenant)
    {
        if (user == null || TenantContext.IsTechnical(user))
            return false;
        if (tenant == null)
            return false;
        var membership = TenantContext.ActiveMemberships(db, user).FirstOrDefault(m => m.Tenant != null && m.Tenant.Id == tenant.Id);
        var role = membership?.Role?.Code;
        if (membership == null || role == TenantRole.READONLY.Code || role == TenantRole.EXTERNAL.Code)
            return false;
        if (role == TenantRole.OWNER.Code || (role == TenantRole.ADMIN.Code && AdminPermissions.Contains(permission)))
            return true;
        return RolesGrant(db, membership, permission);
    }

    public static bool HasWritableRole(AppDatabase db, TenantMembership membership)
    {
        if (membership == null)
            return false;
        var id = membership.Id;
        return db.TenantMembershipRoleSet.Any(r => r.Membership.Id == id && !r.ReadOnly && r.Area != null);
    }

    public static bool RolesGrant(AppDatabase db, TenantMembership membership, Permission permission)
    {
        var isRead = ReadPermissions.Contains(permission);
        var id = membership.Id;
        return db.TenantMembershipRoleSet
            .Where(r => r.Membership.Id == id && r.Area != null)
            .Select(r => new { r.ReadOnly, Code = r.Area.Code })
            .ToList()
            .Any(r => (!r.ReadOnly || isRead)
                && AreaPermissions.TryGetValue(r.Code ?? "", out var perms)
                && perms.Contains(permission));
    }

    public static string Describe(IBusinessContext<UserProfile> ctx, AppDatabase db)
    {
        var tenant = TenantContext.Current(db, ctx);
        var membership = TenantContext.Membership(db, ctx, tenant);
        return membership == null ? "no membership" : membership.Role?.Name ?? "";
    }
}
