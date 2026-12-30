namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public sealed class YamlStyle
{

    public string Plain = "";

    public bool TildeForNull;

    public bool QuoteBoolAndDigits;

    public bool EscapeTab;

    public int MaxInlineText = int.MaxValue;

    public string Block = "|-";

    public static readonly YamlStyle Tenant = new YamlStyle { Plain = "-_ ./@+" };

    public static readonly YamlStyle Process = new YamlStyle { Plain = "-_ ./," };

    public static readonly YamlStyle Instance = new YamlStyle { Plain = "-_ ./@+#~", EscapeTab = true, MaxInlineText = 400 };

    public static readonly YamlStyle Activity = new YamlStyle { Plain = "-_ ./()?,", TildeForNull = true, QuoteBoolAndDigits = true, MaxInlineText = 99, Block = "|" };

    public string Scalar(string s)
    {
        if (s == null && TildeForNull) return "~";
        if (string.IsNullOrEmpty(s)) return "\"\"";
        var plain = s.All(c => char.IsLetterOrDigit(c) || Plain.IndexOf(c) >= 0) && s[0] != ' ' && s[s.Length - 1] != ' ' && s != "null" && s != "~"
            && (QuoteBoolAndDigits
                ? s != "true" && s != "false" && !s.All(char.IsDigit)
                : s[0] != '-' && s[0] != '#' && !s.Contains(" #") && !(s.Length > 1 && s[0] == '0' && s.All(char.IsDigit)));
        if (plain) return s;
        var sb = new StringBuilder("\"");
        foreach (var c in s)
        {
            if (c == '\\') sb.Append("\\\\");
            else if (c == '"') sb.Append("\\\"");
            else if (c == '\n') sb.Append("\\n");
            else if (!EscapeTab) sb.Append(c);
            else if (c == (char)9) sb.Append("\\t");
            else if (c >= ' ') sb.Append(c);
        }
        return sb.Append('"').ToString();
    }
}

public class YamlWriter
{
    protected readonly StringBuilder sb = new StringBuilder();
    protected readonly YamlStyle style;

    public YamlWriter(YamlStyle style) => this.style = style;

    protected static string Pad(int level) => new string(' ', level * 2);

    public void Raw(string text) => sb.Append(text);
    public void Comment(string text) => sb.Append("# ").Append(text).Append('\n');
    public void Open(int level, string key) => sb.Append(Pad(level)).Append(key).Append(":\n");
    public void Empty(int level, string key) => sb.Append(Pad(level)).Append(key).Append(": []\n");
    public void Line(int level, string key, string value) => sb.Append(Pad(level)).Append(key).Append(": ").Append(style.Scalar(value)).Append('\n');

    public void Plain(int level, string key, string value) => sb.Append(Pad(level)).Append(key).Append(": ").Append(value).Append('\n');

    public void Item(int level, string key, string value) => sb.Append(Pad(level)).Append("- ").Append(key).Append(": ").Append(style.Scalar(value)).Append('\n');

    public void Scalar(int level, string value) => sb.Append(Pad(level)).Append("- ").Append(style.Scalar(value)).Append('\n');

    public void Text(int level, string key, string text, bool block = false)
    {
        text = (text ?? "").Replace("\r", "").TrimEnd('\n');
        if (text.Length == 0) { sb.Append(Pad(level)).Append(key).Append(": \"\"\n"); return; }
        if (!block && !text.Contains('\n') && text.Length <= style.MaxInlineText) { Line(level, key, text); return; }
        sb.Append(Pad(level)).Append(key).Append(": ").Append(style.Block).Append('\n');
        BlockLines(level + 1, text);
    }

    protected void BlockLines(int level, string text)
    {
        foreach (var l in text.Split('\n')) sb.Append(Pad(level)).Append(l).Append('\n');
    }

    public void List<T>(int level, string key, IList<T> items, Action<T, int> write)
    {
        if (items.Count == 0) { Empty(level, key); return; }
        Open(level, key);
        foreach (var item in items) write(item, level + 1);
    }

    public override string ToString() => sb.ToString();
}
