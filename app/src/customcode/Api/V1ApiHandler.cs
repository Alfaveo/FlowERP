namespace FlowERP;

using lib = Alfaveo.FlowErp.Client;

public class V1ApiHandler
{

    public static lib.Models.SaleDocuments.Sale OfferCreateHandler(AppDatabase db, string requestBody)
    {
        var offerRequest = V1RequestMapper.ReadRequestBody<lib.Models.SaleDocuments.SaleOffer>(requestBody);
        App.Log.Debug("Offer deserialized", offerRequest);

        if (offerRequest.Status != lib.Models.Enums.DocumentStatuses.SalesOfferStatus.NEW)
        {
            throw new BusinessException($"An offer is created NEW only (asked for {offerRequest.Status}) - a person sends it to the customer in FlowERP.");
        }

        if (!string.IsNullOrWhiteSpace(offerRequest.ExternalId))
        {
            var externalId = offerRequest.ExternalId.Trim();
            var existing = Scope.Of(db, db.SalesOfferSet).FirstOrDefault(o => o.CrmId == externalId);
            if (existing != null)
            {
                App.Log.Info($"Offer '{externalId}' exists already ({existing.Number}) - returned, not created again.");
                var existingSale = V1ResponseMapper.SaleToResponse(existing.Sale);
                existingSale.Offers.Add(V1ResponseMapper.OfferToResponse(existing, includeSale: false, includeOrders: true));
                return existingSale;
            }
        }

        var resolvedOfferRequest = V1EntityResolver.ResolveOfferRequest(db, offerRequest);
        var offerToPersist = V1RequestMapper.OfferRequestToEntity(db, offerRequest, resolvedOfferRequest);

        var createdOffer = V1EntityWriter.SaveNewOffer(
            db, offerToPersist, V1RequestMapper.OfferStatusToEntity(offerRequest.Status));
        App.Log.Debug("Offer created", createdOffer);

        var saleDtoForResponse = V1ResponseMapper.SaleToResponse(createdOffer.Sale);
        saleDtoForResponse.Offers.Add(
            V1ResponseMapper.OfferToResponse(createdOffer, includeSale: false, includeOrders: false));

        return saleDtoForResponse;
    }

    public static lib.Models.SaleDocuments.Sale OrderCreateHandler(AppDatabase db, string requestBody)
    {
        var orderRequest = V1RequestMapper.ReadRequestBody<lib.Models.SaleDocuments.SaleOrder>(requestBody);
        App.Log.Debug("Order deserialized", orderRequest);

        if (!string.IsNullOrWhiteSpace(orderRequest.ExternalId))
        {
            var externalId = orderRequest.ExternalId.Trim();
            var existing = Scope.Of(db, db.SalesOrderSet).FirstOrDefault(o => o.CrmId == externalId);
            if (existing != null)
            {

                var requested = V1RequestMapper.OrderStatusToEntity(orderRequest.Status);
                if (existing.Status == SalesOrderStatus.NEW && requested != SalesOrderStatus.NEW)
                {
                    App.Log.Info($"Order '{externalId}' exists NEW ({existing.Number}) - the repeat moves it to {requested.Code}.");
                    V1EntityWriter.MoveOnNewOrder(existing, requested);
                }
                App.Log.Info($"Order '{externalId}' exists already ({existing.Number}) - returned, not created again.");
                var existingSale = V1ResponseMapper.SaleToResponse(existing.Sale);
                existingSale.Orders.Add(V1ResponseMapper.OrderToResponse(existing, includeSale: false, includeOffer: false,
                    items: db.SalesOrderItemSet.Where(i => i.Order == existing).ToList()));
                return existingSale;
            }
        }

        var resolvedOrderRequest = V1EntityResolver.ResolveOrderRequest(db, orderRequest);
        var orderToPersist = V1RequestMapper.OrderRequestToEntity(db, orderRequest, resolvedOrderRequest);

        var createdOrder = V1EntityWriter.SaveNewOrder(
            db, orderToPersist, V1RequestMapper.OrderStatusToEntity(orderRequest.Status));
        App.Log.Debug("Order created", createdOrder);

        var saleDtoForResponse = V1ResponseMapper.SaleToResponse(createdOrder.Sale);
        saleDtoForResponse.Orders.Add(
            V1ResponseMapper.OrderToResponse(createdOrder, includeSale: false, includeOffer: false, items: orderToPersist.OrderItems));

        return saleDtoForResponse;
    }

    public static void OfferStatusUpdateHandler(AppDatabase db, string requestBody)
    {
        var offerRequest = V1RequestMapper.ReadRequestBody<lib.Models.SaleDocuments.SaleOffer>(requestBody);

        var offerToUpdate = V1EntityResolver.FindOfferByIdOrNumber(db, offerRequest);
        var requested = V1RequestMapper.OfferStatusToEntity(offerRequest.Status);

        if (requested == SalesOfferStatus.SENT)
        {
            App.Log.Info("v1 sales offer status update: " + Mailer.SendFromPartner(db, offerToUpdate, offerRequest.ValidUntil));
            return;
        }
        V1EntityWriter.ApplyOfferStatus(offerToUpdate, requested);
    }

    public static void OrderStatusUpdateHandler(AppDatabase db, string requestBody)
    {
        var orderRequest = V1RequestMapper.ReadRequestBody<lib.Models.SaleDocuments.SaleOrder>(requestBody);

        var orderToUpdate = V1EntityResolver.FindOrderByIdOrNumber(db, orderRequest);
        V1EntityWriter.ApplyOrderStatus(orderToUpdate, V1RequestMapper.OrderStatusToEntity(orderRequest.Status));
    }

    public static lib.Models.Sync.OrderState OrderCompleteHandler(AppDatabase db, string requestBody)
    {
        var request = V1RequestMapper.ReadRequestBody<lib.Models.SaleDocuments.SaleOrderCompletion>(requestBody);
        var order = V1EntityResolver.FindOrderByIdOrExternalId(db, request.Id, request.ExternalId);

        if (order.Status == SalesOrderStatus.PROCESSED)
        {
            App.Log.Info($"Order {order.Number} is PROCESSED already - the completion changes nothing.");
            return V1ChangesHandler.OrderToState(order);
        }
        if (order.Status != SalesOrderStatus.CONFIRMED && order.Status != SalesOrderStatus.AWAITING_STOCK)
        {
            throw new BusinessException($"Order {order.Number} is {order.Status?.Code} - only a confirmed order can be completed.");
        }

        var problems = new System.Collections.Generic.List<string>();
        var lineNumber = 0;
        foreach (var item in request.Items ?? new System.Collections.Generic.List<lib.Models.SaleDocuments.SaleOrderCompletionLine>())
        {
            lineNumber++;
            var problem = ApplyCompletionLine(db, order, item, lineNumber);
            if (problem != null)
            {
                problems.Add(problem);
            }
        }
        V1RequestMapper.RefuseProblems(problems, "The completion could not be applied");

        if (!string.IsNullOrWhiteSpace(request.Note))
        {
            App.Log.Info($"Order {order.Number} completed by the partner: {request.Note}");
        }

        MarkProcessed(order);

        var draft = ServiceManagementService.InvoiceOrderServices(db, order, completed: true);
        JournalDraft(db, order, draft, request.Note);

        return V1ChangesHandler.OrderToState(order);
    }

    private static void JournalDraft(AppDatabase db, SalesOrder order, OutgoingInvoice draft, string note)
    {
        if (draft == null)
            return;
        var tenant = draft.Tenant ?? order?.Sale?.Tenant;
        if (tenant == null)
        {
            App.Log.Info($"[Journal] the draft of the completed order {order?.Number} has no tenant: not in the journal.");
            return;
        }
        Journal.Append(db, tenant, Journal.InvoiceDraft, new JournalEntry
        {
            Origin = Origin.INTEGRATION,
            Actor = JournalUi.ActorMakej,
            Area = Area.INVOICING,
            EntityType = nameof(OutgoingInvoice),
            EntityId = draft.Id.ToString(),

            RecordLabel = string.IsNullOrWhiteSpace(draft.Number) ? order?.Number ?? "" : draft.Number,
            Amount = InvoiceAmounts.Net(draft),
            Reason = $"The partner completed order {order?.Number}." + (string.IsNullOrWhiteSpace(note) ? "" : " " + (note.Trim().Length > 200 ? note.Trim().Substring(0, 200) : note.Trim())),

            Reversible = false,
            Correction = App.Translations.MsgJournalCorrectionDraft,
        });
    }

    private static string ApplyCompletionLine(
        AppDatabase db,
        SalesOrder order,
        lib.Models.SaleDocuments.SaleOrderCompletionLine item,
        int lineNumber)
    {
        var line = FindCompletedLine(order, item);
        if (line == null)
        {
            var named = !string.IsNullOrWhiteSpace(item?.ExternalId) ? item.ExternalId : item?.Id?.ToString();
            return string.IsNullOrWhiteSpace(named)
                ? $"line {lineNumber}: names no order line - send its id or externalId"
                : $"line {lineNumber}: no line {named} on order {order.Number}";
        }
        PriceUnpricedMakejLine(db, order, line, lineNumber);
        if (line.Service == null || line.Service.Type != ServiceType.SERVICE)
        {
            return $"line {lineNumber}: '{line.Name}' is not a one-off service line";
        }
        if (line.OutgoingInvoiceItem != null)
        {
            return $"line {lineNumber}: '{line.Name}' is invoiced already";
        }
        if (item.Quantity < 0m)
        {
            return $"line {lineNumber}: quantity {item.Quantity} is negative";
        }
        line.Quantity = item.Quantity;
        return null;
    }

    private static SalesOrderItem FindCompletedLine(SalesOrder order, lib.Models.SaleDocuments.SaleOrderCompletionLine item)
    {
        var line = item?.Id != null && item.Id.Value != System.Guid.Empty
            ? order.Items.FirstOrDefault(l => l.Id == item.Id.Value)
            : null;
        if (line == null && !string.IsNullOrWhiteSpace(item?.ExternalId))
        {
            var external = item.ExternalId.Trim();
            line = order.Items.FirstOrDefault(l => l.CrmId == external);
        }
        return line;
    }

    private static void PriceUnpricedMakejLine(AppDatabase db, SalesOrder order, SalesOrderItem line, int lineNumber)
    {
        var rate = line.Service == null
            ? MakejRates.ForUnpricedLine(db, order.Sale?.Customer, MakejRates.IsFromMakej(order.Sale?.DeliveryApp, order.CrmId, line.CrmId),
                line.Item, null, line.UnitPrice, $"order {order.Number} line {lineNumber}", order.Currency)
            : null;
        if (rate != null)
        {
            line.Service = rate.Service;
            line.UnitPrice = rate.Price;
            line.UnitOfMeasure = line.UnitOfMeasure ?? rate.Service.UnitOfMeasure;
        }
    }

    private static void MarkProcessed(SalesOrder order)
    {
        order.Status = SalesOrderStatus.PROCESSED;
        order.DateModified = DateTime.Now;
        if (order.Sale != null)
        {
            order.Sale.DateModified = DateTime.Now;
        }
    }

    public static lib.Models.PriceLists.CustomerServicePriceList CustomerServicePriceListCreateHandler(
        AppDatabase db,
        string requestBody)
    {
        var priceListRequest =
            V1RequestMapper.ReadRequestBody<lib.Models.PriceLists.CustomerServicePriceList>(requestBody);
        App.Log.Debug("Service price list deserialized", priceListRequest);

        if (!string.IsNullOrWhiteSpace(priceListRequest.ExternalId))
        {
            var externalId = priceListRequest.ExternalId.Trim();
            var existing = Scope.Writable(db, db.CustomerServicePriceListSet).FirstOrDefault(l => l.CrmId == externalId);
            if (existing != null)
            {
                App.Log.Info($"Price list '{externalId}' exists already ('{existing.Name}') - merged into, not created again.");
                priceListRequest.Id = existing.Id;
                priceListRequest.Merge = true;
                return CustomerServicePriceListUpdateHandler(db, System.Text.Json.JsonSerializer.Serialize(priceListRequest, lib.Serialization.FlowErpJson.Options));
            }
        }

        var resolvedPriceListRequest = V1EntityResolver.ResolvePriceListCreateRequest(db, priceListRequest);
        var currency = CurrencyOf(db, priceListRequest);
        var priceListToPersist = V1RequestMapper.PriceListRequestToEntity(priceListRequest);
        priceListToPersist.Currency = currency;
        priceListToPersist.CrmId = priceListRequest.ExternalId?.Trim() ?? "";
        if (resolvedPriceListRequest.OriginPriceList != null)
        {
            priceListToPersist.OriginPriceList = resolvedPriceListRequest.OriginPriceList;
        }

        var rowsToPersist = V1RequestMapper.PriceListRowsToEntities(priceListRequest, resolvedPriceListRequest);

        var createdPriceList = V1EntityWriter.SaveNewPriceList(
            db, priceListToPersist, rowsToPersist, resolvedPriceListRequest.Customers);
        App.Log.Debug("Created service price list", createdPriceList.PriceList.Id.ToString());
        ApplyDefault(db, priceListRequest, createdPriceList.PriceList);

        return V1ResponseMapper.ServicePriceListToResponse(
            createdPriceList.PriceList, createdPriceList.Rows, createdPriceList.AttachedCustomers);
    }

    public static lib.Models.PriceLists.CustomerServicePriceList CustomerServicePriceListUpdateHandler(
        AppDatabase db,
        string requestBody)
    {
        var priceListRequest =
            V1RequestMapper.ReadRequestBody<lib.Models.PriceLists.CustomerServicePriceList>(requestBody);
        App.Log.Debug("Service price list deserialized", priceListRequest);

        var resolvedPriceListRequest = V1EntityResolver.ResolvePriceListUpdateRequest(db, priceListRequest);
        var priceListToUpdate = resolvedPriceListRequest.ExistingPriceList;

        var currency = CurrencyOf(db, priceListRequest);
        V1RequestMapper.PriceListHeaderOntoEntity(priceListRequest, priceListToUpdate);
        if (currency != null)
            priceListToUpdate.Currency = currency;
        if (resolvedPriceListRequest.OriginPriceList != null)
        {
            priceListToUpdate.OriginPriceList = resolvedPriceListRequest.OriginPriceList;
        }

        var rowsFromRequest = V1RequestMapper.PriceListRowsToEntities(priceListRequest, resolvedPriceListRequest);

        var updatedPriceList = V1EntityWriter.OverwritePriceList(
            db, priceListToUpdate, rowsFromRequest, resolvedPriceListRequest.Customers, merge: priceListRequest.Merge == true);
        App.Log.Debug("Updated service price list", updatedPriceList.PriceList.Id.ToString());
        ApplyDefault(db, priceListRequest, updatedPriceList.PriceList);

        return V1ResponseMapper.ServicePriceListToResponse(
            updatedPriceList.PriceList, updatedPriceList.Rows, updatedPriceList.AttachedCustomers);
    }

    private static Currency CurrencyOf(AppDatabase db, lib.Models.PriceLists.CustomerServicePriceList request)
    {
        var code = request.CurrencyCode?.Trim();
        if (string.IsNullOrEmpty(code))
            return null;
        var upper = code.ToUpperInvariant();
        return db.CurrencySet.FirstOrDefault(c => c.Code.ToUpper() == upper)
            ?? throw new BusinessException($"currencyCode '{code}' is not a currency of FlowERP.");
    }

    private static void ApplyDefault(AppDatabase db, lib.Models.PriceLists.CustomerServicePriceList request, CustomerServicePriceList list)
    {
        if (request.IsDefault == null || list.IsDefault == request.IsDefault.Value)
            return;
        list.IsDefault = request.IsDefault.Value;
        if (list.IsDefault)
            foreach (var other in PricingQuery.OtherDefaults(db, list))
            {
                App.Log.Info($"Price list '{list.Name}' is the default now - '{other.Name}' is not any more.");
                other.IsDefault = false;
            }
        db.SaveChanges();
    }
}
