namespace FlowERP;

using System;
using System.Linq;

public static class PurposesUi
{

    public static bool CanSee(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Access.Can(ctx, db, Permission.CostsView) || Access.Can(ctx, db, Permission.TenantManage);

    public static bool CanManage(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Access.Can(ctx, db, Permission.TenantManage) && Access.CanWrite(ctx, db);

    public static IQueryable<Purpose> Parents(IQueryable<Purpose> scoped, Purpose purpose)
    {
        var product = PurposeKind.INTERNAL_PRODUCT.Code;
        var id = purpose?.Id ?? Guid.Empty;
        var current = purpose?.Parent?.Id ?? Guid.Empty;
        return scoped.Where(p => p.Parent == null && p.Kind != null && p.Kind.Code == product && p.Id != id && (p.Active || p.Id == current))
            .OrderBy(p => p.Name);
    }

    public static IQueryable<Purpose> Defaults(IQueryable<Purpose> scoped, CostCategory category, bool canSee)
    {
        if (!canSee)
            return scoped.Where(p => false);
        var current = category?.DefaultPurpose?.Id ?? Guid.Empty;
        return scoped.Where(p => p.Active || p.Id == current).OrderBy(p => p.Name);
    }

    public static bool HasPurposes(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        CanSee(db, ctx) && Scope.Of(db, ctx, db.PurposeSet).Any();

    public static bool HasOwnCases(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = TenantContext.Current(db, ctx);
        return tenant != null && CanSee(db, ctx) && OwnCasePurposes.Candidates(db, tenant).Count > 0;
    }

    public static string CategoryLabel(CostCategory category)
    {
        if (category == null) return "";
        var notes = new System.Collections.Generic.List<string>();
        if (category.Recurring) notes.Add(App.Translations.PurposesCategoryRecurring);
        if (category.DefaultPurpose != null) notes.Add(string.Format(App.Translations.PurposesCategoryDefault, category.DefaultPurpose.Name));
        if (category.Archived) notes.Add(App.Translations.PurposesCategoryArchived);
        return notes.Count == 0 ? category.Name : category.Name + " (" + string.Join(", ", notes) + ")";
    }

    public static bool InUse(AppDatabase db, Purpose purpose) => purpose != null && purpose.Id != Guid.Empty && !CostPurposes.Unused(db, purpose);
}
