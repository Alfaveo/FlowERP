namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class CreditNotes
{
    public static IQueryable<CreditNote> Of(AppDatabase db, OutgoingInvoice invoice) => db.CreditNoteSet.Where(c => c.Invoice == invoice);

    public static decimal Remaining(AppDatabase db, OutgoingInvoice invoice)
    {

        var amounts = InvoiceAmounts.Of(db, invoice);
        return amounts.Gross + amounts.Credited;
    }

    public static string WhyNot(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice)
    {
        if (invoice == null) return "No invoice.";
        var access = Access.Why(ctx, db, Permission.InvoiceIssue);
        if (access != null) return access;
        if (invoice.Status == OutgoingInvoiceStatus.DRAFT) return "A draft invoice is changed, not credited.";
        if (invoice.Status == OutgoingInvoiceStatus.CANCELLED) return "The invoice is cancelled.";
        if (Remaining(db, invoice) <= 0.005m) return $"Invoice {invoice.Number} is credited in full already.";
        return null;
    }

    public static CreditNote CreateFull(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice, string reason) =>
        CreateForItems(db, ctx, invoice, invoice?.Items.ToList(), reason);

    public static CreditNote CreateForItems(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice, List<OutgoingInvoiceItem> lines, string reason)
    {
        var why = WhyNot(db, ctx, invoice);
        if (why != null) throw new BusinessException(why);
        lines = (lines ?? new List<OutgoingInvoiceItem>()).Where(l => l != null && l.Invoice == invoice).ToList();
        if (lines.Count == 0) throw new BusinessException("No line of the invoice to credit.");
        var credited = lines.FirstOrDefault(l => db.CreditNoteItemSet.Any(c => c.InvoiceItem == l));
        if (credited != null) throw new BusinessException($"'{credited.Name}' is credited already.");

        var sale = invoice.SaleInvoiceBridges.Select(b => b.Sale).FirstOrDefault(s => s != null);
        var company = sale?.Customer?.Company;
        var tenant = invoice.Tenant ?? sale?.Tenant;
        var number = NumberSeriesService.Next(db, tenant, DocumentType.CREDIT_NOTE, () => "CN-" + (invoice.Number ?? invoice.Id.ToString("N").Substring(0, 8)), out var taken);

        try { return Make(db, invoice, lines, reason, sale, company, tenant, number); }
        catch
        {
            NumberSeriesService.GiveBack(taken);
            throw;
        }
    }

    private static CreditNote Make(AppDatabase db, OutgoingInvoice invoice, List<OutgoingInvoiceItem> lines, string reason, Sale sale, Company company, Tenant tenant, string number)
    {
        var note = db.CreditNoteSet.Add(new CreditNote
        {
            Tenant = tenant,
            TenantCode = tenant?.Code ?? "",
            Number = number,
            Invoice = invoice,
            Currency = invoice.Currency ?? sale?.Currency,
            IssueDate = DateTime.Today,
            TaxPointDate = DateTime.Today,
            Reason = string.IsNullOrWhiteSpace(reason) ? "Cancellation of invoice " + invoice.Number : reason.Trim(),
            TotalWithoutVat = 0m,
            TotalWithVat = 0m,
        });
        foreach (var line in lines)
        {
            var item = db.CreditNoteItemSet.Add(new CreditNoteItem
            {
                CreditNote = note,
                InvoiceItem = line,
                Name = line.Name ?? "",
                Quantity = -line.Quantity,
                UnitPrice = Math.Round(line.UnitPrice * (1m - line.DiscountPercent / 100m), 4),
                TaxType = VatRules.ForInvoiceLine(db, company, line) ?? line.TaxType,
                UnitOfMeasure = line.UnitOfMeasure,
            });
            note.Items.Add(item);
        }

        var doc = InvoiceDocument.ForCreditNote(db, note);
        note.TotalWithoutVat = doc.TotalWithoutVat;
        note.TotalWithVat = doc.TotalWithVat;
        var pdf = InvoicePdf.Render(doc);
        var isdoc = IsdocXml.Build(doc);
        note.Document.AddRevision("CreditNote_" + IsdocXml.Safe(number) + ".pdf", pdf);
        note.IsdocDocument.AddRevision(IsdocXml.FileName(doc), isdoc);

        note.IssuedLanguage = doc.Language;
        App.Log.Info($"CreditNotes: {number} credits {invoice.Number} ({InvoiceDocument.Num(doc.TotalWithVat)} {doc.Currency}), PDF {pdf.Length} B, ISDOC {isdoc.Length} B.");
        return note;
    }

    public static string PreviewHtml(AppDatabase db, CreditNote note)
    {
        if (note == null) return "";
        try
        {
            var doc = InvoiceDocument.ForCreditNote(db, note);
            if (Differs(note, doc))
                ShowCounted(doc, InvoiceAmounts.CreditOf(db, note));
            return doc.Html();
        }
        catch (Exception ex) { return "<div style=\"color:#b91c1c\">The preview could not be rendered: " + System.Net.WebUtility.HtmlEncode(ex.Message) + "</div>"; }
    }

    public static string LinesDiffer(AppDatabase db, CreditNote note)
    {
        if (note == null) return "";
        try
        {
            var doc = InvoiceDocument.ForCreditNote(db, note);
            if (!Differs(note, doc)) return "";
            var credit = InvoiceAmounts.CreditOf(db, note);
            return string.Format(App.Translations.CreditNoteLinesDiffer, Currencies.Format(Math.Abs(credit.Gross), doc.Currency), Currencies.Format(Math.Abs(doc.TotalWithVat), doc.Currency));
        }
        catch (Exception) { return ""; }
    }

    private static bool Differs(CreditNote note, InvoiceDocument doc) =>
        Fin.Real(note.IssueDate) && Math.Abs(Math.Abs(note.TotalWithVat) - Math.Abs(doc.TotalWithVat)) >= 0.01m;

    private static void ShowCounted(InvoiceDocument doc, InvoiceAmounts.Credit credit)
    {
        var sign = doc.TotalWithVat > 0m ? -1m : 1m;
        doc.TotalWithoutVat = sign * credit.Net;
        doc.TotalWithVat = sign * credit.Gross;
        doc.TotalVat = doc.TotalWithVat - doc.TotalWithoutVat;

        doc.VatGroups = credit.Lines.Count != doc.Lines.Count ? new List<InvoiceDocument.VatGroup>()
            : credit.Lines.Select((l, i) => (Rate: doc.Lines[i].VatRate, Net: sign * l.Net, Vat: sign * l.Vat))
                .GroupBy(x => x.Rate).OrderByDescending(g => g.Key)
                .Select(g => new InvoiceDocument.VatGroup { Rate = g.Key, Base = g.Sum(x => x.Net), Vat = g.Sum(x => x.Vat), Total = g.Sum(x => x.Net + x.Vat) })
                .ToList();
    }
}
