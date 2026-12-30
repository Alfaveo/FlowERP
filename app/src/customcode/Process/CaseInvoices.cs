namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class CaseInvoices
{

    public static bool IsWorkingDraft(OutgoingInvoice invoice) =>
        invoice != null && invoice.Status == OutgoingInvoiceStatus.DRAFT && string.IsNullOrEmpty(invoice.FaktAppID);

    public static void MarkCancelled(OutgoingInvoice invoice)
    {
        if (invoice != null)
            invoice.DateModified = DateTime.Now;
    }

    public static bool KeepsLineFaktAppId(AppDatabase db, OutgoingInvoiceItem item)
    {
        if (item == null)
            return true;
        var now = item.FaktAppID ?? "";
        var id = item.Id;
        var stored = id == Guid.Empty ? new List<string>() : db.OutgoingInvoiceItemSet.Where(i => i.Id == id).Select(i => i.FaktAppID).Take(1).ToList();
        return stored.Count == 0 ? now.Length == 0 : (stored[0] ?? "") == now;
    }

    public static string WhyNot(OutgoingInvoice invoice)
    {
        if (invoice == null) return App.Translations.MsgCaseNoInvoice;
        if (invoice.Status != OutgoingInvoiceStatus.DRAFT) return string.Format(App.Translations.MsgCaseInvoiceIssuedCredit, invoice.Number);
        if (!string.IsNullOrEmpty(invoice.FaktAppID)) return App.Translations.MsgCaseDraftInFaktApp;
        return null;
    }

    public static SalesOrderItem SourceLine(AppDatabase db, OutgoingInvoiceItem item) =>
        item == null ? null : db.SalesOrderItemSet.FirstOrDefault(l => l.OutgoingInvoiceItem == item);

    private static List<Sale> Sales(OutgoingInvoice invoice) => invoice.SaleInvoiceBridges.Select(b => b.Sale).ToList();

    public static void CopyOnto(OutgoingInvoiceItem item, string name, string description, decimal quantity, decimal unitPrice, decimal discountPercent, UnitOfMeasure unit)
    {
        item.Name = name ?? "";
        item.Description = description ?? "";
        item.Quantity = quantity;
        item.UnitPrice = unitPrice;
        item.DiscountPercent = discountPercent;
        if (unit != null) item.UnitOfMeasure = unit;
        if (item.Invoice != null) item.Invoice.DateModified = DateTime.Now;
    }

    public static string EditItem(AppDatabase db, OutgoingInvoiceItem item, string name, string description, decimal quantity, decimal unitPrice, decimal discountPercent, UnitOfMeasure unit)
    {
        var why = WhyNot(item?.Invoice);
        if (why != null) throw new BusinessException(why);
        var linked = db.SalesOrderItemSet.Where(l => l.OutgoingInvoiceItem == item).ToList();
        if (linked.Count == 1)
            return CaseLines.Edit(db, linked[0], name, description, quantity, unitPrice, discountPercent, unit);
        CaseLines.Validate(name, quantity, unitPrice, discountPercent);
        CopyOnto(item, name.Trim(), description, quantity, unitPrice, discountPercent, unit);
        return item.SalesSubscription != null ? "Changed on this invoice (the subscription itself is unchanged)." : "Changed.";
    }

    public static void Detach(AppDatabase db, OutgoingInvoiceItem item)
    {
        var invoice = item.Invoice;
        var lines = db.SalesOrderItemSet.Where(l => l.OutgoingInvoiceItem == item).ToList();
        foreach (var line in lines)
        {
            line.OutgoingInvoiceItem = null;
            line.InvoicedQuantity = 0m;
            Scope.SetByProcess(line, "OutgoingInvoiceItem");
        }

        foreach (var order in lines.Select(l => l.Order).Where(o => o != null).Distinct().ToList())
        {
            if (order.OutgoingInvoice == invoice && !order.Items.Any(i => !lines.Contains(i) && i.OutgoingInvoiceItem != null && i.OutgoingInvoiceItem.Invoice == invoice))
            {
                order.OutgoingInvoice = null;
                Scope.SetByProcess(order, "OutgoingInvoice");
            }
        }

        db.OutgoingInvoiceItemSet.Delete(item);
        if (invoice != null) invoice.DateModified = DateTime.Now;
    }

    public static OutgoingInvoiceItem MoveTo(AppDatabase db, OutgoingInvoiceItem item, OutgoingInvoice target)
    {
        var copy = db.OutgoingInvoiceItemSet.Add(new OutgoingInvoiceItem
        {
            Invoice = target,
            Name = item.Name ?? "",
            Description = item.Description ?? "",
            Quantity = item.Quantity,
            UnitPrice = item.UnitPrice,
            DiscountPercent = item.DiscountPercent,
            TaxType = item.TaxType,
            UnitOfMeasure = item.UnitOfMeasure,
            Service = item.Service,
            Item = item.Item,
            SalesSubscription = item.SalesSubscription,
            DeliveryNoteItem = item.DeliveryNoteItem,
            ReviewStatus = item.ReviewStatus ?? ReviewStatus.IS_KNOWN,
            FaktAppID = "",
        });
        target.Items.Add(copy);
        foreach (var line in db.SalesOrderItemSet.Where(l => l.OutgoingInvoiceItem == item).ToList())
        {
            line.OutgoingInvoiceItem = copy;
            Scope.SetByProcess(line, "OutgoingInvoiceItem");
        }
        db.OutgoingInvoiceItemSet.Delete(item);
        return copy;
    }

    public static string RemoveItem(AppDatabase db, OutgoingInvoiceItem item)
    {
        var invoice = item?.Invoice;
        var why = WhyNot(invoice);
        if (why != null) throw new BusinessException(why);
        var name = item.Name;
        var fromCase = SourceLine(db, item) != null;
        var period = item.SalesSubscription != null;
        var sales = Sales(invoice);
        Detach(db, item);
        CaseState.Sync(sales);
        return fromCase ? $"'{name}' is off the draft and back among the case's lines to invoice."
            : period ? $"'{name}' is off the draft - this period of the subscription is not billed."
            : $"'{name}' removed.";
    }

    public static OutgoingInvoiceItem AddItem(AppDatabase db, OutgoingInvoice invoice, Service service, string name, decimal quantity, decimal unitPrice,
        decimal discountPercent, UnitOfMeasure unit, string description)
    {
        var why = WhyNot(invoice);
        if (why != null) throw new BusinessException(why);
        var sale = Sales(invoice).FirstOrDefault(s => s != null)
            ?? throw new BusinessException(App.Translations.MsgCaseDraftNoCase);
        if (CaseLines.IsSubscriptionService(service))
            throw new BusinessException(App.Translations.MsgCaseSubscriptionOnCase);
        var line = CaseLines.Add(db, sale, service, name, quantity, unitPrice, discountPercent, unit, description, live: false);
        ServiceManagementService.AddLinesTo(db, invoice, line.Order, new List<SalesOrderItem> { line });
        invoice.DateModified = DateTime.Now;
        CaseState.Sync(sale);
        return line.OutgoingInvoiceItem;
    }

    public static List<OutgoingInvoice> OtherDrafts(AppDatabase db, OutgoingInvoice invoice)
    {
        if (!IsWorkingDraft(invoice) || invoice.DeliveryNote != null)
            return new List<OutgoingInvoice>();
        var customers = invoice.SaleInvoiceBridges.Select(b => b.Sale?.Customer).Where(c => c != null).Select(c => c.Id).Distinct().ToList();
        if (customers.Count == 0)
            return new List<OutgoingInvoice>();
        var saleIds = db.SaleSet.Where(s => customers.Contains(s.Customer.Id)).Select(s => s.Id).ToList();
        return db.SaleInvoiceBridgeSet
            .Where(b => saleIds.Contains(b.Sale.Id) && b.OutgoingInvoice.Status == OutgoingInvoiceStatus.DRAFT && b.OutgoingInvoice.Id != invoice.Id)
            .Select(b => b.OutgoingInvoice).ToList().Distinct()
            .Where(i => IsWorkingDraft(i) && i.DeliveryNote == null && (i.Currency?.Id ?? Guid.Empty) == (invoice.Currency?.Id ?? Guid.Empty) && (i.Tenant?.Id ?? Guid.Empty) == (invoice.Tenant?.Id ?? Guid.Empty))
            .ToList();
    }

    public static bool CanMerge(AppDatabase db, OutgoingInvoice invoice) => OtherDrafts(db, invoice).Count > 0;

    [ThreadStatic] private static Guid? emptiedDraft;

    public static bool CancelsEmptiedDraft(OutgoingInvoice invoice) => invoice != null && emptiedDraft == invoice.Id;

    private static void CancelEmpty(OutgoingInvoice draft)
    {
        emptiedDraft = draft.Id;
        try { draft.Status = OutgoingInvoiceStatus.CANCELLED; MarkCancelled(draft); }
        finally { emptiedDraft = null; }
    }

    public sealed class Removed
    {
        internal readonly HashSet<Guid> Items = new HashSet<Guid>();
        internal readonly Dictionary<Guid, OutgoingInvoice> Drafts = new Dictionary<Guid, OutgoingInvoice>();
    }

    public static void Detach(AppDatabase db, OutgoingInvoiceItem item, Removed removed)
    {
        removed.Items.Add(item.Id);
        if (item.Invoice != null) removed.Drafts[item.Invoice.Id] = item.Invoice;
        Detach(db, item);
    }

    public static void CancelEmptied(Removed removed)
    {
        var emptied = removed.Drafts.Values.Where(d => IsWorkingDraft(d) && d.Items.All(i => removed.Items.Contains(i.Id))).ToList();
        foreach (var draft in emptied)
        {
            CancelEmpty(draft);
            App.Log.Info($"[Invoicing] draft {draft.Number} left without a line by a delete and cancelled.");
        }
        CaseState.Sync(emptied.SelectMany(Sales).ToList());
    }

    public static string Merge(AppDatabase db, OutgoingInvoice invoice)
    {
        var why = WhyNot(invoice);
        if (why != null) throw new BusinessException(why);
        var others = OtherDrafts(db, invoice);
        if (others.Count == 0)
            throw new BusinessException(App.Translations.MsgCaseNoOtherDraft);
        var moved = others.Sum(other => MergeInto(db, invoice, other));
        invoice.DateModified = DateTime.Now;
        CaseState.Sync(Sales(invoice).Concat(others.SelectMany(Sales)).ToList());
        return string.Format(App.Translations.MsgCaseDraftsMerged, moved, others.Count);
    }

    private static int MergeInto(AppDatabase db, OutgoingInvoice invoice, OutgoingInvoice other)
    {
        var items = other.Items.ToList();
        foreach (var item in items)
            MoveTo(db, item, invoice);
        foreach (var order in db.SalesOrderSet.Where(o => o.OutgoingInvoice == other).ToList())
        {
            order.OutgoingInvoice = invoice;
            Scope.SetByProcess(order, "OutgoingInvoice");
        }
        foreach (var sale in other.SaleInvoiceBridges.Select(b => b.Sale).ToList())
            ServiceManagementService.Bridge(db, invoice, sale);
        if (other.DueDate > invoice.DueDate) invoice.DueDate = other.DueDate;

        CancelEmpty(other);
        App.Log.Info($"[Invoicing] draft {other.Number} merged into {invoice.Number} and cancelled.");
        return items.Count;
    }
}
