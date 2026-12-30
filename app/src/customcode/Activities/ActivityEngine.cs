namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

public static class ActivityEngine
{

    public const string OfferNew = "OFFER_NEW";
    public const string OfferSent = "OFFER_SENT";
    public const string OfferExpired = "OFFER_EXPIRED";
    public const string OrderConfirmedOnCompletion = "ORDER_CONFIRMED_ON_COMPLETION";
    public const string OrderProcessed = "ORDER_PROCESSED";
    public const string InvoiceIssued = "INVOICE_ISSUED";
    public const string InvoiceOverdue = "INVOICE_OVERDUE";
    public const string SubscriptionEnding = "SUBSCRIPTION_ENDING";
    public const string CostClassify = "COST_CLASSIFY";
    public const string CashLow = "CASH_LOW";
    public const string BudgetOver = "BUDGET_OVER";
    public const string FinanceMonthly = "FINANCE_MONTHLY";
    public const string OrderNotInvoiced = "ORDER_NOT_INVOICED";
    public const string FaktAppCheck = "FAKTAPP_CHECK";
    public const string PayConfirm = "PURCHASE_PAY_CONFIRM";
    public const string InvoicingWaits = "INVOICING_WAITS";

    public const int SubscriptionRenewalWindowDays = 30;

    private static readonly DateTime NoDate = new DateTime(2000, 1, 1);

    public sealed class Links
    {
        public Sale Sale { get; set; }
        public Company Company { get; set; }
        public SalesOrder Order { get; set; }
        public SalesOffer Offer { get; set; }
        public OutgoingInvoice Invoice { get; set; }
        public IncomingInvoice IncomingInvoice { get; set; }
        public SalesSubscription Subscription { get; set; }

        public Purchase Purchase { get; set; }

        public FinancePlan FinancePlan { get; set; }

        public static Links Of(Sale sale) => new Links { Sale = sale, Company = CompanyOf(sale) };

        public static Links Of(Purchase purchase) => new Links { Purchase = purchase, Company = purchase?.Supplier?.Company };

        public static Links Of(FinancePlan plan) => new Links { FinancePlan = plan };

        public bool HasDocument => Order != null || Offer != null || Invoice != null || IncomingInvoice != null || Subscription != null;

        public static Links Of(SalesOffer offer)
        {
            var sale = offer?.Sale;
            return new Links { Offer = offer, Sale = sale, Company = CompanyOf(sale) };
        }

        public static Links Of(SalesOrder order)
        {
            var sale = order?.Sale;
            var draft = order?.OutgoingInvoice;
            return new Links { Order = order, Sale = sale, Company = CompanyOf(sale), Invoice = draft != null && draft.Status == OutgoingInvoiceStatus.DRAFT ? draft : null };
        }

        public static Links Of(OutgoingInvoice invoice)
        {
            var order = invoice?.SaleOrders?.FirstOrDefault();
            var sale = invoice?.SaleInvoiceBridges?.Select(b => b.Sale).FirstOrDefault(s => s != null) ?? order?.Sale;
            return new Links { Invoice = invoice, Order = order, Sale = sale, Company = CompanyOf(sale) };
        }

        public static Links Of(SalesSubscription subscription)
        {
            var sale = subscription?.Sale;
            return new Links { Subscription = subscription, Sale = sale, Company = subscription?.Customer?.Company ?? CompanyOf(sale) };
        }

        public static Links Of(AppDatabase db, IncomingInvoice invoice)
        {
            var sale = invoice != null && PurchaseCases.IsOwnCase(db, invoice, invoice.Sale) ? invoice.Sale : null;
            return new Links { IncomingInvoice = invoice, Sale = sale, Company = PurchaseCases.SupplierOf(invoice) };
        }

        public static Links Of(Activity activity) => new Links
        {
            Sale = activity.Sale,
            Company = activity.Company,
            Order = activity.SalesOrder,
            Offer = activity.SalesOffer,
            Invoice = activity.OutgoingInvoice,
            IncomingInvoice = activity.IncomingInvoice,
            Subscription = activity.SalesSubscription,
            Purchase = activity.Purchase,
            FinancePlan = activity.FinancePlan,
        };

        private static Company CompanyOf(Sale sale) => sale?.Customer?.Company;
    }

    public static void OnOfferCreated(AppDatabase db, SalesOffer offer)
    {
        if (offer == null || offer.Status != SalesOfferStatus.NEW)
            return;
        Create(db, OfferNew, Links.Of(offer), DueFromValidity(offer, 2));
    }

    private static string CustomerComment(SalesOffer offer)
    {
        var comment = OfferResponse.CommentOf(offer);
        return comment == null ? "" : " Comment: " + comment;
    }

    private static readonly string[] OfferWaiting = { OfferNew, OfferSent, OfferExpired };

    public static void OnOfferStateChanged(AppDatabase db, SalesOffer offer)
    {
        if (offer == null)
            return;
        var links = Links.Of(offer);
        var status = offer.Status;

        if (status == SalesOfferStatus.NEW)
        {

            CloseOpen(db, OfferExpired, links, ActivityOutcome.DONE, "The offer was renewed.");
            Create(db, OfferNew, links, DueFromValidity(offer, 2));
        }
        else if (status == SalesOfferStatus.SENT)
        {
            CloseOpen(db, OfferNew, links, ActivityOutcome.DONE, "The offer was sent.");
            Create(db, OfferSent, links, DueFromValidity(offer, 14));
        }
        else if (status == SalesOfferStatus.CONFIRMED)
            CloseOpen(db, OfferWaiting, links, ActivityOutcome.CONFIRMED, "The customer confirmed the offer." + CustomerComment(offer));
        else if (status == SalesOfferStatus.DECLINED)
            CloseOpen(db, OfferWaiting, links, ActivityOutcome.DECLINED, "The customer declined the offer." + CustomerComment(offer));

        else if (status == SalesOfferStatus.EXPIRED)
            CloseOpen(db, new[] { OfferNew, OfferSent }, links, ActivityOutcome.EXPIRED, "The offer expired on " + offer.ValidUntil.ToShortDateString() + ".");
        else if (status == SalesOfferStatus.CANCELLED)
            CloseOpen(db, OfferWaiting, links, ActivityOutcome.CANCELLED, "The offer was cancelled.");
    }

    public static void OnSalesOrderStatusChanged(AppDatabase db, SalesOrder order)
    {
        if (order == null)
            return;
        var links = Links.Of(order);
        var status = order.Status;

        if (status == SalesOrderStatus.CONFIRMED)
        {
            if (order.InvoiceOnCompletion)
                Create(db, OrderConfirmedOnCompletion, links, DueFromRequiredDate(order, 30));
        }
        else if (status == SalesOrderStatus.PROCESSED)
        {
            CloseOpen(db, OrderConfirmedOnCompletion, links, ActivityOutcome.DONE, "The order was processed.");

            if (links.Invoice == null && !AutoIssue.WillIssue(db, order))
                Create(db, OrderProcessed, links, DateTime.Today.AddDays(TemplateDueInDays(db, OrderProcessed, 3)));
        }
        else if (status == SalesOrderStatus.CANCELLED || status == SalesOrderStatus.DECLINED)
        {
            CloseOpen(db, new[] { OrderConfirmedOnCompletion, OrderProcessed }, links, ActivityOutcome.CANCELLED, "The order was " + (status == SalesOrderStatus.CANCELLED ? "cancelled." : "declined."));
        }

        if (status != SalesOrderStatus.CONFIRMED)
            ActivitySummaries.SyncIfOpen(db, order.Tenant, OrderNotInvoiced);
    }

    public static void OnInvoiceCreated(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null || invoice.Status != OutgoingInvoiceStatus.DRAFT)
            return;

        var id = invoice.Id;
        if (!db.OutgoingInvoiceSet.Where(i => i.Id == id && i.Status == OutgoingInvoiceStatus.DRAFT).Select(i => i.Id).Any())
            return;

        if (ActivitySummaries.Sync(db, invoice.Tenant, OrderProcessed) != null)
            return;
        Create(db, OrderProcessed, Links.Of(invoice), DateTime.Today.AddDays(TemplateDueInDays(db, OrderProcessed, 3)));
    }

    public static void OnInvoiceChanged(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null)
            return;
        var links = Links.Of(invoice);
        var status = invoice.Status;

        if (status == OutgoingInvoiceStatus.ISSUED)
        {
            CloseOpen(db, OrderProcessed, links, ActivityOutcome.DONE, "The invoice was issued.");

            if (string.IsNullOrEmpty(invoice.FaktAppID) && !InvoiceMails.Waiting(db, invoice))
                Create(db, InvoiceIssued, links, DateTime.Today.AddDays(TemplateDueInDays(db, InvoiceIssued, 1)), out _, SentDescription(db, invoice));
        }
        else if (status == OutgoingInvoiceStatus.PAID)
            CloseOpen(db, InvoiceWaiting, links, ActivityOutcome.DONE, InvoicePaid);
        else if (status == OutgoingInvoiceStatus.CANCELLED)
            CloseOpen(db, InvoiceWaiting, links, ActivityOutcome.CANCELLED, "The invoice was cancelled.");

        else if (status == OutgoingInvoiceStatus.OVERDUE && ActivitySummaries.Overdue(db, invoice.Tenant).Any(i => i.Id == invoice.Id))
            Create(db, InvoiceOverdue, links, DateTime.Today);

        if (status == OutgoingInvoiceStatus.DRAFT)
            return;
        ActivitySummaries.Sync(db, invoice.Tenant, OrderProcessed);
        ActivitySummaries.SyncIfOpen(db, invoice.Tenant, OrderNotInvoiced);
    }

    private static readonly string[] InvoiceWaiting = { OrderProcessed, InvoiceIssued, InvoiceOverdue };

    private static string SentDescription(AppDatabase db, OutgoingInvoice invoice, Communication mail = null)
    {
        if (OutgoingInvoiceDispatcher.TargetFor(db, invoice).Enabled)
            return string.IsNullOrEmpty(invoice.FaktAppID)
                ? "FaktApp sends the invoice to the customer; its FaktApp document is noted here once it is handed over."
                : FaktAppNote(invoice);

        if (FaktAppOnly.SwitchedOn(db, invoice))
            return "Not sent: " + FaktAppOnly.Refusal(db, invoice);
        var said = (mail != null ? InvoiceMails.Describe(mail) : InvoiceMails.MailState(db, invoice))
            ?? "Not sent: FlowERP has no mail of this invoice to the customer (it was issued without sending). Send it by mail from its detail, or close this task when it went another way.";
        try { return said + " The customer's page of the invoice: " + InvoiceLinks.Url(db, invoice); }
        catch (Exception ex) { App.Log.Debug("ActivityEngine: no public link of " + invoice.Number + " - " + ex.Message); return said; }
    }

    public static void NoteMail(AppDatabase db, OutgoingInvoice invoice, Communication mail, bool open)
    {
        if (invoice == null)
            return;
        var text = SentDescription(db, invoice, mail);

        if (!open)
            return;
        var template = ActivityTemplates.Ensure(db, InvoiceIssued);
        if (template == null)
        {
            App.Log.Warning($"ActivityEngine: no \"Invoice sent?\" (template {InvoiceIssued} archived): {text}");
            return;
        }
        var made = Create(db, template, Links.Of(invoice), DateTime.Today, out var isNew, text, systemOnly: true);
        if (made != null && !isNew)
            made.Description = text;
    }

    private static string FaktAppNote(OutgoingInvoice invoice) =>
        $"FaktApp document {invoice.FaktAppID} (number {invoice.Number}): FaktApp sends it to the customer and reports the payment.";

    public static void NoteFaktApp(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null || string.IsNullOrEmpty(invoice.FaktAppID))
            return;
        foreach (var open in OpenOf(db, new[] { InvoiceIssued }, Links.Of(invoice)))
            if (!(open.Description ?? "").Contains(invoice.FaktAppID))
                open.Description = FaktAppNote(invoice);
    }

    public static void NoteOfferNotSent(AppDatabase db, SalesOffer offer, string reason)
    {
        if (offer == null || string.IsNullOrWhiteSpace(reason))
            return;
        var note = "**Not sent automatically:** " + reason.Trim().TrimEnd('.') + ". Check the offer, then send it to the customer.";
        foreach (var open in OpenOf(db, new[] { OfferNew }, Links.Of(offer)))
            if (!(open.Description ?? "").Contains(note))
                open.Description = string.IsNullOrWhiteSpace(open.Description) ? note : note + "\n\n" + open.Description;
    }

    public static int OnFaktAppIssued(AppDatabase db, OutgoingInvoice invoice) =>
        invoice == null ? 0 : CloseOpen(db, InvoiceIssued, Links.Of(invoice), ActivityOutcome.DONE, "Issued in FaktApp, which sends it to the customer.");

    public const string NightJob = "activity-daily";

    public static string NightDaily(AppDatabase db, Tenant company) => DailyAgent(db, DateTime.Today, company, true, out _);

    public static int DailyAgent(AppDatabase db, DateTime today)
    {
        var created = 0;
        var lines = new List<string>();
        foreach (var company in NightWork.Companies(db))
        {
            lines.Add(company.Code + ": " + DailyAgent(db, today, company, false, out var made));
            created += made;
        }
        App.Log.Info("ActivityEngine.DailyAgent: " + string.Join(" | ", lines));
        return created;
    }

    public static string DailyAgent(AppDatabase db, DateTime today, Tenant company, bool strict, out int created)
    {
        created = 0;
        var day = today.Date;

        created += RemindOverdue(db, company, day, out var overdue);

        var limit = day.AddDays(SubscriptionRenewalWindowDays);
        var ending = Scope.OfTenant(db, company, db.SalesSubscriptionSet)
            .Where(s => s.ValidTo != null && s.ValidTo >= day && s.ValidTo <= limit)
            .ToList();

        var summarised = new HashSet<Guid>();
        foreach (var tenant in ending.Select(s => s.Tenant).Where(t => t != null).Distinct().ToList())
        {
            var summary = ActivitySummaries.Sync(db, tenant, SubscriptionEnding, out var opened);
            if (summary?.Tenant == null)
                continue;
            summarised.Add(summary.Tenant.Id);
            if (opened)
                created++;
        }
        foreach (var subscription in ending.Where(s => s.Tenant != null && !summarised.Contains(s.Tenant.Id)))
        {
            var due = subscription.ValidTo.Value.Date.AddDays(-7);
            if (due < day)
                due = day;
            if (Create(db, SubscriptionEnding, Links.Of(subscription), due, out var isNew) != null && isNew)
                created++;
        }

        created += SubscriptionsBehind.Report(db, day, company, strict);

        var moved = CaseState.SyncEndedSubscriptions(db, day, company);

        return $"{overdue} overdue invoice(s), {ending.Count} ending subscription(s), {created} activit{(created == 1 ? "y" : "ies")} created, {moved} case(s) moved on.";
    }

    public const int RemindAgainDays = 7;

    private const string NothingToRemind = "Nothing is left to remind on the invoice (paid, or FaktApp sends its reminders).";
    private const string InvoicePaid = "The invoice was paid.";

    public static int RemindOverdue(AppDatabase db, Tenant tenant, DateTime day, out int overdue)
    {
        overdue = 0;
        if (db == null || tenant == null)
            return 0;
        ActivitySummaries.RetireOverdue(db, tenant);
        var invoices = ActivitySummaries.Overdue(db, tenant);
        overdue = invoices.Count;
        var ids = new HashSet<Guid>(invoices.Select(i => i.Id));
        var since = day.Date.AddDays(-RemindAgainDays);
        var tasks = Scope.OfTenant(db, tenant, db.ActivitySet)
            .Where(a => a.Template != null && a.Template.TriggerEvent == InvoiceOverdue && a.OutgoingInvoice != null && (a.SummaryKey == null || a.SummaryKey == ""))
            .Where(a => a.Status == ActivityState.NEW || (a.ClosedAt >= since && (a.Outcome == ActivityOutcome.DONE || a.Outcome == ActivityOutcome.DISMISSED) && a.ClosingReason != NothingToRemind && a.ClosingReason != InvoicePaid))
            .ToList();
        foreach (var task in tasks.Where(a => a.Status == ActivityState.NEW && !ids.Contains(a.OutgoingInvoice.Id)).ToList())
            Close(db, task, ActivityOutcome.DONE, NothingToRemind);
        var asked = new HashSet<Guid>(tasks.Where(a => a.Status != ActivityState.NEW).Select(a => a.OutgoingInvoice.Id));
        var created = 0;
        foreach (var invoice in invoices.Where(i => !asked.Contains(i.Id)))
            if (Create(db, InvoiceOverdue, Links.Of(invoice), day, out var isNew) != null && isNew)
                created++;
        return created;
    }

    public static Guid? RecordKey(Activity a) =>
        a?.OutgoingInvoice?.Id ?? a?.SalesOrder?.Id ?? a?.SalesOffer?.Id ?? a?.IncomingInvoice?.Id ?? a?.SalesSubscription?.Id
        ?? a?.Sale?.Id ?? a?.Purchase?.Id ?? a?.Company?.Id;

    public static int CloseDuplicates(AppDatabase db, bool dryRun = false)
    {
        var open = db.ActivitySet.Where(a => a.Status == ActivityState.NEW && a.Template != null).ToList();
        var closed = 0;
        foreach (var group in open.Where(a => RecordKey(a) != null).GroupBy(a => (a.Template.Id, RecordKey(a).Value)).Where(g => g.Count() > 1))
        {
            var keep = group.OrderBy(a => IsDecidingTemplate(a.Template) && (a.Source == null || a.Source.Code != ActivitySource.SYSTEM.Code) ? 1 : 0)
                .ThenBy(a => a.DateCreated).First();
            foreach (var extra in group.Where(a => a.Id != keep.Id))
            {
                if (!dryRun)
                {

                    if (extra.SnoozedUntil == null)
                        keep.SnoozedUntil = null;
                    Close(db, extra, ActivityOutcome.SUPERSEDED, "A duplicate of '" + keep.Name + "'.");
                }
                closed++;
            }
        }
        return closed;
    }

    public static Activity Create(AppDatabase db, string trigger, Links links, DateTime? due)
        => Create(db, trigger, links, due, out _);

    public static Activity Create(AppDatabase db, string trigger, Links links, DateTime? due, out bool isNew, string description = null, ActivitySource source = null, Activity previous = null)
    {
        isNew = false;

        var template = ActivityTemplates.ByTrigger(db, trigger, ProcessQuery.OfLinks(db, links));
        if (template == null)
        {
            App.Log.Debug($"ActivityEngine: no template for trigger {trigger} - nothing created (run SeedActivityTemplates).");
            return null;
        }
        return Create(db, template, links, due, out isNew, description, source, previous);
    }

    public static Activity Create(AppDatabase db, DefaultActivity template, Links links, DateTime? due, out bool isNew, string description = null, ActivitySource source = null, Activity previous = null, bool systemOnly = false)
    {
        isNew = false;
        if (template == null || links == null)
            return null;

        var existing = FindAllOpen(db, template, links).FirstOrDefault(a => !systemOnly || TakesOver(db, a, template, links));

        if (existing != null && systemOnly)
            existing.SnoozedUntil = null;
        if (existing != null)
            return Renamed(existing, template, links);

        isNew = true;
        return Add(db, template, links, due, description, source, previous);
    }

    private static bool TakesOver(AppDatabase db, Activity activity, DefaultActivity template, Links links)
    {
        if (activity.Source == null || activity.Source.Code != ActivitySource.SYSTEM.Code)
            return false;
        var visibility = template.Visibility ?? ActivityVisibility.BUSINESS;
        if (activity.Visibility == null || activity.Visibility.Code != visibility.Code)
            return false;
        BusinessUser<UserProfile> owner;
        try { owner = activity.Owner; }
        catch (Exception) { return false; }
        var tenant = links.Order?.Tenant ?? links.Subscription?.Tenant ?? links.Invoice?.Tenant ?? links.Sale?.Tenant ?? activity.Tenant;
        return owner == null || Access.UserCanIn(db, owner, Permission.InvoiceIssue, tenant);
    }

    public static Activity Add(AppDatabase db, DefaultActivity template, Links links, DateTime? due, string description = null, ActivitySource source = null, Activity previous = null, Tenant tenant = null)
    {
        var resolved = ResolveTenant(links, previous, tenant);
        Activity activity;
        using (resolved != null ? TenantContext.ForStamp(resolved) : null)
            activity = db.ActivitySet.Add(New(template, links, due, description, source, previous, resolved));
        AssignOwner(db, activity, template, links);

        ActivityArea.Fill(activity);
        Pending.GetOrCreateValue(db).Add(activity);

        if (EngineQueue.IsStep(template))
            EngineQueue.Enqueue(db, activity);
        App.Log.Info($"ActivityEngine: created '{activity.Name}' ({template.TriggerEvent}, {activity.Visibility?.Code}, due {activity.DueDate:yyyy-MM-dd}, {(activity.Owner != null ? "owner " + activity.Owner.Name : "team " + activity.Team)}).");
        return activity;
    }

    private static Activity Renamed(Activity existing, DefaultActivity template, Links links)
    {
        var fresh = ComposeName(template, links);
        if (existing.Name != fresh && existing.Name.Contains("(no number yet)"))
            existing.Name = fresh;
        App.Log.Debug($"ActivityEngine: '{existing.Name}' is open already - not created again.");
        return existing;
    }

    private static Tenant ResolveTenant(Links links, Activity previous, Tenant tenant) =>
        tenant
        ?? previous?.Tenant
        ?? links?.IncomingInvoice?.Tenant
        ?? links?.Sale?.Tenant
        ?? links?.Order?.Tenant
        ?? links?.Offer?.Tenant
        ?? links?.Invoice?.Tenant
        ?? links?.Subscription?.Tenant
        ?? links?.Company?.Tenant
        ?? links?.Purchase?.Tenant
        ?? links?.FinancePlan?.Tenant;

    private static Activity New(DefaultActivity template, Links links, DateTime? due, string description, ActivitySource source, Activity previous, Tenant tenant = null)
    {
        var resolved = ResolveTenant(links, previous, tenant);
        return new Activity
        {
            Name = ComposeName(template, links),
            Description = description ?? template.Description ?? string.Empty,
            Type = template.Type ?? ActivityType.TASK,
            Status = ActivityState.NEW,
            Source = source ?? ActivitySource.SYSTEM,

            Origin = Origins.OfActivitySource(source ?? ActivitySource.SYSTEM),
            OriginActor = Origins.ActorOfActivitySource(source ?? ActivitySource.SYSTEM),
            Visibility = template.Visibility ?? ActivityVisibility.BUSINESS,
            Outcome = ActivityOutcome.NONE,
            Template = template,
            PreviousActivity = previous,
            Tenant = resolved,
            TenantCode = resolved?.Code ?? string.Empty,
            PlannedDate = DateTime.Today,
            DueDate = (due ?? DateTime.Today.AddDays(template.DueInDays)).Date,
            Sale = links.Sale,
            Company = links.Company,
            SalesOrder = links.Order,
            SalesOffer = links.Offer,
            OutgoingInvoice = links.Invoice,
            IncomingInvoice = links.IncomingInvoice,
            SalesSubscription = links.Subscription,
            Purchase = links.Purchase,
            FinancePlan = links.FinancePlan,
            Team = string.Empty,
            ClosingReason = string.Empty,
            ActivitySummary = string.Empty,
            ErrorMessage = string.Empty,
        };
    }

    public static int CloseOpen(AppDatabase db, string trigger, Links links, ActivityOutcome outcome, string reason)
        => CloseOpen(db, new[] { trigger }, links, outcome, reason);

    public static int CloseOpen(AppDatabase db, IEnumerable<string> triggers, Links links, ActivityOutcome outcome, string reason)
    {
        var closed = 0;
        foreach (var open in OpenOf(db, triggers, links))
        {
            Close(db, open, outcome, reason);
            closed++;
        }
        return closed;
    }

    private static IEnumerable<Activity> OpenOf(AppDatabase db, IEnumerable<string> triggers, Links links) =>
        triggers.SelectMany(trigger => ActivityTemplates.AllByTrigger(db, trigger))
            .SelectMany(template => FindAllOpen(db, template, links));

    public static void Close(AppDatabase db, Activity activity, ActivityOutcome outcome, string reason)
    {
        if (activity == null)
            return;
        if (activity.Status != ActivityState.NEW)
        {
            App.Log.Debug($"ActivityEngine.Close: '{activity.Name}' is {activity.Status?.Code} already.");
            return;
        }
        outcome = outcome ?? ActivityOutcome.DONE;
        activity.Outcome = outcome;
        activity.ClosingReason = reason ?? string.Empty;
        activity.ClosedAt = DateTime.Now;
        activity.Status = outcome == ActivityOutcome.DISMISSED || outcome == ActivityOutcome.CANCELLED ? ActivityState.CANCELLED : ActivityState.CLOSE;
        App.Log.Info($"ActivityEngine: closed '{activity.Name}' as {outcome.Code}{(string.IsNullOrWhiteSpace(reason) ? "" : " - " + reason)}");
        OnClosed(db, activity);
    }

    public static bool KeepsEngineFields(AppDatabase db, Activity activity)
    {
        if (activity == null)
            return true;
        var id = activity.Id;
        var stored = id == Guid.Empty ? null : db.ActivitySet.Where(a => a.Id == id)
            .Select(a => new
            {
                TemplateId = a.Template == null ? (Guid?)null : a.Template.Id,
                a.RunAt,
                a.Attempts,
                a.SnoozedUntil,
                DismissReason = a.DismissReason == null ? null : a.DismissReason.Code,
                a.SummaryKey,
                a.ErrorMessage,
            }).Take(1).ToList().FirstOrDefault();

        var reason = activity.DismissReason?.Code;
        if (stored == null)
            return activity.RunAt == null && activity.Attempts == 0 && (activity.Source == null || activity.Source.Code == ActivitySource.HUMAN.Code)
                && !IsDecidingTemplate(activity.Template)
                && activity.SnoozedUntil == null && (reason == null || reason == DismissReason.NONE.Code)
                && string.IsNullOrEmpty(activity.SummaryKey) && string.IsNullOrWhiteSpace(activity.ErrorMessage);

        var sameRunAt = stored.RunAt == null ? activity.RunAt == null
            : activity.RunAt != null && Math.Abs((stored.RunAt.Value - activity.RunAt.Value).TotalSeconds) < 1;
        var sameSnooze = stored.SnoozedUntil?.Date == activity.SnoozedUntil?.Date;
        var sameReason = (stored.DismissReason ?? DismissReason.NONE.Code) == (reason ?? DismissReason.NONE.Code);

        return stored.TemplateId == activity.Template?.Id && sameRunAt && stored.Attempts == activity.Attempts && SameSource(db, activity)
            && sameSnooze && sameReason && (stored.SummaryKey ?? "") == (activity.SummaryKey ?? "")
            && (!EngineQueue.IsStep(activity.Template) || SameText(stored.ErrorMessage, activity.ErrorMessage));
    }

    private static bool SameText(string stored, string sent) =>
        (stored ?? "").Replace("\r\n", "\n").Trim() == (sent ?? "").Replace("\r\n", "\n").Trim();

    public static bool IsDecidingTemplate(DefaultActivity template) =>
        template != null && (template.TriggerEvent == InvoicingWaits || template.TriggerEvent == FaktAppCheck || template.TriggerEvent == NightWork.Failed);

    public static bool SameSource(AppDatabase db, Activity activity)
    {
        var id = activity.Id;
        var source = activity.Source;
        return source == null ? db.ActivitySet.Any(a => a.Id == id && a.Source == null) : db.ActivitySet.Any(a => a.Id == id && a.Source == source);
    }

    public static bool KeepsStepKind(AppDatabase db, DefaultActivity template)
    {
        if (template == null || template.Id == Guid.Empty)
            return true;
        if (!KeepsSystemTemplate(db, template))
            return false;
        var id = template.Id;
        var op = template.StepOperation;
        var action = template.Action;
        if (db.DefaultActivitySet.Any(t => t.Id == id && t.StepOperation == op && t.Action == action))
            return true;
        if (!HasOpenSteps(db, id))
            return true;
        App.Log.Warning($"ActivityEngine: a save of the template '{template.Name}' changes the operation or the action while its steps are open: refused.");
        return false;
    }

    public static bool KeepsSystemTemplate(AppDatabase db, DefaultActivity template)
    {
        if (template == null || template.Id == Guid.Empty)
            return true;
        var id = template.Id;
        if (!db.DefaultActivitySet.Any(t => t.Id == id && t.TriggerEvent == NightWork.Failed && t.Process == null))
            return true;

        if (template.TriggerEvent == NightWork.Failed && !EngineQueue.IsStep(template) && template.Process == null)
            return true;
        App.Log.Warning($"ActivityEngine: a save of the shared template '{template.Name}' changes its trigger {NightWork.Failed}, makes it an engine step or assigns it to a process: refused.");
        return false;
    }

    public static bool HasOpenSteps(AppDatabase db, Guid templateId) =>
        db.ActivitySet.Any(a => a.Template.Id == templateId && a.Status == ActivityState.NEW
            && a.Template.StepOperation != null && a.Template.StepOperation != StepOperation.NONE);

    public static string WhyNotLeavePayStep(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, Purchase purchase) =>
        WhyNotLeavePayStep(db, ctx, activity, purchase, activity?.Status);

    public static string WhyNotLeavePayStep(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, Purchase purchase, ActivityState to)
    {
        if (activity == null || to == ActivityState.NEW || !EngineQueue.IsPayStep(activity.Template))
            return null;
        if (purchase == null || ProcessActions.WhyNot(db, purchase, ProcessAction.PAY) != null)
            return null;
        if (to == ActivityState.CANCELLED)
        {
            var why = WhyNotDecline(db, ctx, activity, purchase);
            return why == null ? null : string.Format(App.Translations.MsgActivityPayStepOnlyPayerDeclines, activity.Name, why);
        }
        if (!string.IsNullOrWhiteSpace(activity.ErrorMessage))
            return string.Format(App.Translations.MsgActivityPayStepNotPrepared, activity.ErrorMessage.Trim());
        if (activity.RunAt != null || string.IsNullOrWhiteSpace(activity.ActivitySummary))
            return App.Translations.MsgActivityPayStepPreparing;
        return App.Translations.MsgActivityPayStepClosesByConfirm;
    }

    public static string WhyNotDecline(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, Purchase purchase) =>
        purchase == null || ProcessActions.WhyNot(db, purchase, ProcessAction.PAY) != null ? null : WhyNotPayIn(db, ctx, activity, purchase);

    private static string WhyNotPayIn(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, Purchase purchase)
    {
        using (TenantContext.WorkingIn(db, Scope.TenantOf(db, activity)))
            return ProcessActions.WhyNotPayer(db, ctx, purchase);
    }

    public static bool KeepsPayStep(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        if (activity == null || activity.Id == Guid.Empty || !EngineQueue.IsStep(activity.Template))
            return true;
        var id = activity.Id;
        var stored = db.ActivitySet.Where(a => a.Id == id)
            .Select(a => new
            {
                a.ActivitySummary,
                a.ErrorMessage,
                OwnerId = a.Owner == null ? (Guid?)null : a.Owner.Id,
                SaleId = a.Sale == null ? (Guid?)null : a.Sale.Id,
                CompanyId = a.Company == null ? (Guid?)null : a.Company.Id,
                SalesOrderId = a.SalesOrder == null ? (Guid?)null : a.SalesOrder.Id,
                SalesOfferId = a.SalesOffer == null ? (Guid?)null : a.SalesOffer.Id,
                OutgoingInvoiceId = a.OutgoingInvoice == null ? (Guid?)null : a.OutgoingInvoice.Id,
                IncomingInvoiceId = a.IncomingInvoice == null ? (Guid?)null : a.IncomingInvoice.Id,
                SalesSubscriptionId = a.SalesSubscription == null ? (Guid?)null : a.SalesSubscription.Id,
                FinancePlanId = a.FinancePlan == null ? (Guid?)null : a.FinancePlan.Id,
                PurchaseId = a.Purchase == null ? (Guid?)null : a.Purchase.Id,
                InvoicePurchaseId = a.IncomingInvoice == null || a.IncomingInvoice.Purchase == null ? (Guid?)null : a.IncomingInvoice.Purchase.Id,
            }).Take(1).ToList().FirstOrDefault();
        if (stored == null)
            return true;
        var keepsLinks = stored.SaleId == activity.Sale?.Id && stored.CompanyId == activity.Company?.Id
            && stored.SalesOrderId == activity.SalesOrder?.Id && stored.SalesOfferId == activity.SalesOffer?.Id
            && stored.OutgoingInvoiceId == activity.OutgoingInvoice?.Id && stored.IncomingInvoiceId == activity.IncomingInvoice?.Id
            && stored.SalesSubscriptionId == activity.SalesSubscription?.Id && stored.FinancePlanId == activity.FinancePlan?.Id
            && stored.PurchaseId == activity.Purchase?.Id;
        if (!keepsLinks)
        {
            App.Log.Warning($"ActivityEngine: a save of the engine step '{activity.Name}' changes the records it hangs on: refused.");
            return false;
        }
        if (!EngineQueue.IsPayStep(activity.Template))
            return true;
        if (activity.Status == ActivityState.NEW)
        {

            var keepsText = (stored.ActivitySummary ?? "").Replace("\r\n", "\n").Trim() == (activity.ActivitySummary ?? "").Replace("\r\n", "\n").Trim();
            if (!keepsText)
                App.Log.Warning($"ActivityEngine: a save of '{activity.Name}' rewrites the text of the payment step: refused.");

            var visibility = activity.Visibility;
            var keepsInbox = stored.OwnerId == OwnerIdOf(activity)
                && (stored.ErrorMessage ?? "").Trim() == (activity.ErrorMessage ?? "").Trim()
                && db.ActivitySet.Any(a => a.Id == id && a.Visibility == visibility);
            if (!keepsInbox)
                App.Log.Warning($"ActivityEngine: a save of '{activity.Name}' changes the visibility, the owner or the error message of the payment step: refused.");
            return keepsText && keepsInbox;
        }
        if (!db.ActivitySet.Any(a => a.Id == id && a.Status == ActivityState.NEW))
            return true;
        var purchaseId = stored.PurchaseId ?? stored.InvoicePurchaseId;
        var purchase = purchaseId == null ? null : db.PurchaseSet.Where(p => p.Id == purchaseId.Value).Take(1).ToList().FirstOrDefault();
        var why = WhyNotLeavePayStep(db, ctx, activity, purchase);
        if (why != null)
            App.Log.Warning($"ActivityEngine: a save of '{activity.Name}' refused: {why}");
        return why == null;
    }

    private static Guid? OwnerIdOf(Activity activity)
    {
        try { return activity.Owner?.Id; }
        catch (Exception) { return Guid.Empty; }
    }

    public static void RequireMayLeave(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        ActivitySummaries.RequireOpen(db, activity);
        if (!EngineQueue.IsPayStep(activity?.Template))
            return;
        if (activity.Outcome != null && activity.Outcome.Code == ActivityOutcome.SUPERSEDED.Code)
            return;
        var why = WhyNotLeavePayStep(db, ctx, activity, StepRunner.PurchaseOf(db, activity));
        if (why != null)
            throw new BusinessException(why);
    }

    public static bool MayDeletePayStep(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        if (activity == null || activity.Status != ActivityState.NEW || !EngineQueue.IsPayStep(activity.Template))
            return true;
        var why = WhyNotDecline(db, ctx, activity, StepRunner.PurchaseOf(db, activity));
        if (why != null)
            App.Log.Warning($"ActivityEngine: a delete of '{activity.Name}' refused: {why}");
        return why == null;
    }

    public static void OnClosed(AppDatabase db, Activity activity)
    {
        if (activity == null || activity.Status == ActivityState.NEW)
            return;
        if (activity.ClosedAt == null)
            activity.ClosedAt = DateTime.Now;
        if (activity.Outcome == null || activity.Outcome == ActivityOutcome.NONE)
            activity.Outcome = activity.Status == ActivityState.CLOSE ? ActivityOutcome.DONE : ActivityOutcome.DISMISSED;

        ActivitySummaries.OnClosed(activity);

        using (TenantContext.WorkingIn(db, Scope.TenantOf(db, activity)))
        {

            FaktAppSplit.OnTaskClosed(db, activity);
            ApplyRules(db, activity);
        }
    }

    private static void ApplyRules(AppDatabase db, Activity activity)
    {
        var template = activity.Template;

        if (template == null || ActivitySummaries.IsSummary(activity) || !OwnTemplate(db, activity))
            return;
        foreach (var rule in RulesOf(db, activity, template))
        {
            if (rule.Outcome == null || activity.Outcome == null || rule.Outcome.Code != activity.Outcome.Code)
                continue;
            ProcessRules.Apply(db, activity, rule);
            if (rule.NextTemplate == null)
                continue;

            if (!Scope.MayReference(db, rule.NextTemplate, Scope.TenantOf(db, activity)))
            {
                App.Log.Warning($"ActivityEngine: the rule {rule.Id} of the activity {activity.Id} names the next template {rule.NextTemplate.Id} of another company's process: nothing is opened.");
                continue;
            }
            var links = Links.Of(activity);
            var due = DateTime.Today.AddDays(rule.NextTemplate.DueInDays);
            Create(db, rule.NextTemplate, links, due, out var isNew, null, ActivitySource.SYSTEM, activity);
            if (isNew)
                App.Log.Info($"ActivityEngine: rule {template.Name} / {activity.Outcome.Code} -> '{rule.NextTemplate.Name}'.");
        }
    }

    private static List<ActivityRule> RulesOf(AppDatabase db, Activity activity, DefaultActivity template)
    {
        var rules = db.ActivityRuleSet.Where(r => r.Template == template).ToList();
        if (template.Process != null)
            return rules;
        var tenant = Scope.TenantOf(db, activity);
        if (tenant == null)
            return new List<ActivityRule>();
        return rules.Where(r => r.Tenant != null && r.Tenant.Id == tenant.Id).ToList();
    }

    public static bool OwnTemplate(AppDatabase db, Activity activity)
    {
        var template = activity?.Template;
        if (template == null || Scope.MayReference(db, template, Scope.TenantOf(db, activity)))
            return true;
        App.Log.Warning($"ActivityEngine: the activity {activity.Id} has the template {template.Id} of another company's process: its rules and step do not run.");
        return false;
    }

    public static List<Activity> FindAllOpen(AppDatabase db, DefaultActivity template, Links links)
        => AllOpen(db, template).Where(a => SameRecord(a, links)).ToList();

    public static List<Activity> AllOpen(AppDatabase db, DefaultActivity template)
    {
        var saved = db.ActivitySet.Where(a => a.Template == template && a.Status == ActivityState.NEW).ToList();
        var savedIds = new HashSet<Guid>(saved.Select(s => s.Id));
        var pending = Pending.GetOrCreateValue(db).Where(a => a.Template != null && a.Template.Id == template.Id && !savedIds.Contains(a.Id));
        return saved.Concat(pending).Where(a => a.Status == ActivityState.NEW).ToList();
    }

    private static readonly ConditionalWeakTable<AppDatabase, List<Activity>> Pending = new ConditionalWeakTable<AppDatabase, List<Activity>>();

    public static bool SameRecord(Activity a, Links links)
    {
        if (links.HasDocument)
            return Same(a.SalesOrder?.Id, links.Order?.Id) || Same(a.SalesOffer?.Id, links.Offer?.Id) || Same(a.OutgoingInvoice?.Id, links.Invoice?.Id)
                || Same(a.IncomingInvoice?.Id, links.IncomingInvoice?.Id) || Same(a.SalesSubscription?.Id, links.Subscription?.Id);
        if (a.SalesOrder != null || a.SalesOffer != null || a.OutgoingInvoice != null || a.IncomingInvoice != null || a.SalesSubscription != null)
            return false;
        if (links.Sale != null)
            return Same(a.Sale?.Id, links.Sale.Id);
        if (links.Purchase != null)
            return Same(a.Purchase?.Id, links.Purchase.Id);
        if (links.FinancePlan != null)
            return Same(a.FinancePlan?.Id, links.FinancePlan.Id);
        return Same(a.Company?.Id, links.Company?.Id);
    }

    private static bool Same(Guid? a, Guid? b) => a != null && b != null && a == b;

    public static string ComposeName(DefaultActivity template, Links links)
    {
        var record = RecordLabel(links);
        return string.IsNullOrEmpty(record) ? template.Name : template.Name + ": " + record;
    }

    public static string RecordLabel(Links links)
    {
        string what = null;
        if (links.Invoice != null) what = "invoice " + NumberOf(links.Invoice.Number);
        else if (links.Order != null) what = "order " + NumberOf(links.Order.Number);
        else if (links.Offer != null) what = "offer " + NumberOf(links.Offer.Number);
        else if (links.Subscription != null) what = "subscription " + (string.IsNullOrWhiteSpace(links.Subscription.Name) ? "" : links.Subscription.Name);
        else if (links.IncomingInvoice != null) what = "incoming invoice " + NumberOf(links.IncomingInvoice.Number);
        else if (links.Sale != null) what = "case " + (string.IsNullOrWhiteSpace(links.Sale.RunningNumber) ? links.Sale.Name : links.Sale.RunningNumber);
        else if (links.Purchase != null) what = "purchase " + (string.IsNullOrWhiteSpace(links.Purchase.RunningNumber) ? links.Purchase.Name : links.Purchase.RunningNumber);
        else if (links.FinancePlan != null) what = links.FinancePlan.Name ?? "";
        var company = links.Company?.Name;
        if (what == null)
            return company ?? string.Empty;
        return string.IsNullOrWhiteSpace(company) ? what.Trim() : what.Trim() + " (" + company + ")";
    }

    private static string NumberOf(string number) => string.IsNullOrWhiteSpace(number) ? "(no number yet)" : number;

    private static void AssignOwner(AppDatabase db, Activity activity, DefaultActivity template, Links links)
    {
        var rule = template.OwnerRule?.Code ?? "SALES";
        if (rule == "OWNER_OF_SALE")
        {
            var owner = RegularUser(() => links.Sale?.CreatedBy) ?? RegularUser(() => links.Purchase?.CreatedBy);
            if (owner != null)
            {

                var tenant = activity.Tenant ?? TenantContext.ParentTenant(activity);
                if (tenant == null || !Scope.IsMember(db, owner, tenant))
                {
                    App.Log.Info($"ActivityEngine: the creator of the case is no active member of tenant {tenant?.Code} - the activity goes to the team.");
                    owner = null;
                }
            }
            if (owner != null)
            {
                activity.Owner = owner;
                activity.Team = string.Empty;
                return;
            }
            rule = "SALES";
        }
        activity.Owner = null;
        activity.Team = rule;
    }

    private static BusinessUser<UserProfile> RegularUser(Func<BusinessUser<UserProfile>> createdBy)
    {
        try
        {
            var user = createdBy();
            return user != null && user.Type == BusinessUserType.RegularUser && user.IsActive ? user : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static DateTime DueFromValidity(SalesOffer offer, int fallbackDays)
    {
        if (offer.ValidUntil > NoDate && offer.ValidUntil.Date >= DateTime.Today)
            return offer.ValidUntil.Date;
        return DateTime.Today.AddDays(fallbackDays);
    }

    private static DateTime DueFromRequiredDate(SalesOrder order, int fallbackDays)
    {
        if (order.RequiredDate != null && order.RequiredDate.Value > NoDate && order.RequiredDate.Value.Date >= DateTime.Today)
            return order.RequiredDate.Value.Date;
        return DateTime.Today.AddDays(fallbackDays);
    }

    public static int TemplateDueInDays(AppDatabase db, string trigger, int fallback)
    {
        var template = ActivityTemplates.ByTrigger(db, trigger);
        return template == null ? fallback : (int)template.DueInDays;
    }
}
