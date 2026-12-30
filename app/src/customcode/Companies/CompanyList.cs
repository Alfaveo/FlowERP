namespace FlowERP;

using System.Linq;

public static class CompanyList
{

    public const string ChipAll = "all";
    public const string ChipCustomers = "customers";
    public const string ChipSuppliers = "suppliers";
    public const string ChipApproval = "approval";
    public const string ChipInactive = "inactive";

    public static IQueryable<Company> ByChip(IQueryable<Company> set, AppDatabase db, IBusinessContext<UserProfile> ctx, string chip)
    {
        var query = Scope.Of(db, ctx, set);
        switch (Code(chip))
        {

            case ChipCustomers: return query.Where(c => c.Customer != null && c.CustomerActive);
            case ChipSuppliers: return query.Where(c => c.Supplier != null && c.SupplierActive);
            case ChipApproval: return query.Where(c => c.ReviewStatus == ReviewStatus.IS_UNKNOWN);
            case ChipInactive: return query.Where(c => (c.Customer != null && !c.CustomerActive) || (c.Supplier != null && !c.SupplierActive));
            default: return query;
        }
    }

    public static int Count(AppDatabase db, IBusinessContext<UserProfile> ctx, string chip) => ByChip(db.CompanySet, db, ctx, chip).Count();

    public static string Title(AppDatabase db, IBusinessContext<UserProfile> ctx, string chip) => string.Format(App.Translations.CompanyListTitle, Count(db, ctx, chip));

    public static string Chip(AppDatabase db, IBusinessContext<UserProfile> ctx, string chip)
    {
        var label = Code(chip) switch
        {
            ChipCustomers => App.Translations.CompanyListChipCustomers,
            ChipSuppliers => App.Translations.CompanyListChipSuppliers,
            ChipApproval => App.Translations.CompanyListChipApproval,
            ChipInactive => App.Translations.CompanyListChipInactive,
            _ => App.Translations.CompanyListChipAll,
        };
        return string.Format(label, Count(db, ctx, chip));
    }

    public static string Chip(AppDatabase db, IBusinessContext<UserProfile> ctx, string chosen, string chip, bool asChosen) =>
        Is(chosen, chip) == asChosen ? Chip(db, ctx, chip) : "";

    public static bool Is(string chosen, string chip) => Code(chosen) == Code(chip);

    private static string Code(string chip) => string.IsNullOrEmpty(chip) ? ChipAll : chip;

    public static bool ShowsSuppliers(AppDatabase db, IBusinessContext<UserProfile> ctx) => TenantModules.MenuShows(db, ctx, TenantModules.Purchase);

    public static bool ShowsApproval(AppDatabase db, IBusinessContext<UserProfile> ctx, string chosen) => Is(chosen, ChipApproval) || Count(db, ctx, ChipApproval) > 0;

    public static bool ShowsInactive(AppDatabase db, IBusinessContext<UserProfile> ctx, string chosen) => Is(chosen, ChipInactive) || Count(db, ctx, ChipInactive) > 0;

    public static bool MayCreate(AppDatabase db, IBusinessContext<UserProfile> ctx) => Access.CanWrite(ctx, db);

    public static bool OffersBatchApprove(AppDatabase db, IBusinessContext<UserProfile> ctx, string chosen) => Is(chosen, ChipApproval) && Access.CanWrite(ctx, db);
}
