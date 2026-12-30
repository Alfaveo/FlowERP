namespace FlowERP;

using System.Reflection;

public class DocumentCloner
{
    public static PurchaseOrder OrderNewVersionGenerate(AppDatabase db, PurchaseOrder oldOrder)
    {
        if (oldOrder.StockReceipt != null) oldOrder.StockReceipt.Status = WarehouseDocumentStatus.CANCELED;

        var newOrder = db.PurchaseOrderSet.Add(new PurchaseOrder
        {
            RequiredDate = oldOrder.RequiredDate,
            Status = PurchaseOrderStatus.NEW,
            Purchase = oldOrder.Purchase,
            Invoices = oldOrder.Invoices,
            Offer = oldOrder.Offer,
        });

        CopyPrimitiveAttributes<PurchaseOrder>(oldOrder, newOrder);
        CopyOrderItems(db, oldOrder, newOrder);

        return newOrder;
    }

    private static void CopyOrderItems(AppDatabase db, PurchaseOrder oldOrder, PurchaseOrder newOrder)
    {
        foreach (var item in oldOrder.Items)
        {
            var newItem = new PurchaseOrderItem
            {
                Order = newOrder,
                Item = item.Item,
            };

            CopyPrimitiveAttributes<PurchaseOrderItem>(item, newItem);

            db.PurchaseOrderItemSet.Add(newItem);
        }
    }

    private static void CopyPrimitiveAttributes<T>(T source, T target)
    {
        foreach (PropertyInfo property in typeof(T).GetProperties())
        {
            if (property.CanRead && property.CanWrite)
            {
                if (property.PropertyType.IsPrimitive || property.PropertyType == typeof(string) || property.PropertyType == typeof(decimal))
                {
                    var value = property.GetValue(source, null);
                    property.SetValue(target, value, null);
                }
            }
        }
    }
}
