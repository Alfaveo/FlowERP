namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

public static class MakejLabour
{
    public const string KeyPrefix = "makej:labour:";

    public sealed class Request
    {
        public string Month { get; set; }
        public bool Replace { get; set; }
        public List<Line> Lines { get; set; }
    }

    public sealed class Line
    {
        public string SaleId { get; set; }
        public string OrderId { get; set; }
        public string ExternalId { get; set; }
        public string PersonEmail { get; set; }
        public string PersonName { get; set; }
        public decimal Hours { get; set; }
        public decimal Cost { get; set; }
        public string Currency { get; set; }
    }

    public sealed class Response
    {
        public string Month { get; set; } = "";
        public bool Skipped { get; set; }
        public int Booked { get; set; }
        public int Removed { get; set; }
        public List<string> Problems { get; set; } = new List<string>();
        public string Message { get; set; } = "";
    }

    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

    public static Response Handle(AppDatabase db, string body)
    {
        Request request;
        try { request = JsonSerializer.Deserialize<Request>(body ?? "", Json); }
        catch (Exception ex) { throw new BusinessException("The labour report is not valid JSON: " + ex.Message); }
        if (request == null)
            throw new BusinessException("An empty labour report.");
        if (!DateTime.TryParseExact((request.Month ?? "").Trim() + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var month))
            throw new BusinessException($"The month '{request.Month}' is not yyyy-MM.");

        var tenant = TenantContext.Current(db) ?? throw new BusinessException("The labour report has no tenant (the partner token's) - nothing booked.");
        var response = new Response { Month = month.ToString("yyyy-MM") };
        if (Fin.SettingsOf(db, tenant)?.FinanceLabourFromMakej != true)
        {
            response.Skipped = true;
            response.Message = "Own work from Makej is off in FlowERP (Settings > Finance) - nothing booked.";
            App.Log.Info($"[Finance] labour report {response.Month} of tenant {tenant?.Code} skipped: switched off.");
            return response;
        }
        response.Message = Apply(db, tenant, month, request.Lines ?? new List<Line>(), request.Replace, response);
        return response;
    }

    public static string Apply(AppDatabase db, Tenant tenant, DateTime month, List<Line> lines, bool replace, Response response)
    {
        month = Fin.MonthOf(month);
        var lastDay = month.AddMonths(1).AddDays(-1);
        var date = lastDay > DateTime.Today && month <= DateTime.Today ? DateTime.Today : lastDay;
        var category = Fin.LabourCategory(db, tenant);
        var reported = new HashSet<string>();

        var perCase = new Dictionary<Guid, (Sale Sale, decimal Hours, decimal Cost)>();
        var n = 0;
        foreach (var line in lines)
        {
            n++;
            var sale = SaleOf(db, line);
            if (sale == null)
            {
                response.Problems.Add($"line {n}: no business case {line.SaleId ?? line.OrderId ?? line.ExternalId}");
                continue;
            }
            var caseCode = (sale.Currency?.Code ?? Fin.BaseCode(db, tenant)).ToUpperInvariant();
            var lineCost = line.Cost;
            var lineCurrency = string.IsNullOrWhiteSpace(line.Currency) ? caseCode : line.Currency;
            if (lineCost <= 0m && line.Hours > 0m && (!string.IsNullOrWhiteSpace(line.PersonEmail) || !string.IsNullOrWhiteSpace(line.PersonName)))
            {
                var rate = DeveloperHourlyRate(db, tenant, line.PersonEmail, line.PersonName, date);
                if (rate.Rate > 0m)
                {
                    lineCost = Math.Round(line.Hours * rate.Rate, 2);
                    if (!string.IsNullOrWhiteSpace(rate.Currency)) lineCurrency = rate.Currency;
                }
            }
            var cost = new FinanceRates.Table(db, caseCode).ToBase(lineCost, lineCurrency, date);
            var sum = perCase.TryGetValue(sale.Id, out var s) ? s : (sale, 0m, 0m);
            perCase[sale.Id] = (sale, sum.Item2 + Math.Max(0m, line.Hours), sum.Item3 + Math.Max(0m, cost));
        }
        foreach (var (sale, hoursSum, costSum) in perCase.Values)
        {
            var key = Key(sale, month);
            reported.Add(key);
            if (hoursSum <= 0m && costSum <= 0m)
            {
                response.Removed += Remove(db, sale, key);
                continue;
            }
            var hours = hoursSum > 0m ? hoursSum : 1m;
            OrderMargin.AddCost(db, CaseLines.CostOrder(db, sale), $"Developer work {month:MM/yyyy} ({hoursSum:0.##} h)", hours, Math.Round(costSum / hours, 4),
                date, "Makej: developer hours", key, null, category);
            response.Booked++;
        }
        if (replace)
        {
            var suffix = ":" + month.ToString("yyyy-MM");
            foreach (var stale in Scope.OfTenant(db, tenant, db.SalesOrderCostSet).Where(c => c.CrmId.StartsWith(KeyPrefix)).ToList()
                         .Where(c => c.CrmId.EndsWith(suffix) && !reported.Contains(c.CrmId)))
            {
                db.SalesOrderCostSet.Delete(stale);
                response.Removed++;
            }
        }
        var text = $"own work {month:MM/yyyy}: {response.Booked} case(s) booked, {response.Removed} removed" + (response.Problems.Count > 0 ? "; " + string.Join("; ", response.Problems) : "");
        App.Log.Info($"[Finance] {tenant?.Code}: {text}");
        return text;
    }

    public static string Key(Sale sale, DateTime month) => $"{KeyPrefix}{sale.Id}:{month:yyyy-MM}";

    private static int Remove(AppDatabase db, Sale sale, string key)
    {
        var removed = 0;
        foreach (var order in sale.Orders.ToList())
            foreach (var cost in order.Costs.Where(c => c.CrmId == key).ToList())
            {
                db.SalesOrderCostSet.Delete(cost);
                removed++;
            }
        return removed;
    }

    private static Sale SaleOf(AppDatabase db, Line line)
    {
        if (Guid.TryParse(line.SaleId, out var id) && id != Guid.Empty)
        {
            var sale = Scope.Of(db, db.SaleSet).FirstOrDefault(s => s.Id == id);
            if (sale != null) return sale;
        }
        if (Guid.TryParse(line.OrderId, out var orderId) && orderId != Guid.Empty)
        {
            var order = Scope.Of(db, db.SalesOrderSet).FirstOrDefault(o => o.Id == orderId);
            if (order?.Sale != null) return order.Sale;
        }
        var external = (line.ExternalId ?? "").Trim();
        return external.Length == 0 ? null : Scope.Of(db, db.SaleSet).FirstOrDefault(s => s.CrmId == external);
    }

    private static (decimal Rate, string Currency) DeveloperHourlyRate(AppDatabase db, Tenant tenant, string email, string name, DateTime date)
    {
        var e = (email ?? "").Trim().ToLowerInvariant();
        var n = (name ?? "").Trim().ToLowerInvariant();
        var people = Scope.OfTenant(db, tenant, db.PersonSet).ToList();
        var person = (e.Length > 0 ? people.FirstOrDefault(p => (p.Email ?? "").Trim().ToLowerInvariant() == e || (p.PrivateEmail ?? "").Trim().ToLowerInvariant() == e) : null)
            ?? (n.Length > 0 ? people.FirstOrDefault(p => (p.Name ?? "").Trim().ToLowerInvariant() == n) : null);
        if (person == null) return (0m, "");
        var day = date.Date;
        var rates = db.PersonRateSet.Where(r => r.Person == person).ToList()
            .Where(r => r.Amount > 0m && (!Fin.Real(r.ValidFrom) || r.ValidFrom.Date <= day) && (!Fin.Real(r.ValidTo) || r.ValidTo.Value.Date >= day))
            .OrderByDescending(r => r.ForTenant != null && r.ForTenant.Id == tenant.Id ? 1 : 0)
            .ThenByDescending(r => r.ValidFrom)
            .ToList();
        var best = rates.FirstOrDefault();
        if (best == null) return (0m, "");
        if (!best.Monthly) return (best.Amount, best.Currency?.Code ?? "");

        var multiplier = person.Type == PersonType.CONTRACTOR ? 1m : 1m + Fin.ContributionPercent(Fin.SettingsOf(db, tenant)) / 100m;
        return (best.Amount * multiplier / 140m, best.Currency?.Code ?? "");
    }
}
