namespace FlowERP;

using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

public static class PublicLinks
{

    public static string GenerateSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    public static DateTime ExpiryOf(SalesOffer offer) =>
        offer.ValidUntil.Year >= 2000 ? offer.ValidUntil.Date : DateTime.Today.AddDays(30);

    public static string OfferToken(AppDatabase db, SalesOffer offer)
    {
        if (offer == null)
            return "";
        var expiry = ExpiryOf(offer).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return expiry + "." + Sign(db, offer, expiry);
    }

    public static string OfferUrl(AppDatabase db, SalesOffer offer, bool modal = true) =>
        App.Urls.Pages.Offer_Public_Page.GeneratePublic()
        + $"?Offer={offer.Id}&Token={Uri.EscapeDataString(OfferToken(db, offer))}" + (modal ? "&displayAsModal=true" : "");

    public static bool CanOpenOffer(AppDatabase db, SalesOffer offer, string token) => WhyNot(db, offer, token) == null;

    public static string WhyNot(AppDatabase db, SalesOffer offer, string token)
    {
        if (offer == null)
            return "no offer";
        if (string.IsNullOrWhiteSpace(token))
            return "no token";
        var parts = token.Trim().Split('.');
        if (parts.Length != 2)
            return "malformed token";
        if (!DateTime.TryParseExact(parts[0], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
            return "malformed expiry";
        if (!FixedEquals(Sign(db, offer, parts[0]), parts[1]))
            return "the token belongs to another offer";
        if (expiry.Date < DateTime.Today)
            return "the link has expired";
        if (offer.Status == SalesOfferStatus.EXPIRED || offer.Status == SalesOfferStatus.CANCELLED)
            return $"the offer is {offer.Status.Code}";
        return null;
    }

    public static void Require(AppDatabase db, SalesOffer offer, string token)
    {
        var why = WhyNot(db, offer, token);
        if (why != null)
        {
            App.Log.Warning($"[PublicLinks] offer {offer?.Number}: refused ({why})");
            throw new BusinessException(App.Translations.MsgTenancyOfferLinkInvalid);
        }
    }

    public static string OfferPageHtml(AppDatabase db, SalesOffer offer, string token) =>
        CanOpenOffer(db, offer, token) ? OfferHtml.Page(db, offer) : "";

    public static DateTime ExpiryOf(SalesOrder order) => DateTime.Today.AddYears(1);

    public static string OrderToken(SalesOrder order)
    {
        if (order == null)
            return "";
        var expiry = ExpiryOf(order).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return expiry + "." + Sign("order", order.Tenant, order.Id, expiry);
    }

    public static string OrderUrl(SalesOrder order) =>
        App.Urls.Pages.Order_Public_Page.GeneratePublic() + $"?Order={order.Id}&Token={Uri.EscapeDataString(OrderToken(order))}";

    public static bool CanOpenOrder(SalesOrder order, string token) => WhyNot(order, token) == null;

    public static string WhyNot(SalesOrder order, string token)
    {
        if (order == null)
            return "no order";
        if (string.IsNullOrWhiteSpace(token))
            return "no token";
        var parts = token.Trim().Split('.');
        if (parts.Length != 2)
            return "malformed token";
        if (!DateTime.TryParseExact(parts[0], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
            return "malformed expiry";
        if (!FixedEquals(Sign("order", order.Tenant, order.Id, parts[0]), parts[1]))
            return "the token belongs to another order";
        if (expiry.Date < DateTime.Today)
            return "the link has expired";
        return null;
    }

    public static string OrderPageHtml(AppDatabase db, SalesOrder order, string token) =>
        CanOpenOrder(order, token)
            ? OrderDocuments.Page(db, order)
            : "";

    private static string Sign(AppDatabase db, SalesOffer offer, string expiry) =>
        Sign("offer", offer.Tenant, offer.Id, expiry);

    internal static string Sign(string kind, Tenant tenant, Guid id, string expiry)
    {

        var secret = tenant?.Settings?.PublicLinkSecret;
        if (string.IsNullOrWhiteSpace(secret))
        {
            App.Log.Error($"[PublicLinks] no {kind} link: company {tenant?.Code} has no PublicLinkSecret.");
            throw new BusinessException(App.Translations.MsgTenancyPublicLinksDisabled);
        }
        var key = Encoding.UTF8.GetBytes("flowerp:public-" + kind + ":" + (tenant?.Id.ToString() ?? "-") + ":" + secret);
        using var hmac = new HMACSHA256(key);
        var mac = hmac.ComputeHash(Encoding.UTF8.GetBytes(id.ToString("N") + "|" + expiry));
        return Convert.ToBase64String(mac, 0, 18).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static bool FixedEquals(string a, string b)
    {
        if (a == null || b == null || a.Length != b.Length)
            return false;
        var diff = 0;
        for (var i = 0; i < a.Length; i++)
            diff |= a[i] ^ b[i];
        return diff == 0;
    }
}
