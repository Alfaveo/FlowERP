namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class CoreVocabulary
{
    public sealed record Term(string Code, string Meaning);

    public sealed record ActionTerm(string Code, string Meaning, bool OfCase, bool OfPurchase);

    public static object Of(AppDatabase db, Tenant tenant)
    {
        if (tenant == null) return null;
        var modules = TenantModules.Parse(tenant.Modules);
        bool purchase = modules.Contains(TenantModules.Purchase), warehouse = modules.Contains(TenantModules.Warehouse);
        var cs = Languages.IsCzech(tenant.DefaultLanguage);
        bool FeatureOn(string f) => (f != ProcessFeatures.DeliveryNotes || warehouse) && (f != ProcessFeatures.Enquiries || modules.Contains(TenantModules.Goods));
        bool TriggerOn(string t) => purchase || !t.StartsWith("PURCHASE_", StringComparison.Ordinal);
        List<Term> Terms(IEnumerable<(string Code, string Name)> entries) => entries.Select(e => new Term(e.Code, e.Name)).ToList();
        return new
        {
            FormatVersion = TenantYaml.FormatVersion,
            Modules = TenantModules.All.Where(modules.Contains).ToList(),
            Sections = ConfigTools.Split(TenantYaml.Export(db, tenant)).Keys.Where(s => s != "warehouses" || warehouse).ToList(),
            ProcessFeatures = ProcessFeatures.All.Where(FeatureOn).Select(f => new Term(f, cs ? ProcessFeaturesUi.Names[f].Cs : ProcessFeaturesUi.Names[f].En)).ToList(),
            ProcessKinds = Terms(ProcessKind.AllEntries.ToList().Where(k => purchase || k.Code != ProcessKind.PURCHASE.Code).Select(k => (k.Code, k.Name))),
            Phases = Terms(SaleStatus.AllEntries.ToList().Select(s => (s.Code, s.Name))),
            Triggers = ProcessEvents.KnownTriggers().Where(TriggerOn).Select(t => new Term(t, TriggerMeaning(t))).ToList(),
            ProcessActions = ProcessAction.AllEntries.ToList()
                .Select(a => new ActionTerm(a.Code, a.Name, ProcessLint.SaleActions.Contains(a.Code), ProcessLint.PurchaseActions.Contains(a.Code)))
                .Where(a => purchase || a.OfCase).ToList(),
            StepOperations = Terms(StepOperation.AllEntries.ToList().Select(s => (s.Code, s.Name))),
            Invoicing = Terms(InvoicingTrigger.AllEntries.ToList().Select(x => (x.Code, x.Name))),
            Owners = Terms(ActivityOwnerRule.AllEntries.ToList().Select(x => (x.Code, x.Name))),
            ActivityTypes = Terms(ActivityType.AllEntries.ToList().Select(x => (x.Code, x.Name))),
            Visibility = Terms(ActivityVisibility.AllEntries.ToList().Select(x => (x.Code, x.Name))),
            Outcomes = Terms(ActivityOutcome.AllEntries.ToList().Select(x => (x.Code, x.Name))),
        };
    }

    private static string TriggerMeaning(string trigger)
    {
        if (trigger == ProcessEvents.CaseCreated) return "a business case of the process is created";
        if (trigger == ProcessEvents.PurchaseCreated) return "a purchase case of the process is created";
        if (trigger.StartsWith(ProcessEvents.PurchasePhasePrefix, StringComparison.Ordinal)) return "a purchase case enters the phase " + PhaseName(trigger.Substring(ProcessEvents.PurchasePhasePrefix.Length));
        if (trigger.StartsWith(ProcessEvents.PhasePrefix, StringComparison.Ordinal)) return "a business case enters the phase " + PhaseName(trigger.Substring(ProcessEvents.PhasePrefix.Length));
        return "an event of the documents (offer, order, invoice, subscription) the process may have its own template for";
    }

    private static string PhaseName(string code) => ProcessRules.StatusByCode(code)?.Name ?? code;
}
