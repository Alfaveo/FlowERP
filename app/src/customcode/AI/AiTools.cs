namespace FlowERP;

using System;
using System.Linq;

public static class AiTools
{

    public static bool CanRead(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var user = TenantContext.UserOf(ctx);
        if (user == null || TenantContext.IsTechnical(user))
            return false;
        return TenantContext.Current(db, ctx) != null;
    }

    public static bool CanEdit(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!CanRead(db, ctx))
            return false;
        var membership = TenantContext.Membership(db, ctx, TenantContext.Current(db, ctx));
        var role = membership?.Role?.Code;
        return membership != null && role != TenantRole.READONLY.Code && role != TenantRole.EXTERNAL.Code;
    }

    public static bool CanChange(AppDatabase db, IBusinessContext<UserProfile> ctx, params object[] records) =>
        CanEdit(db, ctx) && Scope.CanChange(db, ctx, records);

    public static bool Can(AppDatabase db, IBusinessContext<UserProfile> ctx, Permission permission) =>
        CanEdit(db, ctx) && Access.Can(ctx, db, permission);

    public static bool CanChangeOffer(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOffer offer) =>
        offer != null && offer.Status == SalesOfferStatus.NEW && CanChange(db, ctx, offer);

    public static bool CanSaveSale(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        if (sale == null || !CanChange(db, ctx, sale))
            return false;
        var id = sale.Id;
        var storedProcess = db.SaleSet.Where(s => s.Id == id).Select(s => s.Process == null ? (Guid?)null : s.Process.Id).FirstOrDefault();
        var process = sale.Process?.Id;
        return process == null || process == storedProcess || ProcessUi.SaleProcesses(db.ProcessSet, db, ctx).Any(p => p.Id == process);
    }

    public static bool CanSaveSubscription(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesSubscription s) =>
        s != null && CanChange(db, ctx, s)
        && (!s.LastDayOfMonth || s.Service?.BillingFrequency != BillingFrequency.MONTHLY || s.NextBilling == null
            || s.NextBilling.Value.Day == DateTime.DaysInMonth(s.NextBilling.Value.Year, s.NextBilling.Value.Month));
}
