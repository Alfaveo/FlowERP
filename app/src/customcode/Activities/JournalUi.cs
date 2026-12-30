namespace FlowERP;

using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;

public static class JournalUi
{

    public const int Recent = 5;

    public const int SinceDays = 7;

    public const string ActorScheduler = "Scheduler";
    public const string ActorFaktApp = "FaktApp";
    public const string ActorMakej = "Makej";

    public const string ActorCustomer = "Customer";

    public static IQueryable<JournalEntry> OfCompany(IQueryable<JournalEntry> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        JournalAccess.Of(db, ctx, set);

    public static bool MenuShows(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try { return JournalAccess.ReadsAny(db, ctx); }
        catch (Exception ex)
        {
            App.Log.Warning($"[Journal] the menu item could not ask the memberships: {ex.Message}");
            return false;
        }
    }

    public static IQueryable<JournalEntry> RecentOf(IQueryable<JournalEntry> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Since(set, db, ctx).OrderByDescending(e => e.At).Take(Recent);

    public static IQueryable<JournalEntry> Since(IQueryable<JournalEntry> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var since = Clock.Today.AddDays(-SinceDays);
        return JournalAccess.OfMember(db, ctx, set)
            .Where(e => e.At >= since && e.Action != Journal.State && (e.Origin == null || e.Origin != Origin.PERSON));
    }

    public static bool HasRecent(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try { return RecentOf(db.JournalEntrySet, db, ctx).Any(); }
        catch (Exception ex)
        {
            App.Log.Warning($"[Journal] the block Stalo se samo could not be read: {ex.Message}");
            return false;
        }
    }

    public static string When(DateTime at) => TodayFormat.Moment(at);

    public static string Who(string originCode, string actor)
    {
        var origin = Origin.AllEntries.ToList().FirstOrDefault(o => o.Code == originCode);
        if (originCode == nameof(Origin.INTEGRATION) && actor == ActorCustomer) return App.Translations.JournalWhoCustomer;
        if (originCode == nameof(Origin.INTEGRATION) && !string.IsNullOrWhiteSpace(actor)) return actor;
        if (originCode == nameof(Origin.PERSON) && !string.IsNullOrWhiteSpace(actor)) return actor;
        if (originCode == nameof(Origin.AI) && !string.IsNullOrWhiteSpace(actor)) return string.Format(App.Translations.JournalWhoAgent, AgentLabel(actor));
        return origin == null || originCode == nameof(Origin.NONE) ? actor ?? "" : origin.Name;
    }

    private static string AgentLabel(string actor)
    {
        var clean = (actor ?? "").Trim();
        if (clean.StartsWith("AI:", StringComparison.OrdinalIgnoreCase))
            clean = clean.Substring(3).Trim();
        return clean switch
        {
            "CostClassificationProposal" => App.Translations.JournalAgentCostClassification,
            "PurposeAssignmentProposal" => App.Translations.JournalAgentPurposeAssignment,
            _ => clean,
        };
    }

    public static System.Collections.Generic.List<Guid> Undone(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try { return JournalAccess.Undone(db, ctx); }
        catch (Exception ex)
        {
            App.Log.Warning($"[Journal] the undone entries could not be read: {ex.Message}");
            return new System.Collections.Generic.List<Guid>();
        }
    }

    public static string What(string action, long count, string inputs, string fromState, string toState, bool undone)
    {
        var what = WhatOf(action, count, inputs, fromState, toState);
        return undone ? string.Format(App.Translations.JournalWhatUndone, what) : what;
    }

    private static string WhatOf(string action, long count, string inputs, string fromState, string toState)
    {
        switch (action)
        {
            case Journal.InvoiceDaily:
                var amount = DailyAmount(inputs);
                return string.IsNullOrEmpty(amount)
                    ? string.Format(App.Translations.JournalWhatDaily, count)
                    : string.Format(App.Translations.JournalWhatDailyAmount, count, amount);
            case Journal.InvoiceDraft: return App.Translations.JournalWhatDraft;
            case Journal.InvoiceFaktApp: return App.Translations.JournalWhatFaktApp;
            case Journal.InvoicePaymentReport: return App.Translations.JournalWhatPaymentReport;
            case Journal.InvoiceFaktAppPayment: return App.Translations.JournalWhatFaktAppPayment;
            case Journal.CostInvoiceFaktApp: return App.Translations.JournalWhatSupplierFaktApp;
            case Journal.CostClassify: return App.Translations.JournalWhatCostClassify;
            case Journal.CostConfirm: return App.Translations.JournalWhatCostConfirm;
            case Journal.CostUndo: return App.Translations.JournalWhatCostUndo;
            case Journal.CostProposal: return App.Translations.JournalWhatCostProposal;
            case Journal.CostProposalUndo: return App.Translations.JournalWhatCostProposalUndo;
            case Journal.PurposeProposal: return App.Translations.JournalWhatPurposeProposal;
            case Journal.PurposeUndo: return App.Translations.JournalWhatPurposeUndo;
            case Journal.PurposeSet: return App.Translations.JournalWhatPurposeSet;
            case Journal.TrustSet: return App.Translations.JournalWhatTrustSet;
            case Journal.TrustUndo: return App.Translations.JournalWhatTrustUndo;
            case Journal.PartnerEvent: return App.Translations.JournalWhatPartnerEvent;
            case Journal.EngineStep: return App.Translations.JournalWhatEngineStep;
            case Journal.OrderImport: return App.Translations.JournalWhatOrderImport;
            case Journal.PeopleBirthday: return App.Translations.JournalWhatPeopleBirthday;
            case Journal.State: return string.Format(App.Translations.JournalWhatState, fromState ?? "", toState ?? "");
            default: return action ?? "";
        }
    }

    private static string DailyAmount(string inputs)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(inputs)) return "";
            using var doc = JsonDocument.Parse(inputs);

            if (!doc.RootElement.TryGetProperty("Amounts", out var amounts) && !doc.RootElement.TryGetProperty("amounts", out amounts)) return "";
            if (amounts.ValueKind != JsonValueKind.Object) return "";
            var sums = amounts.EnumerateObject().Select(p => (p.Name, p.Value.GetDecimal())).ToList();
            return sums.Count == 0 ? "" : TodayFormat.Money(sums).Replace(' ', ' ');
        }
        catch (Exception) { return ""; }
    }

    public static string Why(string action, string reason)
    {
        switch (action)
        {
            case Journal.InvoiceDaily: return App.Translations.JournalWhyDaily;
            case Journal.InvoiceDraft: return App.Translations.JournalWhyDraft;
            case Journal.InvoiceFaktApp: return App.Translations.JournalWhyFaktApp;
            default: return LocalizeReason(reason);
        }
    }

    private static string LocalizeReason(string reason)
    {
        if (string.IsNullOrEmpty(reason)) return "";
        const string notDelivered = "Not delivered to ";
        if (reason.StartsWith(notDelivered, StringComparison.Ordinal))
        {
            var rest = reason.Substring(notDelivered.Length);
            var nowAt = rest.IndexOf(" now (", StringComparison.Ordinal);
            if (nowAt > 0)
            {
                var partner = rest.Substring(0, nowAt);
                var tail = rest.Substring(nowAt + " now (".Length);
                const string queuedSuffix = "; queued for the retry job.";
                var queued = tail.EndsWith(queuedSuffix, StringComparison.Ordinal);
                if (queued)
                    tail = tail.Substring(0, tail.Length - queuedSuffix.Length);
                if (tail.EndsWith(")", StringComparison.Ordinal))
                    tail = tail.Substring(0, tail.Length - 1);
                return queued
                    ? string.Format(App.Translations.JournalWhyNotDeliveredQueued, partner, tail)
                    : string.Format(App.Translations.JournalWhyNotDelivered, partner, tail);
            }
        }
        if (string.Equals(reason, "FaktApp reports the payment.", StringComparison.Ordinal))
            return App.Translations.JournalWhyFaktAppPayment;
        if (string.Equals(reason, "FaktApp reports the supplier invoice paid.", StringComparison.Ordinal))
            return App.Translations.JournalWhyFaktAppSupplierPaid;
        return reason;
    }

    public static string RecordCell(AppDatabase db, IBusinessContext<UserProfile> ctx, string tenantCode, string tenantName, string entityType, string entityId, string recordLabel)
    {
        var current = CurrentCode(db, ctx);
        var mine = !string.IsNullOrEmpty(tenantCode) && current == tenantCode;
        var label = Label(db, ctx, mine, entityType, entityId, recordLabel);
        var url = mine ? RecordUrl(entityType, entityId) : "";
        var record = string.IsNullOrWhiteSpace(label) ? "" : string.IsNullOrEmpty(url) ? ActivityInbox.Md(label) : "[" + ActivityInbox.Md(label) + "](<" + url + ">)";
        if (!TodayList.ShowsTenants(db, ctx) || string.IsNullOrWhiteSpace(tenantName))
            return record;
        var company = "**" + ActivityInbox.Md(tenantName) + "**";
        return string.IsNullOrEmpty(record) ? company : company + " · " + record;
    }

    private static string CurrentCode(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try { return TenantContext.Current(db, ctx)?.Code ?? ""; }
        catch (Exception) { return ""; }
    }

    private static string Label(AppDatabase db, IBusinessContext<UserProfile> ctx, bool mine, string entityType, string entityId, string recordLabel)
    {
        if (!string.IsNullOrWhiteSpace(recordLabel)) return recordLabel;
        if (mine && entityType == nameof(OutgoingInvoice) && Guid.TryParse(entityId, out var id))
            return Scope.Of(db, ctx, db.OutgoingInvoiceSet).Where(i => i.Id == id).Select(i => i.Number).FirstOrDefault() ?? "";
        return "";
    }

    private static string RecordUrl(string entityType, string entityId)
    {
        if (!Guid.TryParse(entityId, out var id)) return "";
        string url;
        switch (entityType)
        {
            case nameof(OutgoingInvoice): url = App.Urls.Pages.Outgoing_Invoice_detail.Generate(id); break;
            case nameof(IncomingInvoice): url = App.Urls.Pages.Incoming_Invoice_detail.Generate(id); break;
            case nameof(Sale): url = App.Urls.Pages.Sale_detail.Generate(id); break;
            case nameof(Person): url = App.Urls.Pages.Person_detail.Generate(id); break;
            default: return "";
        }
        return AppUrls.Path(url);
    }
}
