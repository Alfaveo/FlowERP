namespace FlowERP;

public class SaleWorkflowHandler
{
    public static void EnquiryToOffer(AppDatabase db, SalesEnquiry enquiry)
    {
        if (!enquiry.Items.Any())
            Refuse("Cannot create offer. The enquiry has no items.");

        if (enquiry.Offers.Any(o => o.Status != SalesOfferStatus.CANCELLED && o.Status != SalesOfferStatus.EXPIRED))
            Refuse("There already is an active offer for this enquiry.");

        GoodsSales.Require(enquiry.Items.Any(i => i.Item != null), GoodsSales.Sells(enquiry.Tenant, enquiry.Sale), $"enquiry {enquiry.Number}");

        var currency = enquiry.Sale.Currency;
        var pricedItems = new List<(SalesEnquiryItem EnquiryItem, decimal Price, decimal? ListPrice, string Source)>();
        var zeroPriced = new List<string>();
        foreach (var enquiryItem in enquiry.Items)
        {
            var priced = PricingQuery.GetItemPriceWithSource(db, enquiry.Sale.Customer, enquiryItem.Item, currency, quantity: enquiryItem.Quantity);
            if (priced.Price <= 0m)
                zeroPriced.Add(enquiryItem.Name ?? enquiryItem.Item?.Name ?? "");
            pricedItems.Add((enquiryItem, priced.Price, priced.ListPrice, priced.Source));
        }
        if (zeroPriced.Any())
            Refuse($"Cannot create offer. The following items do not have a price in pricelist: {string.Join(", ", zeroPriced)}, Customer: {enquiry.Sale.Customer.Company.Name}");

        var settings = InvoicingSettingsQuery.GetApplicableInvoicingSettings(db, enquiry.Sale);
        var offer = db.SalesOfferSet.Add(new SalesOffer
        {

            Sale = enquiry.Sale,
            Enquiry = enquiry,

            Currency = enquiry.Sale.Currency,
            ValidUntil = DateTime.Today.AddDays(settings?.StandardLeadTimesDays ?? 14),
        });
        foreach (var (enquiryItem, unitPrice, listPrice, source) in pricedItems)
        {
            var offerItem = db.SalesOfferItemSet.Add(new SalesOfferItem
            {
                Offer = offer,
                Item = enquiryItem.Item,
                EnquiryItem = enquiryItem,
                Name = enquiryItem.Name,
                Quantity = enquiryItem.Quantity,
                UnitPrice = unitPrice,
                ListPrice = listPrice,
                PriceSource = source ?? string.Empty,
                UnitOfMeasure = enquiryItem.UnitOfMeasure ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument)
            });
            enquiryItem.OfferItems.Add(offerItem);
        }
        enquiry.Offers.Add(offer);
    }

    private static void Refuse(string message)
    {
        App.Log.Error(message);
        throw new BusinessException(message);
    }

    public static void ConfirmOffer(AppDatabase db, SalesOffer salesOffer)
    {
        GoodsSales.RequireForOffer(salesOffer);
        var order = OfferToOrder(db, salesOffer);

        PartnerEvents.HoldConfirmation(salesOffer);
        var allItemsAvailable = salesOffer.Items.Where(i => i.Item != null).All(i => i.Item.InventoryItems.Sum(ii => ii.QuantityAvailable) >= i.Quantity);
        order.Status = allItemsAvailable ? SalesOrderStatus.CONFIRMED : SalesOrderStatus.AWAITING_STOCK;
    }

    public static SalesOrder OfferToOrder(AppDatabase db, SalesOffer offer)
    {

        using var origin = Origins.As(Origin.RULE, Origins.OrderFromOffer);

        var settings = InvoicingSettingsQuery.GetApplicableInvoicingSettings(db, offer.Sale);
        if (offer.Sale == null)
            throw new BusinessException("NULL SALE");
        var tenant = offer.Tenant ?? offer.Sale.Tenant;
        SalesOrder order;
        using (tenant != null ? TenantContext.ForStamp(tenant) : null)
        {
            order = db.SalesOrderSet.Add(new SalesOrder
            {

                Tenant = tenant,
                TenantCode = tenant?.Code ?? string.Empty,
                Sale = offer.Sale,
                Offer = offer,

                Currency = offer.Sale.Currency,
                Status = SalesOrderStatus.NEW,
                RequiredDate = settings == null ? null : DateTime.Today.AddDays(settings.StandardDeliveryTimeDays),

                CrmId = string.IsNullOrWhiteSpace(offer.CrmId) ? string.Empty : offer.CrmId + ":order",
                InvoiceOnCompletion = offer.InvoiceOnCompletion,
            });
        }
        foreach (var offerItem in offer.Items)
        {
            var orderItem = db.SalesOrderItemSet.Add(new SalesOrderItem
            {
                Order = order,
                Name = offerItem.Name,
                Description = offerItem.Description ?? string.Empty,
                Quantity = offerItem.Quantity,
                Item = offerItem.Item,

                Service = offerItem.Service,
                UnitPrice = offerItem.UnitPrice,
                DiscountPercent = offerItem.DiscountPercent,
                ListPrice = offerItem.ListPrice,
                PriceSource = offerItem.PriceSource ?? string.Empty,
                CrmId = offerItem.CrmId ?? string.Empty,
                Delivery = offerItem.Delivery ?? string.Empty,
                OfferItem = offerItem,
                UnitOfMeasure = offerItem.UnitOfMeasure ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument)
            });
            offerItem.OrderItems.Add(orderItem);

            order.Items.Add(orderItem);
        }
        offer.Orders.Add(order);
        return order;
    }

    public static void IssueToDeliveryNote(AppDatabase db, StockIssue issue)
    {
        var sale = issue.Order?.Sale;
        if (sale == null) return;
        var tenant = sale.Tenant;
        SalesDeliveryNote newDeliveryNote;
        using (tenant != null ? TenantContext.ForStamp(tenant) : null)
        {
            newDeliveryNote = db.SalesDeliveryNoteSet.Add(new SalesDeliveryNote
            {
                Tenant = tenant,
                TenantCode = tenant?.Code ?? string.Empty,
                Sale = sale,
                StockIssue = issue,
            });
        }
        foreach (var item in issue.Items)
        {
            var newDlItem = db.SalesDeliveryNoteItemSet.Add(new SalesDeliveryNoteItem
            {
                DeliveryNote = newDeliveryNote,
                Item = item.Item,
                Name = item.Name,
                Quantity = item.Quantity,
                UnitPrice = item.SalesOrderItem.UnitPrice,

                DiscountPercent = item.SalesOrderItem.DiscountPercent,
                UnitOfMeasure = item.SalesOrderItem.UnitOfMeasure ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument),
                WeightUnit = item.Item.WeightUnit ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultWeightUnit),
                Weight = item.Item.Weight
            });
            newDeliveryNote.Items.Add(newDlItem);
            item.DeliveryNoteItems.Add(newDlItem);
        }
        db.SaveChanges();
        DeliveryNoteToInvoice(db, newDeliveryNote);
    }

    private static void DeliveryNoteToInvoice(AppDatabase db, SalesDeliveryNote deliveryNote)
    {
        if (deliveryNote.Sale == null) return;

        var newOutgoingInvoice = ServiceManagementService.NewDraft(db, deliveryNote.Sale, null, taxPointToday: false);
        newOutgoingInvoice.DeliveryNote = deliveryNote;
        var delivered = Fin.RealOrNull(deliveryNote.DateCreated);
        if (delivered != null)
            newOutgoingInvoice.TaxPointDate = delivered.Value;
        foreach (var item in deliveryNote.Items)
        {
            var newInvoiceItem = db.OutgoingInvoiceItemSet.Add(new OutgoingInvoiceItem
            {
                DeliveryNoteItem = item,
                Name = item.Item.Name,
                Item = item.Item,
                Invoice = newOutgoingInvoice,
                Quantity = item.Quantity,
                UnitPrice = item.UnitPrice,
                DiscountPercent = item.DiscountPercent,

                TaxType = VatRules.For(db, deliveryNote.Sale.Customer?.Company, item.Item.TaxType, goods: true),
                UnitOfMeasure = item.UnitOfMeasure ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument)
            });
            item.InvoiceItems.Add(newInvoiceItem);
        }
        db.SaveChanges();
    }

    public static void UpdateSaleStatus(Sale sale)
    {
        if (CaseState.Handles(sale))
        {
            CaseState.Sync(sale);
            return;
        }
        var target = DocumentsTarget(GetLowestInvoiceStatus(sale), GetLowestDeliveryNoteStatus(sale), GetLowestOrderStatus(sale), GetLowestOfferStatus(sale), sale.Enquiries.Any());
        if (target == null)
            return;
        SaleOrderEvents.Move(sale, target);
    }

    private static SaleStatus DocumentsTarget(OutgoingInvoiceStatus invoice, DeliveryNoteStatus delivery, SalesOrderStatus order, SalesOfferStatus offer, bool enquiries)
    {
        var paid = invoice == OutgoingInvoiceStatus.PAID;
        var sent = invoice == OutgoingInvoiceStatus.ISSUED || invoice == OutgoingInvoiceStatus.OVERDUE;
        var delivered = delivery == DeliveryNoteStatus.DELIVERED;
        var inTransit = delivery == DeliveryNoteStatus.IN_TRANSIT;
        var processed = order == SalesOrderStatus.PROCESSED;
        if (processed && paid)
            return delivered ? SaleStatus.DONE : SaleStatus.PAID;
        if (processed && delivered)
            return SaleStatus.DELIVERED;
        if (processed && inTransit && sent)
            return SaleStatus.IN_TRANSIT_INVOICED;
        if (processed && inTransit && invoice == OutgoingInvoiceStatus.DRAFT)
            return SaleStatus.IN_TRANSIT;
        if (sent && !delivered && !processed)
            return SaleStatus.INVOICED;
        if (order == SalesOrderStatus.CONFIRMED)
            return SaleStatus.ORDER_READY;
        if (order == SalesOrderStatus.AWAITING_STOCK)
            return SaleStatus.PREPARING_ORDER;
        if (offer == SalesOfferStatus.SENT)
            return SaleStatus.OFFER_SENT;
        if (offer == SalesOfferStatus.DECLINED)
            return SaleStatus.OFFER_DECLINED;
        return enquiries ? SaleStatus.ENQUIRY : null;
    }

    private static readonly OutgoingInvoiceStatus[] InvoiceStatusPriority =
    [
        OutgoingInvoiceStatus.DRAFT,
        OutgoingInvoiceStatus.ISSUED,
        OutgoingInvoiceStatus.OVERDUE,
        OutgoingInvoiceStatus.PAID
    ];
    private static OutgoingInvoiceStatus GetLowestInvoiceStatus(Sale sale) =>
        InvoiceStatusPriority.FirstOrDefault(s => sale.SaleInvoiceBridges.Select(i => i.OutgoingInvoice).Any(i => i.Status == s));

    private static readonly DeliveryNoteStatus[] DeliveryNoteStatusPriority =
    [
        DeliveryNoteStatus.NEW,
        DeliveryNoteStatus.IN_TRANSIT,
        DeliveryNoteStatus.DELIVERED
    ];
    private static DeliveryNoteStatus GetLowestDeliveryNoteStatus(Sale sale) =>
        DeliveryNoteStatusPriority.FirstOrDefault(s => sale.DeliveryNotes.Any(dn => dn.Status == s));

    private static readonly SalesOrderStatus[] OrderStatusPriority =
    [
        SalesOrderStatus.NEW,
        SalesOrderStatus.AWAITING_STOCK,
        SalesOrderStatus.CONFIRMED,
        SalesOrderStatus.PROCESSED
    ];
    private static SalesOrderStatus GetLowestOrderStatus(Sale sale) =>
        OrderStatusPriority.FirstOrDefault(s => sale.Orders.Any(o => o.Status == s));

    private static readonly SalesOfferStatus[] OfferStatusPriority =
    [
        SalesOfferStatus.NEW,
        SalesOfferStatus.SENT,
        SalesOfferStatus.DECLINED,
        SalesOfferStatus.CONFIRMED
    ];
    private static SalesOfferStatus GetLowestOfferStatus(Sale sale) =>
        OfferStatusPriority.FirstOrDefault(s => sale.Offers.Any(o => o.Status == s));
}
