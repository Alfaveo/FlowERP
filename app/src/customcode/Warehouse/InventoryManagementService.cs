namespace FlowERP;

public class InventoryManagementService
{

    private static Warehouse DefaultWarehouse(AppDatabase db, Tenant tenant) =>
        tenant == null ? null : Scope.OfTenant(db, tenant, db.WarehouseSet).FirstOrDefault();

    public static void ReceiveDraft(
        AppDatabase db,
        StockReceipt stockReceipt,
        Warehouse warehouse = null

    )
    {
        var tenant = stockReceipt.Supplier?.Company?.Tenant ?? stockReceipt.Purchase?.Tenant ?? stockReceipt.ProductionRequest?.Tenant ?? TenantContext.Current(db);
        var selectedWarehouse = warehouse ?? DefaultWarehouse(db, tenant);

        foreach (var item in stockReceipt.Items)
        {
            db.InventoryItemSet.Add(new InventoryItem
            {
                Item = item.Item,
                Name = item.Name,
                InitialQuantity = item.Quantity,
                StockReceiptItem = item,
                Warehouse = selectedWarehouse,
                BuyPrice = item.UnitPrice,
                QuantityAvailable = item.Quantity,
                QuantityReserved = 0,
                Status = InventoryItemStatus.STOCKED
            });
        }
    }

    public static StockReceipt Receive(
        AppDatabase db,
        PurchaseDeliveryNote deliveryNote,
        Warehouse warehouse = null
    )
    {
        var tenant = deliveryNote.Tenant ?? deliveryNote.Purchase?.Tenant;
        if (!TenantModules.OnFor(db, tenant, TenantModules.Warehouse))
            return null;
        var selectedWarehouse = warehouse ?? DefaultWarehouse(db, tenant);
        if (selectedWarehouse == null)
            return null;

        var newStockReceipt = db.StockReceiptSet.Add(new StockReceipt
        {
            Status = WarehouseDocumentStatus.FULFILLED,
            Purchase = deliveryNote.Purchase,
            Supplier = deliveryNote.Purchase.Supplier
        });

        foreach (var deliveryItem in deliveryNote.Items)
        {
            var newStockReceiptItem = db.StockReceiptItemSet.Add(new StockReceiptItem
            {
                Item = deliveryItem.Item,
                Name = deliveryItem.Item.Name,
                Quantity = deliveryItem.Quantity,
                Total = deliveryItem.UnitPrice * deliveryItem.Quantity,
                StockReceipt = newStockReceipt,
                UnitPrice = deliveryItem.UnitPrice,
                Unit = deliveryItem.UnitOfMeasure
            });

            var newInventoryItem = db.InventoryItemSet.Add(new InventoryItem
            {
                Item = newStockReceiptItem.Item,
                Name = newStockReceiptItem.Name,
                InitialQuantity = newStockReceiptItem.Quantity,
                StockReceiptItem = newStockReceiptItem,
                Warehouse = selectedWarehouse,
                BuyPrice = newStockReceiptItem.UnitPrice,
                QuantityAvailable = newStockReceiptItem.Quantity,
                QuantityReserved = 0,
                Status = InventoryItemStatus.STOCKED,
            });

            newStockReceiptItem.InventoryItems.Add(newInventoryItem);
        }

        return newStockReceipt;
    }

    public static void ReserveReceipt(
        AppDatabase db,
        PurchaseOrder order,
        Warehouse warehouse = null
    )
    {
        var tenant = order.Tenant ?? order.Purchase?.Tenant;
        if (!TenantModules.OnFor(db, tenant, TenantModules.Warehouse))
            return;
        var selectedWarehouse = warehouse ?? DefaultWarehouse(db, tenant);

        if (selectedWarehouse == null)
            return;

        var newStockReceipt = db.StockReceiptSet.Add(new StockReceipt
        {
            Status = WarehouseDocumentStatus.RESERVED,
            Purchase = order.Purchase,
            Supplier = order.Purchase.Supplier,
        });

        foreach (var orderItem in order.Items)
        {
            var newStockReceiptItem = db.StockReceiptItemSet.Add(new StockReceiptItem
            {
                Item = orderItem.Item,
                Name = orderItem.Item.Name,
                Quantity = orderItem.Quantity,
                Total = orderItem.UnitPrice * orderItem.Quantity,
                StockReceipt = newStockReceipt,
                UnitPrice = orderItem.UnitPrice,
                Unit = orderItem.UnitOfMeasure
            });

            var newInventoryItem = db.InventoryItemSet.Add(new InventoryItem
            {
                Item = newStockReceiptItem.Item,
                Name = newStockReceiptItem.Name,
                InitialQuantity = newStockReceiptItem.Quantity,
                StockReceiptItem = newStockReceiptItem,
                Warehouse = selectedWarehouse,
                BuyPrice = newStockReceiptItem.UnitPrice,
                QuantityAvailable = 0,
                QuantityReserved = 0,
                Status = InventoryItemStatus.INCOMING,
            });

            newStockReceiptItem.InventoryItems.Add(newInventoryItem);
        }

        order.StockReceipt = newStockReceipt;
        Scope.SetByProcess(order, "StockReceipt");
    }

    public static void CommitReceiptReservation(
        AppDatabase db,
        StockReceipt stockReceipt
    )
    {
        foreach (var inventoryItem in stockReceipt.Items.SelectMany(i => i.InventoryItems))
        {
            inventoryItem.QuantityAvailable = inventoryItem.InitialQuantity;
            inventoryItem.Status = InventoryItemStatus.STOCKED;
        }
        ;
        if (stockReceipt.Purchase != null && stockReceipt.Purchase.CanChangeState(SaleStatus.DONE))
        {
            stockReceipt.Purchase.Status = SaleStatus.DONE;
        }
    }

    public static void CancelReceiptReservation(
        AppDatabase db,
        StockReceipt stockReceipt
    )
    {
        foreach (var inventoryItem in stockReceipt.Items.SelectMany(i => i.InventoryItems))
        {
            db.InventoryItemSet.Delete(inventoryItem);
        }
        ;
    }

    public static void Issue(
        AppDatabase db,
        SalesOrder order
    )
    {

        if (!order.Items.Any(i => i.Item != null)) return;
        var existingIssue = db.StockIssueSet.FirstOrDefault(i => i.Order == order && i.Status != WarehouseDocumentStatus.CANCELED);
        if (existingIssue != null)
        {
            throw new BusinessException($"Issue-{existingIssue.Number} for order-{order.Number} already exists, cannot create another issue.");
        }
        if (order.Items.Any(oi =>
            db.InventoryItemSet
                .Where(ii => ii.Item == oi.Item)
                .Select(i => i.QuantityAvailable)
                .Sum() < oi.Quantity))
        {
            throw new BusinessException($"There are not enough items to issue for order-{order.Number}- current behaviour = Notify only / future behaviour = Custom for client");
        }

        var newStockIssue = db.StockIssueSet.Add(new StockIssue
        {
            Customer = order.Sale.Customer,
            Order = order,
            Status = WarehouseDocumentStatus.FULFILLED
        });

        foreach (var orderItem in order.Items)
        {
            var issueItem = db.StockIssueItemSet.Add(new StockIssueItem
            {
                Item = orderItem.Item,
                Quantity = orderItem.Quantity,
                Name = orderItem.Item.Name,
                StockIssue = newStockIssue,
                SalesOrderItem = orderItem
            });
            orderItem.IssueItems.Add(issueItem);

            var orderedInventoryItems = db.InventoryItemSet
                .Where(i => i.Item == orderItem.Item && i.QuantityAvailable > 0)
                .OrderBy(i => i.DateCreated)
                .ToList();

            var remainingQty = orderItem.Quantity;

            foreach (var inventoryItem in orderedInventoryItems)
            {
                if (remainingQty <= 0) break;

                var allocatedQty = Math.Min(remainingQty, inventoryItem.QuantityAvailable);

                var allocation = new StockIssueItemAllocation
                {
                    StockIssueItem = issueItem,
                    InventoryItem = inventoryItem,
                    Warehouse = inventoryItem.Warehouse,
                    Quantity = allocatedQty,
                    Name = orderItem.Item.Name
                };

                inventoryItem.QuantityAvailable -= allocatedQty;
                remainingQty -= allocatedQty;

                db.StockIssueItemAllocationSet.Add(allocation);
            }
        }
    }

    public static void ReserveIssue(AppDatabase db, SalesOrder order)
    {
        if (!order.Items.Any(i => i.Item != null)) return;
        var existingIssue = db.StockIssueSet.FirstOrDefault(i => i.Order == order && i.Status != WarehouseDocumentStatus.CANCELED);
        if (existingIssue != null)
        {
            App.Log.Error($"Issue-{existingIssue.Number} for order-{order.Number} already exists, cannot create another issue.");
            return;
        }

        var newIssueReservation = db.StockIssueSet.Add(new StockIssue
        {
            Customer = order.Sale.Customer,
            Order = order,
            Status = order.Status == SalesOrderStatus.CONFIRMED ? WarehouseDocumentStatus.RESERVED : WarehouseDocumentStatus.AWAITING_STOCK
        });

        foreach (var orderItem in order.Items.Where(i => i.Item != null))
        {
            var issueItem = db.StockIssueItemSet.Add(new StockIssueItem
            {
                Item = orderItem.Item,
                Quantity = orderItem.Quantity,
                Name = orderItem.Item.Name,
                StockIssue = newIssueReservation,
                SalesOrderItem = orderItem
            });
            orderItem.IssueItems.Add(issueItem);
            newIssueReservation.Items.Add(issueItem);

            var orderedInventoryItems = db.InventoryItemSet
                .Where(i => i.Item == orderItem.Item && i.QuantityAvailable > 0 && i.Warehouse != null)
                .OrderBy(i => i.DateCreated)
                .ToList();

            var remainingQty = orderItem.Quantity;

            foreach (var inventoryItem in orderedInventoryItems)
            {
                if (remainingQty <= 0) break;

                var allocatedQty = Math.Min(remainingQty, inventoryItem.QuantityAvailable);

                var allocation = new StockIssueItemAllocation
                {
                    StockIssueItem = issueItem,
                    InventoryItem = inventoryItem,
                    Warehouse = inventoryItem.Warehouse,
                    Quantity = allocatedQty,
                    Name = orderItem.Item.Name,
                };

                inventoryItem.QuantityReserved += allocatedQty;
                inventoryItem.QuantityAvailable -= allocatedQty;
                remainingQty -= allocatedQty;

                db.StockIssueItemAllocationSet.Add(allocation);
            }
        }

        db.SaveChanges();
        QueueHandler.CreateQueueReservations(db, newIssueReservation);
        SaleWorkflowHandler.IssueToDeliveryNote(db, newIssueReservation);
    }

    public static void CommitIssueReservation(
        AppDatabase db,
        StockIssue stockIssue
    )
    {
        if (stockIssue.Status != WarehouseDocumentStatus.RESERVED)
        {
            throw new BusinessException(
                $"Stock issue {stockIssue.Number} is not in a reserved state. Cannot commit."
            );
        }
        var notAllocatedItems = stockIssue.Items.Where(i => i.Allocations.Sum(a => a.Quantity) != i.Quantity);
        if (notAllocatedItems.Any())
        {
            var notStockedNames = String.Join(", ", notAllocatedItems.Select(i => i.Name));
            throw new BusinessException($"Stock issue items are not ready");
        }

        var newDeliveryNote = stockIssue.DeliveryNotes.FirstOrDefault(dn => dn.Status == DeliveryNoteStatus.NEW);
        var order = stockIssue.Order;
        var processOrder = order != null && (order.Status == SalesOrderStatus.CONFIRMED || order.Status == SalesOrderStatus.AWAITING_STOCK);
        var allocations = stockIssue.Items.SelectMany(i => i.Allocations).ToList();
        if (allocations.Any(a => a.InventoryItem == null))
        {
            throw new BusinessException($"Stock issue {stockIssue.Number}: an allocation has no inventory item. Cannot commit.");
        }

        if (newDeliveryNote != null)
        {
            newDeliveryNote.Status = DeliveryNoteStatus.IN_TRANSIT;
        }
        else
        {
            App.Log.Info($"Stock issue {stockIssue.Number} committed; it has no new delivery note to put in transit.");
        }

        foreach (var allocation in allocations)
        {
            allocation.InventoryItem.QuantityReserved -= allocation.Quantity;
        }
        foreach (var sourceInventoryItem in allocations.Select(a => a.InventoryItem).Distinct())
        {
            if (!CheckItemAvailability(sourceInventoryItem) && sourceInventoryItem.Status != InventoryItemStatus.DEPLETED)
            {
                sourceInventoryItem.Status = InventoryItemStatus.DEPLETED;
            }
        }

        if (processOrder)
        {
            order.Status = SalesOrderStatus.PROCESSED;
        }
        else if (order != null && order.Status != SalesOrderStatus.PROCESSED)
        {
            App.Log.Warning($"Stock issue {stockIssue.Number} committed; its order {order.Number} stays {order.Status?.Code} (no way to PROCESSED).");
        }
    }

    public static void CancelIssueReservation(
    AppDatabase db,
    StockIssue stockIssue
    )
    {
        if (stockIssue.Status != WarehouseDocumentStatus.RESERVED)
        {
            throw new BusinessException(
                $"Stock issue {stockIssue.Number} is not in a reserved state."
            );
        }

        foreach (var issueItem in stockIssue.Items)
        {
            foreach (var allocation in issueItem.Allocations)
            {
                var inventoryItem = allocation.InventoryItem;

                inventoryItem.QuantityReserved -= allocation.Quantity;
                inventoryItem.QuantityAvailable += allocation.Quantity;

                db.StockIssueItemAllocationSet.Delete(allocation);
            }
        }
    }

    public static void TransferDraft(AppDatabase db, CreateStockTransferModel model)
    {
        var items = new (InventoryItem item, decimal quantity)[]
        {
            (model.InventoryItem1, model.Item1Quantity),
            (model.InventoryItem2, model.Item2Quantity),
            (model.InventoryItem3, model.Item3Quantity),
            (model.InventoryItem4, model.Item4Quantity),
            (model.InventoryItem5, model.Item5Quantity),
            (model.InventoryItem6, model.Item6Quantity),
            (model.InventoryItem7, model.Item7Quantity),
            (model.InventoryItem8, model.Item8Quantity),
            (model.InventoryItem9, model.Item9Quantity),
            (model.InventoryItem10, model.Item10Quantity),
        };

        var tenant = model.WarehouseFrom?.Tenant ?? model.WarehouseTo?.Tenant ?? TenantContext.Current(db);
        using (TenantContext.ForStamp(tenant))
        {
            var stockTransfer = db.StockTransferSet.Add(new StockTransfer
            {

                SourceWarehouse = model.WarehouseFrom,
                DestinationWarehouse = model.WarehouseTo,
                Status = WarehouseDocumentStatus.DRAFT,
                Tenant = tenant,
                TenantCode = tenant?.Code ?? "",
            });

            foreach (var (item, quantity) in items.Where(i => i.item != null))
            {
                db.StockTransferItemSet.Add(new StockTransferItem
                {
                    StockTransfer = stockTransfer,
                    Item = item.Item,
                    Quantity = quantity,
                });
            }
        }
    }

    public static void Transfer(
        AppDatabase db,
        StockTransfer stockTransfer
    )
    {
        if (stockTransfer.Items.Any(ti =>
            db.InventoryItemSet
                .Where(ii => ii.Item == ti.Item && ii.Warehouse == stockTransfer.SourceWarehouse)
                .Select(i => i.QuantityAvailable)
                .Sum() < ti.Quantity))
        {
            throw new BusinessException($"There are not enough items for transfer-{stockTransfer.Number} in warehouse {stockTransfer.SourceWarehouse}- current behaviour = Notify only / future behaviour = Custom for client");
        }

        foreach (var item in stockTransfer.Items)
        {
            var matchingWarehouseItem = stockTransfer.SourceWarehouse.InventoryItems.FirstOrDefault(i => i.Item == item.Item && i.QuantityAvailable >= item.Quantity);
            if (matchingWarehouseItem == null) throw new BusinessException($"Didnt find corresponding inventory item for transfer item - {item.Name}, transfer - {stockTransfer.Number}");
            matchingWarehouseItem.QuantityAvailable -= item.Quantity;

            var newStockTransferItemAllocation = db.StockTransferItemAllocationSet.Add(new StockTransferItemAllocation
            {
                InventoryItem = matchingWarehouseItem,
                StockTransferItem = item,
                Name = item.Name,
                Quantity = item.Quantity,
                Unit = item.Item.UnitOfMeasure,
            });

            var newInventoryItem = db.InventoryItemSet.Add(new InventoryItem
            {
                Name = item.Item.Name,
                InitialQuantity = item.Quantity,
                QuantityAvailable = item.Quantity,
                Warehouse = stockTransfer.DestinationWarehouse,
                Item = item.Item,
                QuantityReserved = 0,
                StockReceiptItem = matchingWarehouseItem.StockReceiptItem,
                BuyPrice = matchingWarehouseItem.BuyPrice,
                Status = InventoryItemStatus.STOCKED
            });

            item.ResultInventoryItem = newInventoryItem;
        }
    }

    public static void ReserveTransfer(AppDatabase db, StockTransfer stockTransfer)
    {
        foreach (var item in stockTransfer.Items)
        {
            var matchingWarehouseItem = stockTransfer.SourceWarehouse.InventoryItems.FirstOrDefault(i => i.Item == item.Item && i.QuantityAvailable >= item.Quantity);
            if (matchingWarehouseItem == null) App.Log.Error($"Didnt find corresponding inventory item for transfer item - {item.Name}, transfer - {stockTransfer.Number}");

            matchingWarehouseItem.QuantityAvailable -= item.Quantity;
            matchingWarehouseItem.QuantityReserved += item.Quantity;

            var newStockTransferItemAllocation = db.StockTransferItemAllocationSet.Add(new StockTransferItemAllocation
            {
                InventoryItem = matchingWarehouseItem,
                StockTransferItem = item,
                Name = item.Item.Name,
                Quantity = item.Quantity,
                Unit = item.Item.UnitOfMeasure ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument),
            });

            var newInventoryItem = db.InventoryItemSet.Add(new InventoryItem
            {
                Name = item.Item.Name,
                InitialQuantity = item.Quantity,
                QuantityAvailable = 0,
                Warehouse = stockTransfer.DestinationWarehouse,
                Item = item.Item,
                QuantityReserved = 0,
                StockReceiptItem = matchingWarehouseItem.StockReceiptItem,
                BuyPrice = matchingWarehouseItem.BuyPrice,
                Status = InventoryItemStatus.INCOMING
            });

            item.ResultInventoryItem = newInventoryItem;
        }
    }

    public static void CommitTransferReservation(
        AppDatabase db,
        StockTransfer stockTransfer
    )
    {
        if (stockTransfer.Status != WarehouseDocumentStatus.RESERVED)
        {
            throw new BusinessException(
                $"Stock transfer {stockTransfer.Number} is not in a reserved state."
            );
        }

        var allocations = stockTransfer.Items.SelectMany(i => i.Allocations.Select(a => (Item: i, Allocation: a))).ToList();
        var broken = allocations.Where(x => x.Allocation.InventoryItem == null || x.Item.ResultInventoryItem == null).Select(x => x.Item.Name).Distinct().ToList();
        if (broken.Count > 0)
        {
            throw new BusinessException($"Stock transfer {stockTransfer.Number}: the line(s) {string.Join(", ", broken)} have no source or destination inventory item. Cannot commit.");
        }

        foreach (var (item, allocation) in allocations)
        {
            allocation.InventoryItem.QuantityReserved -= allocation.Quantity;
            item.ResultInventoryItem.QuantityAvailable += allocation.Quantity;
            item.ResultInventoryItem.Status = InventoryItemStatus.STOCKED;
        }
        foreach (var sourceInventoryItem in allocations.Select(x => x.Allocation.InventoryItem).Distinct())
        {
            if (!CheckItemAvailability(sourceInventoryItem) && sourceInventoryItem.Status != InventoryItemStatus.DEPLETED)
            {
                sourceInventoryItem.Status = InventoryItemStatus.DEPLETED;
            }
        }
    }

    public static void CancelTransferReservation(
        AppDatabase db,
        StockTransfer stockTransfer
    )
    {
        foreach (var item in stockTransfer.Items)
        {
            foreach (var allocation in item.Allocations)
            {
                var sourceInventoryItem = allocation.InventoryItem;
                sourceInventoryItem.QuantityAvailable += allocation.Quantity;
                sourceInventoryItem.QuantityReserved -= allocation.Quantity;

                db.StockTransferItemAllocationSet.Delete(allocation);
            }

            if (item.ResultInventoryItem != null)
            {
                db.InventoryItemSet.Delete(item.ResultInventoryItem);
                item.ResultInventoryItem = null;
            }
        }
    }

    public static bool CheckItemAvailability(InventoryItem inventoryItem)
    {
        if (inventoryItem.QuantityAvailable > 0 || inventoryItem.QuantityReserved > 0)
        {
            return true;
        }
        else
        {
            return false;
        }
    }
}
