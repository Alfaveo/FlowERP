namespace FlowERP;

using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

public static class InstanceYamlIo
{
    public static bool TryDec(string s, out decimal d) => decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out d);
    public static bool TryLong(string s, out long l) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out l);
    public static bool TryDate(string s, out DateTime d) => DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
    public static bool TryTime(string s, out DateTime d) =>
        DateTime.TryParseExact(s, new[] { "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d);

    public static string Bool(bool b) => b ? "true" : "false";
    public static string Num(decimal d) => d.ToString("0.######", CultureInfo.InvariantCulture);
    public static string Num(long l) => l.ToString(CultureInfo.InvariantCulture);
    public static string Day(DateTime? d) => d != null && d.Value.Year > 1900 ? d.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
    public static string Time(DateTime? d) => d != null && d.Value.Year > 1900 ? d.Value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) : "";

    public static string Slug(string text)
    {
        var decomposed = (text ?? "").Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
            else if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
        }
        var s = sb.ToString().Trim('-');
        return s.Length > 40 ? s.Substring(0, 40).Trim('-') : s;
    }

    public static string Hex6(Guid id) => id.ToString("N").Substring(0, 6);

    public static Guid NameGuid(string text)
    {
        using var md5 = MD5.Create();
        var bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x30);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    public static Guid? GuidOf(string s) => Guid.TryParse(s, out var g) && g != Guid.Empty ? g : (Guid?)null;
}

public sealed class InstanceYamlWriter : YamlWriter
{
    public InstanceYamlWriter() : base(YamlStyle.Instance) { }

    public void Field(int level, string key, string value, ref bool first)
    {
        if (first) { Item(level - 1, key, value); first = false; }
        else Line(level, key, value);
    }

    public void Text(int level, string key, string text, ref bool first, bool block = false)
    {
        text = Clean(text).TrimEnd('\n');
        if (!block && !text.Contains('\n') && text.Length <= style.MaxInlineText) { Field(level, key, text, ref first); return; }
        sb.Append(first ? Pad(level - 1) + "- " : Pad(level)).Append(key).Append(": |-\n");
        first = false;
        BlockLines(level + 1, text);
    }

    public void OpenField(int level, string key, ref bool first)
    {
        if (first) { sb.Append(Pad(level - 1)).Append("- ").Append(key).Append(":\n"); first = false; }
        else Open(level, key);
    }

    private static string Clean(string s) => new string((s ?? "").Replace("\r", "").Where(c => c == '\n' || c == (char)9 || c >= ' ').ToArray()).Replace(((char)9).ToString(), "    ");
}
