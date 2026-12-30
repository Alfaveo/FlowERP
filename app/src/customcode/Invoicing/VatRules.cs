namespace FlowERP;

 using System.Collections.Generic;
using System.Linq;

public static class VatRules
{
    private static readonly HashSet<string> EuCountries = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "AT", "BE", "BG", "HR", "CY", "CZ", "DK", "EE", "FI", "FR", "DE", "GR", "HU", "IE", "IT", "LV", "LT",
    "LU", "MT", "NL", "PL", "PT", "RO", "SK", "SI", "ES", "SE",
};

    public static bool IsEu(Country country) => country != null && EuCountries.Contains(country.CountryCode ?? "");

    public static bool IsSpecial(TaxType taxType) =>
        taxType != null && (taxType.Code == TaxType.VAT_REVERSE_CHARGE.Code || taxType.Code == TaxType.EXEMPT_FROM_TAX.Code
            || taxType.Code == TaxType.SERVICES_OUTSIDE_SCOPE_OF_TAX.Code || taxType.Code == TaxType.ZERO_RATE_GOODS.Code);

    public static Country OwnCountry(AppDatabase db, ITenantOwned record = null)
    {
        var settings = record != null ? TenantSettings.Of(db, record) : TenantSettings.Of(db);
        var country = settings?.Country;
        return country == null || country.Code == Country.UNKNOWN.Code ? Country.CZECH_REPUBLIC : country;
    }

    public static TaxType DomesticStandard(AppDatabase db, ITenantOwned record = null)
    {
        switch (OwnCountry(db, record)?.CountryCode?.ToUpperInvariant())
        {
            case "SK": return TaxType.SK_RATE_STANDARD_23;
            case "DE": return TaxType.STANDARD_RATE_19;
            default: return TaxType.STANDARD_RATE_21;
        }
    }

    public static TaxType For(AppDatabase db, Company customer, TaxType baseRate, bool goods)
    {
        if (IsSpecial(baseRate))
        {
            return baseRate;
        }

        var domestic = baseRate == null || baseRate.Code == TaxType.UNKNOWN.Code ? DomesticStandard(db, customer) : baseRate;
        var country = customer?.BillingCountry;
        var own = OwnCountry(db, customer);

        if (country == null || country.Code == Country.UNKNOWN.Code || own == null || country.Id == own.Id)
        {
            return domestic;
        }

        if (IsEu(country))
        {
            if (string.IsNullOrWhiteSpace(customer.VATIdentificationNumber))
            {
                return domestic;
            }

            return goods ? TaxType.EXEMPT_FROM_TAX : TaxType.VAT_REVERSE_CHARGE;
        }

        return goods ? TaxType.ZERO_RATE_GOODS : TaxType.SERVICES_OUTSIDE_SCOPE_OF_TAX;
    }

    public static TaxType ForInvoiceLine(AppDatabase db, Company customer, OutgoingInvoiceItem line)
    {
        if (IsSpecial(line.TaxType))
        {
            return line.TaxType;
        }

        var baseRate = Known(line.TaxType) ?? Known(line.Item?.TaxType) ?? Known(line.Service?.TaxType) ?? Known(line.SalesSubscription?.TaxType);
        return For(db, customer, baseRate, goods: line.Item != null);
    }

    public static TaxType ForOrderLine(AppDatabase db, Company customer, SalesOrderItem line) =>
        line.Item != null ? For(db, customer, line.Item.TaxType, goods: true) : For(db, customer, line.Service?.TaxType, goods: false);

    private static TaxType Known(TaxType taxType) => taxType == null || taxType.Code == TaxType.UNKNOWN.Code ? null : taxType;
}
