namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class BusinessAdvisor
{
    public const string DataUnclassified = "DATA_UNCLASSIFIED";
    public const string DataFaktAppStale = "DATA_FAKTAPP_STALE";
    public const string OfferStale = "OFFER_STALE";
    public const string MarginLow = "MARGIN_LOW";
    public const string MrrDrop = "MRR_DROP";
    public const string ConcentrationHigh = "CONCENTRATION_HIGH";

    public const string DataQualityNightJob = "data-quality-advisor";
    public const string SalesNightJob = "sales-advisor";

    public const int UnclassifiedMinLines = 5;
    public const int UnclassifiedDays = 60;
    public const int FaktAppStaleDays = 7;
    public const int OfferStaleDays = 14;
    public const decimal LowMarginPercent = 20m;
    public const decimal LowMarginMinRevenue = 10_000m;
    public const decimal MrrDropPercent = 10m;
    public const decimal ConcentrationPercent = 50m;
    public const decimal ConcentrationMinTotal = 50_000m;

    public static AiSuggestions.Step Checked(AppDatabase db, Tenant tenant, Guid record, string after) => new AiSuggestions.Step
    {
        RecordLabel = LabelOf(db, tenant, record),
        Before = Journal.Values(("Checked", "")),
        After = Journal.Values(("Checked", "yes")),
    };

    private static string LabelOf(AppDatabase db, Tenant tenant, Guid record)
    {
        if (tenant != null && record == tenant.Id) return tenant.Code ?? "";
        var offer = db.SalesOfferSet.FirstOrDefault(o => o.Id == record);
        if (offer != null) return offer.Number ?? "";
        var sale = db.SaleSet.FirstOrDefault(s => s.Id == record);
        if (sale != null) return sale.RunningNumber ?? sale.Name ?? "";
        var company = db.CompanySet.FirstOrDefault(c => c.Id == record);
        if (company != null) return company.Name ?? "";
        return "";
    }

    private static List<IncomingInvoiceItem> UnclassifiedLines(AppDatabase db, Tenant tenant)
    {
        var from = Clock.Today.AddDays(-UnclassifiedDays);
        return Scope.OfTenant(db, tenant, db.IncomingInvoiceSet)
            .Where(i => i.Status != IncomingInvoiceStatus.CANCELLED && i.DateCreated >= from)
            .ToList()
            .SelectMany(i => i.Items)
            .Where(l => l.CostCategory == null)
            .ToList();
    }

    private static decimal LineNet(IncomingInvoiceItem l) => InvoiceAmounts.LineNet(l.Quantity, l.UnitPrice, l.DiscountPercent);

    public static string UnclassifiedInputs(AppDatabase db, Tenant tenant, Guid record)
    {
        if (tenant == null || record != tenant.Id) return null;
        var lines = UnclassifiedLines(db, tenant);
        return Journal.Values(("Tenant", tenant.Code), ("Count", lines.Count), ("Amount", Math.Round(lines.Sum(LineNet))));
    }

    public static bool UnclassifiedApplies(AppDatabase db, Tenant tenant, Guid record) =>
        tenant != null && record == tenant.Id && UnclassifiedLines(db, tenant).Count >= UnclassifiedMinLines;

    private static List<AiSuggestions.Candidate> UnclassifiedCandidates(AppDatabase db, Tenant tenant)
    {
        var lines = UnclassifiedLines(db, tenant);
        if (lines.Count < UnclassifiedMinLines) return new List<AiSuggestions.Candidate>();
        var amount = Math.Round(lines.Sum(LineNet));
        var currency = Fin.BaseCode(db, tenant);
        var why = string.Format(App.Translations.MsgAiWhyDataUnclassified, lines.Count, amount.ToString("#,0"), currency);
        return new List<AiSuggestions.Candidate>
        {
            new AiSuggestions.Candidate
            {
                Record = tenant.Id,
                Links = new ActivityEngine.Links(),
                After = Journal.Values(("Checked", "yes")),
                What = string.Format(App.Translations.MsgAiSuggestsDataUnclassified, lines.Count),
                Why = why,
                Explain = why,
                Origin = Origin.RULE,
                Amount = amount,
                Currency = currency,
            }
        };
    }

    private static bool FaktAppStale(AppDatabase db, Tenant tenant)
    {
        if (tenant == null) return false;
        var enabled = Scope.OwnedBy(tenant, db.TenantIntegrationSet, x => x.Tenant)
            .Any(x => x.Enabled && x.Partner == IntegrationPartner.FAKTAPP);
        if (!enabled) return false;
        var hasOpen = Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet)
            .Any(i => i.Status == OutgoingInvoiceStatus.ISSUED || i.Status == OutgoingInvoiceStatus.PARTIALLY_PAID);
        if (!hasOpen) return false;
        var since = Clock.Today.AddDays(-FaktAppStaleDays);
        var synced = Scope.Stamped(tenant, db.JournalEntrySet)
            .Any(e => e.At >= since && (e.Action == Journal.InvoiceFaktAppPayment || e.Action == Journal.CostInvoiceFaktApp || e.Action == Journal.InvoiceFaktApp));
        return !synced;
    }

    public static string FaktAppStaleInputs(AppDatabase db, Tenant tenant, Guid record) =>
        tenant == null || record != tenant.Id ? null : Journal.Values(("Tenant", tenant.Code), ("Week", Clock.Today.Year + "-W" + ISOWeek(Clock.Today)));

    public static bool FaktAppStaleApplies(AppDatabase db, Tenant tenant, Guid record) =>
        tenant != null && record == tenant.Id && FaktAppStale(db, tenant);

    private static List<AiSuggestions.Candidate> FaktAppStaleCandidates(AppDatabase db, Tenant tenant)
    {
        if (!FaktAppStale(db, tenant)) return new List<AiSuggestions.Candidate>();
        var why = string.Format(App.Translations.MsgAiWhyFaktAppStale, FaktAppStaleDays);
        return new List<AiSuggestions.Candidate>
        {
            new AiSuggestions.Candidate
            {
                Record = tenant.Id,
                Links = new ActivityEngine.Links(),
                After = Journal.Values(("Checked", "yes")),
                What = App.Translations.MsgAiSuggestsFaktAppStale,
                Why = why,
                Explain = why,
                Origin = Origin.RULE,
                Amount = 0m,
                Currency = Fin.BaseCode(db, tenant),
            }
        };
    }

    private static SalesOffer OfferOf(AppDatabase db, Tenant tenant, Guid id)
    {
        var offer = db.SalesOfferSet.FirstOrDefault(o => o.Id == id);
        return offer?.Tenant != null && offer.Tenant.Id == tenant?.Id ? offer : null;
    }

    internal static bool IsStaleOffer(SalesOffer offer)
    {
        if (offer == null || offer.Status != SalesOfferStatus.SENT) return false;
        var touched = (offer.DateModified != default ? offer.DateModified : offer.DateCreated).Date;
        return (Clock.Today - touched).Days >= OfferStaleDays;
    }

    public static string OfferStaleInputs(AppDatabase db, Tenant tenant, Guid record)
    {
        var offer = OfferOf(db, tenant, record);
        if (offer == null) return null;
        return Journal.Values(("Offer", offer.Id.ToString()), ("Status", offer.Status?.Code), ("Modified", offer.DateModified.ToString("yyyy-MM-dd")));
    }

    public static bool OfferStaleApplies(AppDatabase db, Tenant tenant, Guid record) => IsStaleOffer(OfferOf(db, tenant, record));

    private static List<AiSuggestions.Candidate> OfferStaleCandidates(AppDatabase db, Tenant tenant)
    {
        var limit = Clock.Today.AddDays(-OfferStaleDays);
        var offers = Scope.OfTenant(db, tenant, db.SalesOfferSet)
            .Where(o => o.Status == SalesOfferStatus.SENT)
            .ToList()
            .Where(IsStaleOffer)
            .ToList();
        var list = new List<AiSuggestions.Candidate>();
        foreach (var offer in offers)
        {
            var days = (Clock.Today - (offer.DateModified != default ? offer.DateModified : offer.DateCreated).Date).Days;
            var amount = offer.Items.Sum(i => InvoiceAmounts.LineNet(i.Quantity, i.UnitPrice, i.DiscountPercent));
            var currency = offer.Currency?.Code ?? offer.Sale?.Currency?.Code ?? Fin.BaseCode(db, tenant);
            var customer = offer.Sale?.Customer?.Company?.Name ?? "";
            var why = string.Format(App.Translations.MsgAiWhyOfferStale, offer.Number, days, amount.ToString("#,0.##"), currency);
            list.Add(new AiSuggestions.Candidate
            {
                Record = offer.Id,
                Links = ActivityEngine.Links.Of(offer),
                After = Journal.Values(("Checked", "yes")),
                What = string.Format(App.Translations.MsgAiSuggestsOfferStale, offer.Number, customer),
                Why = why,
                Explain = why,
                Origin = Origin.RULE,
                Amount = amount,
                Currency = currency,
            });
        }
        return list;
    }

    private static Sale SaleOf(AppDatabase db, Tenant tenant, Guid id)
    {
        var sale = db.SaleSet.FirstOrDefault(s => s.Id == id);
        return sale?.Tenant != null && sale.Tenant.Id == tenant?.Id ? sale : null;
    }

    internal static IEnumerable<MarginLine> LowMargins(AppDatabase db, Tenant tenant)
    {
        if (!Fin.On(tenant)) return Enumerable.Empty<MarginLine>();
        var report = FinanceMargin.Of(db, tenant, MarginBy.Case, Fin.ThisMonth.AddMonths(-5), Fin.ThisMonth);
        return report.Lines.Where(l => l.Id.HasValue && l.Revenue >= LowMarginMinRevenue && l.Direct > 0m
            && (l.Percent ?? 100m) < LowMarginPercent).OrderBy(l => l.Margin);
    }

    private static MarginLine LowMarginOf(AppDatabase db, Tenant tenant, Guid saleId) =>
        LowMargins(db, tenant).FirstOrDefault(l => l.Id == saleId);

    public static string MarginLowInputs(AppDatabase db, Tenant tenant, Guid record)
    {
        var line = LowMarginOf(db, tenant, record);
        return line == null ? null : Journal.Values(("Sale", record.ToString()), ("Revenue", Math.Round(line.Revenue)), ("Direct", Math.Round(line.Direct)));
    }

    public static bool MarginLowApplies(AppDatabase db, Tenant tenant, Guid record) => LowMarginOf(db, tenant, record) != null;

    private static List<AiSuggestions.Candidate> MarginLowCandidates(AppDatabase db, Tenant tenant)
    {
        if (!Fin.On(tenant)) return new List<AiSuggestions.Candidate>();
        var currency = Fin.BaseCode(db, tenant);
        var list = new List<AiSuggestions.Candidate>();
        foreach (var line in LowMargins(db, tenant).Take(10))
        {
            var sale = SaleOf(db, tenant, line.Id.Value);
            if (sale == null) continue;
            var why = string.Format(App.Translations.MsgAiWhyMarginLow, line.Label, (line.Percent ?? 0m).ToString("0.#", CultureInfo.InvariantCulture),
                Fin.N0(line.Revenue), Fin.N0(line.Direct), currency);
            list.Add(new AiSuggestions.Candidate
            {
                Record = sale.Id,
                Links = ActivityEngine.Links.Of(sale),
                After = Journal.Values(("Checked", "yes")),
                What = string.Format(App.Translations.MsgAiSuggestsMarginLow, line.Label, (line.Percent ?? 0m).ToString("0.#", CultureInfo.InvariantCulture)),
                Why = why,
                Explain = why,
                Origin = Origin.RULE,
                Amount = Math.Round(Math.Max(0m, line.Revenue * (LowMarginPercent / 100m) - line.Margin)),
                Currency = currency,
            });
        }
        return list;
    }

    private static (decimal CurrentMrr, decimal LostMrr, int EndedCount) MrrState(AppDatabase db, Tenant tenant)
    {
        if (!Fin.On(tenant)) return (0m, 0m, 0);
        var current = FinanceQuery.Mrr(db, tenant);
        var since = Clock.Today.AddDays(-30);
        var today = Clock.Today;
        var rates = FinanceRates.Of(db, tenant);
        var ended = Scope.OfTenant(db, tenant, db.SalesSubscriptionSet).ToList()
            .Where(s => s.ValidTo.HasValue && s.ValidTo.Value.Date >= since && s.ValidTo.Value.Date < today)
            .ToList();
        decimal lost = 0m;
        foreach (var s in ended)
        {
            var f = Fin.FrequencyOf(s);
            var per = Fin.PerMonth(f);
            var perMonth = per != 1m ? per : 1m / FinanceLedger.StepMonths(f);
            var net = InvoiceAmounts.LineNet(s.Quantity, s.UnitPrice, s.DiscountPercent);
            var code = s.Sale?.Currency?.Code ?? Fin.BaseCode(db, tenant);
            lost += rates.ToBase(net * perMonth, code, today);
        }
        return (Math.Round(current), Math.Round(lost), ended.Count);
    }

    public static string MrrDropInputs(AppDatabase db, Tenant tenant, Guid record)
    {
        if (tenant == null || record != tenant.Id) return null;
        var s = MrrState(db, tenant);
        return Journal.Values(("Tenant", tenant.Code), ("Month", Clock.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture)), ("Ended", s.EndedCount), ("LostMrr", s.LostMrr));
    }

    public static bool MrrDropApplies(AppDatabase db, Tenant tenant, Guid record)
    {
        if (tenant == null || record != tenant.Id) return false;
        var s = MrrState(db, tenant);
        var baseline = s.CurrentMrr + s.LostMrr;
        return baseline > 0m && s.LostMrr > 0m && (s.LostMrr / baseline * 100m) >= MrrDropPercent;
    }

    private static List<AiSuggestions.Candidate> MrrDropCandidates(AppDatabase db, Tenant tenant)
    {
        var s = MrrState(db, tenant);
        var baseline = s.CurrentMrr + s.LostMrr;
        if (baseline <= 0m || s.LostMrr <= 0m) return new List<AiSuggestions.Candidate>();
        var pct = Math.Round(s.LostMrr / baseline * 100m, 1);
        if (pct < MrrDropPercent) return new List<AiSuggestions.Candidate>();
        var currency = Fin.BaseCode(db, tenant);
        var why = string.Format(App.Translations.MsgAiWhyMrrDrop, s.EndedCount, Fin.N0(s.LostMrr), currency, pct.ToString("0.#", CultureInfo.InvariantCulture), Fin.N0(s.CurrentMrr));
        return new List<AiSuggestions.Candidate>
        {
            new AiSuggestions.Candidate
            {
                Record = tenant.Id,
                Links = new ActivityEngine.Links(),
                After = Journal.Values(("Checked", "yes")),
                What = string.Format(App.Translations.MsgAiSuggestsMrrDrop, pct.ToString("0.#", CultureInfo.InvariantCulture)),
                Why = why,
                Explain = why,
                Origin = Origin.RULE,
                Amount = s.LostMrr * 12m,
                Currency = currency,
            }
        };
    }

    private static (Company Top, decimal TopAmount, decimal Total, decimal Share, int Customers) Concentration(AppDatabase db, Tenant tenant)
    {
        if (!Fin.On(tenant)) return (null, 0m, 0m, 0m, 0);
        var open = FinanceQuery.Receivables(db, tenant, null);
        var byCustomer = open
            .Select(r => (Company: r.Invoice?.SaleInvoiceBridges.Select(b => b.Sale?.Customer?.Company).FirstOrDefault(c => c != null), Amount: r.InBase))
            .Where(x => x.Company != null && x.Amount > 0m)
            .GroupBy(x => x.Company.Id)
            .Select(g => (Company: g.First().Company, Amount: g.Sum(x => x.Amount)))
            .OrderByDescending(x => x.Amount)
            .ToList();
        var total = byCustomer.Sum(x => x.Amount);
        if (byCustomer.Count < 2 || total < ConcentrationMinTotal) return (null, 0m, total, 0m, byCustomer.Count);
        var top = byCustomer[0];
        var share = Math.Round(top.Amount / total * 100m, 1);
        return (top.Company, Math.Round(top.Amount), Math.Round(total), share, byCustomer.Count);
    }

    public static string ConcentrationInputs(AppDatabase db, Tenant tenant, Guid record)
    {
        var c = Concentration(db, tenant);
        if (c.Top == null || c.Top.Id != record) return null;
        return Journal.Values(("Customer", c.Top.Id.ToString()), ("Share", c.Share), ("Month", Clock.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture)));
    }

    public static bool ConcentrationApplies(AppDatabase db, Tenant tenant, Guid record)
    {
        var c = Concentration(db, tenant);
        return c.Top != null && c.Top.Id == record && c.Share > ConcentrationPercent;
    }

    private static List<AiSuggestions.Candidate> ConcentrationCandidates(AppDatabase db, Tenant tenant)
    {
        var c = Concentration(db, tenant);
        if (c.Top == null || c.Share <= ConcentrationPercent) return new List<AiSuggestions.Candidate>();
        var currency = Fin.BaseCode(db, tenant);
        var why = string.Format(App.Translations.MsgAiWhyConcentration, c.Top.Name, c.Share.ToString("0.#", CultureInfo.InvariantCulture),
            Fin.N0(c.TopAmount), Fin.N0(c.Total), currency);
        return new List<AiSuggestions.Candidate>
        {
            new AiSuggestions.Candidate
            {
                Record = c.Top.Id,
                Links = new ActivityEngine.Links { Company = c.Top },
                After = Journal.Values(("Checked", "yes")),
                What = string.Format(App.Translations.MsgAiSuggestsConcentration, c.Top.Name, c.Share.ToString("0.#", CultureInfo.InvariantCulture)),
                Why = why,
                Explain = why,
                Origin = Origin.RULE,
                Amount = c.TopAmount,
                Currency = currency,
            }
        };
    }

    private static int ISOWeek(DateTime d) =>
        CultureInfo.InvariantCulture.Calendar.GetWeekOfYear(d, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);

    public static string NightDataQuality(AppDatabase db, Tenant company)
    {
        if (!Advisors.IsOn(company, Advisors.DataQuality))
            return "[Data quality advisor] off";
        var unclassified = AiSuggestions.Sync(db, company, DataUnclassified, UnclassifiedCandidates(db, company));
        var faktApp = AiSuggestions.Sync(db, company, DataFaktAppStale, FaktAppStaleCandidates(db, company));
        return $"[Data quality advisor] {unclassified} {faktApp}";
    }

    public static string NightSales(AppDatabase db, Tenant company)
    {
        if (!Advisors.IsOn(company, Advisors.Sales))
            return "[Sales advisor] off";
        var offers = AiSuggestions.Sync(db, company, OfferStale, OfferStaleCandidates(db, company));
        var margins = AiSuggestions.Sync(db, company, MarginLow, MarginLowCandidates(db, company));
        var mrr = AiSuggestions.Sync(db, company, MrrDrop, MrrDropCandidates(db, company));
        var concentration = AiSuggestions.Sync(db, company, ConcentrationHigh, ConcentrationCandidates(db, company));
        return $"[Sales advisor] {offers} {margins} {mrr} {concentration}";
    }
}
