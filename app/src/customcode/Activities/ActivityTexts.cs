namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

public static class ActivityTexts
{

    public static string Name(Activity a) => Name(a?.Name, a?.Template?.Name, a?.Template?.TriggerEvent);

    public static string Name(string storedName, string templateName, string trigger)
    {
        var name = storedName ?? "";
        if (string.IsNullOrEmpty(templateName))
            return name;
        var local = ActivityTemplates.LocalName(templateName, trigger);
        if (local == null)
            return name;
        if (name == templateName)
            return local;
        if (!name.StartsWith(templateName + ": ", StringComparison.Ordinal))
            return name;
        return local + ": " + Record(name.Substring(templateName.Length + 2));
    }

    private static string Record(string tail)
    {
        foreach (var (english, local) in RecordWords())
        {
            if (!tail.StartsWith(english + " ", StringComparison.Ordinal))
                continue;
            var rest = tail.Substring(english.Length + 1);
            if (rest.StartsWith(NoNumber, StringComparison.Ordinal))
                rest = App.Translations.InboxRecordNoNumber + rest.Substring(NoNumber.Length);
            return local + " " + rest;
        }
        return tail;
    }

    private const string NoNumber = "(no number yet)";

    private static IEnumerable<(string English, string Local)> RecordWords()
    {
        var t = App.Translations;
        yield return ("incoming invoice", t.TaskRecordIncomingInvoice);
        yield return ("invoice", t.TaskRecordInvoice);
        yield return ("order", t.TaskRecordOrder);
        yield return ("offer", t.TaskRecordOffer);
        yield return ("subscription", t.TaskRecordSubscription);
        yield return ("case", t.TaskRecordCase);
        yield return ("purchase", t.TaskRecordPurchase);
    }

    public static string Description(Activity a)
    {
        var text = a?.Description ?? "";
        if (text.Length == 0)
            return text;
        var summary = SummaryText(text);
        if (summary != null)
            return summary;
        var template = a.Template;
        if (template == null || ActivityTemplates.LocalName(template) == null)
            return text;
        var seed = ActivityTemplates.Known(template.TriggerEvent);
        if (seed == null || !string.Equals(seed.Description, text, StringComparison.Ordinal))
            return text;
        var local = SeedDescription(template.TriggerEvent);
        return string.IsNullOrWhiteSpace(local) ? text : local;
    }

    public static bool SystemTexts(Activity a) => a?.Template != null && ActivityTemplates.LocalName(a.Template) != null;

    private static string SummaryText(string text)
    {
        foreach (var (english, local) in SummaryIntros())
        {
            if (string.Equals(text, english, StringComparison.Ordinal))
                return local;
            if (!text.StartsWith(english + "\n", StringComparison.Ordinal))
                continue;
            var lines = text.Substring(english.Length + 1).Split('\n').Select(SummaryLine);
            return local + "\n" + string.Join("\n", lines);
        }
        return null;
    }

    private static readonly Regex MoreOrders = new Regex(@"^- and (\d+) more order\(s\)\.$", RegexOptions.CultureInvariant);
    private static readonly Regex MoreSubscriptions = new Regex(@"^- and (\d+) more subscription\(s\)\.$", RegexOptions.CultureInvariant);

    private static readonly Regex Ends = new Regex(@" \\\(ends (.*)\\\)$", RegexOptions.CultureInvariant);

    private static string SummaryLine(string line)
    {
        var t = App.Translations;
        var m = MoreOrders.Match(line);
        if (m.Success)
            return "- " + string.Format(t.TaskSummaryMoreOrders, m.Groups[1].Value);
        m = MoreSubscriptions.Match(line);
        if (m.Success)
            return "- " + string.Format(t.TaskSummaryMoreSubscriptions, m.Groups[1].Value);
        m = Ends.Match(line);
        if (m.Success)
            return line.Substring(0, m.Index) + " " + string.Format(t.TaskSummaryEnds, m.Groups[1].Value);
        return line;
    }

    private static IEnumerable<(string English, string Local)> SummaryIntros()
    {
        var t = App.Translations;
        yield return (ActivitySummaries.DraftsIntro, t.TaskSummaryDrafts);
        yield return (ActivitySummaries.ClassifyIntro, t.TaskSummaryClassify);
        yield return (ActivitySummaries.OrdersIntro, t.TaskSummaryOrders);
        yield return (ActivitySummaries.OverdueIntro, t.TaskSummaryOverdue);
        yield return (ActivitySummaries.RenewalsIntro, t.TaskSummaryRenewals);
    }

    private static string SeedDescription(string trigger)
    {
        var t = App.Translations;
        switch (trigger)
        {
            case ActivityEngine.OfferNew: return t.TaskDescOfferNew;
            case ActivityEngine.OfferSent: return t.TaskDescOfferSent;
            case ActivityEngine.OfferExpired: return t.TaskDescOfferExpired;
            case ActivityEngine.OrderConfirmedOnCompletion: return t.TaskDescOrderConfirmedOnCompletion;
            case ActivityEngine.OrderProcessed: return t.TaskDescOrderProcessed;
            case ActivityEngine.InvoiceIssued: return t.TaskDescInvoiceIssued;
            case ActivityEngine.InvoiceOverdue: return t.TaskDescInvoiceOverdue;
            case ActivityEngine.SubscriptionEnding: return t.TaskDescSubscriptionEnding;
            case ActivityEngine.CostClassify: return t.TaskDescCostClassify;
            case ActivityEngine.CashLow: return t.TaskDescCashLow;
            case ActivityEngine.BudgetOver: return t.TaskDescBudgetOver;
            case ActivityEngine.FinanceMonthly: return t.TaskDescFinanceMonthly;
            case ActivityEngine.OrderNotInvoiced: return t.TaskDescOrderNotInvoiced;
            case ActivityEngine.FaktAppCheck: return t.TaskDescFaktAppCheck;
            case ActivityEngine.PayConfirm: return t.TaskDescPayConfirm;
            case ActivityEngine.InvoicingWaits: return t.TaskDescInvoicingWaits;
            case FinanceWatchers.DataMissing: return t.TaskDescFinanceDataMissing;
            case FinanceWatchers.OutlookLow: return t.TaskDescFinanceOutlookLow;
            case FinanceWatchers.WagesHigh: return t.TaskDescFinanceWagesHigh;
            case FinanceWatchers.DraftCheck: return t.TaskDescInvoiceDraftCheck;
            case FinanceWatchers.BillingConflict: return t.TaskDescInvoiceBillingConflict;
            case FinanceWatchers.CloseMonth: return t.TaskDescCloseMonth;
            case NightWork.Failed: return t.TaskDescNightJobFailed;
            case AiSuggestions.Kind: return t.TaskDescAiSuggests;
            case AiSuggestions.InvoiceKind: return t.TaskDescAiSuggestsInvoice;
            default: return null;
        }
    }
}
