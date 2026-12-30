namespace FlowERP;

using System;
using System.Linq;

public static class InvoicingSettingsEdit
{

    public static void UpdateDefault(AppDatabase db, IBusinessContext<UserProfile> ctx, InvoicingSettings settings, UpdateDefaultInvoicingSettingsModel form)
    {
        if (settings == null)
        {
            App.Log.Error("No InvoicingSettings row to update.");
            return;
        }
        ApplyTerms(settings, form.StandardDeliveryTimeDays, form.StandardLeadTimesDays, form.StandardRequiredDays, form.InvoiceNote, form.PayVat);

        settings.AutoIssueInvoices = form.AutoIssueInvoices;

        settings.AutoSendPartnerOffers = form.AutoSendPartnerOffers;

        settings.InvoicesOnlyThroughFaktApp = form.InvoicesOnlyThroughFaktApp;
    }

    public static void CreateCustom(AppDatabase db, IBusinessContext<UserProfile> ctx, CreateCustomInvoicingSettingsModel form)
    {
        TenantContext.Bind(db, ctx);
        if (form.Company == null && form.Sale == null) return;

        var tenant = form.Sale?.Tenant ?? form.Company?.Tenant ?? TenantContext.Current(db);
        var defaults = InvoicingSettingsQuery.GetDefaultSettings(db, tenant);
        var settings = new InvoicingSettings
        {
            Company = form.Company,
            Sale = form.Sale,
            Tenant = tenant,
            Currency = form.Sale?.Currency ?? defaults?.Currency ?? db.CurrencySet.FirstOrDefault(c => c.IsDefault),
            IsDefault = false,
        };
        ApplyTerms(settings, form.StandardDeliveryTimeDays, form.StandardLeadTimesDays, form.StandardRequiredDays, form.InvoiceNote ?? "", form.PayVat);
        db.InvoicingSettingsSet.Add(settings);
    }

    private static void ApplyTerms(InvoicingSettings settings, long deliveryDays, long leadDays, long requiredDays, string invoiceNote, bool payVat)
    {
        settings.StandardDeliveryTimeDays = deliveryDays;
        settings.StandardLeadTimesDays = leadDays;
        settings.StandardRequiredDays = requiredDays;
        settings.InvoiceNote = invoiceNote;
        settings.PayVat = payVat;
    }
}
