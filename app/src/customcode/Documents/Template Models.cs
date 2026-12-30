namespace FlowERP;

public record OrderDocumentModel
(
    AppDatabase db,
    SalesOrder order
);
public record DeliveryNoteDocumentModel
(
    AppDatabase db,
    SalesDeliveryNote deliveryNote
);

public sealed record DocumentHtmlModel(InvoiceDocument Doc, bool ForPdf = false);

public sealed record DocumentLineModel(InvoiceDocument Doc, InvoiceDocument.Line Line, string Price);

public sealed record OfferPageModel(InvoiceDocument Doc, string Text, string Color, string Background, string Comment);

public sealed record OfferMailModel(InvoiceDocument Doc, string Link, IReadOnlyList<string> Paragraphs);

public sealed record InvoiceMailModel(IReadOnlyList<string> Paragraphs, string Link);

public static class DocumentHtml
{
    public static HtmlString E(string text) => new HtmlString(System.Net.WebUtility.HtmlEncode(text ?? ""));
}
