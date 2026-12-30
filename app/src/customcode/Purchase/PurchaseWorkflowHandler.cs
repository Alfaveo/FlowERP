namespace FlowERP;

public class PurchaseWorkflowHandler
{
    public static void OfferToOrder(AppDatabase db, PurchaseOffer offer)
    {
        var newOrder = db.PurchaseOrderSet.Add(new PurchaseOrder
        {
            Status = PurchaseOrderStatus.NEW,
            Offer = offer,
            Purchase = offer.Purchase
        });

        foreach (var item in offer.Items)
        {
            newOrder.Items.Add(new PurchaseOrderItem
            {
                Item = item.Item,
                Name = item.Item.Name,
                Order = newOrder,
                Quantity = item.Quantity,
                UnitPrice = item.UnitPrice,
                UnitOfMeasure = item.UnitOfMeasure
            });
        }
        db.SaveChanges();
        newOrder.Status = PurchaseOrderStatus.CONFIRMED;
    }

    public static void OrderToInvoice(AppDatabase db, PurchaseOrder order) => PurchaseCases.InvoiceFromOrder(db, order);

    public static void InvoiceToDeliveryNote(AppDatabase db, IncomingInvoice incomingInvoice)
    {
        var newDeliveryNote = db.PurchaseDeliveryNoteSet.Add(new PurchaseDeliveryNote
        {
            Invoice = incomingInvoice,
            Order = incomingInvoice.Order,
            Purchase = incomingInvoice.Purchase,
            Status = DeliveryNoteStatus.NEW
        });

        foreach (var item in incomingInvoice.Items)
        {
            var weightUnit = item.Item.WeightUnit ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultWeightUnit);
            newDeliveryNote.Items.Add(new PurchaseDeliveryNoteItem
            {
                DeliveryNote = newDeliveryNote,
                Item = item.Item,
                Name = item.Name,
                Quantity = item.Quantity,
                UnitPrice = item.UnitPrice,
                UnitOfMeasure = item.UnitOfMeasure,
                WeightUnit = weightUnit
            });
        };
    }
    public static void PurchaseEnquiryToPurchaseOffer(AppDatabase db, PurchaseEnquiry enquiry)
    {
        var offer = db.PurchaseOfferSet.Add(new PurchaseOffer
        {
            Purchase = enquiry.Purchase,
            Enquiry = enquiry,
            ValidUntil = DateTime.Now.AddDays(14),
        });

        enquiry.Purchase.Offers.Add(offer);

        foreach (var enquiryItem in enquiry.Items)
        {
            var unitOfMeasureHotFix = enquiryItem.Item.UnitOfMeasure ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument);
            App.Log.Debug("UNIT", unitOfMeasureHotFix.Name);
            App.Log.Debug("Offer", offer == null);

            db.PurchaseOfferItemSet.Add(new PurchaseOfferItem
            {
                PurchaseOffer = offer,
                Item = enquiryItem.Item,
                Name = enquiryItem.Item.Name,
                Quantity = enquiryItem.Quantity,
                UnitPrice = PurchaseCreator.GetBestSupplierPriceForItem(db, enquiry.Tenant ?? enquiry.Purchase?.Tenant, enquiryItem.Item),
                UnitOfMeasure = unitOfMeasureHotFix,
            });
        }
    }
}
