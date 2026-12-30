namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static Yaml;

public static partial class TenantYaml
{
    public sealed class Change
    {
        public string Section = "";
        public string Key = "";
        public string Kind = "";
        public List<string> Fields = new List<string>();

        public override string ToString() =>
            $"{Section} {Key} {(Kind == "create" ? "+" : Kind == "remove" ? "-" : Kind == "archive" ? "archived" : "~")}{(Fields.Count > 0 ? " (" + string.Join(", ", Fields) + ")" : "")}".Replace("  ", " ");
    }

    public sealed class Impact
    {
        public string Process = "";
        public string Phase = "";
        public string Label = "";
        public int OpenCases;
        public bool Removed;
    }

    private static readonly string[] MapSections = { "tenant", "modules", "company", "invoicing", "financeSettings" };

    private static readonly (string Path, Func<Dictionary<string, object>, string> Key, string[] Ignore)[] ListSections =
    {
        ("units", x => Str(x, "symbol").Trim().ToUpperInvariant(), new string[0]),
        ("currencies", x => Str(x, "code").Trim().ToUpperInvariant(), new[] { "default" }),
        ("numberSeries", x => Str(x, "docType").Trim().ToUpperInvariant(), new[] { "counter" }),
        ("bankAccounts", AccountKey, new string[0]),
        ("catalog.services", x => Str(x, "code").Trim(), new string[0]),
        ("catalog.items", x => Str(x, "code").Trim(), new string[0]),
        ("priceLists", x => Str(x, "name").Trim(), new string[0]),
        ("warehouses", x => Str(x, "name").Trim(), new string[0]),
        ("templates", x => Str(x, "docType").Trim().ToUpperInvariant() + "/" + Str(x, "language", "en").Trim().ToLowerInvariant(), new string[0]),
        ("integrations", x => Str(x, "partner").Trim().ToUpperInvariant(), new string[0]),
        ("purposes", x => Str(x, "code").Trim().ToUpperInvariant(), new string[0]),
        ("costCategories", x => Str(x, "code").Trim().ToUpperInvariant(), new string[0]),
        ("processes", x => Str(x, "code").Trim().ToUpperInvariant(), new string[0]),
    };

    private static string AccountKey(Dictionary<string, object> x)
    {
        var iban = PaymentQr.CleanIban(Str(x, "iban"));
        if (iban.Length == 0) iban = PaymentQr.CzechIban(Str(x, "accountPrefix"), Str(x, "accountNumber"), Str(x, "bankCode"));
        return iban.Length > 0 ? iban : $"{Str(x, "accountNumber").Trim()}/{Str(x, "bankCode").Trim()}";
    }

    private static void Plan(AppDatabase db, Dictionary<string, object> root, Result r)
    {
        var tenant = TenantContext.ByCode(db, Str(Map(root, "tenant"), "code").Trim().ToUpperInvariant());
        var current = CurrentState(db, tenant);
        foreach (var section in MapSections)
            DiffMap(section, Map(root, section), current.ContainsKey(section) ? Map(current, section) : null, section == "tenant" ? new[] { "code" } : new string[0], r);
        var processes = root.ContainsKey("processes")
            ? Seq(Yaml.Parse(ProcessYaml.Serialize(ProcessYaml.Parse(root))) as Dictionary<string, object>, "processes").ToList()
            : new List<Dictionary<string, object>>();
        var rawProcesses = Seq(root, "processes").ToList();
        foreach (var (path, key, ignore) in ListSections)
        {
            if (path == "processes")
                DiffList(path, processes, Rows(current, path), key, ignore, r, i => i < rawProcesses.Count ? rawProcesses[i] : null);
            else
                DiffList(path, Rows(root, path).ToList(), Rows(current, path), key, ignore, r);
        }
        if (tenant != null) PlanProcesses(db, tenant, root, r);
        r.Readiness = TenantReadiness.Check(db, tenant, root);
        foreach (var item in r.Readiness.Where(i => !i.Ok)) r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlNotReady, item.Text));
    }

    private static Dictionary<string, object> CurrentState(AppDatabase db, Tenant tenant)
    {
        if (tenant != null) return Yaml.Parse(Export(db, tenant)) as Dictionary<string, object> ?? new Dictionary<string, object>();
        var w = new YamlWriter(YamlStyle.Tenant);
        UnitFields.WriteList(w, 0, "units", db.UnitOfMeasureSet.ToList().OrderBy(u => u.Symbol).ToList(), "symbol", u => u.Symbol);
        CurrencyFields.WriteList(w, 0, "currencies", db.CurrencySet.ToList().OrderBy(c => c.Code).ToList(), "code", c => c.Code);
        return Yaml.Parse(w.ToString()) as Dictionary<string, object> ?? new Dictionary<string, object>();
    }

    private static List<Dictionary<string, object>> Rows(Dictionary<string, object> root, string path)
    {
        var parts = path.Split('.');
        var m = root;
        for (var i = 0; i < parts.Length - 1; i++) m = Map(m, parts[i]);
        return Seq(m, parts[parts.Length - 1]).ToList();
    }

    private static void DiffMap(string section, Dictionary<string, object> file, Dictionary<string, object> current, string[] ignore, Result r)
    {
        if (file.Count == 0) return;
        if (current == null)
        {
            r.Changes.Add(new Change { Section = section, Kind = "create" });
            r.Count(section, 0);
            return;
        }
        var fields = ChangedFields(file, current, ignore);
        if (fields.Count > 0) r.Changes.Add(new Change { Section = section, Kind = "update", Fields = fields });
        r.Count(section, false, fields.Count > 0);
    }

    private static void DiffList(string section, List<Dictionary<string, object>> file, List<Dictionary<string, object>> current,
        Func<Dictionary<string, object>, string> keyOf, string[] ignore, Result r, Func<int, Dictionary<string, object>> raw = null)
    {
        for (var i = 0; i < file.Count; i++)
        {
            var x = file[i];
            var key = keyOf(x);
            var found = current.FirstOrDefault(c => string.Equals(keyOf(c), key, StringComparison.OrdinalIgnoreCase));
            if (found == null)
            {
                r.Changes.Add(new Change { Section = section, Key = key, Kind = "create" });
                r.Count(section, 0);
                continue;
            }
            var named = raw?.Invoke(i);
            var fields = ChangedFields(x, found, ignore, named);
            if (fields.Count > 0) r.Changes.Add(new Change { Section = section, Key = key, Kind = "update", Fields = fields });
            r.Count(section, false, fields.Count > 0);
        }
    }

    private static List<string> ChangedFields(Dictionary<string, object> file, Dictionary<string, object> current, string[] ignore, Dictionary<string, object> named = null)
    {
        var fields = new List<string>();
        foreach (var kv in file)
        {
            if (ignore.Contains(kv.Key) || (named != null && !named.ContainsKey(kv.Key))) continue;

            if (kv.Key == "apiKey" && (Str(file, "apiKey") == Mask || Str(file, "apiKey").Length == 0)) continue;
            current.TryGetValue(kv.Key, out var now);
            if (Canon(kv.Value) != Canon(now)) fields.Add(kv.Key);
        }
        return fields;
    }

    private static string Canon(object v)
    {
        switch (v)
        {
            case null: return "";
            case Dictionary<string, object> m:
                return "{" + string.Join(",", m.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + ":" + Canon(k.Value))) + "}";
            case List<object> l:
                return "[" + string.Join(",", l.Select(Canon)) + "]";
        }
        var s = (v as string ?? v.ToString()).Trim();
        if (s == "yes") return "true";
        if (s == "no") return "false";
        var leadingZero = s.Length > 1 && s[0] == '0' && s[1] != '.';
        if (!leadingZero && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
            return (d / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
        return s;
    }

    private static void PlanProcesses(AppDatabase db, Tenant tenant, Dictionary<string, object> root, Result r)
    {
        var dtos = ProcessYaml.Parse(root);
        if (dtos.Count == 0) return;
        var processes = db.ProcessSet.ToList().Where(p => p.Tenant != null && p.Tenant.Id == tenant.Id).ToList();
        var changed = new HashSet<string>(r.Changes.Where(c => c.Section == "processes" && c.Kind == "update").Select(c => c.Key), StringComparer.OrdinalIgnoreCase);
        List<Sale> open = null;
        var rules = db.ActivityRuleSet.ToList();
        var templates = db.DefaultActivitySet.ToList();
        foreach (var dto in dtos)
        {
            var process = processes.FirstOrDefault(p => string.Equals(p.Code, dto.Code, StringComparison.OrdinalIgnoreCase));
            if (process == null || !changed.Contains(dto.Code)) continue;
            open ??= Scope.Stamped(tenant, db.SaleSet).ToList().Where(CaseHeader.IsOpen).ToList();
            var cases = open.Where(s => ProcessQuery.Of(db, s)?.Id == process.Id).ToList();
            var listed = new HashSet<string>(dto.Phases.Select(ph => ProcessRules.StatusByCode(ph.Status)?.Code).Where(c => c != null));
            var removed = new HashSet<string>();
            foreach (var phase in process.Phases.ToList().Where(ph => ph.Status != null && !listed.Contains(ph.Status.Code)))
            {
                removed.Add(phase.Status.Code);
                var count = cases.Count(s => s.Status?.Code == phase.Status.Code);
                r.Changes.Add(new Change { Section = "processes", Key = $"{process.Code} phase {phase.Status.Code}", Kind = "remove" });
                r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlPhaseRemoved, process.Code, phase.Status.Code, phase.Label ?? "", count));
            }

            foreach (var td in dto.Templates)
            {
                var t = templates.FirstOrDefault(x => x.Process != null && x.Process.Id == process.Id && string.Equals(x.Name, td.Name, StringComparison.OrdinalIgnoreCase));
                if (t == null) continue;
                var mine = rules.Where(x => x.Template != null && x.Template.Id == t.Id).ToList();
                var used = new HashSet<Guid>();
                foreach (var rd in td.Rules)
                {
                    var outcome = ActivityTemplates.Codebook(ActivityOutcome.DONE, rd.Outcome);
                    var rule = mine.FirstOrDefault(x => x.Outcome != null && x.Outcome.Code == outcome.Code && !used.Contains(x.Id));
                    if (rule != null) used.Add(rule.Id);
                }
                foreach (var stale in mine.Where(x => !used.Contains(x.Id)))
                {
                    r.Changes.Add(new Change { Section = "processes", Key = $"{process.Code} {t.Name} rule {stale.Name}", Kind = "remove" });
                    r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlRuleRemoved, process.Code, t.Name, stale.Name ?? stale.Outcome?.Code ?? ""));
                }
            }
            foreach (var g in cases.Where(s => s.Status != null).GroupBy(s => s.Status.Code).OrderBy(g => g.Key, StringComparer.Ordinal))
                r.Impacts.Add(new Impact
                {
                    Process = process.Code,
                    Phase = g.Key,
                    Label = process.Phases.FirstOrDefault(ph => ph.Status?.Code == g.Key)?.Label ?? g.Key,
                    OpenCases = g.Count(),
                    Removed = removed.Contains(g.Key),
                });
        }
    }
}
