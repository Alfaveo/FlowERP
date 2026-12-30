namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class CaseLines
{
    private static IEnumerable<T> Safe<T>(IEnumerable<T> items) => ProcessQuery.Safe(items);

    public static bool Live(SalesOrder order) => order != null && order.Status != SalesOrderStatus.CANCELLED && order.Status != SalesOrderStatus.DECLINED;

    public static bool HandMade(SalesOrder order) => order != null && string.IsNullOrEmpty(order.CrmId);

    public static bool Running(Sale sale) => sale != null && (
        Safe(sale.Orders).Any(o => o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.PROCESSED || o.Status == SalesOrderStatus.AWAITING_STOCK)
        || Safe(sale.Subscriptions).Any());

    public static SalesOrder WorkingOrder(AppDatabase db, Sale sale, bool create = true)
    {
        if (sale == null)
            throw new BusinessException(App.Translations.MsgCaseNoBusinessCase);
        var open = Safe(sale.Orders)
            .Where(o => HandMade(o) && (o.Status == SalesOrderStatus.NEW || o.Status == SalesOrderStatus.CONFIRMED))
            .Where(o => o.OutgoingInvoice == null || o.OutgoingInvoice.Status == OutgoingInvoiceStatus.DRAFT || Safe(o.Items).Any(i => i.OutgoingInvoiceItem == null))
            .OrderByDescending(o => o.DateCreated)
            .FirstOrDefault();
        return open != null || !create ? open : NewWorkingOrder(db, sale);
    }

    private static SalesOrder NewWorkingOrder(AppDatabase db, Sale sale)
    {
        var order = db.SalesOrderSet.Add(new SalesOrder
        {
            Sale = sale,
            Tenant = sale.Tenant,
            TenantCode = sale.Tenant?.Code ?? "",
            Currency = sale.Currency,
            Status = SalesOrderStatus.NEW,
            InvoiceOnCompletion = ProcessQuery.InvoiceOnCompletion(ProcessQuery.Of(db, sale)),
            CrmId = string.Empty,
        });
        sale.Orders.Add(order);
        App.Log.Info($"[Process] case {sale.RunningNumber}: working order created ({(order.InvoiceOnCompletion ? "invoiced when done" : "invoiced on confirmation")}).");
        return order;
    }

    public static SalesOrderItem Add(AppDatabase db, Sale sale, Service service, string name, decimal quantity, decimal unitPrice,
        decimal discountPercent = 0m, UnitOfMeasure unit = null, string description = null, BillingFrequency frequency = null, DateTime? from = null, bool live = true,
        string fromPriceList = null, decimal? fromListPrice = null)
    {
        CheckNew(sale, service, name, quantity, discountPercent);

        var recurring = IsSet(frequency) || IsSubscriptionService(service);

        var (price, listPrice, priceSource) = fromPriceList != null
            ? (unitPrice >= 0m ? unitPrice : throw new BusinessException(App.Translations.MsgCaseUnitPriceNotNegative), fromListPrice, fromPriceList)
            : PriceOf(db, sale, service, unitPrice);

        var lineUnit = unit ?? service?.UnitOfMeasure ?? DefaultUnit(db)
            ?? throw new BusinessException(App.Translations.MsgCaseChooseUnit);
        var lineService = recurring && !IsSubscriptionService(service) ? RecurringService(db, sale, service) : service;
        var order = WorkingOrder(db, sale);
        var line = db.SalesOrderItemSet.Add(new SalesOrderItem
        {
            Sale = sale,
            Order = order,
            Service = lineService,
            Name = string.IsNullOrWhiteSpace(name) ? service.Name : name.Trim(),
            Description = description ?? string.Empty,
            Quantity = quantity,
            UnitPrice = price,
            ListPrice = listPrice,
            PriceSource = priceSource ?? string.Empty,
            DiscountPercent = discountPercent,
            UnitOfMeasure = lineUnit,
            ReviewStatus = ReviewStatus.IS_KNOWN,
            CrmId = string.Empty,
            Delivery = string.Empty,
        });
        if (recurring)
            MakeRecurring(line, frequency, lineService, from);
        order.Items.Add(line);
        Touch(order);
        if (price == 0m)
            App.Log.Info($"[Process] case {sale.RunningNumber}: line '{line.Name}' at price 0 (no price given, none in the customer's price list).");
        if (live)
            GoLive(db, sale, order, line);
        CaseState.Sync(sale);
        return line;
    }

    public static SalesOrderItem AddGoods(AppDatabase db, Sale sale, Item item, decimal quantity, decimal unitPrice, decimal? listPrice, string priceSource)
    {
        if (item == null)
            throw new BusinessException(App.Translations.MsgCaseLineNeedsServiceOrName);
        CheckNew(sale, null, item.Name, quantity, 0m);
        if (unitPrice < 0m)
            throw new BusinessException(App.Translations.MsgCaseUnitPriceNotNegative);
        if (!GoodsSales.Sells(sale.Tenant, sale))
            throw new BusinessException(App.Translations.CaseCatalogMsgNoGoods);
        var lineUnit = item.UnitOfMeasure ?? DefaultUnit(db) ?? throw new BusinessException(App.Translations.MsgCaseChooseUnit);
        var order = WorkingOrder(db, sale);
        var line = db.SalesOrderItemSet.Add(new SalesOrderItem
        {
            Sale = sale,
            Order = order,
            Item = item,
            Name = item.Name ?? string.Empty,
            Description = string.Empty,
            Quantity = quantity,
            UnitPrice = unitPrice,
            ListPrice = listPrice,
            PriceSource = priceSource ?? string.Empty,
            DiscountPercent = 0m,
            UnitOfMeasure = lineUnit,
            ReviewStatus = ReviewStatus.IS_KNOWN,
            CrmId = string.Empty,
            Delivery = string.Empty,
        });
        order.Items.Add(line);
        Touch(order);
        CaseState.Sync(sale);
        return line;
    }

    private static void CheckNew(Sale sale, Service service, string name, decimal quantity, decimal discountPercent)
    {
        if (sale == null)
            throw new BusinessException(App.Translations.MsgCaseNoBusinessCase);
        if (sale.Status == SaleStatus.CANCELED || sale.Status == SaleStatus.DONE)
            throw new BusinessException(App.Translations.MsgCaseClosedOpenNew);
        if (service == null && string.IsNullOrWhiteSpace(name))
            throw new BusinessException(App.Translations.MsgCaseLineNeedsServiceOrName);
        if (quantity <= 0m)
            throw new BusinessException(App.Translations.MsgCaseLineQuantityPositive);
        if (discountPercent < 0m || discountPercent > 100m)
            throw new BusinessException(App.Translations.MsgCaseDiscountRange);
    }

    private static (decimal Price, decimal? ListPrice, string Source) PriceOf(AppDatabase db, Sale sale, Service service, decimal unitPrice)
    {
        if (unitPrice < 0m)
            throw new BusinessException(App.Translations.MsgCaseUnitPriceNotNegative);
        var hit = service != null && sale.Customer != null
            ? PricingQuery.FindServicePriceWithSource(db, sale.Customer, service, sale.Currency)
            : null;
        if (unitPrice == 0m)
        {
            if (hit == null)
                return (0m, null, string.Empty);
            if (hit.Value.Price < 0m)
                throw new BusinessException(App.Translations.MsgCaseUnitPriceNotNegative);
            return hit.Value;
        }
        if (hit != null && hit.Value.Price == unitPrice)
            return hit.Value;
        return (unitPrice, hit?.ListPrice, App.Translations.ManualPriceSource);
    }

    private static void MakeRecurring(SalesOrderItem line, BillingFrequency frequency, Service service, DateTime? from)
    {
        line.BillingFrequency = IsSet(frequency) ? frequency : IsSet(service?.BillingFrequency) ? service.BillingFrequency : BillingFrequency.MONTHLY;
        if (!from.HasValue)
            return;
        line.ValidFrom = from.Value.Date;
        line.BillingStart = from.Value.Date;
    }

    private static void GoLive(AppDatabase db, Sale sale, SalesOrder order, SalesOrderItem line)
    {
        if (!Running(sale))
            return;
        if (IsSubscriptionService(line.Service))
        {
            var subscription = ServiceManagementService.SubscriptionFor(db, order, line);
            App.Log.Info($"[Process] case {sale.RunningNumber}: subscription '{subscription.Name}' from {subscription.ValidFrom:yyyy-MM-dd}, first invoice {subscription.NextBilling:yyyy-MM-dd}.");
            return;
        }
        if (ServiceManagementService.IsMonthlyLine(line))
            ServiceManagementService.InvoiceSelected(db, order, new List<SalesOrderItem> { line });
    }

    private static bool IsSet(BillingFrequency frequency) => frequency != null && frequency.Code != BillingFrequency.UNKNOWN.Code;

    public static bool IsSubscriptionService(Service service) => service?.Type != null && service.Type.Code == ServiceType.SUBSCRIPTION.Code;

    public static Service RecurringService(AppDatabase db, Sale sale, Service like = null)
    {
        var tenant = sale?.Tenant;
        var existing = db.ServiceSet.Where(s => s.Code == "RECURRING").ToList()
            .FirstOrDefault(s => (s.Tenant?.Id ?? Guid.Empty) == (tenant?.Id ?? Guid.Empty));
        if (existing != null)
            return existing;
        var service = db.ServiceSet.Add(new Service
        {
            Code = "RECURRING",
            Name = "Recurring payment",
            Description = string.Empty,
            CrmId = string.Empty,
            Type = ServiceType.SUBSCRIPTION,
            BillingFrequency = BillingFrequency.MONTHLY,
            TaxType = like?.TaxType ?? VatRules.DomesticStandard(db, sale),
            UnitOfMeasure = like?.UnitOfMeasure ?? DefaultUnit(db),
            Delivery = DeliveryKind.NONE,
            ReviewStatus = ReviewStatus.IS_KNOWN,
            Tenant = tenant,
        });
        App.Log.Info($"[Process] tenant {tenant?.Code}: generic subscription service RECURRING created.");
        return service;
    }

    public static bool CanEdit(SalesOrderItem line) =>
        line != null && line.SalesSubscription == null && Live(line.Order)
        && (line.OutgoingInvoiceItem == null || line.OutgoingInvoiceItem.Invoice == null || CaseInvoices.IsWorkingDraft(line.OutgoingInvoiceItem.Invoice));

    public static string WhyNotEdit(SalesOrderItem line)
    {
        if (line == null) return App.Translations.MsgCaseNoLine;
        if (line.SalesSubscription != null) return App.Translations.MsgCaseLineIsSubscription;
        if (!Live(line.Order)) return App.Translations.MsgCaseLineOrderCancelled;
        var invoice = line.OutgoingInvoiceItem?.Invoice;
        if (invoice != null && invoice.Status == OutgoingInvoiceStatus.DRAFT && !CaseInvoices.IsWorkingDraft(invoice)) return string.Format(App.Translations.MsgCaseLineOnFaktAppDraft, invoice.Number);
        if (invoice != null && invoice.Status != OutgoingInvoiceStatus.DRAFT && invoice.Status != OutgoingInvoiceStatus.CANCELLED) return string.Format(App.Translations.MsgCaseLineOnIssuedInvoice, invoice.Number);
        return null;
    }

    public static string Edit(AppDatabase db, SalesOrderItem line, string name, string description, decimal quantity, decimal unitPrice, decimal discountPercent, UnitOfMeasure unit)
    {
        var why = WhyNotEdit(line);
        if (why != null) throw new BusinessException(why);
        Validate(name, quantity, unitPrice, discountPercent);
        var priceChanged = line.UnitPrice != unitPrice;
        line.Name = name.Trim();
        line.Description = description ?? string.Empty;
        line.Quantity = quantity;
        line.UnitPrice = unitPrice;
        if (priceChanged)
            line.PriceSource = App.Translations.ManualPriceSource;
        line.DiscountPercent = discountPercent;
        if (unit != null) line.UnitOfMeasure = unit;
        var item = line.OutgoingInvoiceItem;
        if (item != null && CaseInvoices.IsWorkingDraft(item.Invoice))
        {
            if (IsSummaryInvoiceItem(db, item))
                SyncSummaryDraftItem(db, item);
            else
                CaseInvoices.CopyOnto(item, line.Name, line.Description, line.Quantity, line.UnitPrice, line.DiscountPercent, line.UnitOfMeasure);
        }
        Touch(line.Order);
        return item != null ? $"Changed, also on draft {item.Invoice.Number}." : "Changed.";
    }

    public static bool IsSummaryInvoiceItem(AppDatabase db, OutgoingInvoiceItem item) =>
        item != null && db.SalesOrderItemSet.Count(l => l.OutgoingInvoiceItem == item) > 1;

    public static void SyncSummaryDraftItem(AppDatabase db, OutgoingInvoiceItem item)
    {
        if (item == null || !CaseInvoices.IsWorkingDraft(item.Invoice)) return;
        var linked = db.SalesOrderItemSet.Where(l => l.OutgoingInvoiceItem == item).ToList();
        if (linked.Count == 0) return;
        item.Quantity = linked.Sum(l => l.Quantity);
        if (item.Invoice != null) item.Invoice.DateModified = DateTime.Now;
    }

    public static void SyncInlineEdit(AppDatabase db, SalesOrderItem line, bool priceChanged)
    {
        if (line == null || line.SalesSubscription != null)
            return;
        if (priceChanged && HandMade(line.Order) && line.PriceSource != App.Translations.ManualPriceSource)
            line.PriceSource = App.Translations.ManualPriceSource;
        var item = line.OutgoingInvoiceItem;
        if (item != null && CaseInvoices.IsWorkingDraft(item.Invoice))
        {
            if (IsSummaryInvoiceItem(db, item))
            {
                SyncSummaryDraftItem(db, item);
                return;
            }
            if (item.Name != line.Name || item.Description != line.Description || item.Quantity != line.Quantity
                || item.UnitPrice != line.UnitPrice || item.DiscountPercent != line.DiscountPercent
                || item.UnitOfMeasure != line.UnitOfMeasure)
                CaseInvoices.CopyOnto(item, line.Name, line.Description, line.Quantity, line.UnitPrice, line.DiscountPercent, line.UnitOfMeasure);
        }
    }

    public static void Validate(string name, decimal quantity, decimal unitPrice, decimal discountPercent)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new BusinessException(App.Translations.MsgCaseLineNeedsName);
        if (quantity <= 0m) throw new BusinessException(App.Translations.MsgCaseQuantityPositive);
        if (unitPrice < 0m) throw new BusinessException(App.Translations.MsgCaseUnitPriceNotNegative);
        if (discountPercent < 0m || discountPercent > 100m) throw new BusinessException(App.Translations.MsgCaseDiscountRange);
    }

    private static void Touch(SalesOrder order)
    {
        if (order == null) return;
        order.DateModified = DateTime.Now;
        if (order.Sale != null) order.Sale.DateModified = DateTime.Now;
    }

    public static bool CanDelete(SalesOrderItem line) => line != null && line.SalesSubscription == null && line.Order != null
        && (line.OutgoingInvoiceItem == null || CaseInvoices.IsWorkingDraft(line.OutgoingInvoiceItem.Invoice));

    public static string Delete(AppDatabase db, SalesOrderItem line)
    {
        if (!CanDelete(line))
            throw new BusinessException(line?.SalesSubscription != null ? App.Translations.MsgCaseSubscriptionEndedNotDeleted : App.Translations.MsgCaseLineInvoicedCredit);
        var name = line.Name;
        if (line.OutgoingInvoiceItem != null)
            CaseInvoices.Detach(db, line.OutgoingInvoiceItem);
        var order = line.Order;

        db.SalesOrderItemSet.Delete(line);
        Touch(order);
        CaseState.Sync(order.Sale);
        return $"'{name}' deleted.";
    }

    public static string WhyNotDelete(AppDatabase db, SalesSubscription s)
    {
        if (s == null) return App.Translations.MsgCaseNoSubscription;
        var billed = db.OutgoingInvoiceItemSet.Where(i => i.SalesSubscription == s).ToList().FirstOrDefault(i => !CaseInvoices.IsWorkingDraft(i.Invoice));
        return billed != null ? string.Format(App.Translations.MsgCaseSubscriptionOnInvoice, billed.Invoice?.Number) : null;
    }

    public static bool CanDelete(AppDatabase db, SalesSubscription s) => WhyNotDelete(db, s) == null;

    public static string DeleteSubscription(AppDatabase db, SalesSubscription s)
    {
        var why = WhyNotDelete(db, s);
        if (why != null) throw new BusinessException(why);
        var name = s.Name;
        var sale = s.Sale;
        var removed = new CaseInvoices.Removed();
        Unlink(db, s, removed);
        var lines = db.SalesOrderItemSet.Where(l => l.SalesSubscription == s).ToList();

        var emptied = lines.Where(l => l.Order != null).Select(l => l.Order).Distinct()
            .Where(o => o.Items.All(i => lines.Contains(i)) && DocumentsOf(db, o) == null).ToList();
        foreach (var line in lines)
        {
            if (line.OutgoingInvoiceItem != null) CaseInvoices.Detach(db, line.OutgoingInvoiceItem, removed);
            line.SalesSubscription = null;
            Scope.SetByProcess(line, "SalesSubscription");
            if (emptied.Contains(line.Order)) continue;
            Touch(line.Order);
            db.SalesOrderItemSet.Delete(line);
        }
        foreach (var order in emptied)
            RemoveOrder(db, order);
        db.SalesSubscriptionSet.Delete(s);
        CaseInvoices.CancelEmptied(removed);
        Changed(sale);
        return $"Subscription '{name}' deleted ({lines.Count} order line(s))" + (emptied.Count > 0 ? $" with its empty order {string.Join(", ", emptied.Select(o => o.Number))}." : ".");
    }

    private static void Unlink(AppDatabase db, SalesSubscription s, CaseInvoices.Removed removed)
    {
        foreach (var item in db.OutgoingInvoiceItemSet.Where(i => i.SalesSubscription == s).ToList())
            CaseInvoices.Detach(db, item, removed);
        foreach (var a in db.ActivitySet.Where(a => a.SalesSubscription == s).ToList())
            a.SalesSubscription = null;
    }

    private static void Changed(Sale sale)
    {
        if (sale == null)
            return;
        sale.DateModified = DateTime.Now;
        CaseState.Sync(sale);
    }

    private static string DocumentsOf(AppDatabase db, SalesOrder order)
    {
        if (order.OutgoingInvoice != null && !CaseInvoices.IsWorkingDraft(order.OutgoingInvoice)) return string.Format(App.Translations.MsgCaseOrderInvoiced, order.OutgoingInvoice.Number);
        if (db.StockIssueSet.Any(i => i.Order == order)) return App.Translations.MsgCaseOrderGoodsIssued;
        if (db.SalesOrderCostSet.Any(c => c.Order == order)) return App.Translations.MsgCaseOrderHasCosts;
        return null;
    }

    public static string WhyNotDelete(AppDatabase db, SalesOrder order)
    {
        if (order == null) return App.Translations.MsgCaseNoOrder;
        return order.Items.ToList().Select(l => WhyNotDelete(db, l)).FirstOrDefault(w => w != null) ?? DocumentsOf(db, order);
    }

    private static string WhyNotDelete(AppDatabase db, SalesOrderItem line)
    {
        var item = line.OutgoingInvoiceItem;
        if (item != null && !CaseInvoices.IsWorkingDraft(item.Invoice)) return string.Format(App.Translations.MsgCaseNamedLineInvoiced, line.Name, item.Invoice?.Number);
        return line.SalesSubscription != null ? WhyNotDelete(db, line.SalesSubscription) : null;
    }

    public static bool CanDelete(AppDatabase db, SalesOrder order) => WhyNotDelete(db, order) == null;

    public static string DeleteOrder(AppDatabase db, SalesOrder order)
    {
        var why = WhyNotDelete(db, order);
        if (why != null) throw new BusinessException(why);
        var number = order.Number;
        var sale = order.Sale;
        var lines = order.Items.ToList();

        var gone = lines.Where(l => l.SalesSubscription != null).Select(l => l.SalesSubscription).Distinct().ToList()
            .Where(s => db.SalesOrderItemSet.Where(l => l.SalesSubscription == s).ToList().All(l => lines.Contains(l))).ToList();
        var removed = new CaseInvoices.Removed();
        foreach (var s in gone)
        {
            Unlink(db, s, removed);
            foreach (var l in lines.Where(l => l.SalesSubscription == s)) { l.SalesSubscription = null; Scope.SetByProcess(l, "SalesSubscription"); }
            db.SalesSubscriptionSet.Delete(s);
        }
        foreach (var line in lines.Where(l => l.OutgoingInvoiceItem != null))
            CaseInvoices.Detach(db, line.OutgoingInvoiceItem, removed);
        RemoveOrder(db, order);
        CaseInvoices.CancelEmptied(removed);
        Changed(sale);
        return $"Order {number} deleted ({lines.Count} line(s))" + (gone.Count > 0 ? $" with {gone.Count} subscription(s)." : ".");
    }

    public static string WhyNotDelete(AppDatabase db, Sale sale)
    {
        if (sale == null) return App.Translations.MsgCaseNoBusinessCase;
        if (!string.IsNullOrEmpty(sale.CrmId)) return App.Translations.MsgCaseFromCrm;
        if (!string.IsNullOrEmpty(sale.DeliveryApp)) return string.Format(App.Translations.MsgCaseDeliveredThrough, sale.DeliveryApp);
        var invoice = Safe(sale.SaleInvoiceBridges).Select(b => b.OutgoingInvoice).FirstOrDefault(i => i != null);
        if (invoice != null) return string.Format(App.Translations.MsgCaseHasInvoice, string.IsNullOrWhiteSpace(invoice.Number) ? App.Translations.MsgCaseDraftMark : invoice.Number);
        if (db.SalesDeliveryNoteSet.Any(d => d.Sale == sale)) return App.Translations.MsgCaseHasDeliveryNote;
        if (db.PurchaseSet.Any(p => p.Sale == sale)) return App.Translations.MsgCaseHasPurchase;

        if (db.IncomingInvoiceSet.Where(i => i.Sale == sale).ToList().Any(i => PurchaseCases.IsOwnCase(db, i, sale))
            || db.IncomingInvoiceItemSet.Where(l => l.Sale == sale).ToList().Any(l => PurchaseCases.IsOwnCase(db, l.Invoice, sale)))
            return App.Translations.MsgCaseHasSupplierInvoice;
        if (Safe(sale.Offers).Any() || Safe(sale.Enquiries).Any()) return App.Translations.MsgCaseHasEnquiryOrOffer;
        return Safe(sale.Orders).ToList().Select(o => WhyNotDelete(db, o))
            .Concat(Safe(sale.Subscriptions).ToList().Select(s => WhyNotDelete(db, s)))
            .FirstOrDefault(w => w != null);
    }

    public static bool CanDelete(AppDatabase db, Sale sale) => sale != null && sale.Status != SaleStatus.NEW && WhyNotDelete(db, sale) == null;

    public static string DeleteCase(AppDatabase db, Sale sale)
    {
        var why = WhyNotDelete(db, sale);
        if (why != null) throw new BusinessException(why);
        var number = sale.RunningNumber;
        var orders = Safe(sale.Orders).ToList();
        var subscriptions = Safe(sale.Subscriptions).ToList();
        foreach (var s in subscriptions)
        {
            foreach (var a in db.ActivitySet.Where(a => a.SalesSubscription == s).ToList()) a.SalesSubscription = null;
            foreach (var l in db.SalesOrderItemSet.Where(l => l.SalesSubscription == s).ToList()) { l.SalesSubscription = null; Scope.SetByProcess(l, "SalesSubscription"); }
        }
        foreach (var order in orders)
            RemoveOrder(db, order);
        foreach (var s in subscriptions)
            db.SalesSubscriptionSet.Delete(s);

        foreach (var i in db.IncomingInvoiceSet.Where(i => i.Sale == sale).ToList()) i.Sale = null;
        foreach (var l in db.IncomingInvoiceItemSet.Where(l => l.Sale == sale).ToList()) l.Sale = null;
        foreach (var settings in db.InvoicingSettingsSet.Where(x => x.Sale == sale).ToList())
            db.InvoicingSettingsSet.Delete(settings);
        foreach (var pick in db.SaleCatalogPickSet.Where(p => p.Sale == sale).ToList())
            db.SaleCatalogPickSet.Delete(pick);
        ReleaseActivities(db, sale, number);
        foreach (var f in db.FinanceItemSet.Where(f => f.Sale == sale).ToList()) f.Sale = null;
        foreach (var f in db.FinanceEntrySet.Where(f => f.Sale == sale).ToList()) f.Sale = null;
        db.SaleSet.Delete(sale);
        return $"Business case {number} deleted ({orders.Count} order(s), {subscriptions.Count} subscription(s)).";
    }

    private static void ReleaseActivities(AppDatabase db, Sale sale, string number)
    {
        foreach (var a in db.ActivitySet.Where(a => a.Sale == sale).ToList())
        {
            var ofCase = Scope.MayReference(db, sale, Scope.TenantOf(db, a));
            a.Sale = null;
            if (!ofCase || a.Status != ActivityState.NEW) continue;
            a.Status = ActivityState.CANCELLED;
            a.Outcome = ActivityOutcome.CANCELLED;
            a.ClosingReason = $"Business case {number} deleted.";
            a.ClosedAt = DateTime.Now;
        }
    }

    private static void RemoveOrder(AppDatabase db, SalesOrder order)
    {
        foreach (var a in db.ActivitySet.Where(a => a.SalesOrder == order).ToList()) a.SalesOrder = null;
        foreach (var c in db.CommunicationSet.Where(c => c.SalesOrder == order).ToList()) c.SalesOrder = null;
        foreach (var o in db.SalesOrderSet.Where(o => o.OriginOrder == order).ToList()) { o.OriginOrder = null; Scope.SetByProcess(o, "OriginOrder"); }
        if (order.OutgoingInvoice != null) { order.OutgoingInvoice = null; Scope.SetByProcess(order, "OutgoingInvoice"); }

        foreach (var line in order.Items.ToList()) { line.OutgoingInvoiceItem = null; Scope.SetByProcess(line, "OutgoingInvoiceItem"); db.SalesOrderItemSet.Delete(line); }
        db.SalesOrderSet.Delete(order);
    }

    private static bool Billable(SalesOrderItem line) => line != null && line.SalesSubscription == null && !IsSubscriptionService(line.Service) && line.Item == null
        && line.Quantity > 0m && line.UnitPrice != 0m && Live(line.Order);

    public static bool CanInvoice(SalesOrderItem line) => Billable(line) && line.OutgoingInvoiceItem == null;

    public static bool CanInvoiceAgain(AppDatabase db, SalesOrderItem line)
    {
        if (line?.OutgoingInvoiceItem?.Invoice?.Status != OutgoingInvoiceStatus.CANCELLED || !Billable(line))
            return false;
        var id = line.OutgoingInvoiceItem.Id;
        return !db.CreditNoteItemSet.Any(c => c.InvoiceItem != null && c.InvoiceItem.Id == id);
    }

    public static bool OffersInvoice(AppDatabase db, SalesOrderItem line) => CanInvoice(line) || CanInvoiceAgain(db, line);

    public static OutgoingInvoice Invoice(AppDatabase db, SalesOrderItem line, decimal? quantity = null, decimal? percent = null)
    {
        if (CanInvoiceAgain(db, line))
        {
            line.OutgoingInvoiceItem = null;
            line.InvoicedQuantity = 0m;
            Scope.SetByProcess(line, "OutgoingInvoiceItem");
        }
        if (!CanInvoice(line))
            throw new BusinessException(line?.SalesSubscription != null || IsSubscriptionService(line?.Service) ? App.Translations.MsgCaseSubscriptionBySchedule
                : line?.OutgoingInvoiceItem != null ? App.Translations.MsgCaseLineInvoicedAlready : App.Translations.MsgCaseLineNothingToInvoice);
        SplitOffPart(db, line, quantity, percent);
        var invoice = ServiceManagementService.InvoiceSelected(db, line.Order, new List<SalesOrderItem> { line })
            ?? throw new BusinessException(App.Translations.MsgCaseNothingToInvoiceMonthly);
        Touch(line.Order);
        CaseState.Sync(line.Order.Sale);
        return invoice;
    }

    private static void SplitOffPart(AppDatabase db, SalesOrderItem line, decimal? quantity, decimal? percent)
    {
        if (percent > 0m && percent < 100m)
        {
            var cs = ProcessUi.Czech(db, line.Order.Sale);
            var part = Rounding.R2(line.UnitPrice * percent.Value / 100m);
            var rest = Split(db, line);
            rest.UnitPrice = line.UnitPrice - part;
            rest.Name = $"{line.Name} – {(("rest"))} {(100m - percent.Value).ToString("0.##", CultureInfo.InvariantCulture)} %";
            line.UnitPrice = part;
            line.Name = $"{line.Name} – {(("part"))} {percent.Value.ToString("0.##", CultureInfo.InvariantCulture)} %";
        }
        else if (quantity > 0m && quantity < line.Quantity)
        {
            var rest = Split(db, line);
            rest.Quantity = line.Quantity - quantity.Value;
            line.Quantity = quantity.Value;
        }
        else if (quantity > line.Quantity || percent <= 0m || percent > 100m)
            throw new BusinessException(App.Translations.MsgCasePartInvalid);
    }

    public static OutgoingInvoice InvoiceAll(AppDatabase db, Sale sale)
    {

        var why = WhyOverAgreed(db, sale, AllToInvoice(sale));
        if (why != null)
            throw new BusinessException(why);
        OutgoingInvoice last = null;
        foreach (var order in Safe(sale?.Orders).Where(Live).ToList())
        {
            var lines = ServiceManagementService.InvoiceableLines(order).Where(CanInvoice).ToList();

            if (lines.Count > 0)
                last = ServiceManagementService.InvoiceSelected(db, order, lines, checkedAgreed: true) ?? last;
        }
        if (last == null)
            throw new BusinessException(App.Translations.MsgCaseNothingToInvoiceAll);
        CaseState.Sync(sale);
        return last;
    }

    public const string HeldCase = "held:case-cancel";
    public const string KeptCase = "kept:case-cancel";
    public const string KeptFaktApp = "kept:faktapp";

    public static bool Marked(string faktAppId) => faktAppId != null && (faktAppId.StartsWith("held:") || faktAppId.StartsWith("kept:"));

    private static string Unmarked(string faktAppId, string mark) =>
        faktAppId != null && faktAppId.StartsWith(mark + ":") ? faktAppId.Substring(mark.Length + 1) : "";

    public static string FaktAppLineId(string faktAppId)
    {
        if (!Marked(faktAppId))
            return faktAppId;
        foreach (var mark in new[] { HeldCase, KeptCase, KeptFaktApp, FaktAppSplit.Held })
            if (faktAppId == mark || faktAppId.StartsWith(mark + ":"))
                return Unmarked(faktAppId, mark);
        return "";
    }

    public static string DailyCheck(AppDatabase db, DateTime? now = null) => DailyCheck(db, Fin.Tenants(db), now, true);

    public const string NightJob = "case-lines";

    public static string NightCheck(AppDatabase db, Tenant company) => DailyCheck(db, new List<Tenant> { company }, null, false);

    private static string DailyCheck(AppDatabase db, List<Tenant> tenants, DateTime? now, bool save)
    {
        var before = (now ?? DateTime.Now).AddDays(-1);
        var faktApp = new List<OutgoingInvoice>();
        var drafts = new List<OutgoingInvoice>();
        foreach (var tenant in tenants)
        {

            faktApp.AddRange(Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet)
                .Where(i => i.Status != OutgoingInvoiceStatus.CANCELLED && i.Items.Any(x => x.FaktAppID == FaktAppSplit.Held)).ToList());
            drafts.AddRange(Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet)
                .Where(i => i.Status == OutgoingInvoiceStatus.DRAFT && (i.Number == null || i.Number == "") && !i.IsMined && i.DateCreated < before).ToList());
        }
        drafts = drafts.GroupBy(d => d.Id).Select(g => g.First()).ToList();
        var reportedFaktApp = faktApp.GroupBy(i => i.Id).Select(g => g.First()).Count(i => FaktAppSplit.ReportHeld(db, i));
        var reportedDrafts = 0;
        foreach (var draft in drafts)
        {

            if (DecidedDraft(db, draft))
                continue;
            var key = "#" + draft.Id.ToString("N").Substring(0, 8) + ": ";
            ReportWaiting(db, ActivityEngine.Links.Of(draft), new List<(string Key, string Text)>
            {
                (Key: key, Text: key + string.Format(App.Translations.MsgCaseUnnumberedDraftTaskLine, draft.DateCreated.ToString("d. M. yyyy"))),
            }, out var changed);
            if (changed)
                reportedDrafts++;
        }
        if (save)
            db.SaveChanges();
        if (reportedFaktApp + reportedDrafts > 0)
            App.Log.Warning($"[Process] daily check: {reportedFaktApp} invoice(s) with lines FaktApp left out that wait for a decision, {reportedDrafts} draft(s) without a number older than a day: their tasks name them.");
        return $"CaseLines.DailyCheck: {reportedFaktApp} invoice(s) with lines FaktApp left out, {reportedDrafts} draft(s) without a number";
    }

    private static bool DecidedDraft(AppDatabase db, OutgoingInvoice draft)
    {
        var invoiceId = draft.Id;
        var closed = db.ActivitySet.Where(a => a.OutgoingInvoice.Id == invoiceId && a.Template.TriggerEvent == ActivityEngine.InvoicingWaits && a.Status != ActivityState.NEW).ToList();
        var tenant = draft.Tenant;
        return closed.Any(a => a.Outcome != null && (a.Outcome.Code == ActivityOutcome.DONE.Code || a.Outcome.Code == ActivityOutcome.DISMISSED.Code)
            && a.Source != null && a.Source.Code == ActivitySource.SYSTEM.Code && Access.UserCanIn(db, a.ModifiedBy, Permission.InvoiceIssue, tenant));
    }

    private static Tenant WaitsOn(AppDatabase db, DefaultActivity template, OutgoingInvoice invoice) =>
        template?.TriggerEvent == ActivityEngine.FaktAppCheck && invoice != null && FaktAppSplit.HeldOf(invoice).Count > 0
            ? invoice.Tenant : null;

    public static bool KeepsWaitingTask(AppDatabase db, Activity activity)
    {
        if (activity == null || activity.Id == Guid.Empty)
            return true;
        var id = activity.Id;
        var stored = db.ActivitySet.Where(a => a.Id == id && a.Template != null && a.Template.TriggerEvent == ActivityEngine.FaktAppCheck)
            .Select(a => new
            {
                OwnerId = a.Owner == null ? (Guid?)null : a.Owner.Id,
                SaleId = a.Sale == null ? (Guid?)null : a.Sale.Id,
                CompanyId = a.Company == null ? (Guid?)null : a.Company.Id,
                SalesOrderId = a.SalesOrder == null ? (Guid?)null : a.SalesOrder.Id,
                SalesOfferId = a.SalesOffer == null ? (Guid?)null : a.SalesOffer.Id,
                OutgoingInvoiceId = a.OutgoingInvoice == null ? (Guid?)null : a.OutgoingInvoice.Id,
                IncomingInvoiceId = a.IncomingInvoice == null ? (Guid?)null : a.IncomingInvoice.Id,
                SalesSubscriptionId = a.SalesSubscription == null ? (Guid?)null : a.SalesSubscription.Id,
                PurchaseId = a.Purchase == null ? (Guid?)null : a.Purchase.Id,
            }).Take(1).ToList().FirstOrDefault();
        if (stored == null)
            return true;
        var row = db.ActivitySet.Where(a => a.Id == id).Take(1).ToList().FirstOrDefault();
        var tenant = row == null ? null : WaitsOn(db, row.Template, StoredInvoice(db, stored.OutgoingInvoiceId));
        if (tenant == null)
            return true;
        var keepsLinks = stored.SaleId == activity.Sale?.Id && stored.CompanyId == activity.Company?.Id
            && stored.SalesOrderId == activity.SalesOrder?.Id && stored.SalesOfferId == activity.SalesOffer?.Id
            && stored.OutgoingInvoiceId == activity.OutgoingInvoice?.Id && stored.IncomingInvoiceId == activity.IncomingInvoice?.Id
            && stored.SalesSubscriptionId == activity.SalesSubscription?.Id && stored.PurchaseId == activity.Purchase?.Id;
        var keeps = keepsLinks && WhoSeesKept(db, activity, stored.OwnerId, tenant);
        if (!keeps)
            App.Log.Warning($"[Process] a save of '{activity.Name}' changes its records, owner or visibility while money waits for its decision: refused.");
        return keeps;
    }

    private static OutgoingInvoice StoredInvoice(AppDatabase db, Guid? id) => id == null ? null : db.OutgoingInvoiceSet.Where(i => i.Id == id.Value).Take(1).ToList().FirstOrDefault();

    private static bool WhoSeesKept(AppDatabase db, Activity activity, Guid? storedOwnerId, Tenant tenant)
    {
        BusinessUser<UserProfile> owner;
        try { owner = activity.Owner; }
        catch (Exception) { return false; }
        var ownerKept = owner == null || owner.Id == storedOwnerId || Access.UserCanIn(db, owner, Permission.InvoiceIssue, tenant);
        var id = activity.Id;
        var visibility = activity.Visibility;
        return ownerKept && db.ActivitySet.Any(a => a.Id == id && a.Visibility == visibility);
    }

    public static bool MayDeleteWaitingTask(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        if (activity == null || activity.Status != ActivityState.NEW)
            return true;
        var tenant = WaitsOn(db, activity.Template, activity.OutgoingInvoice);
        if (tenant == null)
            return true;
        var may = ctx != null && Access.CanIn(ctx, db, Permission.InvoiceIssue, tenant);
        if (!may)
            App.Log.Warning($"[Process] a delete of '{activity.Name}' refused: money waits for its decision (InvoiceIssue decides).");
        return may;
    }

    private static string WaitingKey(SalesOrderItem line) => $"\"{line.Name}\" ({line.Order?.Number}, #{line.Id.ToString("N").Substring(0, 8)}): ";

    private static List<SalesOrderItem> AllToInvoice(Sale sale) => Safe(sale?.Orders).Where(Live)
        .SelectMany(o => ServiceManagementService.InvoiceableLines(o).Where(CanInvoice)).ToList();

    public static bool CanInvoiceAll(AppDatabase db, Sale sale)
    {
        var lines = AllToInvoice(sale);
        return lines.Count > 0 && WhyNotInvoiceAll(db, sale) == null;
    }

    public static string WhyNotInvoiceAll(AppDatabase db, Sale sale) =>
        WhyOverAgreed(db, sale, AllToInvoice(sale));

    private static SalesOrderItem Split(AppDatabase db, SalesOrderItem line)
    {
        var rest = db.SalesOrderItemSet.Add(new SalesOrderItem
        {
            Sale = line.Sale ?? line.Order?.Sale,
            Order = line.Order,
            Service = line.Service,
            Item = line.Item,
            Name = line.Name,
            Description = line.Description ?? string.Empty,
            Quantity = line.Quantity,
            UnitPrice = line.UnitPrice,
            ListPrice = line.ListPrice,
            PriceSource = line.PriceSource ?? string.Empty,
            DiscountPercent = line.DiscountPercent,
            UnitOfMeasure = line.UnitOfMeasure,
            ReviewStatus = ReviewStatus.IS_KNOWN,
            CrmId = string.Empty,
            Delivery = line.Delivery ?? string.Empty,
        });
        line.Order.Items.Add(rest);
        return rest;
    }

    public static CommandResult Split(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrderItem line, decimal splitQuantity)
    {
        if (!CanEditCaseLine(db, ctx, line) || !Access.CanWrite(ctx, db))
            throw new BusinessException(WhyNotEdit(line) ?? App.Translations.CashBalanceNoWrite);
        if (splitQuantity <= 0m || splitQuantity >= line.Quantity)
            throw new BusinessException(string.Format(App.Translations.CaseLineSplitInvalid, QuantityText(line)));
        var rest = Split(db, line);
        rest.Quantity = splitQuantity;
        line.Quantity = line.Quantity - splitQuantity;
        if (line.OutgoingInvoiceItem != null && CaseInvoices.IsWorkingDraft(line.OutgoingInvoiceItem.Invoice))
        {
            if (IsSummaryInvoiceItem(db, line.OutgoingInvoiceItem))
                SyncSummaryDraftItem(db, line.OutgoingInvoiceItem);
            else
                CaseInvoices.CopyOnto(line.OutgoingInvoiceItem, line.Name, line.Description, line.Quantity, line.UnitPrice, line.DiscountPercent, line.UnitOfMeasure);
        }
        Touch(line.Order);
        CaseState.Sync(line.Order?.Sale);
        db.SaveChanges();
        return new CommandResult(true, string.Format(App.Translations.CaseLineSplitDone, QuantityText(line), QuantityText(rest)));
    }

    public static string DocumentsText(AppDatabase db, SalesOrderItem line)
    {
        if (line == null) return "";
        var parts = new List<string>();
        var offerNo = (line.OfferItem?.Offer?.Number ?? "").Trim();
        if (offerNo.Length > 0) parts.Add(offerNo);
        var orderNo = (line.Order?.Number ?? "").Trim();
        if (orderNo.Length > 0) parts.Add(orderNo);
        var issueIds = Safe(line.IssueItems).Select(x => x.Id).Where(id => id != Guid.Empty).ToList();
        if (issueIds.Count > 0)
        {
            var dnNumbers = db.SalesDeliveryNoteItemSet
                .Where(d => d.StockIssueItem != null && issueIds.Contains(d.StockIssueItem.Id) && d.DeliveryNote != null)
                .Select(d => d.DeliveryNote.Number).ToList()
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
            if (dnNumbers.Count > 0) parts.Add(string.Join(", ", dnNumbers));
        }
        else if (line.DeliveredQuantity > 0m)
        {
            parts.Add($"{Number(line.DeliveredQuantity)}/{Number(line.Quantity)}");
        }
        var inv = line.OutgoingInvoiceItem?.Invoice;
        if (inv != null && inv.Status != OutgoingInvoiceStatus.CANCELLED)
        {
            var invNo = (inv.Number ?? "").Trim();
            if (invNo.Length > 0) parts.Add(invNo);
        }
        return string.Join(" → ", parts);
    }

    public static string Credit(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrderItem line, string reason)
    {
        var item = line?.OutgoingInvoiceItem;
        var invoice = item?.Invoice;
        if (invoice == null || invoice.Status == OutgoingInvoiceStatus.DRAFT || invoice.Status == OutgoingInvoiceStatus.CANCELLED)
            throw new BusinessException(App.Translations.MsgCaseCreditIssuedOnly);
        var note = CreditNotes.CreateForItems(db, ctx, invoice, new List<OutgoingInvoiceItem> { item },
            string.IsNullOrWhiteSpace(reason) ? $"{item.Name}: correction of invoice {invoice.Number}" : reason);
        var linked = db.SalesOrderItemSet.Where(l => l.OutgoingInvoiceItem == item).ToList();
        var targets = linked.Count > 0 ? linked : new List<SalesOrderItem> { line };
        SalesOrderItem firstCopy = null;
        foreach (var src in targets)
        {
            var copy = Split(db, src);
            copy.Quantity = src.Quantity;
            firstCopy ??= copy;
            Touch(src.Order);
        }
        CaseState.Sync(line.Order.Sale);
        return string.Format(App.Translations.MsgCaseCredited, note.Number, firstCopy?.Name ?? line.Name);
    }

    public static bool Active(SalesSubscription s, DateTime? day = null)
    {
        var d = (day ?? DateTime.Today).Date;
        return s != null && (!s.ValidTo.HasValue || s.ValidTo.Value.Date >= d);
    }

    public static bool Running(SalesSubscription s, DateTime? day = null)
    {
        var d = (day ?? DateTime.Today).Date;
        return s != null && (!s.ValidFrom.HasValue || s.ValidFrom.Value.Date <= d) && (!s.ValidTo.HasValue || s.ValidTo.Value.Date >= d);
    }

    public static List<SalesSubscription> CurrentForTotals(IEnumerable<SalesSubscription> subs, DateTime? day = null)
    {
        var active = (subs ?? Enumerable.Empty<SalesSubscription>()).Where(s => Active(s, day)).ToList();
        var running = active.Where(s => Running(s, day)).ToList();
        return running.Count > 0 ? running : active;
    }

    public static bool CountsInTotals(Sale sale, SalesSubscription s, DateTime? day = null) =>
        s != null && CurrentForTotals(ProcessQuery.Safe(sale?.Subscriptions), day).Any(x => x.Id == s.Id);

    public static string EditSubscription(AppDatabase db, SalesSubscription s, string name, string description, decimal quantity, decimal unitPrice, decimal discountPercent, Service service = null)
    {
        if (s == null) throw new BusinessException(App.Translations.MsgCaseNoSubscription);
        if (!Active(s)) throw new BusinessException(string.Format(App.Translations.MsgCaseSubscriptionEnded, $"{s.ValidTo:d. M. yyyy}"));
        Validate(name, quantity, unitPrice, discountPercent);
        var priceChanged = s.UnitPrice != unitPrice;
        var oldName = SubscriptionPeriod.InvoiceBase(s);
        s.Name = name.Trim();
        s.Description = description ?? string.Empty;
        s.Quantity = quantity;
        s.UnitPrice = unitPrice;
        if (service != null && service != s.Service)
        {
            s.Service = service;
            if (service.UnitOfMeasure != null) s.UnitOfMeasure = service.UnitOfMeasure;
            if (service.TaxType != null) s.TaxType = service.TaxType;
        }
        if (priceChanged)
            s.PriceSource = App.Translations.ManualPriceSource;
        s.DiscountPercent = discountPercent;
        foreach (var line in Safe(s.OrderItems).ToList())
        {
            line.Name = s.Name; line.Description = s.Description; line.Quantity = quantity; line.UnitPrice = unitPrice; line.DiscountPercent = discountPercent;
            if (service != null) line.Service = service;
            if (priceChanged) line.PriceSource = App.Translations.ManualPriceSource;
        }
        var drafts = ChangeDraftLines(s, oldName);
        if (s.Sale != null) s.Sale.DateModified = DateTime.Now;
        return drafts > 0 ? $"Changed from the next invoice on; {drafts} draft line(s) changed too." : "Changed from the next invoice on.";
    }

    private static int ChangeDraftLines(SalesSubscription s, string oldName)
    {
        var items = Safe(s.InvoiceItems).Where(i => i.Invoice != null && CaseInvoices.IsWorkingDraft(i.Invoice) && !SubscriptionOverflow.IsUsage(s, i)).ToList();
        foreach (var item in items)
        {

            var suffix = oldName.Length > 0 && (item.Name ?? "").StartsWith(oldName) ? item.Name.Substring(oldName.Length)
                : System.Text.RegularExpressions.Regex.Match(item.Name ?? "", @"\s\d{4}/\d{2}(–\d{4}/\d{2})?$").Value;
            CaseInvoices.CopyOnto(item, (SubscriptionPeriod.InvoiceBase(s) + suffix).Trim(), ServiceManagementService.SubscriptionLineDescription(s), s.Quantity, s.UnitPrice, s.DiscountPercent, null);
        }
        return items.Count;
    }

    public static DateTime DefaultLastDay(SalesSubscription s)
    {
        var day = (s?.NextBilling ?? DateTime.Today).Date;
        if (s?.ValidFrom != null && s.ValidFrom.Value.Date > day) day = s.ValidFrom.Value.Date;
        return new DateTime(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month));
    }

    public static string End(AppDatabase db, SalesSubscription s, DateTime lastDay)
    {
        if (s == null) throw new BusinessException(App.Translations.MsgCaseNoSubscription);
        if (s.ValidFrom.HasValue && lastDay.Date < s.ValidFrom.Value.Date.AddDays(-1))
            throw new BusinessException(string.Format(App.Translations.MsgCaseSubscriptionStarts, $"{s.ValidFrom:d. M. yyyy}"));
        s.ValidTo = lastDay.Date;
        foreach (var line in Safe(s.OrderItems).ToList()) line.ValidTo = lastDay.Date;
        if (s.Sale != null) s.Sale.DateModified = DateTime.Now;
        CaseState.Sync(s.Sale);
        var next = s.NextBilling.HasValue && s.NextBilling.Value.Date <= lastDay.Date ? $" Still billed on {s.NextBilling:d. M. yyyy}." : " No further invoice.";
        return $"Ends on {lastDay:d. M. yyyy}.{next}";
    }

    public static SalesSubscription ChangeFrom(AppDatabase db, SalesSubscription s, DateTime from, string name, string description, decimal quantity, decimal unitPrice, decimal discountPercent)
    {
        if (s == null) throw new BusinessException(App.Translations.MsgCaseNoSubscription);
        if (!Active(s, from)) throw new BusinessException(string.Format(App.Translations.MsgCaseSubscriptionEndsStartNew, $"{s.ValidTo:d. M. yyyy}"));
        Validate(name, quantity, unitPrice, discountPercent);
        var sale = s.Sale ?? throw new BusinessException(App.Translations.MsgCaseSubscriptionNoCase);
        End(db, s, from.Date.AddDays(-1));
        var line = Add(db, sale, s.Service, name, quantity, unitPrice, discountPercent, s.UnitOfMeasure, description, ServiceManagementService.FrequencyOf(s), from.Date, live: false);
        line.LastDayOfMonth = s.LastDayOfMonth;
        var next = ServiceManagementService.SubscriptionFor(db, line.Order, line);
        next.TaxType = s.TaxType;
        next.IncludedQuantity = s.IncludedQuantity;
        next.OverflowService = s.OverflowService;
        next.InvoiceText = s.InvoiceText;
        App.Log.Info($"[Process] case {sale.RunningNumber}: subscription '{s.Name}' ends {s.ValidTo:yyyy-MM-dd}, '{next.Name}' from {next.ValidFrom:yyyy-MM-dd}.");
        CaseState.Sync(sale);
        return next;
    }

    private static string Day(DateTime? d) => d.HasValue ? d.Value.ToString("d. M. yyyy", CultureInfo.InvariantCulture) : "";

    public static string Frequency(BillingFrequency f, bool cs) => f?.Code switch
    {
        nameof(BillingFrequency.MONTHLY) => ("Monthly"),
        nameof(BillingFrequency.QUARTERLY) => ("Quarterly"),
        nameof(BillingFrequency.SEMIYEARLY) => ("Half-yearly"),
        nameof(BillingFrequency.YEARLY) => ("Yearly"),
        nameof(BillingFrequency.WEEKLY) => ("Weekly"),
        nameof(BillingFrequency.BIWEEKLY) => ("Every 2 weeks"),
        nameof(BillingFrequency.DAILY) => ("Daily"),
        _ => ("Recurring"),
    };

    public static string Recurrence(AppDatabase db, SalesOrderItem line)
    {
        if (line == null) return "";
        var cs = ProcessUi.Czech(db, line.Order?.Sale);
        if (line.SalesSubscription != null) return Recurrence(db, line.SalesSubscription);
        if (!IsSubscriptionService(line.Service)) return ("Once");
        var f = IsSet(line.BillingFrequency) ? line.BillingFrequency : line.Service.BillingFrequency;
        return Frequency(f, cs) + (line.ValidFrom.HasValue ? ((" from ")) + Day(line.ValidFrom) : "") + ((" (starts on confirmation)"));
    }

    public static string Recurrence(AppDatabase db, SalesSubscription s)
    {
        if (s == null) return "";
        var cs = ProcessUi.Czech(db, s.Sale);
        return Frequency(ServiceManagementService.FrequencyOf(s), cs) + (s.ValidFrom.HasValue ? ((" from ")) + Day(s.ValidFrom) : "")
            + (s.ValidTo.HasValue ? ((" to ")) + Day(s.ValidTo) : "");
    }

    public static string InvoiceState(AppDatabase db, SalesOrderItem line)
    {
        if (line == null) return "";
        var sale = line.Order?.Sale;
        var cs = ProcessUi.Czech(db, sale);
        if (line.SalesSubscription != null) return InvoiceState(db, line.SalesSubscription);
        if (line.Order != null && !Live(line.Order)) return ("Cancelled");
        var item = line.OutgoingInvoiceItem;
        var invoice = item?.Invoice;
        if (invoice == null)
            return NotInvoicedState(db, line, sale, cs);
        var number = string.IsNullOrWhiteSpace(invoice.Number) ? "" : " " + invoice.Number;
        if (invoice.Status == OutgoingInvoiceStatus.DRAFT)
            return (("Draft")) + number + (CaseInvoices.IsWorkingDraft(invoice) ? "" : ((" · in FaktApp")));
        if (invoice.Status == OutgoingInvoiceStatus.PAID) return (("Paid")) + number;
        if (invoice.Status == OutgoingInvoiceStatus.CANCELLED) return (("Invoice cancelled")) + number;
        var credited = db.CreditNoteItemSet.Any(c => c.InvoiceItem == item);
        return (("Issued")) + number + (credited ? ((" · credited")) : "");
    }

    private static string NotInvoicedState(AppDatabase db, SalesOrderItem line, Sale sale, bool cs)
    {
        if (IsSubscriptionService(line.Service)) return ("Billed by its schedule");
        if (line.Quantity <= 0m || line.UnitPrice == 0m) return ("Not invoiced (0)");
        if (line.Item != null) return ("Invoiced from the delivery note");
        return BilledInParts(db, sale, cs) + (ServiceManagementService.IsMonthlyLine(line) ? ((" · on the monthly invoice")) : "");
    }

    private static string BilledInParts(AppDatabase db, Sale sale, bool cs)
    {
        var summary = sale == null ? null : ProcessUi.Summary(db, sale);
        if (summary == null || summary.Uninvoiced >= summary.AgreedNotOnInvoice - 0.005m)
            return ("Not invoiced");
        return summary.Uninvoiced > 0m ? (("Partly invoiced")) : (("Invoiced in parts"));
    }

    public static string InvoiceState(AppDatabase db, SalesSubscription s)
    {
        if (s == null) return "";
        var cs = ProcessUi.Czech(db, s.Sale);
        var last = Safe(s.InvoiceItems).Where(i => i.Invoice != null && i.Invoice.Status != OutgoingInvoiceStatus.CANCELLED).OrderByDescending(i => i.Invoice.DateCreated).FirstOrDefault();
        var lastText = last == null ? "" : ((" · last ")) + (last.Name ?? "").Replace(s.Name ?? "\u0000", "").Trim()
            + (last.Invoice.Status == OutgoingInvoiceStatus.DRAFT ? ((" (draft)")) : string.IsNullOrWhiteSpace(last.Invoice.Number) ? "" : " " + last.Invoice.Number);
        if (!Active(s))
            return (("Ended ")) + Day(s.ValidTo) + lastText;
        if (s.NextBilling.HasValue && (!s.ValidTo.HasValue || s.NextBilling.Value.Date <= s.ValidTo.Value.Date))
            return (("Next invoice ")) + Day(s.NextBilling) + lastText;
        return (("No further invoice")) + lastText;
    }

    public static decimal PeriodNet(SalesSubscription s) => s == null ? 0m : s.Quantity * s.UnitPrice * (100m - s.DiscountPercent) / 100m;

    private static readonly CultureInfo CzechNumbers = CultureInfo.GetCultureInfo("cs-CZ");

    private static string Number(decimal value) => value.ToString("#,0.##", CzechNumbers);

    public static string QuantityText(SalesOrderItem line) => line == null ? "" : $"{Number(line.Quantity)} {line.UnitOfMeasure?.Symbol ?? ""}".Trim();

    public static string QuantityText(SalesSubscription s) => s == null ? "" : $"{Number(s.Quantity)} {s.UnitOfMeasure?.Symbol ?? ""}".Trim();

    public static string QuantityText(decimal quantity, string unitSymbol) => $"{Number(quantity)} {unitSymbol ?? ""}".Trim();

    public static bool CanEditOfferLines(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid offerId)
    {
        var offer = db.SalesOfferSet.FirstOrDefault(o => o.Id == offerId);
        return offer != null && offer.Status == SalesOfferStatus.NEW && Scope.CanChangeLine(db, ctx, offer);
    }

    public static bool CanEditCaseLine(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrderItem line) =>
        line != null && line.Order != null && CanEdit(line) && Scope.CanChangeLine(db, ctx, line.Order);

    public static bool CanEditCaseLineById(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid lineId) =>
        CanEditCaseLine(db, ctx, db.SalesOrderItemSet.FirstOrDefault(l => l.Id == lineId));

    public static bool CanEditOrderCost(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrderCost cost) =>
        cost != null && !(cost.CrmId ?? "").StartsWith("incoming:") && Scope.CanSave(db, ctx, cost, Permission.CostsView);

    public static bool CanEditOrderCostById(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid costId) =>
        CanEditOrderCost(db, ctx, db.SalesOrderCostSet.FirstOrDefault(c => c.Id == costId));

    public static bool CanEditDeliveryNoteLines(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid deliveryNoteId)
    {
        var dn = db.SalesDeliveryNoteSet.FirstOrDefault(d => d.Id == deliveryNoteId);
        return dn != null && dn.Status == DeliveryNoteStatus.NEW && Scope.CanChangeLine(db, ctx, dn);
    }

    public static bool CanEditEnquiryLines(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid enquiryId)
    {
        var enq = db.SalesEnquirySet.FirstOrDefault(e => e.Id == enquiryId);
        return enq != null && enq.Status == EnquiryStatus.NEW && Scope.CanChangeLine(db, ctx, enq);
    }

    public static string LineName(SalesOrderItem line) =>
        line == null ? "" : line.Order == null || HandMade(line.Order) ? line.Name ?? "" : $"{line.Name} · {App.Translations.CaseOriginPartner}";

    private static string Vat(AppDatabase db, Sale sale, TaxType rate, bool goods)
    {
        if (rate == null || rate.Code == TaxType.UNKNOWN.Code)
            return App.Translations.CaseVatMissing;
        var effective = VatRules.For(db, sale?.Customer?.Company, rate, goods);
        var standard = VatRules.DomesticStandard(db, sale?.Customer?.Company);
        return effective == null || standard == null || effective.Code == standard.Code ? "" : $"{Number(effective.VATRate)} %";
    }

    public static string VatText(AppDatabase db, SalesOrderItem line) => line == null ? "" : Vat(db, line.Order?.Sale, line.Service?.TaxType, line.Item != null);

    public static string VatText(AppDatabase db, SalesSubscription s) => s == null ? "" : Vat(db, s.Sale, s.TaxType ?? s.Service?.TaxType, false);

    public static string PlannedText(SalesOrderItem line)
    {
        if (line == null || line.OutgoingInvoiceItem != null) return "";
        if (line.NextBilling.HasValue) return Day(line.NextBilling);
        return ServiceManagementService.IsMonthlyLine(line) ? App.Translations.CaseMonthlyInvoice : "";
    }

    public static string PlanText(AppDatabase db, SalesOrderItem line) =>
        line != null && line.SalesSubscription == null && IsSubscriptionService(line.Service) ? Recurrence(db, line) : PlannedText(line);

    public static string ProductionText(SalesOrderItem line) => line?.AtpPromiseDate == null ? "" : Day(line.AtpPromiseDate);

    public static string PriceText(decimal unitPrice, decimal discountPercent) => Currencies.Format(unitPrice)
        + (discountPercent > 0m ? $" −{Number(discountPercent)} %" : discountPercent < 0m ? $" +{Number(-discountPercent)} %" : "");

    public static string DiscountText(decimal discountPercent) => discountPercent == 0m ? "" : $"{Number(discountPercent)} %";

    public static string VatNote(string vat) => vat == "" ? "" : App.Translations.CaseColVat + " " + vat;

    public static string LineNote(AppDatabase db, SalesOrderItem line)
    {
        var production = ProductionText(line);
        return string.Join(" · ", new[] { VatNote(VatText(db, line)), production == "" ? "" : App.Translations.CaseColProduction + " " + production }.Where(t => t != ""));
    }

    public static string PlanNote(AppDatabase db, SalesOrderItem line)
    {
        var plan = PlanText(db, line);
        return plan == "" ? "" : App.Translations.CaseColPlanned + ": " + plan;
    }

    public static string IncludedNote(SalesSubscription s)
    {
        var included = IncludedText(s);
        return included == "" ? "" : App.Translations.CaseColIncluded + " " + included;
    }

    public static string NextInvoiceText(SalesSubscription s) =>
        s != null && Active(s) && s.NextBilling.HasValue && (!s.ValidTo.HasValue || s.NextBilling.Value.Date <= s.ValidTo.Value.Date) ? Day(s.NextBilling) : "";

    public static string LastInvoiceText(AppDatabase db, SalesSubscription s)
    {
        if (s == null) return "";
        var cs = ProcessUi.Czech(db, s.Sale);
        var last = Safe(s.InvoiceItems).Where(i => i.Invoice != null && i.Invoice.Status != OutgoingInvoiceStatus.CANCELLED)
            .OrderByDescending(i => i.Invoice.DateCreated).FirstOrDefault()?.Invoice;
        var number = (last?.Number ?? "").Trim();
        var text = last == null ? "" : last.Status == OutgoingInvoiceStatus.DRAFT ? ((("Draft ")) + number).Trim() : number;
        if (Active(s)) return text;
        var ended = ("Ended");
        return text == "" ? ended : ended + " · " + text;
    }

    public static string IncludedText(SalesSubscription s) =>
        s == null || s.IncludedQuantity <= 0m ? "" : $"{Number(s.IncludedQuantity)} {s.OverflowService?.UnitOfMeasure?.Symbol ?? s.UnitOfMeasure?.Symbol ?? ""}".Trim();

    public static List<SalesOrderItem> Uninvoiced(Sale sale) => sale == null ? new List<SalesOrderItem>() : Safe(sale.Orders)
        .Where(Live)
        .SelectMany(o => Safe(o.Items))
        .Where(i => i.OutgoingInvoiceItem == null && i.SalesSubscription == null && i.Quantity > 0m && i.UnitPrice != 0m && !IsSubscriptionService(i.Service) && i.Item == null)
        .ToList();

    public static decimal UninvoicedAmount(AppDatabase db, Sale sale) => Agreement(db, sale).Remaining;

    public sealed record AgreedPrice(decimal Agreed, decimal Billed, decimal Remaining);

    public static AgreedPrice Agreement(AppDatabase db, Sale sale, bool guard = false, decimal billedAhead = 0m)
    {
        if (sale == null)
            return new AgreedPrice(0m, 0m, 0m);
        var agreed = Total(db, sale);
        var billed = Rounding.R2(Billed(db, sale, guard) + billedAhead);
        return new AgreedPrice(agreed, billed, Math.Max(0m, Rounding.R2(agreed - billed)));
    }

    public static decimal AgreedNotOnInvoice(AppDatabase db, Sale sale) => sale == null ? 0m : OrdersOf(db, sale)
        .Where(Live)
        .SelectMany(o => LinesOf(db, o)).Where(l => Agreed(l) && l.OutgoingInvoiceItem == null)
        .Sum(l => InvoiceAmounts.LineNetRounded(l.Quantity, l.UnitPrice, l.DiscountPercent));

    public static decimal Billed(AppDatabase db, Sale sale, bool guard = false)
    {
        if (sale == null)
            return 0m;
        var invoices = BridgesOf(db, sale).Select(b => b.OutgoingInvoice)
            .Where(i => i != null && i.Status != OutgoingInvoiceStatus.CANCELLED).Distinct().ToList();
        var tied = OrderLinesOf(db, invoices.SelectMany(i => Safe(i.Items)).ToList());
        return Rounding.R2(invoices.Sum(i => BilledOfAgreed(i, sale, tied, guard)));
    }

    private static List<SaleInvoiceBridge> BridgesOf(AppDatabase db, Sale sale)
    {
        if (db == null || sale.Id == Guid.Empty)
            return Safe(sale.SaleInvoiceBridges).ToList();
        var ofSale = sale;
        var all = db.SaleInvoiceBridgeSet.Where(b => b.Sale == ofSale).ToList()
            .Concat(db.SaleInvoiceBridgeSet.Local.Where(b => b.Sale == ofSale || (b.Sale != null && Same(b.Sale, ofSale))).ToList())
            .ToList();
        var seen = new HashSet<object>();
        return all.Where(b => b != null && seen.Add(b.Id == Guid.Empty ? (object)b : b.Id)).ToList();
    }

    private static bool SameCurrency(OutgoingInvoice invoice, Sale sale) =>
        invoice.Currency == null || sale.Currency == null || invoice.Currency.Id == sale.Currency.Id;

    private static bool Same<T>(T a, T b) where T : class, IEntity =>
        ReferenceEquals(a, b) || (a != null && b != null && a.Id != Guid.Empty && a.Id == b.Id);

    private static Dictionary<OutgoingInvoiceItem, List<SalesOrderItem>> OrderLinesOf(AppDatabase db, List<OutgoingInvoiceItem> items)
    {
        var map = new Dictionary<OutgoingInvoiceItem, List<SalesOrderItem>>(ReferenceEqualityComparer.Instance);
        if (items.Count == 0)
            return map;

        var byId = new Dictionary<Guid, OutgoingInvoiceItem>();
        foreach (var i in items.Where(i => i.Id != Guid.Empty))
            byId.TryAdd(i.Id, i);
        var unsavedItems = new HashSet<OutgoingInvoiceItem>(items.Where(i => i.Id == Guid.Empty), ReferenceEqualityComparer.Instance);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Add(SalesOrderItem line)
        {

            var link = line.OutgoingInvoiceItem;
            if (link == null || !seen.Add(line))
                return;
            var item = link.Id != Guid.Empty && byId.TryGetValue(link.Id, out var found) ? found : unsavedItems.Contains(link) ? link : null;
            if (item == null)
                return;
            if (!map.TryGetValue(item, out var list))
                map[item] = list = new List<SalesOrderItem>();
            list.Add(line);
        }
        if (db == null)
        {

            foreach (var line in items.SelectMany(i => Safe(i.SalesOrderItems)).ToList())
                Add(line);
            return map;
        }
        var ids = items.Where(i => i.Id != Guid.Empty).Select(i => i.Id).Distinct().ToList();
        var saved = ids.Count == 0 ? new List<SalesOrderItem>() : db.SalesOrderItemSet.Where(l => l.OutgoingInvoiceItem != null && ids.Contains(l.OutgoingInvoiceItem.Id)).ToList();

        var unsaved = db.SalesOrderItemSet.Local.Where(l => l.OutgoingInvoiceItem != null && items.Contains(l.OutgoingInvoiceItem)).ToList();
        foreach (var line in saved.Concat(unsaved))
            Add(line);
        return map;
    }

    private static decimal BilledOfAgreed(OutgoingInvoice invoice, Sale sale, Dictionary<OutgoingInvoiceItem, List<SalesOrderItem>> tied, bool guard)
    {
        var lines = Safe(invoice.Items).ToList();
        var asPart = !lines.Any(l => tied.ContainsKey(l)) || guard;
        asPart &= !lines.Any(l => l.SalesSubscription != null) || guard;
        asPart &= !Safe(sale.Subscriptions).Any() || guard;
        var freeCount = asPart
            && SameCurrency(invoice, sale)
            && Safe(invoice.SaleInvoiceBridges).All(b => b.Sale == null || Same(b.Sale, sale));
        return lines.Where(l => l.SalesSubscription == null).Sum(l => tied.TryGetValue(l, out var from)
            ? from.Where(o => Same(o.Order?.Sale, sale) && Agreed(o)).Sum(o => InvoiceAmounts.LineNetRounded(o.Quantity, o.UnitPrice, o.DiscountPercent))
            : freeCount ? InvoiceAmounts.LineNetRounded(l.Quantity, l.UnitPrice, l.DiscountPercent) : 0m);
    }

    public static string WhyOverAgreed(AppDatabase db, Sale sale, IEnumerable<SalesOrderItem> lines, decimal billedAhead = 0m)
    {
        var list = (lines ?? Enumerable.Empty<SalesOrderItem>()).Where(l => l != null).ToList();
        if (sale == null || list.Count == 0)
            return null;
        var counted = Agreement(db, sale, guard: true, billedAhead);
        var bills = Bills(list);
        if (bills <= counted.Remaining + 0.005m)
            return null;
        var cur = sale.Currency?.Code ?? "";

        return (counted.Remaining > 0m
                ? string.Format(App.Translations.MsgCaseInvoiceOverAgreed, Currencies.Format(counted.Remaining), cur, Currencies.Format(bills))
                : string.Format(App.Translations.MsgCaseInvoiceAgreedBilled, Currencies.Format(counted.Agreed), cur, Currencies.Format(counted.Billed), Currencies.Format(bills)))
            + FreeLinesNote(db, sale, counted, " ", billedAhead);
    }

    private static decimal Bills(List<SalesOrderItem> lines) =>
        lines.Sum(l => InvoiceAmounts.LineNetRounded(l.Quantity, l.UnitPrice, l.DiscountPercent));

    private static string FreeLinesNote(AppDatabase db, Sale sale, AgreedPrice counted, string prefix, decimal billedAhead = 0m)
    {
        var extras = Rounding.R2(counted.Billed - Billed(db, sale) - billedAhead);
        return extras > 0m ? prefix + string.Format(App.Translations.MsgCaseFreeLinesCountedAsParts, Currencies.Format(extras), sale.Currency?.Code ?? "") : "";
    }

    public static Activity ReportOverAgreed(AppDatabase db, SalesOrder order, IEnumerable<SalesOrderItem> lines, string when, decimal billedAhead = 0m)
    {
        var sale = order?.Sale;
        var list = (lines ?? Enumerable.Empty<SalesOrderItem>()).Where(l => l != null).ToList();
        if (sale == null || list.Count == 0)
            return null;
        var cur = sale.Currency?.Code ?? "";
        var counted = Agreement(db, sale, guard: true, billedAhead);
        var over = Math.Max(0m, Rounding.R2(counted.Billed + Bills(list) - counted.Agreed));
        var notes = list.Select(l => (Key: WaitingKey(l), Text: WaitingKey(l) + string.Format(App.Translations.MsgCaseOverAgreedTaskLine,
            Currencies.Format(InvoiceAmounts.LineNetRounded(l.Quantity, l.UnitPrice, l.DiscountPercent)), cur, when,
            Currencies.Format(over), Currencies.Format(counted.Agreed), Currencies.Format(counted.Billed)))).ToList();

        var why = FreeLinesNote(db, sale, counted, "", billedAhead);
        if (why != "")
            notes.Add((Key: why, Text: why));
        var activity = ReportWaiting(db, ActivityEngine.Links.Of(order), notes);
        App.Log.Warning($"[Invoicing] tenant {sale.Tenant?.Code}, case {sale.RunningNumber}, order {order.Number}: {list.Count} line(s) not invoiced {when}, past the agreed price (Inbox task).");
        return activity;
    }

    public static Activity ReportFailed(AppDatabase db, SalesOrder order, IEnumerable<SalesOrderItem> lines, string when, Exception error)
    {
        var list = (lines ?? Enumerable.Empty<SalesOrderItem>()).Where(l => l != null).ToList();
        App.Log.Error($"[Invoicing] tenant {order?.Sale?.Tenant?.Code ?? order?.Tenant?.Code}, case {order?.Sale?.RunningNumber}, order {order?.Number}: {list.Count} line(s) not invoiced {when} - {error?.Message}", error);
        if (order?.Sale == null || list.Count == 0)
            return null;
        var cur = order.Sale.Currency?.Code ?? "";
        return ReportWaiting(db, ActivityEngine.Links.Of(order), list.Select(l => (Key: WaitingKey(l), Text: WaitingKey(l) + string.Format(App.Translations.MsgCaseFailedTaskLine,
            Currencies.Format(InvoiceAmounts.LineNetRounded(l.Quantity, l.UnitPrice, l.DiscountPercent)), cur, when, error?.Message ?? ""))).ToList());
    }

    public static Activity ReportSubscriptionsFailed(AppDatabase db, Sale sale, List<SalesSubscription> subscriptions, Exception error)
    {
        App.Log.Error($"[Invoicing] tenant {sale?.Tenant?.Code}, case {sale?.RunningNumber}: {subscriptions?.Count} subscription(s) not billed by the daily run - {error?.Message}", error);
        var first = subscriptions?.FirstOrDefault();
        if (first == null)
            return null;
        return ReportWaiting(db, ActivityEngine.Links.Of(first), subscriptions.Select(s => (Key: $"\"{s.Name}\": ", Text: $"\"{s.Name}\": "
            + string.Format(App.Translations.MsgCaseFailedTaskLine, Currencies.Format(PeriodNet(s)), sale.Currency?.Code ?? "", App.Translations.MsgCaseWaitsSubscriptions, error?.Message ?? ""))).ToList());
    }

    private static Activity ReportWaiting(AppDatabase db, ActivityEngine.Links links, List<(string Key, string Text)> notes) =>
        ReportWaiting(db, links, notes, out _);

    private static Activity ReportWaiting(AppDatabase db, ActivityEngine.Links links, List<(string Key, string Text)> notes, out bool changed)
    {
        changed = false;
        if (links == null || notes.Count == 0)
            return null;
        var template = ActivityTemplates.Ensure(db, ActivityEngine.InvoicingWaits);
        if (template == null)
        {
            App.Log.Warning($"[Invoicing] no Inbox task (template {ActivityEngine.InvoicingWaits} archived): {string.Join(" | ", notes.Select(n => n.Text))}");
            return null;
        }
        var activity = ActivityEngine.Create(db, template, links, DateTime.Today.AddDays(template.DueInDays), out var isNew,
            string.Join("\n\n", notes.Select(n => n.Text)) + "\n\n" + template.Description, systemOnly: true);

        var tenant = links.Order?.Tenant ?? links.Subscription?.Tenant ?? links.Invoice?.Tenant ?? links.Sale?.Tenant;
        if (activity != null && isNew && tenant != null)
            activity.Tenant = tenant;
        changed = activity != null && isNew;
        if (activity != null && !isNew)
        {
            var fresh = notes.Where(n => !(activity.Description ?? "").Contains(n.Key)).Select(n => n.Text).ToList();
            if (fresh.Count > 0)
            {
                activity.Description = string.Join("\n\n", fresh) + "\n\n" + activity.Description;
                changed = true;
            }
        }
        return activity;
    }

    internal static bool Agreed(SalesOrderItem line) => Live(line.Order) && line.SalesSubscription == null && !IsSubscriptionService(line.Service)
        && line.OutgoingInvoiceItem?.Invoice?.Status != OutgoingInvoiceStatus.CANCELLED;

    public static decimal Net(SalesOrderItem line) => line.Quantity * line.UnitPrice * (100m - line.DiscountPercent) / 100m;

    public static decimal Total(Sale sale) => Total(null, sale);

    public static decimal Total(AppDatabase db, Sale sale) => sale == null ? 0m : OrdersOf(db, sale)
        .Where(Live)
        .SelectMany(o => LinesOf(db, o)).Where(Agreed).Sum(l => InvoiceAmounts.LineNetRounded(l.Quantity, l.UnitPrice, l.DiscountPercent));

    private static List<SalesOrder> OrdersOf(AppDatabase db, Sale sale)
    {
        if (sale == null)
            return new List<SalesOrder>();
        var all = Safe(sale.Orders).ToList();
        if (db != null)
            all.AddRange(db.SalesOrderSet.Local.Where(o => o != null && (o.Sale == sale || (o.Sale != null && Same(o.Sale, sale)))).ToList());
        return Once(all);
    }

    private static List<SalesOrderItem> LinesOf(AppDatabase db, SalesOrder order)
    {
        var all = Safe(order?.Items).ToList();
        if (db != null && order != null)
            all.AddRange(db.SalesOrderItemSet.Local.Where(l => l != null && (l.Order == order || (l.Order != null && Same(l.Order, order)))).ToList());
        return Once(all);
    }

    private static List<T> Once<T>(IEnumerable<T> records) where T : class, IEntity
    {
        var seen = new HashSet<object>();
        return records.Where(r => r != null && seen.Add(r.Id == Guid.Empty ? (object)r : r.Id)).ToList();
    }

    public static IQueryable<SalesOrderItem> OneOff(IQueryable<SalesOrderItem> set, Sale sale) =>
        set.Where(i => i.Order.Sale == sale && i.Order.Status != SalesOrderStatus.CANCELLED && i.Order.Status != SalesOrderStatus.DECLINED && i.SalesSubscription == null);

    public static IQueryable<SalesOrderItem> OneOffManual(IQueryable<SalesOrderItem> set, Sale sale) =>
        OneOff(set, sale).Where(i => string.IsNullOrEmpty(i.Order.CrmId));

    public static IQueryable<SalesOrderItem> OneOffPartner(IQueryable<SalesOrderItem> set, Sale sale) =>
        OneOff(set, sale).Where(i => !string.IsNullOrEmpty(i.Order.CrmId));

    public static SalesOrder CostOrder(AppDatabase db, Sale sale) => ExistingCostOrder(db, sale) ?? WorkingOrder(db, sale);

    public static SalesOrder ExistingCostOrder(AppDatabase db, Sale sale)
    {
        if (sale == null)
            throw new BusinessException(App.Translations.MsgCaseNoBusinessCase);
        return WorkingOrder(db, sale, create: false)
            ?? Safe(sale.Orders).Where(Live).OrderByDescending(o => o.DateCreated).FirstOrDefault();
    }

    public static UnitOfMeasure DefaultUnit(AppDatabase db) =>
        db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument) ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.Symbol.ToLower() == "ks");

    public static PurchaseOrder WorkingPurchaseOrder(AppDatabase db, Purchase purchase)
    {
        if (purchase == null)
            throw new BusinessException(App.Translations.MsgCaseNoPurchase);
        var open = purchase.Orders.Where(o => o.Status == PurchaseOrderStatus.NEW).OrderByDescending(o => o.DateCreated).FirstOrDefault();
        if (open != null)
            return open;
        var order = db.PurchaseOrderSet.Add(new PurchaseOrder
        {
            Purchase = purchase,
            Tenant = purchase.Tenant,
            TenantCode = purchase.Tenant?.Code ?? "",
            Currency = purchase.Currency,
            Status = PurchaseOrderStatus.NEW,
        });
        purchase.Orders.Add(order);
        return order;
    }

    public static PurchaseOrderItem AddPurchase(AppDatabase db, Purchase purchase, Service service, Item item, string name, decimal quantity, decimal unitPrice, UnitOfMeasure unit = null)
    {
        if (purchase == null)
            throw new BusinessException(App.Translations.MsgCaseNoPurchase);
        if (service == null && item == null && string.IsNullOrWhiteSpace(name))
            throw new BusinessException(App.Translations.MsgCasePurchaseLineNeedsName);
        if (quantity <= 0m)
            throw new BusinessException(App.Translations.MsgCaseLineQuantityPositive);
        var price = unitPrice == 0m && item != null ? PurchaseCreator.GetBestSupplierPriceForItem(db, purchase.Tenant, item) : unitPrice;
        var order = WorkingPurchaseOrder(db, purchase);
        var line = db.PurchaseOrderItemSet.Add(new PurchaseOrderItem
        {
            Order = order,
            Service = service,
            Item = item,
            Name = !string.IsNullOrWhiteSpace(name) ? name.Trim() : item?.Name ?? service.Name,
            Description = string.Empty,
            Quantity = quantity,
            UnitPrice = price,
            UnitOfMeasure = unit ?? item?.UnitOfMeasure ?? service?.UnitOfMeasure ?? DefaultUnit(db),
            ReviewStatus = ReviewStatus.IS_KNOWN,
        });
        order.Items.Add(line);
        purchase.DateModified = DateTime.Now;
        return line;
    }
}
