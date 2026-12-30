namespace FlowERP;

using System;

public static class FinanceLinks
{
    public static FinanceView On(string page) => new FinanceView { Name = page ?? "" };

    public static string UrlOf(FinanceEntry e) => e == null ? ""
        : UrlOf(e.Id, e.OutgoingInvoice?.Id, e.IncomingInvoice?.Id, e.SalesOrder?.Id, e.Subscription?.Id, e.PlanItem?.Id);

    public static string UrlOf(Guid entry, Guid? outgoingInvoice, Guid? incomingInvoice, Guid? salesOrder, Guid? subscription, Guid? planItem) => Fin.Relative(
        outgoingInvoice is Guid o ? App.Urls.Pages.Outgoing_Invoice_detail.Generate(o)
        : incomingInvoice is Guid i ? App.Urls.Pages.Incoming_Invoice_detail.Generate(i)
        : salesOrder is Guid s ? App.Urls.Pages.Sales_Order_detail.Generate(s)
        : subscription is Guid u ? App.Urls.Pages.Sales_Subscription_detail.Generate(u)
        : planItem is Guid p ? App.Urls.Pages.Finance_Item_detail.Generate(p)
        : App.Urls.Pages.Finance_Entry_detail.Generate(entry));

    public static string ItemCell(string name, Guid entry, Guid? outgoingInvoice, Guid? incomingInvoice, Guid? salesOrder, Guid? subscription, Guid? planItem)
    {
        var text = FinanceForecast.RowName(name).Replace('\r', ' ').Replace('\n', ' ').Trim();
        return "[" + ActivityInbox.Md(text.Length > 0 ? text : "-") + "](<" + UrlOf(entry, outgoingInvoice, incomingInvoice, salesOrder, subscription, planItem) + ">)";
    }
}
