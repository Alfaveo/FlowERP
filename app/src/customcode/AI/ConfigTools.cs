namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

public static class ConfigTools
{
    public const int MaxYaml = 500_000;
    private const string NoRight = "Only a developer or the OWNER of the current company works with its configuration.";

    public static bool CanUse(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!AiTools.CanRead(db, ctx)) return false;
        var tenant = TenantContext.Current(db, ctx);
        if (tenant == null || !TenancyUi.CanManage(db, ctx, tenant)) return false;
        return TenancyUi.IsDeveloper(ctx) || TenantContext.Membership(db, ctx, tenant)?.Role?.Code == TenantRole.OWNER.Code;
    }

    private static object Refused() => new { Refused = NoRight };

    public static bool AiOn(AppDatabase db, IBusinessContext<UserProfile> ctx) => Advisors.IsOnHere(db, ctx, Advisors.ConfigAi);

    public static object Propose(AppDatabase db, IBusinessContext<UserProfile> ctx, string yaml, string baseFingerprint, string summary) =>
        !CanUse(db, ctx) ? Refused() : !AiOn(db, ctx) ? new { Refused = "The configuration with AI is turned off in this company." } : ConfigVersions.Propose(db, ctx, yaml, baseFingerprint, summary);

    public static object Vocabulary(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        CanUse(db, ctx) ? CoreVocabulary.Of(db, TenantContext.Current(db, ctx)) : Refused();

    public static object Presets(AppDatabase db, IBusinessContext<UserProfile> ctx) => !CanUse(db, ctx) ? Refused() : new[]
    {
        Preset("services-software", "Services and software: projects, hourly work, support", App.Resources.services_software_yaml),
        Preset("saas-subscriptions", "SaaS: monthly and yearly subscriptions, onboarding", App.Resources.saas_subscriptions_yaml),
        Preset("project-delivery", "Project delivery and logistics: projects, transport, subcontractors", App.Resources.project_delivery_yaml),
        Preset("manufacturing", "Manufacturing: custom production, warehouse, material purchasing, installation", App.Resources.manufacturing_yaml),
    };

    private static object Preset(string name, string about, Jetveo.Runtime.Api.Documents.IFile file)
    {
        using (file) return new { Name = name, About = about, Yaml = Encoding.UTF8.GetString(file.Content).TrimStart((char)0xFEFF) };
    }

    public static object Read(AppDatabase db, IBusinessContext<UserProfile> ctx, string section)
    {
        if (!CanUse(db, ctx)) return Refused();
        var tenant = TenantContext.Current(db, ctx);
        var yaml = TenantYaml.Export(db, tenant);
        var sections = Split(yaml);
        var name = (section ?? "").Trim();
        if (name.Length > 0 && !sections.ContainsKey(name))
            return new { Tenant = tenant.Code, Error = $"No section '{name}'.", Sections = sections.Keys.ToList(), Fingerprint = Fingerprint(yaml) };
        return new { Tenant = tenant.Code, Section = name, Yaml = name.Length > 0 ? sections[name] : yaml, Sections = sections.Keys.ToList(), Fingerprint = Fingerprint(yaml) };
    }

    public static object Check(AppDatabase db, IBusinessContext<UserProfile> ctx, string yaml, string baseFingerprint)
    {
        if (!CanUse(db, ctx)) return Refused();
        var tenant = TenantContext.Current(db, ctx);
        var current = Fingerprint(TenantYaml.Export(db, tenant));
        var r = Dry(db, ctx, tenant, yaml, out var root);
        var lint = ProcessLint.Lint(db, tenant);
        return new
        {
            Tenant = tenant.Code,
            Ok = r.Ok && r.Errors.Count == 0,
            Written = false,
            r.Errors,
            r.Warnings,
            Changes = r.Changes.Select(c => new { c.Section, c.Key, c.Kind, c.Fields }).ToList(),
            r.Impacts,
            r.Readiness,
            Sections = Counts(root),
            Fingerprint = current,
            Stale = !string.IsNullOrWhiteSpace(baseFingerprint) && baseFingerprint.Trim() != current,
            StoredProcessLint = new { lint.Errors, lint.Warnings },
        };
    }

    public static TenantYaml.Result Dry(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, string yaml, out Dictionary<string, object> root)
    {
        var r = new TenantYaml.Result { DryRun = true };
        root = (yaml ?? "").Length > MaxYaml ? null : TenantYaml.ParseRoot(yaml, r);
        if ((yaml ?? "").Length > MaxYaml) r.Errors.Add($"The yaml is longer than {MaxYaml} characters.");
        var code = Yaml.Str(Yaml.Map(root, "tenant"), "code").Trim().ToUpperInvariant();
        if (root != null && code != tenant.Code)
            r.Errors.Add($"tenant.code must be the current company {tenant.Code} (the proposal names '{code}').");
        if (root != null && r.Errors.Count == 0) r = TenantYaml.Import(db, yaml, ctx, dryRun: true);

        if (root != null && r.Errors.Count == 0) ConfigVersions.Archive(db, tenant, root, r, apply: false);
        return r;
    }

    public static Dictionary<string, string> Split(string yaml)
    {
        var sections = new Dictionary<string, string>();
        string key = null;
        var text = new StringBuilder();
        foreach (var line in (yaml ?? "").Replace("\r", "").Split('\n'))
        {
            var top = line.Length > 0 && !char.IsWhiteSpace(line[0]) && line[0] != '#' && line[0] != '-' && line.IndexOf(':') > 0;
            if (top)
            {
                if (key != null) sections[key] = text.ToString();
                key = line.Substring(0, line.IndexOf(':')).Trim();
                text.Clear();
            }
            if (key != null && line.Length > 0) text.Append(line).Append('\n');
        }
        if (key != null) sections[key] = text.ToString();
        return sections;
    }

    public static string Fingerprint(string yaml)
    {
        var lines = (yaml ?? "").Replace("\r", "").Split('\n').Where(l => !l.StartsWith("#", StringComparison.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).ToLowerInvariant();
    }

    private static Dictionary<string, int> Counts(Dictionary<string, object> root)
    {
        var counts = new Dictionary<string, int>();
        foreach (var kv in root ?? new Dictionary<string, object>())
        {
            counts[kv.Key] = kv.Value is List<object> l ? l.Count : kv.Value is Dictionary<string, object> m ? m.Count : 1;
            if (kv.Value is Dictionary<string, object> map)
                foreach (var child in map.Where(c => c.Value is List<object>))
                    counts[kv.Key + "." + child.Key] = ((List<object>)child.Value).Count;
        }
        return counts;
    }
}
