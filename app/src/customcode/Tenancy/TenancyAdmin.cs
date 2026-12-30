namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class TenancyAdmin
{

    public static bool CanAdministerRolesOf(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant) =>
        TenancyUi.IsDeveloper(ctx) || (TenancyUi.CanManage(db, ctx, tenant) && TenancyUi.IsCurrent(db, ctx, tenant));

    public static bool CanGiveRole(AppDatabase db, IBusinessContext<UserProfile> ctx, TenantMembershipRole link)
    {
        var membership = link?.Membership;
        var area = link?.Area;
        if (membership == null || area == null)
            return false;
        var membershipId = membership.Id;
        var tenant = db.TenantMembershipSet.Where(m => m.Id == membershipId).Select(m => m.Tenant).FirstOrDefault();
        return tenant != null && CanAdministerRolesOf(db, ctx, tenant);
    }

    public static bool CanGiveRole(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, AccessArea area) =>
        tenant != null && area != null && CanAdministerRolesOf(db, ctx, tenant);

    public static bool IsOnlyArea(AppDatabase db, TenantMembershipRole link)
    {
        if (link?.Membership == null || link.Area == null)
            return true;
        var id = link.Id;
        var membershipId = link.Membership.Id;
        var area = link.Area;
        return !db.TenantMembershipRoleSet.Any(r => r.Id != id && r.Membership.Id == membershipId && r.Area == area);
    }

    public static bool MayAddRole(AppDatabase db, IBusinessContext<UserProfile> ctx, TenantMembership membership, TenantMembershipRole link) =>
        membership != null && link != null && CanAdministerRolesOf(db, ctx, membership.Tenant) && CanGiveRole(db, ctx, membership.Tenant, link.Area) && IsOnlyArea(db, link);

    public static IQueryable<TenantMembership> RoleMemberships(IQueryable<TenantMembership> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (TenancyUi.IsDeveloper(ctx))
            return set;
        var tenant = TenantContext.Current(db, ctx);
        return tenant != null && CanAdministerRolesOf(db, ctx, tenant) ? Scope.OwnedBy(tenant, set, m => m.Tenant) : set.Where(m => false);
    }

    public static bool IsOnlyMembership(AppDatabase db, TenantMembership membership)
    {
        if (membership == null || membership.Tenant == null || membership.User == null)
            return true;
        var id = membership.Id;
        var tenantId = membership.Tenant.Id;
        var user = membership.User;
        return !db.TenantMembershipSet.Any(m => m.Id != id && m.Tenant.Id == tenantId && m.User == user);
    }

    public static bool KeepsTenant(AppDatabase db, TenantMembership membership)
    {
        if (membership?.Tenant == null)
            return false;
        var id = membership.Id;
        var tenantId = membership.Tenant.Id;
        return db.TenantMembershipSet.Any(m => m.Id == id && m.Tenant.Id == tenantId);
    }

    public static bool KeepsUser(AppDatabase db, TenantMembership membership)
    {
        if (membership?.User == null)
            return false;
        var id = membership.Id;
        var user = membership.User;
        return db.TenantMembershipSet.Any(m => m.Id == id && m.User == user);
    }

    public static bool KeepsAnOwner(AppDatabase db, TenantMembership membership, bool removed)
    {
        if (membership == null)
            return true;
        var id = membership.Id;
        var owner = TenantRole.OWNER;
        if (!db.TenantMembershipSet.Any(m => m.Id == id && m.Active && m.Role == owner))
            return true;
        if (!removed && membership.Active && membership.Role?.Code == TenantRole.OWNER.Code)
            return true;
        var tenantId = db.TenantMembershipSet.Where(m => m.Id == id).Select(m => m.Tenant.Id).FirstOrDefault();
        return db.TenantMembershipSet.Any(m => m.Id != id && m.Tenant.Id == tenantId && m.Active && m.Role == owner);
    }

    public static bool TokenKeepsAllButName(AppDatabase db, ApiToken token)
    {
        if (token?.Tenant == null || token.Type == null)
            return false;
        var id = token.Id;
        var stored = db.ApiTokenSet.Where(x => x.Id == id)
            .Select(x => new { TenantId = x.Tenant.Id, TypeCode = x.Type.Code, x.Hash, x.Prefix, x.Active, x.RevokedAt })
            .FirstOrDefault();
        return stored != null && stored.TenantId == token.Tenant.Id && stored.TypeCode == token.Type.Code
            && (stored.Hash ?? "") == (token.Hash ?? "") && (stored.Prefix ?? "") == (token.Prefix ?? "")
            && stored.Active == token.Active && stored.RevokedAt == token.RevokedAt;
    }

    public static bool KeepsTenant(AppDatabase db, TenantIntegration integration)
    {
        if (integration?.Tenant == null)
            return false;
        var id = integration.Id;
        var tenantId = integration.Tenant.Id;
        return db.TenantIntegrationSet.Any(x => x.Id == id && x.Tenant.Id == tenantId);
    }

    public static bool KeepsKey(AppDatabase db, TenantIntegration integration)
    {
        if (integration == null)
            return true;
        var id = integration.Id;
        var stored = db.TenantIntegrationSet.Where(x => x.Id == id).Select(x => x.ApiKey).FirstOrDefault();
        return (integration.ApiKey ?? "") == (stored ?? "");
    }

    public static bool MaySetKey(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant) =>
        tenant != null && (TenancyUi.CanManage(db, ctx, tenant)
            || (TenancyUi.IsCurrent(db, ctx, tenant) && Access.Can(ctx, db, Permission.IntegrationsManage) && Access.Can(ctx, db, Permission.SecretsView)));

    public static bool CreatesKeyOnlyWithRight(AppDatabase db, IBusinessContext<UserProfile> ctx, TenantIntegration integration) =>
        integration == null || string.IsNullOrEmpty(integration.ApiKey) || MaySetKey(db, ctx, integration.Tenant);

    public static bool DeletesKeyOnlyWithRight(AppDatabase db, IBusinessContext<UserProfile> ctx, TenantIntegration integration)
    {
        if (integration == null)
            return true;
        var id = integration.Id;
        var stored = db.TenantIntegrationSet.Where(x => x.Id == id).Select(x => x.ApiKey).FirstOrDefault();
        return string.IsNullOrEmpty(stored) || MaySetKey(db, ctx, integration.Tenant);
    }

    public static bool KeepsTenant(AppDatabase db, NumberSeries series)
    {
        if (series?.Tenant == null)
            return false;
        var id = series.Id;
        var tenantId = series.Tenant.Id;
        return db.NumberSeriesSet.Any(x => x.Id == id && x.Tenant.Id == tenantId);
    }

    public static bool TenantKeepsHiddenFields(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return false;
        var id = tenant.Id;
        var stored = db.TenantSet.Where(t => t.Id == id)
            .Select(t => new
            {
                t.Modules,
                SettingsId = t.Settings == null ? (Guid?)null : t.Settings.Id,
                ProcessId = t.DefaultProcess == null ? (Guid?)null : t.DefaultProcess.Id,
                PurchaseProcessId = t.DefaultPurchaseProcess == null ? (Guid?)null : t.DefaultPurchaseProcess.Id,
            })
            .FirstOrDefault();
        return stored != null && (stored.Modules ?? "") == (tenant.Modules ?? "")
            && stored.SettingsId == tenant.Settings?.Id && stored.ProcessId == tenant.DefaultProcess?.Id
            && stored.PurchaseProcessId == tenant.DefaultPurchaseProcess?.Id;
    }

    public static bool TenantKeepsDeveloperFields(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        if (tenant == null)
            return false;
        if (TenancyUi.IsDeveloper(ctx))
            return true;
        var id = tenant.Id;
        var stored = db.TenantSet.Where(t => t.Id == id).Select(t => new { t.Code, t.Active }).FirstOrDefault();
        return stored != null && (stored.Code ?? "") == (tenant.Code ?? "") && stored.Active == tenant.Active;
    }

    public static bool TenantCodeIsFree(AppDatabase db, Tenant tenant) => TenantCodeIsFree(db, tenant?.Code, tenant?.Id ?? Guid.Empty);

    public static bool TenantCodeIsFree(AppDatabase db, string code, Guid id)
    {
        code ??= "";
        if (code.Length < 2 || code.Length > 20 || !code.All(c => (c >= 'A' && c <= 'Z') || char.IsDigit(c) || c == '_'))
            return false;
        return !db.TenantSet.Any(t => t.Id != id && t.Code == code);
    }

    public static bool TenantCodeKeptWhileUsed(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return false;
        var id = tenant.Id;
        var storedCode = db.TenantSet.Where(t => t.Id == id).Select(t => t.Code).FirstOrDefault();
        if (storedCode == null || storedCode == (tenant.Code ?? ""))
            return true;
        return !OwnsAnyRecord(db, id);
    }

    private static bool OwnsAnyRecord(AppDatabase db, Guid tenantId)
    {
        foreach (var property in db.GetType().GetProperties())
        {
            var entity = property.PropertyType.IsGenericType ? property.PropertyType.GetGenericArguments().FirstOrDefault() : null;
            if (entity == null || !typeof(ITenantOwned).IsAssignableFrom(entity) || !typeof(IQueryable<>).MakeGenericType(entity).IsAssignableFrom(property.PropertyType))
                continue;
            try
            {

                var x = System.Linq.Expressions.Expression.Parameter(entity, "x");
                var tenantIdOf = System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Property(x, nameof(ITenantOwned.Tenant)), nameof(Tenant.Id));
                var predicate = System.Linq.Expressions.Expression.Lambda(System.Linq.Expressions.Expression.Equal(tenantIdOf, System.Linq.Expressions.Expression.Constant(tenantId)), x);
                var any = typeof(Queryable).GetMethods().First(m => m.Name == nameof(Queryable.Any) && m.GetParameters().Length == 2).MakeGenericMethod(entity);
                if ((bool)any.Invoke(null, new object[] { property.GetValue(db), predicate }))
                    return true;
            }
            catch (Exception ex)
            {
                App.Log.Warning($"TenancyAdmin: the records of {property.Name} could not be counted - the tenant code stays: {(ex.InnerException ?? ex).Message}");
                return true;
            }
        }
        return false;
    }

    public static bool CanSaveTemplate(AppDatabase db, IBusinessContext<UserProfile> ctx, DocumentTemplate template)
    {
        if (template == null)
            return false;
        var id = template.Id;
        var stored = db.DocumentTemplateSet.Any(x => x.Id == id);
        if (stored && !CanChangeTemplateOf(db, ctx, db.DocumentTemplateSet.Where(x => x.Id == id).Select(x => x.Tenant).FirstOrDefault()))
            return false;
        var tenant = template.Tenant ?? (stored ? null : TenantContext.Current(db, ctx));
        return CanChangeTemplateOf(db, ctx, tenant);
    }

    public static bool CanChangeTemplateOf(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant) =>
        tenant != null && TenancyUi.CanManage(db, ctx, tenant);
}
