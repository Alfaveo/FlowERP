namespace FlowERP;

using System;
using System.Globalization;
using System.Linq;

public static class SubscriptionOverflow
{

    public static bool IsUsage(SalesSubscription s, OutgoingInvoiceItem item) =>
        s.OverflowService != null && item.Service == s.OverflowService && s.OverflowService != s.Service;

    public static string Describe(SalesSubscription s)
    {
        if (s == null || s.IncludedQuantity <= 0m) return "";
        var unit = s.UnitOfMeasure?.Symbol ?? s.Service?.UnitOfMeasure?.Symbol ?? "";
        return $"Includes {InvoiceDocument.Qty(s.IncludedQuantity)} {unit}".Trim() + (s.OverflowService != null ? $"; above that: {s.OverflowService.Name}" : "") + ".";
    }

    public static (decimal Price, decimal DiscountPercent) PriceOf(AppDatabase db, Sale sale, Customer customer, Service service)
    {
        var rate = sale?.Orders.SelectMany(o => o.Items).Where(i => i.Service != null && i.Service.Id == service.Id && i.UnitPrice != 0m)
            .OrderByDescending(i => i.Order != null ? i.Order.DateCreated : DateTime.MinValue).FirstOrDefault();
        if (rate != null) return (rate.UnitPrice, rate.DiscountPercent);
        var price = PricingQuery.TryServicePrice(db, customer, service, sale?.Currency);
        if (price == null && customer != null)
            App.Log.Warning($"SubscriptionOverflow: no price of {service.Name} for {customer.Company?.Name}");
        return (price ?? 0m, 0m);
    }

    public static string Bill(AppDatabase db, SalesSubscription subscription, decimal used, DateTime periodStart)
    {
        if (subscription == null) throw new BusinessException("No subscription.");
        if (subscription.OverflowService == null) throw new BusinessException($"Subscription {subscription.Name} has no overflow service.");
        var extra = used - subscription.IncludedQuantity;
        if (extra <= 0m)
            return $"{subscription.Name}: {InvoiceDocument.Qty(used)} used of {InvoiceDocument.Qty(subscription.IncludedQuantity)} included - nothing to bill.";

        var suffix = SubscriptionPeriod.Suffix(periodStart, ServiceManagementService.FrequencyOf(subscription));
        var name = $"{subscription.OverflowService.Name} {suffix}".Trim();
        var already = db.OutgoingInvoiceItemSet.Where(i => i.SalesSubscription == subscription && i.Service == subscription.OverflowService).ToList()
            .FirstOrDefault(i => i.Name == name);
        if (already != null)
            return $"{subscription.Name}: the overflow of {suffix} is billed already ({InvoiceDocument.Qty(already.Quantity)} on {already.Invoice?.Number}).";

        var sale = subscription.Sale;
        var customer = subscription.Customer ?? sale?.Customer;
        var (price, discountPercent) = PriceOf(db, sale, customer, subscription.OverflowService);
        var invoice = DraftFor(db, subscription, sale);
        var line = db.OutgoingInvoiceItemSet.Add(new OutgoingInvoiceItem
        {
            Name = name,
            Description = $"{InvoiceDocument.Qty(used)} used, {InvoiceDocument.Qty(subscription.IncludedQuantity)} included in {subscription.Name}",
            Invoice = invoice,
            SalesSubscription = subscription,
            Service = subscription.OverflowService,
            Quantity = extra,
            UnitPrice = price,
            DiscountPercent = discountPercent,
            TaxType = VatRules.For(db, customer?.Company, subscription.OverflowService.TaxType, goods: false),
            UnitOfMeasure = subscription.OverflowService.UnitOfMeasure ?? subscription.UnitOfMeasure,
            ReviewStatus = ReviewStatus.IS_KNOWN,
        });
        invoice.Items.Add(line);
        subscription.InvoiceItems.Add(line);
        App.Log.Info($"SubscriptionOverflow: {subscription.Name} {suffix}: {InvoiceDocument.Qty(extra)} x {price.ToString(CultureInfo.InvariantCulture)} on a draft invoice.");
        return $"{subscription.Name}: {InvoiceDocument.Qty(extra)} above the included {InvoiceDocument.Qty(subscription.IncludedQuantity)} billed as '{name}'.";
    }

    private static OutgoingInvoice DraftFor(AppDatabase db, SalesSubscription subscription, Sale sale)
    {
        var invoice = ServiceManagementService.IsMonthlyService(subscription.OverflowService)
            ? ServiceManagementService.MonthlyDraftOf(db, sale, DateTime.Today)
            : ServiceManagementService.OpenDraftOf(db, sale);
        if (invoice == null)
            return ServiceManagementService.NewDraft(db, sale, subscription.Tenant);
        ServiceManagementService.Bridge(db, invoice, sale);
        return invoice;
    }
}
