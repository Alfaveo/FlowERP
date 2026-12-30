namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class CaseState
{
    private static IEnumerable<T> Safe<T>(IEnumerable<T> items) => ProcessQuery.Safe(items);

    public static bool Handles(Sale sale) => sale?.Process != null && !ProcessQuery.IsKind(sale.Process, ProcessKind.GOODS);

    private static bool Is(SaleStatus a, SaleStatus b) => a != null && b != null && a.Code == b.Code;

    private static List<OutgoingInvoice> Invoices(Sale sale) => Safe(sale.SaleInvoiceBridges).Select(b => b.OutgoingInvoice)
        .Where(i => i != null && i.Status != OutgoingInvoiceStatus.CANCELLED).Distinct().ToList();

    public static SaleStatus Target(Sale sale)
    {
        if (sale == null || sale.Status == null || Is(sale.Status, SaleStatus.CANCELED) || Is(sale.Status, SaleStatus.DONE))
            return null;
        var orders = Safe(sale.Orders).Where(o => o.Status != SalesOrderStatus.CANCELLED && o.Status != SalesOrderStatus.DECLINED).ToList();
        var confirmed = orders.Any(o => o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.PROCESSED || o.Status == SalesOrderStatus.AWAITING_STOCK)
            || Safe(sale.Subscriptions).Any();
        var invoices = Invoices(sale);
        if (!confirmed && invoices.Count == 0)
        {

            if (Is(sale.Status, SaleStatus.NEW) && Safe(sale.Offers).Any(o => o.Status == SalesOfferStatus.SENT))
                return SaleStatus.OFFER_SENT;
            return null;
        }
        var running = Safe(sale.Subscriptions).Any(s => CaseLines.Active(s));

        var open = CaseLines.UninvoicedAmount(null, sale) > 0m || invoices.Any(i => i.Status == OutgoingInvoiceStatus.DRAFT);
        if (running || open)
            return SaleStatus.ORDER_READY;
        var issued = invoices.Where(i => i.Status != OutgoingInvoiceStatus.DRAFT).ToList();
        if (issued.Count == 0)
            return SaleStatus.ORDER_READY;
        return issued.All(i => i.Status == OutgoingInvoiceStatus.PAID) ? SaleStatus.PAID : SaleStatus.INVOICED;
    }

    public static string Sync(Sale sale)
    {
        if (!Handles(sale))
            return "";
        try
        {
            var target = Target(sale);
            if (target == null || Is(sale.Status, target))
                return "";
            var from = sale.Status?.Code;
            if (MoveAlong(sale, target))
            {
                App.Log.Info($"[Process] case {sale.RunningNumber}: {from} -> {target.Code} (follows its lines, subscriptions and invoices).");
                return $"{from} -> {target.Code}";
            }
            App.Log.Info($"[Process] case {sale.RunningNumber}: belongs in {target.Code}, the state machine has no way from {from}.");
            return "";
        }
        catch (Exception ex)
        {

            App.Log.Warning($"[Process] case {sale?.RunningNumber}: state not synced - {ex.Message}");
            return "";
        }
    }

    public static void Sync(IEnumerable<Sale> sales)
    {
        foreach (var sale in sales.Where(s => s != null).Distinct())
            Sync(sale);
    }

    private static bool MoveAlong(Sale sale, SaleStatus target)
    {
        if (SaleOrderEvents.Move(sale, target))
            return true;
        foreach (var via in new[] { new[] { SaleStatus.ORDER_READY }, new[] { SaleStatus.INVOICED }, new[] { SaleStatus.ORDER_READY, SaleStatus.INVOICED } })
        {
            if (!via.All(v => sale.CanChangeState(v) || Is(sale.Status, v)))
                continue;
            var start = sale.Status;
            var ok = true;
            foreach (var v in via) ok = ok && SaleOrderEvents.Move(sale, v);
            if (ok && SaleOrderEvents.Move(sale, target))
                return true;
            if (!Is(sale.Status, start) && sale.CanChangeState(start)) SaleOrderEvents.Move(sale, start);
        }
        return false;
    }

    public static int SyncEndedSubscriptions(AppDatabase db, DateTime today, Tenant company)
    {
        var since = today.AddDays(-7);
        var sales = Scope.OfTenant(db, company, db.SaleSet)
            .Where(s => s.Subscriptions.Any(x => x.ValidTo != null && x.ValidTo < today && x.ValidTo >= since)).ToList();
        return sales.Count(s => Sync(s).Length > 0);
    }

    public static bool CanReopen(Sale sale) => sale != null && (Is(sale.Status, SaleStatus.DONE) || Is(sale.Status, SaleStatus.CANCELED));

    public static string Reopen(Sale sale)
    {
        if (!CanReopen(sale))
            throw new BusinessException(App.Translations.MsgCaseReopenOnlyClosed);
        var to = Is(sale.Status, SaleStatus.DONE) ? SaleStatus.ORDER_READY : SaleStatus.NEW;
        if (!SaleOrderEvents.Move(sale, to))
            throw new BusinessException(string.Format(App.Translations.MsgCaseNoStateTransition, sale.Status?.Name, to.Name));
        Sync(sale);
        return string.Format(App.Translations.MsgCaseReopened, sale.Status?.Name);
    }
}
