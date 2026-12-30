namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class ProcessActions
{
    public static ProcessAction Parse(string code)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        return ProcessAction.AllEntries.ToList().FirstOrDefault(e => e.Code == c)
            ?? throw new BusinessException(string.Format(App.Translations.MsgProcessUnknownAction, code));
    }

    public static string WhyNot(AppDatabase db, Sale sale, ProcessAction action)
    {
        if (sale == null) return App.Translations.MsgProcessNoCase;
        if (action == null || action.Code == ProcessAction.NONE.Code) return App.Translations.MsgProcessNoAction;
        var status = sale.Status?.Code ?? "";
        var closed = status == SaleStatus.DONE.Code || status == SaleStatus.CANCELED.Code;
        return action.Code switch
        {
            nameof(ProcessAction.CONFIRM) => closed ? App.Translations.MsgProcessCaseClosed
                : ConfirmableOrder(sale) != null || OpenOffer(sale) != null ? null : App.Translations.MsgProcessNothingToConfirm,
            nameof(ProcessAction.COMPLETE) => closed ? App.Translations.MsgProcessCaseClosed
                : sale.Orders.Any(o => (o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.NEW) && o.Items.Any()) ? null : App.Translations.MsgProcessNoOrderInProgress,
            nameof(ProcessAction.CREATE_INVOICE) => status == SaleStatus.CANCELED.Code ? App.Translations.MsgProcessCaseCancelled
                : CaseLines.Uninvoiced(sale).Any() ? CaseLines.WhyOverAgreed(db, sale, InvoiceNowLines(sale)) : App.Translations.MsgProcessNothingToInvoice,
            nameof(ProcessAction.SEND_OFFER) => closed ? App.Translations.MsgProcessCaseClosed
                : sale.Offers.Any(o => o.Status == SalesOfferStatus.NEW && o.Items.Any()) ? null : App.Translations.MsgProcessNoNewOffer,
            nameof(ProcessAction.CLOSE) => closed ? App.Translations.MsgProcessCaseClosedAlready
                : status == SaleStatus.PAID.Code || status == SaleStatus.DELIVERED.Code || (status == SaleStatus.NEW.Code && !sale.Orders.Any() && !sale.Offers.Any()) ? null
                : App.Translations.MsgProcessCaseClosesWhenPaid,
            nameof(ProcessAction.CANCEL) => closed ? App.Translations.MsgProcessCaseClosed
                : Issued(sale).Any() ? App.Translations.MsgProcessCaseHasIssuedInvoice : null,
            _ => string.Format(App.Translations.MsgProcessActionOfPurchase, action.Name),
        };
    }

    public static bool Can(AppDatabase db, Sale sale, ProcessAction action) => WhyNot(db, sale, action) == null;

    public static string Run(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, ProcessAction action)
    {
        Ensure(WhyNot(db, sale, action), action);
        var message = action.Code switch
        {
            nameof(ProcessAction.CONFIRM) => Confirm(db, ctx, sale),
            nameof(ProcessAction.COMPLETE) => Complete(db, ctx, sale),
            nameof(ProcessAction.CREATE_INVOICE) => Invoice(db, ctx, sale),
            nameof(ProcessAction.SEND_OFFER) => SendOffers(db, ctx, sale),
            nameof(ProcessAction.CLOSE) => Close(sale),
            nameof(ProcessAction.CANCEL) => Cancel(db, ctx, sale),
            _ => throw new BusinessException(string.Format(App.Translations.MsgProcessNotActionOfCase, action.Name)),
        };
        sale.DateModified = DateTime.Now;
        App.Log.Info($"[Process] case {sale.RunningNumber}: {action.Code} - {message}");
        return message;
    }

    private static string Confirm(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        var order = ConfirmableOrder(sale);
        if (order == null)
        {

            Require(ctx, db, Permission.OrderConfirm);
            var offer = OpenOffer(sale);
            offer.Status = SalesOfferStatus.CONFIRMED;
            return string.Format(App.Translations.MsgProcessOfferConfirmed, offer.Number);
        }
        Require(ctx, db, Permission.OrderConfirm);

        GoodsSales.RequireForOrder(order, false);
        if (!order.CanChangeState(SalesOrderStatus.CONFIRMED))
            throw new BusinessException(string.Format(App.Translations.MsgProcessOrderCannotConfirmFrom, order.Number, order.Status?.Name));
        order.Status = SalesOrderStatus.CONFIRMED;
        SaleOrderEvents.Move(sale, SaleStatus.ORDER_READY);
        return string.Format(App.Translations.MsgProcessConfirmedLines, order.Items.Count);
    }

    private static string Complete(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        Require(ctx, db, Permission.OrderConfirm);
        var orders = sale.Orders.Where(o => (o.Status == SalesOrderStatus.NEW || o.Status == SalesOrderStatus.CONFIRMED) && o.Items.Any()).ToList();
        orders.ForEach(ToProcessed);
        return string.Format(App.Translations.MsgProcessOrdersDone, orders.Count);
    }

    private static List<SalesOrderItem> InvoiceNowLines(Sale sale) =>
        CaseLines.Uninvoiced(sale).Select(l => l.Order).Distinct().SelectMany(ServiceManagementService.InvoiceableLines).ToList();

    private static string Invoice(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        Require(ctx, db, Permission.OrderConfirm);
        var drafts = new List<OutgoingInvoice>();
        foreach (var order in CaseLines.Uninvoiced(sale).Select(l => l.Order).Distinct().ToList())
        {
            ToProcessed(order);

            drafts.AddRange(ServiceManagementService.InvoiceNow(db, order, checkedAgreed: true));
        }
        if (drafts.Count == 0)
            return App.Translations.MsgProcessNothingNewToInvoice;

        var own = drafts.Distinct().Where(d => !ServiceManagementService.IsMonthlyDraft(d)).ToList();
        if (own.Count == 0)
            return App.Translations.MsgProcessLinesOnMonthlyDraft;
        var monthlyNote = drafts.Any(ServiceManagementService.IsMonthlyDraft) ? " " + App.Translations.MsgProcessMonthlyNote : "";
        return Issue(db, ctx, sale, own) + monthlyNote;
    }

    private static string Issue(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, List<OutgoingInvoice> own)
    {
        var atOnce = ProcessQuery.IssuesAtOnce(db, sale) && Access.Can(ctx, db, Permission.InvoiceIssue);
        if (atOnce)
            foreach (var draft in own)
                AutoIssue.Request(draft);
        atOnce = atOnce || AutoIssue.SwitchedOn(db, sale);
        var faktApp = own.Any(d => OutgoingInvoiceDispatcher.TargetFor(db, d).Enabled);
        var total = own.Sum(InvoiceAmounts.Net);
        var currency = sale.Currency?.Code;
        if (!atOnce)
            return string.Format(App.Translations.MsgProcessDraftWaits, total, currency);
        return string.Format(faktApp ? App.Translations.MsgProcessDraftToFaktApp : App.Translations.MsgProcessDraftIssued, total, currency);
    }

    private static string SendOffers(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        Require(ctx, db, Permission.OfferSend);
        var sent = new List<string>();
        foreach (var offer in sale.Offers.Where(o => o.Status == SalesOfferStatus.NEW && o.Items.Any()).ToList())
        {
            if (!offer.CanChangeState(SalesOfferStatus.SENT))
                throw new BusinessException(string.Format(App.Translations.MsgProcessOfferCannotSend, offer.Number));

            Mailer.SendOffer(db, offer);
            using (Mailer.Mailed(offer))
                offer.Status = SalesOfferStatus.SENT;
            sent.Add(offer.Number);
        }
        return string.Format(App.Translations.MsgProcessSent, string.Join(", ", sent));
    }

    private static string Close(Sale sale)
    {
        if (!SaleOrderEvents.Move(sale, SaleStatus.DONE))
            throw new BusinessException(string.Format(App.Translations.MsgProcessCaseCannotClose, sale.Status?.Name));
        return App.Translations.MsgProcessClosed;
    }

    private static string Cancel(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        Require(ctx, db, Permission.OrderCancel);
        var orders = sale.Orders.Where(o => o.Status == SalesOrderStatus.NEW || o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.AWAITING_STOCK || o.Status == SalesOrderStatus.PROCESSED);
        foreach (var order in orders.ToList())
            if (order.CanChangeState(SalesOrderStatus.CANCELLED))
                order.Status = SalesOrderStatus.CANCELLED;
        var offers = sale.Offers.Where(o => o.Status == SalesOfferStatus.NEW || o.Status == SalesOfferStatus.SENT || o.Status == SalesOfferStatus.EXPIRED);
        foreach (var offer in offers.ToList())
            if (offer.CanChangeState(SalesOfferStatus.CANCELLED))
                offer.Status = SalesOfferStatus.CANCELLED;
        var drafts = sale.SaleInvoiceBridges.Select(b => b.OutgoingInvoice).Where(i => i != null && i.Status == OutgoingInvoiceStatus.DRAFT);
        foreach (var draft in drafts.ToList())
            if (draft.CanChangeState(OutgoingInvoiceStatus.CANCELLED))
            {
                draft.Status = OutgoingInvoiceStatus.CANCELLED;
                CaseInvoices.MarkCancelled(draft);
            }
        if (!SaleOrderEvents.Move(sale, SaleStatus.CANCELED))
            throw new BusinessException(string.Format(App.Translations.MsgProcessCaseCannotCancel, sale.Status?.Name));
        var ended = EndSubscriptions(sale);
        return ended > 0 ? string.Format(App.Translations.MsgProcessCancelledSubscriptions, ended) : App.Translations.MsgProcessCancelled;
    }

    private static int EndSubscriptions(Sale sale)
    {
        var running = sale.Subscriptions.Where(s => !s.ValidTo.HasValue || s.ValidTo.Value.Date > DateTime.Today).ToList();
        foreach (var s in running)
        {
            var last = s.ValidFrom.HasValue && s.ValidFrom.Value.Date > DateTime.Today ? s.ValidFrom.Value.Date.AddDays(-1) : DateTime.Today;
            s.ValidTo = last;
            foreach (var line in s.OrderItems.ToList()) line.ValidTo = last;
        }
        return running.Count;
    }

    public static string WhyNot(AppDatabase db, Purchase purchase, ProcessAction action)
    {
        if (purchase == null) return App.Translations.MsgProcessNoPurchase;
        if (action == null || action.Code == ProcessAction.NONE.Code) return App.Translations.MsgProcessNoAction;
        var status = purchase.Status?.Code ?? "";
        var closed = status == SaleStatus.DONE.Code || status == SaleStatus.CANCELED.Code;
        return action.Code switch
        {
            nameof(ProcessAction.ORDER) => closed ? App.Translations.MsgProcessPurchaseClosed
                : ToOrder(purchase).Any() ? null : App.Translations.MsgProcessNoNewOrder,
            nameof(ProcessAction.RECORD_INVOICE) => closed ? App.Translations.MsgProcessPurchaseClosed
                : WithoutInvoice(purchase).Any() ? null : App.Translations.MsgProcessEveryOrderInvoiced,
            nameof(ProcessAction.PAY) => !ToPay(db, purchase).Any() ? App.Translations.MsgProcessNoInvoiceToPay
                : ToPay(db, purchase).Any(i => FaktAppCallback.InFaktApp(i.FaktAppID)) ? App.Translations.MsgProcessFaktAppHoldsPurchaseInvoice : null,
            nameof(ProcessAction.CLOSE) => closed ? App.Translations.MsgProcessPurchaseClosedAlready
                : status == SaleStatus.PAID.Code || (status == SaleStatus.NEW.Code && !purchase.Orders.Any()) ? null : App.Translations.MsgProcessPurchaseClosesWhenPaid,
            nameof(ProcessAction.CANCEL) => closed ? App.Translations.MsgProcessPurchaseClosed
                : purchase.Invoices.Any(i => i.Status == IncomingInvoiceStatus.PAID) ? App.Translations.MsgProcessPurchaseHasPaidInvoice : null,
            _ => string.Format(App.Translations.MsgProcessActionOfCase, action.Name),
        };
    }

    public static bool Can(AppDatabase db, Purchase purchase, ProcessAction action) => WhyNot(db, purchase, action) == null;

    public static string Run(AppDatabase db, IBusinessContext<UserProfile> ctx, Purchase purchase, ProcessAction action)
    {
        Ensure(WhyNot(db, purchase, action), action);
        var message = action.Code switch
        {
            nameof(ProcessAction.ORDER) => Order(purchase),
            nameof(ProcessAction.RECORD_INVOICE) => RecordInvoices(db, purchase),
            nameof(ProcessAction.PAY) => Pay(db, ctx, purchase),
            nameof(ProcessAction.CLOSE) => ClosePurchase(purchase),
            nameof(ProcessAction.CANCEL) => CancelPurchase(db, ctx, purchase),
            _ => throw new BusinessException(string.Format(App.Translations.MsgProcessNotActionOfPurchase, action.Name)),
        };
        purchase.DateModified = DateTime.Now;
        App.Log.Info($"[Process] purchase {purchase.RunningNumber}: {action.Code} - {message}");
        return message;
    }

    private static IEnumerable<PurchaseOrder> ToOrder(Purchase purchase) =>
        purchase.Orders.Where(o => o.Status == PurchaseOrderStatus.NEW && o.Items.Any());

    private static IEnumerable<PurchaseOrder> WithoutInvoice(Purchase purchase) =>
        purchase.Orders.Where(o => o.Status != PurchaseOrderStatus.CANCELLED && o.Items.Any() && !o.Invoices.Any());

    private static IEnumerable<IncomingInvoice> ToPay(AppDatabase db, Purchase purchase) =>
        purchase.Invoices.Where(i => (i.Status == IncomingInvoiceStatus.NEW || i.Status == IncomingInvoiceStatus.APPROVED)
            && Scope.MayReference(db, i, purchase.Tenant));

    private static string Order(Purchase purchase)
    {
        foreach (var order in ToOrder(purchase).ToList())
            order.Status = PurchaseOrderStatus.SENT;
        MovePurchase(purchase, SaleStatus.ORDER_READY);
        return App.Translations.MsgProcessOrdered;
    }

    private static string RecordInvoices(AppDatabase db, Purchase purchase)
    {
        var made = WithoutInvoice(purchase).ToList().Select(o => PurchaseCases.InvoiceFromOrder(db, o)).ToList();
        MovePurchase(purchase, SaleStatus.INVOICED);
        return string.Format(App.Translations.MsgProcessSupplierInvoicesRecorded, made.Count);
    }

    private static string Pay(AppDatabase db, IBusinessContext<UserProfile> ctx, Purchase purchase)
    {
        var why = WhyNotPay(db, ctx, purchase);
        if (why != null)
            throw new BusinessException(why);
        var invoices = ToPay(db, purchase).ToList();

        var plans = invoices.Select(i => PurchaseCases.PlanCost(db, i)).ToList();
        for (var k = 0; k < invoices.Count; k++)
            PurchaseCases.SetStatus(db, ctx, invoices[k], IncomingInvoiceStatus.PAID, plans[k]);
        return string.Format(App.Translations.MsgProcessInvoicesPaid, invoices.Count);
    }

    public static string ToPayText(AppDatabase db, Purchase purchase)
    {
        var invoices = purchase == null ? new List<IncomingInvoice>() : ToPay(db, purchase).OrderBy(i => PurchaseCases.Label(i), StringComparer.Ordinal).ThenBy(i => i.Id).ToList();
        string Money(decimal amount, Currency currency) => amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + (currency == null ? "" : " " + currency.Code);
        var totals = invoices.GroupBy(i => i.Currency?.Code ?? "").Select(g => Money(g.Sum(i => PurchaseCases.AmountToPay(i)), g.First().Currency));
        return $"{invoices.Count} supplier invoice(s), {string.Join(" + ", totals)}: "
            + string.Join(", ", invoices.Select(i => $"{PurchaseCases.Label(i)} {Money(PurchaseCases.AmountToPay(i), i.Currency)}"));
    }

    public static string WhyNotPay(AppDatabase db, IBusinessContext<UserProfile> ctx, Purchase purchase) =>
        purchase == null ? null : ToPay(db, purchase).ToList().Select(i => PurchaseCases.WhyNotMarkPaid(db, ctx, i)).FirstOrDefault(w => w != null);

    public static string WhyNotPayer(AppDatabase db, IBusinessContext<UserProfile> ctx, Purchase purchase) =>
        purchase == null ? null : ToPay(db, purchase).ToList().Select(i => PurchaseCases.WhyNotPaid(db, ctx, i)).FirstOrDefault(w => w != null);

    private static string ClosePurchase(Purchase purchase)
    {
        MovePurchase(purchase, SaleStatus.DONE);
        return App.Translations.MsgProcessClosed;
    }

    private static string CancelPurchase(AppDatabase db, IBusinessContext<UserProfile> ctx, Purchase purchase)
    {

        foreach (var invoice in purchase.Invoices.Where(i => i.Status != IncomingInvoiceStatus.PAID).ToList())
        {
            var why = PurchaseCases.WhyNotCancelAwaited(db, ctx, invoice);
            if (why != null)
                throw new BusinessException(why);
        }
        foreach (var order in purchase.Orders.Where(o => o.Status != PurchaseOrderStatus.CANCELLED).ToList())
            if (order.CanChangeState(PurchaseOrderStatus.CANCELLED))
                order.Status = PurchaseOrderStatus.CANCELLED;
        foreach (var invoice in purchase.Invoices.Where(i => i.Status != IncomingInvoiceStatus.PAID).ToList())
            PurchaseCases.SetStatus(db, ctx, invoice, IncomingInvoiceStatus.CANCELLED);
        MovePurchase(purchase, SaleStatus.CANCELED);
        return App.Translations.MsgProcessCancelled;
    }

    public static bool MovePurchase(Purchase purchase, SaleStatus status)
    {
        if (purchase == null || status == null || purchase.Status?.Code == status.Code)
            return purchase != null;
        if (!purchase.CanChangeState(status))
        {
            App.Log.Info($"[Process] purchase {purchase.RunningNumber}: {purchase.Status?.Code} -> {status.Code} has no transition, left as it is.");
            return false;
        }
        purchase.Status = status;
        purchase.DateModified = DateTime.Now;
        return true;
    }

    public static void ToProcessed(SalesOrder order)
    {
        if (order.Status == SalesOrderStatus.NEW)
        {

            GoodsSales.RequireForOrder(order, false);
            if (!order.CanChangeState(SalesOrderStatus.CONFIRMED))
                throw new BusinessException(string.Format(App.Translations.MsgProcessOrderCannotConfirm, order.Number));
            order.Status = SalesOrderStatus.CONFIRMED;
        }
        if (order.Status == SalesOrderStatus.CONFIRMED || order.Status == SalesOrderStatus.AWAITING_STOCK)
        {
            if (!order.CanChangeState(SalesOrderStatus.PROCESSED))
                throw new BusinessException(string.Format(App.Translations.MsgProcessOrderCannotFinish, order.Number, order.Status?.Name));
            order.Status = SalesOrderStatus.PROCESSED;
        }
        order.DateModified = DateTime.Now;
    }

    private static void Ensure(string why, ProcessAction action)
    {
        if (why != null)
            throw new BusinessException($"{action?.Name ?? App.Translations.MsgProcessTheAction}: {why}.");
    }

    internal static SalesOrder ConfirmableOrder(Sale sale) =>
        sale.Orders.Where(o => o.Status == SalesOrderStatus.NEW && o.Items.Any()).OrderByDescending(o => o.DateCreated).FirstOrDefault();

    private static SalesOffer OpenOffer(Sale sale) =>
        sale.Offers.Where(o => (o.Status == SalesOfferStatus.SENT || o.Status == SalesOfferStatus.NEW) && o.Items.Any()).OrderByDescending(o => o.DateCreated).FirstOrDefault();

    private static IEnumerable<OutgoingInvoice> Issued(Sale sale) => sale.SaleInvoiceBridges.Select(b => b.OutgoingInvoice)
        .Where(i => i != null && i.Status != OutgoingInvoiceStatus.DRAFT && i.Status != OutgoingInvoiceStatus.CANCELLED);

    private static void Require(IBusinessContext<UserProfile> ctx, AppDatabase db, Permission permission)
    {
        if (ctx != null)
            Access.Require(ctx, db, permission);
    }

    public static bool IsPay(ProcessAction action) => action != null && action.Code == ProcessAction.PAY.Code;
}
