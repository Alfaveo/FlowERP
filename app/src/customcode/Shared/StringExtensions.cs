#nullable enable annotations

namespace FlowERP;

using System.Globalization;
using System.Text;

public static class StringExtensions
{

    private static readonly Dictionary<char, char> Confusables = new()
    {

        ['\u00D7'] = 'x',
        ['\u2715'] = 'x',
        ['\u2716'] = 'x',
        ['\u2A2F'] = 'x',
        ['\u2573'] = 'x',

        ['\u0430'] = 'a',
        ['\u0435'] = 'e',
        ['\u043E'] = 'o',
        ['\u0440'] = 'p',
        ['\u0441'] = 'c',
        ['\u0445'] = 'x',
        ['\u0443'] = 'y',
        ['\u0456'] = 'i',
        ['\u0410'] = 'a',
        ['\u0415'] = 'e',
        ['\u041E'] = 'o',
        ['\u0420'] = 'p',
        ['\u0421'] = 'c',
        ['\u0425'] = 'x',

        ['\u03BF'] = 'o',
        ['\u03B1'] = 'a',
        ['\u03C1'] = 'p',
        ['\u039F'] = 'o',
    };

    public static string ToAlphanumericLower(this string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var decomposed = value.Normalize(NormalizationForm.FormD);

        var sb = new StringBuilder(decomposed.Length);

        foreach (char c in decomposed)
        {

            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;

            var ch = Confusables.TryGetValue(c, out var mapped) ? mapped : c;

            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }

    public static bool Matches(string? firstValue, string? secondValue)
    {
        var a = firstValue.ToAlphanumericLower();
        var b = secondValue.ToAlphanumericLower();

        return a.Length > 0 && a == b;
    }
}
