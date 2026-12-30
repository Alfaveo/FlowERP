namespace FlowERP;

using System;
using System.Linq;

public static class AiAreaTools
{

    public static bool Reports(AppDatabase db, IBusinessContext<UserProfile> ctx) => AiTools.CanRead(db, ctx) && FinanceQuery.CanSee(db, ctx);

    public static bool Costs(AppDatabase db, IBusinessContext<UserProfile> ctx) => AiTools.CanRead(db, ctx) && Access.Can(ctx, db, Permission.CostsView);

    public static bool Hr(AppDatabase db, IBusinessContext<UserProfile> ctx) => AiTools.CanRead(db, ctx) && People.CanView(db, ctx);

    public static bool Settings(AppDatabase db, IBusinessContext<UserProfile> ctx) => AiTools.CanRead(db, ctx) && TenancyUi.CanOpenSettings(db, ctx);

    public static bool Integrations(AppDatabase db, IBusinessContext<UserProfile> ctx) => AiTools.Can(db, ctx, Permission.IntegrationsManage);

    public static IQueryable<TenantIntegration> TenantIntegrations(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<TenantIntegration> set) =>
        Integrations(db, ctx) ? Scope.OwnedBy(TenantContext.Current(db, ctx), set, x => x.Tenant) : set.Where(x => false);

    public static IQueryable<T> If<T>(bool right, AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<T> set) where T : class, ITenantOwned =>
        right ? Scope.Of(db, ctx, set) : set.Where(x => false);

    public static IQueryable<PurchaseEnquiryItem> PurchaseEnquiryItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<PurchaseEnquiryItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.Enquiry.Tenant == t);
    }

    public static IQueryable<PurchaseOfferItem> PurchaseOfferItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<PurchaseOfferItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.PurchaseOffer.Tenant == t);
    }

    public static IQueryable<PurchaseOrderItem> PurchaseOrderItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<PurchaseOrderItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.Order.Tenant == t);
    }

    public static IQueryable<PurchaseDeliveryNoteItem> PurchaseDeliveryNoteItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<PurchaseDeliveryNoteItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.DeliveryNote.Tenant == t);
    }

    public static IQueryable<CreditNoteItem> CreditNoteItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<CreditNoteItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.CreditNote.Tenant == t);
    }

    public static IQueryable<FinanceItem> FinanceItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<FinanceItem> set)
    {
        var scoped = If(Reports(db, ctx), db, ctx, set);
        if (People.CanView(db, ctx)) return scoped;
        return scoped.Where(i => i.Person == null && i.Method != FinanceMethod.HIRE && i.Kind != FinanceEntryKind.LABOUR);
    }

    public static IQueryable<FinanceEntry> FinanceEntries(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<FinanceEntry> set)
    {
        var scoped = If(Reports(db, ctx), db, ctx, set);
        if (People.CanView(db, ctx)) return scoped;
        return scoped.Where(e => e.Kind != FinanceEntryKind.LABOUR
            && (e.PlanItem == null || (e.PlanItem.Person == null && e.PlanItem.Method != FinanceMethod.HIRE)));
    }

    public static IQueryable<BankMovement> BankMovements(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<BankMovement> set)
    {
        var scoped = If(Reports(db, ctx), db, ctx, set);
        if (People.CanView(db, ctx)) return scoped;
        return scoped.Where(m => m.Class == null || (m.Class != FinanceBank.Salary && m.Class != FinanceBank.Owner));
    }

    public static IQueryable<Tenant> CurrentTenant(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Tenant> set)
    {
        var t = TenantContext.Current(db, ctx);
        if (t == null) return set.Where(x => false);
        var id = t.Id;
        return set.Where(x => x.Id == id);
    }

    public static IQueryable<Settings> CompanySettings(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Settings> set)
    {
        var settings = Settings(db, ctx) ? TenantSettings.Of(db, ctx) : null;
        if (settings == null) return set.Where(s => false);
        var id = settings.Id;
        return set.Where(s => s.Id == id);
    }

    public static IQueryable<NumberSeries> NumberSeries(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<NumberSeries> set) =>
        Settings(db, ctx) ? Scope.OwnedBy(TenantContext.Current(db, ctx), set, n => n.Tenant) : set.Where(n => false);
}
