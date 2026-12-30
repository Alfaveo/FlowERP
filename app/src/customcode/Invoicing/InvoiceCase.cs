namespace FlowERP;

using System;
using System.Linq;

public static class InvoiceCase
{

    public static IQueryable<Sale> Targets(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice)
    {
        var customer = FinanceLedger.SaleOf(invoice)?.Customer;
        return customer == null ? db.SaleSet.Where(s => false) : Scope.Of(db, ctx, db.SaleSet).Where(s => s.Customer == customer);
    }

    public static string WhyNot(OutgoingInvoice invoice, Sale target)
    {
        if (invoice == null || target == null)
            return App.Translations.InvoiceMoveNoCase;
        var cases = invoice.SaleInvoiceBridges.Select(b => b.Sale).Where(s => s != null).ToList();
        if (cases.Count == 0 || cases.Any(s => s.Customer?.Id != target.Customer?.Id))
            return App.Translations.InvoiceMoveOtherCustomer;
        var billedElsewhere = invoice.SaleOrders.Any(o => o.Sale != null && o.Sale.Id != target.Id)
            || invoice.Items.Any(l => (l.SalesSubscription?.Sale != null && l.SalesSubscription.Sale.Id != target.Id)
                || l.SalesOrderItems.Any(o => o.Order?.Sale != null && o.Order.Sale.Id != target.Id));
        return billedElsewhere ? App.Translations.InvoiceMoveBilledElsewhere : null;
    }

    public static string Move(AppDatabase db, OutgoingInvoice invoice, Sale target)
    {
        var why = WhyNot(invoice, target);
        if (why != null)
            throw new BusinessException(why);
        var links = db.SaleInvoiceBridgeSet.Where(b => b.OutgoingInvoice == invoice).ToList();
        var keep = links.FirstOrDefault(b => b.Sale != null && b.Sale.Id == target.Id);
        var touched = links.Select(b => b.Sale).Where(s => s != null).Append(target).Distinct().ToList();
        foreach (var link in links.Where(b => b != keep))
            db.SaleInvoiceBridgeSet.Delete(link);
        if (keep == null)
            db.SaleInvoiceBridgeSet.Add(new SaleInvoiceBridge { OutgoingInvoice = invoice, Sale = target });
        foreach (var sale in touched)
            sale.DateModified = DateTime.Now;
        return $"Invoice {invoice.Number} moved to the case {target.RunningNumber} ({links.Count} link(s) before)";
    }
}
