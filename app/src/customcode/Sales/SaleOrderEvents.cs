namespace FlowERP;

using System;
using System.Linq;

public static class SaleOrderEvents
{

    public static void OnStateChanged(AppDatabase db, SalesOrder order)
    {
        if (order == null)
            return;

        order.DateModified = DateTime.Now;
        if (order.Sale != null)
            order.Sale.DateModified = DateTime.Now;

        if (order.Status == SalesOrderStatus.PROCESSED)
            ServiceManagementService.InvoiceOrderServices(db, order, completed: true);

        if (order.Status == SalesOrderStatus.CONFIRMED)
            PartnerEvents.OnOrderConfirmed(db, order);

        if (CaseState.Handles(order.Sale))
            CaseState.Sync(order.Sale);
    }

    public static void OnOfferStateChanged(AppDatabase db, SalesOffer offer)
    {
        if (offer == null)
            return;
        offer.DateModified = DateTime.Now;
        if (offer.Sale != null)
            offer.Sale.DateModified = DateTime.Now;

        if (offer.Status != SalesOfferStatus.CONFIRMED)
            PartnerEvents.OnOfferDecided(db, offer);
    }

    public static void OnInvoiceStateChanged(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null)
            return;
        var sales = invoice.SaleInvoiceBridges.Select(b => b.Sale).Where(s => s != null).Distinct().ToList();
        foreach (var sale in sales)
        {

            if (CaseState.Handles(sale))
            {
                CaseState.Sync(sale);
                continue;
            }
            var invoices = sale.SaleInvoiceBridges.Select(b => b.OutgoingInvoice)
                .Where(i => i != null && i.Status != OutgoingInvoiceStatus.CANCELLED).Distinct().ToList();
            if (invoices.Count == 0)
                continue;
            var subscriptionRuns = sale.Subscriptions.Any(s => s.ValidTo == null || s.ValidTo >= DateTime.Today);
            if (invoices.All(i => i.Status == OutgoingInvoiceStatus.PAID) && !subscriptionRuns)
                Move(sale, SaleStatus.PAID);
            else if (invoices.Any(i => i.Status != OutgoingInvoiceStatus.DRAFT))
            {
                if (!Move(sale, SaleStatus.INVOICED))
                    Move(sale, SaleStatus.IN_TRANSIT_INVOICED);
            }
        }
    }

    public static bool Move(Sale sale, SaleStatus status)
    {
        if (sale == null || status == null)
            return false;
        if (sale.Status == status)
            return true;
        if (!sale.CanChangeState(status))
        {
            App.Log.Info($"[Sale] {sale.RunningNumber}: {sale.Status?.Code} -> {status.Code} has no transition, left as it is.");
            return false;
        }
        sale.Status = status;
        sale.DateModified = DateTime.Now;
        return true;
    }

    private static readonly DateTime NoDate = new DateTime(2000, 1, 1);

    public const string NightJob = "expire-offers";

    public static string NightExpire(AppDatabase db, Tenant company) =>
        $"{ExpireOffers(db, company, DateTime.Today)} offer(s) expired";

    public static int ExpireOffers(AppDatabase db, Tenant company, DateTime today)
    {
        var expired = Scope.OfTenant(db, company, db.SalesOfferSet)
            .Where(o => o.Status == SalesOfferStatus.SENT && o.ValidUntil > NoDate && o.ValidUntil < today.Date)
            .ToList();
        foreach (var offer in expired)
        {
            offer.Status = SalesOfferStatus.EXPIRED;
            offer.DateModified = DateTime.Now;
            if (offer.Sale != null)
                offer.Sale.DateModified = DateTime.Now;
            PartnerEvents.OnOfferDecided(db, offer);
        }
        if (expired.Count > 0)
            App.Log.Info($"Offers expired: {string.Join(", ", expired.Select(o => o.Number))}.");
        return expired.Count;
    }
}
