namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class ProcessEvents
{
    public const string CaseCreated = "CASE_CREATED";
    public const string PurchaseCreated = "PURCHASE_CREATED";
    public const string PhasePrefix = "PHASE_";
    public const string PurchasePhasePrefix = "PURCHASE_PHASE_";

    public static string PhaseTrigger(SaleStatus status) => status == null ? null : PhasePrefix + status.Code;
    public static string PurchasePhaseTrigger(SaleStatus status) => status == null ? null : PurchasePhasePrefix + status.Code;

    public static IEnumerable<string> KnownTriggers()
    {
        yield return CaseCreated;
        yield return PurchaseCreated;
        foreach (var s in SaleStatus.AllEntries.ToList())
        {
            yield return PhaseTrigger(s);
            yield return PurchasePhaseTrigger(s);
        }
        foreach (var t in new[] { ActivityEngine.OfferNew, ActivityEngine.OfferSent, ActivityEngine.OfferExpired, ActivityEngine.OrderConfirmedOnCompletion,
            ActivityEngine.OrderProcessed, ActivityEngine.InvoiceIssued, ActivityEngine.InvoiceOverdue, ActivityEngine.SubscriptionEnding })
            yield return t;
    }

    public static string OnSaleCreated(AppDatabase db, Sale sale)
    {
        if (sale == null)
            return "";
        if (sale.Process == null)
            sale.Process = ProcessQuery.Suggest(db, sale);
        var process = sale.Process;
        if (process == null)
            return "no process";
        var opened = Raise(db, process, CaseCreated, ActivityEngine.Links.Of(sale)) + Raise(db, process, PhaseTrigger(sale.Status), ActivityEngine.Links.Of(sale));
        return $"process {process.Code}, {opened} activit{(opened == 1 ? "y" : "ies")} opened";
    }

    public static string OnSaleStatusChanged(AppDatabase db, Sale sale)
    {
        if (sale == null)
            return "";
        var process = ProcessQuery.Of(db, sale);
        if (process == null)
            return "no process";
        var trigger = PhaseTrigger(sale.Status);
        var closed = CloseOtherPhases(db, process, ActivityEngine.Links.Of(sale), trigger, PhasePrefix, ProcessQuery.Label(db, sale));
        var opened = Raise(db, process, trigger, ActivityEngine.Links.Of(sale));
        return $"{sale.RunningNumber} {sale.Status?.Code}: {opened} opened, {closed} closed";
    }

    public static string OnPurchaseCreated(AppDatabase db, Purchase purchase)
    {
        if (purchase == null)
            return "";
        if (purchase.Process == null)
            purchase.Process = ProcessQuery.Of(db, purchase);
        var process = purchase.Process;
        if (process == null)
            return "no process";
        var opened = Raise(db, process, PurchaseCreated, ActivityEngine.Links.Of(purchase)) + Raise(db, process, PurchasePhaseTrigger(purchase.Status), ActivityEngine.Links.Of(purchase));
        return $"process {process.Code}, {opened} opened";
    }

    public static string OnPurchaseStatusChanged(AppDatabase db, Purchase purchase)
    {
        if (purchase == null)
            return "";
        var process = ProcessQuery.Of(db, purchase);
        if (process == null)
            return "no process";
        var trigger = PurchasePhaseTrigger(purchase.Status);
        var closed = CloseOtherPhases(db, process, ActivityEngine.Links.Of(purchase), trigger, PurchasePhasePrefix, ProcessQuery.Label(db, purchase));
        var opened = Raise(db, process, trigger, ActivityEngine.Links.Of(purchase));
        return $"{purchase.RunningNumber} {purchase.Status?.Code}: {opened} opened, {closed} closed";
    }

    public static int Raise(AppDatabase db, Process process, string trigger, ActivityEngine.Links links)
    {
        var opened = 0;
        foreach (var template in ActivityTemplates.ForProcess(db, process, trigger))
        {
            ActivityEngine.Create(db, template, links, DateTime.Today.AddDays(template.DueInDays), out var isNew, null, ActivitySource.SYSTEM, null);
            if (isNew)
                opened++;
        }
        return opened;
    }

    private static int CloseOtherPhases(AppDatabase db, Process process, ActivityEngine.Links links, string current, string prefix, string label)
    {
        var closed = 0;
        var templates = db.DefaultActivitySet.ToList()
            .Where(t => t.Process != null && t.Process.Id == process.Id && (t.TriggerEvent ?? "").StartsWith(prefix) && t.TriggerEvent != current
                && (!EngineQueue.IsStep(t) || t.StepOperation == StepOperation.AI_ASSESSMENT))
            .ToList();
        foreach (var template in templates)
            foreach (var open in ActivityEngine.FindAllOpen(db, template, links))
            {

                if (EngineQueue.IsStep(template) && open.RunAt != null)
                    continue;

                ActivityEngine.Close(db, open, ActivityOutcome.SUPERSEDED, "The case moved on: " + label + ".");
                closed++;
            }
        return closed;
    }
}

public static class ProcessRules
{
    public static void Apply(AppDatabase db, Activity activity, ActivityRule rule)
    {
        var sale = activity.Sale ?? activity.SalesOrder?.Sale ?? activity.SalesOffer?.Sale ?? activity.SalesSubscription?.Sale
            ?? activity.OutgoingInvoice?.SaleInvoiceBridges?.Select(b => b.Sale).FirstOrDefault(s => s != null);
        var purchase = activity.Purchase ?? activity.IncomingInvoice?.Purchase;
        var notes = new List<string>();

        var moveTo = (rule.MoveTo ?? "").Trim();
        if (moveTo.Length > 0)
        {
            var status = StatusByCode(moveTo);
            if (status == null)
                notes.Add($"rule: unknown state '{moveTo}'");
            else if (sale != null)
            {
                if (!SaleOrderEvents.Move(sale, status)) notes.Add($"rule: the case cannot move from {sale.Status?.Name} to {status.Name}");
            }
            else if (purchase != null)
            {
                if (!ProcessActions.MovePurchase(purchase, status)) notes.Add($"rule: the purchase cannot move to {status.Name}");
            }
        }

        if (rule.Action != null && rule.Action.Code != ProcessAction.NONE.Code)
        {
            try
            {
                var message = ProcessActions.IsPay(rule.Action) && purchase != null ? EngineQueue.OpenPayStep(db, activity, purchase)
                    : sale != null ? ProcessActions.Run(db, null, sale, rule.Action)
                    : purchase != null ? ProcessActions.Run(db, null, purchase, rule.Action)
                    : throw new BusinessException("the activity hangs on no business case or purchase");
                notes.Add(message);
            }
            catch (BusinessException ex)
            {
                notes.Add("rule action not run: " + ex.Message);
                activity.ErrorMessage = ex.Message;
            }
        }

        if (notes.Count > 0)
        {
            var text = string.Join(" ", notes);
            activity.ActivitySummary = string.IsNullOrWhiteSpace(activity.ActivitySummary) ? text : activity.ActivitySummary + "\n\n" + text;
            App.Log.Info($"[Process] rule of '{activity.Name}' / {activity.Outcome?.Code}: {text}");
        }
    }

    public static SaleStatus StatusByCode(string code)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        return SaleStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == c);
    }
}
