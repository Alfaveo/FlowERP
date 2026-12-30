namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class InvoiceCorrections
{
    private const int ReasonLength = 500;

    private static bool IssuedUnpaid(OutgoingInvoice invoice) =>
        invoice != null && (invoice.Status == OutgoingInvoiceStatus.ISSUED || invoice.Status == OutgoingInvoiceStatus.OVERDUE) && invoice.AmountPaid <= 0m;

    public static bool CanCancel(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice) =>
        IssuedUnpaid(invoice) && Access.Can(ctx, db, Permission.InvoiceCancel) && Scope.Belongs(db, ctx, invoice);

    public static bool CanCorrect(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice) =>
        CanCancel(db, ctx, invoice) && Access.Can(ctx, db, Permission.InvoiceDraftEdit) && WhyNotCorrect(db, invoice) == null;

    private static List<Sale> Sales(OutgoingInvoice invoice) =>
        invoice.SaleInvoiceBridges.Select(b => b.Sale).Where(s => s != null).Distinct().ToList();

    public static string WhyNotCorrect(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null) return App.Translations.MsgCaseNoInvoice;
        if (Sales(invoice).Count == 0) return string.Format(App.Translations.InvoiceCorrectNoCase, invoice.Number);
        if (invoice.DeliveryNote != null) return string.Format(App.Translations.InvoiceCorrectDeliveryNote, invoice.Number);
        if (CreditNotes.Of(db, invoice).Any()) return string.Format(App.Translations.InvoiceCorrectCredited, invoice.Number);
        return null;
    }

    public static string Cancel(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice, string reason)
    {
        invoice = Scope.Own(db, ctx, invoice) ?? throw new BusinessException(App.Translations.MsgTenancyRecordNotOwn);
        reason = (reason ?? "").Trim();
        if (reason.Length == 0) throw new BusinessException(App.Translations.InvoiceCancelReasonMissing);
        SetCancelled(db, ctx, invoice, reason);
        App.Log.Info($"[Invoicing] invoice {invoice.Number} cancelled by a person with a reason.");
        return string.Format(App.Translations.InvoiceCancelIssuedDone, invoice.Number);
    }

    private static void SetCancelled(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice, string reason)
    {
        Access.Require(ctx, db, Permission.InvoiceCancel);
        if (!IssuedUnpaid(invoice) || !invoice.CanChangeState(OutgoingInvoiceStatus.CANCELLED))
            throw new BusinessException(string.Format(App.Translations.InvoiceCancelNotUnpaid, invoice.Number, invoice.Status?.Name));
        invoice.CancelReason = reason.Length > ReasonLength ? reason.Substring(0, ReasonLength) : reason;
        invoice.Status = OutgoingInvoiceStatus.CANCELLED;
    }

    private static bool Decided(OutgoingInvoiceItem item) =>
        (item.FaktAppID ?? "").StartsWith("held:", StringComparison.Ordinal) || (item.FaktAppID ?? "").StartsWith("kept:", StringComparison.Ordinal);

    public static OutgoingInvoice Correct(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice, string reason)
    {
        invoice = Scope.Own(db, ctx, invoice) ?? throw new BusinessException(App.Translations.MsgTenancyRecordNotOwn);
        Access.Require(ctx, db, Permission.InvoiceDraftEdit);
        Access.Require(ctx, db, Permission.InvoiceCancel);
        if (!IssuedUnpaid(invoice) || !invoice.CanChangeState(OutgoingInvoiceStatus.CANCELLED))
            throw new BusinessException(string.Format(App.Translations.InvoiceCancelNotUnpaid, invoice.Number, invoice.Status?.Name));
        var why = WhyNotCorrect(db, invoice);
        if (why != null) throw new BusinessException(why);
        reason = (reason ?? "").Trim();
        if (reason.Length == 0) reason = App.Translations.InvoiceCorrectDefaultReason;

        var sales = Sales(invoice);
        var draft = ServiceManagementService.NewDraft(db, sales[0], invoice.Tenant);
        draft.Tenant = invoice.Tenant ?? draft.Tenant;
        draft.Currency = invoice.Currency ?? draft.Currency;
        if (invoice.TaxPointDate.Year > 1) draft.TaxPointDate = invoice.TaxPointDate;
        foreach (var sale in sales.Skip(1))
            ServiceManagementService.Bridge(db, draft, sale);

        foreach (var item in invoice.Items.Where(i => !Decided(i)).ToList())
        {
            var copy = db.OutgoingInvoiceItemSet.Add(new OutgoingInvoiceItem
            {
                Invoice = draft,
                Name = item.Name ?? "",
                Description = item.Description ?? "",
                Quantity = item.Quantity,
                UnitPrice = item.UnitPrice,
                DiscountPercent = item.DiscountPercent,
                TaxType = item.TaxType,
                UnitOfMeasure = item.UnitOfMeasure,
                Service = item.Service,
                Item = item.Item,
                Purpose = item.Purpose,
                SalesSubscription = item.SalesSubscription,
                AgreedPricePart = item.AgreedPricePart,
                ReviewStatus = item.ReviewStatus ?? ReviewStatus.IS_KNOWN,
                FaktAppID = "",
            });
            draft.Items.Add(copy);
            foreach (var line in db.SalesOrderItemSet.Where(l => l.OutgoingInvoiceItem == item).ToList())
            {
                line.OutgoingInvoiceItem = copy;
                Scope.SetByProcess(line, "OutgoingInvoiceItem");
            }
        }
        foreach (var order in db.SalesOrderSet.Where(o => o.OutgoingInvoice == invoice).ToList())
        {
            order.OutgoingInvoice = draft;
            Scope.SetByProcess(order, "OutgoingInvoice");
        }

        AutoIssue.Hold(draft);
        SetCancelled(db, ctx, invoice, reason);
        CaseState.Sync(sales);
        App.Log.Info($"[Invoicing] invoice {invoice.Number} cancelled for a correction; its lines are on a new draft.");
        return draft;
    }
}
