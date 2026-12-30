namespace FlowERP;

using System.Linq;

public static class ServiceArchive
{

    public static IQueryable<Service> Offered(IQueryable<Service> set)
    {
        var today = Clock.Today;
        return set.Where(s => !s.Archived && (s.ValidFrom == null || s.ValidFrom <= today) && (s.ValidTo == null || s.ValidTo >= today));
    }

    public static bool DatesInOrder(Service service) =>
        service == null || service.ValidFrom == null || service.ValidTo == null || service.ValidTo.Value.Date >= service.ValidFrom.Value.Date;

    public static bool IsUsed(AppDatabase db, Service service)
    {
        if (service == null || service.Id == System.Guid.Empty)
            return false;
        return db.SalesOrderItemSet.Any(x => x.Service == service)
            || db.SalesOfferItemSet.Any(x => x.Service == service)
            || db.SalesEnquiryItemSet.Any(x => x.Service == service)
            || db.SalesDeliveryNoteItemSet.Any(x => x.Service == service)
            || db.OutgoingInvoiceItemSet.Any(x => x.Service == service)
            || db.SalesSubscriptionSet.Any(x => x.Service == service || x.OverflowService == service)
            || db.CustomerServicePriceListItemSet.Any(x => x.Service == service)
            || db.PriceListItemSet.Any(x => x.Service == service)
            || db.CustomerIndividualPriceSet.Any(x => x.Service == service)
            || db.PurchaseOrderItemSet.Any(x => x.Service == service)
            || db.PurchaseOfferItemSet.Any(x => x.Service == service)
            || db.PurchaseEnquiryItemSet.Any(x => x.Service == service)
            || db.PurchaseDeliveryNoteItemSet.Any(x => x.Service == service)
            || db.IncomingInvoiceItemSet.Any(x => x.Service == service)
            || db.FinanceEntrySet.Any(x => x.Service == service)
            || db.SaleBuilderItemSet.Any(x => x.Service == service);
    }

    public static bool CanDelete(AppDatabase db, IBusinessContext<UserProfile> ctx, Service service) =>
        Scope.CanDelete(db, ctx, service) && !IsUsed(db, service);
}
