namespace FlowERP;

public class ServiceManagementService
{

    public static void GenerateSubscriptionsFromOrder(AppDatabase db, SalesOrder order)
    {
        using var origin = Origins.As(Origin.RULE, Origins.OrderConfirmation);
        var orderSubscriptions = (order.Items ?? new List<SalesOrderItem>()).Where(i => i.Service != null && i.Service.Type == ServiceType.SUBSCRIPTION && i.SalesSubscription == null).ToList();
        foreach (var line in orderSubscriptions)
            SubscriptionFor(db, order, line);

        InvoiceOrderServices(db, order, completed: false, GoodsInvoiceAhead(db, order));
    }

    public static decimal GoodsInvoiceAhead(AppDatabase db, SalesOrder order)
    {
        if (order?.Sale == null)
            return 0m;
        var goods = (order.Items ?? new List<SalesOrderItem>()).Where(i => i.Item != null).ToList();
        if (goods.Count == 0 || db.StockIssueSet.Any(i => i.Order == order && i.Status != WarehouseDocumentStatus.CANCELED))
            return 0m;
        return goods.Sum(l => InvoiceAmounts.LineNetRounded(l.Quantity, l.UnitPrice, l.DiscountPercent));
    }

    public static string SubscriptionLineDescription(SalesSubscription subscription)
    {
        var own = (subscription?.Description ?? "").Trim();
        var overflow = SubscriptionOverflow.Describe(subscription);
        return own.Length == 0 ? overflow : overflow.Length == 0 ? own : own + "\n" + overflow;
    }

    public static SalesSubscription SubscriptionFor(AppDatabase db, SalesOrder order, SalesOrderItem line)
    {
        if (line.SalesSubscription != null)
            return line.SalesSubscription;
        var frequency = IsSet(line.BillingFrequency) ? line.BillingFrequency : line.Service.BillingFrequency;
        var validFrom = line.ValidFrom?.Date ?? DateTime.Today;
        var nextBilling = line.BillingStart?.Date ?? CalculateFirstBilling(validFrom > DateTime.Today ? validFrom : DateTime.Today, frequency);
        if (line.LastDayOfMonth)
        {
            nextBilling = new DateTime(nextBilling.Year, nextBilling.Month, DateTime.DaysInMonth(nextBilling.Year, nextBilling.Month));
        }

        var tenant = order.Tenant ?? order.Sale?.Tenant ?? order.Sale?.Customer?.Company?.Tenant;
        SalesSubscription subscription;
        using (tenant != null ? TenantContext.ForStamp(tenant) : null)
        {
            subscription = db.SalesSubscriptionSet.Add(new SalesSubscription
            {
                Tenant = tenant,
                TenantCode = tenant?.Code ?? string.Empty,
                Service = line.Service,

                Name = string.IsNullOrWhiteSpace(line.Name) ? line.Service.Name : line.Name,
                Description = line.Description ?? string.Empty,
                Quantity = line.Quantity,
                Sale = order.Sale,
                UnitPrice = line.UnitPrice,
                ListPrice = line.ListPrice,
                PriceSource = line.PriceSource ?? string.Empty,
                DiscountPercent = line.DiscountPercent,
                BillingFrequency = frequency,
                ValidFrom = validFrom,

                ValidTo = line.ValidTo?.Date,
                NextBilling = nextBilling,
                LastDayOfMonth = line.LastDayOfMonth,
                TaxType = line.Service.TaxType,
                UnitOfMeasure = line.UnitOfMeasure,
                Customer = order.Sale?.Customer,
            });
        }
        subscription.OrderItems.Add(line);
        line.SalesSubscription = subscription;
        Scope.SetByProcess(line, "SalesSubscription");
        return subscription;
    }

    public static OutgoingInvoice InvoiceOrderServices(AppDatabase db, SalesOrder order, bool completed, decimal billedAhead = 0m)
    {
        if (order == null || order.InvoiceOnCompletion != completed)
            return null;

        using var origin = Origins.As(Origin.RULE, Origins.OrderInvoicing);

        var orderLines = InvoiceableLines(order);
        var when = completed ? App.Translations.MsgCaseWaitsOnCompletion : App.Translations.MsgCaseWaitsOnConfirmation;
        if (CaseLines.WhyOverAgreed(db, order.Sale, orderLines, billedAhead) != null)
        {
            CaseLines.ReportOverAgreed(db, order, orderLines, when, billedAhead);
            return null;
        }
        return InvoiceLines(db, order, completed ? "on completion" : "on confirmation", checkedAgreed: true, billedAhead: billedAhead).LastOrDefault();
    }

    public static List<OutgoingInvoice> InvoiceNow(AppDatabase db, SalesOrder order, bool checkedAgreed = false) =>
        order == null ? new List<OutgoingInvoice>() : InvoiceLines(db, order, "by hand", null, byHand: true, checkedAgreed: checkedAgreed);

    public static OutgoingInvoice InvoiceSelected(AppDatabase db, SalesOrder order, List<SalesOrderItem> lines, bool checkedAgreed = false)
    {
        var chosen = (lines ?? new List<SalesOrderItem>()).Where(i => i != null && i.OutgoingInvoiceItem == null && i.Quantity > 0m && i.UnitPrice != 0m).ToList();
        return order == null || chosen.Count == 0 ? null : InvoiceLines(db, order, "by hand", chosen, byHand: true, checkedAgreed: checkedAgreed).LastOrDefault();
    }

    public static void AddLinesTo(AppDatabase db, OutgoingInvoice invoice, SalesOrder order, List<SalesOrderItem> lines)
    {
        if (invoice == null || invoice.Status != OutgoingInvoiceStatus.DRAFT)
            throw new BusinessException("Lines go only on a draft invoice.");
        RefuseOverAgreed(db, order, lines);
        Bridge(db, invoice, order?.Sale);
        AddLines(db, invoice, order, lines);
    }

    private static void RefuseOverAgreed(AppDatabase db, SalesOrder order, List<SalesOrderItem> lines)
    {
        var over = CaseLines.WhyOverAgreed(db, order?.Sale, lines);
        if (over == null)
            return;
        App.Log.Warning($"Order {order?.Number}: {lines?.Count} line(s) refused - {over}");
        throw new BusinessException(over);
    }

    public static Func<SalesOrderItem, Exception> TestFault;

    public static Func<SalesSubscription, Exception> TestSubscriptionFault;

    public static Func<SalesSubscription, bool> TestNoUnit;

    public static void Bridge(AppDatabase db, OutgoingInvoice invoice, Sale sale)
    {
        if (sale == null)
            return;
        bool ofSale(SaleInvoiceBridge b) => b.Sale != null && (b.Sale == sale || (sale.Id != Guid.Empty && b.Sale.Id == sale.Id));
        bool ofInvoice(SaleInvoiceBridge b) => b.OutgoingInvoice != null && (b.OutgoingInvoice == invoice || (invoice.Id != Guid.Empty && b.OutgoingInvoice.Id == invoice.Id));
        if (invoice.SaleInvoiceBridges.Any(ofSale))
            return;
        if (db.SaleInvoiceBridgeSet.Local.Where(b => b.Sale == sale || ofSale(b)).Any(ofInvoice))
            return;
        db.SaleInvoiceBridgeSet.Add(new SaleInvoiceBridge { OutgoingInvoice = invoice, Sale = sale });
    }

    public static OutgoingInvoice OpenDraftOf(AppDatabase db, Sale sale)
    {
        if (sale == null)
            return null;
        return db.SaleInvoiceBridgeSet
            .Where(b => b.Sale.Id == sale.Id && b.OutgoingInvoice.Status == OutgoingInvoiceStatus.DRAFT)
            .Select(b => b.OutgoingInvoice)
            .ToList()
            .Distinct()
            .Where(i => string.IsNullOrEmpty(i.FaktAppID) && i.DeliveryNote == null && SameRef(i.Currency?.Id, sale.Currency?.Id) && SameTenant(i, sale))
            .Where(i => !IsMonthlyDraft(i))
            .OrderByDescending(i => i.DateCreated < NoDate ? DateTime.MaxValue : i.DateCreated)
            .FirstOrDefault();
    }

    private static List<OutgoingInvoice> InvoiceLines(AppDatabase db, SalesOrder order, string when, List<SalesOrderItem> only = null, bool byHand = false, bool checkedAgreed = false, decimal billedAhead = 0m)
    {
        var lines = only ?? InvoiceableLines(order);
        var made = new List<OutgoingInvoice>();
        if (lines.Count == 0)
            return made;

        if (!checkedAgreed)
            RefuseOverAgreed(db, order, lines);

        var sale = order.Sale;
        var monthly = lines.Where(IsMonthlyLine).ToList();
        OutgoingInvoice monthlyDraft = null;
        if (monthly.Count > 0)
        {
            var invoice = MonthlyDraftOf(db, sale, DateTime.Today);
            if (invoice == null && monthly.Sum(LineNet) == 0m)
                App.Log.Info($"Order {order.Number}: {monthly.Count} line(s) of a monthly service at 0 wait for the customer's next monthly draft.");
            else
            {
                monthlyDraft = OnDraft(db, invoice, sale, order, monthly);
                App.Log.Info($"Order {order.Number}: {monthly.Count} line(s) of a monthly service on the customer's monthly draft ({when}).");
                made.Add(monthlyDraft);
            }
        }

        var others = lines.Where(l => !IsMonthlyLine(l)).ToList();
        if (others.Count > 0)
        {

            var open = byHand ? OpenDraftOf(db, sale) : null;
            if (open != null && HoldsOnlyParts(db, open))
                open = null;
            var invoice = OnDraft(db, open, sale, order, others);
            App.Log.Info($"Order {order.Number}: {others.Count} one-off line(s) on a draft invoice ({when}).");
            made.Add(invoice);
        }

        if (monthlyDraft != null)
            InvoicePendingOrderLines(db, monthlyDraft, sale?.Customer, billedAhead, sale);
        return made;
    }

    private static bool HoldsOnlyParts(AppDatabase db, OutgoingInvoice draft)
    {
        var items = draft.Items?.ToList() ?? new List<OutgoingInvoiceItem>();
        if (items.Count == 0 || items.Any(i => i.SalesSubscription != null))
            return false;
        var id = draft.Id;
        return id != Guid.Empty && !db.SalesOrderItemSet.Any(l => l.OutgoingInvoiceItem != null && l.OutgoingInvoiceItem.Invoice.Id == id);
    }

    private static OutgoingInvoice OnDraft(AppDatabase db, OutgoingInvoice invoice, Sale sale, SalesOrder order, List<SalesOrderItem> lines)
    {
        if (invoice == null)
            invoice = NewDraft(db, sale, order.Tenant);
        else
            Bridge(db, invoice, sale);
        AddLines(db, invoice, order, lines);
        return invoice;
    }

    public static List<SalesOrderItem> InvoiceableLines(SalesOrder order)
    {
        var process = order.Sale?.Process;
        var freeText = process != null && (ProcessQuery.Has(process, ProcessFeatures.Lines) || !ProcessQuery.IsKind(process, ProcessKind.GOODS));
        return order.Items
            .Where(i => (i.Service != null && i.Service.Type == ServiceType.SERVICE) || (freeText && i.Service == null && i.Item == null))
            .Where(i => i.Quantity > 0m && i.UnitPrice != 0m && i.OutgoingInvoiceItem == null && i.NextBilling == null)
            .ToList();
    }

    public static List<OutgoingInvoice> InvoicePlannedOrderLines(AppDatabase db, DateTime? asOf = null)
    {
        using var origin = Origins.As(Origin.RULE, Origins.OrderInvoicing);
        var today = (asOf ?? DateTime.Today).Date;
        var due = db.SalesOrderItemSet
            .Where(i => i.NextBilling != null && i.NextBilling <= today && i.OutgoingInvoiceItem == null
                && i.Service != null && i.Service.Type == ServiceType.SERVICE && i.Quantity > 0m && i.UnitPrice != 0m
                && (i.Order.Status == SalesOrderStatus.CONFIRMED || i.Order.Status == SalesOrderStatus.PROCESSED))
            .ToList();
        var made = new List<OutgoingInvoice>();
        foreach (var group in due.GroupBy(i => new { Order = i.Order.Id, Day = i.NextBilling.Value.Date }).OrderBy(g => g.Key.Day))
        {
            var order = group.First().Order;
            var lines = group.ToList();
            var when = string.Format(App.Translations.MsgCaseWaitsPlanned, group.Key.Day.ToString("d. M. yyyy"));

            var what = $"tenant {order.Sale?.Tenant?.Code ?? order.Tenant?.Code}, case {order.Sale?.RunningNumber}, order {order.Number}";
            UndoMark undo = null;
            var failed = false;
            try
            {
                undo = new UndoMark(db, lines);
                if (CaseLines.WhyOverAgreed(db, order.Sale, lines) != null)
                    CaseLines.ReportOverAgreed(db, order, lines, when);
                else
                {
                    var monthly = lines.Where(IsMonthlyLine).ToList();
                    if (monthly.Count > 0)
                    {

                        var existing = MonthlyDraftOf(db, order.Sale, DateTime.Today);
                        var draft = OnDraft(db, existing, order.Sale, order, monthly);
                        if (existing == null)
                            undo.Created.Add(draft);
                        if (!made.Contains(draft))
                            made.Add(draft);
                        App.Log.Info($"Order {order.Number}: {monthly.Count} line(s) of a monthly service planned for {group.Key.Day:yyyy-MM-dd} on the customer's monthly draft.");
                    }
                    var others = lines.Where(l => !IsMonthlyLine(l)).ToList();
                    if (others.Count > 0)
                    {
                        var invoice = NewDraft(db, order.Sale, order.Tenant);
                        undo.Created.Add(invoice);
                        invoice.TaxPointDate = group.Key.Day;
                        AddLines(db, invoice, order, others);
                        made.Add(invoice);
                        App.Log.Info($"Order {order.Number}: {others.Count} line(s) planned for {group.Key.Day:yyyy-MM-dd} on a draft invoice.");
                    }

                    var fault = Outbound.TestMode ? TestFault?.Invoke(lines.First()) : null;
                    if (fault != null)
                        throw fault;
                }
            }
            catch (Exception ex)
            {
                failed = true;
                foreach (var draft in undo?.Created ?? new List<OutgoingInvoice>())
                    made.Remove(draft);
                DropFailedGroup(db, what, ex, () => undo?.Run(), () => CaseLines.ReportFailed(db, order, lines, when, ex));
            }
            if (!failed)
                SaveGroup(db, what);
        }
        return made;
    }

    private static void SaveGroup(AppDatabase db, string what)
    {
        try
        {
            db.SaveChanges();
        }
        catch (Exception saveError)
        {
            App.Log.Error($"[Invoicing] {what}: the save of the group failed, the run stops (the groups before are saved) - {saveError.Message}", saveError);
            throw;
        }
    }

    private static void DropFailedGroup(AppDatabase db, string what, Exception error, Action undo, Action report)
    {
        try
        {
            db.SaveChangesWithoutEventPropagation();
            undo();
            db.SaveChangesWithoutEventPropagation();
        }
        catch (Exception dropError)
        {
            App.Log.Error($"[Invoicing] {what}: the failed group could not be dropped, the run stops (the groups before are saved) - {dropError.Message} (the error: {error.Message})", dropError);
            throw;
        }
        try
        {
            report();
        }
        catch (Exception reportError)
        {
            App.Log.Error($"[Invoicing] {what}: the error could not be reported (the group is dropped) - {reportError.Message} (the error: {error.Message})", reportError);
        }
        SaveGroup(db, what + " (the task of its error)");
    }

    private static void RequireOwnDraft(OutgoingInvoice draft, bool deleted)
    {
        if (draft == null)
            return;
        if (draft.Status != OutgoingInvoiceStatus.DRAFT || !string.IsNullOrEmpty(draft.FaktAppID) || (deleted && !string.IsNullOrEmpty(draft.Number)))
            throw new InvalidOperationException($"the draft {draft.Number} ({draft.Id}) is {draft.Status?.Code}{(string.IsNullOrEmpty(draft.FaktAppID) ? "" : ", in FaktApp")}{(deleted && !string.IsNullOrEmpty(draft.Number) ? ", numbered" : "")}: the undo leaves it");
    }

    private sealed class UndoMark
    {
        private readonly AppDatabase db;
        private readonly List<SalesOrderItem> lines;
        private readonly HashSet<Guid> bridgesBefore;
        private readonly List<(SalesOrder Order, OutgoingInvoice Invoice)> invoicesBefore;
        public readonly List<OutgoingInvoice> Created = new List<OutgoingInvoice>();

        private readonly Sale sale;

        public UndoMark(AppDatabase db, List<SalesOrderItem> lines)
        {
            this.db = db;
            this.lines = lines;
            sale = lines.FirstOrDefault()?.Order?.Sale;
            var ofSale = sale;

            bridgesBefore = new HashSet<Guid>(db.SaleInvoiceBridgeSet.Where(b => b.Sale == ofSale).Select(b => b.Id).ToList());
            invoicesBefore = lines.Select(l => l.Order).Where(o => o != null).Distinct().Select(o => (o, o.OutgoingInvoice)).ToList();
        }

        public void Run()
        {
            foreach (var draft in Created)
                RequireOwnDraft(draft, deleted: true);
            foreach (var line in lines.Where(l => l.OutgoingInvoiceItem != null).ToList())
                RequireOwnDraft(line.OutgoingInvoiceItem.Invoice, deleted: false);
            foreach (var line in lines.Where(l => l.OutgoingInvoiceItem != null).ToList())
            {
                var item = line.OutgoingInvoiceItem;
                line.OutgoingInvoiceItem = null;
                Scope.SetByProcess(line, "OutgoingInvoiceItem");

                db.OutgoingInvoiceItemSet.Delete(item);
            }
            foreach (var (order, invoice) in invoicesBefore)
                if (!ReferenceEquals(order.OutgoingInvoice, invoice))
                {
                    order.OutgoingInvoice = invoice;
                    Scope.SetByProcess(order, "OutgoingInvoice");
                }
            var ofSale = sale;

            foreach (var bridge in db.SaleInvoiceBridgeSet.Where(b => b.Sale == ofSale).ToList().Where(b => !bridgesBefore.Contains(b.Id)).ToList())
                db.SaleInvoiceBridgeSet.Delete(bridge);
            foreach (var draft in Created)
            {
                var ofDraft = draft;
                foreach (var item in db.OutgoingInvoiceItemSet.Where(i => i.Invoice == ofDraft).ToList())
                    db.OutgoingInvoiceItemSet.Delete(item);
                db.OutgoingInvoiceSet.Delete(draft);
            }
        }
    }

    public static decimal LineNet(SalesOrderItem line) => line.Quantity * line.UnitPrice * (1m - line.DiscountPercent / 100m);

    public static bool IsMonthlyService(Service service) =>
        service != null && service.MonthlyInvoicing && service.Type != null && service.Type.Code == ServiceType.SERVICE.Code;

    public static bool IsMonthlyLine(SalesOrderItem line) => line != null && IsMonthlyService(line.Service);

    public static bool IsMonthlyDraft(OutgoingInvoice invoice) =>
        invoice != null && invoice.Items != null && invoice.Items.Any(i => IsMonthlyService(i.Service));

    private static readonly DateTime NoDate = new DateTime(2000, 1, 1);

    public static OutgoingInvoice MonthlyDraftOf(AppDatabase db, Sale sale, DateTime day)
    {
        var customer = sale?.Customer;
        if (customer == null)
            return null;
        var saleIds = db.SaleSet.Where(s => s.Customer == customer).Select(s => s.Id).ToList();
        var unsaved = db.SaleInvoiceBridgeSet.Local
            .Where(b => b.OutgoingInvoice != null && b.OutgoingInvoice.Status == OutgoingInvoiceStatus.DRAFT
                && b.Sale != null && (b.Sale.Customer == customer || saleIds.Contains(b.Sale.Id)))
            .Select(b => b.OutgoingInvoice)
            .ToList();
        var drafts = db.SaleInvoiceBridgeSet
            .Where(b => b.OutgoingInvoice.Status == OutgoingInvoiceStatus.DRAFT && saleIds.Contains(b.Sale.Id))
            .Select(b => b.OutgoingInvoice)
            .ToList()
            .Concat(unsaved)
            .Distinct()
            .Where(i => string.IsNullOrEmpty(i.FaktAppID) && i.DeliveryNote == null && IsMonthlyDraft(i))
            .Where(i => SameRef(i.Currency?.Id, sale.Currency?.Id) && SameTenant(i, sale))
            .Where(i => i.DateCreated < NoDate || (i.DateCreated.Year == day.Year && i.DateCreated.Month == day.Month))
            .OrderByDescending(i => i.SaleInvoiceBridges.Any(b => b.Sale != null && b.Sale.Id == sale.Id))
            .ThenByDescending(i => i.DateCreated)
            .ToList();
        return drafts.FirstOrDefault();
    }

    private static bool SameRef(Guid? a, Guid? b) => (a ?? Guid.Empty) == (b ?? Guid.Empty);

    private static bool SameTenant(OutgoingInvoice invoice, Sale sale) =>
        TenantContext.Same(invoice?.Tenant, sale?.Tenant);

    public static OutgoingInvoice NewDraft(AppDatabase db, Sale sale, Tenant fallbackTenant, bool taxPointToday = true)
    {
        var tenant = sale?.Tenant ?? fallbackTenant;
        OutgoingInvoice invoice;
        using (tenant != null ? TenantContext.ForStamp(tenant) : null)
        {
            invoice = db.OutgoingInvoiceSet.Add(new OutgoingInvoice
            {

                Tenant = tenant,
                TenantCode = tenant?.Code ?? string.Empty,
                Status = OutgoingInvoiceStatus.DRAFT,
                Currency = sale?.Currency,
                DueDate = DateTime.Now.AddDays(InvoicingSettingsQuery.DueDays(db, sale)),
            });
        }
        if (taxPointToday)
            invoice.TaxPointDate = DateTime.Today;
        db.SaleInvoiceBridgeSet.Add(new SaleInvoiceBridge { OutgoingInvoice = invoice, Sale = sale });
        return invoice;
    }

    private static void AddLines(AppDatabase db, OutgoingInvoice invoice, SalesOrder order, List<SalesOrderItem> lines)
    {

        if (invoice != null && !string.IsNullOrEmpty(invoice.FaktAppID))
        {
            App.Log.Error($"Order {order?.Number}: {lines?.Count} line(s) refused - invoice {invoice.Number} is in FaktApp ({invoice.FaktAppID}).");
            throw new BusinessException($"Invoice {invoice.Number} is in FaktApp - no line of order {order?.Number} can be added to it.");
        }

        var sale = order.Sale;

        var made = lines.Select(line => (Line: line,

            Tax: VatRules.For(db, sale?.Customer?.Company, line.Service?.TaxType ?? VatRules.DomesticStandard(db, sale), goods: false),
            Unit: line.UnitOfMeasure ?? line.Service?.UnitOfMeasure ?? CaseLines.DefaultUnit(db))).ToList();
        var missing = made.Where(m => m.Tax == null || m.Unit == null).Select(m => m.Line.Name).ToList();
        if (missing.Count > 0)
            throw new BusinessException($"Order {order?.Number}: the line(s) {string.Join(", ", missing)} have no unit or tax type (nor their service, nor a default unit): they cannot go on an invoice.");
        var summarizeMakej = sale?.Customer?.MakejInvoiceSummary == true && !CaseLines.HandMade(order);
        foreach (var (line, tax, unit) in made)
        {
            if (summarizeMakej)
            {
                var baseName = string.IsNullOrWhiteSpace(sale?.Name)
                    ? (line.Service?.Name ?? line.Name ?? "")
                    : $"{sale.Name} – {(line.Service?.Name ?? line.Name ?? "")}";
                var existing = invoice.Items.FirstOrDefault(i =>
                    i.SalesSubscription == null
                    && i.Name == baseName
                    && i.Service == line.Service
                    && i.UnitPrice == line.UnitPrice
                    && i.DiscountPercent == line.DiscountPercent
                    && i.TaxType == tax
                    && i.UnitOfMeasure == unit);
                if (existing != null)
                {
                    existing.Quantity += line.Quantity;
                    if (!string.IsNullOrWhiteSpace(line.Name))
                        existing.Description = string.IsNullOrWhiteSpace(existing.Description)
                            ? line.Name
                            : existing.Description + "\n" + line.Name;
                    line.OutgoingInvoiceItem = existing;
                    line.InvoicedQuantity = line.Quantity;
                    Scope.SetByProcess(line, "OutgoingInvoiceItem");
                    continue;
                }
                var summaryItem = db.OutgoingInvoiceItemSet.Add(new OutgoingInvoiceItem
                {
                    Name = baseName,
                    Description = line.Name ?? "",
                    Invoice = invoice,
                    Service = line.Service,
                    Quantity = line.Quantity,
                    UnitPrice = line.UnitPrice,
                    DiscountPercent = line.DiscountPercent,
                    TaxType = tax,
                    UnitOfMeasure = unit,
                    ReviewStatus = ReviewStatus.IS_KNOWN,
                });
                invoice.Items.Add(summaryItem);
                line.OutgoingInvoiceItem = summaryItem;
                line.InvoicedQuantity = line.Quantity;
                Scope.SetByProcess(line, "OutgoingInvoiceItem");
                continue;
            }
            var invoiceItem = db.OutgoingInvoiceItemSet.Add(new OutgoingInvoiceItem
            {
                Name = string.IsNullOrWhiteSpace(line.Name) ? line.Service?.Name ?? "" : line.Name,
                Description = line.Description ?? "",
                Invoice = invoice,
                Service = line.Service,
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
                DiscountPercent = line.DiscountPercent,
                TaxType = tax,
                UnitOfMeasure = unit,
                ReviewStatus = ReviewStatus.IS_KNOWN,
            });
            invoice.Items.Add(invoiceItem);
            line.OutgoingInvoiceItem = invoiceItem;
            line.InvoicedQuantity = line.Quantity;
            Scope.SetByProcess(line, "OutgoingInvoiceItem");
        }
        order.OutgoingInvoice = invoice;
        Scope.SetByProcess(order, "OutgoingInvoice");
    }

    public static int InvoicePendingOrderLines(AppDatabase db, OutgoingInvoice invoice, Customer customer = null, decimal billedAhead = 0m, Sale aheadSale = null)
    {
        if (invoice == null || invoice.Status != OutgoingInvoiceStatus.DRAFT || !string.IsNullOrEmpty(invoice.FaktAppID) || invoice.DeliveryNote != null)
            return 0;
        using var origin = Origins.As(Origin.RULE, Origins.OrderInvoicing);
        customer ??= invoice.SaleInvoiceBridges.Select(b => b.Sale?.Customer).FirstOrDefault(c => c != null);
        if (customer == null)
            return 0;
        var saleIds = db.SaleSet.Where(s => s.Customer == customer).Select(s => s.Id).ToList();
        var orders = db.SalesOrderSet
            .Where(o => saleIds.Contains(o.Sale.Id) && (o.Status == SalesOrderStatus.PROCESSED || o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.AWAITING_STOCK))
            .ToList()
            .Where(o => !o.InvoiceOnCompletion || o.Status == SalesOrderStatus.PROCESSED)
            .Where(o => SameRef(o.Sale?.Currency?.Id, invoice.Currency?.Id) && TenantContext.Same(o.Sale?.Tenant ?? o.Tenant, invoice.Tenant))
            .ToList();
        var taken = 0;
        foreach (var order in orders)
        {
            var lines = InvoiceableLines(order).Where(IsMonthlyLine).ToList();
            if (lines.Count == 0)
                continue;

            var ahead = aheadSale != null && order.Sale != null && (order.Sale == aheadSale || order.Sale.Id == aheadSale.Id) ? billedAhead : 0m;
            if (CaseLines.WhyOverAgreed(db, order.Sale, lines, ahead) != null)
            {
                CaseLines.ReportOverAgreed(db, order, lines, App.Translations.MsgCaseWaitsMonthly, ahead);
                continue;
            }
            Bridge(db, invoice, order.Sale);
            AddLines(db, invoice, order, lines);
            order.DateModified = DateTime.Now;
            taken++;
            App.Log.Info($"Order {order.Number}: {lines.Count} waiting line(s) of a monthly service joined the monthly draft.");
        }
        return taken;
    }

    public static void InvoiceSaleSubscriptions(AppDatabase db, DateTime? asOf = null)
    {
        using var origin = Origins.As(Origin.RULE, Origins.SubscriptionInvoicing);
        var today = (asOf ?? DateTime.Today).Date;

        var subscriptionSales = db.SaleSet
            .Where(sa => sa.Status != SaleStatus.CANCELED)
            .Where(sa => sa.Subscriptions.Any(sc => sc.Service.Type == ServiceType.SUBSCRIPTION));
        var activeSubscriptionSales = subscriptionSales
            .Where(sa => sa.Subscriptions
                .Any(sc => sc.ValidFrom.Value.Date <= today && (today <= sc.ValidTo.Value.Date || !sc.ValidTo.HasValue)));

        var billed = new Dictionary<Guid, DailyRun>();

        foreach (var sale in activeSubscriptionSales.ToList())
        {
            App.Log.Debug($"Invoicing Sale Subscriptions for Sale: {sale.Number}");
            var activeSubscriptions = sale.Subscriptions
                .Where(s => s.ValidFrom?.Date <= today && (today <= s.ValidTo?.Date || !s.ValidTo.HasValue));

            var todaysSubscriptions = activeSubscriptions
                .Where(s => s.NextBilling?.Date == today.Date && s.Payment != SubscriptionPayment.CARD);

            if (!todaysSubscriptions.Any()) continue;

            var due = todaysSubscriptions.ToList();
            var days = due.Select(s => (s, s.LastBilling, s.NextBilling)).ToList();
            var what = $"tenant {sale.Tenant?.Code}, case {sale.RunningNumber}";
            OutgoingInvoice newInvoice = null;
            var failed = false;
            try
            {
                newInvoice = NewDraft(db, sale, null, taxPointToday: false);
                foreach (var subscription in due)
                    BillPeriod(db, sale, newInvoice, subscription);

                var fault = Outbound.TestMode ? due.Select(s => TestSubscriptionFault?.Invoke(s)).FirstOrDefault(f => f != null) : null;
                if (fault != null)
                    throw fault;
            }
            catch (Exception ex)
            {
                failed = true;
                DropFailedGroup(db, what, ex, () =>
                {
                    foreach (var (s, last, next) in days)
                    {
                        s.LastBilling = last;
                        s.NextBilling = next;
                    }
                    if (newInvoice == null)
                        return;
                    RequireOwnDraft(newInvoice, deleted: true);

                    var invoice = newInvoice;
                    foreach (var item in db.OutgoingInvoiceItemSet.Where(i => i.Invoice == invoice).ToList())
                        db.OutgoingInvoiceItemSet.Delete(item);
                    foreach (var bridge in db.SaleInvoiceBridgeSet.Where(b => b.OutgoingInvoice == invoice).ToList())
                        db.SaleInvoiceBridgeSet.Delete(bridge);
                    db.OutgoingInvoiceSet.Delete(newInvoice);
                }, () => CaseLines.ReportSubscriptionsFailed(db, sale, due, ex));
            }
            if (!failed)
            {
                SaveGroup(db, what);
                CountBilled(billed, sale, newInvoice);
            }
        }

        JournalDailyRun(db, today, billed);

        InvoicePlannedOrderLines(db, today);
    }

    public static Func<Exception> TestJournalFault;

    private static void JournalDailyRun(AppDatabase db, DateTime today, Dictionary<Guid, DailyRun> billed)
    {
        if (billed.Count == 0)
            return;
        var what = string.Join(", ", billed.Values.Select(r => $"{r.Tenant.Code} {r.Count}"));
        var added = new List<JournalEntry>();
        try
        {
            foreach (var run in billed.Values)
                added.Add(Journal.Append(db, run.Tenant, Journal.InvoiceDaily, new JournalEntry
                {
                    Origin = Origin.RULE,
                    Actor = JournalUi.ActorScheduler,
                    Area = Area.INVOICING,
                    EntityType = nameof(OutgoingInvoice),
                    EntityId = "",
                    RecordLabel = "",
                    RecordCount = run.Count,

                    Amount = run.Amounts.Count == 1 ? run.Amounts.Values.First() : (decimal?)null,
                    Reason = $"The subscriptions due on {today:yyyy-MM-dd}: {run.Count} invoice draft(s).",
                    Inputs = System.Text.Json.JsonSerializer.Serialize(new { Day = today.ToString("yyyy-MM-dd"), Amounts = run.Amounts }),

                    Reversible = false,
                    Correction = App.Translations.MsgJournalCorrectionDaily,
                }));
            var fault = Outbound.TestMode ? TestJournalFault?.Invoke() : null;
            if (fault != null)
                throw fault;
            db.SaveChanges();
        }
        catch (Exception ex)
        {
            App.Log.Warning($"[Journal] the daily run's journal ({what}) is not written, the invoicing goes on - {ex.Message}");
            foreach (var entry in added)
            {
                try { Journal.Drop(db, entry); }
                catch (Exception dropError) { App.Log.Warning($"[Journal] an unsaved entry of the daily run could not be dropped - {dropError.Message}"); }
            }
        }
    }

    private sealed class DailyRun
    {
        public Tenant Tenant;
        public int Count;
        public Dictionary<string, decimal> Amounts = new Dictionary<string, decimal>(StringComparer.Ordinal);
    }

    private static void CountBilled(Dictionary<Guid, DailyRun> billed, Sale sale, OutgoingInvoice invoice)
    {
        var tenant = invoice?.Tenant ?? sale?.Tenant;
        if (invoice == null)
            return;
        if (tenant == null)
        {
            App.Log.Info($"[Journal] the daily run's invoice of case {sale?.RunningNumber} has no tenant: not in the journal.");
            return;
        }
        if (!billed.TryGetValue(tenant.Id, out var run))
            billed[tenant.Id] = run = new DailyRun { Tenant = tenant };
        run.Count++;
        var currency = invoice.Currency?.Code ?? sale?.Currency?.Code ?? "";
        run.Amounts[currency] = (run.Amounts.TryGetValue(currency, out var sum) ? sum : 0m) + InvoiceAmounts.Net(invoice);
    }

    private static void BillPeriod(AppDatabase db, Sale sale, OutgoingInvoice invoice, SalesSubscription subscription)
    {

        var tax = VatRules.For(db, sale.Customer?.Company, subscription.TaxType ?? subscription.Service?.TaxType, goods: subscription.Item != null);
        var unit = Outbound.TestMode && TestNoUnit != null && TestNoUnit(subscription) ? null : subscription.UnitOfMeasure ?? subscription.Service?.UnitOfMeasure;
        if (tax == null || unit == null)
            throw new BusinessException($"The subscription {subscription.Name} has no unit or tax type (nor its service): its period cannot be billed.");
        var billingDate = subscription.NextBilling!.Value.Date;
        subscription.LastBilling = billingDate;

        var nextDate = CalculateNextDate(billingDate, subscription);
        if (!subscription.ValidTo.HasValue || nextDate <= subscription.ValidTo)
            subscription.NextBilling = nextDate;

        var item = db.OutgoingInvoiceItemSet.Add(new OutgoingInvoiceItem
        {

            Name = SubscriptionPeriod.LineName(subscription, billingDate),

            Description = SubscriptionLineDescription(subscription),
            Invoice = invoice,
            SalesSubscription = subscription,
            Service = subscription.Service,
            UnitPrice = subscription.UnitPrice,
            Quantity = subscription.Quantity,

            DiscountPercent = subscription.DiscountPercent,
            TaxType = tax,
            UnitOfMeasure = unit,
            ReviewStatus = ReviewStatus.IS_KNOWN,
        });
        invoice.Items.Add(item);
        subscription.InvoiceItems.Add(item);
    }

    public static BillingFrequency FrequencyOf(SalesSubscription subscription) =>
        IsSet(subscription.BillingFrequency) ? subscription.BillingFrequency : subscription.Service.BillingFrequency;

    private static bool IsSet(BillingFrequency frequency) => frequency != null && frequency.Code != BillingFrequency.UNKNOWN.Code;

    public static DateTime CalculateNextDate(DateTime current, SalesSubscription subscription)
    {

        var anchorDay = subscription.LastDayOfMonth ? 31 : subscription.NextBilling.Value.Day;
        var frequency = FrequencyOf(subscription);

        switch (frequency.Code)
        {
            case nameof(BillingFrequency.DAILY): return current.AddDays(1);
            case nameof(BillingFrequency.WEEKLY): return current.AddDays(7);
            case nameof(BillingFrequency.BIWEEKLY): return current.AddDays(14);

            case nameof(BillingFrequency.MONTHLY): return AddMonthsAnchored(current, 1, anchorDay);
            case nameof(BillingFrequency.QUARTERLY): return AddMonthsAnchored(current, 3, anchorDay);
            case nameof(BillingFrequency.SEMIYEARLY): return AddMonthsAnchored(current, 6, anchorDay);
            case nameof(BillingFrequency.YEARLY): return AddMonthsAnchored(current, 12, anchorDay);

            default: throw new InvalidOperationException($"Unknown billing frequency: {frequency.Code}");
        }
    }

    private static DateTime AddMonthsAnchored(DateTime current, int months, int anchorDay)
    {

        var target = new DateTime(current.Year, current.Month, 1).AddMonths(months);
        int day = Math.Min(anchorDay, DateTime.DaysInMonth(target.Year, target.Month));
        return new DateTime(target.Year, target.Month, day);
    }

    private static DateTime CalculateFirstBilling(DateTime from, BillingFrequency frequency)
    {
        from = from.Date;

        return frequency.Code switch
        {
            nameof(BillingFrequency.DAILY) => from.AddDays(1),

            nameof(BillingFrequency.WEEKLY) => NextWeekday(from, DayOfWeek.Monday),
            nameof(BillingFrequency.BIWEEKLY) => NextWeekday(from, DayOfWeek.Monday),

            nameof(BillingFrequency.MONTHLY) => FirstOfNextMonth(from),
            nameof(BillingFrequency.QUARTERLY) => FirstOfNextPeriod(from, 3),
            nameof(BillingFrequency.SEMIYEARLY) => FirstOfNextPeriod(from, 6),
            nameof(BillingFrequency.YEARLY) => new DateTime(from.Year + 1, 1, 1),

            _ => throw new InvalidOperationException($"Unknown billing frequency: {frequency}")
        };
    }

    private static DateTime FirstOfNextMonth(DateTime from)
        => new DateTime(from.Year, from.Month, 1).AddMonths(1);

    private static DateTime FirstOfNextPeriod(DateTime from, int step)
    {
        int monthIndex = (from.Month - 1);
        int nextBoundary = ((monthIndex / step) + 1) * step;
        return new DateTime(from.Year, 1, 1).AddMonths(nextBoundary);
    }

    private static DateTime NextWeekday(DateTime from, DayOfWeek day)
    {
        int diff = ((int)day - (int)from.DayOfWeek + 7) % 7;
        return from.AddDays(diff == 0 ? 7 : diff);
    }
}

public static class SubscriptionPeriod
{
    public static string LineName(SalesSubscription subscription, DateTime billingDate)
    {
        var name = InvoiceBase(subscription);
        return $"{name} {Suffix(billingDate, ServiceManagementService.FrequencyOf(subscription))}".Trim();
    }

    public static string InvoiceBase(SalesSubscription subscription)
    {
        var text = Clean(subscription?.InvoiceText);
        return text.Length > 0 ? text : BaseName(subscription?.Name, subscription?.Service?.Name);
    }

    public static string BaseName(string subscriptionName, string serviceName)
    {
        var name = Clean(subscriptionName);
        var service = Clean(serviceName);
        if (name.Length == 0) return service;

        if (service.Length > name.Length && service.EndsWith(name, StringComparison.OrdinalIgnoreCase)) return service;
        return name;
    }

    private static string Clean(string text) => (text ?? "").Trim().TrimEnd('-', '–', ':', ',', ' ').Trim();

    public static string Suffix(DateTime billingDate, BillingFrequency frequency)
    {
        var months = frequency?.Code switch
        {
            nameof(BillingFrequency.QUARTERLY) => 3,
            nameof(BillingFrequency.SEMIYEARLY) => 6,
            nameof(BillingFrequency.YEARLY) => 12,
            _ => 1,
        };
        var first = Month(billingDate);
        return months == 1 ? first : $"{first}–{Month(billingDate.AddMonths(months - 1))}";
    }

    private static string Month(DateTime date) => date.ToString("yyyy'/'MM", System.Globalization.CultureInfo.InvariantCulture);
}
