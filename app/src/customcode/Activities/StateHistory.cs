namespace FlowERP;

using System;

public static class StateHistory
{

    public static void Record<T>(AppDatabase db, IBusinessContext<UserProfile> ctx, T record, string fromState, string toState) where T : class, IEntity
    {
        if (record == null || string.IsNullOrEmpty(fromState) || fromState == toState)
            return;
        var tenant = TenantOf(record);
        if (tenant == null)
        {
            App.Log.Info($"[Journal] {typeof(T).Name} {record.Id}: {fromState} -> {toState} has no tenant, no state entry written.");
            return;
        }
        var user = TenantContext.UserOf(ctx);

        var (origin, scopeActor) = Origins.Of(ctx);

        var customer = origin?.Code == Origin.INTEGRATION.Code && TenantContext.IsPublic(user);
        Journal.AppendState(db, tenant, record, fromState, toState, new JournalEntry
        {
            User = customer ? null : user,

            Actor = customer ? JournalUi.ActorCustomer
                : !string.IsNullOrEmpty(scopeActor) ? scopeActor
                : user != null && TenantContext.IsTechnical(user) ? Origins.ActorOf(user) : user?.Name ?? "",
            Origin = origin,
            Area = AreaOf(record),
            RecordLabel = LabelOf(record) ?? "",
            Correction = customer ? CustomerCorrection(record, toState) : "",
        });
    }

    private static string CustomerCorrection(object record, string toState)
    {
        if (!(record is SalesOffer))
            return "";
        if (toState == SalesOfferStatus.CONFIRMED.Code)
            return App.Translations.MsgJournalCorrectionOfferConfirmed;
        if (toState == SalesOfferStatus.DECLINED.Code)
            return App.Translations.MsgJournalCorrectionOfferDeclined;
        return "";
    }

    private static Tenant TenantOf(object record) => record is ITenantOwned owned ? owned.Tenant : record is Contact contact ? contact.Company?.Tenant : null;

    private static Area AreaOf(object record)
    {
        switch (record)
        {
            case OutgoingInvoice _: return Area.INVOICING;
            case SalesOrder _:
            case SalesDeliveryNote _: return Area.ORDERS;
            case Purchase _:
            case PurchaseOrder _:
            case PurchaseDeliveryNote _: return Area.COSTS;
            case Activity a: return a.Area ?? Area.NONE;
            case Sale _:
            case SalesEnquiry _:
            case SalesOffer _:
            case CustomerItemPriceList _:
            case Contact _: return Area.SALES;
            default: return Area.NONE;
        }
    }

    private static string LabelOf(object record)
    {
        switch (record)
        {
            case OutgoingInvoice i: return i.Number;
            case Sale s: return s.RunningNumber;
            case SalesEnquiry e: return e.Number;
            case SalesOffer o: return o.Number;
            case SalesOrder o: return o.Number;
            case SalesDeliveryNote d: return d.Number;
            case Purchase p: return p.RunningNumber;
            case PurchaseOrder o: return o.Number;
            case PurchaseDeliveryNote d: return d.Number;
            case CustomerItemPriceList l: return l.Name;
            case Contact c: return c.Name;
            case Activity a: return a.Name;
            default: return "";
        }
    }
}
