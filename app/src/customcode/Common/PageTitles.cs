namespace FlowERP;

using System.Globalization;

public static class PageTitles
{
    private static bool IsCzech =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "cs";

    public static string Of(string value, string csFallback, string enFallback)
    {
        var v = (value ?? "").Trim();
        return v.Length > 0 ? v : (IsCzech ? csFallback : enFallback);
    }

    public static string Code(string value, string code, string csFallback, string enFallback)
    {
        var v = (value ?? "").Trim();
        var c = (code ?? "").Trim();
        if (v.Length > 0 && c.Length > 0 && !v.Equals(c, System.StringComparison.OrdinalIgnoreCase))
            return v + " · " + c;
        if (v.Length > 0) return v;
        if (c.Length > 0) return c;
        return IsCzech ? csFallback : enFallback;
    }

    public static string Doc(string number, string csPrefix, string enPrefix)
    {
        var prefix = IsCzech ? csPrefix : enPrefix;
        var n = (number ?? "").Trim();
        return n.Length > 0 ? prefix + " " + n : prefix;
    }
}
