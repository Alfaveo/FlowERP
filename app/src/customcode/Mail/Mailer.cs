namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

public static class Mailer
{

    public static Func<string, bool> FailMailFor;

    public static void Send(AppDatabase db, string subject, string html, string to, string cc = null,
        IEnumerable<(string fileName, byte[] content)> attachments = null,
        SalesOffer offer = null, OutgoingInvoice invoice = null, string sender = null, SalesDeliveryNote deliveryNote = null, SalesOrder order = null)
    {
        var mail = Compose(db, (ITenantOwned)offer ?? (ITenantOwned)invoice ?? deliveryNote, subject, html, to, cc, attachments, sender);
        var forced = (invoice?.Number ?? "") + " " + (to ?? "");
        Deliver(mail, forced);
        var message = mail.Message;
        var now = mail.At;
        var files = mail.Files;
        var realTo = mail.RealTo;
        var realCc = mail.RealCc;

        var sentCopy = ImapEmailService.SaveToSent(mail.Settings, message);

        try
        {
            var customer = offer?.Sale?.Customer
                ?? invoice?.SaleInvoiceBridges?.Select(b => b.Sale).FirstOrDefault(s => s != null && s.Customer != null)?.Customer;
            db.CommunicationSet.Add(new Communication
            {
                EmailSubject = subject ?? "",
                EmailFrom = mail.From,
                EmailTo = Addresses(to, realTo),
                EmailCc = Addresses(cc, realCc),
                EmailDate = now,
                EmailMessageID = message.MessageId ?? "",
                EmailBody = mail.BodyText(sentCopy),
                SalesOffer = offer,

                SalesOrder = order,
                OutgoingInvoice = invoice,
                Customer = customer,
                Contact = ContactOf(customer?.Company, to),
                CommunicationDirection = CommunicationDirection.OUTGOING
            });
            db.SaveChanges();
        }
        catch (Exception ex)
        {

            throw new InvalidOperationException($"The mail went to {Addresses(to, realTo)} at {now:yyyy-MM-dd HH:mm} (Message-ID {message.MessageId}), but the save after it failed: {(ex.InnerException ?? ex).Message}", ex);
        }
    }

    public sealed class Composed
    {
        public MimeKit.MimeMessage Message;
        public Settings Settings;
        public string Sender, ReplyTo, To, Cc, RealTo, RealCc, Html;
        public List<(string fileName, byte[] content)> Files;
        public DateTime At;

        public string From => ReplyTo != null ? $"{Sender.Trim()} (reply-to {ReplyTo})" : Sender.Trim();

        public string BodyText(string sentCopy)
        {
            var text = Mailer.BodyText(Html);
            if (Files.Count > 0)
                text = (text + "\n\nAttachments: " + string.Join(", ", Files.Select(f => f.fileName))).Trim();
            if (sentCopy != null)
                text = (text + "\n\nCopy in the Sent folder: " + sentCopy).Trim();
            return text;
        }
    }

    public static Composed Compose(AppDatabase db, ITenantOwned document, string subject, string html, string to, string cc,
        IEnumerable<(string fileName, byte[] content)> attachments, string sender = null)
    {
        var settings = TenantSettings.Of(db, document);
        sender ??= settings?.Email;

        var login = !string.IsNullOrWhiteSpace(settings?.SmtpEmail) ? settings.SmtpEmail
            : App.Features.EmailOverride.IsEnabled ? "flowerp-test@localhost" : "";
        string replyTo = null;
        if (!string.IsNullOrWhiteSpace(login) && !string.IsNullOrWhiteSpace(sender) && !string.Equals(sender.Trim(), login.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            replyTo = sender.Trim();
            sender = login.Trim();
        }
        if (string.IsNullOrWhiteSpace(sender))
            sender = login;
        if (string.IsNullOrWhiteSpace(sender))
            throw new BusinessException("The mail has no sender: the tenant's settings have no e-mail and no SMTP sender address.");

        var realTo = RealOrTest(to);
        var realCc = RealOrTest(cc);
        var files = (attachments ?? Enumerable.Empty<(string fileName, byte[] content)>())
            .Where(f => !string.IsNullOrEmpty(f.fileName) && f.content != null && f.content.Length > 0)
            .ToList();

        var now = DateTime.Now;
        var message = new MimeKit.MimeMessage();
        message.From.Add(MimeKit.MailboxAddress.Parse(sender.Trim()));
        if (!string.IsNullOrWhiteSpace(realTo)) message.To.Add(MimeKit.MailboxAddress.Parse(realTo.Trim()));
        if (!string.IsNullOrWhiteSpace(realCc)) message.Cc.Add(MimeKit.MailboxAddress.Parse(realCc.Trim()));
        if (replyTo != null) message.ReplyTo.Add(MimeKit.MailboxAddress.Parse(replyTo));
        message.Subject = subject ?? "";
        message.Date = new DateTimeOffset(now);
        message.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId(DomainOf(sender));
        var body = new MimeKit.BodyBuilder { HtmlBody = html };
        foreach (var file in files)
            body.Attachments.Add(file.fileName, file.content, MimeKit.ContentType.Parse("application/octet-stream"));
        message.Body = body.ToMessageBody();
        return new Composed { Message = message, Settings = settings, Sender = sender, ReplyTo = replyTo, To = to, Cc = cc, RealTo = realTo, RealCc = realCc, Html = html ?? "", Files = files, At = now };
    }

    public static void Deliver(Composed mail, string forced)
    {
        App.Log.Debug($"Sending email - recipient: '{mail.To}', sender: '{mail.Sender}', reply-to: '{mail.ReplyTo}', cc: '{mail.Cc}', message-id: '{mail.Message.MessageId}'");
        if (FailMailFor != null && FailMailFor(forced)) throw new Exception("Could not send email (a failure the test instance forces)");
        Transmit(mail.Message, mail.Settings);
    }

    public static string FailureReason(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            if (e is MailKit.Net.Smtp.SmtpCommandException smtp)
                return $"the SMTP server answered {(int)smtp.StatusCode}: {smtp.Message}";
        return (ex.InnerException ?? ex).Message;
    }

    private static string RealOrTest(string address)
    {
        if (string.IsNullOrEmpty(address))
            return null;
        if (!App.Features.EmailOverride.IsEnabled)
            return address;
        if (string.IsNullOrEmpty(App.Features.EmailOverride.Config.EmailOverride))
            throw new BusinessException("Email redirection is enabled without an override address.");
        return App.Features.EmailOverride.Config.EmailOverride;
    }

    [ThreadStatic] public static bool Handed;

    [ThreadStatic] private static Guid? mailedOffer;

    public static IDisposable Mailed(SalesOffer offer)
    {
        var previous = mailedOffer;
        mailedOffer = offer?.Id;
        return new MailedScope(() => mailedOffer = previous);
    }

    private sealed class MailedScope : IDisposable
    {
        private readonly Action end;
        public MailedScope(Action end) { this.end = end; }
        public void Dispose() => end();
    }

    private static void Transmit(MimeKit.MimeMessage message, Settings settings)
    {
        string server;
        int port;
        string user = null;
        string password = null;
        if (App.Features.EmailOverride.IsEnabled && !string.IsNullOrWhiteSpace(App.Features.EmailOverride.Config.SMTPServer))
        {
            server = App.Features.EmailOverride.Config.SMTPServer.Trim();
            port = App.Features.EmailOverride.Config.SMTPPort > 0 ? App.Features.EmailOverride.Config.SMTPPort : 2881;
        }
        else
        {
            server = (settings?.SmtpServer ?? "").Trim();
            port = settings != null && settings.SmtpPort > 0 ? (int)settings.SmtpPort : 587;
            user = !string.IsNullOrWhiteSpace(settings?.SmtpLogin) ? settings.SmtpLogin.Trim() : (settings?.SmtpEmail ?? "").Trim();
            password = settings?.SmtpPassword ?? "";
        }
        if (string.IsNullOrWhiteSpace(server))
            throw new BusinessException("SMTP server is not configured in Settings > Mail.");
        if (!Outbound.HostAllowed(server))
            throw new InvalidOperationException($"a test instance sends mail only to localhost, not {server}");
        try
        {
            using var client = new MailKit.Net.Smtp.SmtpClient();
            client.Connect(server, port, MailKit.Security.SecureSocketOptions.Auto);
            if (!string.IsNullOrEmpty(user) && !string.IsNullOrEmpty(password))
                client.Authenticate(new System.Net.NetworkCredential(user, password));
            Handed = true;
            client.Send(message);

            try { client.Disconnect(true); }
            catch (Exception ex) { App.Log.Warning($"Mailer: the mail {message.MessageId} went out; the SMTP disconnect failed: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            throw new Exception($"Could not send email [{server}:{port}, {user}]", ex);
        }
    }

    private static string DomainOf(string address)
    {
        var at = (address ?? "").LastIndexOf('@');
        var domain = at >= 0 ? address.Substring(at + 1).Trim().Trim('>') : "";
        return domain.Length > 0 ? domain : "flowerp.local";
    }

    public static string Addresses(string meant, string actual)
    {
        if (string.IsNullOrWhiteSpace(meant)) return "";
        meant = meant.Trim();
        return string.IsNullOrWhiteSpace(actual) || string.Equals(meant, actual.Trim(), StringComparison.OrdinalIgnoreCase)
            ? meant
            : $"{meant} (redirected to {actual.Trim()})";
    }

    public static Contact ContactOf(Company company, string recipient)
    {
        if (company == null || string.IsNullOrWhiteSpace(recipient)) return null;
        var matches = (company.Contacts ?? new List<Contact>())
            .Where(c => !string.IsNullOrWhiteSpace(c.Email) && string.Equals(c.Email.Trim(), recipient.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        return matches.FirstOrDefault(c => c.Status == ContactPersonStatus.ACTIVE) ?? matches.FirstOrDefault();
    }

    private static string BodyText(string html)
    {
        var s = Regex.Replace(html ?? "", "<(style|script|head)[^>]*>.*?</\\1\\s*>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        s = Regex.Replace(s, "</\\s*(tr|table)\\s*>", "\n", RegexOptions.IgnoreCase);
        s = InvoiceDocument.HtmlToText(s);
        var lines = s.Split('\n').Select(l => Regex.Replace(l, "[ \\t]+", " ").Trim());
        return Regex.Replace(string.Join("\n", lines), "\n{3,}", "\n\n").Trim();
    }

    public static List<string> Recipients(Company company, BusinessDocumentType type)
    {
        if (company == null)
            return new List<string>();
        var result = (company.Contacts ?? new List<Contact>())
            .Where(c => c.Status == ContactPersonStatus.ACTIVE && c.ReceivesCommunicationFor.Any(t => t == type) && !string.IsNullOrWhiteSpace(c.Email))
            .Select(c => c.Email.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (result.Count == 0 && !string.IsNullOrWhiteSpace(company.Email))
            result.Add(company.Email.Trim());
        return result;
    }

    public static void SendOffer(AppDatabase db, SalesOffer offer)
    {
        if (offer != null && mailedOffer == offer.Id)
            return;
        var doc = InvoiceDocument.ForOffer(db, offer);
        var mail = OfferHtml.Mail(db, offer, doc);
        var pdf = OfferHtml.Pdf(doc);
        var recipients = OfferRecipients(offer);
        if (recipients.Count == 0)
            throw new BusinessException($"Offer {offer.Number}: the customer has no e-mail address - give the approving contact (receives Offer) or the company an e-mail.");
        Send(db, mail.Subject, mail.Html, recipients[0], recipients.ElementAtOrDefault(1),
            new[] { (OfferHtml.PdfName(doc), pdf) }, offer: offer);
    }

    public static bool HasOfferRecipient(SalesOffer offer) => offer != null && OfferRecipients(offer).Count > 0;

    private static List<string> OfferRecipients(SalesOffer offer) =>
        Recipients(offer.Sale?.Customer?.Company, BusinessDocumentType.OFFER).Take(2).ToList();

    public static List<string> InvoiceRecipients(OutgoingInvoice invoice) =>
        Recipients(invoice?.SaleInvoiceBridges.Select(b => b.Sale).FirstOrDefault(s => s != null)?.Customer?.Company, BusinessDocumentType.INVOICE).Take(2).ToList();

    public sealed class InvoiceMailText
    {
        public string Subject, Html;
        public (string fileName, byte[] content)[] Attachments;
    }

    public static InvoiceMailText InvoiceMail(AppDatabase db, OutgoingInvoice invoice, StandaloneInvoicing.Documents docs = null)
    {
        docs ??= StandaloneInvoicing.Ensure(db, invoice);
        var d = docs.Doc;
        var sale = invoice.SaleInvoiceBridges.Select(b => b.Sale).FirstOrDefault(s => s != null);

        var link = InvoiceLinks.Url(db, invoice);
        var template = InvoiceDocument.Template(db, invoice.Tenant ?? sale?.Tenant, InvoiceDocument.KindInvoiceEmail, d.Language);

        string Default(string key) => template != null && !d.FromTemplate ? InvoiceDocument.DefaultLabels[key] : d.L(key);

        var templateLanguage = (template?.Language ?? "").Trim().ToLowerInvariant();
        string DefaultLanguage(string key) => template != null && !d.FromTemplate ? "en" : d.LabelLanguage(key);
        var subject = !string.IsNullOrWhiteSpace(template?.EmailSubject) ? d.Fill(template.EmailSubject, link, templateLanguage) : d.Fill(Default("email_subject"), link, DefaultLanguage("email_subject"));
        var text = !string.IsNullOrWhiteSpace(template?.EmailBody) ? d.Fill(InvoiceDocument.StripMarkdown(template.EmailBody), link, templateLanguage) : d.Fill(Default("email_body"), link, DefaultLanguage("email_body"));
        if (!text.Contains(link)) text += "\n\n" + link;
        var html = AppTemplates.Documents.InvoiceMail.Render(new InvoiceMailModel(text.Replace("\r", "").Split(new[] { "\n\n" }, StringSplitOptions.None), link));

        return new InvoiceMailText { Subject = subject, Html = html, Attachments = new[] { (docs.PdfName, docs.Pdf), (docs.IsdocName, docs.Isdoc) } };
    }

    public static void SendOrderConfirmedWithInvoice(AppDatabase db, Settings settings, SalesOrder order, OutgoingInvoice invoice)
    {
        var orderId = order.Id;
        var invoiceId = invoice.Id;
        if (db.CommunicationSet.Any(c => c.SalesOrder != null && c.SalesOrder.Id == orderId && c.OutgoingInvoice != null && c.OutgoingInvoice.Id == invoiceId
            && c.CommunicationDirection == CommunicationDirection.OUTGOING))
        {
            App.Log.Info($"Mailer: the confirmation of order {order.Number} went already - not sent again.");
            return;
        }
        try
        {
            var html = OrderDocuments.Confirmed(db, order);
            Send(db, OrderDocuments.ConfirmedSubject(db, order), html, invoice.SaleInvoiceBridges.FirstOrDefault().Sale.Customer.Company.Email,
                invoice: invoice, sender: settings?.Email, order: order);
        }
        catch (Exception ex)
        {
            App.Log.Error($"Could not send email for order {order.Number}: {(ex.InnerException ?? ex).Message}");
        }
    }

    public static void SendOrderDispatched(AppDatabase db, SalesDeliveryNote deliveryNote)
    {
        var settings = TenantSettings.Of(db, deliveryNote);
        var note = db.SalesDeliveryNoteSet.First(dn => dn.Id == deliveryNote.Id);
        var noteRevision = note.Document?.GetLatestRevision();
        var order = note.StockIssue?.Order;
        var email = note.Sale?.Customer?.Company?.Email;
        if (noteRevision == null || order == null || string.IsNullOrWhiteSpace(email))
            return;

        try
        {
            var html = OrderDocuments.Dispatched(db, order);
            var itemFiles = (note.Items ?? Enumerable.Empty<SalesDeliveryNoteItem>())
                .SelectMany(i => i.Item?.Attachments ?? Enumerable.Empty<Attachment>())
                .Select(a => a.Document?.GetLatestRevision())
                .Where(r => r != null)
                .Select(r => (r.FileName, r.Content));
            Send(db, OrderDocuments.DispatchedSubject(db, order), html, email,
                attachments: new[] { (noteRevision.FileName, noteRevision.Content) }.Concat(itemFiles), sender: settings?.Email, deliveryNote: note);
        }
        catch (Exception ex)
        {
            App.Log.Error($"Could not send the dispatch mail of delivery note {note.Number} for order {order.Number}: {ex.Message}");
        }
    }

    public static bool FaktAppSendsInvoices(AppDatabase db, ITenantOwned record) =>
        FaktAppOn(db, PartnerTargets.TenantOf(db, record));

    public static bool FaktAppSendsInvoices(AppDatabase db, string tenantCode) =>
        FaktAppOn(db, TenantContext.ByCode(db, tenantCode));

    private static bool FaktAppOn(AppDatabase db, Tenant tenant) =>
        FaktAppOnly.SwitchedOn(db, tenant)
        || PartnerTargets.For(db, tenant, IntegrationPartner.FAKTAPP).Enabled;

    public static bool QueuesAutoSend(AppDatabase db, SalesOffer offer) =>
        offer != null && offer.Status == SalesOfferStatus.NEW && !offer.IsMined && !string.IsNullOrWhiteSpace(offer.CrmId)
        && InvoicingSettingsQuery.GetDefaultSettings(db, offer.Tenant ?? offer.Sale?.Tenant)?.AutoSendPartnerOffers == true;

    public static string AutoSend(AppDatabase db, Guid offerId)
    {
        var offer = db.SalesOfferSet.FirstOrDefault(o => o.Id == offerId);
        if (offer == null)
            return $"offer {offerId} no longer exists.";
        if (offer.Status != SalesOfferStatus.NEW)
            return $"{offer.Number} is {offer.Status?.Name} - nothing to send.";

        var missing = Missing(offer) ?? NotPriced(offer) ?? AmbiguousRate(db, offer);
        if (missing != null)
        {
            App.Log.Warning($"AutoSendOffer: {offer.Number} stays NEW - {missing}. A person sends it (activity Send the offer).");

            ActivityEngine.NoteOfferNotSent(db, offer, missing);
            return $"{offer.Number} stays NEW: {missing}.";
        }

        try
        {
            offer.Status = SalesOfferStatus.SENT;
        }
        catch (Exception ex)
        {

            var reason = (ex.InnerException ?? ex).Message;
            App.Log.Error($"AutoSendOffer: {offer.Number} not sent - it stays NEW for a person: {reason}", ex);
            throw new BusinessException($"Offer {offer.Number} was not sent automatically: {reason}");
        }
        if (offer.Sale != null)
            offer.Sale.DateModified = DateTime.Now;
        return $"{offer.Number} sent to {string.Join(", ", OfferRecipients(offer))}.";
    }

    public static string Resend(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOffer offer)
    {
        Access.Require(ctx, db, Permission.OfferSend);
        if (offer == null)
            throw new BusinessException("No offer.");
        if (offer.Status != SalesOfferStatus.SENT)
            throw new BusinessException($"Offer {offer.Number} is {offer.Status?.Name} - only a sent offer is sent again.");
        if (ValidityPassed(offer))
            throw new BusinessException($"Offer {offer.Number} was valid until {offer.ValidUntil.ToShortDateString()} - it expires, renew it (New) with a new date and send it.");

        SendOffer(db, offer);
        Touch(offer);
        var message = $"Offer {offer.Number} sent again to {string.Join(", ", OfferRecipients(offer))}.";
        App.Log.Info("Mailer: " + message);
        return message;
    }

    public static string SendFromPartner(AppDatabase db, SalesOffer offer, DateTime? validUntil)
    {
        if (offer == null)
            throw new BusinessException("No offer.");
        var status = offer.Status;
        if (status == SalesOfferStatus.CONFIRMED || status == SalesOfferStatus.DECLINED || status == SalesOfferStatus.CANCELLED)
            throw new BusinessException($"Offer {offer.Number} is {status?.Code} - a decided offer is not sent again; create a new offer.");
        if (validUntil.HasValue && validUntil.Value.Year >= 2000)
            offer.ValidUntil = validUntil.Value.Date;
        if (!offer.Items.Any())
            throw new BusinessException($"Offer {offer.Number} has no lines - nothing to send.");
        if (ValidityPassed(offer))
            throw new BusinessException($"Offer {offer.Number} was valid until {offer.ValidUntil:yyyy-MM-dd} - send a new validUntil (today or later).");
        if (!HasOfferRecipient(offer))
            throw new BusinessException($"Offer {offer.Number}: the customer has no e-mail address for offers (an approver contact or the company's e-mail).");

        var notPriced = NotPriced(offer);
        if (notPriced != null)
            throw new BusinessException($"Offer {offer.Number} is not sent: {notPriced}. Price it in FlowERP first, then send it.");

        var again = status == SalesOfferStatus.SENT;
        if (status == SalesOfferStatus.EXPIRED)
            offer.Status = SalesOfferStatus.NEW;
        if (again)
            SendOffer(db, offer);
        else
            offer.Status = SalesOfferStatus.SENT;
        Touch(offer);
        var message = $"Offer {offer.Number} {(again ? "sent again" : status == SalesOfferStatus.EXPIRED ? "renewed and sent" : "sent")} to {string.Join(", ", OfferRecipients(offer))} (valid until {offer.ValidUntil:yyyy-MM-dd}).";
        App.Log.Info("Mailer: " + message);
        return message;
    }

    private static void Touch(SalesOffer offer)
    {
        offer.DateModified = DateTime.Now;
        if (offer.Sale != null)
            offer.Sale.DateModified = DateTime.Now;
    }

    private static string Missing(SalesOffer offer) =>
        !offer.Items.Any() ? "the offer has no lines"
        : ValidityPassed(offer) ? $"it was valid until {offer.ValidUntil.ToShortDateString()}"
        : !HasOfferRecipient(offer) ? "the customer has no e-mail address for offers (an approver contact or the company's e-mail)"
        : null;

    private static string NotPriced(SalesOffer offer)
    {
        var unpriced = (offer?.Items ?? new List<SalesOfferItem>())
            .Where(line => line.UnitPrice == 0m && line.DiscountPercent < 100m)
            .Select(line => $"'{line.Name}'")
            .ToList();
        if (unpriced.Count == 0)
            return null;
        var rateNote = MakejRates.IsFromMakej(offer.Sale?.DeliveryApp, offer.CrmId) ? " (the customer's price lists have no hourly rate, or more than one)" : "";
        return unpriced.Count == 1
            ? $"line {unpriced[0]} has no price{rateNote}"
            : $"lines {string.Join(", ", unpriced)} have no price{rateNote}";
    }

    private static string AmbiguousRate(AppDatabase db, SalesOffer offer)
    {
        if (!MakejRates.IsFromMakej(offer.Sale?.DeliveryApp, offer.CrmId) || !offer.Items.Any(i => MakejRates.IsRateService(i.Service)))
            return null;
        var rates = MakejRates.For(db, offer.Sale?.Customer, currency: offer.Currency).Select(r => r.Service).GroupBy(s => s.Id).Select(g => g.First()).ToList();
        return rates.Count <= 1
            ? null
            : $"the customer has {rates.Count} hourly rates ({string.Join(", ", rates.Select(s => s.Name))}) - check the rate of the line";
    }

    private static bool ValidityPassed(SalesOffer offer) =>
        offer.ValidUntil.Year >= 2000 && offer.ValidUntil.Date < DateTime.Today;
}
