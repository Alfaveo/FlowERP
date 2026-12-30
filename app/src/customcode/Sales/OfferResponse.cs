namespace FlowERP;

using System;
using System.Linq;

public static class OfferResponse
{
    private const string Marker = "offer-decision:";

    [ThreadStatic] private static Tuple<Guid, string> deciding;

    public static RedirectResult Confirm(AppDatabase db, SalesOffer offer, string token, string comment) =>
        Decide(db, offer, token, comment, SalesOfferStatus.CONFIRMED);

    public static RedirectResult Decline(AppDatabase db, SalesOffer offer, string token, string comment) =>
        Decide(db, offer, token, comment, SalesOfferStatus.DECLINED);

    private static RedirectResult Decide(AppDatabase db, SalesOffer offer, string token, string comment, SalesOfferStatus decision)
    {
        PublicLinks.Require(db, offer, token);
        if (offer.Status != SalesOfferStatus.SENT)
            throw new BusinessException("This offer has already been answered or is no longer open.");
        var text = InvoiceDocument.HtmlToText(comment);

        db.CommunicationSet.Add(new Communication
        {
            CommunicationDirection = CommunicationDirection.INCOMING,
            SalesOffer = offer,
            Customer = offer.Sale?.Customer,
            EmailFrom = "customer (public offer page)",
            EmailMessageID = Marker + offer.Id + ":" + decision.Code,
            EmailSubject = $"Offer {offer.Number} {(decision == SalesOfferStatus.CONFIRMED ? "confirmed" : "declined")} by the customer",
            EmailBody = text,
            EmailDate = DateTime.Now,
        });
        App.Log.Info($"[Offer] {offer.Number}: {decision.Code} by the customer{(text.Length > 0 ? " with a comment" : "")}.");
        deciding = Tuple.Create(offer.Id, text);
        try
        {
            offer.Status = decision;
        }
        finally
        {
            deciding = null;
        }
        return new RedirectResult(PublicLinks.OfferUrl(db, offer, modal: false), RedirectResult.Target.SameTab);
    }

    public static string Language(SalesOffer offer)
    {
        var lang = InvoiceDocument.LanguageOf(offer?.Sale?.Customer?.Company, offer?.Tenant ?? offer?.Sale?.Tenant);
        return lang == "cs" || lang == "de" ? lang : "en";
    }

    public static bool CanDecide(SalesOffer offer) => offer != null && offer.Status == SalesOfferStatus.SENT;

    public static string CommentOf(SalesOffer offer)
    {
        if (offer != null && deciding != null && deciding.Item1 == offer.Id)
            return string.IsNullOrWhiteSpace(deciding.Item2) ? null : deciding.Item2;
        var c = offer?.Communications?
            .Where(x => x.EmailMessageID != null && x.EmailMessageID.StartsWith(Marker))
            .OrderByDescending(x => x.EmailDate)
            .FirstOrDefault();
        return c == null || string.IsNullOrWhiteSpace(c.EmailBody) ? null : c.EmailBody.Trim();
    }
}
