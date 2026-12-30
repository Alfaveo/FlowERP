namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

public sealed class CustomerSummary
{
    public bool Cs { get; init; }

    public string Currency { get; init; } = "";
    public int Subscriptions { get; init; }

    public string SubscriptionsText { get; init; } = "";
    public DateTime? NextInvoice { get; init; }
    public int OpenCases { get; init; }
    public int AllCases { get; init; }

    public List<(string Code, decimal Amount)> Uninvoiced { get; init; } = new List<(string Code, decimal Amount)>();

    public List<(string Code, decimal Amount)> Unpaid { get; init; } = new List<(string Code, decimal Amount)>();
    public int OverdueCount { get; init; }
    public List<(string Code, decimal Amount)> Overdue { get; init; } = new List<(string Code, decimal Amount)>();
    public string Prices { get; init; } = "";

    public string Invoicing { get; init; }
    public string Process { get; init; } = "";

    public string T(string cs, string en) => Cs ? cs : en;

    public string Money(decimal value) => Currencies.Format(value, Currency);

    public bool HasUninvoiced => Uninvoiced.Any(x => x.Amount != 0m);

    public bool HasUnpaid => Unpaid.Any(x => x.Amount != 0m);
    public string UninvoicedText => Currencies.Format(Uninvoiced.Where(x => x.Amount != 0m));
    public string UnpaidText => Currencies.Format(Unpaid.Where(x => x.Amount != 0m));

    public string SubscriptionsLabel => $"Subscriptions ({Subscriptions})";
    public string NextInvoiceText => CustomerUi.Day(NextInvoice);
    public string OpenCasesText => $"{OpenCases} / {AllCases}";

    public string OverdueText => OverdueCount == 0 ? ""
        : $"{"overdue"} " + (Unpaid.Count == 1 && Overdue.Count == 1 && Overdue[0].Code == Unpaid[0].Code
            ? Currencies.Format(Overdue[0].Amount) : Currencies.Format(Overdue));
}

public static class CustomerUi
{

    internal static string Day(DateTime? d) => d.HasValue && d.Value.Year > 1 ? d.Value.ToString("d. M. yyyy", CultureInfo.InvariantCulture) : "";

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<Guid, CustomerSummary>> Summaries =
        new ConditionalWeakTable<AppDatabase, Dictionary<Guid, CustomerSummary>>();

    public static CustomerSummary Summary(AppDatabase db, Customer customer)
    {
        if (customer == null)
            return new CustomerSummary();
        var cache = Summaries.GetOrCreateValue(db);
        if (!cache.TryGetValue(customer.Id, out var summary))
            cache[customer.Id] = summary = Compute(db, customer);
        return summary;
    }

    private static CustomerSummary Compute(AppDatabase db, Customer customer)
    {
        var company = customer.Company;
        var cs = ProcessUi.Czech(db, company);
        var cur = customer.Currency?.Code ?? "";
        var sales = db.SaleSet.Where(s => s.Customer == customer).ToList();
        var open = sales.Where(s => s.Status != SaleStatus.DONE && s.Status != SaleStatus.CANCELED).ToList();
        var subs = sales.SelectMany(s => ProcessQuery.Safe(s.Subscriptions)).Where(s => CaseLines.Active(s)).ToList();
        var invoices = sales.SelectMany(s => ProcessQuery.Safe(s.SaleInvoiceBridges)).Select(b => b.OutgoingInvoice)
            .Where(i => i != null && i.Status != OutgoingInvoiceStatus.CANCELLED).Distinct().ToList();

        var unpaid = invoices.Where(InvoiceAmounts.IsOpen).Select(i => InvoiceAmounts.Of(db, i)).Where(a => a.Remaining > 0m).ToList();
        var overdue = unpaid.Where(a => a.Overdue).ToList();

        string CaseCurrency(Sale s) => s?.Currency?.Code ?? cur;

        var uninvoiced = open.Select(s => (Code: CaseCurrency(s), Net: CaseLines.UninvoicedAmount(db, s)));

        var perPeriod = subs.GroupBy(s => (Code: CaseCurrency(s.Sale), Frequency: ServiceManagementService.FrequencyOf(s)?.Code ?? ""))
            .OrderBy(g => g.Key.Code == cur ? 0 : 1).ThenBy(g => g.Key.Code, StringComparer.Ordinal)
            .Select(g => $"{Currencies.Format(g.Sum(CaseLines.PeriodNet))} {g.Key.Code} {CaseLines.Frequency(ServiceManagementService.FrequencyOf(g.First()), cs).ToLowerInvariant()}");
        var next = subs.Where(s => s.NextBilling.HasValue && (!s.ValidTo.HasValue || s.NextBilling <= s.ValidTo)).OrderBy(s => s.NextBilling).FirstOrDefault();

        var settings = company != null ? InvoicingSettingsQuery.GetApplicableInvoicingSettings(db, company) : null;
        var own = settings?.Company != null && company != null && settings.Company.Id == company.Id;
        var process = company?.Process;

        return new CustomerSummary
        {
            Cs = cs,
            Currency = cur,
            Subscriptions = subs.Count,
            SubscriptionsText = string.Join(", ", perPeriod),
            NextInvoice = next?.NextBilling,
            OpenCases = open.Count,
            AllCases = sales.Count,
            Uninvoiced = Currencies.SumPerCurrency(uninvoiced, x => x.Code, x => x.Net, cur),
            Unpaid = Currencies.SumPerCurrency(unpaid, a => a.Currency, a => a.Remaining, cur),
            OverdueCount = overdue.Count,
            Overdue = Currencies.SumPerCurrency(overdue, a => a.Currency, a => a.Remaining, cur),
            Prices = PricesText(db, customer, cs),
            Invoicing = settings == null ? null
                : (CompanyFacts.HasMonthlyServices(db, company)
                    ? "per order, the services invoiced monthly on one invoice a month"
                    : "per order")
                  + $", {"due in"} {settings.StandardLeadTimesDays} {"days"}"
                  + (own ? " · own settings" : " · default"),
            Process = process != null ? process.Name ?? "" : "the default by what the case is",
        };
    }

    private static bool PriceListShared(CustomerServicePriceList list) => list.IsDefault || ProcessQuery.Safe(list.Customers).Count() > 1;

    private static bool OwnList(CustomerServicePriceList list, Customer customer) =>
        list != null && !PriceListShared(list) && list.Type != PriceListType.GLOBAL_PERCENTAGE
        && ProcessQuery.Safe(list.Customers).All(c => c.Id == customer.Id)
        && TenantContext.Same(list.Tenant, customer.Company?.Tenant);

    private static CustomerServicePriceListItem RowOf(CustomerServicePriceList list, Service service) =>
        list == null ? null : ProcessQuery.Safe(list.Items).FirstOrDefault(i => i.Service != null && i.Service.Id == service.Id);

    private static string PricesText(AppDatabase db, Customer customer, bool cs)
    {
        var customerId = customer.Id;
        var assigned = db.CustomerPriceListLinkSet
            .Where(l => l.Customer.Id == customerId)
            .Select(l => l.PriceList)
            .ToList()
            .Where(pl => pl != null && !pl.Archived)
            .OrderBy(pl => pl.Priority)
            .ThenBy(pl => pl.Name)
            .Select(pl => pl.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct()
            .ToList();
        var today = Clock.Today.Date;
        var indivCount = db.CustomerIndividualPriceSet
            .Where(p => p.Customer.Id == customerId)
            .ToList()
            .Count(p => (!p.ValidFrom.HasValue || p.ValidFrom.Value.Date <= today)
                && (!p.ValidTo.HasValue || p.ValidTo.Value.Date >= today));
        if (assigned.Count > 0 || indivCount > 0)
        {
            var baseText = string.Join(", ", assigned);
            if (indivCount == 0)
                return baseText;
            var indivText = ($"{indivCount} individual {(indivCount == 1 ? "price" : "prices")}");
            return string.IsNullOrEmpty(baseText) ? indivText : $"{baseText} + {indivText}";
        }
        var standard = PricingQuery.DefaultServicePriceList(db, customer);
        var list = customer.ServicePriceList;
        var standardName = standard != null ? standard.Name : (("no standard list in this currency"));
        if (list == null || (standard != null && list.Id == standard.Id))
            return standardName;
        if (!OwnList(list, customer))
            return list.Name + ((" (shared)"));
        var count = ProcessQuery.Safe(list.Items).Count(i => i.Service != null);
        return standardName + (($" + {count} own price(s)"))
            + $" ({list.Name})";
    }

    public static string SetServicePrice(AppDatabase db, Customer customer, Service service, decimal price, decimal discountPercent)
    {
        if (customer == null) throw new BusinessException("No customer.");
        if (service == null) throw new BusinessException("Choose the service.");
        if (price < 0m) throw new BusinessException("The price must not be negative.");
        if (discountPercent < 0m || discountPercent > 100m) throw new BusinessException("The discount is 0-100 %.");
        var standard = PricingQuery.DefaultServicePriceList(db, customer);
        var standardRow = RowOf(standard, service);
        var list = customer.ServicePriceList;
        var own = OwnList(list, customer) ? list : null;

        decimal agreed;
        if (price > 0m)
            agreed = price;
        else if (discountPercent > 0m)
        {
            if (standardRow == null)
                throw new BusinessException($"'{service.Name}' has no standard price to take the discount off - enter the price.");
            agreed = Math.Round(standardRow.Price * (100m - discountPercent) / 100m, 2);
        }
        else
            agreed = -1m;

        if (agreed < 0m || (standardRow != null && agreed == standardRow.Price))
        {
            var row = RowOf(own, service);
            if (row == null)
                return standardRow != null
                    ? $"{service.Name}: the standard price {standardRow.Price:0.##} of '{standard.Name}' - nothing to change."
                    : $"{service.Name}: no price for this customer and none in the standard list - enter the price.";
            var left = ProcessQuery.Safe(own.Items).Count(i => i.Id != row.Id);
            var removeList = left == 0 && string.IsNullOrEmpty(own.CrmId);
            db.CustomerServicePriceListItemSet.Delete(row);
            SyncIndividualPrice(db, customer, own, service, null, removeList);
            var back = standardRow != null ? $"the standard price {standardRow.Price:0.##}" : "no price";
            if (removeList)
            {

                customer.ServicePriceList = null;
                db.CustomerServicePriceListSet.Delete(own);
                return $"{service.Name}: {back} again - the customer has no own prices, it is on '{standard?.Name ?? "the standard list"}'.";
            }
            own.DateModified = DateTime.Now;
            return $"{service.Name}: {back} again ('{own.Name}' keeps {left} own price(s)).";
        }

        var note = "";
        if (own == null)
        {
            var company = customer.Company;
            own = db.CustomerServicePriceListSet.Add(new CustomerServicePriceList
            {
                Name = $"{company?.Name} ({customer.Currency?.Code ?? standard?.Currency?.Code})".Trim(),
                Type = PriceListType.ITEM_FIXED,
                Status = PriceListStatus.ACTIVE,
                IsDefault = false,
                DiscountPercent = 0m,
                CrmId = string.Empty,
                Tenant = company?.Tenant,
                Currency = customer.Currency ?? standard?.Currency,
                ValidFrom = DateTime.Today,

                OriginPriceList = list ?? standard,
            });
            customer.ServicePriceList = own;
            note = $" The customer has an own price list now (only its exceptions, the rest from '{(list ?? standard)?.Name ?? "the standard list"}').";
        }
        var item = RowOf(own, service);
        if (item == null)
        {
            item = db.CustomerServicePriceListItemSet.Add(new CustomerServicePriceListItem { PriceList = own, Service = service, Name = service.Name ?? "" });
            own.Items.Add(item);
        }
        item.Price = agreed;
        item.DiscountPercent = 0m;
        item.DiscountAmount = 0m;
        own.DateModified = DateTime.Now;
        SyncIndividualPrice(db, customer, own, service, agreed, removeList: false);
        if (!string.IsNullOrEmpty(own.CrmId))
            note += " The list comes from the CRM - its next export of a deal may overwrite this price.";
        var versus = standardRow == null ? " (not in the standard list)"
            : standardRow.Price == 0m ? "" : $" (standard {standardRow.Price:0.##}, {(agreed - standardRow.Price) / standardRow.Price * 100m:+0.#;-0.#} %)";
        return $"{service.Name}: {agreed:0.##}{versus} in '{own.Name}'." + note;
    }

    private static void SyncIndividualPrice(AppDatabase db, Customer customer, CustomerServicePriceList own, Service service, decimal? agreed, bool removeList)
    {
        if (customer == null || service == null)
            return;
        var svcId = service.Id;
        var custId = customer.Id;
        var tenant = own?.Tenant ?? customer.Company?.Tenant;
        var cur = own?.Currency ?? customer.Currency ?? Currencies.DefaultOf(db, tenant);
        if (cur == null)
            return;
        var curId = cur.Id;
        var today = Clock.Today.Date;
        var existing = db.CustomerIndividualPriceSet
            .Where(p => p.Customer.Id == custId && p.Service != null && p.Service.Id == svcId && p.Currency.Id == curId)
            .ToList();
        if (!agreed.HasValue)
        {
            foreach (var row in existing)
                db.CustomerIndividualPriceSet.Delete(row);
            if (own != null && own.Id != Guid.Empty)
            {
                var ownId = own.Id;
                var migrated = db.PriceListSet.FirstOrDefault(p => p.Id == ownId);
                if (migrated != null)
                {
                    foreach (var line in db.PriceListItemSet.Where(i => i.PriceList.Id == ownId && i.Service != null && i.Service.Id == svcId).ToList())
                        db.PriceListItemSet.Delete(line);
                    if (removeList)
                    {
                        foreach (var lnk in db.CustomerPriceListLinkSet.Where(l => l.PriceList.Id == ownId).ToList())
                            db.CustomerPriceListLinkSet.Delete(lnk);
                        db.PriceListSet.Delete(migrated);
                    }
                }
            }
            return;
        }

        var target = existing.FirstOrDefault(p => p.Price.HasValue && !p.ValidTo.HasValue && (!p.ValidFrom.HasValue || p.ValidFrom.Value.Date <= today));
        if (target == null)
        {
            target = db.CustomerIndividualPriceSet.Add(new CustomerIndividualPrice
            {
                Customer = customer,
                Service = service,
                Currency = cur,
                Price = agreed.Value,
                DiscountPercent = null,
                Note = "",
                Tenant = tenant,
                TenantCode = tenant?.Code ?? "",
            });
            customer.IndividualPrices.Add(target);
        }
        else
        {
            target.Price = agreed.Value;
            target.DiscountPercent = null;
        }
    }
}
