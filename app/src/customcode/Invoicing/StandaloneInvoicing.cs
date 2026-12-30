namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;

public static class StandaloneInvoicing
{
    public sealed class Documents
    {
        public InvoiceDocument Doc;
        public byte[] Pdf;
        public byte[] Isdoc;
        public string PdfName = "", IsdocName = "";
        public bool Generated;
    }

    public static Documents Render(AppDatabase db, OutgoingInvoice invoice)
    {
        var doc = InvoiceDocument.ForInvoice(db, invoice);
        var pdf = InvoicePdf.Render(doc);
        var isdoc = IsdocXml.Build(doc);
        return new Documents
        {
            Doc = doc,
            Pdf = pdf,
            Isdoc = isdoc,
            Generated = true,
            PdfName = "Invoice_" + IsdocXml.Safe(doc.Number) + ".pdf",
            IsdocName = IsdocXml.FileName(doc),
        };
    }

    public static Documents Ensure(AppDatabase db, OutgoingInvoice invoice, bool force = false)
    {
        if (!force && Has(invoice.IsdocDocument) && Has(invoice.Document))
        {
            try
            {
                var pdfRev = invoice.Document.GetLatestRevision();
                var isdocRev = invoice.IsdocDocument.GetLatestRevision();
                return new Documents
                {
                    Doc = InvoiceDocument.ForInvoice(db, invoice),
                    Pdf = pdfRev.Content,
                    Isdoc = isdocRev.Content,
                    PdfName = pdfRev.FileName,
                    IsdocName = isdocRev.FileName,
                };
            }
            catch (Exception ex)
            {

                App.Log.Debug("StandaloneInvoicing.Ensure: stored documents not readable now (" + ex.Message + ") - rendered again.");
                return Render(db, invoice);
            }
        }
        var docs = Render(db, invoice);
        invoice.Document.AddRevision(docs.PdfName, docs.Pdf);
        invoice.IsdocDocument.AddRevision(docs.IsdocName, docs.Isdoc);
        KeepLanguage(invoice, docs.Doc);
        App.Log.Info($"StandaloneInvoicing: {docs.Doc.Number} - PDF {docs.Pdf.Length} B, ISDOC {docs.Isdoc.Length} B, QR {(docs.Doc.QrPayload != null ? docs.Doc.QrKind.ToString() : "none (no bank account)")}.");
        return docs;
    }

    private static void KeepLanguage(OutgoingInvoice invoice, InvoiceDocument doc)
    {
        if (invoice.Status == OutgoingInvoiceStatus.DRAFT || (string.IsNullOrWhiteSpace(invoice.IssuedLanguage) && !doc.IssuedBeforeLanguages))
            invoice.IssuedLanguage = doc.Language;
    }

    public static void OnStatusChanged(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null || invoice.Status != OutgoingInvoiceStatus.ISSUED || Has(invoice.IsdocDocument))
            return;

        if (!string.IsNullOrEmpty(invoice.FaktAppID))
            return;
        try
        {
            if (invoice.IssueDate == null) invoice.IssueDate = DateTime.Today;
            Ensure(db, invoice, force: true);
        }
        catch (Exception ex)
        {
            App.Log.Error($"StandaloneInvoicing: the documents of {invoice.Number} could not be generated.", ex);
        }
    }

    public static string CancelDraft(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice)
    {
        if (invoice == null) throw new BusinessException("No invoice.");
        Access.Require(ctx, db, Permission.InvoiceCancel);
        if (invoice.Status != OutgoingInvoiceStatus.DRAFT || !invoice.CanChangeState(OutgoingInvoiceStatus.CANCELLED))
            throw new BusinessException(string.Format(App.Translations.InvoiceCancelDraftNotDraft, invoice.Number, invoice.Status?.Name));
        invoice.Status = OutgoingInvoiceStatus.CANCELLED;
        return string.Format(App.Translations.InvoiceCancelDraftDone, invoice.Number);
    }

    public static string Issue(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice, bool send)
    {
        if (invoice == null) throw new BusinessException("No invoice.");
        Access.Require(ctx, db, Permission.InvoiceIssue);

        var id = invoice.Id;
        if (!db.OutgoingInvoiceSet.Where(i => i.Id == id && i.Status == OutgoingInvoiceStatus.DRAFT).Select(i => i.Id).Any())
            throw new BusinessException(invoice.Status == OutgoingInvoiceStatus.DRAFT
                ? $"Invoice {invoice.Number} was issued meanwhile by another run."
                : $"Invoice {invoice.Number} is {invoice.Status?.Name} - only a draft is issued.");
        var message = IssueBySystem(db, invoice, send, out var unsaved);

        try
        {
            db.SaveChanges();
        }
        catch
        {
            NumberSeriesService.GiveBack(unsaved);
            throw;
        }
        return message;
    }

    public static Func<string, int> HoldFor;

    public static string HoldKey(OutgoingInvoice invoice) =>
        invoice == null ? "" : (invoice.Number ?? "") + " " + string.Join(" ", invoice.SaleInvoiceBridges.Select(b => b.Sale?.Customer?.Company?.Email ?? ""));

    public static string IssueBySystem(AppDatabase db, OutgoingInvoice invoice, bool send) => IssueBySystem(db, invoice, send, out _);

    public static string IssueBySystem(AppDatabase db, OutgoingInvoice invoice, bool send, out NumberSeriesService.Taken unsaved)
    {
        var message = IssueOnly(db, invoice, out _, out var taken);
        unsaved = taken;
        var hold = HoldFor?.Invoke(HoldKey(invoice)) ?? 0;
        if (hold > 0)
        {
            App.Log.Info($"StandaloneInvoicing: holding the issue of {invoice.Number} for {hold} ms before its mail and its save (a hold the test instance forces)");
            System.Threading.Thread.Sleep(hold);
        }
        if (!send)
            return message;

        if (!FaktAppOnly.FlowErpMails(db, invoice))
            return message + " " + FaktAppOnly.Refusal(db, invoice);
        try
        {
            return message + " " + InvoiceMails.Queue(db, invoice).Answer;
        }
        catch
        {

            NumberSeriesService.GiveBack(taken);
            throw;
        }
    }

    public static string WhyNotIssue(AppDatabase db, OutgoingInvoice invoice, bool warn = true)
    {
        var refusal = IssueRefusal(db, invoice, warn);
        if (refusal != null)
            return refusal;

        bool can;
        askedBeforeNumber = invoice.Id;
        try { can = invoice.CanChangeState(OutgoingInvoiceStatus.ISSUED); }
        finally { askedBeforeNumber = null; }
        if (!can)
            return $"Invoice {invoice.Number} cannot be issued now (the conditions of the issue refuse it) - it stays a draft.";
        return null;
    }

    [ThreadStatic] private static Guid? askedBeforeNumber;

    public static bool NumbersBeforeIssue(OutgoingInvoice invoice) => invoice != null && askedBeforeNumber == invoice.Id;

    public static bool IssuesWithNumber(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null)
            return false;
        if (NumbersBeforeIssue(invoice) || InvoiceStoredFields.IsCodeNumber(invoice))
            return true;
        var faktAppId = (invoice.FaktAppID ?? "").Trim();
        if (faktAppId.Length > 0 && faktAppId != FaktAppHandoff.ImportedMarker)
            return true;
        var id = invoice.Id;
        var stored = id == Guid.Empty ? null : db.OutgoingInvoiceSet.Where(i => i.Id == id).Select(i => new { i.Number }).Take(1).ToList().FirstOrDefault();
        if (stored == null)
            return !string.IsNullOrWhiteSpace(invoice.Number);
        return !string.IsNullOrWhiteSpace(stored.Number) && stored.Number == invoice.Number;
    }

    private static string IssueOnly(AppDatabase db, OutgoingInvoice invoice, out Documents docs, out NumberSeriesService.Taken taken)
    {
        docs = null;
        taken = null;
        if (invoice == null) throw new BusinessException("No invoice.");

        var why = WhyNotIssue(db, invoice);
        if (why != null)
            throw new BusinessException(why);

        var toFaktApp = string.IsNullOrEmpty(invoice.FaktAppID) && OutgoingInvoiceDispatcher.TargetFor(db, invoice).Enabled;

        if (string.IsNullOrWhiteSpace(invoice.Number))
        {
            var id = invoice.Id;
            var stored = db.OutgoingInvoiceSet.Where(i => i.Id == id).Select(i => i.Number).ToList().FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(stored))
                invoice.Number = stored;
        }

        var draftNumber = invoice.Number;
        var numbered = string.IsNullOrWhiteSpace(invoice.Number);
        NumberSeriesService.Taken took = null;
        if (numbered)
            NumberSeriesService.Assign(db, invoice, out took);
        taken = took;
        var draftIssueDate = invoice.IssueDate;
        var draftTaxPointDate = invoice.TaxPointDate;
        var draftDueDate = invoice.DueDate;
        if (invoice.IssueDate == null || invoice.IssueDate.Value.Year < 2000) invoice.IssueDate = DateTime.Today;
        if (invoice.TaxPointDate.Year < 2000) invoice.TaxPointDate = invoice.IssueDate.Value;
        if (invoice.DueDate.Year < 2000) invoice.DueDate = invoice.IssueDate.Value.AddDays(14);
        void BackToDraftDates()
        {
            invoice.IssueDate = draftIssueDate;
            invoice.TaxPointDate = draftTaxPointDate;
            invoice.DueDate = draftDueDate;
            if (numbered)
            {
                NumberSeriesService.GiveBack(took);
                invoice.Number = draftNumber;
            }
        }

        if (toFaktApp)
        {
            try { OutgoingInvoiceDispatcher.HandOverIssued(invoice, db); }

            catch (OutgoingInvoiceDispatcher.TakeoverFailed ex) when (!ex.Applied)
            {
                BackToDraftDates();
                taken = null;
                throw;
            }
            catch (OutgoingInvoiceDispatcher.TakeoverFailed) { throw; }
            catch (Exception ex) when (string.IsNullOrEmpty(invoice.FaktAppID))
            {
                BackToDraftDates();
                taken = null;

                if (ex is OutgoingInvoiceDispatcher.NotIssuedInFaktApp unconfirmed && !unconfirmed.Confirmed)
                {
                    App.Log.Warning($"StandaloneInvoicing: {invoice.Number} stays a draft - its issue in FaktApp is not confirmed: {unconfirmed.Message}");
                    throw new BusinessException(unconfirmed.Message);
                }
                var detail = FaktAppShortList.Detail(ex);
                App.Log.Warning($"StandaloneInvoicing: {invoice.Number} not issued - FaktApp did not take it: {detail}");
                throw new BusinessException(string.Format(App.Translations.MsgFaktAppDidNotTake, invoice.Number, detail));
            }
            catch (Exception ex)
            {

                taken = null;
                App.Log.Error($"StandaloneInvoicing: {invoice.Number} issued in FaktApp ({invoice.FaktAppID}); a step after it failed here", ex);
            }

            invoice.Status = OutgoingInvoiceStatus.ISSUED;
            try { docs = Render(db, invoice); }
            catch (Exception ex) { App.Log.Warning($"StandaloneInvoicing: {invoice.Number} issued in FaktApp; its total for the message was not rendered: {(ex.InnerException ?? ex).Message}"); }
        }
        else
        {

            try
            {
                docs = !string.IsNullOrEmpty(invoice.FaktAppID) ? Render(db, invoice) : Ensure(db, invoice, force: true);
                invoice.Status = OutgoingInvoiceStatus.ISSUED;
            }
            catch (Exception)
            {
                BackToDraftDates();
                taken = null;
                throw;
            }
        }

        if (toFaktApp)
            taken = null;
        var message = docs == null ? $"Invoice {invoice.Number} issued." : $"Invoice {invoice.Number} issued ({InvoiceDocument.Num(docs.Doc.TotalWithVat)} {docs.Doc.Currency}).";

        if (IsZero(invoice))
        {
            message += " Its total is 0: every line is discounted in full.";
            App.Log.Warning($"StandaloneInvoicing: {invoice.Number} issued at 0 (every line discounted in full).");
        }
        if (toFaktApp && !OutgoingInvoiceDispatcher.IssueInFaktApp && invoice.FaktAppID != null)
            message += " FaktApp has it as a draft: issue and send it there.";
        return message;
    }

    public static string IssueRefusal(AppDatabase db, OutgoingInvoice invoice, bool warn = true)
    {
        if (invoice == null) return "No invoice.";

        if (invoice.Status != OutgoingInvoiceStatus.DRAFT)
            return $"Invoice {invoice.Number} is {invoice.Status?.Name} - only a draft is issued.";
        if (!invoice.Items.Any())
            return "The invoice has no lines.";

        if (TenantSettings.Of(db, invoice, warn) == null)
            return $"Invoice {invoice.Number} is not issued: its company has no company settings yet (the Company tab of the Settings).";
        return null;
    }

    public static bool IsZero(OutgoingInvoice invoice) =>
        invoice != null && InvoiceAmounts.Net(invoice) == 0m;

    public static List<OutgoingInvoice> Drafts(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Scope.Of(db, ctx, db.OutgoingInvoiceSet).Where(i => i.Status == OutgoingInvoiceStatus.DRAFT).ToList();

    private static List<OutgoingInvoice> Selected(IEnumerable<OutgoingInvoice> selection) =>
        selection == null ? new List<OutgoingInvoice>() : selection.Where(i => i != null).GroupBy(i => i.Id).Select(g => g.First()).ToList();

    public static bool AllOwn(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<OutgoingInvoice> selection)
    {
        try { return Selected(selection).All(i => Scope.Belongs(db, ctx, i)); }
        catch (Exception) { return false; }
    }

    public sealed class SendJudgment
    {
        public List<OutgoingInvoice> NotDrafts = new List<OutgoingInvoice>();
        public List<OutgoingInvoice> Zero = new List<OutgoingInvoice>();
        public List<KeyValuePair<OutgoingInvoice, string>> Refused = new List<KeyValuePair<OutgoingInvoice, string>>();
        public List<OutgoingInvoice> Eligible = new List<OutgoingInvoice>();
    }

    public static SendJudgment JudgeSelection(AppDatabase db, IEnumerable<OutgoingInvoice> selected, bool question)
    {
        var judged = new SendJudgment();
        foreach (var invoice in selected)
        {
            if (invoice.Status != OutgoingInvoiceStatus.DRAFT) { judged.NotDrafts.Add(invoice); continue; }
            if (IsZero(invoice)) { judged.Zero.Add(invoice); continue; }
            var why = WhyNotIssue(db, invoice, warn: !question);
            if (why != null) { judged.Refused.Add(new KeyValuePair<OutgoingInvoice, string>(invoice, why)); continue; }
            judged.Eligible.Add(invoice);
        }
        return judged;
    }

    public static string Label(OutgoingInvoice invoice) =>
        invoice == null ? "" : !string.IsNullOrEmpty(invoice.Number) ? invoice.Number : string.Format(App.Translations.InvoiceSendNoNumber, FinanceUi.CustomerName(invoice));

    private static string Names(IEnumerable<OutgoingInvoice> invoices) => string.Join(", ", invoices.Select(Label));

    public static string SendDraftsQuestion(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<OutgoingInvoice> selection)
    {
        try
        {
            var selected = Selected(selection);
            if (selected.Count == 0)
                return App.Translations.InvoiceSendNoneSelected;
            if (!AllOwn(db, ctx, selected))
                return "";
            var judged = JudgeSelection(db, selected, question: true);
            var issued = judged.Eligible;
            var drafts = Drafts(db, ctx);
            var all = drafts.Count > 0 && drafts.All(d => selected.Any(s => s.Id == d.Id));
            var total = Currencies.Format(Currencies.SumPerCurrency(issued, i => InvoiceDocument.CurrencyOf(db, i), InvoiceAmounts.Net, null));
            return string.Format(all ? App.Translations.InvoiceSendDraftsQuestion : App.Translations.InvoiceSendSelectedQuestion, issued.Count, total.Length > 0 ? total : Currencies.Format(0m))
                + (judged.Zero.Count > 0 ? " " + string.Format(App.Translations.InvoiceSendDraftsZero, judged.Zero.Count, Names(judged.Zero)) : "")
                + (judged.Refused.Count > 0 ? " " + string.Format(App.Translations.InvoiceSendDraftsRefused, judged.Refused.Count, Names(judged.Refused.Select(r => r.Key))) : "")
                + (judged.NotDrafts.Count > 0 ? " " + string.Format(App.Translations.InvoiceSendDraftsNotDraft, judged.NotDrafts.Count, Names(judged.NotDrafts)) : "");
        }
        catch (Exception ex)
        {
            App.Log.Error("SendDraftsQuestion", ex);
            return App.Translations.InvoiceSendQuestionFailed;
        }
    }

    public static ReportResult IssueAndSendDrafts(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<OutgoingInvoice> selection)
    {
        Access.Require(ctx, db, Permission.InvoiceIssue);
        var selected = Selected(selection);
        if (selected.Count == 0)
            throw new BusinessException(App.Translations.InvoiceSendNoneSelected);
        if (!AllOwn(db, ctx, selected))
            throw new BusinessException(App.Translations.InvoiceSendForeign);
        var report = new List<ReportResult.Row>();
        void Row(OutgoingInvoice invoice, string outcome, string reason) =>
            report.Add(new ReportResult.Row(new[] { Label(invoice), FinanceUi.CustomerName(invoice), outcome, reason ?? "" }));
        var notDrafts = new List<string>();
        var sent = new List<string>();
        var byFaktApp = new List<string>();
        var waiting = new List<string>();
        var notSent = new List<string>();
        var failed = new List<string>();
        var zero = new List<string>();
        var meanwhile = new List<string>();
        var eligible = new List<OutgoingInvoice>();
        string Answer() => string.Join("; ", new[]
            {
                $"{sent.Count} invoice(s) issued, their mail goes out in a moment" + (sent.Count > 0 ? ": " + string.Join(", ", sent) : ""),
                byFaktApp.Count > 0 ? $"{byFaktApp.Count} issued, not mailed by FlowERP: {string.Join("; ", byFaktApp)}" : null,
                waiting.Count > 0 ? $"issued, their mail was waiting already (not sent twice): {string.Join(", ", waiting)}" : null,
                notSent.Count > 0 ? $"issued but not sent (send each by mail from its detail): {string.Join("; ", notSent)}" : null,
                failed.Count > 0 ? $"not issued, still drafts: {string.Join("; ", failed)}" : null,
                meanwhile.Count > 0 ? $"issued meanwhile by another run: {string.Join(", ", meanwhile)}" : null,
                notDrafts.Count > 0 ? $"skipped, no drafts: {string.Join(", ", notDrafts)}" : null,
            }.Where(p => p != null)) + "."
            + (zero.Count > 0 ? $" Left as drafts (total 0, issue them one by one if you mean to): {string.Join(", ", zero)}." : "");

        BusinessException Stopped(int k, string what) =>
            new BusinessException(Answer() + " Stopped: " + what + (k + 1 < eligible.Count ? $" Not processed: {string.Join(", ", eligible.Skip(k + 1).Select(i => i.Number ?? i.Id.ToString()))}." : ""));

        void Save(int k, string number, NumberSeriesService.Taken unsaved)
        {
            try { db.SaveChanges(); }
            catch (Exception ex)
            {
                NumberSeriesService.GiveBack(unsaved);
                App.Log.Error($"Send Invoices: the save of {number} failed - the batch stops", ex);
                throw Stopped(k, $"the save of {number} failed ({(ex.InnerException ?? ex).Message}); it stays as the database holds it.");
            }
        }

        var judged = JudgeSelection(db, selected, question: false);
        foreach (var invoice in judged.NotDrafts)
        {
            notDrafts.Add(Label(invoice));
            Row(invoice, App.Translations.InvoiceSendOutcomeNotDraft, invoice.Status?.Name);
        }
        foreach (var invoice in judged.Zero)
        {
            zero.Add(invoice.Number ?? invoice.Id.ToString());
            Row(invoice, App.Translations.InvoiceSendOutcomeZero, "");
        }
        foreach (var refused in judged.Refused)
        {
            failed.Add((refused.Key.Number ?? refused.Key.Id.ToString()) + ": " + refused.Value);
            Row(refused.Key, App.Translations.InvoiceSendOutcomeFailed, refused.Value);
        }
        eligible.AddRange(judged.Eligible);
        for (var k = 0; k < eligible.Count; k++)
        {
            var invoice = eligible[k];
            var number = invoice.Number ?? invoice.Id.ToString();
            var id = invoice.Id;
            if (!db.OutgoingInvoiceSet.Where(i => i.Id == id && i.Status == OutgoingInvoiceStatus.DRAFT).Select(i => i.Id).Any())
            {
                meanwhile.Add(number);
                Row(invoice, App.Translations.InvoiceSendOutcomeMeanwhile, "");
                continue;
            }
            NumberSeriesService.Taken taken;
            try { IssueOnly(db, invoice, out _, out taken); }
            catch (OutgoingInvoiceDispatcher.TakeoverFailed ex) when (!ex.Applied)
            {

                failed.Add(number + ": " + ex.Message);
                Row(invoice, App.Translations.InvoiceSendOutcomeFailed, ex.Message);
                App.Log.Warning($"Send Invoices: {invoice.Number}: {ex.Message}");
                continue;
            }
            catch (OutgoingInvoiceDispatcher.TakeoverFailed ex)
            {

                App.Log.Error($"Send Invoices: {invoice.Number}: the takeover of FaktApp's document failed - the batch stops", ex);
                throw Stopped(k, ex.Message);
            }
            catch (Exception ex) { failed.Add(number + ": " + ex.Message); Row(invoice, App.Translations.InvoiceSendOutcomeFailed, ex.Message); App.Log.Error($"Send Invoices: {invoice.Number}", ex); continue; }
            number = invoice.Number ?? number;
            if (!FaktAppOnly.FlowErpMails(db, invoice))
            {

                Save(k, number, taken);
                byFaktApp.Add(number + " (" + FaktAppOnly.Refusal(db, invoice) + ")");
                Row(invoice, App.Translations.InvoiceSendOutcomeByFaktApp, FaktAppOnly.Refusal(db, invoice));
                continue;
            }

            InvoiceMails.Request mail;
            try { mail = InvoiceMails.Queue(db, invoice); }
            catch (Exception ex)
            {
                var reason = (ex.InnerException ?? ex).Message;
                App.Log.Warning($"Send Invoices: {invoice.Number} issued, its mail was not queued - it is recorded as not sent: {reason}");
                Save(k, number, taken);
                notSent.Add(number + ": " + reason);
                Row(invoice, App.Translations.InvoiceSendOutcomeNotSent, reason);
                continue;
            }
            Save(k, number, taken);
            (mail.Added ? sent : waiting).Add(number);
            Row(invoice, mail.Added ? App.Translations.InvoiceSendOutcomeSent : App.Translations.InvoiceSendOutcomeWaiting, mail.Added ? "" : mail.Answer);
        }
        return new ReportResult(new[]
            {
                new ReportResult.Column(App.Translations.InvoiceSendColNumber),
                new ReportResult.Column(App.Translations.InvoiceSendColCustomer),
                new ReportResult.Column(App.Translations.InvoiceSendColOutcome),
                new ReportResult.Column(App.Translations.InvoiceSendColReason),
            }, report, Answer());
    }

    public static string PreviewHtml(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null) return "";
        try
        {
            return InvoiceDocument.ForInvoice(db, invoice).Html();
        }
        catch (Exception ex)
        {
            return "<div style=\"color:#b91c1c\">The preview could not be rendered: " + WebUtility.HtmlEncode(ex.Message) + "</div>";
        }
    }

    public static bool Has(Jetveo.Runtime.Api.Documents.IDocument document)
    {
        try { return document != null && document.HasAnyRevision(); } catch (Exception) { return false; }
    }
}

public static class InvoiceLinks
{
    public static DateTime ExpiryOf(OutgoingInvoice invoice) =>
        (invoice.IssueDate != null && invoice.IssueDate.Value.Year >= 2000 ? invoice.IssueDate.Value.Date : DateTime.Today).AddYears(2);

    public static string Token(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null) return "";
        var expiry = ExpiryOf(invoice).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return expiry + "." + Sign(db, invoice, expiry);
    }

    public static string Url(AppDatabase db, OutgoingInvoice invoice) =>
        App.Urls.Pages.Invoice_Public_Page.GeneratePublic() + $"?Invoice={invoice.Id}&Token={Uri.EscapeDataString(Token(db, invoice))}";

    public static bool CanOpen(AppDatabase db, OutgoingInvoice invoice, string token) => WhyNot(db, invoice, token) == null;

    public static string WhyNot(AppDatabase db, OutgoingInvoice invoice, string token)
    {
        if (invoice == null) return "no invoice";
        if (string.IsNullOrWhiteSpace(token)) return "no token";
        var parts = token.Trim().Split('.');
        if (parts.Length != 2) return "malformed token";
        if (!DateTime.TryParseExact(parts[0], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry)) return "malformed expiry";
        if (!FixedEquals(Sign(db, invoice, parts[0]), parts[1])) return "the token belongs to another invoice";
        if (expiry.Date < DateTime.Today) return "the link has expired";
        if (invoice.Status == OutgoingInvoiceStatus.DRAFT) return "the invoice is not issued";
        if (invoice.Status == OutgoingInvoiceStatus.CANCELLED) return "the invoice is cancelled";
        return null;
    }

    public static void Require(AppDatabase db, OutgoingInvoice invoice, string token)
    {
        var why = WhyNot(db, invoice, token);
        if (why != null)
        {
            App.Log.Warning($"[InvoiceLinks] invoice {invoice?.Number}: refused ({why})");
            throw new BusinessException("This invoice link is not valid.");
        }
    }

    public static string PageHtml(AppDatabase db, OutgoingInvoice invoice, string token)
    {
        if (!CanOpen(db, invoice, token))
            return "";
        try
        {
            return InvoiceDocument.ForInvoice(db, invoice).Html();
        }
        catch (Exception ex)
        {
            App.Log.Error("InvoiceLinks.PageHtml", ex);
            return "<div style=\"color:#b91c1c\">The invoice could not be shown.</div>";
        }
    }

    public static Documents Download(AppDatabase db, OutgoingInvoice invoice, string token)
    {
        Require(db, invoice, token);
        var docs = StandaloneInvoicing.Ensure(db, invoice);
        return new Documents { Pdf = docs.Pdf, PdfName = docs.PdfName, Isdoc = docs.Isdoc, IsdocName = docs.IsdocName };
    }

    public sealed class Documents
    {
        public byte[] Pdf, Isdoc;
        public string PdfName, IsdocName;
    }

    public static Jetveo.Runtime.Api.Commands.DocumentResult Result(AppDatabase db, OutgoingInvoice invoice, string token, string kind)
    {
        var docs = Download(db, invoice, token);
        var options = new Jetveo.Runtime.Api.Commands.DocumentResult.Options(ShowDownloadLink: true, ShowPreview: false, AutoDownload: true, AllowPublicAccess: true, DownloadAsAttachment: true);
        return string.Equals(kind, "ISDOC", StringComparison.OrdinalIgnoreCase)
            ? new Jetveo.Runtime.Api.Commands.DocumentResult(docs.IsdocName, docs.Isdoc, "", options)
            : new Jetveo.Runtime.Api.Commands.DocumentResult(docs.PdfName, docs.Pdf, "", options);
    }

    private static string Sign(AppDatabase db, OutgoingInvoice invoice, string expiry) =>
        PublicLinks.Sign("invoice", invoice.Tenant, invoice.Id, expiry);

    private static bool FixedEquals(string a, string b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        var diff = 0;
        for (var i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }
}
