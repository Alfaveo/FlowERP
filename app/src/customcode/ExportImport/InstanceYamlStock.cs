namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static InstanceYamlIo;
using static YField;

public static class InstanceYamlStock
{

    public static bool WholeInstance(YCtx x) => x.Tenant == null;

    private static bool Mine(YCtx x, ITenantOwned owner) => owner?.Tenant != null && x.Tenant != null && owner.Tenant.Id == x.Tenant.Id;

    private static bool WholeStock(YCtx x) => WholeInstance(x);

    private static bool MineReceipt(YCtx x, StockReceipt r) => WholeStock(x) || Mine(x, r.Purchase) || Mine(x, r.ProductionRequest) || Mine(x, r.Supplier?.Company);

    private static bool MineIssue(YCtx x, StockIssue i) => WholeStock(x) || Mine(x, i.Order) || Mine(x, i.ProductionOrder) || Mine(x, i.Customer?.Company);

    public static void Register(YCtx c, List<YSection> sections)
    {
        YRecord Doc(string kind, Type type, Func<YCtx, IEnumerable<object>> all, string state = null) => InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = kind,
            Type = type,
            KeyYaml = "number",
            Stamp = true,
            State = state,
            KeyOf = (x, e) => InstanceYamlSales.DocKey(e),
            KeyOfNode = (x, n, parent) => InstanceYamlSales.DocKeyOfNode(n),
            All = all,
            OnValidate = (x, n, where) => { if (InstanceYamlSales.DocKeyOfNode(n).Length == 0) x.R.Errors.Add(string.Format(App.Translations.MsgExpDocumentNeedsId, where)); },
        });
        YRecord Plain(string kind, Type type) => InstanceYamlSections.Kind(c, new YRecord { Kind = kind, Type = type });

        var receiptLine = Plain("stockReceiptLine", typeof(StockReceiptItem))
            .F(S("name", "Name"), D("quantity", "Quantity"), D("unitPrice", "UnitPrice"), D("total", "Total"), R("item", "Item", "item"), R("unit", "Unit", "unit"),
               R("orderLine", "OrderItem", "purchaseOrderLine"), R("productionOrderLine", "ProductionRequestItem", "productionOrderLine"));
        var receipt = Doc("stockReceipt", typeof(StockReceipt), x => x.Db.StockReceiptSet.ToList().Where(r => MineReceipt(x, r)), "Status")
            .F(S("number", "Number"), C("status", "Status"), D("total", "Total"), R("purchase", "Purchase", "purchase"), R("supplier", "Supplier", "supplier"),
               R("productionOrder", "ProductionRequest", "productionOrder"))
            .C("items", receiptLine, "StockReceipt", (x, e) => ((StockReceipt)e).Items);
        sections.Add(new YSection
        {
            Path = "stock.receipts",
            Module = TenantModules.Warehouse,
            Rec = receipt,
            Business = true,
            Select = x => x.Db.StockReceiptSet.ToList().Where(r => InstanceYamlSections.InPeriod(x, r.DateCreated) && MineReceipt(x, r)),
        });

        var inventory = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "inventory",
            Type = typeof(InventoryItem),
            KeyYaml = "key",
            Stamp = true,
            KeyOf = InventoryKey,
            All = x => x.Tenant == null
                ? x.Db.InventoryItemSet.ToList()
                : x.Db.InventoryItemSet.Where(i => i.Item.Tenant == x.Tenant && i.Warehouse.Tenant == x.Tenant).ToList(),
        }.F(S("name", "Name"), R("item", "Item", "item").Req(), R("warehouse", "Warehouse", "warehouse").Req(), R("receiptLine", "StockReceiptItem", "stockReceiptLine").Req(),
            D("initialQuantity", "InitialQuantity"), D("quantityAvailable", "QuantityAvailable"), D("quantityReserved", "QuantityReserved"), D("buyPrice", "BuyPrice"),
            C("status", "Status")));
        sections.Add(new YSection
        {
            Path = "stock.inventory",
            Module = TenantModules.Warehouse,
            Rec = inventory,
            Business = true,
            Select = x =>
            {
                var receipts = new HashSet<Guid>(sections.First(s => s.Path == "stock.receipts").Select(x).Cast<StockReceipt>().Select(r => r.Id));
                return x.Db.InventoryItemSet.ToList().Where(i => i.StockReceiptItem?.StockReceipt != null && receipts.Contains(i.StockReceiptItem.StockReceipt.Id));
            },
        });

        var issueAllocation = Plain("stockIssueAllocation", typeof(StockIssueItemAllocation))
            .F(S("name", "Name"), D("quantity", "Quantity"), R("inventory", "InventoryItem", "inventory"), R("warehouse", "Warehouse", "warehouse"));
        var issueLine = Plain("stockIssueLine", typeof(StockIssueItem))
            .F(S("name", "Name"), D("quantity", "Quantity"), R("item", "Item", "item"), R("salesOrderLine", "SalesOrderItem", "salesOrderLine"))
            .C("allocations", issueAllocation, "StockIssueItem", (x, e) => ((StockIssueItem)e).Allocations);
        var issue = Doc("stockIssue", typeof(StockIssue), x => x.Db.StockIssueSet.ToList().Where(i => MineIssue(x, i)), "Status")
            .F(S("number", "Number"), C("status", "Status"), C("type", "Type"), R("customer", "Customer", "customer"), R("order", "Order", "salesOrder"),
               R("productionOrder", "ProductionOrder", "productionOrder"))
            .C("items", issueLine, "StockIssue", (x, e) => ((StockIssue)e).Items);
        sections.Add(new YSection
        {
            Path = "stock.issues",
            Module = TenantModules.Warehouse,
            Rec = issue,
            Business = true,
            Select = x => x.Db.StockIssueSet.ToList().Where(i => InstanceYamlSections.InPeriod(x, i.DateCreated) && MineIssue(x, i)),
        });

        var transferAllocation = Plain("stockTransferAllocation", typeof(StockTransferItemAllocation))
            .F(S("name", "Name"), D("quantity", "Quantity"), R("inventory", "InventoryItem", "inventory"), R("unit", "Unit", "unit"));
        var transferLine = Plain("stockTransferLine", typeof(StockTransferItem))
            .F(S("name", "Name"), D("quantity", "Quantity"), R("item", "Item", "item"), R("resultInventory", "ResultInventoryItem", "inventory"))
            .C("allocations", transferAllocation, "StockTransferItem", (x, e) => ((StockTransferItem)e).Allocations);
        var transfer = Doc("stockTransfer", typeof(StockTransfer), x => InstanceYamlSections.OfTenant(x, x.Db.StockTransferSet), "Status")
            .F(S("number", "Number"), C("status", "Status"), R("sourceWarehouse", "SourceWarehouse", "warehouse"), R("destinationWarehouse", "DestinationWarehouse", "warehouse"))
            .C("items", transferLine, "StockTransfer", (x, e) => ((StockTransfer)e).Items);
        transfer.Tenant = true;
        sections.Add(new YSection
        {
            Path = "stock.transfers",
            Module = TenantModules.Warehouse,
            Rec = transfer,
            Business = true,
            Select = x => transfer.All(x).Cast<StockTransfer>().Where(t => InstanceYamlSections.InPeriod(x, t.DateCreated)),
        });

        var reservationLine = Plain("reservationLine", typeof(QueueReservationItem))
            .F(S("name", "Name"), D("quantity", "Quantity"), R("item", "Item", "item"), C("status", "Status"),
               R("productionOrderLine", "ProductionOrderItem", "productionOrderLine"), R("purchaseOrderLine", "PurchaseOrderItem", "purchaseOrderLine"),
               R("stockIssueLine", "StockIssueItem", "stockIssueLine"));
        var reservation = Doc("reservation", typeof(QueueReservation), x => x.Tenant == null
            ? x.Db.QueueReservationSet.ToList()
            : x.Db.QueueReservationSet.Where(r => r.StockIssue.Order != null && r.StockIssue.Order.Tenant == x.Tenant).ToList())
            .F(S("number", "Number"), C("type", "Type"), C("status", "Status"), R("productionOrder", "ProductionOrder", "productionOrder"),
               R("purchaseOrder", "PurchaseOrder", "purchaseOrder"), R("stockIssue", "StockIssue", "stockIssue"))
            .C("items", reservationLine, "Reservation", (x, e) => ((QueueReservation)e).Items);
        sections.Add(new YSection
        {
            Path = "stock.reservations",
            Module = TenantModules.Warehouse,
            Rec = reservation,
            Business = true,
            Select = x => x.Db.QueueReservationSet.ToList().Where(r => InstanceYamlSections.InPeriod(x, r.DateCreated)
                && (WholeInstance(x) || Mine(x, r.ProductionOrder) || Mine(x, r.PurchaseOrder) || Mine(x, r.StockIssue?.Order))),
        });
    }

    private static string InventoryKey(YCtx x, object e)
    {
        var i = (InventoryItem)e;
        var line = i.StockReceiptItem;
        var lineKey = line == null ? "" : x.KeyOf("stockReceiptLine", line);
        if (lineKey.Length == 0 && line?.StockReceipt != null)
        {
            var lines = line.StockReceipt.Items.ToList();
            lineKey = InstanceYamlSales.DocKey(line.StockReceipt) + "#" + (lines.FindIndex(l => l.Id == line.Id) + 1);
        }
        var b = lineKey + "/" + (i.Warehouse?.Name ?? "");
        var same = (line?.InventoryItems ?? new List<InventoryItem>()).Where(y => (y.Warehouse?.Name ?? "") == (i.Warehouse?.Name ?? "")).OrderBy(y => y.Id).ToList();
        var n = same.FindIndex(y => y.Id == i.Id) + 1;
        return n > 1 ? b + "~" + n : b;
    }
}

public static class InstanceYamlActivities
{
    public static void Register(YCtx c, List<YSection> sections)
    {
        var activity = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "activity",
            Type = typeof(Activity),
            KeyYaml = "key",
            Tenant = true,
            Stamp = true,
            State = "Status",
            KeyOf = ActivityKey,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.ActivitySet),
            OnValidateNew = ValidateNewActivity,

            OnCreated = (x, e, node, parent) => x.Deferred.Add(() => ActivityArea.Fill((Activity)e)),
        }.F(S("name", "Name").Req(), C("status", "Status"), C("type", "Type"), C("source", "Source"), C("visibility", "Visibility"), C("outcome", "Outcome"),
            T("description", "Description"), S("team", "Team"), S("closingReason", "ClosingReason"), T("summary", "ActivitySummary"),
            Dt("plannedDate", "PlannedDate"), Dt("dueDate", "DueDate"), Tm("closedAt", "ClosedAt"), U("owner", "Owner"),
            R("template", "Template", "template"), R("previous", "PreviousActivity", "activity"), R("sale", "Sale", "sale"), R("company", "Company", "company"),
            R("salesOffer", "SalesOffer", "salesOffer"), R("salesOrder", "SalesOrder", "salesOrder"), R("invoice", "OutgoingInvoice", "invoice"),
            R("incomingInvoice", "IncomingInvoice", "incomingInvoice"), R("subscription", "SalesSubscription", "salesSubscription")));
        sections.Add(new YSection
        {
            Path = "activities",
            Rec = activity,
            Business = true,
            Select = x => activity.All(x).Cast<Activity>().Where(a => InstanceYamlSections.InPeriod(x, a.DateCreated)),
        });
    }

    private static void ValidateNewActivity(YCtx x, Dictionary<string, object> n, string where)
    {
        if (x.Ctx == null || TenancyUi.IsDeveloper(x.Ctx)) return;
        var status = Yaml.Str(n, "status").Trim();
        if (status.Length > 0 && !string.Equals(status, ActivityState.NEW.Code, StringComparison.OrdinalIgnoreCase)) return;
        var template = x.Resolve("template", Yaml.Str(n, "template").Trim()) as DefaultActivity;
        var permission = ActivityKinds.PermissionOf(template);
        if (ActivityEngine.IsDecidingTemplate(template))
            x.R.Errors.Add(string.Format(App.Translations.MsgExpDecidingActivityDeveloper, where, template.Name));
        else if (permission != null && !Access.CanIn(x.Ctx, x.Db, permission.Value, x.Tenant))
            x.R.Errors.Add(string.Format(App.Translations.MsgExpActivityKindPermission, where, template.Name, permission.Value));
    }

    private static string ActivityKey(YCtx x, object e)
    {
        var a = (Activity)e;
        string Base(Activity y) => y.DateCreated.ToString("yyyyMMdd'T'HHmm", System.Globalization.CultureInfo.InvariantCulture) + "/" + Slug(y.Name);
        if (!x.Cache.TryGetValue("activityBases", out var o))
        {
            o = InstanceYamlSections.OfTenant(x, x.Db.ActivitySet).Cast<Activity>().GroupBy(Base).ToDictionary(g => g.Key, g => g.OrderBy(y => y.Id).Select(y => y.Id).ToList());
            x.Cache["activityBases"] = o;
        }
        var b = Base(a);
        var ids = ((Dictionary<string, List<Guid>>)o).TryGetValue(b, out var l) ? l : new List<Guid>();
        var n = ids.IndexOf(a.Id) + 1;
        return n > 1 ? b + "~" + n : b;
    }
}
