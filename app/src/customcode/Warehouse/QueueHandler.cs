namespace FlowERP;

public class QueueHandler
{

    public static void CreateQueueReservations(AppDatabase db, StockIssue issue)
    {
        var notAllocatedItems = issue.Items
            .Where(i => i.Allocations.Sum(a => a.Quantity) != i.Quantity)
            .ToList();
        if (notAllocatedItems.Count == 0) return;

        var tenant = issue.Order?.Tenant ?? issue.ProductionOrder?.Tenant ?? issue.Customer?.Company?.Tenant;
        var bomOutputItemIds = tenant == null
            ? new HashSet<Guid>()
            : db.BillOfMaterialsOutputSet
                .Where(o => o.BillOfMaterials.Tenant == tenant)
                .Select(o => o.Item.Id)
                .ToHashSet();

        var toProduceItems = notAllocatedItems
            .Where(i => bomOutputItemIds.Contains(i.Item.Id))
            .ToList();

        var toOrderItems = notAllocatedItems
            .Where(i => !bomOutputItemIds.Contains(i.Item.Id))
            .ToList();

        AddReservation(db, issue, toProduceItems, QueueReservationType.PRODUCTION);
        AddReservation(db, issue, toOrderItems, QueueReservationType.PURCHASE);
    }

    private static void AddReservation(
        AppDatabase db, StockIssue issue,
        List<StockIssueItem> items, QueueReservationType type)
    {
        if (items.Count == 0) return;
        var prefix = type == QueueReservationType.PRODUCTION ? "PDR-" : "PUR-";

        var tenant = issue.Order?.Tenant ?? issue.ProductionOrder?.Tenant ?? issue.Customer?.Company?.Tenant;
        var count = tenant == null
            ? 0
            : db.QueueReservationSet.Count(r => r.Type == type && r.StockIssue.Order != null && r.StockIssue.Order.Tenant == tenant);
        var reservation = db.QueueReservationSet.Add(new QueueReservation
        {
            StockIssue = issue,
            Type = type,
            Number = prefix + (count + 1).ToString(),
        });

        foreach (var issueItem in items)
        {
            var suppliers = new List<Supplier>();
            if (type == QueueReservationType.PURCHASE)
            {

                suppliers = Scope.OfTenant(db, issue.Order?.Tenant, db.SupplierPriceListSet)
                    .Where(l => l.Items.Select(i => i.Item.Id)
                    .Contains(issueItem.Item.Id))
                    .Select(l => l.Supplier)
                    .ToList();
            }

            var notAllocatedQty = issueItem.Quantity - issueItem.Allocations.Sum(a => a.Quantity);
            db.QueueReservationItemSet.Add(new QueueReservationItem
            {
                Item = issueItem.Item,
                Name = issueItem.Item.Name,
                Quantity = notAllocatedQty,
                Reservation = reservation,
                Status = QueueReservationItemStatus.NEW,
                StockIssueItem = issueItem,
                Suppliers = suppliers,
            });
        }
    }

    private static Production NewProduction(AppDatabase db, Tenant tenant)
    {
        using (TenantContext.ForStamp(tenant))
        {
            var production = db.ProductionSet.Add(new Production
            {
                Tenant = tenant,
                TenantCode = tenant?.Code ?? "",
            });
            NumberSeriesService.Assign(db, production);
            return production;
        }
    }

    public static List<QueueReservationItem> OwnSelection(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<QueueReservationItem> selection)
    {
        var lines = selection.ToList();
        var ids = lines.Select(i => i.Id).Distinct().ToList();
        if (Scope.QueueItems(db, ctx, db.QueueReservationItemSet).Count(i => ids.Contains(i.Id)) != ids.Count)
            throw new BusinessException("The selection contains a queue line of another company (tenant): nothing was created.");
        return lines;
    }

    public static void ReserveQueueItemsForProductionIndividually(AppDatabase db, List<QueueReservationItem> queueReservationItems)
    {

        var tenant = queueReservationItems.FirstOrDefault()?.Item?.Tenant ?? TenantContext.Current(db);
        var items = queueReservationItems.Select(i => i.Item).ToList();

        var candidateBoms = Scope.OfTenant(db, tenant, db.BillOfMaterialsSet)
            .Where(bom => bom.Outputs.Any(o => items.Contains(o.Item)))
            .ToList();

        var buildable = new List<(QueueReservationItem Item, BillOfMaterials Bom)>();
        var itemsWithoutBom = new List<QueueReservationItem>();

        foreach (var item in queueReservationItems)
        {
            var match = candidateBoms
                .Where(b => b.Outputs.Select(o => o.Item).Contains(item.Item))
                .OrderBy(b => b.Outputs.Count())
                .FirstOrDefault();

            if (match == null) itemsWithoutBom.Add(item);
            else buildable.Add((item, match));
        }

        if (buildable.Count == 0) return;

        var newProduction = NewProduction(db, tenant);

        foreach (var (item, selectedBom) in buildable)
        {

            var newProductionOrder = db.ProductionOrderSet.Add(new ProductionOrder
            {
                Number = newProduction.RunningNumber + selectedBom.Name,
                Production = newProduction,
                Tenant = tenant,
                TenantCode = tenant?.Code ?? "",
            });

            newProductionOrder.QueueReservations.Add(item.Reservation);
            newProduction.Orders.Add(newProductionOrder);

            var newProdOrderItem = new ProductionOrderItem
            {
                BillOfMaterials = selectedBom,
                Name = selectedBom.Name,
                Order = newProductionOrder,
                Quantity = item.Quantity,

                QueueReservationItems = new List<QueueReservationItem>(),
            };

            newProdOrderItem.QueueReservationItems.Add(item);
            newProductionOrder.Items.Add(newProdOrderItem);

            item.Status = QueueReservationItemStatus.ORDERED;
        }
    }

    public static void ReserveQueueItemsForProductionInBatch(AppDatabase db, List<QueueReservationItem> queueReservationItems)
    {

        var tenant = queueReservationItems.FirstOrDefault()?.Item?.Tenant ?? TenantContext.Current(db);
        var items = queueReservationItems.Select(i => i.Item).ToList();

        var candidateBoms = Scope.OfTenant(db, tenant, db.BillOfMaterialsSet)
            .Where(bom => bom.Outputs.Any(o => items.Contains(o.Item)))
            .ToList();

        var buildable = new List<(IGrouping<Item, QueueReservationItem> Group, BillOfMaterials Bom)>();
        var itemsWithoutBom = new List<QueueReservationItem>();

        foreach (var itemGroup in queueReservationItems.GroupBy(i => i.Item))
        {
            var item = itemGroup.First();
            var match = candidateBoms
                .Where(b => b.Outputs.Select(o => o.Item).Contains(item.Item))
                .OrderBy(b => b.Outputs.Count())
                .FirstOrDefault();

            if (match is null) itemsWithoutBom.Add(item);
            else buildable.Add((itemGroup, match));
        }

        if (buildable.Count == 0) return;

        var newProduction = NewProduction(db, tenant);

        var newProductionOrder = db.ProductionOrderSet.Add(new ProductionOrder
        {
            Number = newProduction.RunningNumber + "-1",
            Production = newProduction,
            Tenant = tenant,
            TenantCode = tenant?.Code ?? "",
        });
        newProduction.Orders.Add(newProductionOrder);

        foreach (var reservation in buildable
            .SelectMany(b => b.Group)
            .Select(qi => qi.Reservation)
            .Distinct())
        {
            newProductionOrder.QueueReservations.Add(reservation);
        }

        foreach (var (itemGroup, selectedBom) in buildable)
        {
            var newItem = new ProductionOrderItem
            {
                BillOfMaterials = selectedBom,
                Name = selectedBom.Name,
                Order = newProductionOrder,
                Quantity = itemGroup.Sum(g => g.Quantity),
                QueueReservationItems = new List<QueueReservationItem>(),
            };
            newProductionOrder.Items.Add(newItem);

            foreach (var processedItem in itemGroup)
            {
                newItem.QueueReservationItems.Add(processedItem);
                processedItem.Status = QueueReservationItemStatus.ORDERED;
            }
        }
    }

    public static void ReserveQueueItemsForPurchase(AppDatabase db, IBusinessContext<UserProfile> ctx, List<QueueReservationItem> queueReservationItems)
    {

        if (!queueReservationItems.Any(i => i.Suppliers.Any())) return;
        var tenant = TenantContext.Current(db, ctx)
            ?? throw new BusinessException("You work in no company (tenant): the queue makes no purchase orders.");
        var tenantId = tenant.Id;
        var listed = queueReservationItems.SelectMany(i => i.Suppliers).Select(s => s.Id).Distinct().ToList();
        var allowed = Scope.Suppliers(db, ctx, db.SupplierSet).Where(s => listed.Contains(s.Id)).Select(s => s.Id).ToList().ToHashSet();
        var purchasable = queueReservationItems.Where(i => i.Suppliers.Any(s => allowed.Contains(s.Id))).ToList();
        if (purchasable.Count == 0) return;

        var distinctSuppliers = purchasable.SelectMany(i => i.Suppliers).Where(s => allowed.Contains(s.Id)).Distinct().ToList();
        var supplierIds = distinctSuppliers.Select(s => s.Id).ToList();

        var priceLists = db.SupplierPriceListSet
            .Where(pl => supplierIds.Contains(pl.Supplier.Id))
            .ToList();

        var existingNewOrders = db.PurchaseOrderSet
            .Where(o => supplierIds.Contains(o.Purchase.Supplier.Id) && o.Status == PurchaseOrderStatus.NEW && o.Purchase.Tenant.Id == tenantId)
            .ToList();

        var chosen = new List<(QueueReservationItem Item, Supplier Supplier)>();
        foreach (var queueItem in purchasable)
            chosen.Add((queueItem, ResolveBestSupplier(queueItem, priceLists, allowed)));

        foreach (var supplierGroup in chosen.GroupBy(c => c.Supplier))
        {
            var supplier = supplierGroup.Key;
            var priceList = priceLists.First(pl => pl.Supplier.Id == supplier.Id);

            var order = GetOrCreateOrder(db, tenant, supplier, existingNewOrders);

            foreach (var (queueItem, _) in supplierGroup)
            {
                var priceListItem = priceList.Items.First(i => i.Item.Id == queueItem.Item.Id);

                var newOrderItem = new PurchaseOrderItem
                {
                    Item = queueItem.Item,
                    Name = queueItem.Item.Name,
                    Order = order,
                    Quantity = queueItem.Quantity,
                    ReviewStatus = ReviewStatus.IS_KNOWN,
                    UnitPrice = priceListItem.Price,
                    UnitOfMeasure = queueItem.Item.UnitOfMeasure,
                    QueueReservationItems = new List<QueueReservationItem>(),
                };

                newOrderItem.QueueReservationItems.Add(queueItem);
                order.Items.Add(newOrderItem);

                if (!order.QueueReservations.Contains(queueItem.Reservation))
                    order.QueueReservations.Add(queueItem.Reservation);

                queueItem.Status = QueueReservationItemStatus.ORDERED;
            }
        }
    }

    private static Supplier ResolveBestSupplier(QueueReservationItem queueItem, List<SupplierPriceList> priceLists, HashSet<Guid> allowed)
    {
        var suppliers = queueItem.Suppliers.Where(s => allowed.Contains(s.Id)).ToList();
        return suppliers
            .Select(s => new
            {
                Supplier = s,
                Line = priceLists
                    .FirstOrDefault(pl => pl.Supplier.Id == s.Id)
                    ?.Items.FirstOrDefault(i => i.Item.Id == queueItem.Item.Id)
            })
            .Where(x => x.Line != null)
            .OrderBy(x => x.Line.Price)
            .Select(x => x.Supplier)
            .FirstOrDefault()
            ?? suppliers.First();
    }

    private static PurchaseOrder GetOrCreateOrder(AppDatabase db, Tenant tenant, Supplier supplier, List<PurchaseOrder> existingNewOrders)
    {
        var candidate = existingNewOrders
            .Where(o => o.Purchase.Supplier.Id == supplier.Id)
            .OrderBy(o => o.RequiredDate)
            .ThenBy(o => o.DateCreated)
            .FirstOrDefault();

        if (candidate != null) return candidate;

        var newPurchase = db.PurchaseSet.Add(new Purchase
        {
            Orders = new List<PurchaseOrder>(),
            Currency = supplier.Currency ?? Currencies.InstanceDefault(db),
            Supplier = supplier,
            Tenant = tenant,
            TenantCode = tenant.Code,
        });

        var created = db.PurchaseOrderSet.Add(new PurchaseOrder
        {
            Status = PurchaseOrderStatus.NEW,

            Items = new List<PurchaseOrderItem>(),
            QueueReservations = new List<QueueReservation>(),
            Purchase = newPurchase,
            Tenant = tenant,
            TenantCode = tenant.Code,
        });

        newPurchase.Orders.Add(created);

        existingNewOrders.Add(created);
        return created;
    }

}
