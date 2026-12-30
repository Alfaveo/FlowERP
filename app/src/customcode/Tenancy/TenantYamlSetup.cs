namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static Yaml;
using static YamlSet;

public static partial class TenantYaml
{

    private static void ExportSetup(YamlWriter w, AppDatabase db, Tenant tenant)
    {
        var purposes = Scope.Stamped(tenant, db.PurposeSet).ToList().Where(p => !string.IsNullOrWhiteSpace(p.Code)).OrderBy(p => p.Code, StringComparer.Ordinal).ToList();
        PurposeFields.WriteList(w, 0, "purposes", purposes, "code", p => p.Code);
        var categories = Scope.Stamped(tenant, db.CostCategorySet).ToList().Where(c => !string.IsNullOrWhiteSpace(c.Code)).OrderBy(c => c.Code, StringComparer.Ordinal).ToList();
        CostCategoryFields.WriteList(w, 0, "costCategories", categories, "code", c => c.Code);
        var s = TenantSettings.Of(db, tenant);
        if (s != null)
        {
            w.Open(0, "financeSettings");
            FinanceFields.Write(w, 1, s);
        }
    }

    private static void ImportSetup(AppDatabase db, Dictionary<string, object> root, Tenant tenant, Result r)
    {
        var purposes = Seq(root, "purposes").ToList();
        if (purposes.Count > 0)
        {
            var own = Scope.Stamped(tenant, db.PurposeSet).ToList();
            var rows = new List<(Dictionary<string, object> Node, Purpose Purpose)>();
            foreach (var x in purposes)
            {
                var code = Str(x, "code").Trim();
                var p = own.FirstOrDefault(v => SameCode(v.Code, code));
                var created = p == null;
                if (created)
                {
                    p = db.PurposeSet.Add(new Purpose { Tenant = tenant, TenantCode = tenant.Code, Code = code, Name = Str(x, "name", code), Active = true, Kind = PurposeKind.OTHER });
                    own.Add(p);
                }
                rows.Add((x, p));
                r.Count("purposes", created, PurposeFields.Read(db, x, p));
            }
            db.SaveChanges();

            foreach (var (x, p) in rows.Where(t => t.Node.ContainsKey("parent")))
            {
                var parentCode = Str(x, "parent").Trim();
                var parent = parentCode.Length == 0 ? null : own.FirstOrDefault(v => SameCode(v.Code, parentCode));
                if (p.Parent?.Id != parent?.Id) { p.Parent = parent; MarkUpdated(r, "purposes"); }
            }
            db.SaveChanges();
        }

        var categories = Seq(root, "costCategories").ToList();
        if (categories.Count > 0)
        {
            var own = Scope.Stamped(tenant, db.CostCategorySet).ToList();
            var ownPurposes = Scope.Stamped(tenant, db.PurposeSet).ToList();
            foreach (var x in categories)
            {
                var code = Str(x, "code").Trim();
                var c = own.FirstOrDefault(v => SameCode(v.Code, code));
                var created = c == null;
                if (created)
                {
                    c = db.CostCategorySet.Add(new CostCategory { Tenant = tenant, TenantCode = tenant.Code, Code = code, Name = Str(x, "name", code), Description = "" });
                    own.Add(c);
                }
                var changed = CostCategoryFields.Read(db, x, c);
                if (x.ContainsKey("defaultPurpose"))
                {
                    var pc = Str(x, "defaultPurpose").Trim();
                    var purpose = pc.Length == 0 ? null : ownPurposes.FirstOrDefault(v => SameCode(v.Code, pc));
                    if (c.DefaultPurpose?.Id != purpose?.Id) { c.DefaultPurpose = purpose; changed = true; }
                }
                r.Count("costCategories", created, changed);
            }
            db.SaveChanges();
        }

        var finance = Map(root, "financeSettings");
        if (finance.Count > 0)
        {
            var s = TenantSettings.Ensure(db, tenant);
            r.Count("financeSettings", false, FinanceFields.Read(db, finance, s));
            db.SaveChanges();
        }
    }

    private static void MarkUpdated(Result r, string section)
    {
        if (r.Sections.TryGetValue(section, out var c) && c[2] > 0) { c[2]--; c[1]++; }
    }

    private static bool SameCode(string a, string b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    private static void ValidateSetup(AppDatabase db, Dictionary<string, object> root, Result r)
    {
        var tenant = TenantContext.ByCode(db, Str(Map(root, "tenant"), "code").Trim().ToUpperInvariant());
        var stored = tenant == null ? new List<Purpose>() : Scope.Stamped(tenant, db.PurposeSet).ToList();
        var filePurposes = Seq(root, "purposes").ToList();
        var codes = ValidateCoded(filePurposes, "purposes", r, PurposeFields.Check);

        string KindOf(string code)
        {
            var node = filePurposes.FirstOrDefault(x => SameCode(Str(x, "code"), code));
            var k = node != null ? Str(node, "kind").Trim().ToUpperInvariant() : "";
            if (k.Length > 0) return k;
            return stored.FirstOrDefault(v => SameCode(v.Code, code))?.Kind?.Code ?? (node != null ? PurposeKind.OTHER.Code : "");
        }
        string ParentOf(string code)
        {
            var node = filePurposes.FirstOrDefault(x => SameCode(Str(x, "code"), code));
            if (node != null && node.ContainsKey("parent")) return Str(node, "parent").Trim();
            return stored.FirstOrDefault(v => SameCode(v.Code, code))?.Parent?.Code ?? "";
        }
        foreach (var x in filePurposes)
        {
            var code = Str(x, "code").Trim();
            var parent = Str(x, "parent").Trim();
            if (parent.Length == 0) continue;
            var known = codes.Contains(parent, StringComparer.OrdinalIgnoreCase) || stored.Any(v => SameCode(v.Code, parent));
            if (!known || SameCode(parent, code) || KindOf(parent) != PurposeKind.INTERNAL_PRODUCT.Code || ParentOf(parent).Length > 0)
                r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlPurposeParent, code, parent));
        }

        var categories = Seq(root, "costCategories").ToList();
        ValidateCoded(categories, "costCategories", r, CostCategoryFields.Check);
        foreach (var x in categories)
        {
            var pc = Str(x, "defaultPurpose").Trim();
            if (pc.Length > 0 && !codes.Contains(pc, StringComparer.OrdinalIgnoreCase) && !stored.Any(v => SameCode(v.Code, pc)))
                r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlDefaultPurpose, Str(x, "code").Trim(), pc));
        }

        FinanceFields.Check(Map(root, "financeSettings"), "financeSettings", r.Errors);
    }

    private static List<string> ValidateCoded(List<Dictionary<string, object>> rows, string section, Result r, Action<Dictionary<string, object>, string, List<string>> check, bool requireName = true)
    {
        var codes = new List<string>();
        foreach (var x in rows)
        {
            var code = Str(x, "code").Trim();
            if (code.Length == 0 || (requireName && Str(x, "name").Trim().Length == 0))
                r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlCodeName, section));
            codes.Add(code);
            check(x, $"{section} {code}", r.Errors);
        }
        Duplicates(codes, section + ".code", r);
        return codes;
    }

    private static readonly YamlFields<Purpose> PurposeFields = new YamlFields<Purpose>()
        .Str("name", x => x.Name, (x, v) => x.Name = v)
        .Code("kind", x => x.Kind, (x, v) => x.Kind = v, "OTHER")
        .Bool("active", x => x.Active, (x, v) => x.Active = v, true)
        .Out("parent", x => x.Parent?.Code ?? "");

    private static readonly YamlFields<CostCategory> CostCategoryFields = new YamlFields<CostCategory>()
        .Str("name", x => x.Name, (x, v) => x.Name = v)
        .Text("description", x => x.Description, (x, v) => x.Description = v)
        .Bool("variable", x => x.Variable, (x, v) => x.Variable = v, false)
        .Bool("recurring", x => x.Recurring, (x, v) => x.Recurring = v, false)
        .Bool("archived", x => x.Archived, (x, v) => x.Archived = v, false)
        .Out("defaultPurpose", x => x.DefaultPurpose?.Code ?? "");

    private static readonly YamlFields<Settings> FinanceFields = new YamlFields<Settings>()
        .Dec("contributionPercent", s => s.FinanceContributionPercent, (s, v) => s.FinanceContributionPercent = v, "0.##", s => s.FinanceContributionPercent)
        .Dec("minimumCash", s => s.FinanceMinimumCash, (s, v) => s.FinanceMinimumCash = v, "0.##", s => s.FinanceMinimumCash)
        .Long("warningWeeks", s => s.FinanceWarningWeeks, (s, v) => s.FinanceWarningWeeks = v)
        .Long("salaryPayDay", s => s.FinanceSalaryPayDay, (s, v) => s.FinanceSalaryPayDay = v)
        .Bool("labourFromMakej", s => s.FinanceLabourFromMakej, (s, v) => s.FinanceLabourFromMakej = v, false)
        .Str("group", s => s.FinanceGroup, (s, v) => s.FinanceGroup = v.Trim())
        .Str("fxAccounts", s => s.FinanceFxAccounts, (s, v) => s.FinanceFxAccounts = v.Trim())
        .Str("ownerAccounts", s => s.FinanceOwnerAccounts, (s, v) => s.FinanceOwnerAccounts = v.Trim())
        .Text("productWords", s => s.FinanceProductWords, (s, v) => s.FinanceProductWords = FinanceProducts.Clean(v))
        .Code("vatPeriod", s => s.FinanceVatPeriod, (s, v) => s.FinanceVatPeriod = v, "")
        .Long("ordersCutoffDay", s => s.FinanceOrdersCutoffDay, (s, v) => s.FinanceOrdersCutoffDay = v)
        .With((w, l, s) => { }, null, (m, where, errors) =>
        {
            var dayText = Str(m, "ordersCutoffDay").Trim();
            if (long.TryParse(dayText, out var day) && !Fin.OrdersCutoffDayValid(day))
                errors.Add(string.Format(App.Translations.MsgExpOutOfRange, where, "ordersCutoffDay", dayText, 1, 31));
            if (FinanceProducts.Invalid(Str(m, "productWords")) is { Length: > 0 } line)
                errors.Add($"{where}.productWords: " + string.Format(App.Translations.MsgFinProductWordsLine, line));
        })
        .Date("closedThrough", s => s.FinanceClosedThrough, (s, v) => s.FinanceClosedThrough = v);
}
