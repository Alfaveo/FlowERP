namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

public static class MesProduction
{
    public const string ExternalPrefix = "flowerp:production-order:";
    public const string ProductionDone = "PRODUCTION_DONE";
    public const string ProductionDoneTemplate = "Production finished - ship / invoice";

    public static string ExternalId(ProductionOrder po, ProductionOrderItem line, int lineCount)
        => lineCount <= 1 ? ExternalPrefix + po.Id : ExternalPrefix + po.Id + ":" + line.Id;

    public static List<ProductionOrderItem> Lines(AppDatabase db, ProductionOrder po)
        => db.ProductionOrderItemSet.Where(i => i.Order == po).ToList().OrderBy(i => i.Name).ThenBy(i => i.Id).ToList();

    public static SalesOrder SalesOrderOf(AppDatabase db, ProductionOrder po)
    {
        var fromReservation = db.QueueReservationSet.Where(r => r.ProductionOrder == po).Select(r => r.StockIssue.Order).FirstOrDefault();
        if (fromReservation != null) return fromReservation;
        return db.QueueReservationItemSet.Where(q => q.ProductionOrderItem.Order == po).Select(q => q.StockIssueItem.StockIssue.Order).FirstOrDefault();
    }

    public static Tenant TenantOf(AppDatabase db, ProductionOrder po) => SalesOrderOf(db, po)?.Tenant ?? po.Tenant;

    public static Item OutputOf(ProductionOrderItem line) => line.BillOfMaterials?.Outputs?.Select(o => o.Item).FirstOrDefault(i => i != null);

    public static bool CanRelease(ProductionOrder po) => po != null && po.Status != ProductionOrderStatus.COMPLETED;

    public static string Release(AppDatabase db, IBusinessContext<UserProfile> ctx, ProductionOrder po)
    {
        if (po == null) throw new BusinessException(App.Translations.MsgIntNoProductionOrder);
        if (po.Status == ProductionOrderStatus.COMPLETED) throw new BusinessException(string.Format(App.Translations.MsgIntProductionCompleted, po.Number));
        var lines = Lines(db, po);
        if (lines.Count == 0) throw new BusinessException(string.Format(App.Translations.MsgIntProductionNoItems, po.Number));
        var so = SalesOrderOf(db, po);

        if (so?.Tenant != null) po.Tenant = so.Tenant;
        else if (po.Tenant == null) po.Tenant = TenantContext.Current(db, ctx);

        po.TenantCode = po.Tenant?.Code ?? "";
        if (po.DueDate == null || po.DueDate.Value.Year < 2000)
            po.DueDate = so?.RequiredDate != null && so.RequiredDate.Value.Year > 2000 ? so.RequiredDate.Value.Date : DateTime.Today.AddDays(14);
        if (po.Priority <= 0) po.Priority = 5;
        po.Status = ProductionOrderStatus.IN_PRODUCTION;

        var target = MesPartner.Target(db, po.Tenant);
        if (!target.Enabled)
        {
            App.Log.Info($"[MES] {po.Number} released to FlowERP's own production (tenant {po.Tenant?.Code} has no MES).");
            return string.Format(App.Translations.MsgIntProductionOwn, po.Number);
        }

        foreach (var line in lines)
        {
            var output = OutputOf(line) ?? throw new BusinessException(string.Format(App.Translations.MsgIntProductionNoOutput, line.Name));
            if (string.IsNullOrWhiteSpace(output.Code)) throw new BusinessException(string.Format(App.Translations.MsgIntProductionNoCode, output.Name));
            line.MesExternalId = ExternalId(po, line, lines.Count);
            if (string.IsNullOrWhiteSpace(line.MesStatus)) line.MesStatus = "QUEUED";
            MesPartner.Enqueue(target, MesPartner.PathUpsert, UpsertPayload(db, po, line, output, so), "upsert " + line.MesExternalId);
        }
        po.MesStatus = string.IsNullOrWhiteSpace(po.MesStatus) || po.MesStatus == "QUEUED" ? "QUEUED" : po.MesStatus;
        po.MesSentAt = DateTime.Now;
        return string.Format(App.Translations.MsgIntProductionReleased, po.Number, lines.Count, target.Source);
    }

    public static Dictionary<string, object> UpsertPayload(AppDatabase db, ProductionOrder po, ProductionOrderItem line, Item output, SalesOrder so)
    {
        var bom = line.BillOfMaterials;
        var perBatch = bom?.Outputs?.FirstOrDefault(o => o.Item == output)?.Quantity ?? 1m;
        if (perBatch <= 0) perBatch = 1m;
        var components = (bom?.Inputs ?? new List<BillOfMaterialsInput>())
            .Where(i => i.Item != null && !string.IsNullOrWhiteSpace(i.Item.Code))
            .Select(i => new Dictionary<string, object>
            {
                ["itemCode"] = i.Item.Code,
                ["itemName"] = i.Item.Name,
                ["quantity"] = Math.Round(i.Quantity / perBatch, 4),
                ["unit"] = i.Item.UnitOfMeasure == null ? null : (string.IsNullOrWhiteSpace(i.Item.UnitOfMeasure.Symbol) ? i.Item.UnitOfMeasure.Name : i.Item.UnitOfMeasure.Symbol),
            }).ToList();
        var customer = so?.Sale?.Customer?.Company?.Name;
        return new Dictionary<string, object>
        {
            ["externalId"] = line.MesExternalId,
            ["itemCode"] = output.Code,
            ["quantity"] = line.Quantity,
            ["dueDate"] = po.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["priority"] = po.Priority,
            ["plan"] = true,
            ["note"] = "",
            ["erpReference"] = $"FlowERP {po.Number}" + (so != null ? $" / order {so.Number}" : "") + (customer != null ? $" / {customer}" : ""),
            ["components"] = components,
            ["references"] = new Dictionary<string, object>
            {
                ["tenant"] = po.Tenant?.Code,
                ["productionOrderId"] = po.Id,
                ["productionOrderNumber"] = po.Number,
                ["productionOrderLineId"] = line.Id,
                ["bomName"] = bom?.Name,
                ["salesOrderId"] = so?.Id,
                ["salesOrderNumber"] = so?.Number,
                ["saleId"] = so?.Sale?.Id,
                ["customer"] = customer,
            },
        };
    }

    public sealed class AtpAnswer
    {
        public DateTime? PromiseDate;
        public string Bottleneck = "";
        public string Text = "";
    }

    public static AtpAnswer Ask(AppDatabase db, Tenant tenant, Item item, decimal quantity, DateTime? wantedBy)
    {
        if (item == null) throw new BusinessException(App.Translations.MsgIntAskNoItem);
        if (quantity <= 0) throw new BusinessException(App.Translations.MsgIntAskNoQuantity);
        var onStock = db.InventoryItemSet.Where(i => i.Item == item && i.QuantityAvailable > 0).ToList().Sum(i => i.QuantityAvailable);
        var toProduce = quantity - onStock;
        var answer = new AtpAnswer();
        if (toProduce <= 0)
        {
            answer.PromiseDate = DateTime.Today;
            answer.Bottleneck = "stock";
            answer.Text = $"on stock ({onStock:0.##} available) - promise {DateTime.Today:yyyy-MM-dd}";
            return answer;
        }
        var target = MesPartner.Target(db, tenant);
        var r = MesPartner.Call(target, MesPartner.PathAtp, new Dictionary<string, object>
        {
            ["itemCode"] = item.Code,
            ["quantity"] = toProduce,
            ["dueDate"] = wantedBy?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        });
        answer.PromiseDate = MesPartner.Date(r, "promisedDate")?.Date;

        var b = r.TryGetProperty("bottleneck", out var bn) ? bn : default;
        var wp = b.ValueKind == JsonValueKind.Object ? PlainOf(MesPartner.Str(b, "workplace"), 40) : null;
        var wpName = b.ValueKind == JsonValueKind.Object ? PlainOf(MesPartner.Str(b, "name"), 80) : null;
        var reason = b.ValueKind == JsonValueKind.Object ? MesPartner.Str(b, "reason") : null;
        var wait = b.ValueKind == JsonValueKind.Object ? MesPartner.Dec(b, "waitMinutes") : 0;
        answer.Bottleneck = string.IsNullOrEmpty(wp) ? "" : $"{wp} {wpName}".Trim() + (string.Equals((reason ?? "").Trim(), "queue", StringComparison.OrdinalIgnoreCase) ? $" (queue {wait:0} min)" : reason != null ? $" ({ReasonOf(reason)})" : "");
        var onTime = MesPartner.Str(r, "onTime");
        answer.Text = $"promise {answer.PromiseDate:yyyy-MM-dd}, bottleneck {(string.IsNullOrEmpty(wp) ? "-" : wp)}, {toProduce:0.##} to produce" + (onStock > 0 ? $" ({onStock:0.##} on stock)" : "")
            + (onTime == "true" ? ", on time" : onTime == "false" ? $", LATE for {wantedBy:yyyy-MM-dd}" : "");
        return answer;
    }

    private static string PlainOf(string text, int max)
    {
        if (text == null) return null;
        var s = PartnerHttp.PlainText(text);
        return s.Length > max ? s.Substring(0, max - 3) + "..." : s;
    }

    private static readonly HashSet<string> Reasons = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "capacity", "material", "tooling", "calendar", "maintenance" };

    private static string ReasonOf(string reason) => Reasons.Contains((reason ?? "").Trim()) ? reason.Trim().ToLowerInvariant() : "other";

    public static string AskForOrderLine(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrderItem line, DateTime? wantedBy)
    {
        if (line == null) throw new BusinessException(App.Translations.MsgIntNoOrderLine);
        var order = line.Order;
        var due = wantedBy ?? (order?.RequiredDate != null && order.RequiredDate.Value.Year > 2000 ? order.RequiredDate : null);
        var a = Ask(db, order?.Tenant ?? TenantContext.Current(db, ctx), line.Item, line.Quantity, due);
        line.AtpPromiseDate = a.PromiseDate;
        line.AtpBottleneck = a.Bottleneck;
        line.AtpQuote = a.Text;
        line.AtpQuotedAt = DateTime.Now;
        App.Log.Info($"[MES] ATP {order?.Number} / {line.Name}: {a.Text}");
        return string.Format(App.Translations.MsgIntAskOrderAnswer, line.Name, a.Text);
    }

    public static string AskForOfferLine(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOfferItem line, DateTime? wantedBy)
    {
        if (line == null) throw new BusinessException(App.Translations.MsgIntNoOfferLine);
        var offer = line.Offer;
        var a = Ask(db, offer?.Tenant ?? TenantContext.Current(db, ctx), line.Item, line.Quantity, wantedBy);
        line.AtpPromiseDate = a.PromiseDate;
        line.AtpBottleneck = a.Bottleneck;
        line.AtpQuote = a.Text;
        line.AtpQuotedAt = DateTime.Now;
        App.Log.Info($"[MES] ATP {offer?.Number} / {line.Name}: {a.Text}");
        return string.Format(App.Translations.MsgIntAskOfferAnswer, line.Name, a.Text);
    }

    private static ProductionOrderItem Find(AppDatabase db, JsonElement body)
    {
        var externalId = (MesPartner.Str(body, "externalId") ?? "").Trim();
        if (!externalId.StartsWith(ExternalPrefix, StringComparison.OrdinalIgnoreCase))
            throw new BusinessException($"externalId must be {ExternalPrefix}<id> (got '{externalId}').");
        var line = db.ProductionOrderItemSet.FirstOrDefault(i => i.MesExternalId == externalId);
        var tenant = TenantContext.Current(db);
        var owner = line?.Order == null ? null : TenantOf(db, line.Order);
        if (line == null || line.Order == null || tenant == null || !TenantContext.Same(owner, tenant) || !TenantModules.Has(owner, TenantModules.Production) || !TenantModules.Has(owner, TenantModules.Warehouse))
        {
            App.Log.Warning($"[MES] report on {externalId} refused for tenant {tenant?.Code}: no such production order of the tenant with the module production.");
            throw new BusinessException($"Production order {externalId} not found for tenant {tenant?.Code}.");
        }
        return line;
    }

    private static readonly string[] Rank = { "QUEUED", "NEW", "PLANNED", "RELEASED", "IN_PROGRESS", "DONE" };

    private static void Roll(AppDatabase db, ProductionOrder po, ProductionOrderItem reported, decimal progress)
    {
        var lines = Lines(db, po).Where(l => !string.IsNullOrWhiteSpace(l.MesExternalId)).ToList();
        if (lines.Count == 0) lines.Add(reported);
        var statuses = lines.Select(l => l.Id == reported.Id ? reported.MesStatus : l.MesStatus).ToList();
        po.MesStatus = statuses.All(s => s == "DONE") ? "DONE"
            : statuses.Any(s => s == "IN_PROGRESS") ? "IN_PROGRESS"
            : statuses.Any(s => s == "CANCELLED") ? "CANCELLED"
            : statuses.OrderBy(s => Array.IndexOf(Rank, s ?? "")).First() ?? "";
        po.MesProgress = lines.Count == 1 ? progress
            : Math.Round((lines.Where(l => l.Id != reported.Id).Count(l => l.MesStatus == "DONE") * 100m + progress) / lines.Count, 1);
        var promised = lines.Select(l => l.Id == reported.Id ? reported.PromisedDate : l.PromisedDate).Where(d => d != null).ToList();
        if (promised.Count > 0) po.PromisedDate = promised.Max();
        po.QuantityDone = lines.Sum(l => l.QuantityDone);
        po.MesUpdatedAt = DateTime.Now;
    }

    private static object State(ProductionOrder po, ProductionOrderItem line, object moved = null) => new Dictionary<string, object>
    {
        ["productionOrder"] = po.Number,
        ["status"] = po.Status?.Code,
        ["mesStatus"] = po.MesStatus,
        ["progress"] = po.MesProgress,
        ["line"] = line.Name,
        ["lineStatus"] = line.MesStatus,
        ["quantityDone"] = line.QuantityDone,
        ["quantityReceived"] = line.QuantityReceived,
        ["moved"] = moved,
    };

    public static object ApplyStatus(AppDatabase db, JsonElement body)
    {
        var line = Find(db, body);
        var po = line.Order;
        var status = (MesPartner.Str(body, "status") ?? "").Trim().ToUpperInvariant();

        if (line.MesStatus != "DONE" || status == "DONE") line.MesStatus = status;
        line.MesNumber = MesPartner.Str(body, "mesNumber") ?? line.MesNumber ?? "";
        line.PromisedDate = MesPartner.Date(body, "promisedDate")?.Date ?? line.PromisedDate;
        if (line.QuantityReceived <= 0) line.QuantityDone = Math.Max(line.QuantityDone, MesPartner.Dec(body, "quantityDone"));
        if (string.IsNullOrWhiteSpace(po.MesNumber) || Lines(db, po).Count == 1) po.MesNumber = line.MesNumber;
        po.QuantityScrap = Math.Max(po.QuantityScrap, MesPartner.Dec(body, "quantityScrap"));
        Roll(db, po, line, line.MesStatus == "DONE" ? 100 : MesPartner.Dec(body, "progress"));
        if (status == "CANCELLED") po.MesNote = Append(po.MesNote, $"{DateTime.Now:yyyy-MM-dd HH:mm} the MES cancelled {line.MesNumber}.");
        App.Log.Info($"[MES] {po.Number} / {line.MesNumber}: {status} {po.MesProgress}%");
        return State(po, line);
    }

    public static object ApplyOperationCompleted(AppDatabase db, JsonElement body)
    {
        var line = Find(db, body);
        var po = line.Order;
        var issued = IssueComponents(db, po, line, MesPartner.Lines(body, "consumedTotal"));
        if (line.MesStatus != "DONE") line.MesStatus = "IN_PROGRESS";
        line.MesNumber = MesPartner.Str(body, "mesNumber") ?? line.MesNumber ?? "";
        Roll(db, po, line, MesPartner.Dec(body, "progress"));
        po.MesNote = Append(po.MesNote, $"{MesPartner.Str(body, "at") ?? DateTime.Now.ToString("s")} op {MesPartner.Str(body, "sequence")} {MesPartner.Str(body, "operation")} at {MesPartner.Str(body, "workplace")}: {MesPartner.Dec(body, "quantityDone"):0.##} good, {MesPartner.Dec(body, "quantityScrap"):0.##} scrap" + (issued.Count > 0 ? ", issued " + string.Join(", ", issued) : ""));
        return State(po, line, issued);
    }

    public static object ApplyDone(AppDatabase db, JsonElement body)
    {
        var line = Find(db, body);
        var po = line.Order;
        var issued = IssueComponents(db, po, line, MesPartner.Lines(body, "consumedTotal"));
        var good = MesPartner.Dec(body, "quantityDone");
        line.MesStatus = "DONE";
        line.MesNumber = MesPartner.Str(body, "mesNumber") ?? line.MesNumber ?? "";
        line.QuantityDone = good;
        var received = Receive(db, po, line, good);
        Roll(db, po, line, 100);
        po.QuantityScrap = MesPartner.Dec(body, "quantityScrap", po.QuantityScrap);
        po.QuantityReceived = Lines(db, po).Sum(l => l.Id == line.Id ? line.QuantityReceived : l.QuantityReceived);
        var allDone = Lines(db, po).Where(l => !string.IsNullOrWhiteSpace(l.MesExternalId)).All(l => l.Id == line.Id || l.MesStatus == "DONE");
        if (allDone && po.Status != ProductionOrderStatus.COMPLETED)
        {
            po.Status = ProductionOrderStatus.COMPLETED;
            po.MesNote = Append(po.MesNote, $"{DateTime.Now:yyyy-MM-dd HH:mm} done in the MES: {po.QuantityDone:0.##} good, {po.QuantityScrap:0.##} scrap, {po.QuantityReceived:0.##} received.");
            Finished(db, po);
        }
        App.Log.Info($"[MES] {po.Number} / {line.MesNumber} done: {good} good, received {received}, issued {string.Join(", ", issued)}");
        return State(po, line, new { issued, received });
    }

    private static string Tag(ProductionOrderItem line) => "[" + line.Id.ToString().Substring(0, 8) + "]";

    private static Item ItemByCode(AppDatabase db, Tenant tenant, string code) =>
        Scope.OfTenant(db, tenant, db.ItemSet).Where(i => i.Code == code).ToList().FirstOrDefault()
        ?? Scope.Stamped(null, db.ItemSet).Where(i => i.Code == code).ToList().FirstOrDefault();

    public static List<string> IssueComponents(AppDatabase db, ProductionOrder po, ProductionOrderItem line, Dictionary<string, decimal> totals)
    {
        var moved = new List<string>();
        if (totals.Count == 0) return moved;
        var tenant = TenantOf(db, po);
        var tag = Tag(line);
        var before = db.StockIssueItemSet.Where(i => i.StockIssue.ProductionOrder == po && i.StockIssue.Status != WarehouseDocumentStatus.CANCELED).ToList()
            .Where(i => (i.Name ?? "").EndsWith(tag) && i.Item != null).GroupBy(i => i.Item.Code).ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity), StringComparer.OrdinalIgnoreCase);
        var deltas = totals.Select(t => (Code: t.Key, Delta: t.Value - (before.TryGetValue(t.Key, out var b) ? b : 0))).Where(x => x.Delta > 0.0005m).ToList();
        if (deltas.Count == 0) return moved;
        var so = SalesOrderOf(db, po);
        if (so?.Sale?.Customer == null)
        {
            po.MesNote = Append(po.MesNote, "components not issued: the production order has no sales order (a stock issue needs one).");
            return moved;
        }
        StockIssue issue = null;
        foreach (var (code, delta) in deltas)
        {
            var item = ItemByCode(db, tenant, code);
            if (item == null)
            {
                po.MesNote = Append(po.MesNote, $"component {code} consumed in the MES is not an item of FlowERP - not issued.");
                continue;
            }
            issue ??= db.StockIssueSet.Add(new StockIssue
            {
                Customer = so.Sale.Customer,
                Order = so,
                ProductionOrder = po,
                Status = WarehouseDocumentStatus.FULFILLED,
                Type = StockIssueType.PRODUCTION,
            });
            var issueItem = db.StockIssueItemSet.Add(new StockIssueItem { Item = item, Name = item.Name + " " + tag, Quantity = delta, StockIssue = issue });
            var remaining = delta;
            foreach (var inv in db.InventoryItemSet.Where(i => i.Item == item && i.QuantityAvailable > 0 && i.Warehouse != null).OrderBy(i => i.DateCreated).ToList())
            {
                if (remaining <= 0) break;
                var q = Math.Min(remaining, inv.QuantityAvailable);
                db.StockIssueItemAllocationSet.Add(new StockIssueItemAllocation { StockIssueItem = issueItem, InventoryItem = inv, Warehouse = inv.Warehouse, Quantity = q, Name = item.Name });
                inv.QuantityAvailable -= q;
                if (inv.QuantityAvailable <= 0 && inv.QuantityReserved <= 0) inv.Status = InventoryItemStatus.DEPLETED;
                remaining -= q;
            }
            if (remaining > 0) po.MesNote = Append(po.MesNote, $"stock of {code} short by {remaining:0.###} - issued without stock.");
            moved.Add($"{code} {delta:0.###}");
        }
        db.SaveChanges();
        return moved;
    }

    public static decimal Receive(AppDatabase db, ProductionOrder po, ProductionOrderItem line, decimal good)
    {
        var received = db.StockReceiptItemSet.Where(i => i.ProductionRequestItem == line).ToList().Sum(i => i.Quantity);
        var delta = good - received;
        line.QuantityReceived = received;
        if (delta <= 0.0005m) return 0;
        var output = OutputOf(line) ?? throw new BusinessException($"Line {line.Name} has no output item.");
        var tenant = TenantOf(db, po);
        if (!Scope.OfTenant(db, tenant, db.WarehouseSet).Any()) throw new BusinessException("FlowERP has no warehouse to receive the finished goods into.");
        var receipt = db.StockReceiptSet.Add(new StockReceipt
        {
            Status = WarehouseDocumentStatus.FULFILLED,
            Supplier = OwnProduction(db, tenant),
            ProductionRequest = po,
            Total = 0,
        });
        var receiptItem = db.StockReceiptItemSet.Add(new StockReceiptItem
        {
            Item = output,
            Name = output.Name,
            Quantity = delta,
            UnitPrice = 0,
            Total = 0,
            StockReceipt = receipt,
            Unit = output.UnitOfMeasure ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument),
            ProductionRequestItem = line,
        });
        if (!receipt.Items.Contains(receiptItem)) receipt.Items.Add(receiptItem);

        InventoryManagementService.ReceiveDraft(db, receipt);
        db.SaveChanges();
        line.QuantityReceived = received + delta;
        AllocateToSalesIssue(db, line, receiptItem);
        return delta;
    }

    private static void AllocateToSalesIssue(AppDatabase db, ProductionOrderItem line, StockReceiptItem receiptItem)
    {
        var waiting = db.QueueReservationItemSet.Where(q => q.ProductionOrderItem == line).Select(q => q.StockIssueItem).ToList().Where(i => i != null).ToList();
        var stock = db.InventoryItemSet.Where(i => i.StockReceiptItem == receiptItem && i.QuantityAvailable > 0).ToList();
        foreach (var issueItem in waiting)
        {
            var missing = issueItem.Quantity - db.StockIssueItemAllocationSet.Where(a => a.StockIssueItem == issueItem).ToList().Sum(a => a.Quantity);
            foreach (var inv in stock)
            {
                if (missing <= 0) break;
                var q = Math.Min(missing, inv.QuantityAvailable);
                if (q <= 0) continue;
                db.StockIssueItemAllocationSet.Add(new StockIssueItemAllocation { StockIssueItem = issueItem, InventoryItem = inv, Warehouse = inv.Warehouse, Quantity = q, Name = issueItem.Name });
                inv.QuantityAvailable -= q;
                inv.QuantityReserved += q;
                missing -= q;
            }
            db.SaveChanges();
            var issue = issueItem.StockIssue;
            if (issue != null && issue.Status == WarehouseDocumentStatus.AWAITING_STOCK
                && issue.Items.All(i => db.StockIssueItemAllocationSet.Where(a => a.StockIssueItem == i).ToList().Sum(a => a.Quantity) >= i.Quantity))
                issue.Status = WarehouseDocumentStatus.RESERVED;
        }
    }

    public static Supplier OwnProduction(AppDatabase db, Tenant tenant)
    {
        var name = (tenant?.Name ?? "Own company") + " - own production";
        var company = Scope.OfTenant(db, tenant, db.CompanySet).Where(c => c.Name == name).ToList().FirstOrDefault(c => c.Supplier != null);
        if (company != null) return company.Supplier;
        var currency = tenant?.DefaultCurrency ?? db.CurrencySet.FirstOrDefault(c => c.IsDefault) ?? db.CurrencySet.FirstOrDefault();
        company = db.CompanySet.Add(new Company { Name = name, IsSupplier = true, Tenant = tenant, TenantCode = tenant?.Code ?? "", Note = "Receipts of finished goods made in production (MES)." });
        var supplier = db.SupplierSet.Add(new Supplier { Company = company, StandardDueDays = 0, StandardLeadTimeDays = 0, Currency = currency });
        company.Supplier = supplier;
        db.SaveChanges();
        return supplier;
    }

    public static Activity Finished(AppDatabase db, ProductionOrder po)
    {
        var so = SalesOrderOf(db, po);
        var template = EnsureTemplate(db);
        var description = $"**Why:** production order {po.Number} is done in the MES ({po.QuantityDone:0.##} good, {po.QuantityScrap:0.##} scrap); {po.QuantityReceived:0.##} received to stock and allocated to the order."
            + "\n\n**Proposed action:** commit the stock issue and ship the delivery note, then invoice the order. Nothing was sent.";
        var links = so != null ? ActivityEngine.Links.Of(so) : new ActivityEngine.Links();
        return ActivityEngine.Create(db, template, links, DateTime.Today.AddDays(template.DueInDays), out _, description, ActivitySource.SYSTEM);
    }

    public static DefaultActivity EnsureTemplate(AppDatabase db)
    {
        var template = ActivityTemplates.ByTrigger(db, ProductionDone);
        if (template != null) return template;
        return db.DefaultActivitySet.Add(new DefaultActivity
        {
            Name = ProductionDoneTemplate,
            Description = "The MES finished the production order of this sales order and the goods are on stock. Ship the delivery and invoice the order; Done when shipped.",
            TriggerEvent = ProductionDone,
            DueInDays = 2,
            Archived = false,
            Type = ActivityType.TASK,
            OwnerRule = ActivityOwnerRule.SALES,
            Visibility = ActivityVisibility.BUSINESS,
        });
    }

    private static string Append(string note, string line)
    {
        var text = string.IsNullOrWhiteSpace(note) ? line : note + "\n" + line;
        return text.Length > 4000 ? text.Substring(text.Length - 4000) : text;
    }
}
