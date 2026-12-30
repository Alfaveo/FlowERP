namespace FlowERP;

using System;
using System.Linq;

public static class InvoiceStoredFields
{
    private sealed class Stored
    {
        public decimal? TotalWithoutVat, TotalVat, TotalWithVat;
        public string CancelReason;
        public string Number;
    }

    public static bool Keep(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null)
            return true;
        var id = invoice.Id;

        var stored = (id == Guid.Empty ? null : db.OutgoingInvoiceSet.Where(i => i.Id == id).Select(i => new Stored
        {
            TotalWithoutVat = i.TotalWithoutVat,
            TotalVat = i.TotalVat,
            TotalWithVat = i.TotalWithVat,
            CancelReason = i.CancelReason,
            Number = i.Number,
        }).Take(1).ToList().FirstOrDefault()) ?? new Stored();
        var same = stored.TotalWithoutVat == invoice.TotalWithoutVat && stored.TotalVat == invoice.TotalVat
            && stored.TotalWithVat == invoice.TotalWithVat && (stored.CancelReason ?? "") == (invoice.CancelReason ?? "")
            && ((stored.Number ?? "") == (invoice.Number ?? "") || IsCodeNumber(invoice));
        if (!same)
            App.Log.Warning($"[Invoicing] invoice {id}: a save changes its stored totals, its reason of cancellation or its number: refused.");
        return same;
    }

    public static bool IsCodeNumber(OutgoingInvoice invoice) =>
        invoice != null && Given.TryGetValue(invoice, out var given) && given.Value == (invoice.Number ?? "");

    public static void NumberedByCode(OutgoingInvoice invoice, string number)
    {
        if (invoice == null || string.IsNullOrWhiteSpace(number))
            return;
        Given.AddOrUpdate(invoice, new Mark { Value = number });
    }

    private sealed class Mark { public string Value; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OutgoingInvoice, Mark> Given =
        new System.Runtime.CompilerServices.ConditionalWeakTable<OutgoingInvoice, Mark>();

    public static bool KeepItem(AppDatabase db, OutgoingInvoiceItem item)
    {
        if (item == null)
            return true;
        var id = item.Id;

        var storedPart = id != Guid.Empty && db.OutgoingInvoiceItemSet.Where(i => i.Id == id).Select(i => i.AgreedPricePart).Take(1).ToList().FirstOrDefault();
        var kept = storedPart == item.AgreedPricePart;
        if (!kept)
            App.Log.Warning($"[Invoicing] invoice line {id}: a save changes whether it is a part of the agreed price: refused.");
        return kept;
    }

    private static readonly Permission[] LineRights = { Permission.InvoiceDraftEdit, Permission.InvoiceIssue, Permission.InvoiceCancel };

    public static bool MayAddLine(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice, OutgoingInvoiceItem line) =>
        invoice != null && line != null && Scope.CanChangeLine(db, ctx, invoice, LineRights) && CaseInvoices.IsWorkingDraft(invoice) && StoredWorkingDraft(db, invoice)
        && Scope.KeepsReferences(db, line, invoice.Tenant) && Scope.KeepsLinks(db, line, "DeliveryNoteItem", "SalesSubscription")
        && CaseInvoices.KeepsLineFaktAppId(db, line) && KeepItem(db, line) && GoodsSales.LineAllowed(db, line);

    private static bool StoredWorkingDraft(AppDatabase db, OutgoingInvoice invoice)
    {
        var id = invoice.Id;
        var draft = OutgoingInvoiceStatus.DRAFT;
        var stored = id == Guid.Empty ? null : db.OutgoingInvoiceSet.Where(i => i.Id == id)
            .Select(i => new { Draft = i.Status == draft, i.FaktAppID }).Take(1).ToList().FirstOrDefault();
        return stored == null || (stored.Draft && string.IsNullOrEmpty(stored.FaktAppID));
    }
}
