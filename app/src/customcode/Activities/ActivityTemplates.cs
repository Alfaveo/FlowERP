namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class ActivityTemplates
{
    public sealed class Definition
    {
        public string Name;
        public string Trigger;
        public string Type;
        public string OwnerRule;
        public string Visibility;
        public int DueInDays;
        public string Description;

        public string StepOperation;
        public string Action;

        public (string Outcome, string NextTrigger)[] Rules = Array.Empty<(string, string)>();
    }

    public static readonly Definition[] Seed = new[]
    {
        new Definition
        {
            Name = "Offer to send", Trigger = ActivityEngine.OfferNew, Type = "TASK", OwnerRule = "SALES", Visibility = "BUSINESS", DueInDays = 2,
            Description = "Check the offer and send it to the customer (Send to customer on the offer). Closes itself when the offer is sent.",
        },
        new Definition
        {
            Name = "Waiting for the customer", Trigger = ActivityEngine.OfferSent, Type = "TASK", OwnerRule = "OWNER_OF_SALE", Visibility = "SYSTEM", DueInDays = 14,
            Description = "The offer is with the customer until its validity date. Closes itself when the customer confirms or declines, or when the offer expires.",
            Rules = new[] { ("EXPIRED", ActivityEngine.OfferExpired) },
        },
        new Definition
        {
            Name = "Renew or drop the offer", Trigger = ActivityEngine.OfferExpired, Type = "TASK", OwnerRule = "SALES", Visibility = "BUSINESS", DueInDays = 3,
            Description = "The offer expired unanswered. Set a new validity date and send it again (Expired -> New), or cancel it. Closes itself either way.",
        },
        new Definition
        {
            Name = "Waiting for completion", Trigger = ActivityEngine.OrderConfirmedOnCompletion, Type = "TASK", OwnerRule = "OWNER_OF_SALE", Visibility = "SYSTEM", DueInDays = 30,
            Description = "The order is invoiced when the work is done. Closes itself when the order is processed.",
        },
        new Definition
        {
            Name = "Issue the invoice", Trigger = ActivityEngine.OrderProcessed, Type = "TASK", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 3,
            Description = "The draft invoice waits to be checked and issued (Send Invoices on the invoice list). Closes itself when the invoice is issued.",
        },
        new Definition
        {
            Name = "Invoice sent?", Trigger = ActivityEngine.InvoiceIssued, Type = "TASK", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 1,
            Description = "Make sure the issued invoice reached the customer; Done when it did. Closes itself when the invoice is paid.",
        },
        new Definition
        {
            Name = "Chase the payment", Trigger = ActivityEngine.InvoiceOverdue, Type = "TASK", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 0,
            Description = "The invoice is past its due date. Remind the customer; Done when a reminder went out. Closes itself when the invoice is paid.",
        },
        new Definition
        {
            Name = "Renew or end the subscription", Trigger = ActivityEngine.SubscriptionEnding, Type = "TASK", OwnerRule = "OWNER_OF_SALE", Visibility = "BUSINESS", DueInDays = 7,
            Description = "The subscription ends within 30 days. Agree a renewal (set a new end date, or clear it) or let it end; Done or Dismiss with the reason.",
        },
        new Definition
        {
            Name = "Classify the cost", Trigger = ActivityEngine.CostClassify, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 3,
            Description = "A supplier invoice came from FaktApp and some of its lines have no cost category yet, or only the AI's suggestion. Check the category and the business case of each line and confirm. Closes itself when every line is classified.",
        },
        new Definition
        {
            Name = "Costs over budget", Trigger = ActivityEngine.BudgetOver, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 5,
            Description = "A cost category spent more than its budget so far this year (Finance > Costs > Budget). Check the costs of the category and decide whether to cut them or change the budget. Closes itself when every category is within its budget.",
        },
        new Definition
        {
            Name = "Invoice or close the order", Trigger = ActivityEngine.OrderNotInvoiced, Type = "TASK", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 3,
            Description = "The confirmed order has no invoice two months after the month it was expected to be invoiced in (the cash outlook moves it to this month every month). Invoice it, set the date it will be invoiced on (Next billing of its lines or Required date), or close the order. The outlook keeps counting it until then.",
        },
        new Definition
        {
            Name = "Check the invoice in FaktApp", Trigger = ActivityEngine.FaktAppCheck, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 1,
            Description = "FlowERP and FaktApp disagree about this invoice (FaktAppSplit): read what happened below and check the invoice in FaktApp.",
        },
        new Definition
        {
            Name = "Confirm the payment", Trigger = ActivityEngine.PayConfirm, Type = "TASK", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 3,
            Description = "A rule of the process asks to pay the supplier invoices of the purchase. The step below says which invoices and how much; Done (Confirm the step) marks them paid - only a person who may pay supplier invoices in the company of the purchase. Closes itself when the invoices are paid another way.",
            StepOperation = "PROCESS_ACTION", Action = "PAY",
        },
        new Definition
        {
            Name = "Invoicing waits for a person", Trigger = ActivityEngine.InvoicingWaits, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 1,

            Description = "What waits for a person and why is in the note above. Lines of the case past the agreed price: raise the agreed price (add or change an order line) or invoice a part of a line on the case, then Done. An error of an automatic invoicing: check the case and invoice the lines by hand, then Done. A subscription the daily invoicing run left unbilled: the run will not bill it by itself; Done when the periods are billed and the next billing is set, and if the subscription is still behind, the task comes back the next night.",
        },

        new Definition
        {
            Name = "Fill in the finance data", Trigger = FinanceWatchers.DataMissing, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 0,
            Description = "The outlook cannot answer whether we make it next month: the account balance is missing or too old, or the outlook is not computed. Enter the balance or recompute on Finance > Outlook. Closes itself when the data is there.",
        },
        new Definition
        {
            Name = "Will we make it next month?", Trigger = FinanceWatchers.OutlookLow, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 0,
            Description = "The outlook answers No or Tight for next month: the balance falls below the month's salaries and contributions. What helps is on Finance > Outlook. Closes itself when the answer is Yes again.",
        },
        new Definition
        {
            Name = "Wages above revenue", Trigger = FinanceWatchers.WagesHigh, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 3,
            Description = "Last month's wages with contributions are above the average revenue of the last three months (Finance > Monthly result). Closes itself when they are not.",
        },
        new Definition
        {
            Name = "Check the draft invoices", Trigger = FinanceWatchers.DraftCheck, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 1,
            Description = "A draft invoice has a zero total, or repeats another draft of the same case. Check the drafts the row names: cancel what is not to be billed. Closes itself when no such draft waits.",
        },
        new Definition
        {
            Name = "Billing conflict", Trigger = FinanceWatchers.BillingConflict, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 1,
            Description = "An order and a running subscription bill the same service of the same customer over the same days. Check the order and the subscription the row names before invoicing. Closes itself when they no longer meet.",
        },
        new Definition
        {
            Name = "Close the month", Trigger = FinanceWatchers.CloseMonth, Type = "TASK", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 7,
            Description = "The previous month is not closed. Check its numbers on Finance > Outlook and close it there. Closes itself when the month is closed.",
        },
        new Definition
        {
            Name = "A night job failed", Trigger = NightWork.Failed, Type = "TASK", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 1,
            Description = "A job of the night failed in this company; the reason says which job and why. What the job finished before the failure stays saved, the rest runs again the next night, which closes this task when it succeeds. If it fails again, tell the support.",
        },

        new Definition
        {
            Name = "AI suggests", Trigger = AiSuggestions.Kind, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 7,
            Description = "The AI or a rule suggests a change; the name says what, the reason why and from which data. Do makes the change as your decision (it goes to the journal, Undo there takes it back), Dismiss asks why and the same suggestion never comes again. Closes itself when the data changed.",
        },

        new Definition
        {
            Name = "AI suggests an invoice", Trigger = AiSuggestions.InvoiceKind, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 7,
            Description = "A rule suggests a draft invoice or a merge of drafts; the name says what, the reason why and from which data. Do only makes or merges the draft, it never issues nor sends an invoice. Dismiss asks why and the same suggestion never comes again. Closes itself when the data changed.",
        },

        new Definition
        {
            Name = "AI suggests (sales)", Trigger = AiSuggestions.SalesKind, Type = "REVIEW", OwnerRule = "SALES", Visibility = "BUSINESS", DueInDays = 7,
            Description = "A rule found an offer or business case waiting for a next step; the name says what and the reason why. Do marks it checked (nothing is sent to the customer), Dismiss asks why.",
        },

        new Definition
        {
            Name = "AI suggests (finance)", Trigger = AiSuggestions.FinanceKind, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 7,
            Description = "A rule found a finance risk or missing data (low margin, MRR drop, receivable concentration, stale sync); the name says what and the reason why. Do marks it checked, Dismiss asks why.",
        },
    };

    public static readonly Definition[] Retired = new[]
    {
        new Definition
        {
            Name = "Cash runs low", Trigger = ActivityEngine.CashLow, Type = "REVIEW", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 2,
            Description = "The cash forecast of the realistic scenario falls below the minimum cash (Settings > Finance) within the warning weeks. Open Finance > Outlook and Finance > Receivables: chase the receivables, move payments or plan financing. Closes itself when the forecast is above the minimum again.",
        },
        new Definition
        {
            Name = "Close the month", Trigger = ActivityEngine.FinanceMonthly, Type = "TASK", OwnerRule = "FINANCE", Visibility = "BUSINESS", DueInDays = 7,
            Description = "A new month started: classify the supplier invoices of the last month, write the bank balance (Finance > Bank check), check the recurring items (salaries, rent) and read the AI savings suggestions (Finance > Costs). The forecast is recomputed every night.",
        },
    };

    public static Definition Known(string trigger) =>
        string.IsNullOrEmpty(trigger) ? null : Seed.FirstOrDefault(d => d.Trigger == trigger) ?? Retired.FirstOrDefault(d => d.Trigger == trigger);

    public static string LocalName(DefaultActivity template) => LocalName(template?.Name, template?.TriggerEvent);

    public static string LocalName(string templateName, string trigger)
    {
        var seed = Known(trigger);
        if (seed == null || !string.Equals(templateName, seed.Name, StringComparison.Ordinal))
            return null;
        var local = NameOf(trigger);
        return string.IsNullOrWhiteSpace(local) ? null : local;
    }

    private static string NameOf(string trigger)
    {
        var t = App.Translations;
        switch (trigger)
        {
            case ActivityEngine.OfferNew: return t.TaskNameOfferNew;
            case ActivityEngine.OfferSent: return t.TaskNameOfferSent;
            case ActivityEngine.OfferExpired: return t.TaskNameOfferExpired;
            case ActivityEngine.OrderConfirmedOnCompletion: return t.TaskNameOrderConfirmedOnCompletion;
            case ActivityEngine.OrderProcessed: return t.TaskNameOrderProcessed;
            case ActivityEngine.InvoiceIssued: return t.TaskNameInvoiceIssued;
            case ActivityEngine.InvoiceOverdue: return t.TaskNameInvoiceOverdue;
            case ActivityEngine.SubscriptionEnding: return t.TaskNameSubscriptionEnding;
            case ActivityEngine.CostClassify: return t.TaskNameCostClassify;
            case ActivityEngine.CashLow: return t.TaskNameCashLow;
            case ActivityEngine.BudgetOver: return t.TaskNameBudgetOver;
            case ActivityEngine.FinanceMonthly: return t.TaskNameCloseMonth;
            case ActivityEngine.OrderNotInvoiced: return t.TaskNameOrderNotInvoiced;
            case ActivityEngine.FaktAppCheck: return t.TaskNameFaktAppCheck;
            case ActivityEngine.PayConfirm: return t.TaskNamePayConfirm;
            case ActivityEngine.InvoicingWaits: return t.TaskNameInvoicingWaits;
            case FinanceWatchers.DataMissing: return t.TaskNameFinanceDataMissing;
            case FinanceWatchers.OutlookLow: return t.TaskNameFinanceOutlookLow;
            case FinanceWatchers.WagesHigh: return t.TaskNameFinanceWagesHigh;
            case FinanceWatchers.DraftCheck: return t.TaskNameInvoiceDraftCheck;
            case FinanceWatchers.BillingConflict: return t.TaskNameInvoiceBillingConflict;
            case FinanceWatchers.CloseMonth: return t.TaskNameCloseMonth;
            case NightWork.Failed: return t.TaskNameNightJobFailed;
            case AiSuggestions.Kind: return t.TaskNameAiSuggests;
            case AiSuggestions.InvoiceKind: return t.TaskNameAiSuggestsInvoice;
            default: return null;
        }
    }

    public static DefaultActivity PayStep(AppDatabase db, Process process)
    {
        var made = Made.GetOrCreateValue(db);
        if (made.TryGetValue(ActivityEngine.PayConfirm, out var fresh))
            return fresh;
        var steps = db.DefaultActivitySet.Where(t => t.TriggerEvent == ActivityEngine.PayConfirm).ToList().Where(EngineQueue.IsPayStep).ToList();
        var found = (process == null ? null : steps.FirstOrDefault(t => !t.Archived && t.Process != null && t.Process.Id == process.Id))
            ?? steps.Where(t => t.Process == null).OrderBy(t => t.Archived).FirstOrDefault();
        if (found != null)
            return found;
        var template = db.DefaultActivitySet.Add(Make(Seed.First(x => x.Trigger == ActivityEngine.PayConfirm)));
        made[ActivityEngine.PayConfirm] = template;
        App.Log.Info($"ActivityTemplates: template '{template.Name}' ({ActivityEngine.PayConfirm}) created.");
        return template;
    }

    private static DefaultActivity Make(Definition d) => new DefaultActivity
    {
        Name = d.Name,
        Description = d.Description ?? string.Empty,
        TriggerEvent = d.Trigger,
        DueInDays = d.DueInDays,
        Archived = false,
        Type = Codebook(ActivityType.TASK, d.Type),
        OwnerRule = Codebook(ActivityOwnerRule.SALES, d.OwnerRule),
        Visibility = Codebook(ActivityVisibility.BUSINESS, d.Visibility),
        StepOperation = Codebook(StepOperation.NONE, d.StepOperation),
        Action = Codebook(ProcessAction.NONE, d.Action),
    };

    public static DefaultActivity Shared(AppDatabase db, string trigger)
    {
        var made = Made.GetOrCreateValue(db);
        if (made.TryGetValue(trigger, out var fresh) && !EngineQueue.IsStep(fresh))
            return fresh;
        var found = db.DefaultActivitySet.Where(t => t.TriggerEvent == trigger && t.Process == null).ToList()
            .Where(t => !EngineQueue.IsStep(t)).OrderBy(t => t.Archived).FirstOrDefault();
        if (found != null)
            return found;
        var template = db.DefaultActivitySet.Add(Make(Seed.First(x => x.Trigger == trigger)));
        made[trigger] = template;
        App.Log.Info($"ActivityTemplates: template '{template.Name}' ({trigger}) created.");
        return template;
    }

    public static DefaultActivity Ensure(AppDatabase db, string trigger)
    {
        var made = Made.GetOrCreateValue(db);
        if (made.TryGetValue(trigger, out var fresh))
            return fresh;
        var live = ByTrigger(db, trigger);
        if (live != null)
            return live;
        var d = Seed.FirstOrDefault(x => x.Trigger == trigger);
        if (d == null || db.DefaultActivitySet.Any(t => t.TriggerEvent == trigger))
            return null;
        var template = db.DefaultActivitySet.Add(Make(d));
        made[trigger] = template;
        App.Log.Info($"ActivityTemplates: template '{d.Name}' ({trigger}) created.");
        return template;
    }

    public static DefaultActivity Live(AppDatabase db, string trigger) =>
        Made.TryGetValue(db, out var made) && made.TryGetValue(trigger, out var fresh) ? fresh : ByTrigger(db, trigger);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Dictionary<string, DefaultActivity>> Made =
        new System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Dictionary<string, DefaultActivity>>();

    public static string SeedAll(AppDatabase db)
    {
        var templates = 0;
        var rules = 0;
        var byTrigger = new Dictionary<string, DefaultActivity>();

        foreach (var d in Seed)
        {
            var template = ByTrigger(db, d.Trigger);
            if (template == null)
            {
                template = db.DefaultActivitySet.Add(Make(d));
                templates++;
            }
            byTrigger[d.Trigger] = template;
        }

        var tenants = db.TenantSet.Where(t => t.Active).ToList();
        foreach (var tenant in tenants)
        {
            foreach (var d in Seed)
            {
                if (d.Rules.Length == 0)
                    continue;
                var template = byTrigger[d.Trigger];
                var existingRules = db.ActivityRuleSet.Where(r => r.Template == template && r.Tenant == tenant).ToList();
                foreach (var (outcomeCode, nextTrigger) in d.Rules)
                {
                    var outcome = Codebook(ActivityOutcome.DONE, outcomeCode);
                    if (!byTrigger.TryGetValue(nextTrigger, out var next))
                        continue;
                    if (existingRules.Any(r => r.Outcome != null && r.Outcome.Code == outcome.Code))
                        continue;
                    using (TenantContext.ForStamp(tenant))
                    {
                        var rule = db.ActivityRuleSet.Add(new ActivityRule
                        {
                            Template = template,
                            Outcome = outcome,
                            NextTemplate = next,
                            Tenant = tenant,
                            TenantCode = tenant.Code ?? "",
                        });
                        existingRules.Add(rule);
                        rules++;
                    }
                }
            }
        }

        var message = $"{templates} template(s), {rules} rule(s) created ({Seed.Length} in the seed).";
        App.Log.Info("ActivityTemplates.SeedAll: " + message);
        return message;
    }

    public static void OnRuleCreated(ActivityRule rule)
    {
        var process = rule?.Template?.Process;
        if (process == null)
            return;
        rule.Tenant = process.Tenant;
        rule.TenantCode = process.Tenant?.Code ?? "";
    }

    public static DefaultActivity ByTrigger(AppDatabase db, string trigger, Process process = null)
    {
        var live = db.DefaultActivitySet.Where(t => t.TriggerEvent == trigger && !t.Archived).ToList();
        if (process != null)
        {
            var own = live.FirstOrDefault(t => t.Process != null && t.Process.Id == process.Id);
            if (own != null)
                return own;
        }
        return live.FirstOrDefault(t => t.Process == null);
    }

    public static List<DefaultActivity> ForProcess(AppDatabase db, Process process, string trigger)
    {
        if (process == null || string.IsNullOrWhiteSpace(trigger))
            return new List<DefaultActivity>();
        return db.DefaultActivitySet.Where(t => t.TriggerEvent == trigger && !t.Archived).ToList()
            .Where(t => t.Process != null && t.Process.Id == process.Id).ToList();
    }

    public static IQueryable<DefaultActivity> OfActivity(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, IQueryable<DefaultActivity> set)
    {
        var processes = Scope.OfActivity(db, ctx, activity, db.ProcessSet).Select(p => p.Id).ToList();
        return set.Where(t => t.Process == null || processes.Contains(t.Process.Id));
    }

    public static List<DefaultActivity> AllByTrigger(AppDatabase db, string trigger)
        => db.DefaultActivitySet.Where(t => t.TriggerEvent == trigger).ToList();

    public static T Codebook<T>(T fallback, string code) where T : ICodebookEntry<T>
    {
        if (string.IsNullOrWhiteSpace(code))
            return fallback;
        var entry = T.AllEntries.ToList().FirstOrDefault(e => e.Code == code.Trim().ToUpperInvariant());
        return entry ?? fallback;
    }
}
