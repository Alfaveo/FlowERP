namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static Yaml;

public static class ProcessYaml
{
    public sealed class ProcessDto
    {
        public string Code, Name, Kind, Description = "", Features = "", Invoicing = "ON_COMPLETED";
        public bool Archived, Default;
        public List<PhaseDto> Phases = new List<PhaseDto>();
        public List<TemplateDto> Templates = new List<TemplateDto>();
    }

    public sealed class PhaseDto
    {
        public string Status, Label, Action = "NONE", ActionLabel = "";
    }

    public sealed class TemplateDto
    {
        public string Name, Trigger = "", Type = "TASK", Owner = "SALES", Visibility = "BUSINESS", Description = "",
            Step = "NONE", Action = "NONE", Prompt = "", AiModel = "", ApiUrl = "";
        public long DueInDays = 3;
        public bool AutoComplete, Confirm, Archived;
        public List<RuleDto> Rules = new List<RuleDto>();
    }

    public sealed class RuleDto
    {
        public string Outcome = "DONE", MoveTo = "", Action = "NONE", Next = "";
    }

    public static List<ProcessDto> Parse(Dictionary<string, object> root)
    {
        var list = new List<ProcessDto>();
        foreach (var p in Seq(root, "processes"))
        {
            var dto = new ProcessDto
            {
                Code = Str(p, "code").Trim().ToUpperInvariant(),
                Name = Str(p, "name").Trim(),
                Kind = Str(p, "kind", "SERVICE").Trim().ToUpperInvariant(),
                Description = Str(p, "description"),
                Features = ProcessFeatures.Format(Str(p, "features").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)),
                Invoicing = InvoicingOf(p),
                Archived = BoolOf(p, "archived", false),
                Default = BoolOf(p, "default", false),
            };
            foreach (var ph in Seq(p, "phases"))
                dto.Phases.Add(new PhaseDto { Status = Str(ph, "status").Trim().ToUpperInvariant(), Label = Str(ph, "label").Trim(), Action = Str(ph, "action", "NONE").Trim().ToUpperInvariant(), ActionLabel = Str(ph, "actionLabel").Trim() });
            foreach (var t in Seq(p, "templates"))
            {
                var td = new TemplateDto
                {
                    Name = Str(t, "name").Trim(),
                    Trigger = Str(t, "trigger").Trim().ToUpperInvariant(),
                    Type = Str(t, "type", "TASK").Trim().ToUpperInvariant(),
                    Owner = Str(t, "owner", "SALES").Trim().ToUpperInvariant(),
                    Visibility = Str(t, "visibility", "BUSINESS").Trim().ToUpperInvariant(),
                    Description = Str(t, "description"),
                    Step = Str(t, "step", "NONE").Trim().ToUpperInvariant(),
                    Action = Str(t, "action", "NONE").Trim().ToUpperInvariant(),
                    Prompt = Str(t, "prompt"),
                    AiModel = Str(t, "aiModel").Trim(),
                    ApiUrl = Str(t, "apiUrl").Trim(),
                    DueInDays = long.TryParse(Str(t, "dueInDays", "3"), out var d) ? d : 3,
                    AutoComplete = BoolOf(t, "autoComplete", false),
                    Confirm = BoolOf(t, "confirm", false),
                    Archived = BoolOf(t, "archived", false),
                };
                foreach (var r in Seq(t, "rules"))
                    td.Rules.Add(new RuleDto { Outcome = Str(r, "outcome", "DONE").Trim().ToUpperInvariant(), MoveTo = Str(r, "moveTo").Trim().ToUpperInvariant(), Action = Str(r, "action", "NONE").Trim().ToUpperInvariant(), Next = Str(r, "next").Trim() });
                dto.Templates.Add(td);
            }
            list.Add(dto);
        }
        return list;
    }

    private const string OldMonthly = "MONTHLY";

    private static string RawInvoicing(Dictionary<string, object> p) => Str(p, "invoicing", "ON_COMPLETED").Trim().ToUpperInvariant();

    private static string InvoicingOf(Dictionary<string, object> p) => RawInvoicing(p) == OldMonthly ? "ON_COMPLETED" : RawInvoicing(p);

    public static void Validate(Dictionary<string, object> root, List<string> errors, List<string> warnings)
    {
        if (root == null || !root.ContainsKey("processes"))
            return;
        List<ProcessDto> processes;
        try { processes = Parse(root); }
        catch (Exception ex) { errors.Add("processes: " + ex.Message); return; }
        var codes = new HashSet<string>();
        var known = new HashSet<string>(ProcessEvents.KnownTriggers());
        foreach (var p in processes)
        {
            var at = $"processes.{(string.IsNullOrEmpty(p.Code) ? "?" : p.Code)}";
            if (p.Code.Length < 2 || p.Code.Length > 30 || !p.Code.All(c => (c >= 'A' && c <= 'Z') || char.IsDigit(c) || c == '_' || c == '-')) errors.Add(string.Format(App.Translations.MsgProcessYamlCodeFormat, at));
            if (!codes.Add(p.Code)) errors.Add(string.Format(App.Translations.MsgProcessYamlCodeTwice, at));
            if (p.Name.Length == 0) errors.Add(string.Format(App.Translations.MsgProcessYamlNameRequired, at));
            if (!Has<ProcessKind>(p.Kind)) errors.Add(string.Format(App.Translations.MsgProcessYamlNotOneOf, at, "kind", p.Kind, Codes<ProcessKind>()));
            if (!Has<InvoicingTrigger>(p.Invoicing)) errors.Add(string.Format(App.Translations.MsgProcessYamlNotOneOf, at, "invoicing", p.Invoicing, Codes<InvoicingTrigger>()));
            var unknown = ProcessFeatures.Unknown(Str(Seq(root, "processes").FirstOrDefault(x => Str(x, "code").Trim().ToUpperInvariant() == p.Code), "features"));
            if (unknown.Any()) errors.Add(string.Format(App.Translations.MsgProcessYamlUnknownFeatures, at, string.Join(", ", unknown), string.Join(", ", ProcessFeatures.All)));
            foreach (var ph in p.Phases)
            {
                if (ProcessRules.StatusByCode(ph.Status) == null) errors.Add(string.Format(App.Translations.MsgProcessYamlUnknownState, $"{at}.phases", ph.Status));
                if (!Has<ProcessAction>(ph.Action)) errors.Add(string.Format(App.Translations.MsgProcessYamlNotOneOf, $"{at}.phases.{ph.Status}", "action", ph.Action, Codes<ProcessAction>()));
                if (ph.Label.Length == 0) errors.Add(string.Format(App.Translations.MsgProcessYamlLabelRequired, $"{at}.phases.{ph.Status}"));
            }
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in p.Templates)
            {
                var tat = $"{at}.templates.{(string.IsNullOrEmpty(t.Name) ? "?" : t.Name)}";
                if (t.Name.Length == 0) errors.Add(string.Format(App.Translations.MsgProcessYamlNameRequired, tat));
                if (!names.Add(t.Name)) errors.Add(string.Format(App.Translations.MsgProcessYamlNameTwice, tat));
                if (t.Trigger.Length > 0 && !known.Contains(t.Trigger)) errors.Add(string.Format(App.Translations.MsgProcessYamlUnknownTrigger, tat, t.Trigger));
                if (!Has<ActivityType>(t.Type)) errors.Add(string.Format(App.Translations.MsgProcessYamlNotOneOf, tat, "type", t.Type, Codes<ActivityType>()));
                if (!Has<ActivityOwnerRule>(t.Owner)) errors.Add(string.Format(App.Translations.MsgProcessYamlNotOneOf, tat, "owner", t.Owner, Codes<ActivityOwnerRule>()));
                if (!Has<ActivityVisibility>(t.Visibility)) errors.Add(string.Format(App.Translations.MsgProcessYamlNotOneOf, tat, "visibility", t.Visibility, Codes<ActivityVisibility>()));
                if (!Has<StepOperation>(t.Step)) errors.Add(string.Format(App.Translations.MsgProcessYamlNotOneOf, tat, "step", t.Step, Codes<StepOperation>()));
                if (!Has<ProcessAction>(t.Action)) errors.Add(string.Format(App.Translations.MsgProcessYamlNotOneOf, tat, "action", t.Action, Codes<ProcessAction>()));
                if (t.Step == "PROCESS_ACTION" && t.Action == "NONE") errors.Add(string.Format(App.Translations.MsgProcessYamlStepNeedsAction, tat));
                if (t.Step == "API_CALL" && !StepRunner.KnownApi(t.ApiUrl)) errors.Add(string.Format(App.Translations.MsgProcessYamlApiUrlUnknown, tat, t.ApiUrl));                if ((t.Step == "AI_WRITE" || t.Step == "AI_ASSESSMENT") && string.IsNullOrWhiteSpace(t.Prompt)) errors.Add(string.Format(App.Translations.MsgProcessYamlAiNeedsPrompt, tat));
                foreach (var r in t.Rules)
                {
                    if (!Has<ActivityOutcome>(r.Outcome)) errors.Add(string.Format(App.Translations.MsgProcessYamlNotOneOf, $"{tat}.rules", "outcome", r.Outcome, Codes<ActivityOutcome>()));
                    if (r.MoveTo.Length > 0 && ProcessRules.StatusByCode(r.MoveTo) == null) errors.Add(string.Format(App.Translations.MsgProcessYamlUnknownState, $"{tat}.rules.{r.Outcome}", r.MoveTo));
                    if (!Has<ProcessAction>(r.Action)) errors.Add(string.Format(App.Translations.MsgProcessYamlNotOneOf, $"{tat}.rules.{r.Outcome}", "action", r.Action, Codes<ProcessAction>()));
                }
            }
            foreach (var t in p.Templates)
                foreach (var r in t.Rules.Where(r => r.Next.Length > 0 && !names.Contains(r.Next)))
                    warnings.Add(string.Format(App.Translations.MsgProcessYamlNextNotInProcess, $"{at}.templates.{t.Name}.rules.{r.Outcome}", r.Next));
        }
        foreach (var raw in Seq(root, "processes").Where(x => RawInvoicing(x) == OldMonthly))
            warnings.Add(string.Format(App.Translations.MsgProcessYamlMonthlyGone, Str(raw, "code").Trim().ToUpperInvariant()));
        if (processes.Count(p => p.Default && p.Kind != "PURCHASE") > 1) errors.Add(App.Translations.MsgProcessYamlTwoDefaults);
        if (processes.Count(p => p.Default && p.Kind == "PURCHASE") > 1) errors.Add(App.Translations.MsgProcessYamlTwoPurchaseDefaults);
    }

    public static Process Upsert(AppDatabase db, Tenant tenant, ProcessDto dto, bool onlyMissing, Action<int> count = null, List<string> warnings = null, bool apiUrls = true)
    {
        var process = db.ProcessSet.ToList().FirstOrDefault(p => string.Equals(p.Code, dto.Code, StringComparison.OrdinalIgnoreCase)
            && ((p.Tenant == null && tenant == null) || (p.Tenant != null && tenant != null && p.Tenant.Id == tenant.Id)));
        var created = process == null;
        if (!created && onlyMissing)
        {
            count?.Invoke(2);
            return process;
        }
        if (created)
            process = db.ProcessSet.Add(new Process { Code = dto.Code, Tenant = tenant, TenantCode = tenant?.Code ?? "" });
        var changed = created;
        changed |= ApplyProcess(process, dto);

        changed |= UpsertPhases(db, process, dto.Phases);

        var byName = new Dictionary<string, DefaultActivity>(StringComparer.OrdinalIgnoreCase);
        changed |= UpsertTemplates(db, process, dto, byName, warnings, apiUrls);
        changed |= UpsertRules(db, tenant, dto, byName);
        changed |= ApplyDefault(tenant, process, dto);
        count?.Invoke(created ? 0 : changed ? 1 : 2);
        return process;
    }

    private static bool ApplyProcess(Process process, ProcessDto dto)
    {
        var changed = false;
        changed |= Set(() => process.Name, v => process.Name = v, dto.Name);
        changed |= Set(() => process.Description ?? "", v => process.Description = v, dto.Description ?? "");
        changed |= Set(() => process.Features ?? "", v => process.Features = v, dto.Features ?? "");
        changed |= Set(() => process.Archived, v => process.Archived = v, dto.Archived);
        changed |= SetCode(() => process.Kind, v => process.Kind = v, ActivityTemplates.Codebook(ProcessKind.SERVICE, dto.Kind));
        changed |= SetCode(() => process.Invoicing, v => process.Invoicing = v, ActivityTemplates.Codebook(InvoicingTrigger.ON_COMPLETED, dto.Invoicing));
        return changed;
    }

    private static bool UpsertPhases(AppDatabase db, Process process, List<PhaseDto> phases)
    {
        var changed = false;
        var existing = process.Phases.ToList();
        var order = 0;
        var keep = new HashSet<Guid>();
        foreach (var ph in phases)
        {
            order += 10;
            var status = ProcessRules.StatusByCode(ph.Status);
            if (status == null)
                continue;
            var phase = existing.FirstOrDefault(x => x.Status != null && x.Status.Code == status.Code);
            if (phase == null)
            {
                phase = db.ProcessPhaseSet.Add(new ProcessPhase { Process = process, Status = status });
                process.Phases.Add(phase);
                changed = true;
            }
            keep.Add(phase.Id);
            changed |= Set(() => phase.Order, v => phase.Order = v, (long)order);
            changed |= Set(() => phase.Label, v => phase.Label = v, ph.Label ?? "");
            changed |= Set(() => phase.ActionLabel ?? "", v => phase.ActionLabel = v, ph.ActionLabel ?? "");
            changed |= SetCode(() => phase.Action, v => phase.Action = v, ActivityTemplates.Codebook(ProcessAction.NONE, ph.Action));
        }
        foreach (var stale in existing.Where(x => !keep.Contains(x.Id)).ToList())
        {
            db.ProcessPhaseSet.Delete(stale);
            changed = true;
        }
        return changed;
    }

    private static bool UpsertTemplates(AppDatabase db, Process process, ProcessDto dto, Dictionary<string, DefaultActivity> byName, List<string> warnings, bool apiUrls)
    {
        var changed = false;
        var templates = db.DefaultActivitySet.ToList().Where(t => t.Process != null && t.Process.Id == process.Id).ToList();
        foreach (var td in dto.Templates)
        {
            var t = templates.FirstOrDefault(x => string.Equals(x.Name, td.Name, StringComparison.OrdinalIgnoreCase));
            if (t == null)
            {
                t = db.DefaultActivitySet.Add(new DefaultActivity { Name = td.Name, Process = process });
                templates.Add(t);
                changed = true;
            }
            byName[td.Name] = t;

            var keepsStep = t.Id != Guid.Empty && ActivityEngine.HasOpenSteps(db, t.Id);
            changed |= ApplyTemplate(t, td, dto.Code, warnings, apiUrls, keepsStep);
        }
        return changed;
    }

    private static bool ApplyTemplate(DefaultActivity t, TemplateDto td, string processCode, List<string> warnings, bool apiUrls, bool keepsStep)
    {
        var changed = false;
        changed |= Set(() => t.Name, v => t.Name = v, td.Name);
        changed |= Set(() => t.Description ?? "", v => t.Description = v, td.Description ?? "");
        changed |= Set(() => t.TriggerEvent ?? "", v => t.TriggerEvent = v, td.Trigger ?? "");
        changed |= Set(() => t.DueInDays, v => t.DueInDays = v, td.DueInDays);
        changed |= Set(() => t.Archived, v => t.Archived = v, td.Archived);
        changed |= Set(() => t.AutoComplete, v => t.AutoComplete = v, td.AutoComplete);
        changed |= Set(() => t.Confirm, v => t.Confirm = v, td.Confirm);
        changed |= Set(() => t.Prompt ?? "", v => t.Prompt = v, td.Prompt ?? "");
        changed |= Set(() => t.AiModel ?? "", v => t.AiModel = v, td.AiModel ?? "");
        changed |= ApplyApiUrl(t, td, processCode, warnings, apiUrls);
        changed |= SetCode(() => t.Type, v => t.Type = v, ActivityTemplates.Codebook(ActivityType.TASK, td.Type));
        changed |= SetCode(() => t.OwnerRule, v => t.OwnerRule = v, ActivityTemplates.Codebook(ActivityOwnerRule.SALES, td.Owner));
        changed |= SetCode(() => t.Visibility, v => t.Visibility = v, ActivityTemplates.Codebook(ActivityVisibility.BUSINESS, td.Visibility));
        var step = ActivityTemplates.Codebook(StepOperation.NONE, td.Step);
        var action = ActivityTemplates.Codebook(ProcessAction.NONE, td.Action);
        if (keepsStep && (t.StepOperation?.Code != step?.Code || t.Action?.Code != action?.Code))
        {
            warnings?.Add(string.Format(App.Translations.MsgProcessYamlTemplateStepsOpen, processCode, td.Name));
            return changed;
        }
        changed |= SetCode(() => t.StepOperation, v => t.StepOperation = v, step);
        changed |= SetCode(() => t.Action, v => t.Action = v, action);
        return changed;
    }

    private static bool ApplyApiUrl(DefaultActivity t, TemplateDto td, string processCode, List<string> warnings, bool apiUrls)
    {
        if ((td.ApiUrl ?? "") == (t.ApiUrl ?? ""))
            return false;
        if (!apiUrls)
        {
            warnings?.Add(string.Format(App.Translations.MsgProcessYamlApiUrlDeveloperOnly, processCode, td.Name));
            return false;
        }
        if (OutboundUrls.Allowed(td.ApiUrl, t.Process?.Tenant))
            return Set(() => t.ApiUrl ?? "", v => t.ApiUrl = v, td.ApiUrl ?? "");
        warnings?.Add(string.Format(App.Translations.MsgProcessYamlApiUrlHostNotAllowed, processCode, td.Name));
        return false;
    }

    private static bool UpsertRules(AppDatabase db, Tenant tenant, ProcessDto dto, Dictionary<string, DefaultActivity> byName)
    {
        var changed = false;
        var rules = db.ActivityRuleSet.ToList();
        foreach (var td in dto.Templates)
            changed |= UpsertTemplateRules(db, tenant, byName[td.Name], td.Rules, byName, rules);
        return changed;
    }

    private static bool UpsertTemplateRules(AppDatabase db, Tenant tenant, DefaultActivity t, List<RuleDto> ruleDtos, Dictionary<string, DefaultActivity> byName, List<ActivityRule> rules)
    {
        var changed = false;
        var mine = rules.Where(r => r.Template != null && r.Template.Id == t.Id).ToList();
        var keepRules = new HashSet<Guid>();
        foreach (var rd in ruleDtos)
        {
            var outcome = ActivityTemplates.Codebook(ActivityOutcome.DONE, rd.Outcome);
            var next = rd.Next.Length == 0 ? null
                : byName.TryGetValue(rd.Next, out var own) ? own
                : db.DefaultActivitySet.ToList().FirstOrDefault(x => x.Process == null && string.Equals(x.Name, rd.Next, StringComparison.OrdinalIgnoreCase));
            var rule = mine.FirstOrDefault(r => r.Outcome != null && r.Outcome.Code == outcome.Code && !keepRules.Contains(r.Id));
            if (rule == null)
            {

                rule = db.ActivityRuleSet.Add(new ActivityRule { Template = t, Outcome = outcome, Tenant = tenant, TenantCode = tenant?.Code ?? "" });
                changed = true;
            }
            keepRules.Add(rule.Id);
            changed |= Set(() => rule.Name ?? "", v => rule.Name = v, $"{outcome.Code} -> {(next?.Name ?? rd.Action ?? "")}{(rd.MoveTo.Length > 0 ? " / " + rd.MoveTo : "")}");
            changed |= Set(() => rule.MoveTo ?? "", v => rule.MoveTo = v, rd.MoveTo ?? "");
            changed |= SetCode(() => rule.Action, v => rule.Action = v, ActivityTemplates.Codebook(ProcessAction.NONE, rd.Action));
            if (rule.NextTemplate?.Id != next?.Id) { rule.NextTemplate = next; changed = true; }
        }
        foreach (var stale in mine.Where(r => !keepRules.Contains(r.Id)).ToList())
        {
            db.ActivityRuleSet.Delete(stale);
            changed = true;
        }
        return changed;
    }

    private static bool ApplyDefault(Tenant tenant, Process process, ProcessDto dto)
    {
        if (!dto.Default || tenant == null)
            return false;
        if (ProcessQuery.IsKind(process, ProcessKind.PURCHASE))
        {
            if (tenant.DefaultPurchaseProcess?.Id == process.Id) return false;
            tenant.DefaultPurchaseProcess = process;
            return true;
        }
        if (tenant.DefaultProcess?.Id == process.Id) return false;
        tenant.DefaultProcess = process;
        return true;
    }

    public static void Import(AppDatabase db, Tenant tenant, Dictionary<string, object> root, Action<int> count, List<string> warnings, bool apiUrls)
    {
        if (root == null || !root.ContainsKey("processes"))
            return;
        foreach (var dto in Parse(root))
            Upsert(db, tenant, dto, onlyMissing: false, count, warnings, apiUrls);
        db.SaveChanges();
        var lint = ProcessLint.Lint(db, tenant);
        warnings.AddRange(lint.Errors.Select(e => string.Format(App.Translations.MsgProcessYamlCheck, e)));
    }

    public static ProcessDto ToDto(AppDatabase db, Process p, Tenant tenant)
    {
        var dto = new ProcessDto
        {
            Code = p.Code, Name = p.Name, Kind = p.Kind?.Code ?? "SERVICE", Description = p.Description ?? "", Features = p.Features ?? "",
            Invoicing = p.Invoicing?.Code ?? "ON_COMPLETED", Archived = p.Archived,
            Default = tenant != null && (tenant.DefaultProcess?.Id == p.Id || tenant.DefaultPurchaseProcess?.Id == p.Id),
            Phases = ProcessQuery.Phases(p).Select(x => new PhaseDto { Status = x.Status?.Code, Label = x.Label, Action = x.Action?.Code ?? "NONE", ActionLabel = x.ActionLabel ?? "" }).ToList(),
        };
        var rules = db.ActivityRuleSet.ToList();
        foreach (var t in db.DefaultActivitySet.ToList().Where(x => x.Process != null && x.Process.Id == p.Id).OrderBy(x => x.TriggerEvent).ThenBy(x => x.Name))
            dto.Templates.Add(new TemplateDto
            {
                Name = t.Name, Trigger = t.TriggerEvent ?? "", Type = t.Type?.Code ?? "TASK", Owner = t.OwnerRule?.Code ?? "SALES", Visibility = t.Visibility?.Code ?? "BUSINESS",
                Description = t.Description ?? "", Step = t.StepOperation?.Code ?? "NONE", Action = t.Action?.Code ?? "NONE", Prompt = t.Prompt ?? "", AiModel = t.AiModel ?? "",
                ApiUrl = t.ApiUrl ?? "", DueInDays = t.DueInDays, AutoComplete = t.AutoComplete, Confirm = t.Confirm, Archived = t.Archived,
                Rules = rules.Where(r => r.Template != null && r.Template.Id == t.Id).OrderBy(r => r.Outcome?.Code ?? "", StringComparer.Ordinal).ThenBy(r => r.MoveTo ?? "", StringComparer.Ordinal).ThenBy(r => r.NextTemplate?.Name ?? "", StringComparer.Ordinal)
                    .Select(r => new RuleDto { Outcome = r.Outcome?.Code ?? "DONE", MoveTo = r.MoveTo ?? "", Action = r.Action?.Code ?? "NONE", Next = r.NextTemplate?.Name ?? "" }).ToList(),
            });
        return dto;
    }

    public static string ExportSection(AppDatabase db, Tenant tenant)
    {
        var processes = db.ProcessSet.ToList().Where(p => tenant != null && p.Tenant != null && p.Tenant.Id == tenant.Id).OrderBy(p => p.Code).ToList();
        return Serialize(processes.Select(p => ToDto(db, p, tenant)).ToList());
    }

    public static string Serialize(List<ProcessDto> processes)
    {
        var w = new YamlWriter(YamlStyle.Process);
        w.List(0, "processes", processes, (p, l) =>
        {
            w.Item(l, "code", p.Code);
            w.Line(l + 1, "name", p.Name);
            w.Line(l + 1, "kind", p.Kind);
            w.Line(l + 1, "features", p.Features);
            w.Line(l + 1, "invoicing", p.Invoicing);
            w.Line(l + 1, "default", Bool(p.Default));
            w.Line(l + 1, "archived", Bool(p.Archived));
            w.Text(l + 1, "description", p.Description);
            w.List(l + 1, "phases", p.Phases, (ph, l2) =>
            {
                w.Item(l2, "status", ph.Status);
                w.Line(l2 + 1, "label", ph.Label);
                w.Line(l2 + 1, "action", ph.Action);
                w.Line(l2 + 1, "actionLabel", ph.ActionLabel);
            });
            w.List(l + 1, "templates", p.Templates, (t, l2) =>
            {
                w.Item(l2, "name", t.Name);
                w.Line(l2 + 1, "trigger", t.Trigger);
                w.Line(l2 + 1, "type", t.Type);
                w.Line(l2 + 1, "owner", t.Owner);
                w.Line(l2 + 1, "visibility", t.Visibility);
                w.Line(l2 + 1, "dueInDays", t.DueInDays.ToString(CultureInfo.InvariantCulture));
                w.Line(l2 + 1, "step", t.Step);
                w.Line(l2 + 1, "action", t.Action);
                w.Line(l2 + 1, "autoComplete", Bool(t.AutoComplete));
                w.Line(l2 + 1, "confirm", Bool(t.Confirm));
                w.Line(l2 + 1, "aiModel", t.AiModel);
                w.Line(l2 + 1, "apiUrl", t.ApiUrl);
                w.Line(l2 + 1, "archived", Bool(t.Archived));
                w.Text(l2 + 1, "description", t.Description);
                w.Text(l2 + 1, "prompt", t.Prompt);
                w.List(l2 + 1, "rules", t.Rules, (r, l3) =>
                {
                    w.Item(l3, "outcome", r.Outcome);
                    w.Line(l3 + 1, "moveTo", r.MoveTo);
                    w.Line(l3 + 1, "action", r.Action);
                    w.Line(l3 + 1, "next", r.Next);
                });
            });
        });
        return w.ToString();
    }

    private static string Bool(bool b) => b ? "true" : "false";

    private static bool Set<T>(Func<T> get, Action<T> set, T value)
    {
        if (EqualityComparer<T>.Default.Equals(get(), value)) return false;
        set(value);
        return true;
    }

    private static bool SetCode<T>(Func<T> get, Action<T> set, T value) where T : ICodebookEntry<T>
    {
        if (value == null || get()?.Code == value.Code) return false;
        set(value);
        return true;
    }

    private static bool Has<T>(string code) where T : ICodebookEntry<T> =>
        T.AllEntries.ToList().Any(e => e.Code == (code ?? "").Trim().ToUpperInvariant());

    private static string Codes<T>() where T : ICodebookEntry<T> =>
        string.Join(", ", T.AllEntries.ToList().Select(e => e.Code));
}
