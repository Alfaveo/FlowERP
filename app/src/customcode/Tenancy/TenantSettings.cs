namespace FlowERP;

using System;
using System.Linq;

public static class TenantSettings
{

    public static Settings Of(AppDatabase db, Tenant tenant, bool warn = true)
    {
        if (tenant == null)
            return null;
        if (tenant.Settings != null)
            return tenant.Settings;
        if (warn)
            App.Log.Warning($"[Tenancy] tenant {tenant.Code} has no company settings - none are used.");
        return null;
    }

    public static Settings CreateForNew(AppDatabase db, Tenant tenant)
    {
        if (tenant?.Settings != null)
        {
            if (string.IsNullOrWhiteSpace(tenant.Settings.PublicLinkSecret))
                tenant.Settings.PublicLinkSecret = PublicLinks.GenerateSecret();
            return tenant.Settings;
        }
        var currency = tenant?.DefaultCurrency != null ? Currencies.CodeOf(tenant.DefaultCurrency) : "CZK";
        var row = db.SettingsSet.Add(new Settings
        {
            Name = tenant?.Name ?? tenant?.Code ?? "",
            Email = App.Features.EmailOverride.IsEnabled ? App.Features.EmailOverride.Config.EmailOverride ?? "" : "",
            Country = Country.CZECH_REPUBLIC,
            BankCurrency = currency,
            SmtpPort = 587,
            PublicLinkSecret = PublicLinks.GenerateSecret(),
        });
        if (tenant != null)
            tenant.Settings = row;
        return row;
    }

    public static Settings Ensure(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            throw new BusinessException(App.Translations.MsgTenancyNoTenant);
        if (tenant.Settings != null)
        {
            if (string.IsNullOrWhiteSpace(tenant.Settings.PublicLinkSecret))
                tenant.Settings.PublicLinkSecret = PublicLinks.GenerateSecret();
            return tenant.Settings;
        }
        var row = CreateForNew(db, tenant);
        App.Log.Info($"[Tenancy] tenant {tenant.Code} got its own company settings.");
        return row;
    }

    public static Settings Of(AppDatabase db, IBusinessContext<UserProfile> ctx) => Of(db, TenantContext.Current(db, ctx));

    public static Settings Of(AppDatabase db) => Of(db, TenantContext.Current(db));

    public static Settings Of(AppDatabase db, ITenantOwned record, bool warn = true) => Of(db, record?.Tenant, warn);

    public static Settings Of(AppDatabase db, OutgoingInvoice invoice, bool warn = true) =>
        Of(db, invoice?.Tenant != null ? invoice : (ITenantOwned)invoice?.SaleInvoiceBridges.FirstOrDefault()?.Sale, warn);
}
