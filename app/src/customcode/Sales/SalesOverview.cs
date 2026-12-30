namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public static class SalesOverview
{
    public static bool CanSee(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Access.Can(ctx, db, Permission.SalesView) && TenantContext.Current(db, ctx) != null;

    public static Report Page(AppDatabase db, IBusinessContext<UserProfile> ctx, long days)
    {
        if (!CanSee(db, ctx)) return new Report();
        var tenant = TenantContext.Current(db, ctx);
        var period = days == 90 ? 90 : 30;
        return FinanceQuery.Cached(db, $"sales-overview:{tenant.Id}:{ctx.User?.Id}:{period}",
            () => Build(db, ctx, tenant, period));
    }

    public sealed class Amount
    {
        public Guid Id, Customer;
        public Guid? Purpose;
        public string Number, Name, Code, Period;
        public decimal Net;
        public decimal? Base, Rate;
        public DateTime? Date;
        public string Original => Fin.Money2(Net, Code ?? "?");
        public string RateText => Rate?.ToString("0.######") ?? "–";
    }

    public sealed class Comparison
    {
        public Guid Id;
        public string Name;
        public decimal? Now, Before;
        public decimal? Change => Now - Before;
    }

    public sealed class Priority
    {
        public Guid Id;
        public string Customer, Number, Reason, Step;
        public DateTime Date;
        public int Rank;
    }

    public sealed class Report
    {
        public int Days, InvoiceCount, Waiting, MissingDates;
        public bool Warehouse, Services, Margins, ShowMrr, Advice;
        public SalesInsights Insights = new();
        internal DeliveryCoverage Coverage = new();
        public bool HasRisks => Coverage.Risks.Count + Coverage.Undated.Count > 0;
        public string RiskLabel => string.Format(App.Translations.OvRisk, Coverage.Risks.Count, Coverage.Undated.Count);
        public IQueryable<SalesOrder> Deliveries() => Coverage.Deliveries();
        public string Reason(SalesOrder order) => Coverage.Reasons[order.Id];
        public string Currency;
        public DateTime Today;
        public DateTime Start => Today.AddDays(-Days);
        public DateTime Previous => Start.AddDays(-Days);
        public readonly Dictionary<Guid, Amount> Offers = new(), Orders = new(), Plans = new();
        public readonly Dictionary<Guid, Comparison> Customers = new();
        public readonly Dictionary<Guid, Priority> Issues = new();
        public readonly HashSet<Guid> Ending = new(), Active = new(), Started = new(), Ended = new();
        public decimal? Current, Prior, OfferTotal, Mrr, Added, Lost;
        public decimal? Change => Current - Prior;
        public int MissingRates => Offers.Values.Concat(Orders.Values).Concat(Plans.Values).Count(a => !a.Base.HasValue);
        public string Money(decimal? value) => value.HasValue ? Fin.Money2(value.Value, Currency) : "–";
        public string Delta(decimal? value) => (value > 0 ? "+" : "") + Money(value);
        public string OfferCaption => string.Format(App.Translations.SovOfferCaption, Offers.Count, Money(OfferTotal));
        public string OrderCaption => string.Format(App.Translations.SovOrderCaption, Days, Delta(Change));
        public string OfferAmount => Money(OfferTotal);
        public string GraphTitle => string.Format(App.Translations.SovGraph, Days / 6, Currency);
        public Comparison Decline => !Compare ? null : Customers.Values.Where(c => c.Change < 0)
            .OrderBy(c => c.Change).ThenBy(c => c.Name).FirstOrDefault();
        public string BuyerId => Decline?.Id.ToString() ?? "";
        public string Range => string.Format(App.Translations.SovRange, Day(Start), Day(Today.AddDays(-1)),
            Day(Previous), Day(Start.AddDays(-1)), Day(Today), Currency);
        public string Movement => string.Format(App.Translations.SovMovement, Money(Added), Money(Lost), Delta(Added - Lost));
        public string Missing => string.Format(App.Translations.SovMissing, MissingRates, MissingDates);
        public string Expiring => string.Format(App.Translations.SovEnding, Ending.Count);
        public string Focus => Issues.Count == 0 ? App.Translations.SovClear : string.Format(App.Translations.SovFocus, Issues.Count);
        public bool HasPlans => ShowMrr && Plans.Count > 0;

        public List<Guid> OrderIds(string customer) => Filter(customer).Select(x => x.Id).ToList();
        private IEnumerable<Amount> Filter(string customer) => string.IsNullOrEmpty(customer) ? Orders.Values
            : Guid.TryParse(customer, out var id) ? Orders.Values.Where(a => a.Customer == id) : Enumerable.Empty<Amount>();
        public string OrderTitle(string customer) => string.IsNullOrEmpty(customer) ? App.Translations.SovOrders
            : Guid.TryParse(customer, out var id) && Customers.TryGetValue(id, out var c) ? c.Name : App.Translations.SovUnavailable;
        public List<Guid> PriorityIds(string view) => Ranked().Take(view == "all" ? int.MaxValue : 3).Select(i => i.Id).ToList();
        private IEnumerable<Priority> Ranked() => Issues.Values.OrderBy(i => i.Rank).ThenBy(i => i.Date).ThenBy(i => i.Number);
        public List<Guid> PlanIds(string view) => (view == "ending" ? Ending : Plans.Keys.AsEnumerable()).ToList();
        public IQueryable<Sale> Priorities(AppDatabase db, IBusinessContext<UserProfile> ctx, string view)
        {
            var ids = PriorityIds(view);
            var rows = Scope.Of(db, ctx, db.SaleSet).Where(s => ids.Contains(s.Id)).ToDictionary(s => s.Id);
            return ids.Where(rows.ContainsKey).Select(id => rows[id]).AsQueryable();
        }
        public IQueryable<Company> Buyers(AppDatabase db, IBusinessContext<UserProfile> ctx, string view)
        {
            if (view != "absent" && view != "customers") return Array.Empty<Company>().AsQueryable();
            var ids = Customers.Keys.Where(id => view != "absent" || Insights.IsAbsent(id)).ToList();
            var rows = Scope.Of(db, ctx, db.CompanySet).Where(c => ids.Contains(c.Id)).ToList();
            return rows.OrderBy(c => Compare ? Customers[c.Id].Change : null).ThenBy(c => c.Name).AsQueryable();
        }
        public IQueryable<SalesOrder> Documents(AppDatabase db, IBusinessContext<UserProfile> ctx, string view, string customer, string campaign)
        {
            if (view != "campaign" && view != "orders") return Array.Empty<SalesOrder>().AsQueryable();
            var ids = view == "campaign" ? Orders.Values.Where(a => Insights.InCampaign(a.Purpose, campaign)).Select(a => a.Id).ToList()
                : OrderIds(customer);
            return Scope.Of(db, ctx, db.SalesOrderSet).Where(o => ids.Contains(o.Id)).ToList().AsQueryable();
        }
        public IQueryable<SalesOffer> Sent(AppDatabase db, IBusinessContext<UserProfile> ctx, string view, string campaign)
        {
            if (view != "offers" && view != "campaign") return Array.Empty<SalesOffer>().AsQueryable();
            var ids = Offers.Values.Where(a => view == "offers" || Insights.InCampaign(a.Purpose, campaign)).Select(a => a.Id).ToList();
            return Scope.Of(db, ctx, db.SalesOfferSet).Where(o => ids.Contains(o.Id)).ToList().AsQueryable();
        }
        public IQueryable<SalesSubscription> Subscriptions(AppDatabase db, IBusinessContext<UserProfile> ctx, string view)
        {
            var ids = PlanIds(view);
            return Scope.Of(db, ctx, db.SalesSubscriptionSet).Where(s => ids.Contains(s.Id)).ToList().AsQueryable();
        }
        public string OrderChange => string.Format(App.Translations.SovChange, Money(Prior), Money(Current), Delta(Change));
        public bool Compare => Orders.Count > 0 && Change.HasValue;
        public static bool Home(string view) => string.IsNullOrEmpty(view) || view == "all" || view == "advice";
        public List<string> Labels => Enumerable.Range(0, 6).Select(i => $"{1 + i * Days / 6}–{(i + 1) * Days / 6}").ToList();
        public List<decimal> Series(bool previous)
        {
            var first = previous ? Previous : Start;
            var points = new decimal[6];
            foreach (var a in Orders.Values)
            {
                var offset = (a.Date.Value - first).Days;
                if (offset >= 0 && offset < Days) points[offset * 6 / Days] += a.Base ?? 0;
            }
            return points.ToList();
        }

        public object Summary(string customer)
        {
            var root = Fin.Relative(App.Urls.Pages.SalesOverview.Generate());
            var selected = !string.IsNullOrEmpty(customer);
            var valid = Guid.TryParse(customer, out var id) && Customers.ContainsKey(id);
            if (selected && !valid) return new { Screen = "SalesOverview", Url = root, Unavailable = true };
            var url = root + "?Days=" + Days + (selected ? "&View=orders&Customer=" + id : "");
            var rows = Filter(customer).OrderByDescending(a => a.Date).ThenBy(a => a.Number).ToList();
            var now = selected ? Customers[id].Now : Current;
            var before = selected ? Customers[id].Before : Prior;
            return new
            {
                Screen = "SalesOverview", Url = url, AsOf = Today, Currency, Days, From = Start, Through = Today.AddDays(-1),
                PreviousFrom = Previous, ConstantRatesAt = Today, MissingRates, MissingConfirmationDates = MissingDates,
                Customer = selected ? Customers[id].Name : null, ConfirmedOneOffNet = now, PreviousNet = before, Change = now - before,
                Customers = Customers.Values.Where(c => !selected || c.Id == id).OrderBy(c => Compare ? c.Change : null).ThenBy(c => c.Name)
                    .Take(50).Select(c => new { c.Id, c.Name, c.Now, c.Before, c.Change }),
                OrderCount = rows.Count, Orders = rows.Take(50).Select(a => new { a.Number, a.Name, a.Date, a.Net, a.Code, a.Rate, a.Base,
                    Url = Fin.Relative(App.Urls.Pages.Sales_Order_detail.Generate(a.Id)) }),
                CompanyWide = selected ? null : new
                {
                    SentOffers = Offers.Count, OfferTotal, CasesToInvoice = InvoiceCount, WaitingForDelivery = Warehouse ? (int?)Waiting : null,
                    Deliveries = Coverage.Summary(),
                    Insights = Insights.Summary(root + "?Days=" + Days),
                    LargestDecline = Decline == null ? null : new { Decline.Name, Decline.Change,
                        Url = root + "?Days=" + Days + "&View=orders&Customer=" + BuyerId },
                    Offers = Offers.Values.OrderBy(a => a.Date).Take(50).Select(a => new { a.Number, a.Name, ValidUntil = a.Date,
                        a.Net, a.Code, a.Rate, a.Base, Url = Fin.Relative(App.Urls.Pages.Sales_Offer_detail.Generate(a.Id)) }),
                    EndingIn30Days = Services ? (int?)Ending.Count : null,
                    Subscriptions = !HasPlans ? null : new { Mrr, StartedMonthly30d = Added, EndedMonthly30d = Lost, StartEndImpact = Added - Lost },
                    PriorityCount = Issues.Count, Priorities = Ranked().Take(3).Select(i => new { i.Customer, i.Number, i.Reason, i.Step, i.Date,
                        Url = Fin.Relative(App.Urls.Pages.Sale_detail.Generate(i.Id)) })
                }
            };
        }
    }

    public static string Day(DateTime? date) => date?.ToString("d. M. yyyy") ?? "–";
    internal static decimal? Sum(IEnumerable<Amount> rows) =>
        rows.Any(a => a.Base == null) ? null : rows.Sum(a => a.Base.Value);

    private static Report Build(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, int days)
    {
        var rates = FinanceRates.Of(db, tenant);
        var today = Clock.Today;
        var r = new Report
        {
            Today = today, Days = days, Currency = rates.BaseCode,
            Services = TenantModules.Has(tenant, TenantModules.Services),
            Warehouse = TenantModules.Has(tenant, TenantModules.Warehouse),
            InvoiceCount = SaleList.Count(db, ctx, SaleList.ChipToInvoice),
            ShowMrr = Fin.On(tenant) && FinanceQuery.CanSee(db, ctx)
        };
        r.Margins = r.ShowMrr && Access.Can(ctx, db, Permission.CostsView);
        if (r.Warehouse) r.Waiting = SaleList.Count(db, ctx, SaleList.ChipDelivery);
        if (WarehouseOverview.CanSee(db, ctx)) r.Coverage = DeliveryCoverage.Read(db, ctx);
        Amount Value(Guid id, string number, DateTime? date, decimal net, string currency, Guid companyId, string name)
        {
            var code = currency?.Trim().ToUpperInvariant();
            var known = !string.IsNullOrEmpty(code) && rates.Known(code);
            return new Amount { Id = id, Customer = companyId, Name = name, Number = number, Date = date, Code = code, Net = net,
                Base = known ? rates.ToBase(net, code, today) : null,
                Rate = known ? rates.Czk(code, today) / rates.Czk(r.Currency, today) : null };
        }

        void Flag(Sale sale, int rank, DateTime date, string reason, string step)
        {
            if (sale == null || sale.ArchivedAt != null || sale.Status == SaleStatus.CANCELED) return;
            if (r.Issues.TryGetValue(sale.Id, out var prior) && (prior.Rank < rank || (prior.Rank == rank && prior.Date <= date))) return;
            r.Issues[sale.Id] = new Priority { Id = sale.Id, Number = sale.RunningNumber, Customer = sale.Customer?.Company?.Name,
                Rank = rank, Date = date, Reason = reason, Step = step };
        }

        var credited = db.CreditNoteItemSet.Where(i => i.CreditNote.Tenant == tenant && i.InvoiceItem != null && i.InvoiceItem.Invoice.Tenant == tenant)
            .Select(i => i.InvoiceItem.Id).ToHashSet();
        var orders = Scope.Of(db, ctx, db.SalesOrderSet).Where(o => o.Sale != null && o.Sale.Tenant == tenant && o.Sale.Status != SaleStatus.CANCELED
            && (o.ConfirmedDate == null || (o.ConfirmedDate >= r.Previous && o.ConfirmedDate < today)))
            .Select(o => new { o.Id, o.Status, o.ConfirmedDate, o.Number, Code = o.Currency != null ? o.Currency.Code : o.Sale.Currency.Code,
                Purpose = (Guid?)o.Sale.Purpose.Id, CompanyId = o.Sale.Customer.Company.Id, o.Sale.Customer.Company.Name })
            .ToList().Where(o => FinanceForecast.Confirmed(o.Status)).ToList();
        var orderIds = orders.Select(o => o.Id).ToList();
        var orderLines = Scope.OrderItems(db, ctx, db.SalesOrderItemSet)
            .Where(i => orderIds.Contains(i.Order.Id) && i.SalesSubscription == null && (i.Service == null || i.Service.Type != ServiceType.SUBSCRIPTION)
                && (i.OutgoingInvoiceItem == null || i.OutgoingInvoiceItem.Invoice.Status != OutgoingInvoiceStatus.CANCELLED))
            .Select(i => new { OrderId = i.Order.Id, InvoiceLine = (Guid?)i.OutgoingInvoiceItem.Id, i.Quantity, i.UnitPrice, i.DiscountPercent })
            .ToList().Where(i => !i.InvoiceLine.HasValue || !credited.Contains(i.InvoiceLine.Value)).ToLookup(i => i.OrderId);
        foreach (var order in orders)
        {
            var lines = orderLines[order.Id];
            if (!lines.Any()) continue;
            if (!Fin.Real(order.ConfirmedDate)) { r.MissingDates++; continue; }
            var value = Value(order.Id, order.Number, order.ConfirmedDate.Value.Date,
                lines.Sum(i => InvoiceAmounts.LineNetRounded(i.Quantity, i.UnitPrice, i.DiscountPercent)), order.Code, order.CompanyId, order.Name);
            value.Period = value.Date >= r.Start ? App.Translations.SovCurrent : App.Translations.SovPrevious;
            value.Purpose = order.Purpose;
            r.Orders.Add(order.Id, value);
        }
        foreach (var g in r.Orders.Values.GroupBy(x => x.Customer))
            r.Customers.Add(g.Key, new Comparison { Id = g.Key, Name = g.First().Name, Now = Sum(g.Where(a => a.Date >= r.Start)),
                Before = Sum(g.Where(a => a.Date < r.Start)) });
        r.Current = Sum(r.Orders.Values.Where(a => a.Date >= r.Start));
        r.Prior = Sum(r.Orders.Values.Where(a => a.Date < r.Start));

        var advice = Advisors.IsOn(tenant, Advisors.Sales);
        var until = today.AddDays(7);
        var offers = Scope.Of(db, ctx, db.SalesOfferSet).Where(o => o.Status == SalesOfferStatus.SENT
            && o.Sale != null && o.Sale.Tenant == tenant && o.Sale.Status != SaleStatus.CANCELED).ToList();
        var offerIds = offers.Select(o => o.Id).ToList();
        var offerLines = Scope.OfferItems(db, ctx, db.SalesOfferItemSet).Where(i => offerIds.Contains(i.Offer.Id))
            .Select(i => new { OfferId = i.Offer.Id, i.Quantity, i.UnitPrice, i.DiscountPercent }).ToList().ToLookup(i => i.OfferId);
        foreach (var offer in offers)
        {
            var expiry = Fin.RealOrNull(offer.ValidUntil);
            var a = Value(offer.Id, offer.Number, expiry,
                offerLines[offer.Id].Sum(i => InvoiceAmounts.LineNetRounded(i.Quantity, i.UnitPrice, i.DiscountPercent)),
                offer.Currency?.Code ?? offer.Sale.Currency?.Code, offer.Sale.Customer.Company.Id, offer.Sale.Customer.Company.Name);
            a.Purpose = offer.Sale.Purpose?.Id;
            r.Offers.Add(offer.Id, a);
            if (!advice) continue;
            var stale = BusinessAdvisor.IsStaleOffer(offer);
            var soon = expiry.HasValue && expiry <= until;
            if (soon || stale)
            {
                var date = soon ? expiry.Value : (offer.DateModified == default ? offer.DateCreated : offer.DateModified).Date;
                var reason = soon ? (stale ? App.Translations.SovBoth : App.Translations.SovExpires) : App.Translations.SovStale;
                Flag(offer.Sale, soon ? 0 : 2, date, string.Format(reason, a.Number, Day(date)), App.Translations.SovContact);
            }
        }
        r.OfferTotal = Sum(r.Offers.Values);
        if (r.Services)
        {
            var since = today.AddDays(-30);
            var subs = Scope.Of(db, ctx, db.SalesSubscriptionSet)
                .Where(x => (x.Sale == null || (x.Sale.Tenant == tenant && x.Sale.Status != SaleStatus.CANCELED))
                    && (x.ValidTo == null || x.ValidTo >= since.AddDays(-1)))
                .Select(x => new { Sub = x, Code = x.Sale.Currency.Code, Name = x.Sale.Customer.Company.Name }).ToList();
            foreach (var entry in subs)
            {
                var s = entry.Sub;
                if (s.ValidFrom > s.ValidTo) continue;
                var running = CaseLines.Running(s, today);
                if (running && s.ValidTo <= today.AddDays(30))
                {
                    r.Ending.Add(s.Id);
                    if (advice) Flag(s.Sale, 1, s.ValidTo.Value.Date, string.Format(App.Translations.SovRenew, s.Name, Day(s.ValidTo)), App.Translations.SovCheck);
                }
                if (!r.ShowMrr) continue;
                if (running) r.Active.Add(s.Id);
                if (s.ValidFrom >= since && s.ValidFrom < today) r.Started.Add(s.Id);
                if (s.ValidTo >= since.AddDays(-1) && s.ValidTo < today.AddDays(-1)) r.Ended.Add(s.Id);
                if (!running && !r.Started.Contains(s.Id) && !r.Ended.Contains(s.Id)) continue;
                var a = Value(s.Id, s.Name, s.ValidFrom, FinanceQuery.MonthlyNet(s), entry.Code, Guid.Empty, entry.Name);
                a.Period = string.Join(" · ", new[] { r.Active.Contains(s.Id) ? App.Translations.SovActive : null,
                    r.Started.Contains(s.Id) ? App.Translations.SovStarted : null, r.Ended.Contains(s.Id) ? App.Translations.SovEnded : null }
                    .Where(x => x != null));
                r.Plans.Add(s.Id, a);
            }
            if (r.ShowMrr)
            {
                r.Mrr = Sum(r.Active.Select(id => r.Plans[id]));
                r.Added = Sum(r.Started.Select(id => r.Plans[id]));
                r.Lost = Sum(r.Ended.Select(id => r.Plans[id]));
            }
        }
        if (advice) AddIdle(db, ctx, today, credited, Flag);
        r.Advice = advice;
        r.Insights = SalesInsights.Build(db, ctx, tenant, r);
        if (advice && r.Margins)
        {

            var low = BusinessAdvisor.LowMargins(db, tenant).Take(10).ToDictionary(l => l.Id.Value);
            var ids = low.Keys.ToList();
            foreach (var sale in Scope.Of(db, ctx, db.SaleSet).Where(s => ids.Contains(s.Id)).ToList())
                Flag(sale, 4, today, string.Format(App.Translations.SovMargin, FinanceMargin.MarginText(low[sale.Id])),
                    App.Translations.SovCosts);
        }
        return r;
    }

    private static void AddIdle(AppDatabase db, IBusinessContext<UserProfile> ctx, DateTime today, HashSet<Guid> credited,
        Action<Sale, int, DateTime, string, string> flag)
    {
        var cutoff = today.AddDays(-30);
        var candidates = SaleList.ByChip(db.SaleSet, db, ctx, SaleList.ChipActive)
            .Where(s => s.ArchivedAt == null && s.DateCreated < cutoff.AddDays(1) && s.DateModified < cutoff.AddDays(1) &&
                (s.Offers.Any(o => o.Status == SalesOfferStatus.SENT || o.Status == SalesOfferStatus.NEW)
                || s.Orders.Any(o => o.Status != SalesOrderStatus.CANCELLED && o.Status != SalesOrderStatus.DECLINED
                    && o.Items.Any(i => i.SalesSubscription == null && (i.Service == null || i.Service.Type != ServiceType.SUBSCRIPTION)
                        && (i.NextBilling == null || i.NextBilling <= today) && (i.ValidFrom == null || i.ValidFrom <= today)))))
            .ToList();
        if (candidates.Count == 0) return;
        var ids = candidates.Select(s => s.Id).ToList();
        var activities = ActivityKinds.Listed(db, ctx, Scope.Of(db, ctx, db.ActivitySet))
            .Where(a => a.Sale != null && ids.Contains(a.Sale.Id) && a.Visibility == ActivityVisibility.BUSINESS)
            .Select(a => new { SaleId = a.Sale.Id, Open = a.Status == ActivityState.NEW, a.DateCreated, a.DateModified, a.ClosedAt })
            .ToList().ToLookup(a => a.SaleId);
        foreach (var s in candidates)
        {
            var tasks = activities[s.Id];
            if (tasks.Any(a => a.Open)) continue;
            if (!s.Offers.Any(o => o.Status == SalesOfferStatus.SENT || o.Status == SalesOfferStatus.NEW)
                && !s.Orders.SelectMany(o => o.Items).Where(CaseLines.Agreed).Any(i =>
                    (i.OutgoingInvoiceItem == null || !credited.Contains(i.OutgoingInvoiceItem.Id))
                    && (i.NextBilling == null || i.NextBilling <= today) && (i.ValidFrom == null || i.ValidFrom <= today))) continue;
            var last = new[] { s.DateCreated, s.DateModified }.Concat(s.Orders.SelectMany(o => new[] { o.DateCreated, o.DateModified }))
                .Concat(s.Offers.SelectMany(o => new[] { o.DateCreated, o.DateModified }))
                .Concat(tasks.SelectMany(a => new[] { a.DateCreated, a.DateModified, a.ClosedAt ?? default })).Max().Date;
            if (last <= cutoff) flag(s, 3, last, string.Format(App.Translations.SovIdle, Day(last)), App.Translations.SovNext);
        }
    }
}
