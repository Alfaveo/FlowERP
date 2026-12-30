namespace FlowERP;

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using lib = Alfaveo.FlowErp.Client;

public class V1RequestMapper
{
    private static readonly JsonSerializerOptions RequestJsonOptions = CreateRequestJsonOptions();

    private static JsonSerializerOptions CreateRequestJsonOptions()
    {
        var options = new JsonSerializerOptions(lib.Serialization.FlowErpJson.Options);
        options.Converters.Insert(0, new EmptyGuidAsNullConverter());
        return options;
    }

    public static T ReadRequestBody<T>(string requestBody)
    {
        if (string.IsNullOrWhiteSpace(requestBody))
        {
            throw new BusinessException("Empty request body.");
        }

        T request;
        try
        {
            request = JsonSerializer.Deserialize<T>(requestBody, RequestJsonOptions);
        }
        catch (JsonException exception)
        {
            throw new BusinessException($"Could not read the {typeof(T).Name} payload: {exception.Message}");
        }

        if (request == null)
        {
            throw new BusinessException($"The {typeof(T).Name} payload read as null.");
        }

        return request;
    }

    public static void RefuseProblems(List<string> problems, string refusal)
    {
        if (problems.Count > 0)
        {
            throw new BusinessException(refusal + " - " + string.Join("; ", problems) + ".");
        }
    }

    public sealed class MappedOffer
    {
        public Sale SaleToCreate { get; set; }
        public SalesOffer Offer { get; set; }
        public List<SalesOfferItem> OfferItems { get; set; }
    }

    public sealed class MappedOrder
    {
        public Sale SaleToCreate { get; set; }
        public SalesOrder Order { get; set; }
        public List<SalesOrderItem> OrderItems { get; set; }
    }

    public static MappedOffer OfferRequestToEntity(
        AppDatabase db,
        lib.Models.SaleDocuments.SaleOffer offerRequest,
        V1EntityResolver.ResolvedSaleDocumentRequest resolvedOfferRequest)
    {
        var saleToCreate = SaleToCreateFor(offerRequest.Sale, resolvedOfferRequest);
        ApplyDeliveryApp(resolvedOfferRequest.ExistingSale ?? saleToCreate, offerRequest.DeliveryApp);

        var offerToPersist = new SalesOffer
        {
            Sale = resolvedOfferRequest.ExistingSale ?? saleToCreate,
            Currency = DocumentCurrency(resolvedOfferRequest.ExistingSale ?? saleToCreate),
            Status = SalesOfferStatus.NEW,
            Name = offerRequest.Name?.Trim() ?? string.Empty,

            Intro = InvoiceDocument.HtmlToText(offerRequest.Intro),
            Note = offerRequest.Note ?? string.Empty,
            Conditions = offerRequest.Conditions ?? string.Empty,
            CrmId = offerRequest.ExternalId?.Trim() ?? string.Empty,
            InvoiceOnCompletion = offerRequest.InvoiceOnCompletion,
        };

        if (offerRequest.ValidUntil.HasValue)
        {
            offerToPersist.ValidUntil = offerRequest.ValidUntil.Value;
        }

        var offerItemsToPersist = new List<SalesOfferItem>();

        if (offerRequest.Items != null)
        {
            for (var lineIndex = 0; lineIndex < offerRequest.Items.Count; lineIndex++)
            {
                var offerItemRequest = offerRequest.Items[lineIndex];
                var resolvedLine = resolvedOfferRequest.Lines[lineIndex];

                var offerItemToPersist = new SalesOfferItem
                {
                    Offer = offerToPersist,
                    Item = resolvedLine.Item,
                    Service = resolvedLine.Service,
                    Name = offerItemRequest.Name ?? resolvedLine.Item?.Name ?? resolvedLine.Service?.Name ?? string.Empty,
                    Description = offerItemRequest.Description ?? string.Empty,
                    Quantity = offerItemRequest.Quantity,
                    UnitPrice = offerItemRequest.UnitPrice,
                    DiscountPercent = offerItemRequest.DiscountPercent,
                    CrmId = offerItemRequest.ExternalId?.Trim() ?? string.Empty,
                    Delivery = DeliveryToEntity(offerItemRequest.Delivery, lineIndex + 1),
                };

                if (resolvedLine.UnitOfMeasure != null)
                {
                    offerItemToPersist.UnitOfMeasure = resolvedLine.UnitOfMeasure;
                }

                var offerSale = resolvedOfferRequest.ExistingSale ?? saleToCreate;
                var offerRate = MakejRates.ForUnpricedLine(db, offerSale?.Customer,
                    MakejRates.IsFromMakej(offerRequest.DeliveryApp ?? offerSale?.DeliveryApp, offerRequest.ExternalId, offerItemRequest.ExternalId),
                    offerItemToPersist.Item, offerItemToPersist.Service, offerItemToPersist.UnitPrice, $"offer line {lineIndex + 1}", offerToPersist.Currency);
                if (offerRate != null)
                {
                    offerItemToPersist.Service = offerRate.Service;
                    offerItemToPersist.UnitPrice = offerRate.Price;
                    offerItemToPersist.UnitOfMeasure = offerItemToPersist.UnitOfMeasure ?? offerRate.Service.UnitOfMeasure;
                    if (string.IsNullOrWhiteSpace(offerItemToPersist.Name)) offerItemToPersist.Name = offerRate.Service.Name ?? string.Empty;
                }

                offerItemToPersist.UnitOfMeasure = LineUnit(offerItemToPersist.UnitOfMeasure, offerItemToPersist.Item, offerItemToPersist.Service, "offer", lineIndex + 1);
                offerItemsToPersist.Add(offerItemToPersist);
            }
        }

        return new MappedOffer
        {
            SaleToCreate = saleToCreate,
            Offer = offerToPersist,
            OfferItems = offerItemsToPersist,
        };
    }

    public static MappedOrder OrderRequestToEntity(
        AppDatabase db,
        lib.Models.SaleDocuments.SaleOrder orderRequest,
        V1EntityResolver.ResolvedSaleDocumentRequest resolvedOrderRequest)
    {
        var saleToCreate = SaleToCreateFor(orderRequest.Sale, resolvedOrderRequest);
        ApplyDeliveryApp(resolvedOrderRequest.ExistingSale ?? saleToCreate, orderRequest.DeliveryApp);

        var orderToPersist = new SalesOrder
        {
            Sale = resolvedOrderRequest.ExistingSale ?? saleToCreate,
            Currency = DocumentCurrency(resolvedOrderRequest.ExistingSale ?? saleToCreate),
            Status = SalesOrderStatus.NEW,
            RequiredDate = orderRequest.RequiredDate,
            CrmId = orderRequest.ExternalId?.Trim() ?? string.Empty,
            InvoiceOnCompletion = orderRequest.InvoiceOnCompletion,
        };

        var orderItemsToPersist = new List<SalesOrderItem>();

        if (orderRequest.Items != null)
        {
            for (var lineIndex = 0; lineIndex < orderRequest.Items.Count; lineIndex++)
            {
                var orderItemRequest = orderRequest.Items[lineIndex];
                var resolvedLine = resolvedOrderRequest.Lines[lineIndex];

                var orderItemToPersist = new SalesOrderItem
                {
                    Order = orderToPersist,
                    Item = resolvedLine.Item,
                    Service = resolvedLine.Service,
                    Name = orderItemRequest.Name ?? resolvedLine.Item?.Name ?? resolvedLine.Service?.Name ?? string.Empty,
                    Description = orderItemRequest.Description ?? string.Empty,
                    Quantity = orderItemRequest.Quantity,
                    UnitPrice = orderItemRequest.UnitPrice,
                    DiscountPercent = orderItemRequest.DiscountPercent,
                    CrmId = orderItemRequest.ExternalId?.Trim() ?? string.Empty,
                    Delivery = DeliveryToEntity(orderItemRequest.Delivery, lineIndex + 1),

                    ValidFrom = orderItemRequest.ValidFrom?.Date,
                    BillingStart = orderItemRequest.BillingStart,
                    LastDayOfMonth = orderItemRequest.LastDayOfMonth == true,
                    ValidTo = orderItemRequest.ValidTo?.Date,
                    BillingFrequency = FrequencyToEntity(orderItemRequest.BillingFrequency),
                };

                if (resolvedLine.UnitOfMeasure != null)
                {
                    orderItemToPersist.UnitOfMeasure = resolvedLine.UnitOfMeasure;
                }

                var orderSale = resolvedOrderRequest.ExistingSale ?? saleToCreate;
                var orderRate = MakejRates.ForUnpricedLine(db, orderSale?.Customer,
                    MakejRates.IsFromMakej(orderRequest.DeliveryApp ?? orderSale?.DeliveryApp, orderRequest.ExternalId, orderItemRequest.ExternalId),
                    orderItemToPersist.Item, orderItemToPersist.Service, orderItemToPersist.UnitPrice, $"order line {lineIndex + 1}", orderToPersist.Currency);
                if (orderRate != null)
                {
                    orderItemToPersist.Service = orderRate.Service;
                    orderItemToPersist.UnitPrice = orderRate.Price;
                    orderItemToPersist.UnitOfMeasure = orderItemToPersist.UnitOfMeasure ?? orderRate.Service.UnitOfMeasure;
                    if (string.IsNullOrWhiteSpace(orderItemToPersist.Name)) orderItemToPersist.Name = orderRate.Service.Name ?? string.Empty;
                }

                orderItemToPersist.UnitOfMeasure = LineUnit(orderItemToPersist.UnitOfMeasure, orderItemToPersist.Item, orderItemToPersist.Service, "order", lineIndex + 1);
                orderItemsToPersist.Add(orderItemToPersist);
            }
        }

        return new MappedOrder
        {
            SaleToCreate = saleToCreate,
            Order = orderToPersist,
            OrderItems = orderItemsToPersist,
        };
    }

    private static UnitOfMeasure LineUnit(UnitOfMeasure requested, Item item, Service service, string what, int lineNumber) =>
        requested ?? item?.UnitOfMeasure ?? service?.UnitOfMeasure
            ?? throw new BusinessException($"{what} line {lineNumber}: no unit of measure - send unitOfMeasure, an itemId or a serviceId.");

    public static CustomerServicePriceList PriceListRequestToEntity(
        lib.Models.PriceLists.CustomerServicePriceList priceListRequest)
    {
        return new CustomerServicePriceList
        {
            Name = priceListRequest.Name,

            ValidFrom = priceListRequest.ValidFrom?.Date,
            ValidTo = priceListRequest.ValidTo?.Date,
        };
    }

    public static void PriceListHeaderOntoEntity(
        lib.Models.PriceLists.CustomerServicePriceList priceListRequest,
        CustomerServicePriceList priceListToUpdate)
    {

        if (!string.IsNullOrWhiteSpace(priceListRequest.Name))
            priceListToUpdate.Name = priceListRequest.Name;
        var merge = priceListRequest.Merge == true;
        if (!merge || priceListRequest.ValidFrom.HasValue)
            priceListToUpdate.ValidFrom = priceListRequest.ValidFrom?.Date;
        if (!merge || priceListRequest.ValidTo.HasValue)
            priceListToUpdate.ValidTo = priceListRequest.ValidTo?.Date;
    }

    public static List<CustomerServicePriceListItem> PriceListRowsToEntities(
        lib.Models.PriceLists.CustomerServicePriceList priceListRequest,
        V1EntityResolver.ResolvedPriceListRequest resolvedPriceListRequest)
    {
        var rowsToPersist = new List<CustomerServicePriceListItem>();
        if (priceListRequest.Items == null)
        {
            return rowsToPersist;
        }

        foreach (var rowRequest in priceListRequest.Items)
        {
            var service = resolvedPriceListRequest.ServicesByServiceId[rowRequest.ServiceId.Value];

            rowsToPersist.Add(new CustomerServicePriceListItem
            {
                Service = service,
                Name = string.IsNullOrWhiteSpace(rowRequest.Name) ? service.Name : rowRequest.Name,
                Price = rowRequest.Price,
                DiscountPercent = rowRequest.DiscountPercent,
                DiscountAmount = rowRequest.DiscountAmount,
            });
        }

        return rowsToPersist;
    }

    public static void CopyRowValuesOntoEntity(
        CustomerServicePriceListItem rowFromRequest,
        CustomerServicePriceListItem rowToUpdate)
    {
        rowToUpdate.Name = rowFromRequest.Name;
        rowToUpdate.Price = rowFromRequest.Price;
        rowToUpdate.DiscountPercent = rowFromRequest.DiscountPercent;
        rowToUpdate.DiscountAmount = rowFromRequest.DiscountAmount;
    }

    public static SalesOfferStatus OfferStatusToEntity(lib.Models.Enums.DocumentStatuses.SalesOfferStatus status)
    {
        return SalesOfferStatus.AllEntries.FirstOrDefault(s => s.Code == status.ToString())
            ?? SalesOfferStatus.NEW;
    }

    public static BillingFrequency FrequencyToEntity(lib.Models.Enums.BillingFrequency? frequency) =>
        frequency.HasValue
            ? BillingFrequency.AllEntries.ToList().FirstOrDefault(f => f.Code == frequency.Value.ToString()) ?? BillingFrequency.UNKNOWN
            : BillingFrequency.UNKNOWN;

    public static SalesOrderStatus OrderStatusToEntity(lib.Models.Enums.DocumentStatuses.SalesOrderStatus status)
    {
        return SalesOrderStatus.AllEntries.FirstOrDefault(s => s.Code == status.ToString())
            ?? SalesOrderStatus.NEW;
    }

    public static void ApplyDeliveryApp(Sale sale, string deliveryApp)
    {
        if (sale == null || string.IsNullOrWhiteSpace(deliveryApp))
            return;
        var code = deliveryApp.Trim().ToUpperInvariant();
        if (code != lib.Models.Partners.DeliveryApps.None && code != lib.Models.Partners.DeliveryApps.Makej)
            throw new BusinessException($"Unknown deliveryApp '{deliveryApp}' - send NONE or MAKEJ.");
        if (code == lib.Models.Partners.DeliveryApps.Makej)
            sale.DeliveryApp = code;
        else if (string.IsNullOrWhiteSpace(sale.DeliveryApp))
            sale.DeliveryApp = code;
    }

    public static string DeliveryToEntity(string delivery, int lineNumber)
    {
        if (string.IsNullOrWhiteSpace(delivery))
            return string.Empty;
        var code = delivery.Trim().ToUpperInvariant();
        if (code != lib.Models.Partners.DeliveryKinds.None && code != lib.Models.Partners.DeliveryKinds.Project && code != lib.Models.Partners.DeliveryKinds.Support)
            throw new BusinessException($"line {lineNumber}: unknown delivery '{delivery}' - send NONE, PROJECT or SUPPORT.");
        return code == lib.Models.Partners.DeliveryKinds.None ? string.Empty : code;
    }

    private static Currency DocumentCurrency(Sale sale) => sale?.Currency;

    private static Sale SaleToCreateFor(
        lib.Models.SaleDocuments.Sale saleRequest,
        V1EntityResolver.ResolvedSaleDocumentRequest resolvedRequest)
    {
        if (resolvedRequest.ExistingSale != null)
        {
            return null;
        }

        return new Sale
        {

            Name = saleRequest?.Name ?? string.Empty,
            CrmId = saleRequest?.ExternalId?.Trim() ?? string.Empty,
            Customer = resolvedRequest.CustomerForNewSale,
            Currency = resolvedRequest.CurrencyForNewSale,
        };
    }
}
