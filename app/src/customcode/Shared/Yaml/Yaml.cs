namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

public static class Yaml
{

    public const int MaxDepth = 64;

    public static object Parse(string text)
    {
        var lines = (text ?? string.Empty).Replace("\r", "").Split('\n').ToList();
        var i = 0;
        return ParseNode(lines, ref i, -1, 0);
    }

    private static int IndentOf(string line) => line.Length - line.TrimStart(' ').Length;
    private static bool Skip(string line) { var t = line.Trim(); return t.Length == 0 || t.StartsWith("#"); }
    private static bool IsItem(string line) => line.TrimStart(' ').StartsWith("- ") || line.Trim() == "-";

    private static object ParseNode(List<string> lines, ref int i, int parentIndent, int depth)
    {
        while (i < lines.Count && Skip(lines[i])) i++;
        if (i >= lines.Count) return null;
        var indent = IndentOf(lines[i]);
        if (indent <= parentIndent) return null;
        return IsItem(lines[i]) ? ParseSequence(lines, ref i, indent, depth + 1) : ParseMapping(lines, ref i, indent, depth + 1);
    }

    private static void CheckDepth(int depth, int i)
    {
        if (depth > MaxDepth) throw new BusinessException("yaml: nested deeper than " + MaxDepth + " levels at line " + (i + 1));
    }

    private static string BodyAt(List<string> lines, int i, int indent)
    {
        var ind = IndentOf(lines[i]);
        if (ind < indent) return null;
        if (ind > indent) throw new BusinessException("yaml: unexpected indentation at line " + (i + 1));
        var body = lines[i].TrimStart(' ');
        if (body.Length > 0 && body[0] == (char)9) throw new BusinessException("yaml: a tab in the indentation at line " + (i + 1) + " - indent with spaces");
        return body;
    }

    private static List<object> ParseSequence(List<string> lines, ref int i, int indent, int depth)
    {
        CheckDepth(depth, i);
        var list = new List<object>();
        while (i < lines.Count)
        {
            if (Skip(lines[i])) { i++; continue; }
            var body = BodyAt(lines, i, indent);
            if (body == null || !(body.StartsWith("- ") || body == "-")) break;
            var content = body.Length > 2 ? body.Substring(2) : string.Empty;
            if (content.Trim().Length == 0) { i++; list.Add(ParseNode(lines, ref i, indent, depth)); continue; }

            var last = content.TrimEnd();
            var quoted = last.Length >= 2 && ((last[0] == '"' && last[last.Length - 1] == '"') || (last[0] == (char)39 && last[last.Length - 1] == (char)39));
            if (!quoted && (content.Contains(": ") || content.EndsWith(":")))
            {

                lines[i] = new string(' ', indent + 2) + content;
                list.Add(ParseMapping(lines, ref i, indent + 2, depth + 1));
            }
            else { list.Add(ScalarOf(content)); i++; }
        }
        return list;
    }

    private static readonly Regex Block = new Regex(@"^\|(?:([1-9])([+-]?)|([+-]?)([1-9]?))$");

    private static Dictionary<string, object> ParseMapping(List<string> lines, ref int i, int indent, int depth)
    {
        CheckDepth(depth, i);
        var map = new Dictionary<string, object>();
        while (i < lines.Count)
        {
            if (Skip(lines[i])) { i++; continue; }
            var body = BodyAt(lines, i, indent);
            if (body == null || body.StartsWith("- ")) break;
            var colon = body.IndexOf(':');
            if (colon < 0) throw new BusinessException("yaml: expected 'key: value' at line " + (i + 1));
            var key = body.Substring(0, colon).Trim();
            if (map.ContainsKey(key)) throw new BusinessException("yaml: the key '" + key + "' twice in one mapping at line " + (i + 1));
            var rest = body.Substring(colon + 1).Trim();
            i++;
            var block = Block.Match(rest);
            if (block.Success) map[key] = BlockText(lines, ref i, indent, block);
            else if (rest.Length == 0) map[key] = Nested(lines, ref i, indent, depth);
            else map[key] = ScalarOf(rest);
        }
        return map;
    }

    private static string BlockText(List<string> lines, ref int i, int indent, Match block)
    {
        var chomp = block.Groups[2].Value + block.Groups[3].Value;
        var digit = block.Groups[1].Value + block.Groups[4].Value;
        var sb = new StringBuilder();
        var blockIndent = digit.Length > 0 ? indent + int.Parse(digit) : -1;
        while (i < lines.Count && (lines[i].Trim().Length == 0 || IndentOf(lines[i]) > indent))
        {
            if (lines[i].Trim().Length > 0 && blockIndent < 0) blockIndent = IndentOf(lines[i]);
            sb.Append(lines[i].Length >= blockIndent && blockIndent >= 0 ? lines[i].Substring(Math.Min(blockIndent, lines[i].Length)) : string.Empty).Append('\n');
            i++;
        }

        return chomp == "+" ? sb.ToString() : sb.ToString().TrimEnd('\n') + (chomp == "" ? "\n" : string.Empty);
    }

    private static object Nested(List<string> lines, ref int i, int indent, int depth)
    {

        var next = i;
        while (next < lines.Count && Skip(lines[next])) next++;
        if (next < lines.Count && IndentOf(lines[next]) == indent && IsItem(lines[next]))
        {
            i = next;
            return ParseSequence(lines, ref i, indent, depth + 1);
        }
        var save = i;
        var node = ParseNode(lines, ref i, indent, depth);
        if (node == null) i = save;
        return node;
    }

    private static object ScalarOf(string s)
    {
        s = s.Trim();
        if (s == "~" || s == "null") return null;
        if (s == "[]") return new List<object>();
        if (s == "{}") return new Dictionary<string, object>();
        if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
        {
            var inner = s.Substring(1, s.Length - 2);
            var sb = new StringBuilder();
            for (var k = 0; k < inner.Length; k++)
            {
                if (inner[k] == '\\' && k + 1 < inner.Length)
                {
                    k++;
                    sb.Append(inner[k] == 'n' ? '\n' : inner[k] == 't' ? '\t' : inner[k]);
                }
                else sb.Append(inner[k]);
            }
            return sb.ToString();
        }
        if (s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'') return s.Substring(1, s.Length - 2).Replace("''", "'");
        var hash = s.IndexOf(" #", StringComparison.Ordinal);
        return hash > 0 ? s.Substring(0, hash).Trim() : s;
    }

    public static Dictionary<string, object> Map(Dictionary<string, object> m, string key) =>
        m != null && m.TryGetValue(key, out var v) && v is Dictionary<string, object> d ? d : new Dictionary<string, object>();

    public static IEnumerable<Dictionary<string, object>> Seq(Dictionary<string, object> m, string key) =>
        m != null && m.TryGetValue(key, out var v) && v is List<object> l ? l.OfType<Dictionary<string, object>>() : Enumerable.Empty<Dictionary<string, object>>();

    public static List<string> Scalars(Dictionary<string, object> m, string key) =>
        m != null && m.TryGetValue(key, out var v) && v is List<object> l ? l.Select(x => x as string ?? x?.ToString() ?? "").Where(x => x.Length > 0).ToList() : new List<string>();

    public static bool Has(Dictionary<string, object> m, string key) => m != null && m.ContainsKey(key);

    public static string Str(Dictionary<string, object> m, string key, string fallback = "") =>
        m != null && m.TryGetValue(key, out var v) && v != null ? (v as string ?? v.ToString()) : fallback;

    public static bool IsBool(string s) => s == "true" || s == "false" || s == "yes" || s == "no";
    public static bool BoolOf(string s, bool fallback) => IsBool(s) ? (s == "true" || s == "yes") : fallback;

    public static bool BoolOf(Dictionary<string, object> m, string key, bool fallback) =>
        m != null && m.TryGetValue(key, out var v) && v is string s ? BoolOf(s, fallback) : fallback;
}
