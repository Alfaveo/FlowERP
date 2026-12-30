namespace FlowERP;

public static class Countries
{

    public static string EnglishName(Country country)
    {
        if (country == null) return "";
        using (Jetveo.Runtime.Api.Localization.LocalizationContext.Acquire(Jetveo.Runtime.Api.Localization.FrameworkLanguage.en))
        {
            return country.Name ?? "";
        }
    }

    public static string CzechName(Country country)
    {
        if (country == null) return "";
        using (Jetveo.Runtime.Api.Localization.LocalizationContext.Acquire(Jetveo.Runtime.Api.Localization.FrameworkLanguage.cs))
        {
            return country.Name ?? "";
        }
    }
}
