namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;

public static partial class Fin
{

    public static readonly DateTime NoDate = new DateTime(2000, 1, 1);

    public static bool Real(DateTime? d) => d.HasValue && d.Value > NoDate;
    public static DateTime? RealOrNull(DateTime? d) => Real(d) ? d.Value.Date : (DateTime?)null;

    public static DateTime MonthOf(DateTime d) => new DateTime(d.Year, d.Month, 1);
    public static DateTime ThisMonth => MonthOf(Clock.Today);
    public static DateTime DayIn(DateTime month, int day) => new DateTime(month.Year, month.Month, Math.Max(1, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month))));
    public static int MonthsBetween(DateTime from, DateTime to) => (to.Year - from.Year) * 12 + to.Month - from.Month;
    public static IEnumerable<DateTime> Months(DateTime from, DateTime to)
    {
        for (var m = MonthOf(from); m <= MonthOf(to); m = m.AddMonths(1))
            yield return m;
    }

    public static DateTime EndOf(DateTime month) => month.AddMonths(1).AddDays(-1);

    public static readonly DateTime Start = new DateTime(2026, 1, 1);

    public static (DateTime From, DateTime To, List<DateTime> Months) ReportMonths(DateTime from, DateTime to)
    {
        from = MonthOf(from < Start ? Start : from);
        to = MonthOf(to);
        return (from, to, to < from ? new List<DateTime>() : Months(from, to).ToList());
    }

    public static decimal R2(decimal v) => Rounding.R2(v);

    public static decimal Net(decimal quantity, decimal unitPrice, decimal discountPercent) => InvoiceAmounts.LineNet(quantity, unitPrice, discountPercent);

    public static void Add<TKey>(Dictionary<TKey, decimal> d, TKey key, decimal v) => d[key] = (d.TryGetValue(key, out var x) ? x : 0m) + v;
    public static decimal Get<TKey>(Dictionary<TKey, decimal> d, TKey key) => d.TryGetValue(key, out var v) ? v : 0m;

    public static string H(string s) => WebUtility.HtmlEncode(s ?? "");
    public static string Digits(string s) => new string((s ?? "").Where(char.IsDigit).ToArray());
    public static string Alnum(string s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    public static string Relative(string url) => AppUrls.Path(url);

    public static BillingFrequency FrequencyOf(SalesSubscription s) =>
        s.BillingFrequency != null && s.BillingFrequency.Code != BillingFrequency.UNKNOWN.Code ? s.BillingFrequency : s.Service?.BillingFrequency;

    public static decimal PerMonth(BillingFrequency f) => f?.Code switch
    {
        nameof(BillingFrequency.DAILY) => 30m,
        nameof(BillingFrequency.WEEKLY) => 52m / 12m,
        nameof(BillingFrequency.BIWEEKLY) => 26m / 12m,
        _ => 1m,
    };

    public static Company CustomerOf(SalesSubscription s) => s.Customer?.Company ?? s.Sale?.Customer?.Company;

    public static HashSet<Guid> EndedContractors(AppDatabase db, Tenant tenant, DateTime before) =>
        new HashSet<Guid>(Scope.OfTenant(db, tenant, db.PersonSet).Where(p => p.Type == PersonType.CONTRACTOR && p.Company != null).Select(p => new { Id = p.Company.Id, p.EndDate }).ToList()
            .GroupBy(p => p.Id).Where(g => g.All(p => p.EndDate != null && p.EndDate < before)).Select(g => g.Key));

    public static List<Tenant> Tenants(AppDatabase db) =>
        db.TenantSet.Where(t => t.Active).OrderBy(t => t.Code).ToList();

    public static Tenant Current(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        TenantContext.Current(db, ctx);

    public static bool On(Tenant tenant) => TenantModules.Has(tenant, TenantModules.Finance);

    public static Currency BaseCurrency(AppDatabase db, Tenant tenant) =>
        tenant?.DefaultCurrency ?? db.CurrencySet.FirstOrDefault(c => c.IsDefault) ?? db.CurrencySet.FirstOrDefault(c => c.Code == "CZK");

    public static string BaseCode(AppDatabase db, Tenant tenant) => (BaseCurrency(db, tenant)?.Code ?? "CZK").Trim().ToUpperInvariant();

    public static Settings SettingsOf(AppDatabase db, Tenant tenant) => TenantSettings.Of(db, tenant);

    public static decimal ContributionPercent(Settings s) => s != null && s.FinanceContributionPercent > 0m ? s.FinanceContributionPercent : 33.8m;

    public static bool OrdersCutoffDayValid(long day) => day >= 1 && day <= 31;

    public static int SalaryPayDay(Settings s) => s != null && s.FinanceSalaryPayDay > 0 ? (int)Math.Min(28, s.FinanceSalaryPayDay) : 15;
    public static int WarningWeeks(Settings s) => s != null && s.FinanceWarningWeeks > 0 ? (int)Math.Min(52, s.FinanceWarningWeeks) : 8;
    public static decimal MinimumCash(Settings s) => s?.FinanceMinimumCash ?? 0m;

    public static bool PaysVat(AppDatabase db, Tenant tenant)
    {
        try { return InvoicingSettingsQuery.GetDefaultSettings(db, tenant)?.PayVat ?? true; }
        catch (Exception) { return true; }
    }

    public static int DueDays(AppDatabase db, Tenant tenant)
    {
        try
        {
            var days = InvoicingSettingsQuery.GetDefaultSettings(db, tenant)?.StandardLeadTimesDays ?? 0;
            return days > 0 ? (int)days : 14;
        }
        catch (Exception) { return 14; }
    }

    public const string LabourCode = "LABOUR";

    public static CostCategory LabourCategory(AppDatabase db, Tenant tenant)
    {
        var pending = PendingLabour.GetOrCreateValue(db);
        var key = tenant?.Id ?? Guid.Empty;
        if (pending.TryGetValue(key, out var created))
            return created;
        var category = Scope.OfTenant(db, tenant, db.CostCategorySet).FirstOrDefault(c => c.Code == LabourCode);
        if (category != null)
            return category;
        using (tenant != null ? TenantContext.ForStamp(tenant) : null)
        {
            category = db.CostCategorySet.Add(new CostCategory
            {
                Tenant = tenant,
                TenantCode = tenant?.Code ?? string.Empty,
                Code = LabourCode,
                Name = "Own work",
                Description = "Work of the employees on the business cases (hours from Makej x the cost rate). An allocation of the salaries: in the margins of the cases and customers, not in the company's profit and loss (the salaries are there).",
            });
        }

        pending[key] = category;
        return category;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Dictionary<Guid, CostCategory>> PendingLabour =
        new System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Dictionary<Guid, CostCategory>>();

    public static bool IsLabour(CostCategory c) => c != null && c.Code == LabourCode;

}

public static class FinanceRates
{
    private static readonly HttpClient Http = new HttpClient(Outbound.Guard("the CNB rates")) { Timeout = TimeSpan.FromSeconds(30) };
    private const string DefaultBase = "https://www.cnb.cz/cs/financni-trhy/devizovy-trh/kurzy-devizoveho-trhu/kurzy-devizoveho-trhu/";
    private static string BaseUrl
    {
        get
        {
            var overrideUrl = Outbound.TestMode ? Environment.GetEnvironmentVariable("FLOWERP_CNB_URL") : null;
            return (string.IsNullOrWhiteSpace(overrideUrl) ? DefaultBase : overrideUrl.Trim()).TrimEnd('/') + "/";
        }
    }

    public sealed class Table
    {
        private readonly Dictionary<string, List<KeyValuePair<DateTime, decimal>>> rates;
        public readonly string BaseCode;
        public readonly HashSet<string> Missing = new HashSet<string>();

        public Table(AppDatabase db, string baseCode)
        {
            BaseCode = (baseCode ?? "CZK").ToUpperInvariant();
            rates = db.ExchangeRateSet.Where(r => r.Currency != null).ToList()
                .Where(r => r.Rate > 0m)
                .GroupBy(r => r.Currency.Code.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Date).Select(r => new KeyValuePair<DateTime, decimal>(r.Date.Date, r.Rate / (r.Units > 0m ? r.Units : 1m))).ToList());
        }

        public decimal? Czk(string code, DateTime day)
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0 || code == "CZK")
                return 1m;
            if (!rates.TryGetValue(code, out var list) || list.Count == 0)
                return null;
            var best = list[0].Value;
            foreach (var kv in list)
            {
                if (kv.Key > day.Date) break;
                best = kv.Value;
            }
            return best;
        }

        public decimal ToBase(decimal amount, string code, DateTime day)
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0 || code == BaseCode || amount == 0m)
                return amount;
            var from = Czk(code, day);
            var to = Czk(BaseCode, day);
            if (from == null || to == null || to.Value == 0m)
            {
                Missing.Add(from == null ? code : BaseCode);
                return amount;
            }
            return Fin.R2(amount * from.Value / to.Value);
        }

        public decimal ToBase(decimal amount, string code) => ToBase(amount, code, DateTime.MaxValue);

        public bool Known(string code)
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            return code.Length > 0 && (code == BaseCode || (Czk(code, DateTime.MaxValue) != null && Czk(BaseCode, DateTime.MaxValue) != null));
        }
    }

    public static Table Of(AppDatabase db, Tenant tenant) => new Table(db, Fin.BaseCode(db, tenant));

    private static Dictionary<string, Currency> Foreign(AppDatabase db) =>
        db.CurrencySet.ToList().Where(c => !string.IsNullOrWhiteSpace(c.Code) && c.Code.Trim().ToUpperInvariant() != "CZK")
            .GroupBy(c => c.Code.Trim().ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());

    public static string Daily(AppDatabase db) => Fetch(db, BaseUrl + "denni_kurz.txt?date=" + Clock.Today.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), daily: true);

    public static string Backfill(AppDatabase db, DateTime from)
    {
        var have = db.ExchangeRateSet.Select(r => r.Date).ToList().Select(d => d.Year).ToHashSet();
        var results = new List<string>();
        for (var year = Math.Max(2015, from.Year); year <= Clock.Today.Year; year++)
            if (!have.Contains(year) || year == Clock.Today.Year)
                results.Add(Fetch(db, BaseUrl + "rok.txt?rok=" + year, daily: false));
        return string.Join("; ", results);
    }

    private static string Fetch(AppDatabase db, string url, bool daily)
    {
        var foreign = Foreign(db);
        if (foreign.Count == 0)
            return App.Translations.MsgFinRatesNoForeign;
        string text;
        try { text = Http.GetStringAsync(url).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            App.Log.Warning($"[Finance] CNB rates not loaded from {url}: {ex.Message}");
            return string.Format(App.Translations.MsgFinRatesFailed, ex.Message);
        }
        var parsed = daily ? ParseDaily(text) : ParseYear(text);
        var known = db.ExchangeRateSet.Where(r => r.Currency != null).ToList()
            .Select(r => r.Currency.Code.Trim().ToUpperInvariant() + "|" + r.Date.Date.ToString("yyyy-MM-dd")).ToHashSet();
        var added = 0;
        foreach (var (day, code, units, rate) in parsed)
        {
            if (!foreign.TryGetValue(code, out var currency) || rate <= 0m)
                continue;
            if (!known.Add(code + "|" + day.ToString("yyyy-MM-dd")))
                continue;
            db.ExchangeRateSet.Add(new ExchangeRate { Currency = currency, Date = day, Rate = rate, Units = units });
            added++;
        }
        return string.Format(daily ? App.Translations.MsgFinRatesDaily : App.Translations.MsgFinRatesYear, added);
    }

    public static List<(DateTime, string, decimal, decimal)> ParseDaily(string text)
    {
        var result = new List<(DateTime, string, decimal, decimal)>();
        var lines = (text ?? "").Replace("\r", "").Split('\n');
        if (lines.Length < 3) return result;
        if (!DateTime.TryParseExact(lines[0].Split(' ')[0], "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return result;
        foreach (var line in lines.Skip(2))
        {
            var p = line.Split('|');
            if (p.Length < 5) continue;
            if (decimal.TryParse(p[2], NumberStyles.Number, CultureInfo.InvariantCulture, out var units)
                && decimal.TryParse(p[4].Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var rate))
                result.Add((day, p[3].Trim().ToUpperInvariant(), units, rate));
        }
        return result;
    }

    public static List<(DateTime, string, decimal, decimal)> ParseYear(string text)
    {
        var result = new List<(DateTime, string, decimal, decimal)>();
        var lines = (text ?? "").Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        List<(string code, decimal units)> header = null;
        foreach (var line in lines)
        {
            var p = line.Split('|');
            if (p[0].Trim().StartsWith("Datum", StringComparison.OrdinalIgnoreCase))
            {
                header = p.Skip(1).Select(h =>
                {
                    var parts = h.Trim().Split(' ');
                    decimal.TryParse(parts[0], NumberStyles.Number, CultureInfo.InvariantCulture, out var u);
                    return (parts.Length > 1 ? parts[1].Trim().ToUpperInvariant() : "", u > 0m ? u : 1m);
                }).ToList();
                continue;
            }
            if (header == null || !DateTime.TryParseExact(p[0].Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                continue;
            for (var i = 1; i < p.Length && i - 1 < header.Count; i++)
                if (decimal.TryParse(p[i].Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var rate))
                    result.Add((day, header[i - 1].code, header[i - 1].units, rate));
        }
        return result;
    }
}
