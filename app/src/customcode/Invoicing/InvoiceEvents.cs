namespace FlowERP;

using System;

public static class InvoiceEvents
{

    public static Func<string, int> HoldFor;

    public static void OnCreated(AppDatabase db, OutgoingInvoice outgoingInvoice)
    {
        var hold = HoldFor?.Invoke(StandaloneInvoicing.HoldKey(outgoingInvoice)) ?? 0;
        if (hold > 0)
        {
            App.Log.Info($"[InvoiceEvents] holding the Created event of invoice {outgoingInvoice?.Id} for {hold} ms (a hold the test instance forces)");
            System.Threading.Thread.Sleep(hold);
        }

        if (!outgoingInvoice.IsMined) NumberSeriesService.AssignAndSave(db, outgoingInvoice);

        if (AutoIssue.TryIssue(db, outgoingInvoice)) return;

        ActivityEngine.OnInvoiceCreated(db, outgoingInvoice);

        var settings = TenantSettings.Of(db, outgoingInvoice);

        var stockRelatedInvoice = outgoingInvoice.DeliveryNote?.StockIssue?.Order != null;
        if (stockRelatedInvoice)
        {
            var deliveryNote = outgoingInvoice.DeliveryNote!;
            var order = deliveryNote.StockIssue.Order;
            GenerateSaleDocumentPDF.DeliveryNoteDocumentGenerate(db, deliveryNote);
            GenerateSaleDocumentPDF.OrderDocumentGenerate(db, order);

            Mailer.SendOrderConfirmedWithInvoice(db, settings, order, outgoingInvoice);
        }

        FaktAppHandoff.Dispatch(db, outgoingInvoice);
    }
}
