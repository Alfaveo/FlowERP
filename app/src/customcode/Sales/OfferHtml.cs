namespace FlowERP;

using System;
using System.Linq;

public static class OfferHtml
{
    public const string KindOfferEmail = "OFFER_EMAIL";

    public static byte[] Pdf(InvoiceDocument d)
    {
        try
        {
            return App.Tools.Pdf.GenerateFromHtml(d.Html(forPdf: true), orientation: PdfTool.Orientation.Portrait);
        }
        catch (Exception ex) when (InvoicePdf.Fallback != null)
        {
            App.Log.Warning($"OfferHtml: the PDF conversion failed for {d.Number} - the test writer renders it ({ex.Message}).");
            return InvoicePdf.Fallback(d);
        }
    }

    public static string PdfName(InvoiceDocument d) => (d.L("title_offer").Replace(" ", "_") + "_" + d.Number).Replace("/", "-") + ".pdf";

    public static (string Subject, string Html) Mail(AppDatabase db, SalesOffer offer, InvoiceDocument d)
    {
        var link = PublicLinks.OfferUrl(db, offer, modal: false);
        var template = InvoiceDocument.Template(db, offer.Tenant ?? offer.Sale?.Tenant, KindOfferEmail, d.Language);
        return Compose(d, link, template?.EmailSubject, !string.IsNullOrWhiteSpace(template?.EmailBody) ? InvoiceDocument.StripMarkdown(template.EmailBody) : null);
    }

    public static (string Subject, string Html) Compose(InvoiceDocument d, string link, string subjectText = null, string bodyText = null)
    {
        var subject = d.FillOffer(!string.IsNullOrWhiteSpace(subjectText) ? subjectText : d.L("offer_email_subject"), link);
        var body = d.FillOffer(!string.IsNullOrWhiteSpace(bodyText) ? bodyText : d.L("offer_email_body"), link);
        if (!body.Contains("{summary}")) body += "\n\n{summary}";
        if (!body.Contains("{button}")) body += "\n\n{button}";
        var paragraphs = body.Split(new[] { "\n\n" }, StringSplitOptions.None).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        return (subject, AppTemplates.Documents.OfferMail.Render(new OfferMailModel(d, link, paragraphs)));
    }

    public static string Page(AppDatabase db, SalesOffer offer) => AppTemplates.Documents.OfferPublicPage.Render(PageModel(db, offer));

    public static OfferPageModel PageModel(AppDatabase db, SalesOffer offer)
    {
        var d = InvoiceDocument.ForOffer(db, offer);
        var status = offer.Status;
        var comment = OfferResponse.CommentOf(offer);
        if (status == SalesOfferStatus.CONFIRMED) return new OfferPageModel(d, d.L("offer_confirmed"), "#166534", "#dcfce7", comment);
        if (status == SalesOfferStatus.DECLINED) return new OfferPageModel(d, d.L("offer_declined"), "#374151", "#f3f4f6", comment);
        if (status == SalesOfferStatus.SENT) return new OfferPageModel(d, d.L("offer_page_intro"), "#1e3a8a", "#eef2ff", comment);
        return new OfferPageModel(d, d.FillOffer(d.L("offer_closed"), status: status?.Name ?? ""), "#92400e", "#fef3c7", comment);
    }
}
