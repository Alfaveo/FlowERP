namespace FlowERP;

public static class CompanyLanguage
{
    public static Language ForCountry(Country country)
    {
        var code = country?.Code;
        return code == null || code == Country.UNKNOWN.Code || code == Country.CZECH_REPUBLIC.Code || code == Country.SLOVAKIA.Code
            ? Language.CZ : Language.EN;
    }

    public static void ApplyDefault(Company company)
    {
        if (!Origins.IsManual(company)) return;
        if (company.Language != null && company.Language.Code != Language.CZ.Code) return;
        var language = ForCountry(company.BillingCountry);
        if (company.Language?.Code != language.Code)
            company.Language = language;
    }
}
