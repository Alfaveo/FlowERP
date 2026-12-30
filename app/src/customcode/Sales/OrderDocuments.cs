namespace FlowERP;

using System.Net;
using Jetveo.Runtime.Api.Localization;

public static class OrderDocuments
{

    public static FrameworkLanguage LanguageOf(Company company, Tenant tenant) =>
        InvoiceDocument.LanguageOf(company, tenant) == "cs" ? FrameworkLanguage.cs : FrameworkLanguage.en;

    public static FrameworkLanguage LanguageOf(AppDatabase db, SalesOrder order) =>
        LanguageOf(order?.Sale?.Customer?.Company, order?.Tenant ?? order?.Sale?.Tenant);

    public static FrameworkLanguage LanguageOf(AppDatabase db, SalesDeliveryNote note) =>
        LanguageOf(note?.Sale?.Customer?.Company, note?.Tenant ?? note?.Sale?.Tenant);

    public static string Confirmed(AppDatabase db, SalesOrder order)
    {
        using (LocalizationContext.Acquire(LanguageOf(db, order)))
            return AppTemplates.Sales_Business_Case_Order.OrderConfirmedEmail.Render(new OrderDocumentModel(db, order));
    }

    public static string ConfirmedSubject(AppDatabase db, SalesOrder order)
    {
        using (LocalizationContext.Acquire(LanguageOf(db, order)))
            return string.Format(App.Translations.OrderDocConfirmedSubject, order.Number);
    }

    public static string Dispatched(AppDatabase db, SalesOrder order)
    {
        using (LocalizationContext.Acquire(LanguageOf(db, order)))
            return AppTemplates.Sales_Business_Case_Order.OrderDispatchedEmail.Render(new OrderDocumentModel(db, order));
    }

    public static string DispatchedSubject(AppDatabase db, SalesOrder order)
    {
        using (LocalizationContext.Acquire(LanguageOf(db, order)))
            return string.Format(App.Translations.OrderDocDispatchedSubject, order.Number);
    }

    public static string Page(AppDatabase db, SalesOrder order)
    {
        using (LocalizationContext.Acquire(LanguageOf(db, order)))
            return AppTemplates.Sales_Business_Case_Order.OrderPublicPageTemplate.Render(new OrderDocumentModel(db, order));
    }

    public static string DeliveryNote(AppDatabase db, SalesDeliveryNote note)
    {
        using (LocalizationContext.Acquire(LanguageOf(db, note)))
            return AppTemplates.Sales_Business_Case_Delivery_Note.DeliveryNoteDocument.Render(new DeliveryNoteDocumentModel(db, note));
    }

    public static string Date(DateTime date) => InvoiceDocument.Date(date);

    public static HtmlString Sentence(string format, string tag, params string[] values) =>
        new HtmlString(string.Format(WebUtility.HtmlEncode(format ?? ""),
            values.Select(v => (object)$"<{tag}>{WebUtility.HtmlEncode(v ?? "")}</{tag}>").ToArray()));
}
