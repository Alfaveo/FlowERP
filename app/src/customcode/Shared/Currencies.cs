namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class Currencies
{

    public const string Fallback = "CZK";

    private static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");

    public static Currency InstanceDefault(AppDatabase db) => db.CurrencySet.FirstOrDefault(c => c.IsDefault);

    public static Currency DefaultOf(AppDatabase db, Tenant tenant) =>
        tenant?.DefaultCurrency ?? InstanceDefault(db) ?? db.CurrencySet.FirstOrDefault();

    public static Currency ByCode(AppDatabase db, string code)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        return c.Length == 0 ? null : db.CurrencySet.FirstOrDefault(x => x.Code == c);
    }

    public static string CodeOf(params Currency[] currencies) =>
        (currencies ?? new Currency[0]).Select(c => c?.Code).FirstOrDefault(code => code != null) ?? Fallback;

    public static string Format(decimal amount) => amount.ToString("N2", Czech);

    public static string Format(decimal amount, string code) => $"{Format(amount)} {code ?? ""}".Trim();

    public static List<IGrouping<string, T>> PerCurrency<T>(IEnumerable<T> records, Func<T, string> code, string first) =>
        (records ?? Enumerable.Empty<T>()).GroupBy(r => code(r) ?? "")
            .OrderBy(g => g.Key == (first ?? "") ? 0 : 1).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();

    public static List<(string Code, decimal Amount)> SumPerCurrency<T>(IEnumerable<T> records, Func<T, string> code, Func<T, decimal> amount, string first) =>
        PerCurrency(records, code, first).Select(g => (g.Key, g.Sum(amount))).ToList();

    public static string Format(IEnumerable<(string Code, decimal Amount)> sums) =>
        string.Join(", ", (sums ?? Enumerable.Empty<(string Code, decimal Amount)>()).Select(s => Format(s.Amount, s.Code)));
}
