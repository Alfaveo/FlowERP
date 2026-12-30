namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static InstanceYamlIo;
using static Yaml;

public static class InstanceYamlControls
{
    public const string Section = "controlTotals";

    private static readonly Dictionary<string, string> Catalog = new Dictionary<string, string> { ["catalog.services"] = "service", ["catalog.items"] = "item" };

    public static bool Agree(YCtx c, Dictionary<string, object> root, List<YSection> present, bool target)
    {
        if (!Has(root, Section)) return true;
        var before = c.R.Errors.Count;
        var agreed = new List<string>();
        if (!(root[Section] is List<object> all) || all.Count == 0 || all.Any(x => !(x is Dictionary<string, object>)))
        {
            c.R.Errors.Add(string.Format(App.Translations.MsgExpControlInvalid, Section));
            return false;
        }
        var n = 0;
        foreach (var total in Seq(root, Section))
        {
            var where = $"{Section}[{n++}]";
            var (path, field) = (Str(total, "section").Trim(), Str(total, "field").Trim());
            var (countText, sumText) = (Str(total, "count").Trim(), Str(total, "sum").Trim());
            long count = 0; decimal sum = 0m;
            var (rec, nodes) = Nodes(c, root, present, path);
            var f = field.Length == 0 ? null : rec?.Fields.FirstOrDefault(x => x.Yaml == field && (x.Kind == YK.Dec || x.Kind == YK.Long));
            if (rec == null || (countText.Length == 0 && sumText.Length == 0) || (countText.Length > 0 && !TryLong(countText, out count))
                || (sumText.Length > 0 && !TryDec(sumText, out sum)) || (f != null) != (sumText.Length > 0) || (f == null && field.Length > 0))
            {
                c.R.Errors.Add(string.Format(App.Translations.MsgExpControlInvalid, $"{where} ({path})"));
                continue;
            }
            var message = target ? App.Translations.MsgExpControlTarget : App.Translations.MsgExpControlFile;
            var stored = target ? nodes.Select(x => c.Resolve(rec.Kind, KeyOf(x))).Where(x => x != null)
                .GroupBy(x => ((Jetveo.Runtime.Api.Data.IBusinessEntity)x).Id).Select(g => g.First()).ToList() : null;
            if (countText.Length > 0) Compare(c, message, path, count, target ? stored.Count : nodes.Count, agreed);
            if (f != null)
                Compare(c, message, path + "." + field, sum, target
                    ? stored.Sum(x => Convert.ToDecimal(YCtx.Get(x, f.Prop) ?? 0m, CultureInfo.InvariantCulture))
                    : nodes.Sum(x => TryDec(Str(x, f.Yaml).Trim(), out var d) ? d : 0m), agreed);
        }
        c.R.Controls = agreed;
        return c.R.Errors.Count == before;
    }

    private static void Compare(YCtx c, string message, string what, decimal source, decimal found, List<string> agreed)
    {
        if (source != found) c.R.Errors.Add(string.Format(message, what, Num(source), Num(found)));
        else agreed.Add(what + " " + Num(found));
    }

    private static string KeyOf(Dictionary<string, object> node) => Has(node, YCtx.KeyMark) ? Str(node, YCtx.KeyMark) : Str(node, "code").Trim();

    private static (YRecord Rec, List<Dictionary<string, object>> Nodes) Nodes(YCtx c, Dictionary<string, object> root, List<YSection> present, string path)
    {
        if (Catalog.TryGetValue(path, out var kind)) return (c.Kinds[kind], InstanceYaml.Section(root, path).ToList());
        var section = c.Sections.FirstOrDefault(s => path == s.Path || path.StartsWith(s.Path + ".", StringComparison.Ordinal));
        if (section == null) return (null, null);
        var rec = section.Rec;
        var nodes = present.Contains(section) ? InstanceYaml.Section(root, section.Path).ToList() : new List<Dictionary<string, object>>();
        foreach (var name in path.Substring(section.Path.Length).Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var child = rec.Children.FirstOrDefault(x => x.Yaml == name);
            if (child == null) return (null, null);
            rec = child.Rec;
            nodes = nodes.SelectMany(x => InstanceYaml.ChildNodes(x, child, "").Select(y => y.Node)).ToList();
        }
        return (rec, nodes);
    }
}
