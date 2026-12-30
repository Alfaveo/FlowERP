namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class ActivityTemplatesYaml
{
    public class ActivityTemplatesDto
    {
        public List<DefaultActivitySettingsDto> DefaultActivities { get; set; } = new List<DefaultActivitySettingsDto>();
    }

    public class DefaultActivitySettingsDto
    {
        public string Key { get; set; }
        public Guid? Id { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public string Description { get; set; }
        public long? DaysOffset { get; set; }
        public bool? Archived { get; set; }
        public string StepVisibility { get; set; }
        public string OwnerRule { get; set; }
        public string TriggerEvent { get; set; }
        public List<ActivityRuleDto> Rules { get; set; }
    }

    public class ActivityRuleDto
    {
        public string Outcome { get; set; }
        public string NextActivityKey { get; set; }
    }

    public static ActivityTemplatesDto BuildExport(AppDatabase db, Tenant tenant)
    {
        var dto = new ActivityTemplatesDto();
        var templates = TemplatesOf(db, tenant).OrderBy(t => t.Name).ToList();
        var rules = Scope.OfTenant(db, tenant, db.ActivityRuleSet).ToList();
        foreach (var t in templates)
        {
            var row = new DefaultActivitySettingsDto
            {
                Key = KeyOf(t),
                Id = t.Id,
                Name = t.Name,
                Type = t.Type?.Code,
                Description = t.Description,
                DaysOffset = t.DueInDays,
                Archived = t.Archived,
                StepVisibility = t.Visibility?.Code,
                OwnerRule = t.OwnerRule?.Code,
                TriggerEvent = t.TriggerEvent,
                Rules = rules.Where(r => r.Template != null && r.Template.Id == t.Id)
                    .Select(r => new ActivityRuleDto { Outcome = r.Outcome?.Code, NextActivityKey = r.NextTemplate == null ? null : KeyOf(r.NextTemplate) })
                    .ToList(),
            };
            dto.DefaultActivities.Add(row);
        }
        return dto;
    }

    public static string Export(AppDatabase db, Tenant tenant) => Serialize(BuildExport(db, tenant));

    private static List<DefaultActivity> TemplatesOf(AppDatabase db, Tenant tenant)
    {
        var processes = Scope.OfTenant(db, tenant, db.ProcessSet).Select(p => p.Id).ToList();
        return db.DefaultActivitySet.Where(t => t.Process == null || processes.Contains(t.Process.Id)).ToList();
    }

    public static string KeyOf(DefaultActivity t)
    {
        var slug = new string((t.Name ?? string.Empty).ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
        while (slug.Contains("--")) slug = slug.Replace("--", "-");
        slug = slug.Trim('-');
        return (string.IsNullOrEmpty(slug) ? "template" : slug) + "-" + t.Id.ToString("N").Substring(0, 6);
    }

    public static string Serialize(ActivityTemplatesDto dto)
    {
        var w = new YamlWriter(YamlStyle.Activity);
        w.Open(0, "defaultActivities");
        foreach (var t in dto.DefaultActivities)
        {
            w.Item(1, "key", t.Key);
            if (t.Id != null) w.Plain(2, "id", t.Id.Value.ToString("D"));
            w.Line(2, "name", t.Name);
            w.Line(2, "type", t.Type);
            w.Text(2, "description", t.Description);
            if (t.DaysOffset != null) w.Plain(2, "daysOffset", t.DaysOffset.Value.ToString(CultureInfo.InvariantCulture));
            if (t.Archived != null) w.Plain(2, "archived", t.Archived.Value ? "true" : "false");
            w.Line(2, "stepVisibility", t.StepVisibility);
            w.Line(2, "ownerRule", t.OwnerRule);
            w.Line(2, "triggerEvent", t.TriggerEvent);
            w.List(2, "rules", t.Rules ?? new List<ActivityRuleDto>(), (r, level) => { w.Item(level, "outcome", r.Outcome); w.Line(level + 1, "nextActivityKey", r.NextActivityKey); });
        }
        return w.ToString();
    }

    public static string Import(AppDatabase db, Tenant tenant, string yaml)
    {
        var dto = Deserialize(yaml);
        return Import(db, tenant, dto);
    }

    public static string Import(AppDatabase db, Tenant tenant, ActivityTemplatesDto dto)
    {
        if (dto == null || dto.DefaultActivities == null)
            throw new BusinessException(App.Translations.MsgActivityYamlNoTemplates);
        var created = 0;
        var updated = 0;
        var existing = TemplatesOf(db, tenant);
        var byKey = new Dictionary<string, DefaultActivity>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in dto.DefaultActivities)
        {
            if (string.IsNullOrWhiteSpace(row.Name))
                throw new BusinessException(string.Format(App.Translations.MsgActivityYamlNoName, row.Key ?? "?"));
            var t = (row.Id != null ? existing.FirstOrDefault(x => x.Id == row.Id.Value) : null)
                ?? existing.FirstOrDefault(x => string.Equals(x.Name, row.Name, StringComparison.OrdinalIgnoreCase));
            if (t == null)
            {
                t = db.DefaultActivitySet.Add(new DefaultActivity
                {
                    Name = row.Name,
                    Description = string.Empty,
                    TriggerEvent = string.Empty,
                    DueInDays = 0,
                    Archived = false,
                    Type = ActivityType.TASK,
                    OwnerRule = ActivityOwnerRule.SALES,
                    Visibility = ActivityVisibility.BUSINESS,
                });
                existing.Add(t);
                created++;
            }
            else updated++;

            t.Name = row.Name;

            if (row.Description != null) t.Description = row.Description.TrimEnd('\n');
            if (row.TriggerEvent != null) t.TriggerEvent = row.TriggerEvent.Trim();
            if (row.DaysOffset != null) t.DueInDays = row.DaysOffset.Value;
            if (row.Archived != null) t.Archived = row.Archived.Value;
            if (!string.IsNullOrWhiteSpace(row.Type)) t.Type = ActivityTemplates.Codebook(t.Type ?? ActivityType.TASK, row.Type);
            if (!string.IsNullOrWhiteSpace(row.OwnerRule)) t.OwnerRule = ActivityTemplates.Codebook(t.OwnerRule ?? ActivityOwnerRule.SALES, row.OwnerRule);
            if (!string.IsNullOrWhiteSpace(row.StepVisibility)) t.Visibility = ActivityTemplates.Codebook(t.Visibility ?? ActivityVisibility.BUSINESS, row.StepVisibility);
            if (!string.IsNullOrWhiteSpace(row.Key)) byKey[row.Key] = t;
        }

        var rules = 0;
        var allRules = Scope.OfTenant(db, tenant, db.ActivityRuleSet).ToList();
        foreach (var row in dto.DefaultActivities)
        {
            if (row.Rules == null)
                continue;
            var t = byKey.TryGetValue(row.Key ?? string.Empty, out var found) ? found
                : existing.First(x => string.Equals(x.Name, row.Name, StringComparison.OrdinalIgnoreCase));
            var mine = allRules.Where(r => r.Template != null && r.Template.Id == t.Id).ToList();
            var wanted = new List<(ActivityOutcome Outcome, DefaultActivity Next)>();
            foreach (var r in row.Rules)
            {
                var outcome = ActivityTemplates.Codebook<ActivityOutcome>(null, r.Outcome);
                if (outcome == null)
                    throw new BusinessException(string.Format(App.Translations.MsgActivityYamlUnknownOutcome, row.Name, r.Outcome));
                DefaultActivity next = null;
                if (!string.IsNullOrWhiteSpace(r.NextActivityKey))
                {
                    if (!byKey.TryGetValue(r.NextActivityKey, out next))
                        next = existing.FirstOrDefault(x => KeyOf(x) == r.NextActivityKey)
                            ?? throw new BusinessException(string.Format(App.Translations.MsgActivityYamlUnknownKey, row.Name, r.Outcome, r.NextActivityKey));
                }
                wanted.Add((outcome, next));
            }
            foreach (var stale in mine.Where(m => !wanted.Any(w => w.Outcome.Code == m.Outcome?.Code && (w.Next?.Id) == (m.NextTemplate?.Id))))
                db.ActivityRuleSet.Delete(stale);
            foreach (var w in wanted.Where(w => !mine.Any(m => m.Outcome?.Code == w.Outcome.Code && (m.NextTemplate?.Id) == (w.Next?.Id))))
            {
                db.ActivityRuleSet.Add(new ActivityRule { Template = t, Outcome = w.Outcome, NextTemplate = w.Next, Tenant = tenant, TenantCode = tenant?.Code ?? "" });
                rules++;
            }
        }
        var message = string.Format(App.Translations.MsgActivityYamlImported, created, updated, rules);
        App.Log.Info("ActivityTemplatesYaml.Import: " + message);
        return message;
    }

    public static ActivityTemplatesDto Deserialize(string yaml)
    {
        var root = Yaml.Parse(yaml) as Dictionary<string, object>;
        if (!(root != null && root.TryGetValue("defaultActivities", out var list) && list is List<object>))
            throw new BusinessException(App.Translations.MsgActivityYamlNoTemplateList);
        var dto = new ActivityTemplatesDto();
        foreach (var m in Yaml.Seq(root, "defaultActivities"))
        {
            var id = Str(m, "id");
            var days = Str(m, "daysOffset");
            var archived = Str(m, "archived");
            dto.DefaultActivities.Add(new DefaultActivitySettingsDto
            {
                Key = Str(m, "key"),
                Id = !string.IsNullOrWhiteSpace(id) && Guid.TryParse(id, out var g) ? g : null,
                Name = Str(m, "name"),
                Type = Str(m, "type"),
                Description = Str(m, "description"),
                DaysOffset = !string.IsNullOrWhiteSpace(days) && long.TryParse(days, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : null,
                Archived = string.IsNullOrWhiteSpace(archived) ? null : archived == "true",
                StepVisibility = Str(m, "stepVisibility"),
                OwnerRule = Str(m, "ownerRule"),
                TriggerEvent = Str(m, "triggerEvent"),

                Rules = m.TryGetValue("rules", out var rules) && rules is List<object>
                    ? Yaml.Seq(m, "rules").Select(r => new ActivityRuleDto { Outcome = Str(r, "outcome"), NextActivityKey = Str(r, "nextActivityKey") }).ToList()
                    : null,
            });
        }
        return dto;
    }

    private static string Str(Dictionary<string, object> m, string key) => m.TryGetValue(key, out var v) ? v as string : null;
}
