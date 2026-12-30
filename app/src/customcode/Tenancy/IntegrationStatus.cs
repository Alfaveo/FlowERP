namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class IntegrationStatus
{
    private static readonly IReadOnlyDictionary<string, string[]> Actions = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [IntegrationPartner.FAKTAPP.Code] = new[] { Journal.InvoiceFaktApp, Journal.InvoiceFaktAppPayment, Journal.InvoicePaymentReport, Journal.CostInvoiceFaktApp },
        [IntegrationPartner.MAKEJ.Code] = new[] { Journal.PartnerEvent, Journal.InvoiceDraft },
    };

    private const string QueuedKey = "queued";
    private const string QueuedText = "\"" + QueuedKey + "\":\"";

    private const int Candidates = 20;

    private static IQueryable<JournalEntry> EntriesOf(AppDatabase db, IBusinessContext<UserProfile> ctx, TenantIntegration integration)
    {
        var current = TenantContext.Current(db, ctx);
        if (db == null || integration?.Tenant == null || integration.Partner == null || current == null || integration.Tenant.Id != current.Id
            || !Actions.TryGetValue(integration.Partner.Code ?? "", out var actions))
            return null;
        return JournalAccess.Of(db, ctx, db.JournalEntrySet).Where(e => actions.Contains(e.Action));
    }

    public static string LastText(AppDatabase db, IBusinessContext<UserProfile> ctx, TenantIntegration integration)
    {
        var latest = EntriesOf(db, ctx, integration)?.OrderByDescending(e => e.At)
            .Select(e => new { e.At, e.Action, e.RecordCount, e.Inputs, e.EntityType, e.FromState, e.ToState }).FirstOrDefault();
        return latest == null ? "" : JournalUi.When(latest.At) + " " + JournalUi.What(latest.Action, latest.RecordCount, latest.Inputs, JournalPage.StateName(latest.EntityType, latest.FromState), JournalPage.StateName(latest.EntityType, latest.ToState), false);
    }

    public static string ErrorText(AppDatabase db, IBusinessContext<UserProfile> ctx, TenantIntegration integration)
    {
        var latest = EntriesOf(db, ctx, integration)?.Where(e => e.Action == Journal.PartnerEvent && e.Inputs != null && e.Inputs.Contains(QueuedText))
            .OrderByDescending(e => e.At).Select(e => new { e.At, e.Action, e.Reason, e.Inputs }).Take(Candidates).ToList()
            .FirstOrDefault(e => !string.IsNullOrEmpty(Journal.ValueOf(e.Inputs, QueuedKey)));
        return latest == null ? "" : JournalUi.When(latest.At) + " " + JournalUi.Why(latest.Action, latest.Reason);
    }
}
