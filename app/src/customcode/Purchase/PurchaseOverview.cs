namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public sealed class PurchaseOverview
{
    public static bool CanSee(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        TenantModules.Enabled(db, ctx, TenantModules.Purchase) && Access.Can(ctx, db, Permission.PurchasingView);

    public static PurchaseOverview Page(AppDatabase db, IBusinessContext<UserProfile> ctx, long days)
    {
        if (!CanSee(db, ctx)) return new PurchaseOverview();
        var tenant = TenantContext.Current(db, ctx);
        int period = days == 90 ? 90 : 30;
        return FinanceQuery.Cached(db, $"purchase-overview:{tenant.Id}:{ctx.User?.Id}:{period}", () => Build(db, ctx, tenant, period));
    }

    public int Days = 30;
    public string Currency;
    public bool Warehouse, CanOrder;
    public DateTime Today => Clock.Today;
    public DateTime Start => Today.AddDays(-Days);
    public DateTime Previous => Start.AddDays(-Days);
    public readonly List<PurchaseOrder> Open = new();
    public readonly Dictionary<Guid, string> Action = new(), Need = new(), Alerts = new();
    public readonly Dictionary<Guid, IncomingInvoice> Other = new();
    public readonly List<IncomingInvoice> Invoices = new(), Warnings = new();
    public readonly List<QueueReservationItem> Queue = new();
    private readonly Dictionary<Guid, string> quantities = new();
    public string Missing(QueueReservationItem q) => quantities[q.Id];
    public readonly Dictionary<Guid, decimal?> Net = new();
    public readonly Dictionary<Guid, decimal> Original = new();
    public int Late => Open.Count(o => o.RequiredDate?.Date < Today);
    public int Drafts => Open.Count(o => o.Status == PurchaseOrderStatus.NEW);
    public int MissingDates => Invoices.Count(i => !i.IssueDate.HasValue);
    public int MissingRates => Invoices.Count(i => i.IssueDate.HasValue && !Net[i.Id].HasValue);
    public decimal? Total(IEnumerable<IncomingInvoice> items)
    {
        var values = items.Select(i => Net[i.Id]).ToList();
        return values.Any(v => v == null) ? null : values.Sum();
    }
    public decimal? Current => Total(Invoices.Where(i => i.IssueDate >= Start));
    public decimal? Prior => Total(Invoices.Where(i => i.IssueDate < Start));
    public string Money(decimal? value) => value.HasValue ? Fin.Money2(value.Value, Currency) : "–";
    public string Change => string.Format(App.Translations.PovChange, Days, Money(Current - Prior));
    public string Period => string.Format(App.Translations.SovRange, DeliveryCoverage.Day(Start), DeliveryCoverage.Day(Today.AddDays(-1)),
        DeliveryCoverage.Day(Previous), DeliveryCoverage.Day(Start.AddDays(-1)), DeliveryCoverage.Day(Today), Currency);
    public string Pending => string.Format(App.Translations.PovPending, Drafts, Open.Count(o => o.Status == PurchaseOrderStatus.SENT), Open.Count(o => o.Status == PurchaseOrderStatus.CONFIRMED));
    public string Limits => string.Format(App.Translations.PovLimits, MissingDates, MissingRates);
    public string Focus => Action.Count + Need.Count + Alerts.Count == 0 ? App.Translations.OvClear : App.Translations.OvReview;
    public string Supplier(IncomingInvoice i) => PurchaseCases.SupplierOf(i)?.Name ?? App.Translations.PovUnknown;
    public static string SupplierName(PurchaseOrder o) => o.Purchase?.Supplier?.Company?.Name ?? App.Translations.PovUnknown;
    public string Number(IncomingInvoice i) => string.IsNullOrWhiteSpace(i.SupplierNumber) ? i.Number : i.SupplierNumber;
    public string OriginalText(IncomingInvoice i) => Fin.Money2(Original[i.Id], i.Currency?.Code ?? "?");
    public string GraphTitle => string.Format(App.Translations.PovGraph, Days / 6, Currency);
    public List<string> Labels => Enumerable.Range(0, 6).Select(i => $"{1 + i * Days / 6}–{(i + 1) * Days / 6}").ToList();
    public List<decimal> Series(bool prior)
    {
        var start = prior ? Previous : Start;
        return Enumerable.Range(0, 6).Select(i => Total(Invoices.Where(x =>
            x.IssueDate >= start.AddDays(i * Days / 6) && x.IssueDate < start.AddDays((i + 1) * Days / 6))) ?? 0m).ToList();
    }

    public IQueryable<PurchaseOrder> Orders(string view) => Open.Where(o => view == "orders" ||
        (view == "late" ? o.RequiredDate?.Date < Today : Action.ContainsKey(o.Id)))
        .OrderBy(o => o.RequiredDate ?? DateTime.MaxValue).ThenBy(o => o.Number).AsQueryable();
    public IQueryable<QueueReservationItem> Needs(string view) => Queue.Where(q => view == "queue" || Need.ContainsKey(q.Id)).AsQueryable();
    private IEnumerable<IncomingInvoice> Filter(string supplier) => string.IsNullOrEmpty(supplier) ? Invoices :
        Guid.TryParse(supplier, out var id) ? Invoices.Where(i => (PurchaseCases.SupplierOf(i)?.Id ?? Guid.Empty) == id) : Enumerable.Empty<IncomingInvoice>();
    public IQueryable<IncomingInvoice> Documents(string view, string supplier) => Filter(supplier)
        .Where(i => view == "missing" ? !i.IssueDate.HasValue : view == "before" ? i.IssueDate < Start : i.IssueDate >= Start)
        .OrderByDescending(i => i.IssueDate).AsQueryable();
    public sealed class SupplierTotal
    {
        public Guid Id;
        public string Name;
        public decimal? Current, Prior;
        public decimal? Change => Current - Prior;
    }
    public readonly Dictionary<Guid, SupplierTotal> Suppliers = new();

    public IQueryable<IncomingInvoice> Breakdown() => Invoices.Where(i => Suppliers.ContainsKey(i.Id))
        .OrderByDescending(i => MissingRates == 0 ? Suppliers[i.Id].Change : null).ThenBy(Supplier).AsQueryable();

    public int InvoiceCount => Invoices.Count(i => i.IssueDate >= Start);
    public int PriorCount => Invoices.Count(i => i.IssueDate < Start);
    public int Undated => Open.Count(o => !o.RequiredDate.HasValue);
    public decimal? ChangePercent, TopShare;
    public string Verdict = "", Drivers = "", Mix = "";
    public OperationsAdvice Advice = new(Advisors.Purchase, 30, null);
    private readonly HashSet<Guid> conflicts = new();
    public readonly Dictionary<Guid, string> Affected = new();
    public readonly List<SalesOrder> Deliveries = new();
    private string Url => Fin.Relative(App.Urls.Pages.PurchaseOverview.Generate()) + "?Days=" + Days;
    public string DeliveryLabel => string.Format(App.Translations.PovAffected, Deliveries.Count);
    public string SupplierTitle(string filter) => Guid.TryParse(filter, out var id)
        ? Suppliers.Values.FirstOrDefault(s => s.Id == id)?.Name ?? App.Translations.OvUnavailable : "";

    private void Compare()
    {
        if (Suppliers.Count == 0) return;
        Verdict = string.Format(App.Translations.PovCounts, Days, PriorCount, InvoiceCount);
        if (MissingRates > 0) return;
        if (Prior > 0m) ChangePercent = Math.Round(100m * (Current.Value - Prior.Value) / Prior.Value, 1);
        Verdict += " " + string.Format(App.Translations.SovChange, Money(Prior), Money(Current), Money(Current - Prior))
            + (ChangePercent.HasValue ? " (" + ChangePercent.Value.ToString("+0.#;-0.#;0") + " %)" : "");
        var up = Suppliers.Values.Where(s => s.Change > 0).OrderByDescending(s => s.Change).ThenBy(s => s.Name).FirstOrDefault();
        var down = Suppliers.Values.Where(s => s.Change < 0).OrderBy(s => s.Change).ThenBy(s => s.Name).FirstOrDefault();
        Drivers = string.Join(" · ", new[] { up, down }.Where(s => s != null)
            .Select(s => s.Name + " " + (s.Change > 0 ? "+" : "") + Money(s.Change)));
        var top = Suppliers.Values.Where(s => s.Id != Guid.Empty && s.Current > 0)
            .OrderByDescending(s => s.Current).ThenBy(s => s.Name).FirstOrDefault();
        if (top == null || Current <= 0 || Suppliers.Values.Any(s => s.Current < 0)
            || Invoices.Any(i => i.IssueDate >= Start && PurchaseCases.SupplierOf(i) == null)) return;
        TopShare = Math.Round(100m * top.Current.Value / Current.Value, 1);
        Mix = string.Format(App.Translations.PovShare, top.Name, TopShare.Value.ToString("0.#"));
    }

    private void LinkDeliveries(DeliveryCoverage coverage)
    {
        if (!coverage.Sales) return;
        var open = Open.ToDictionary(o => o.Id);
        var links = from gap in coverage.Gaps.Values
                    from q in gap.Links
                    where q.Reservation.Type == QueueReservationType.PURCHASE && q.Status == QueueReservationItemStatus.ORDERED
                        && q.PurchaseOrderItem?.Order != null && open.ContainsKey(q.PurchaseOrderItem.Order.Id)
                    select new { Sale = gap.Issue.Order, Purchase = open[q.PurchaseOrderItem.Order.Id], gap.Label };
        foreach (var group in links.GroupBy(x => x.Sale.Id).OrderBy(g => g.First().Sale.RequiredDate ?? DateTime.MaxValue))
        {
            var sale = group.First().Sale;
            Deliveries.Add(sale);
            Affected[sale.Id] = string.Join(", ", group.Select(x => x.Purchase.Number + " (" + DeliveryCoverage.Day(x.Purchase.RequiredDate)
                + ") · " + x.Label).Distinct());
            foreach (var link in group.Where(x => x.Purchase.RequiredDate?.Date > sale.RequiredDate?.Date))
            {
                if (!conflicts.Add(link.Purchase.Id)) continue;
                if (Action.TryGetValue(link.Purchase.Id, out var reason))
                    Action[link.Purchase.Id] = reason + " · " + App.Translations.PovConflict;
                else Action[link.Purchase.Id] = App.Translations.PovConflict;
            }
        }
    }

    private static PurchaseOverview Build(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, int days)
    {
        var rates = FinanceRates.Of(db, tenant);
        var r = new PurchaseOverview { Days = days, Currency = rates.BaseCode,
            Warehouse = TenantModules.Enabled(db, ctx, TenantModules.Warehouse) };
        r.CanOrder = r.Warehouse && Access.CanWrite(ctx, db);
        var from = r.Previous;
        var until = r.Today;
        r.Invoices.AddRange(PurchaseCases.List(db.IncomingInvoiceSet, db, ctx)
            .Where(i => (i.Status == IncomingInvoiceStatus.APPROVED || i.Status == IncomingInvoiceStatus.PAID)
                && (i.IssueDate == null || i.IssueDate >= from && i.IssueDate < until))
            .Include(i => i.Items).Include(i => i.Currency).Include(i => i.Supplier).ThenInclude(s => s.Company)
            .Include(i => i.Purchase).ThenInclude(p => p.Supplier).ThenInclude(s => s.Company).ToList());
        foreach (var invoice in r.Invoices)
        {
            var code = invoice.Currency?.Code?.Trim().ToUpperInvariant();
            var value = invoice.Items.Any() ? InvoiceAmounts.Net(invoice) : invoice.TotalWithoutTax;
            r.Original[invoice.Id] = value;
            r.Net[invoice.Id] = !string.IsNullOrEmpty(code) && rates.Known(code) ? rates.ToBase(value, code, until) : null;
        }
        foreach (var g in r.Invoices.Where(i => i.IssueDate.HasValue).GroupBy(i => PurchaseCases.SupplierOf(i)?.Id ?? Guid.Empty))
            r.Suppliers[g.First().Id] = new SupplierTotal { Id = g.Key, Name = r.Supplier(g.First()),
                Current = r.Total(g.Where(i => i.IssueDate >= r.Start)), Prior = r.Total(g.Where(i => i.IssueDate < r.Start)) };

        r.Compare();
        CostsAdvisor.ReviewInvoices(db, ctx, (invoice, other, why) => {
            if (r.Alerts.TryAdd(invoice.Id, why)) { r.Warnings.Add(invoice); r.Other[invoice.Id] = other; }
        });
        var urgent = new HashSet<Guid>();
        if (r.Warehouse)
        {
            var coverage = DeliveryCoverage.Read(db, ctx);
            r.Queue.AddRange(coverage.Pending(QueueReservationType.PURCHASE));
            foreach (var q in r.Queue) r.quantities[q.Id] = coverage.Gaps[q.StockIssueItem.Id].Quantity;
            foreach (var gap in coverage.Gaps.Values.Where(g => g.Issue.Order.RequiredDate?.Date <= until.AddDays(7)))
                foreach (var q in gap.Links.Where(q => q.Status == QueueReservationItemStatus.ORDERED && q.PurchaseOrderItem?.Order?.Tenant == tenant))
                    urgent.Add(q.PurchaseOrderItem.Order.Id);
            if (r.Queue.Count > 0)
            {
                var suppliers = Scope.Suppliers(db, ctx, db.SupplierSet).Select(s => s.Id).ToHashSet();
                var prices = Scope.Of(db, ctx, db.SupplierPriceListSet).Include(p => p.Items).ThenInclude(i => i.Item)
                    .ToList().Where(p => p.Supplier != null).ToLookup(p => p.Supplier.Id);
                foreach (var q in r.Queue)
                {
                    var allowed = q.Suppliers.Where(s => suppliers.Contains(s.Id)).ToList();
                    if (allowed.Count == 0) r.Need[q.Id] = App.Translations.PovSupplier;
                    else if (!allowed.Any(s => prices[s.Id].FirstOrDefault()?.Items.Any(i => i.Item == q.Item) == true))
                        r.Need[q.Id] = App.Translations.PovPrice;
                }
            }
        }
        r.Open.AddRange(Scope.Of(db, ctx, db.PurchaseOrderSet).Where(o => o.Status == PurchaseOrderStatus.NEW
            || o.Status == PurchaseOrderStatus.SENT || o.Status == PurchaseOrderStatus.CONFIRMED)
            .Include(o => o.Purchase).ThenInclude(p => p.Supplier).ThenInclude(s => s.Company).ToList());
        foreach (var o in r.Open)
        {
            if (r.Warehouse && WarehouseOverview.CanSee(db, ctx) && o.StockReceipt?.Status == WarehouseDocumentStatus.FULFILLED)
                r.Action[o.Id] = App.Translations.PovReceipt;
            else if (o.Status == PurchaseOrderStatus.NEW && (urgent.Contains(o.Id) || o.DateCreated.Date < until.AddDays(-3) || o.RequiredDate?.Date < until))
                r.Action[o.Id] = App.Translations.PovDraft;
            else if (o.RequiredDate?.Date < until) r.Action[o.Id] = App.Translations.PovLate;
            else if (!o.RequiredDate.HasValue) r.Action[o.Id] = App.Translations.OvNoDate;
        }
        if (r.Warehouse) r.LinkDeliveries(DeliveryCoverage.Read(db, ctx));
        r.Advice = new OperationsAdvice(Advisors.Purchase, days,
            r.Open.Count + r.Suppliers.Count + r.Queue.Count + r.Alerts.Count == 0 ? null : new() {
                ["openPurchases"] = r.Open.Count, ["latePurchases"] = r.Late, ["undatedPurchases"] = r.Undated,
                ["linkedSalesOrders"] = r.Deliveries.Count, ["laterPurchaseDeadlines"] = r.conflicts.Count, ["queueChecks"] = r.Need.Count, ["invoiceChecks"] = r.Alerts.Count,
                ["invoiceCount"] = r.InvoiceCount, ["previousInvoiceCount"] = r.PriorCount,
                ["spendChangePercent"] = r.ChangePercent, ["largestSupplierPercent"] = r.TopShare
            });
        return r;
    }

    public object Summary() => new {
        Screen = "PurchaseOverview", Url, Verdict, Drivers, Mix, PriorCount, ChangePercent, TopSupplierPercent = TopShare, Undated,
        LinkedSalesOrders = Deliveries.Count, LaterPurchaseDeadlines = conflicts.Count, DeliveryUrl = Url + "&View=deliveries",
        Deliveries = Deliveries.Take(20).Select(o => new { o.Number, o.RequiredDate, Supply = Affected[o.Id],
            Url = Fin.Relative(App.Urls.Pages.Sales_Order_detail.Generate(o.Id)) }),
        AsOf = Today, Days, From = Start, Through = Today.AddDays(-1), Currency, Current, Prior, Change = Current - Prior,
        MissingRates, MissingDates, InvoiceCount = Documents("invoices", "").Count(), OpenOrders = Open.Count,
        Drafts, Sent = Open.Count(o => o.Status == PurchaseOrderStatus.SENT), Confirmed = Open.Count(o => o.Status == PurchaseOrderStatus.CONFIRMED),
        Late, QueueLines = Warehouse ? (int?)Queue.Count : null,
        Suppliers = Breakdown().Take(20).ToList().Select(i => new { Supplier = Supplier(i), Suppliers[i.Id].Current, Suppliers[i.Id].Prior, Suppliers[i.Id].Change,
            Url = Url + "&View=invoices&Supplier=" + Suppliers[i.Id].Id, PriorUrl = Url + "&View=before&Supplier=" + Suppliers[i.Id].Id }),
        Priorities = Orders("").Take(20).ToList().Select(o => new { o.Number, o.RequiredDate, Reason = Action[o.Id], DueAfterCustomerDeadline = conflicts.Contains(o.Id),
            Url = Fin.Relative(App.Urls.Pages.Purchase_Order_detail.Generate(o.Id)) }),
        QueueIssues = Needs("").Take(20).ToList().Select(q => new { Item = q.Item.Name, Missing = Missing(q), Reason = Need[q.Id] }),
        InvoiceChecks = Warnings.Take(20).Select(i => new { i.Number, Reason = Alerts[i.Id], CompareWith = Other[i.Id].Number })
    };
}
