namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

public sealed class FinanceProducts
{
    public const string ProductOther = "OTHER";
    private const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private readonly List<(Regex Text, string Product)> products = new List<(Regex, string)>(), general = new List<(Regex, string)>();
    private readonly List<Regex> genericCases = new List<Regex>();

    private FinanceProducts(string words)
    {
        foreach (var line in Lines(words))
        {
            if (!TryRule(line, out var name, out var list)) continue;
            if (name == "-") genericCases.AddRange(list.Select(w => new Regex(@"^\s*" + Pattern(w), Ci)));
            else if (name.StartsWith('?')) general.AddRange(list.Select(w => (new Regex(Pattern(w), Ci), name.Substring(1).Trim())));
            else products.AddRange(list.Select(w => (new Regex(Pattern(w), Ci), name)));
        }
    }

    public static FinanceProducts Of(AppDatabase db, Tenant tenant) => new FinanceProducts(TenantSettings.Of(db, tenant)?.FinanceProductWords);

    public static bool MissingWords(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        TenantSettings.Of(db, ctx) is Settings s && string.IsNullOrWhiteSpace(s.FinanceProductWords)
        && Scope.Of(db, ctx, db.FinanceItemSet).Any(i => i.Scenario == null && i.EstimateOnly && i.Company != null && i.Kind == FinanceEntryKind.REVENUE
            && i.Method != FinanceMethod.ONE_OFF && i.Method != FinanceMethod.MARKETING);

    public static string Clean(string words) => string.Join("\n", Lines(words));

    public static string Invalid(string words) => Lines(words).FirstOrDefault(l => !TryRule(l, out _, out _)) ?? "";

    private static IEnumerable<string> Lines(string words) => (words ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    private static bool TryRule(string line, out string name, out List<string> words)
    {
        var colon = line.IndexOf(':');
        name = colon < 0 ? "" : line.Substring(0, colon).Trim();
        words = colon < 0 ? new List<string>() : line.Substring(colon + 1).Split(',').Select(w => w.Trim()).Where(w => w.Length > 0).ToList();
        return name.TrimStart('?').Trim().Length > 0 && words.Count > 0 && words.All(w => w.Trim('"').Trim().Length > 0);
    }

    private static string Pattern(string word)
    {
        var whole = word.Length > 2 && word.StartsWith('"') && word.EndsWith('"');
        var text = string.Join(@"\s*", word.Trim('"').Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
        return whole ? @"\b" + text + @"\b" : text;
    }

    public string ProductOf(params string[] texts)
    {
        foreach (var text in texts)
            foreach (var p in products)
                if (p.Text.IsMatch(text ?? "")) return p.Product;
        foreach (var p in general)
            if (texts.Any(t => p.Text.IsMatch(t ?? ""))) return p.Product;
        return ProductOther;
    }

    public string ProductOfLine(string line, string context) => ProductOf(line, Part(context, 0), Part(context, 1));

    private string Part(string context, int i)
    {
        var parts = (context ?? "").Split('\n');
        if (i == 1 && i < parts.Length && genericCases.Any(g => g.IsMatch(parts[1]))) return "";
        return i < parts.Length ? parts[i] : "";
    }
}
