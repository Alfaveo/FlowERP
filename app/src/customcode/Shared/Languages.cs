namespace FlowERP;

using System.Collections.Generic;

public static class Languages
{
    static readonly Dictionary<string, string> Known = new()
    {
        ["cs"] = "cs", ["cz"] = "cs", ["ces"] = "cs", ["cze"] = "cs", ["czech"] = "cs", ["cesky"] = "cs", ["česky"] = "cs",
        ["cestina"] = "cs", ["čeština"] = "cs",
        ["en"] = "en", ["eng"] = "en", ["english"] = "en", ["anglicky"] = "en", ["angličtina"] = "en", ["anglictina"] = "en",
        ["de"] = "de", ["deu"] = "de", ["ger"] = "de", ["german"] = "de", ["německy"] = "de", ["němčina"] = "de", ["nemcina"] = "de",
        ["sk"] = "sk", ["slk"] = "sk", ["slo"] = "sk", ["slovak"] = "sk", ["slovensky"] = "sk", ["slovenčina"] = "sk", ["slovenština"] = "sk",
    };

    public static string Code(string text, string fallback = "cs")
    {
        var t = (text ?? "").Trim().ToLowerInvariant();
        if (t.Length == 0) return fallback;
        if (Known.TryGetValue(t, out var code)) return code;

        if (t.Length > 2 && (t[2] == '-' || t[2] == '_')) return Code(t.Substring(0, 2), fallback);
        return t;
    }

    public static string Code(Language language, string fallback = "cs") => language == null ? fallback : Code(language.Code, fallback);

    public static bool IsCzech(Language language) => Code(language) == "cs";

    public static Language Entry(string text) => Code(text, "") switch
    {
        "cs" or "sk" => Language.CZ,
        "en" => Language.EN,
        "de" => Language.DE,
        _ => null,
    };
}
