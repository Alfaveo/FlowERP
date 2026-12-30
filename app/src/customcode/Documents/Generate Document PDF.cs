namespace FlowERP;

public class GenerateSaleDocumentPDF
{
    public static void OrderDocumentGenerate(AppDatabase db, SalesOrder order)
    {
        var pdfHtml = OrderDocuments.Confirmed(db, order);

        string fileName = $"Order_Summary_{order.Number}.pdf";
        var pdfBytes = InvoicePdf.FromHtml(pdfHtml, order.Number);

        order.Document.AddRevision(fileName, pdfBytes);
    }

    public static void DeliveryNoteDocumentGenerate(AppDatabase db, SalesDeliveryNote deliveryNote)
    {
        var pdfHtml = OrderDocuments.DeliveryNote(db, deliveryNote);

        string fileName = $"Delivery_Note_{deliveryNote.Number}.pdf";
        var pdfBytes = InvoicePdf.FromHtml(pdfHtml, deliveryNote.Number);

        deliveryNote.Document.AddRevision(fileName, pdfBytes);
    }
}
