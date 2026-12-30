namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class InvoiceAmounts
{
    public sealed class Amounts
    {
        public decimal Net { get; init; }
        public decimal Gross { get; init; }
        public decimal Credited { get; init; }
        public decimal Paid { get; init; }
        public decimal Remaining { get; init; }
        public DateTime? DueDate { get; init; }
        public bool Overdue { get; init; }

        public string Currency { get; init; } = "";
    }

    private static readonly Amounts None = new Amounts();

    public static decimal LineNet(decimal quantity, decimal unitPrice, decimal discountPercent) => quantity * unitPrice * (100m - discountPercent) / 100m;

    public static decimal LineNetRounded(decimal quantity, decimal unitPrice, decimal discountPercent) => Rounding.R2(LineNet(quantity, unitPrice, discountPercent));

    public static decimal NetOf(IEnumerable<OutgoingInvoiceItem> lines) =>
        lines == null ? 0m : lines.Sum(i => LineNetRounded(i.Quantity, i.UnitPrice, i.DiscountPercent));

    public static decimal Net(OutgoingInvoice invoice) => NetOf(invoice?.Items);

    public static decimal PartnerNetOf(IEnumerable<OutgoingInvoiceItem> lines) =>
        lines == null ? 0m : lines.Sum(i => i.Quantity * i.UnitPrice * (1m - i.DiscountPercent / 100m));

    public static decimal Net(IncomingInvoice invoice) =>
        invoice?.Items == null ? 0m : Rounding.R2(invoice.Items.Sum(i => LineNet(i.Quantity, i.UnitPrice, i.DiscountPercent)));

    public static decimal GrossOf(IEnumerable<IncomingInvoiceItem> lines) =>
        Rounding.R2((lines ?? Enumerable.Empty<IncomingInvoiceItem>()).Sum(l => LineNet(l.Quantity, l.UnitPrice, l.DiscountPercent) * (1m + (l.TaxType?.VATRate ?? 0m) / 100m)));

    public static bool IsOpen(OutgoingInvoice invoice) =>
        invoice?.Status != null && invoice.Status != OutgoingInvoiceStatus.DRAFT && invoice.Status != OutgoingInvoiceStatus.CANCELLED && invoice.Status != OutgoingInvoiceStatus.PAID;

    public static bool IsOpen(IncomingInvoice invoice) =>
        invoice != null && (invoice.Status == null || invoice.Status == IncomingInvoiceStatus.NEW || invoice.Status == IncomingInvoiceStatus.APPROVED);

    public static Amounts Of(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null)
            return None;
        var (net, vat, currency) = InvoiceDocument.TotalsOf(db, invoice);
        var gross = net + vat;
        var credited = CreditNotesOf(db, invoice).Sum(c => CreditIn(db, invoice, currency, c));
        var paidInFull = invoice.Status == OutgoingInvoiceStatus.PAID;
        var paid = paidInFull && invoice.AmountPaid == 0m ? gross + credited : invoice.AmountPaid;
        var remaining = IsOpen(invoice) ? Math.Max(0m, gross + credited - invoice.AmountPaid) : 0m;
        return new Amounts
        {
            Net = net,
            Gross = gross,
            Credited = credited,
            Paid = paid,
            Remaining = remaining,
            DueDate = Fin.RealOrNull(invoice.DueDate),
            Overdue = remaining > 0m && Fin.Real(invoice.DueDate) && invoice.DueDate.Date < Clock.Today,
            Currency = currency ?? "",
        };
    }

    public sealed class Credit
    {
        public List<(CreditNoteItem Item, decimal Net, decimal Vat)> Lines = new List<(CreditNoteItem, decimal, decimal)>();
        public decimal Net, Gross;

        public string Currency = "";

        public string Failed;
    }

    public static Credit CreditOf(AppDatabase db, CreditNote note)
    {
        var c = new Credit();
        if (note == null || !Fin.Real(note.IssueDate))
            return c;
        InvoiceDocument doc = null;
        try { doc = InvoiceDocument.ForCreditNote(db, note); }
        catch (Exception ex) { c.Failed = ex.Message; }
        c.Currency = doc?.Currency ?? note.Currency?.Code ?? note.Invoice?.Currency?.Code ?? "";

        var items = (note.Items ?? Enumerable.Empty<CreditNoteItem>()).OrderBy(i => i.Name).ToList();
        var lines = new List<(CreditNoteItem Item, decimal Net, decimal Vat)>();
        for (var i = 0; i < items.Count; i++)
        {
            var line = doc != null && i < doc.Lines.Count ? doc.Lines[i] : null;
            lines.Add((items[i], line?.Net ?? Rounding.R2(items[i].Quantity * items[i].UnitPrice), line?.Vat ?? 0m));
        }
        var lineNet = lines.Sum(l => l.Net);
        var lineGross = lines.Sum(l => l.Net + l.Vat);

        var sign = note.TotalWithVat > 0m || (note.TotalWithVat == 0m && note.TotalWithoutVat > 0m) ? -1m : 1m;
        var amount = (Net: sign * note.TotalWithoutVat, Gross: sign * note.TotalWithVat);
        c.Net = amount.Net;
        c.Gross = amount.Gross;
        if (c.Net == 0m && c.Gross == 0m)
            return c;

        var netShares = Shares(lines.Select(l => l.Net).ToList()) ?? Shares(lines.Select(l => l.Net + l.Vat).ToList());
        if (netShares == null)
            return c;
        var vatShares = Shares(lines.Select(l => l.Vat).ToList()) ?? netShares;
        var nets = Spread(c.Net, netShares);
        var vats = Spread(c.Gross - c.Net, vatShares);
        c.Lines = lines.Select((l, i) => (l.Item, nets[i], vats[i])).ToList();
        return c;
    }

    private static List<decimal> Shares(List<decimal> values)
    {
        var total = values.Sum();
        return total == 0m ? null : values.Select(v => v / total).ToList();
    }

    private static List<decimal> Spread(decimal amount, List<decimal> shares)
    {
        var parts = new List<decimal>();
        for (var i = 0; i < shares.Count; i++)
            parts.Add(i == shares.Count - 1 ? amount - parts.Sum() : Rounding.R2(amount * shares[i]));
        return parts;
    }

    private static decimal CreditIn(AppDatabase db, OutgoingInvoice invoice, string code, CreditNote note)
    {
        var credit = CreditOf(db, note);
        if (credit.Gross == 0m || string.IsNullOrEmpty(credit.Currency) || string.IsNullOrEmpty(code) || credit.Currency == code)
            return credit.Gross;
        var rates = FinanceRates.Of(db, invoice.Tenant);
        var day = Fin.RealOrNull(invoice.TaxPointDate) ?? Fin.RealOrNull(invoice.IssueDate) ?? Clock.Today;
        var noteDay = Fin.RealOrNull(note.TaxPointDate) ?? Fin.RealOrNull(note.IssueDate) ?? day;

        var noteCzk = rates.Czk(credit.Currency, noteDay);
        var baseAtNote = rates.Czk(rates.BaseCode, noteDay);
        var baseAtInvoice = rates.Czk(rates.BaseCode, day);
        var invoiceCzk = rates.Czk(code, day);
        if (noteCzk == null || baseAtNote == null || baseAtInvoice == null || invoiceCzk == null || baseAtNote.Value == 0m || invoiceCzk.Value == 0m)
            return credit.Gross;
        return Rounding.R2(credit.Gross * noteCzk.Value / baseAtNote.Value * baseAtInvoice.Value / invoiceCzk.Value);
    }

    private static List<CreditNote> CreditNotesOf(AppDatabase db, OutgoingInvoice invoice) =>
        invoice == null || invoice.Id == Guid.Empty ? new List<CreditNote>() : CreditNotes.Of(db, invoice).ToList();

    public static decimal RemainingInBase(AppDatabase db, OutgoingInvoice invoice, Func<decimal, string, DateTime, decimal> toBase, Amounts amounts = null)
    {
        if (invoice == null || !IsOpen(invoice) || toBase == null)
            return 0m;
        var a = amounts ?? Of(db, invoice);
        var day = Fin.RealOrNull(invoice.TaxPointDate) ?? Fin.RealOrNull(invoice.IssueDate) ?? Clock.Today;
        var total = toBase(a.Gross - invoice.AmountPaid, a.Currency, day);
        foreach (var note in CreditNotesOf(db, invoice))
        {
            var credit = CreditOf(db, note);
            total += toBase(credit.Gross, string.IsNullOrEmpty(credit.Currency) ? a.Currency : credit.Currency, Fin.RealOrNull(note.TaxPointDate) ?? Fin.RealOrNull(note.IssueDate) ?? day);
        }
        return Math.Max(0m, total);
    }

    public static Amounts Of(IncomingInvoice invoice)
    {
        if (invoice == null)
            return None;

        var lines = invoice.Items != null && invoice.Items.Any();
        var gross = string.IsNullOrEmpty(invoice.FaktAppID) && lines ? GrossOf(invoice.Items) : invoice.TotalWithTax;
        var paidInFull = invoice.Status == IncomingInvoiceStatus.PAID;
        var remaining = IsOpen(invoice) ? Math.Max(0m, gross - invoice.AmountPaid) : 0m;
        return new Amounts
        {
            Net = lines ? Net(invoice) : invoice.TotalWithoutTax,
            Gross = gross,
            Paid = paidInFull && invoice.AmountPaid == 0m ? gross : invoice.AmountPaid,
            Remaining = remaining,
            DueDate = Fin.RealOrNull(invoice.DueDate),
            Overdue = remaining > 0m && Fin.Real(invoice.DueDate) && invoice.DueDate.Date < Clock.Today,
            Currency = Currencies.CodeOf(invoice.Currency, invoice.Tenant?.DefaultCurrency),
        };
    }

    public static List<IncomingInvoice> UnpaidReceived(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return new List<IncomingInvoice>();
        var open = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet)
            .Where(i => i.Status == null || i.Status == IncomingInvoiceStatus.NEW || i.Status == IncomingInvoiceStatus.APPROVED)
            .ToList()
            .Where(i => Of(i).Remaining > 0m)
            .OrderBy(i => i.DueDate)
            .ToList();

        var advances = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet)
            .Where(i => i.Status != IncomingInvoiceStatus.CANCELLED && i.Number != null && i.Number.Trim().ToUpper().StartsWith("ZF"))
            .Select(i => i.Number).ToList();
        if (open.Count == 0 || !advances.Any(FinanceLedger.IsAdvance))
            return open;
        var all = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.Status != IncomingInvoiceStatus.CANCELLED).ToList();
        var settled = FinanceLedger.Settled(all);
        var byId = all.ToDictionary(i => i.Id);
        var paidBy = new HashSet<Guid>(settled
            .Where(kv => byId.TryGetValue(kv.Key, out var a) && (a.Status == IncomingInvoiceStatus.PAID || Fin.Real(a.PaidDate)))
            .Select(kv => kv.Value.Id));
        return open.Where(i => !settled.ContainsKey(i.Id) && !paidBy.Contains(i.Id)).ToList();
    }
}
