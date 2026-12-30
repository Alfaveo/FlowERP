namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

public static class CompanyFacts
{
    private static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");

    public static string Text(string value) => string.IsNullOrWhiteSpace(value) ? "-" : value;

    public static string Number(decimal value) => value.ToString("#,0.##", Czech);

    public static SupplierFacts Supplier(Company company) => new SupplierFacts(company == null ? null : company.Supplier);

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<Guid, InvoicingSettings>> Settings =
        new ConditionalWeakTable<AppDatabase, Dictionary<Guid, InvoicingSettings>>();

    public static InvoicingFacts Invoicing(AppDatabase db, Company company)
    {
        if (company == null)
            return new InvoicingFacts(null);
        var cache = Settings.GetOrCreateValue(db);
        if (!cache.TryGetValue(company.Id, out var settings))
        {
            settings = db.InvoicingSettingsSet.FirstOrDefault(s => s.Company == company);
            if (settings != null)
                cache[company.Id] = settings;
        }
        return new InvoicingFacts(settings);
    }

    public static bool HasMonthlyServices(AppDatabase db, Company company)
    {
        var customer = company?.Customer;
        return customer != null && db.SalesOrderItemSet.Any(i => i.Order.Sale.Customer == customer
            && i.Service != null && i.Service.MonthlyInvoicing && i.Service.Type == ServiceType.SERVICE);
    }
}

public sealed class SupplierFacts
{
    private readonly Supplier supplier;

    public SupplierFacts(Supplier supplier) { this.supplier = supplier; }

    public string Currency => CompanyFacts.Text(supplier == null || supplier.Currency == null ? null : supplier.Currency.Name);
    public string PerformanceRating => CompanyFacts.Text(supplier == null || supplier.PerformanceRating == null ? null : supplier.PerformanceRating.Name);
    public string StandardDueDays => supplier == null ? "-" : CompanyFacts.Number(supplier.StandardDueDays);
    public string StandardLeadTimeDays => supplier == null ? "-" : CompanyFacts.Number(supplier.StandardLeadTimeDays);
    public string MinimumOrderAmount => supplier == null ? "-" : CompanyFacts.Number(supplier.MinimumOrderAmount);
    public string DefaultDiscountPercent => supplier == null ? "-" : CompanyFacts.Number(supplier.DefaultDiscountPercent);
}

public sealed class InvoicingFacts
{
    private readonly InvoicingSettings settings;

    public InvoicingFacts(InvoicingSettings settings) { this.settings = settings; }

    public string StandardDeliveryTimeDays => settings == null ? "-" : CompanyFacts.Number(settings.StandardDeliveryTimeDays);
    public string StandardLeadTimesDays => settings == null ? "-" : CompanyFacts.Number(settings.StandardLeadTimesDays);
    public string StandardRequiredDays => settings == null ? "-" : CompanyFacts.Number(settings.StandardRequiredDays);
    public string InvoiceNote => CompanyFacts.Text(settings == null ? null : settings.InvoiceNote);
    public bool PayVat => settings != null && settings.PayVat;
}
