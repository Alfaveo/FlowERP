namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public static class TenantSeed
{
    public sealed class Definition
    {
        public string Code;
        public string Name;
    }

    public static readonly Definition[] Family =
    {
        new Definition { Code = "DEMO", Name = "Example Workshop" },
        new Definition { Code = "SAMPLE", Name = "Example Services" },
    };

    public static string OnStartup(AppDatabase db)
    {
        var log = new List<string>();
        log.Add("activity templates: " + ActivityTemplates.SeedAll(db));
        try { log.Add(ProcessPresets.EnsureAll(db)); }
        catch (Exception ex) { App.Log.Error("[Process] the sample processes could not be loaded on startup", ex); }
        var warehouses = 0;
        foreach (var t in db.TenantSet.Where(x => x.Active).ToList())
            if (TenantModules.Has(t, TenantModules.Warehouse) && !Scope.Stamped(t, db.WarehouseSet).Any())
            {
                EnsureDefaultWarehouse(db, t);
                warehouses++;
            }
        if (warehouses > 0)
        {
            db.SaveChanges();
            log.Add($"default warehouses: {warehouses}");
        }
        var text = string.Join("; ", log.Where(l => !string.IsNullOrWhiteSpace(l)));
        App.Log.Info("[Tenancy] startup: " + text);
        return text;
    }

    public static int Create(AppDatabase db, IEnumerable<Definition> definitions, Action<Tenant> onCreated = null)
    {
        var created = 0;
        var defaultCurrency = Currencies.InstanceDefault(db);
        foreach (var d in definitions)
        {
            if (db.TenantSet.Any(t => t.Code == d.Code))
                continue;
            var tenant = Found(db, d.Code, d.Name ?? d.Code, Language.EN, defaultCurrency);
            NumberSeriesService.EnsureDefaults(db, tenant, d.Code.Substring(0, 1));
            onCreated?.Invoke(tenant);
            created++;
            App.Log.Info($"[Tenancy] tenant {d.Code} created");
        }
        TenantContext.Reset(db);
        return created;
    }

    public static Tenant Found(AppDatabase db, string code, string name, Language language, Currency currency, string note = "")
    {
        var settings = db.SettingsSet.Add(new Settings
        {
            Name = name,
            Email = RedirectAddress(),
            Country = Country.CZECH_REPUBLIC,
            BankCurrency = Currencies.CodeOf(currency),
            SmtpPort = 587,
            PublicLinkSecret = PublicLinks.GenerateSecret(),
        });
        var tenant = db.TenantSet.Add(new Tenant
        {
            Code = code,
            Name = name,
            Active = true,
            DefaultLanguage = language,
            DefaultCurrency = currency,
            Settings = settings,
            Note = note ?? "",
        });
        EnsureInvoicingSettings(db, tenant, currency);
        NumberSeriesService.EnsureFixed(db, tenant);
        return tenant;
    }

    public static Warehouse EnsureDefaultWarehouse(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return null;
        var existing = Scope.Stamped(tenant, db.WarehouseSet).FirstOrDefault();
        if (existing != null)
            return existing;
        using (TenantContext.ForStamp(tenant))
        {
            return db.WarehouseSet.Add(new Warehouse
            {
                Name = "Main Warehouse",
                Address = "",
                Tenant = tenant,
                TenantCode = tenant.Code,
            });
        }
    }

    public static InvoicingSettings EnsureInvoicingSettings(AppDatabase db, Tenant tenant, Currency defaultCurrency = null)
    {
        if (tenant == null)
            return null;
        var existing = Scope.Stamped(tenant, db.InvoicingSettingsSet).FirstOrDefault(s => s.IsDefault && s.Company == null && s.Sale == null);
        if (existing != null)
            return existing;
        var currency = defaultCurrency ?? tenant.DefaultCurrency ?? Currencies.InstanceDefault(db) ?? db.CurrencySet.OrderBy(c => c.Code).FirstOrDefault();

        if (currency == null)
            return null;
        using (TenantContext.ForStamp(tenant))
        {
            return db.InvoicingSettingsSet.Add(new InvoicingSettings
            {
                Tenant = tenant,
                TenantCode = tenant.Code,
                IsDefault = true,
                Currency = currency,
                PayVat = true,
                StandardDeliveryTimeDays = 7,
                StandardLeadTimesDays = 14,
                StandardRequiredDays = 14,
                InvoiceNote = "",
            });
        }
    }

    private static string RedirectAddress() =>
        App.Features.EmailOverride.IsEnabled ? App.Features.EmailOverride.Config.EmailOverride ?? "" : "";

    public static string SeedFamily(AppDatabase db)
    {
        var created = Create(db, Family);
        db.SaveChanges();
        return $"family tenants created: {created}";
    }

    public static string CodeOf(string name)
    {
        var first = (name ?? "").Split(new[] { ' ', ',', '.', '(', '-' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var sb = new StringBuilder();
        foreach (var ch in first.Normalize(NormalizationForm.FormD))
            if (ch < 128 && char.IsLetterOrDigit(ch))
                sb.Append(char.ToUpperInvariant(ch));
        return sb.Length == 0 ? "COMPANY" : sb.ToString();
    }
}
