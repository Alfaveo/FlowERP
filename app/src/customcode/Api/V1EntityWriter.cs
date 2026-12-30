namespace FlowERP;

using System.Collections.Generic;
using System.Linq;
using lib = Alfaveo.FlowErp.Client;

public class V1EntityWriter
{

    public sealed class SavedPriceList
    {
        public CustomerServicePriceList PriceList { get; set; }
        public List<CustomerServicePriceListItem> Rows { get; set; }
        public List<Customer> AttachedCustomers { get; set; }
    }

    public static SalesOffer SaveNewOffer(
        AppDatabase db,
        V1RequestMapper.MappedOffer mappedOffer,
        SalesOfferStatus requestedStatus)
    {

        var tenant = TenantContext.Current(db);
        if (mappedOffer.SaleToCreate != null)
        {
            mappedOffer.SaleToCreate.Tenant ??= tenant;
            db.SaleSet.Add(mappedOffer.SaleToCreate);
        }
        mappedOffer.Offer.Tenant ??= mappedOffer.Offer.Sale?.Tenant ?? tenant;

        var persistedOffer = db.SalesOfferSet.Add(mappedOffer.Offer);

        foreach (var offerItem in mappedOffer.OfferItems)
        {
            persistedOffer.Items.Add(offerItem);
        }

        db.SaveChanges();

        persistedOffer.Status = requestedStatus;

        return persistedOffer;
    }

    public static SalesOrder SaveNewOrder(
        AppDatabase db,
        V1RequestMapper.MappedOrder mappedOrder,
        SalesOrderStatus requestedStatus)
    {

        if (requestedStatus != null && !CreatableStatuses.Contains(requestedStatus.Code))
            throw new BusinessException(
                $"The order cannot be created {requestedStatus.Code}: a new order is NEW and moves on to {string.Join(", ", CreatableStatuses.Where(c => c != SalesOrderStatus.NEW.Code))} only.");

        var tenant = TenantContext.Current(db);
        if (mappedOrder.SaleToCreate != null)
        {
            mappedOrder.SaleToCreate.Tenant ??= tenant;
            db.SaleSet.Add(mappedOrder.SaleToCreate);
        }
        mappedOrder.Order.Tenant ??= mappedOrder.Order.Sale?.Tenant ?? tenant;

        var persistedOrder = db.SalesOrderSet.Add(mappedOrder.Order);

        foreach (var orderItem in mappedOrder.OrderItems)
        {
            persistedOrder.Items.Add(orderItem);
        }

        db.SaveChanges();

        RefuseUnreachableStatus(persistedOrder, requestedStatus);
        persistedOrder.Status = requestedStatus;

        return persistedOrder;
    }

    public static void MoveOnNewOrder(SalesOrder existingOrder, SalesOrderStatus requestedStatus)
    {
        RefuseUnreachableStatus(existingOrder, requestedStatus);
        ApplyOrderStatus(existingOrder, requestedStatus);
    }

    public static readonly string[] CreatableStatuses = { "NEW", "CONFIRMED", "AWAITING_STOCK", "CANCELLED", "DECLINED" };

    private static void RefuseUnreachableStatus(SalesOrder order, SalesOrderStatus requestedStatus)
    {
        if (requestedStatus == null || requestedStatus == order.Status)
            return;
        if (!order.CanChangeState(requestedStatus))
            throw new BusinessException(
                $"The order cannot be created {requestedStatus.Code}: it is created {order.Status?.Code} and cannot move to {requestedStatus.Code} (no such transition, or the token's role may not make it).");
    }

    public static void ApplyOfferStatus(SalesOffer offerToUpdate, SalesOfferStatus requestedStatus)
    {

        if (requestedStatus == SalesOfferStatus.CONFIRMED && offerToUpdate.Status != requestedStatus)
            GoodsSales.RequireForOffer(offerToUpdate);
        offerToUpdate.Status = requestedStatus;
    }

    public static void ApplyOrderStatus(SalesOrder orderToUpdate, SalesOrderStatus requestedStatus)
    {
        App.Log.Info(
            $"Partner moved order {orderToUpdate.Number} from {orderToUpdate.Status?.Code} to {requestedStatus?.Code}");

        if ((requestedStatus == SalesOrderStatus.CONFIRMED || requestedStatus == SalesOrderStatus.AWAITING_STOCK) && orderToUpdate.Status != requestedStatus)
            GoodsSales.RequireForOrder(orderToUpdate, requestedStatus == SalesOrderStatus.AWAITING_STOCK);

        orderToUpdate.Status = requestedStatus;
    }

    public static SavedPriceList SaveNewPriceList(
        AppDatabase db,
        CustomerServicePriceList priceListToPersist,
        List<CustomerServicePriceListItem> rowsFromRequest,
        List<Customer> customersFromRequest)
    {
        priceListToPersist.Tenant ??= TenantContext.Current(db);
        var persistedPriceList = db.CustomerServicePriceListSet.Add(priceListToPersist);

        var savedRows = ApplyRequestedRowsToPriceList(db, persistedPriceList, rowsFromRequest, deleteRowsMissingFromRequest: true);
        var attachedCustomers = ApplyRequestedCustomersToPriceList(
            db, persistedPriceList, customersFromRequest, detachCustomersMissingFromRequest: false);

        db.SaveChanges();

        return new SavedPriceList
        {
            PriceList = persistedPriceList,
            Rows = savedRows,
            AttachedCustomers = attachedCustomers,
        };
    }

    public static SavedPriceList OverwritePriceList(
        AppDatabase db,
        CustomerServicePriceList priceListToUpdate,
        List<CustomerServicePriceListItem> rowsFromRequest,
        List<Customer> customersFromRequest,
        bool merge = false)
    {
        var savedRows = ApplyRequestedRowsToPriceList(db, priceListToUpdate, rowsFromRequest, deleteRowsMissingFromRequest: !merge);
        var attachedCustomers = ApplyRequestedCustomersToPriceList(
            db, priceListToUpdate, customersFromRequest, detachCustomersMissingFromRequest: !merge);

        db.SaveChanges();

        return new SavedPriceList
        {
            PriceList = priceListToUpdate,
            Rows = savedRows,
            AttachedCustomers = attachedCustomers,
        };
    }

    private static List<CustomerServicePriceListItem> ApplyRequestedRowsToPriceList(
        AppDatabase db,
        CustomerServicePriceList priceList,
        List<CustomerServicePriceListItem> rowsFromRequest,
        bool deleteRowsMissingFromRequest)
    {

        var rowsBeforeUpdate = priceList.Items == null
            ? new List<CustomerServicePriceListItem>()
            : priceList.Items.ToList();

        var rowsInRequest = new List<CustomerServicePriceListItem>();

        foreach (var rowFromRequest in rowsFromRequest)
        {
            var serviceToPrice = rowFromRequest.Service;

            var rowToUpdate = rowsBeforeUpdate.FirstOrDefault(
                row => row.Service != null && row.Service.Id == serviceToPrice.Id);

            if (rowToUpdate == null)
            {

                rowFromRequest.PriceList = priceList;
                priceList.Items.Add(rowFromRequest);
                App.Log.Debug("price-list-row-added", serviceToPrice.Name);

                rowsInRequest.Add(rowFromRequest);
                continue;
            }

            V1RequestMapper.CopyRowValuesOntoEntity(rowFromRequest, rowToUpdate);
            rowsInRequest.Add(rowToUpdate);
        }

        if (!deleteRowsMissingFromRequest)
        {
            return rowsInRequest;
        }

        foreach (var rowNoLongerInRequest in rowsBeforeUpdate.Where(row => !rowsInRequest.Contains(row)).ToList())
        {
            App.Log.Info(
                $"Price list '{priceList.Name}': dropping '{rowNoLongerInRequest.Name}': its service is not in items[].");

            db.CustomerServicePriceListItemSet.Delete(rowNoLongerInRequest);
        }

        return rowsInRequest;
    }

    private static List<Customer> ApplyRequestedCustomersToPriceList(
        AppDatabase db,
        CustomerServicePriceList priceList,
        List<Customer> customersFromRequest,
        bool detachCustomersMissingFromRequest)
    {

        var customersBeforeUpdate = detachCustomersMissingFromRequest && priceList.Customers != null
            ? priceList.Customers.ToList().Where(c => Scope.CanRead(db, c.Company)).ToList()
            : new List<Customer>();

        var attachedCustomers = new List<Customer>();

        foreach (var customerFromRequest in customersFromRequest)
        {
            var previousPriceList = customerFromRequest.ServicePriceList;
            if (previousPriceList != null && previousPriceList.Id != priceList.Id)
            {
                App.Log.Info(
                    $"Customer '{customerFromRequest.Company?.Name}' moves from price list '{previousPriceList.Name}' to '{priceList.Name}'.");
            }

            customerFromRequest.ServicePriceList = priceList;

            if (!customersBeforeUpdate.Any(c => c.Id == customerFromRequest.Id))
            {
                priceList.Customers.Add(customerFromRequest);
            }

            attachedCustomers.Add(customerFromRequest);
        }

        var customerIdsInRequest = attachedCustomers.Select(c => c.Id).ToList();

        foreach (var customerNoLongerInRequest in
            customersBeforeUpdate.Where(c => !customerIdsInRequest.Contains(c.Id)).ToList())
        {
            App.Log.Info(
                $"Price list '{priceList.Name}': detaching '{customerNoLongerInRequest.Company?.Name}': not in companies[].");

            customerNoLongerInRequest.ServicePriceList = null;
            priceList.Customers.Remove(customerNoLongerInRequest);
        }

        return attachedCustomers;
    }
}
