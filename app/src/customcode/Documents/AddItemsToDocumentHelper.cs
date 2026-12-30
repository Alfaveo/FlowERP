namespace FlowERP;

public static class AddItemsToDocumentHelper
{

    public static void AddItems(AppDatabase db, SalesEnquiry enquiry, IEnumerable<Item> items)
    {
        GoodsSales.Require(items.Any(), GoodsSales.Sells(enquiry?.Tenant, enquiry?.Sale), $"enquiry {enquiry?.Number}");
        Add(db, db.SalesEnquiryItemSet, items, item => 0, item => new SalesEnquiryItem { Enquiry = enquiry, Item = item, Name = item.Name });
    }

    public static void AddItems(AppDatabase db, SalesOffer offer, IEnumerable<Item> items)
    {
        GoodsSales.Require(items.Any(), GoodsSales.Sells(offer), $"offer {offer?.Number}");
        AddPriced(db, db.SalesOfferItemSet, items,
            item => PricingQuery.GetItemPriceWithSource(db, offer.Sale.Customer, item, offer.Currency ?? offer.Sale?.Currency),
            (item, p) => new SalesOfferItem { Offer = offer, Item = item, Name = item.Name, ListPrice = p.ListPrice, PriceSource = p.Source ?? string.Empty });
    }

    public static void AddServices(AppDatabase db, SalesOffer offer, IEnumerable<Service> services) =>
        AddPriced(db, db.SalesOfferItemSet, services,
            service => PricingQuery.GetServicePriceWithSource(db, offer.Sale.Customer, service, offer.Currency ?? offer.Sale?.Currency),
            (service, p) => new SalesOfferItem { Offer = offer, Service = service, Name = service.Name, ListPrice = p.ListPrice, PriceSource = p.Source ?? string.Empty });

    public static void AddItems(AppDatabase db, SalesOrder order, IEnumerable<Item> items)
    {
        GoodsSales.Require(items.Any(), GoodsSales.Sells(order), $"order {order?.Number}");
        AddPriced(db, db.SalesOrderItemSet, items,
            item => PricingQuery.GetItemPriceWithSource(db, order.Sale.Customer, item, order.Currency ?? order.Sale?.Currency),
            (item, p) => new SalesOrderItem { Order = order, Item = item, Name = item.Name, ListPrice = p.ListPrice, PriceSource = p.Source ?? string.Empty });
    }

    public static void AddServices(AppDatabase db, SalesOrder order, IEnumerable<Service> services) =>
        AddPriced(db, db.SalesOrderItemSet, services,
            service => PricingQuery.GetServicePriceWithSource(db, order.Sale.Customer, service, order.Currency ?? order.Sale?.Currency),
            (service, p) => new SalesOrderItem { Order = order, Service = service, Name = service.Name, ListPrice = p.ListPrice, PriceSource = p.Source ?? string.Empty });

    public static void AddItems(AppDatabase db, OutgoingInvoice invoice, IEnumerable<Item> items)
    {
        GoodsSales.Require(items.Any(), GoodsSales.Sells(invoice?.Tenant, null), $"invoice {invoice?.Number}");
        var customer = invoice?.SaleInvoiceBridges.FirstOrDefault()?.Sale?.Customer;
        Add(db, db.OutgoingInvoiceItemSet, items,
            item => PricingQuery.GetItemPriceAndDiscountValues(db, customer, item, invoice?.Currency).price,
            item => new OutgoingInvoiceItem
            {
                Invoice = invoice, Item = item, Name = item.Name,

                TaxType = VatRules.For(db, customer?.Company, item.TaxType, goods: true),
            });
    }

    public static void AddItems(AppDatabase db, PurchaseEnquiry enquiry, IEnumerable<Item> items) =>
        Add(db, db.PurchaseEnquiryItemSet, items, item => PurchaseCreator.GetBestSupplierPriceForItem(db, enquiry.Tenant ?? enquiry.Purchase?.Tenant, item),
            item => new PurchaseEnquiryItem { Enquiry = enquiry, Item = item, Name = item.Name });

    public static void AddItems(AppDatabase db, PurchaseOrder order, IEnumerable<Item> items) =>
        Add(db, db.PurchaseOrderItemSet, items, item => PurchaseCreator.GetBestSupplierPriceForItem(db, order.Tenant ?? order.Purchase?.Tenant, item),
            item => new PurchaseOrderItem { Order = order, Item = item, Name = item.Name });

    private static void Add<TProduct, TLine>(AppDatabase db, IEntityTable<TLine> lines, IEnumerable<TProduct> products, Func<TProduct, decimal> priceOf,
        Func<TProduct, TLine> lineOf)
        where TLine : class, IBusinessDocumentItem, new()
    {
        foreach (var product in products)
        {
            var price = priceOf(product);
            var line = lineOf(product);
            line.Quantity = 1;
            line.UnitPrice = price;
            line.UnitOfMeasure = db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument) ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.Symbol.ToLower() == "ks");
            lines.Add(line);
        }
    }

    private static void AddPriced<TProduct, TLine>(AppDatabase db, IEntityTable<TLine> lines, IEnumerable<TProduct> products,
        Func<TProduct, (decimal Price, decimal? ListPrice, string Source)> priceOf,
        Func<TProduct, (decimal Price, decimal? ListPrice, string Source), TLine> lineOf)
        where TLine : class, IBusinessDocumentItem, new()
    {
        foreach (var product in products)
        {
            var priced = priceOf(product);
            var line = lineOf(product, priced);
            line.Quantity = 1;
            line.UnitPrice = priced.Price;
            line.UnitOfMeasure = db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument) ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.Symbol.ToLower() == "ks");
            lines.Add(line);
        }
    }

    public static void MergeInvoiceLines(AppDatabase db, IQueryable<OutgoingInvoiceItem> lines)
    {
        foreach (var group in lines.Where(l => l.Item != null).ToList()
            .GroupBy(l => (l.Item.Id, l.UnitPrice, l.DiscountPercent, Rate: l.TaxType?.Code, Unit: l.UnitOfMeasure?.Id)))
        {
            if (!KeepsAmounts(db, group.ToList())) continue;
            var first = group.First();
            foreach (var duplicate in group.Skip(1))
            {
                first.Quantity += duplicate.Quantity;
                if (!string.IsNullOrEmpty(duplicate.Description))
                {
                    var notes = first.Description ?? "";
                    var note = duplicate.Description.Trim();
                    if (!notes.Contains(note)) first.Description = notes == "" ? note : $"{notes}; {note}";
                }
                db.OutgoingInvoiceItemSet.Delete(duplicate);
            }
        }
    }

    private static bool KeepsAmounts(AppDatabase db, List<OutgoingInvoiceItem> group)
    {
        if (group.Count < 2) return true;
        var rates = group.Select(l => InvoiceDocument.VatRateOf(db, l)).Distinct().ToList();
        if (rates.Count != 1) return false;
        var rate = rates[0];
        var first = group[0];
        var nets = group.Select(l => InvoiceAmounts.LineNetRounded(l.Quantity, l.UnitPrice, l.DiscountPercent)).ToList();
        var merged = InvoiceAmounts.LineNetRounded(group.Sum(l => l.Quantity), first.UnitPrice, first.DiscountPercent);
        return merged == nets.Sum() && InvoiceDocument.LineVat(merged, rate) == nets.Sum(n => InvoiceDocument.LineVat(n, rate));
    }
}
