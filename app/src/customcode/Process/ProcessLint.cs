namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class ProcessLint
{
    public sealed class Result
    {
        public List<string> Errors = new List<string>();
        public List<string> Warnings = new List<string>();
        public bool Ok => Errors.Count == 0;
        public override string ToString() =>
            (Errors.Count == 0 && Warnings.Count == 0) ? App.Translations.MsgProcessLintFine
            : string.Join("; ", Errors.Select(e => string.Format(App.Translations.MsgProcessLintError, e)).Concat(Warnings.Select(w => string.Format(App.Translations.MsgProcessLintWarning, w))));
    }

    internal static readonly string[] SaleActions = { "NONE", "CONFIRM", "COMPLETE", "CREATE_INVOICE", "SEND_OFFER", "CLOSE", "CANCEL" };
    internal static readonly string[] PurchaseActions ={ "NONE", "ORDER", "RECORD_INVOICE", "PAY", "CLOSE", "CANCEL" };

    public static Result Lint(AppDatabase db, Tenant tenant)
    {
        var r = new Result();
        var processes = ProcessQuery.All(db, tenant).Where(p => !p.Archived).ToList();
        var known = new HashSet<string>(ProcessEvents.KnownTriggers());
        var allTemplates = db.DefaultActivitySet.ToList();
        var allRules = db.ActivityRuleSet.ToList();
        foreach (var p in processes)
        {
            var name = string.Format(App.Translations.MsgProcessLintProcess, p.Code);
            var purchase = ProcessQuery.IsKind(p, ProcessKind.PURCHASE);
            var allowed = purchase ? PurchaseActions : SaleActions;
            var unknownFeatures = ProcessFeatures.Unknown(p.Features);
            if (unknownFeatures.Any()) r.Errors.Add(string.Format(App.Translations.MsgProcessLintUnknownFeatures, name, string.Join(", ", unknownFeatures)));
            var phases = ProcessQuery.Phases(p);
            if (phases.Count == 0) r.Warnings.Add(string.Format(App.Translations.MsgProcessLintNoPhases, name));
            foreach (var dup in phases.GroupBy(x => x.Status?.Code).Where(g => g.Count() > 1))
                r.Errors.Add(string.Format(App.Translations.MsgProcessLintStateTwice, name, dup.Key?.Trim(), dup.Count()));
            foreach (var phase in phases.Where(x => x.Action != null && !allowed.Contains(x.Action.Code)))
                r.Errors.Add(string.Format(purchase ? App.Translations.MsgProcessLintPhaseRunsCaseAction : App.Translations.MsgProcessLintPhaseRunsPurchaseAction, name, phase.Label, phase.Action.Code));

            var templates = allTemplates.Where(t => t.Process != null && t.Process.Id == p.Id && !t.Archived).ToList();
            var targets = new HashSet<Guid>(allRules.Where(x => x.NextTemplate != null && templates.Any(t => t.Id == x.Template?.Id)).Select(x => x.NextTemplate.Id));
            foreach (var t in templates)
            {
                var tn = string.Format(App.Translations.MsgProcessLintTemplate, name, t.Name);
                var error = StepRunner.ConfigurationError(t, tenant, db);
                if (error != null) r.Errors.Add(error);
                if (t.Action != null && !allowed.Contains(t.Action.Code)) r.Errors.Add(string.Format(purchase ? App.Translations.MsgProcessLintActionNotOfPurchase : App.Translations.MsgProcessLintActionNotOfCase, tn, t.Action.Code));
                if (string.IsNullOrWhiteSpace(t.TriggerEvent) && !targets.Contains(t.Id))
                    r.Warnings.Add(string.Format(App.Translations.MsgProcessLintNeverCreated, tn));
                else if (!string.IsNullOrWhiteSpace(t.TriggerEvent) && !known.Contains(t.TriggerEvent))
                    r.Errors.Add(string.Format(App.Translations.MsgProcessLintUnknownTrigger, tn, t.TriggerEvent));
                var op = t.StepOperation?.Code ?? "NONE";
                if ((op == "AI_WRITE" || op == "AI_ASSESSMENT") && !AiGateway.IsConfiguredFor(db, tenant))
                    r.Warnings.Add(string.Format(App.Translations.MsgProcessLintNoAiGateway, tn));
                foreach (var rule in allRules.Where(x => x.Template != null && x.Template.Id == t.Id))
                {
                    if (rule.NextTemplate != null && rule.NextTemplate.Archived) r.Errors.Add(string.Format(App.Translations.MsgProcessLintRuleOpensArchived, tn, rule.Outcome?.Code, rule.NextTemplate.Name));
                    if (rule.NextTemplate != null && rule.NextTemplate.Id == t.Id) r.Warnings.Add(string.Format(App.Translations.MsgProcessLintRuleOpensItself, tn, rule.Outcome?.Code));
                    if (!string.IsNullOrWhiteSpace(rule.MoveTo) && ProcessRules.StatusByCode(rule.MoveTo) == null) r.Errors.Add(string.Format(App.Translations.MsgProcessLintRuleUnknownState, tn, rule.Outcome?.Code, rule.MoveTo));
                    if (rule.Action != null && !allowed.Contains(rule.Action.Code)) r.Errors.Add(string.Format(purchase ? App.Translations.MsgProcessLintRuleNotPurchaseAction : App.Translations.MsgProcessLintRuleNotCaseAction, tn, rule.Outcome?.Code, rule.Action.Code));
                    if (rule.NextTemplate == null && string.IsNullOrWhiteSpace(rule.MoveTo) && (rule.Action == null || rule.Action.Code == "NONE"))
                        r.Warnings.Add(string.Format(App.Translations.MsgProcessLintRuleDoesNothing, tn, rule.Outcome?.Code));
                }
            }
        }
        if (tenant != null && tenant.DefaultProcess != null && ProcessQuery.IsKind(tenant.DefaultProcess, ProcessKind.PURCHASE))
            r.Errors.Add(string.Format(App.Translations.MsgProcessLintDefaultIsPurchase, tenant.Code, tenant.DefaultProcess.Code));
        if (tenant != null && tenant.DefaultPurchaseProcess != null && !ProcessQuery.IsKind(tenant.DefaultPurchaseProcess, ProcessKind.PURCHASE))
            r.Errors.Add(string.Format(App.Translations.MsgProcessLintDefaultPurchaseNotPurchase, tenant.Code, tenant.DefaultPurchaseProcess.Code));
        return r;
    }

    public static string LintAndLog(AppDatabase db, Tenant tenant)
    {
        var r = Lint(db, tenant);
        var text = r.ToString();
        if (r.Errors.Any()) App.Log.Warning($"[Process] lint {tenant?.Code}: {text}");
        else App.Log.Info($"[Process] lint {tenant?.Code}: {text}");
        return text;
    }
}
