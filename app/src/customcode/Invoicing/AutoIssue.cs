namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class AutoIssue
{
    public static bool Applies(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null || invoice.Status != OutgoingInvoiceStatus.DRAFT || invoice.IsMined || Held(invoice))
            return false;
        if (invoice.DeliveryNote != null)
            return false;
        var items = invoice.Items.ToList();
        if (items.Count == 0 || !items.All(FromSubscriptionOrOrder))
            return false;

        if (!Requested(invoice) && ServiceManagementService.IsMonthlyDraft(invoice))
            return false;
        return (SwitchedOn(db, SaleOf(invoice)) || Requested(invoice)) && !StandaloneInvoicing.IsZero(invoice);
    }

    public static bool WillIssue(AppDatabase db, SalesOrder order)
    {
        var draft = order?.OutgoingInvoice;
        return draft != null && draft.Status == OutgoingInvoiceStatus.DRAFT && !draft.IsMined
            && draft.Items.Any() && (Requested(draft) || !ServiceManagementService.IsMonthlyDraft(draft))
            && (SwitchedOn(db, order.Sale) || Requested(draft)) && !StandaloneInvoicing.IsZero(draft) && CanGoOn(db, draft);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> RequestedAt = new System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime>();

    public static void Request(OutgoingInvoice invoice)
    {
        if (invoice == null)
            return;
        foreach (var old in RequestedAt.Where(kv => kv.Value < DateTime.Now.AddDays(-1)).Select(kv => kv.Key).ToList())
            RequestedAt.TryRemove(old, out _);
        RequestedAt[invoice.Id] = DateTime.Now;
    }

    public static bool Requested(OutgoingInvoice invoice) => invoice != null && RequestedAt.ContainsKey(invoice.Id);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> HeldAt = new System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime>();

    public static void Hold(OutgoingInvoice invoice)
    {
        if (invoice == null)
            return;
        foreach (var old in HeldAt.Where(kv => kv.Value < DateTime.Now.AddDays(-1)).Select(kv => kv.Key).ToList())
            HeldAt.TryRemove(old, out _);
        HeldAt[invoice.Id] = DateTime.Now;
    }

    public static bool Held(OutgoingInvoice invoice) => invoice != null && HeldAt.ContainsKey(invoice.Id);

    [ThreadStatic] private static Guid? issuingDraft;

    public static bool IssuingBySystem(OutgoingInvoice invoice) => invoice != null && issuingDraft == invoice.Id;

    private static T AsSystem<T>(OutgoingInvoice invoice, Func<T> issue)
    {

        using var origin = Requested(invoice) ? null : Origins.As(Origin.RULE, Origins.AutoIssuing);
        issuingDraft = invoice.Id;
        try { return issue(); }
        finally { issuingDraft = null; }
    }

    public static Func<string, int> HoldFor;

    public static bool TryIssue(AppDatabase db, OutgoingInvoice invoice)
    {
        if (!Applies(db, invoice))
            return false;
        var hold = HoldFor?.Invoke((invoice.Number ?? "") + " " + string.Join(" ", invoice.SaleInvoiceBridges.Select(b => b.Sale?.Customer?.Company?.Email ?? ""))) ?? 0;
        if (hold > 0)
        {
            App.Log.Info($"AutoIssue: holding {invoice.Number} for {hold} ms (a hold the test instance forces)");
            System.Threading.Thread.Sleep(hold);
        }
        var id = invoice.Id;
        if (!db.OutgoingInvoiceSet.Where(i => i.Id == id && i.Status == OutgoingInvoiceStatus.DRAFT).Select(i => i.Id).Any())
        {
            App.Log.Info($"AutoIssue: {invoice.Number} was issued meanwhile by another run.");
            return true;
        }
        var done = IssueClaimed(db, invoice, out var unsaved);
        if (done)
        {

            try { db.SaveChanges(); }
            catch
            {
                NumberSeriesService.GiveBack(unsaved);
                throw;
            }
        }
        return done;
    }

    private static bool IssueClaimed(AppDatabase db, OutgoingInvoice invoice, out NumberSeriesService.Taken unsaved)
    {
        unsaved = null;
        if (OutgoingInvoiceDispatcher.TargetFor(db, invoice).Enabled)
            return HandOverDraft(db, invoice);
        if (FaktAppOnly.SwitchedOn(db, invoice))
        {
            App.Log.Warning($"AutoIssue: draft {invoice.Number} not issued - the invoices of its tenant go through FaktApp only and FaktApp is off for it; it waits for a person.");
            return false;
        }
        NumberSeriesService.Taken took = null;
        try
        {
            var message = AsSystem(invoice, () => StandaloneInvoicing.IssueBySystem(db, invoice, false, out took));
            App.Log.Info($"AutoIssue: {message}");
        }
        catch (Exception ex)
        {

            App.Log.Error($"AutoIssue: draft {invoice.Number} not issued - it waits for a person: {(ex.InnerException ?? ex).Message}", ex);
            return false;
        }

        unsaved = took;
        try { App.Log.Info($"AutoIssue: {invoice.Number} - {InvoiceMails.Queue(db, invoice).Answer}"); }
        catch (Exception ex) { App.Log.Warning($"AutoIssue: {invoice.Number} issued, its mail was not queued: {(ex.InnerException ?? ex).Message}"); }
        return true;
    }

    private static bool HandOverDraft(AppDatabase db, OutgoingInvoice invoice)
    {
        try
        {
            OutgoingInvoiceDispatcher.HandOverDraft(invoice, db);
        }

        catch (OutgoingInvoiceDispatcher.TakeoverFailed) { throw; }
        catch (Exception ex)
        {
            App.Log.Error($"AutoIssue: draft {invoice.Number} not handed over to FaktApp - it waits for a person: {(ex.InnerException ?? ex).Message}", ex);
            return false;
        }
        AsSystem(invoice, () => { IssueHandedOver(db, invoice); return true; });
        App.Log.Info($"AutoIssue: {invoice.Number} handed over to FaktApp as its draft {invoice.FaktAppID} - ISSUED in FlowERP, FaktApp issues and sends it.");
        return true;
    }

    public static void IssueHandedOver(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null || invoice.Status != OutgoingInvoiceStatus.DRAFT || string.IsNullOrEmpty(invoice.FaktAppID) || invoice.FaktAppID == FaktAppHandoff.ImportedMarker)
            return;
        if (string.IsNullOrWhiteSpace(invoice.Number))
            NumberSeriesService.Assign(db, invoice);
        if (invoice.IssueDate == null || invoice.IssueDate.Value.Year < 2000) invoice.IssueDate = DateTime.Today;
        if (invoice.TaxPointDate.Year < 2000) invoice.TaxPointDate = invoice.IssueDate.Value;
        if (invoice.DueDate.Year < 2000) invoice.DueDate = invoice.IssueDate.Value.AddDays(14);
        invoice.Status = OutgoingInvoiceStatus.ISSUED;
    }

    public static void OnEnterIssued(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null || !string.IsNullOrEmpty(invoice.FaktAppID))
            return;
        if (!OutgoingInvoiceDispatcher.TargetFor(db, invoice).Enabled)
            return;
        try
        {
            OutgoingInvoiceDispatcher.HandOverIssued(invoice, db);
        }

        catch (OutgoingInvoiceDispatcher.TakeoverFailed) { throw; }
        catch (Exception ex)
        {

            if (ex is OutgoingInvoiceDispatcher.NotIssuedInFaktApp unconfirmed && !unconfirmed.Confirmed)
            {
                App.Log.Warning($"AutoIssue: {invoice.Number} stays a draft - its issue in FaktApp is not confirmed: {unconfirmed.Message}");
                throw new BusinessException(unconfirmed.Message);
            }
            var detail = FaktAppShortList.Detail(ex);
            App.Log.Warning($"AutoIssue: {invoice.Number} not issued - FaktApp did not take it: {detail}");
            throw new BusinessException(string.Format(App.Translations.MsgFaktAppDidNotTake, invoice.Number, detail));
        }
        if (string.IsNullOrEmpty(invoice.FaktAppID))
            throw new BusinessException(string.Format(App.Translations.MsgFaktAppNoId, invoice.Number));

        FaktAppCallback.HandedOverInThisSave(invoice);
        App.Log.Info($"AutoIssue: {invoice.Number} issued in FlowERP and handed to FaktApp issued ({invoice.FaktAppID}).");
    }

    private static bool CanGoOn(AppDatabase db, OutgoingInvoice invoice) =>
        OutgoingInvoiceDispatcher.TargetFor(db, invoice).Enabled || !FaktAppOnly.SwitchedOn(db, invoice);

    public static bool SwitchedOn(AppDatabase db, Sale sale)
    {
        if (sale == null)
            return false;
        var tenantDefault = InvoicingSettingsQuery.GetDefaultSettings(db, sale.Tenant);
        return tenantDefault != null && tenantDefault.AutoIssueInvoices;
    }

    private static bool FromSubscriptionOrOrder(OutgoingInvoiceItem item) =>
        item.SalesSubscription != null || (item.SalesOrderItems != null && item.SalesOrderItems.Any());

    private static Sale SaleOf(OutgoingInvoice invoice) =>
        invoice.SaleInvoiceBridges.Select(b => b.Sale).FirstOrDefault(s => s != null)
        ?? invoice.SaleOrders.Select(o => o.Sale).FirstOrDefault(s => s != null);
}
