namespace FlowERP;

public class InvoicingSettingsQuery
{
    public static InvoicingSettings GetApplicableInvoicingSettings(AppDatabase db, Sale sale)
    => GetApplicableInvoicingSettings(db, sale, sale?.Customer?.Company);

    public static InvoicingSettings GetInheritedInvoicingSettings(AppDatabase db, Sale sale, Company company)
    {
        var comp = company ?? sale?.Customer?.Company;
        var own = comp != null ? db.InvoicingSettingsSet.FirstOrDefault(s => s.Company == comp) : null;
        return own ?? GetDefaultSettings(db, sale?.Tenant ?? comp?.Tenant);
    }

    public static InvoicingSettings GetApplicableInvoicingSettings(AppDatabase db, Sale sale, Company company)
    {
        var own = db.InvoicingSettingsSet
            .Where(s => (sale != null && s.Sale == sale)
                     || (company != null && s.Company == company))
            .OrderByDescending(s => sale != null && s.Sale == sale)
            .FirstOrDefault();
        var settings = own ?? GetDefaultSettings(db, sale?.Tenant ?? company?.Tenant);
        if (sale != null && (sale.InvoiceDueDays.HasValue || sale.InvoiceDeliveryDays.HasValue
            || sale.InvoiceRequiredDays.HasValue || !string.IsNullOrWhiteSpace(sale.InvoiceNote)))
        {
            var overlay = new InvoicingSettings
            {
                StandardLeadTimesDays = sale.InvoiceDueDays ?? settings?.StandardLeadTimesDays ?? NoSettingsDays,
                StandardDeliveryTimeDays = sale.InvoiceDeliveryDays ?? settings?.StandardDeliveryTimeDays ?? 7,
                StandardRequiredDays = sale.InvoiceRequiredDays ?? settings?.StandardRequiredDays ?? NoSettingsDays,
                InvoiceNote = !string.IsNullOrWhiteSpace(sale.InvoiceNote) ? sale.InvoiceNote : (settings?.InvoiceNote ?? ""),
                PayVat = settings?.PayVat ?? true,
                AutoIssueInvoices = settings?.AutoIssueInvoices ?? false,
                AutoSendPartnerOffers = settings?.AutoSendPartnerOffers ?? false,
                InvoicesOnlyThroughFaktApp = settings?.InvoicesOnlyThroughFaktApp ?? false,
                IsDefault = settings?.IsDefault ?? false,
                Currency = settings?.Currency ?? sale.Currency,
                Company = settings?.Company ?? company,
                Sale = sale,
                Tenant = settings?.Tenant ?? sale.Tenant,
            };
            App.Log.Debug("Settings (Sale overlay)", overlay);
            return overlay;
        }
        App.Log.Debug("Settings", settings);
        return settings;
    }

    public static InvoicingSettings GetApplicableInvoicingSettings(AppDatabase db, Company company)
    {
        return db.InvoicingSettingsSet.FirstOrDefault(s => company != null && s.Company == company)
            ?? GetDefaultSettings(db, company?.Tenant);
    }

    public static int DueDays(AppDatabase db, Sale sale) =>
        (int)(sale?.InvoiceDueDays ?? GetApplicableInvoicingSettings(db, sale)?.StandardLeadTimesDays ?? NoSettingsDays);

    private const long NoSettingsDays = 14;

    public static InvoicingSettings GetDefaultSettings(AppDatabase db, Tenant tenant) =>
        Scope.Stamped(tenant, db.InvoicingSettingsSet).FirstOrDefault(s => s.IsDefault);
}
