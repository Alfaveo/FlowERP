namespace FlowERP;

using System;
using System.Globalization;

public static partial class Fin
{
    private static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
    private const char Nbsp = '\u00A0';

    public static string N0(decimal v) => v.ToString("#,##0", Czech);

    public static string N2(decimal v) => v.ToString("#,##0.00", Czech);

    public static string CurrencyText(string code)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        return c == "CZK" ? App.Translations.MsgCurrencyCzk : c;
    }

    public static string Money(decimal v, string code) => Word(N0(v), code);

    public static string Money2(decimal v, string code) => Word(N2(v), code);

    public static string Amount(decimal v, string code)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        return c == "CZK" || c.Length == 0 ? Money(v, code) : Money2(v, code);
    }

    private static string Word(string amount, string code)
    {
        var word = CurrencyText(code);
        return word.Length == 0 ? amount : amount + Nbsp + word;
    }

    public static string Date(DateTime d) => d.ToString("d. M. yyyy", CultureInfo.InvariantCulture).Replace(' ', Nbsp);

    public static string Date(DateTime? d) => d.HasValue && d.Value > NoDate ? Date(d.Value) : "";

    public static string Day(DateTime d) => d.ToString("d. M.", CultureInfo.InvariantCulture).Replace(' ', Nbsp);

    public static string MonthName(DateTime m)
    {
        var words = (App.Translations.MsgOutMonths ?? "").Split('|');
        return words.Length == 12 ? words[m.Month - 1].Trim() : m.ToString("MM/yyyy", CultureInfo.InvariantCulture);
    }

    public static string MonthYear(DateTime m) => MonthName(m) + Nbsp + m.Year.ToString(CultureInfo.InvariantCulture);

    public static string MonthHead(DateTime m) => m.Year == Clock.Today.Year ? MonthName(m) : MonthYear(m);

    public static string MonthIn(DateTime m)
    {
        var words = (App.Translations.MsgOutMonthsIn ?? "").Split('|');
        if (words.Length != 12) return MonthYear(m);
        return m.Year == Clock.Today.Year ? words[m.Month - 1].Trim() : words[m.Month - 1].Trim() + Nbsp + m.Year.ToString(CultureInfo.InvariantCulture);
    }
}
