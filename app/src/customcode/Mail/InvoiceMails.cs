namespace FlowERP;

using System;
using System.Linq;

public static class InvoiceMails
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    public sealed class Request
    {
        public Communication Record;
        public bool Added;
        public string Answer;
    }

    public static Request Queue(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null)
            throw new BusinessException("No invoice.");
        if (invoice.Status == OutgoingInvoiceStatus.DRAFT || invoice.Status == OutgoingInvoiceStatus.CANCELLED)
            throw new BusinessException(App.Translations.MsgInvoiceMailOnlyIssued);
        if (!FaktAppOnly.FlowErpMails(db, invoice))
            throw new BusinessException(FaktAppOnly.Refusal(db, invoice));
        var recipients = Mailer.InvoiceRecipients(invoice);
        if (recipients.Count == 0)
            throw new BusinessException(string.Format(App.Translations.MsgInvoiceMailNoAddress, invoice.Number));

        var recent = DateTime.Now - StaleAfter;
        var waiting = db.CommunicationSet.FirstOrDefault(c => c.OutgoingInvoice == invoice && c.State == CommunicationState.TO_SEND && c.DateCreated > recent);
        if (waiting != null)
            return new Request { Record = waiting, Added = false, Answer = string.Format(App.Translations.MsgInvoiceMailWaiting, waiting.EmailTo) };

        var customer = invoice.SaleInvoiceBridges.Select(b => b.Sale).FirstOrDefault(s => s != null && s.Customer != null)?.Customer;
        var to = recipients[0];
        var made = db.CommunicationSet.Add(new Communication
        {
            State = CommunicationState.TO_SEND,
            Key = "",
            LastError = "",
            EmailSubject = invoice.Number ?? "",
            EmailFrom = "",
            EmailTo = to,
            EmailCc = recipients.ElementAtOrDefault(1) ?? "",
            EmailDate = DateTime.Now,
            EmailMessageID = "",
            EmailBody = "",
            OutgoingInvoice = invoice,
            Customer = customer,
            Contact = Mailer.ContactOf(customer?.Company, to),
            CommunicationDirection = CommunicationDirection.OUTGOING,
        });
        return new Request { Record = made, Added = true, Answer = string.Format(App.Translations.MsgInvoiceMailQueued, string.Join(", ", recipients)) };
    }

    public static void Send(AppDatabase db, Communication created)
    {
        var record = created == null ? null : db.CommunicationSet.FirstOrDefault(c => c.Id == created.Id);
        if (record == null || record.State != CommunicationState.TO_SEND || record.OutgoingInvoice == null)
            return;
        var invoice = record.OutgoingInvoice;
        try
        {
            if (invoice.Status == OutgoingInvoiceStatus.DRAFT || invoice.Status == OutgoingInvoiceStatus.CANCELLED)
                throw new BusinessException($"the invoice is {invoice.Status?.Code}");
            if (!FaktAppOnly.FlowErpMails(db, invoice))
                throw new BusinessException(FaktAppOnly.Refusal(db, invoice));
            var text = Mailer.InvoiceMail(db, invoice);
            var mail = Mailer.Compose(db, invoice, text.Subject, text.Html, record.EmailTo, string.IsNullOrWhiteSpace(record.EmailCc) ? null : record.EmailCc, text.Attachments);
            Mailer.Deliver(mail, (invoice.Number ?? "") + " " + record.EmailTo);
            var sentCopy = ImapEmailService.SaveToSent(mail.Settings, mail.Message);
            record.EmailMessageID = mail.Message.MessageId ?? "";
            record.EmailSubject = mail.Message.Subject ?? "";
            record.EmailFrom = mail.From;
            record.EmailTo = Mailer.Addresses(mail.To, mail.RealTo);
            record.EmailCc = Mailer.Addresses(mail.Cc, mail.RealCc);
            record.EmailDate = mail.At;
            record.EmailBody = mail.BodyText(sentCopy);
            record.State = CommunicationState.SENT;
            App.Log.Info($"InvoiceMails: {invoice.Number} sent to {record.EmailTo} (Message-ID {record.EmailMessageID}).");
        }
        catch (Exception ex)
        {
            record.State = CommunicationState.FAILED;
            record.LastError = string.Format(App.Translations.MsgInvoiceMailNotSent, Mailer.FailureReason(ex));
            App.Log.Warning($"InvoiceMails: {invoice.Number} to {record.EmailTo} not sent, a task asks a person to send it again: {Mailer.FailureReason(ex)}");
        }
        db.SaveChanges();
        try
        {
            ActivityEngine.NoteMail(db, invoice, record, open: true);
            db.SaveChanges();
        }
        catch (Exception ex)
        {
            App.Log.Error($"InvoiceMails: {invoice.Number} is {record.State?.Code}, but its \"Invoice sent?\" could not be written: {(ex.InnerException ?? ex).Message}");
        }
    }

    public static string MailState(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null)
            return null;
        var last = db.CommunicationSet.Where(c => c.OutgoingInvoice == invoice && c.SalesOrder == null && c.CommunicationDirection == CommunicationDirection.OUTGOING)
            .OrderByDescending(c => c.DateCreated).FirstOrDefault();
        return last == null ? null : Describe(last);
    }

    public static bool Waiting(AppDatabase db, OutgoingInvoice invoice) =>
        invoice != null && db.CommunicationSet.Where(c => c.OutgoingInvoice == invoice && c.SalesOrder == null)
            .OrderByDescending(c => c.DateCreated).Select(c => c.State.Code).FirstOrDefault() == CommunicationState.TO_SEND.Code;

    public static string Describe(Communication mail) =>
        mail.State == CommunicationState.TO_SEND ? string.Format(App.Translations.MsgInvoiceMailSending, mail.EmailTo)
        : mail.State == CommunicationState.FAILED ? string.Format(App.Translations.MsgInvoiceMailFailed, mail.LastError)
        : string.Format(App.Translations.MsgInvoiceMailSent, mail.EmailTo, mail.EmailDate.ToString("yyyy-MM-dd HH:mm"));
}
