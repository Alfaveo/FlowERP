namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class CostsAdvisor
{
    public const string Duplicate = "COST_DUPLICATE";
    public const string PriceUp = "SUPPLIER_PRICE_UP";
    public const string NightJob = "costs-advisor";

    public const int DuplicateDays = 90;
    public const int RecentDays = 60;
    public const int RegularInvoices = 3;
    public const decimal MinPriceRiseBase = 500m;
    private const decimal VariableSpreadRatio = 0.25m;

    private static DateTime When(IncomingInvoice invoice) => (invoice.IssueDate ?? invoice.DateCreated).Date;

    private static IncomingInvoice Invoice(AppDatabase db, Tenant tenant, Guid id)
    {
        if (db == null || tenant == null) return null;
        var invoice = db.IncomingInvoiceSet.FirstOrDefault(i => i.Id == id);
        return invoice?.Tenant != null && invoice.Tenant.Id == tenant.Id ? invoice : null;
    }

    private static List<IncomingInvoice> Recent(AppDatabase db, Tenant tenant, int days)
    {
        var from = Clock.Today.AddDays(-days);
        return Scope.OfTenant(db, tenant, db.IncomingInvoiceSet)
            .Where(i => i.Status != IncomingInvoiceStatus.CANCELLED && i.DateCreated >= from).ToList();
    }

    public static AiSuggestions.Step Checked(AppDatabase db, Tenant tenant, Guid record, string after)
    {
        var invoice = Invoice(db, tenant, record) ?? Line(db, tenant, record)?.Invoice ?? throw new BusinessException(App.Translations.MsgProposalRecordGone);
        return new AiSuggestions.Step
        {
            RecordLabel = invoice.Number ?? "",
            Before = Journal.Values(("Checked", "")),
            After = Journal.Values(("Checked", "yes")),
        };
    }

    private static bool Same(IncomingInvoice a, IncomingInvoice b) =>
        a.TotalWithTax > 0m && b.TotalWithTax > 0m && (
            !string.IsNullOrWhiteSpace(a.SupplierNumber) && string.Equals(a.SupplierNumber.Trim(), (b.SupplierNumber ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
            || a.TotalWithTax == b.TotalWithTax && a.IssueDate != null && a.IssueDate == b.IssueDate);

    private static IncomingInvoice TwinOf(IEnumerable<IncomingInvoice> pool, IncomingInvoice invoice)
    {
        var supplier = PurchaseCases.SupplierOf(invoice);
        if (supplier == null || invoice.Status == IncomingInvoiceStatus.CANCELLED) return null;
        return pool.Where(o => o.Id != invoice.Id && o.Status != IncomingInvoiceStatus.CANCELLED && (o.DateCreated < invoice.DateCreated || o.DateCreated == invoice.DateCreated && o.Id.CompareTo(invoice.Id) < 0))
            .Where(o => PurchaseCases.SupplierOf(o)?.Id == supplier.Id && Same(invoice, o))
            .OrderByDescending(o => o.DateCreated).FirstOrDefault();
    }

    private static IncomingInvoice TwinOf(AppDatabase db, Tenant tenant, IncomingInvoice invoice) =>
        invoice == null ? null : TwinOf(Recent(db, tenant, DuplicateDays * 2), invoice);

    public static string DuplicateInputs(AppDatabase db, Tenant tenant, Guid record)
    {
        var invoice = Invoice(db, tenant, record);
        if (invoice == null) return null;
        return Journal.Values(("Invoice", invoice.Id.ToString()), ("Twin", TwinOf(db, tenant, invoice)?.Id.ToString()), ("SupplierNumber", invoice.SupplierNumber ?? ""),
            ("Total", invoice.TotalWithTax), ("IssueDate", invoice.IssueDate?.ToString("yyyy-MM-dd")), ("Status", invoice.Status?.Code));
    }

    public static bool DuplicateApplies(AppDatabase db, Tenant tenant, Guid record) => TwinOf(db, tenant, Invoice(db, tenant, record)) != null;

    private static List<AiSuggestions.Candidate> DuplicateCandidates(AppDatabase db, Tenant tenant, Action<IncomingInvoice, IncomingInvoice, string> report = null)
    {
        var pool = Recent(db, tenant, DuplicateDays * 2);
        var from = Clock.Today.AddDays(-DuplicateDays);
        var list = new List<AiSuggestions.Candidate>();
        foreach (var invoice in pool.Where(i => i.DateCreated >= from))
        {
            var twin = TwinOf(pool, invoice);
            if (twin == null) continue;
            var supplier = PurchaseCases.SupplierOf(invoice);
            var why = string.Format(App.Translations.MsgAiWhyDuplicate, invoice.Number, twin.Number, invoice.TotalWithTax.ToString("#,0.##"), invoice.Currency?.Code ?? "");
            report?.Invoke(invoice, twin, why);
            list.Add(new AiSuggestions.Candidate
            {
                Record = invoice.Id,
                Links = new ActivityEngine.Links { IncomingInvoice = invoice, Company = supplier },
                After = Journal.Values(("Checked", "yes")),
                What = string.Format(App.Translations.MsgAiSuggestsDuplicate, invoice.Number, supplier?.Name ?? ""),
                Why = why,
                Explain = why,
                Origin = Origin.RULE,
                Amount = invoice.TotalWithoutTax,
                Currency = invoice.Currency?.Code,
            });
        }
        return list;
    }

    private static IncomingInvoiceItem Line(AppDatabase db, Tenant tenant, Guid id)
    {
        if (db == null || tenant == null) return null;
        var line = db.IncomingInvoiceItemSet.FirstOrDefault(l => l.Id == id);
        return line?.Invoice?.Tenant != null && line.Invoice.Tenant.Id == tenant.Id ? line : null;
    }

    private static string KeyOf(IncomingInvoiceItem line) =>
        (line.Service != null ? "s:" + line.Service.Id : line.Item != null ? "i:" + line.Item.Id : "n:" + (line.Name ?? "").Trim().ToLowerInvariant())
        + "|" + line.UnitOfMeasure?.Id;

    private static IncomingInvoiceItem Previous(IEnumerable<IncomingInvoice> ofSupplier, IncomingInvoiceItem line)
    {
        var key = KeyOf(line);
        var invoice = line.Invoice;
        return ofSupplier
            .Where(o => o.Id != invoice.Id && (o.Currency?.Id ?? Guid.Empty) == (invoice.Currency?.Id ?? Guid.Empty) && When(o) < When(invoice))
            .OrderByDescending(When).ThenByDescending(o => o.DateCreated)
            .Select(o => o.Items.FirstOrDefault(l => KeyOf(l) == key && l.UnitPrice > 0m)).FirstOrDefault(l => l != null);
    }

    private static bool IsVariableLumpSum(IEnumerable<IncomingInvoice> ofSupplier, IncomingInvoiceItem line)
    {
        if (line.Quantity != 1m) return false;
        var key = KeyOf(line);
        var invoice = line.Invoice;
        var prior = ofSupplier
            .Where(o => o.Id != invoice.Id && (o.Currency?.Id ?? Guid.Empty) == (invoice.Currency?.Id ?? Guid.Empty) && When(o) < When(invoice))
            .SelectMany(o => o.Items)
            .Where(l => KeyOf(l) == key && l.Quantity == 1m && l.UnitPrice > 0m)
            .Select(l => l.UnitPrice)
            .ToList();
        if (prior.Count < 2) return false;
        var min = prior.Min();
        var max = prior.Max();
        return min > 0m && (max - min) / min > VariableSpreadRatio;
    }

    private static bool Rose(AppDatabase db, Tenant tenant, List<IncomingInvoice> ofSupplier, IncomingInvoiceItem line, IncomingInvoiceItem previous)
    {
        if (previous == null || previous.UnitPrice <= 0m) return false;
        if (line.UnitPrice <= previous.UnitPrice * (1m + Advisors.RisePercent(tenant) / 100m)) return false;
        if (IsVariableLumpSum(ofSupplier, line)) return false;
        var impact = (line.UnitPrice - previous.UnitPrice) * line.Quantity;
        var impactBase = FinanceRates.Of(db, tenant).ToBase(impact, line.Invoice.Currency?.Code ?? "", When(line.Invoice));
        return impactBase >= MinPriceRiseBase;
    }

    private static List<IncomingInvoice> OfRegular(List<IncomingInvoice> year, Company supplier)
    {
        var mine = supplier == null ? new List<IncomingInvoice>() : year.Where(i => PurchaseCases.SupplierOf(i)?.Id == supplier.Id).ToList();
        return mine.Count >= RegularInvoices ? mine : new List<IncomingInvoice>();
    }

    private static IncomingInvoiceItem PreviousOf(AppDatabase db, Tenant tenant, IncomingInvoiceItem line)
    {
        if (line == null || line.Invoice.Status == IncomingInvoiceStatus.CANCELLED) return null;
        var mine = OfRegular(Recent(db, tenant, 365), PurchaseCases.SupplierOf(line.Invoice));
        var previous = Previous(mine, line);
        return Rose(db, tenant, mine, line, previous) ? previous : null;
    }

    public static string PriceInputs(AppDatabase db, Tenant tenant, Guid record)
    {
        var line = Line(db, tenant, record);
        if (line == null) return null;
        var previous = PreviousOf(db, tenant, line);
        return Journal.Values(("Line", line.Id.ToString()), ("Price", line.UnitPrice), ("Previous", previous?.Id.ToString()), ("PreviousPrice", previous?.UnitPrice),
            ("Status", line.Invoice.Status?.Code));
    }

    public static bool PriceApplies(AppDatabase db, Tenant tenant, Guid record) => PreviousOf(db, tenant, Line(db, tenant, record)) != null;

    private static List<AiSuggestions.Candidate> PriceCandidates(AppDatabase db, Tenant tenant, Action<IncomingInvoice, IncomingInvoice, string> report = null)
    {
        var year = Recent(db, tenant, 365);
        var from = Clock.Today.AddDays(-RecentDays);
        var list = new List<AiSuggestions.Candidate>();
        foreach (var group in year.GroupBy(i => PurchaseCases.SupplierOf(i)?.Id ?? Guid.Empty).Where(g => g.Key != Guid.Empty && g.Count() >= RegularInvoices))
        {
            var mine = group.ToList();
            var supplier = PurchaseCases.SupplierOf(mine[0]);
            var latestPerKey = mine
                .Where(i => i.DateCreated >= from)
                .SelectMany(i => i.Items)
                .Where(l => l.UnitPrice > 0m)
                .GroupBy(KeyOf)
                .Select(g => g.OrderByDescending(l => When(l.Invoice)).ThenByDescending(l => l.Invoice.DateCreated).First());
            foreach (var line in latestPerKey)
            {
                var previous = Previous(mine, line);
                if (!Rose(db, tenant, mine, line, previous)) continue;
                var percent = Math.Round((line.UnitPrice / previous.UnitPrice - 1m) * 100m);
                var currency = line.Invoice.Currency?.Code ?? "";
                var why = string.Format(App.Translations.MsgAiWhyPriceUp, percent.ToString("0", CultureInfo.InvariantCulture), previous.UnitPrice.ToString("#,0.##"),
                    line.UnitPrice.ToString("#,0.##"), currency, previous.Invoice.Number);
                if (line.DiscountPercent == previous.DiscountPercent) report?.Invoke(line.Invoice, previous.Invoice, why);
                list.Add(new AiSuggestions.Candidate
                {
                    Line = line,
                    Links = new ActivityEngine.Links { IncomingInvoice = line.Invoice, Company = supplier },
                    After = Journal.Values(("Checked", "yes")),
                    What = string.Format(App.Translations.MsgAiSuggestsPriceUp, line.Name, supplier?.Name ?? ""),
                    Why = why,
                    Explain = why,
                    Origin = Origin.RULE,

                    Amount = Math.Round((line.UnitPrice - previous.UnitPrice) * line.Quantity, 2),
                    Currency = currency,
                });
            }
        }
        return list;
    }

    internal static void ReviewInvoices(AppDatabase db, IBusinessContext<UserProfile> ctx, Action<IncomingInvoice, IncomingInvoice, string> report)
    {
        var tenant = TenantContext.Current(db, ctx);
        if (tenant == null || !Access.Can(ctx, db, Permission.CostsView) || !Advisors.IsOn(tenant, Advisors.Costs)) return;
        DuplicateCandidates(db, tenant, report);
        PriceCandidates(db, tenant, report);
    }

    public static string NightPropose(AppDatabase db, Tenant company)
    {
        if (!Advisors.IsOn(company, Advisors.Costs))
            return "[Costs advisor] off";
        var duplicates = AiSuggestions.Sync(db, company, Duplicate, DuplicateCandidates(db, company));
        var prices = AiSuggestions.Sync(db, company, PriceUp, PriceCandidates(db, company));
        return $"[Costs advisor] {duplicates} {prices}";
    }
}
