namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static Yaml;

public static class ConfigVersions
{
    public const string RevertPrefix = "# revert: ";

    public sealed class Note
    {
        public string Reason = "";
        public Origin Origin;
        public string Changes;
        public bool ArchiveMissing;
    }

    public static IQueryable<TenantConfigVersion> Of(AppDatabase db, Tenant tenant)
    {
        var tid = tenant?.Id ?? Guid.Empty;
        return db.TenantConfigVersionSet.Where(v => v.Tenant != null && v.Tenant.Id == tid);
    }

    public static IQueryable<TenantConfigVersion> Visible(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        ConfigTools.CanUse(db, ctx) ? Of(db, TenantContext.Current(db, ctx)).OrderByDescending(v => v.Number) : Of(db, null);

    public static TenantConfigVersion Latest(AppDatabase db, Tenant tenant) => Of(db, tenant).OrderByDescending(v => v.Number).FirstOrDefault();

    public static TenantConfigVersion Record(AppDatabase db, Tenant tenant, IBusinessContext<UserProfile> ctx, Note note, string changes)
    {
        if (tenant == null) return null;
        var yaml = TenantYaml.Export(db, tenant);
        var fingerprint = ConfigTools.Fingerprint(yaml);
        var latest = Latest(db, tenant);
        if (latest != null && latest.Fingerprint == fingerprint) return latest;
        var user = ctx == null ? null : TenantContext.UserOf(ctx);
        var version = db.TenantConfigVersionSet.Add(new TenantConfigVersion
        {
            Tenant = tenant,
            TenantCode = tenant.Code,
            Number = (latest?.Number ?? 0) + 1,
            Fingerprint = fingerprint,
            Yaml = yaml,
            User = user,
            Actor = user?.Name ?? "",
            Origin = note?.Origin ?? Origin.IMPORT,
            Reason = Cut(note?.Reason, 500),
            Changes = Cut(note?.Changes ?? changes, 4000),
        });
        App.Log.Info($"[Config] {tenant.Code}: version {version.Number} ({version.Origin?.Code}).");
        return version;
    }

    public static TenantConfigVersion Ensure(AppDatabase db, Tenant tenant)
    {
        var first = Latest(db, tenant) == null;
        return Record(db, tenant, null, new Note
        {
            Origin = Origin.NONE,
            Reason = first ? App.Translations.MsgConfigVersionFirst : App.Translations.MsgConfigVersionOutside,
            Changes = "",
        }, "");
    }

    public static TenantConfigVersion Get(AppDatabase db, IBusinessContext<UserProfile> ctx, long number)
    {
        if (number <= 0 || !ConfigTools.CanUse(db, ctx)) return null;
        return Of(db, TenantContext.Current(db, ctx)).FirstOrDefault(v => v.Number == number);
    }

    public static long RevertOf(string yaml)
    {
        var line = (yaml ?? "").Replace("\r", "").Split('\n').FirstOrDefault(l => l.StartsWith(RevertPrefix, StringComparison.Ordinal));
        return line != null && long.TryParse(line.Substring(RevertPrefix.Length).Trim(), out var n) ? n : 0;
    }

    public static void Archive(AppDatabase db, Tenant tenant, Dictionary<string, object> root, TenantYaml.Result r, bool apply)
    {
        if (tenant == null || root == null) return;
        if (root.ContainsKey("purposes"))
        {
            var codes = Codes(root, "purposes");
            foreach (var p in Scope.Stamped(tenant, db.PurposeSet).ToList().Where(p => p.Active && !string.IsNullOrWhiteSpace(p.Code) && !codes.Contains(p.Code.Trim())))
            {
                Mark(r, "purposes", p.Code);
                if (apply) p.Active = false;
            }
        }
        if (root.ContainsKey("costCategories"))
        {
            var codes = Codes(root, "costCategories");
            foreach (var c in Scope.Stamped(tenant, db.CostCategorySet).ToList().Where(c => !c.Archived && !string.IsNullOrWhiteSpace(c.Code) && !codes.Contains(c.Code.Trim())))
            {
                Mark(r, "costCategories", c.Code);
                if (apply) c.Archived = true;
            }
        }
        if (root.ContainsKey("processes"))
        {
            var listed = ProcessYaml.Parse(root).GroupBy(d => d.Code ?? "", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var templates = db.DefaultActivitySet.ToList();
            foreach (var p in db.ProcessSet.ToList().Where(p => p.Tenant != null && p.Tenant.Id == tenant.Id))
            {
                if (!listed.TryGetValue(p.Code ?? "", out var dto))
                {
                    if (p.Archived) continue;
                    Mark(r, "processes", p.Code);
                    if (apply) p.Archived = true;
                    continue;
                }
                var names = new HashSet<string>(dto.Templates.Select(t => t.Name ?? ""), StringComparer.OrdinalIgnoreCase);
                foreach (var t in templates.Where(t => t.Process != null && t.Process.Id == p.Id && !t.Archived && !names.Contains(t.Name ?? "")))
                {
                    Mark(r, "processes", $"{p.Code} template {t.Name}");
                    if (apply) t.Archived = true;
                }
            }
        }
    }

    private static HashSet<string> Codes(Dictionary<string, object> root, string section) =>
        new HashSet<string>(Seq(root, section).Select(x => Str(x, "code").Trim()), StringComparer.OrdinalIgnoreCase);

    private static void Mark(TenantYaml.Result r, string section, string key)
    {
        r.Changes.Add(new TenantYaml.Change { Section = section, Key = key ?? "", Kind = "archive" });
        if (r.DryRun) r.Warnings.Add(string.Format(App.Translations.MsgConfigVersionArchived, section, key));
    }

    private static string Cut(string text, int max) => (text ?? "").Length <= max ? text ?? "" : text.Substring(0, max);

    public static object Propose(AppDatabase db, IBusinessContext<UserProfile> ctx, string yaml, string baseFingerprint, string summary)
    {
        if (!ConfigTools.CanUse(db, ctx)) return new { Refused = "Only a developer or the OWNER of the current company works with its configuration." };
        var tenant = TenantContext.Current(db, ctx);
        var fingerprint = (baseFingerprint ?? "").Trim();
        if (fingerprint.Length == 0)
            return new { Saved = false, Error = "BaseFingerprint is required: the Fingerprint of ConfigRead the proposal started from." };
        var body = ConfigScreen.Body(yaml);
        var check = ConfigTools.Dry(db, ctx, tenant, body, out _);
        if (check.Errors.Count > 0)
            return new { Saved = false, check.Errors };
        var current = ConfigTools.Fingerprint(TenantYaml.Export(db, tenant));
        var template = ActivityTemplates.Shared(db, AiSuggestions.Kind);
        var person = TenantContext.UserOf(ctx);
        var text = (summary ?? "").Trim();
        var head = ConfigScreen.BasePrefix + fingerprint + "\n"
            + string.Concat(text.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(l => ConfigScreen.SummaryPrefix + l + "\n"));
        var task = ActivityEngine.Add(db, template, new ActivityEngine.Links(), Clock.Today.AddDays(template.DueInDays),
            App.Translations.MsgConfigProposalDescription + "\n\n```yaml\n" + head + body.TrimEnd() + "\n```\n", ActivitySource.AI);
        task.Name = Cut(string.Format(App.Translations.MsgConfigProposalName, FirstLine(text)), 200);
        task.Tenant = tenant;
        task.TenantCode = tenant.Code;
        task.Reason = Cut(text, 1000);
        task.ReasonOrigin = Origin.AI;
        task.Origin = Origin.AI;
        if (person != null) { task.Owner = person; task.Team = string.Empty; }
        db.SaveChanges();
        return new
        {
            Saved = true,
            ConfigurationSaved = false,
            Task = task.Name,
            Screen = "Settings > Configuration",
            BaseFingerprint = fingerprint,
            Stale = fingerprint != current,
            check.Warnings,
            Changes = check.Changes.Select(c => c.ToString()).ToList(),
        };
    }

    private static string FirstLine(string text)
    {
        var line = (text ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length <= 120 ? line : line.Substring(0, 120) + "...";
    }
}
