namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public enum MarginBy { Customer, Case, Service, Process, Purpose }

public sealed class MarginLine
{

    public Guid? Id;

    public Guid? Parent;
    public string Key = "", Label = "", Url = "";

    public int Count;
    public decimal Revenue, Labour, Hours, Purchases, Contractors;

    public decimal? Cumulative;

    public decimal Direct => Labour + Purchases + Contractors;
    public decimal Margin => Revenue - Direct;

    public decimal? Percent => Revenue <= 0m || Direct == 0m ? (decimal?)null : Math.Round(Margin / Revenue * 100m, 1);

    public string Result => Direct == 0m ? OrderMargin.NoCosts : Revenue == 0m ? OrderMargin.Investment : Margin < 0m ? OrderMargin.Loss : OrderMargin.Profit;

    internal void Add(MarginLine o, decimal share = 1m)
    {
        Revenue += o.Revenue * share;
        Labour += o.Labour * share;
        Hours += o.Hours * share;
        Purchases += o.Purchases * share;
        Contractors += o.Contractors * share;
    }
}

public sealed class MarginReport
{
    public DateTime From, To;
    public MarginBy By;

    public string Currency = "";
    public List<MarginLine> Lines = new List<MarginLine>();

    public MarginLine Unassigned = new MarginLine();

    public MarginLine WithoutRevenue = new MarginLine();

    public MarginLine Total = new MarginLine();

    public Dictionary<Guid, MarginLine> ById = new Dictionary<Guid, MarginLine>();
    public decimal TotalRevenue => Total.Revenue;

    public decimal PositiveRevenue => Lines.Append(Unassigned).Sum(l => Math.Max(0m, l.Revenue));

    public decimal? Top3Share;

    public MarginWithoutCase WithoutCase = new MarginWithoutCase();

    public Dictionary<Guid, MarginLine> Children = new Dictionary<Guid, MarginLine>();

    public MarginLine OutsideCases = new MarginLine();

    internal HashSet<Guid> OutsideIds = new HashSet<Guid>();

    public decimal CompanyRevenue, CompanyCosts, Overhead;
    public decimal OperatingResult => CompanyRevenue - CompanyCosts;

    public bool HasCompany => From >= Fin.Start;
}

public sealed class MarginWithoutCase
{
    public List<Guid> Ids = new List<Guid>();

    public int Documents;
    public decimal Contractors, Purchases;
    public decimal Amount => Contractors + Purchases;

    internal List<(Guid Id, string Document, bool Contractor, decimal Amount)> Rows = new List<(Guid, string, bool, decimal)>();

    internal MarginWithoutCase Without(HashSet<Guid> ids)
    {
        var rows = Rows.Where(r => !ids.Contains(r.Id)).ToList();
        return new MarginWithoutCase
        {
            Ids = rows.Select(r => r.Id).ToList(),
            Documents = rows.Select(r => r.Document).Distinct().Count(),
            Contractors = rows.Where(r => r.Contractor).Sum(r => r.Amount),
            Purchases = rows.Where(r => !r.Contractor).Sum(r => r.Amount),
            Rows = rows,
        };
    }
}

public static class FinanceMargin
{
    public const string ViewCustomers = "customers", ViewCases = "cases", ViewServices = "services", ViewProcesses = "processes", ViewPurposes = "purposes";

    public const long AllTime = 999;

    private static readonly DateTime Beginning = new DateTime(2000, 1, 1);

    private static readonly FinanceCache<MarginReport> Reports = new FinanceCache<MarginReport>();
    private static readonly FinanceCache<MarginLine> Cases = new FinanceCache<MarginLine>();
    private static readonly FinanceCache<MarginWithoutCase> WithoutCases = new FinanceCache<MarginWithoutCase>();

    private sealed class Row
    {
        public string Kind = "", Source = "", Key = "", Category = "";
        public decimal Amount;
        public Guid? Company, Sale, Customer, Service, Process;

        public Guid? Purpose, SalePurpose;

        public Guid Id;
        public Guid? Invoice;
        public bool? Variable, Recurring;

        public bool Labour, Contractor;
        public decimal Hours;
        public bool IsRevenue => Kind == nameof(FinanceEntryKind.REVENUE);
    }

    private static List<Row> Rows(AppDatabase db, Tenant tenant, DateTime? from, DateTime? to, Guid? sale)
    {
        if (tenant == null) return new List<Row>();
        var query = Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => e.Scenario == null);
        if (from.HasValue && to.HasValue)
        {
            var lo = from.Value;
            var hi = to.Value;
            query = query.Where(e => e.Month >= lo && e.Month <= hi);
        }
        if (sale.HasValue)
        {
            var id = sale.Value;
            query = query.Where(e => e.Sale != null && e.Sale.Id == id);
        }
        var rows = query
            .Where(e => (e.Kind == FinanceEntryKind.REVENUE && (e.Source == FinanceSource.OUT_INVOICE || e.Source == FinanceSource.CREDIT_NOTE))
                || ((e.Kind == FinanceEntryKind.COST || e.Kind == FinanceEntryKind.LABOUR) && e.Sale != null && e.Source != FinanceSource.PLAN))
            .Select(e => new Row
            {
                Kind = e.Kind.Code,
                Source = e.Source.Code,
                Key = e.SourceKey,
                Category = e.CostCategory.Code,
                Amount = e.AmountBase,
                Company = (Guid?)e.Company.Id,
                Sale = (Guid?)e.Sale.Id,
                Customer = (Guid?)e.Sale.Customer.Company.Id,
                Service = (Guid?)e.Service.Id,
                Process = (Guid?)e.Sale.Process.Id,
                SalePurpose = (Guid?)e.Sale.Purpose.Id,
            }).ToList();
        Classify(db, tenant, rows);
        return rows;
    }

    private static List<Row> OutsideCaseRows(AppDatabase db, Tenant tenant, DateTime from, DateTime to, HashSet<Guid> splitInvoices)
    {
        var lo = from;
        var hi = to;
        var invoices = splitInvoices.ToList();
        var rows = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
            .Where(e => e.Scenario == null && e.Month >= lo && e.Month <= hi && e.Kind == FinanceEntryKind.COST && e.Sale == null && e.Source != FinanceSource.PLAN
                && (e.Purpose != null || (e.Source == FinanceSource.IN_INVOICE && e.IncomingInvoice != null && invoices.Contains(e.IncomingInvoice.Id))))
            .Select(e => new Row
            {
                Id = e.Id,
                Kind = e.Kind.Code,
                Source = e.Source.Code,
                Key = e.SourceKey,
                Category = e.CostCategory.Code,
                Amount = e.AmountBase,
                Company = (Guid?)e.Company.Id,
                Purpose = (Guid?)e.Purpose.Id,
                Invoice = (Guid?)e.IncomingInvoice.Id,
            }).ToList();
        Classify(db, tenant, rows);
        return rows;
    }

    private static Guid? LineOfKey(string key, string prefix)
    {
        if (key == null || !key.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var parts = key.Split(':');
        return parts.Length >= 3 && Guid.TryParse(parts[2], out var id) ? id : (Guid?)null;
    }

    private static Guid? OrderCostOf(string key) =>
        key != null && key.StartsWith("cost:", StringComparison.Ordinal) && Guid.TryParse(key.Substring(5), out var id) ? id : (Guid?)null;

    private static void Classify(AppDatabase db, Tenant tenant, List<Row> rows)
    {
        var labour = rows.Where(r => r.Kind == nameof(FinanceEntryKind.LABOUR)).ToList();
        foreach (var r in labour) r.Labour = true;
        var costIds = labour.Select(r => OrderCostOf(r.Key)).Where(id => id.HasValue).Select(id => id.Value).Distinct().ToList();
        if (costIds.Count > 0)
        {
            var hours = Scope.OfTenant(db, tenant, db.SalesOrderCostSet).Where(c => costIds.Contains(c.Id))
                .Select(c => new { c.Id, c.Quantity }).ToList().ToDictionary(c => c.Id, c => c.Quantity);
            foreach (var r in labour)
                if (OrderCostOf(r.Key) is Guid id && hours.TryGetValue(id, out var h)) r.Hours = h;
        }

        var costs = rows.Where(r => r.Kind == nameof(FinanceEntryKind.COST)).ToList();
        if (costs.Count == 0) return;
        var persons = Scope.OfTenant(db, tenant, db.PersonSet).Where(p => p.Type == PersonType.CONTRACTOR)
            .Select(p => new { Company = (Guid?)p.Company.Id, p.IdentificationNumber }).ToList();
        var contractorCompanies = new HashSet<Guid>(persons.Where(p => p.Company.HasValue).Select(p => p.Company.Value));
        var contractorIds = new HashSet<string>(persons.Select(p => Fin.Digits(p.IdentificationNumber)).Where(s => s.Length >= 6));

        var supplierIds = costs.Where(r => r.Source == nameof(FinanceSource.IN_INVOICE) && r.Company.HasValue).Select(r => r.Company.Value).Distinct().ToList();
        var icos = supplierIds.Count == 0 ? new Dictionary<Guid, string>()
            : db.CompanySet.Where(c => supplierIds.Contains(c.Id)).Select(c => new { c.Id, c.IdentificationNumber }).ToList()
                .ToDictionary(c => c.Id, c => Fin.Digits(c.IdentificationNumber));
        foreach (var r in costs)
        {
            var bySupplier = r.Source == nameof(FinanceSource.IN_INVOICE) && r.Company.HasValue
                && (contractorCompanies.Contains(r.Company.Value) || (icos.TryGetValue(r.Company.Value, out var ico) && contractorIds.Contains(ico)));
            r.Contractor = r.Category == "SUB" || bySupplier;
        }
    }

    private static MarginLine AmountsOf(Row r)
    {
        var m = new MarginLine();
        if (r.IsRevenue) m.Revenue = r.Amount;
        else if (r.Labour) { m.Labour = r.Amount; m.Hours = r.Hours; }
        else if (r.Contractor) m.Contractors = r.Amount;
        else m.Purchases = r.Amount;
        return m;
    }

    private static MarginLine Sum(IEnumerable<Row> rows)
    {
        var m = new MarginLine();
        foreach (var r in rows) { m.Add(AmountsOf(r)); m.Count++; }
        return m;
    }

    public static MarginReport Of(AppDatabase db, Tenant tenant, MarginBy by, DateTime from, DateTime to)
    {
        from = Fin.MonthOf(from);
        to = Fin.MonthOf(to);
        if (tenant == null) return new MarginReport { From = from, To = to, By = by };
        return Reports.Get(tenant, $"margin:{by}:{from:yyyyMM}:{to:yyyyMM}", () => Build(db, tenant, by, from, to));
    }

    private static void RemoveExpected(List<Row> rows, Dictionary<Guid, FinanceItem> expected) =>
        rows.RemoveAll(r => r.Source == nameof(FinanceSource.RECURRING) && r.Key.Split(':') is { Length: > 1 } key && Guid.TryParse(key[1], out var item) && expected.ContainsKey(item));

    private static MarginReport Build(AppDatabase db, Tenant tenant, MarginBy by, DateTime from, DateTime to)
    {
        var report = new MarginReport { From = from, To = to, By = by, Currency = Fin.BaseCode(db, tenant) };
        var rows = Rows(db, tenant, from, to, null);
        var expected = FinanceResult.ExpectedItems(db, tenant);
        RemoveExpected(rows, expected);
        var lines = new Dictionary<Guid, MarginLine>();
        MarginLine LineOf(Guid id) => lines.TryGetValue(id, out var l) ? l : lines[id] = new MarginLine { Id = id, Key = id.ToString() };

        var outside = 0;

        if (by == MarginBy.Service)
        {

            foreach (var r in rows.Where(r => r.IsRevenue))
            {
                var target = r.Service.HasValue ? LineOf(r.Service.Value) : report.Unassigned;
                target.Add(AmountsOf(r));
                target.Count++;
            }
            foreach (var g in rows.Where(r => !r.IsRevenue).GroupBy(r => r.Sale.Value))
            {
                var costs = Sum(g);

                var byService = rows.Where(r => r.IsRevenue && r.Sale == g.Key).GroupBy(r => r.Service)
                    .Select(s => (Service: s.Key, Revenue: s.Sum(r => r.Amount))).Where(s => s.Revenue > 0m).ToList();
                var total = byService.Sum(s => s.Revenue);
                if (total <= 0m)
                {
                    report.WithoutRevenue.Add(costs);
                    report.WithoutRevenue.Count += costs.Count;
                    continue;
                }
                foreach (var s in byService)
                    (s.Service.HasValue ? LineOf(s.Service.Value) : report.Unassigned).Add(costs, s.Revenue / total);
            }
        }
        else if (by == MarginBy.Purpose)
            outside = ByPurpose(db, tenant, from, to, rows, report, LineOf);
        else
        {

            var own = by == MarginBy.Process ? OwnProcesses(db, tenant, rows) : null;
            foreach (var r in rows)
            {
                var key = by == MarginBy.Case ? r.Sale
                    : by == MarginBy.Process ? (r.Process.HasValue && own.Contains(r.Process.Value) ? r.Process : null)
                    : r.IsRevenue ? r.Company ?? r.Customer : r.Customer;
                var target = key.HasValue ? LineOf(key.Value) : report.Unassigned;
                target.Add(AmountsOf(r));
                target.Count++;
            }
        }

        report.Lines = lines.Values.OrderByDescending(l => l.Revenue).ThenByDescending(l => l.Margin).ThenBy(l => l.Key, StringComparer.Ordinal).ToList();
        foreach (var l in report.Lines) report.Total.Add(l);
        report.Total.Add(report.Unassigned);
        report.Total.Add(report.WithoutRevenue);
        report.Total.Count = rows.Count + outside;
        decimal running = 0m, positive = report.PositiveRevenue;
        foreach (var l in report.Lines)
        {
            running += Math.Max(0m, l.Revenue);
            l.Cumulative = l.Revenue <= 0m ? (decimal?)null : Math.Round(running / positive * 100m, 1);
            report.ById[l.Id.Value] = l;
        }
        if (by == MarginBy.Customer && positive > 0m)
            report.Top3Share = Math.Round(report.Lines.Take(3).Sum(l => Math.Max(0m, l.Revenue)) / positive * 100m, 1);

        report.WithoutCase = by == MarginBy.Purpose ? WithoutCaseOf(db, tenant, from, to).Without(report.OutsideIds) : WithoutCaseOf(db, tenant, from, to);
        FillLabels(db, tenant, by, report.Lines);

        var companyRows = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
            .Where(e => e.Scenario == null && e.Month >= from && e.Month <= to
                && (e.Kind == FinanceEntryKind.REVENUE || e.Kind == FinanceEntryKind.COST))
            .Select(e => new { Kind = e.Kind.Code, Source = e.Source.Code, Item = (Guid?)e.PlanItem.Id, e.AmountBase }).ToList();
        companyRows.RemoveAll(x => x.Source == nameof(FinanceSource.RECURRING) && x.Item.HasValue && expected.ContainsKey(x.Item.Value));
        report.CompanyRevenue = Fin.R2(companyRows.Where(x => x.Kind == nameof(FinanceEntryKind.REVENUE)).Sum(x => x.AmountBase));
        report.CompanyCosts = Fin.R2(companyRows.Where(x => x.Kind == nameof(FinanceEntryKind.COST)).Sum(x => x.AmountBase));
        report.Overhead = Fin.R2(report.CompanyCosts - (report.Total.Direct - report.Total.Labour));
        return report;
    }

    private static void FillLabels(AppDatabase db, Tenant tenant, MarginBy by, List<MarginLine> lines)
    {
        var ids = lines.Where(l => l.Id.HasValue).Select(l => l.Id.Value).Distinct().ToList();
        if (ids.Count == 0) return;
        switch (by)
        {
            case MarginBy.Customer:
            {
                var names = Scope.OfTenant(db, tenant, db.CompanySet).Where(c => ids.Contains(c.Id))
                    .Select(c => new { c.Id, c.Name }).ToList().ToDictionary(c => c.Id, c => c.Name ?? "");
                foreach (var l in lines)
                    if (l.Id.HasValue && names.TryGetValue(l.Id.Value, out var n))
                    {
                        l.Label = n;
                        l.Url = Fin.Relative(App.Urls.Pages.Company_detail.Generate(l.Id.Value));
                    }
                break;
            }
            case MarginBy.Case:
            {
                var sales = Scope.OfTenant(db, tenant, db.SaleSet).Where(s => ids.Contains(s.Id))
                    .Select(s => new { s.Id, s.RunningNumber, s.Name }).ToList().ToDictionary(s => s.Id);
                foreach (var l in lines)
                    if (l.Id.HasValue && sales.TryGetValue(l.Id.Value, out var s))
                    {
                        l.Label = $"{s.RunningNumber} {s.Name}".Trim();
                        l.Url = Fin.Relative(App.Urls.Pages.Sale_detail.Generate(l.Id.Value));
                    }
                break;
            }
            case MarginBy.Service:
            {
                var svcs = Scope.OfTenant(db, tenant, db.ServiceSet).Where(s => ids.Contains(s.Id))
                    .Select(s => new { s.Id, s.Name }).ToList().ToDictionary(s => s.Id, s => s.Name ?? "");
                foreach (var l in lines)
                    if (l.Id.HasValue && svcs.TryGetValue(l.Id.Value, out var n))
                    {
                        l.Label = n;
                        l.Url = Fin.Relative(App.Urls.Pages.Service_detail.Generate(l.Id.Value));
                    }
                break;
            }
            case MarginBy.Process:
            {
                var procs = Scope.OfTenant(db, tenant, db.ProcessSet).Where(p => ids.Contains(p.Id))
                    .Select(p => new { p.Id, p.Name }).ToList().ToDictionary(p => p.Id, p => p.Name ?? "");
                foreach (var l in lines)
                    if (l.Id.HasValue && procs.TryGetValue(l.Id.Value, out var n)) l.Label = n;
                break;
            }
            case MarginBy.Purpose:
            {
                var purposes = Scope.OfTenant(db, tenant, db.PurposeSet).Where(p => ids.Contains(p.Id))
                    .Select(p => new { p.Id, p.Name }).ToList().ToDictionary(p => p.Id, p => p.Name ?? "");
                foreach (var l in lines)
                    if (l.Id.HasValue && purposes.TryGetValue(l.Id.Value, out var n)) l.Label = n;
                break;
            }
        }
    }

    private static HashSet<Guid> OwnProcesses(AppDatabase db, Tenant tenant, List<Row> rows)
    {
        var ids = rows.Where(r => r.Process.HasValue).Select(r => r.Process.Value).Distinct().ToList();
        return ids.Count == 0 ? new HashSet<Guid>()
            : new HashSet<Guid>(Scope.OfTenant(db, tenant, db.ProcessSet).Where(p => ids.Contains(p.Id)).Select(p => p.Id).ToList());
    }

    private static int ByPurpose(AppDatabase db, Tenant tenant, DateTime from, DateTime to, List<Row> rows, MarginReport report, Func<Guid, MarginLine> lineOf)
    {
        var own = Scope.OfTenant(db, tenant, db.PurposeSet).Select(p => new { p.Id, p.Name, Parent = (Guid?)p.Parent.Id }).ToList().ToDictionary(p => p.Id);
        Guid? Own(Guid? id) => id.HasValue && own.ContainsKey(id.Value) ? id : null;
        void Add(Guid purpose, MarginLine amounts, decimal part)
        {
            var p = own[purpose];
            var parent = Own(p.Parent);
            var line = lineOf(parent ?? purpose);
            line.Add(amounts, part);
            line.Count++;
            if (!parent.HasValue) return;
            if (!report.Children.TryGetValue(purpose, out var child))
                report.Children[purpose] = child = new MarginLine { Id = purpose, Key = purpose.ToString(), Label = p.Name ?? "", Parent = parent };
            child.Add(amounts, part);
            child.Count++;
        }

        var outLines = Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).SelectMany(i => i.Items)
            .Where(l => l.Purpose != null).Select(l => new { l.Id, Purpose = l.Purpose.Id }).ToList().ToDictionary(l => l.Id, l => l.Purpose);
        var noteLines = Scope.OfTenant(db, tenant, db.CreditNoteSet).SelectMany(n => n.Items)
            .Where(l => l.InvoiceItem != null && l.InvoiceItem.Purpose != null).Select(l => new { l.Id, Purpose = l.InvoiceItem.Purpose.Id }).ToList().ToDictionary(l => l.Id, l => l.Purpose);
        Guid? LinePurpose(Row r)
        {
            var invoice = r.Source == nameof(FinanceSource.OUT_INVOICE);
            var line = invoice ? LineOfKey(r.Key, "out:") : r.Source == nameof(FinanceSource.CREDIT_NOTE) ? LineOfKey(r.Key, "cn:") : null;
            return line.HasValue && (invoice ? outLines : noteLines).TryGetValue(line.Value, out var p) ? p : (Guid?)null;
        }
        foreach (var r in rows)
        {
            var purpose = (r.IsRevenue ? Own(LinePurpose(r)) : null) ?? Own(r.SalePurpose);
            if (purpose.HasValue)
                Add(purpose.Value, AmountsOf(r), 1m);
            else
            {
                report.Unassigned.Add(AmountsOf(r));
                report.Unassigned.Count++;
            }
        }

        var splits = Scope.OfTenant(db, tenant, db.CostPurposeShareSet).Where(s => s.Purpose != null)
            .Select(s => new { Line = s.Item.Id, Invoice = s.Item.Invoice.Id }).Distinct().ToList();
        var splitLines = new HashSet<Guid>(splits.Select(s => s.Line));
        var outside = OutsideCaseRows(db, tenant, from, to, new HashSet<Guid>(splits.Select(s => s.Invoice)));
        var needed = outside.Where(r => !r.Purpose.HasValue).Select(r => LineOfKey(r.Key, "in:"))
            .Where(id => id.HasValue && splitLines.Contains(id.Value)).Select(id => id.Value).Distinct().ToList();
        var shares = needed.Count == 0 ? new Dictionary<Guid, List<FinancePurposes.Share>>()
            : Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).SelectMany(i => i.Items).Where(l => needed.Contains(l.Id)).ToList()
                .ToDictionary(l => l.Id, l => FinancePurposes.Of(db, tenant, l));
        var count = 0;
        foreach (var r in outside)
        {
            var parts = r.Purpose.HasValue
                ? (own.ContainsKey(r.Purpose.Value) ? new List<(Guid Purpose, decimal Part)> { (r.Purpose.Value, 1m) } : new List<(Guid, decimal)>())
                : LineOfKey(r.Key, "in:") is Guid line && shares.TryGetValue(line, out var split)
                    ? split.Where(s => own.ContainsKey(s.Purpose.Id)).Select(s => (s.Purpose.Id, s.Part)).ToList()
                    : new List<(Guid, decimal)>();
            if (parts.Count == 0) continue;
            var amounts = AmountsOf(r);
            foreach (var (purpose, part) in parts)
            {
                Add(purpose, amounts, part);
                report.OutsideCases.Add(amounts, part);
            }

            var rest = 1m - parts.Sum(x => x.Item2);
            if (rest > 0m)
            {
                report.Unassigned.Add(amounts, rest);
                report.Unassigned.Count++;
                report.OutsideCases.Add(amounts, rest);
            }
            report.OutsideIds.Add(r.Id);
            count++;
        }
        report.OutsideCases.Count = count;
        return count;
    }

    public static MarginLine OfCase(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) =>
        sale?.Tenant != null && Fin.On(sale.Tenant) && Scope.CanView(db, ctx, sale) ? CaseLine(db, sale) : null;

    private static MarginLine CaseLine(AppDatabase db, Sale sale)
    {
        if (sale == null || sale.Tenant == null) return new MarginLine();
        return Cases.Get(sale.Tenant, $"case:{sale.Id}", () =>
        {
            var rows = Rows(db, sale.Tenant, null, null, sale.Id);
            RemoveExpected(rows, FinanceResult.ExpectedItems(db, sale.Tenant));
            var line = Sum(rows);
            line.Id = sale.Id;
            line.Key = sale.Id.ToString();
            line.Label = $"{sale.RunningNumber} {sale.Name}".Trim();
            line.Url = Fin.Relative(App.Urls.Pages.Sale_detail.Generate(sale.Id));
            return line;
        });
    }

    public static MarginWithoutCase WithoutCaseOf(AppDatabase db, Tenant tenant, DateTime from, DateTime to)
    {
        from = Fin.MonthOf(from);
        to = Fin.MonthOf(to);
        if (tenant == null) return new MarginWithoutCase();
        return WithoutCases.Get(tenant, $"without-case:{from:yyyyMM}:{to:yyyyMM}", () =>
        {
            var lo = from;
            var hi = to;
            var rows = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
                .Where(e => e.Scenario == null && e.Month >= lo && e.Month <= hi && e.Kind == FinanceEntryKind.COST && e.Sale == null
                    && (e.Source == FinanceSource.IN_INVOICE || e.Source == FinanceSource.ORDER_COST))
                .Select(e => new Row
                {
                    Id = e.Id,
                    Kind = e.Kind.Code,
                    Source = e.Source.Code,
                    Key = e.SourceKey,
                    Category = e.CostCategory.Code,
                    Variable = (bool?)e.CostCategory.Variable,
                    Recurring = (bool?)e.CostCategory.Recurring,
                    Amount = e.AmountBase,
                    Company = (Guid?)e.Company.Id,
                    Invoice = (Guid?)e.IncomingInvoice.Id,
                }).ToList();
            Classify(db, tenant, rows);
            var direct = rows.Where(r => r.Contractor || (r.Variable == true && r.Recurring != true && r.Category != Fin.LabourCode)).ToList();
            return new MarginWithoutCase
            {
                Rows = direct.Select(r => (r.Id, r.Invoice.HasValue ? r.Invoice.Value.ToString() : r.Key, r.Contractor, r.Amount)).ToList(),
            }.Without(new HashSet<Guid>());
        });
    }

    public static MarginBy ByOf(string view) =>
        view == ViewCases ? MarginBy.Case : view == ViewServices ? MarginBy.Service : view == ViewProcesses ? MarginBy.Process
            : view == ViewPurposes ? MarginBy.Purpose : MarginBy.Customer;

    public static string ViewOf(string view) =>
        view == ViewCases ? ViewCases : view == ViewServices ? ViewServices : ViewCustomers;

    public static long MonthsOf(long months) => months == 3 || months == 12 || months == AllTime ? months : 6;

    public static (DateTime From, DateTime To) Period(long months)
    {
        var to = Fin.ThisMonth.AddMonths(-1);
        if (MonthsOf(months) == AllTime) return (Beginning, to);
        var from = to.AddMonths(-(int)(MonthsOf(months) - 1));
        return (from < Fin.Start && to >= Fin.Start ? Fin.Start : from, to);
    }

    public static MarginReport Page(AppDatabase db, IBusinessContext<UserProfile> ctx, string view, long months) =>
        FinanceQuery.Cached(db, $"margin-page:{Fin.Current(db, ctx)?.Id}:{FinanceQuery.CanSee(db, ctx)}:{ViewOf(view)}:{MonthsOf(months)}", () =>
        {
            var (from, to) = Period(months);
            var shown = ViewOf(view);
            var tenant = FinanceQuery.CanSee(db, ctx) ? Fin.Current(db, ctx) : null;
            return tenant == null ? new MarginReport { From = from, To = to, By = ByOf(shown) } : Of(db, tenant, ByOf(shown), from, to);
        });

    public static MarginLine LineOf(AppDatabase db, IBusinessContext<UserProfile> ctx, string view, long months, Guid id) =>
        Page(db, ctx, view, months).ById.TryGetValue(id, out var line) ? line : Empty;

    private static readonly MarginLine Empty = new MarginLine();

    private static List<Guid> Ids(AppDatabase db, IBusinessContext<UserProfile> ctx, string shown, string view, long months) =>
        ViewOf(shown) != view ? new List<Guid>() : Page(db, ctx, view, months).ById.Keys.ToList();

    public static IQueryable<Company> Customers(AppDatabase db, IBusinessContext<UserProfile> ctx, string shown, long months)
    {
        var ids = Ids(db, ctx, shown, ViewCustomers, months);
        return Scope.Of(db, ctx, db.CompanySet).Where(c => ids.Contains(c.Id));
    }

    public static IQueryable<Sale> Sales(AppDatabase db, IBusinessContext<UserProfile> ctx, string shown, long months)
    {
        var ids = Ids(db, ctx, shown, ViewCases, months);
        return Scope.Of(db, ctx, db.SaleSet).Where(s => ids.Contains(s.Id));
    }

    public static IQueryable<Service> Services(AppDatabase db, IBusinessContext<UserProfile> ctx, string shown, long months)
    {
        var ids = Ids(db, ctx, shown, ViewServices, months);
        return Scope.Of(db, ctx, db.ServiceSet).Where(s => ids.Contains(s.Id));
    }

    public static IQueryable<Process> Processes(AppDatabase db, IBusinessContext<UserProfile> ctx, string shown, long months)
    {
        var ids = Ids(db, ctx, shown, ViewProcesses, months);
        return Scope.Of(db, ctx, db.ProcessSet).Where(p => ids.Contains(p.Id));
    }

    public static IQueryable<Purpose> Purposes(AppDatabase db, IBusinessContext<UserProfile> ctx, string shown, long months)
    {
        var ids = Ids(db, ctx, shown, ViewPurposes, months);
        return Scope.Of(db, ctx, db.PurposeSet).Where(p => ids.Contains(p.Id));
    }

    private static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");
    private const string Nbsp = "\u00A0";

    public static string Amount(decimal value) => Fin.N0(value);

    public static string Money(MarginReport report, decimal value) => Fin.Money(value, report.Currency);

    public static string Short(MarginReport report, decimal value) =>
        Math.Abs(value) >= 1000000m ? (value / 1000000m).ToString("N1", Czech) + Nbsp + "mil." + Nbsp + Fin.CurrencyText(report.Currency) : Money(report, value);

    public static string PercentText(decimal? value) => value.HasValue ? value.Value.ToString("0.0", Czech) + Nbsp + "%" : "";

    public static string MarginText(MarginLine line) => line.Percent.HasValue ? PercentText(line.Percent) : "–";

    public static string ShareText(MarginReport report, MarginLine line) =>
        line.Revenue <= 0m ? "" : PercentText(Math.Round(line.Revenue / report.PositiveRevenue * 100m, 1));

    public static string ResultText(MarginLine line)
    {
        switch (line.Result)
        {
            case OrderMargin.Investment: return App.Translations.MarginInvestment;
            case OrderMargin.Loss: return App.Translations.MarginLoss;
            case OrderMargin.Profit: return App.Translations.MarginProfit;
            default: return App.Translations.MarginNoCosts;
        }
    }

    public static string PeriodText(AppDatabase db, IBusinessContext<UserProfile> ctx, string view, long months)
    {
        var r = Page(db, ctx, view, months);
        var text = string.Format(App.Translations.FinMgPeriod, PeriodLabel(months), Fin.CurrencyText(r.Currency));
        return r.By == MarginBy.Purpose ? text + " " + App.Translations.FinMgPeriodPurposes : text;
    }

    public static string DirectCaption(string view) =>
        ByOf(view) == MarginBy.Purpose ? App.Translations.FinMgDirectPurposes : App.Translations.FinMgDirectCases;

    public static string PeriodLabel(long months, bool inText = false)
    {
        var (from, to) = Period(months);
        return MonthsOf(months) == AllTime ? string.Format(inText ? App.Translations.FinMgAllTimeUntilInText : App.Translations.FinMgAllTimeUntil, FinanceOutlook.MonthOf(to) + Nbsp + to.Year.ToString(CultureInfo.InvariantCulture))
            : string.Format(App.Translations.FinMgMonths, inText ? MonthInText(from) : Fin.MonthYear(from), MonthInText(to));
    }

    private static string MonthInText(DateTime m)
    {
        var words = (App.Translations.MsgOutMonthsLower ?? "").Split('|');
        return words.Length == 12 ? words[m.Month - 1].Trim() + Nbsp + m.Year.ToString(CultureInfo.InvariantCulture) : Fin.MonthYear(m);
    }

    public static string UnassignedText(AppDatabase db, IBusinessContext<UserProfile> ctx, string view, long months)
    {
        var r = Page(db, ctx, view, months);
        if (r.Unassigned.Count == 0) return "";
        if (r.By == MarginBy.Service)
            return string.Format(App.Translations.FinMgOthersService, r.Unassigned.Count, Money(r, r.Unassigned.Revenue), Money(r, r.Unassigned.Direct));
        var what = r.By == MarginBy.Case ? App.Translations.FinMgUnassignedCase : r.By == MarginBy.Process ? App.Translations.FinMgUnassignedProcess
            : r.By == MarginBy.Purpose ? App.Translations.FinMgUnassignedPurpose : App.Translations.FinMgUnassignedCustomer;
        return string.Format(App.Translations.FinMgUnassigned, what, r.Unassigned.Count, Money(r, r.Unassigned.Revenue), Money(r, r.Unassigned.Direct));
    }

    public static string WithoutRevenueText(AppDatabase db, IBusinessContext<UserProfile> ctx, string view, long months)
    {
        var r = Page(db, ctx, view, months);
        return r.WithoutRevenue.Count == 0 ? "" : string.Format(App.Translations.FinMgWithoutRevenue, r.WithoutRevenue.Count, Money(r, r.WithoutRevenue.Direct));
    }

    public static string OverheadText(AppDatabase db, IBusinessContext<UserProfile> ctx, string view, long months)
    {
        var r = Page(db, ctx, view, months);
        if (!r.HasCompany || (r.Total.Count == 0 && r.CompanyCosts == 0m && r.CompanyRevenue == 0m)) return "";
        return string.Format(r.Total.Labour == 0m ? App.Translations.FinMgOverheadSummary : App.Translations.FinMgOverheadOwnWork,
            Money(r, r.Overhead), Money(r, r.OperatingResult), Money(r, r.Total.Labour));
    }

    public static string WithoutCaseText(AppDatabase db, IBusinessContext<UserProfile> ctx, string view, long months)
    {
        var r = Page(db, ctx, view, months);
        var w = r.WithoutCase;
        var tenant = Fin.Current(db, ctx);
        var makejOn = tenant != null && Fin.SettingsOf(db, tenant)?.FinanceLabourFromMakej == true;
        if (makejOn)
        {
            if (r.Total.Labour == 0m && r.Total.Revenue > 0m)
                return string.Format(App.Translations.FinMgNoMakejLabour, Money(r, w.Contractors));
            if (r.Total.Labour > 0m && w.Purchases <= 0m)
                return "";
        }
        return w.Ids.Count == 0 ? "" : string.Format(App.Translations.FinMgWithoutCase, w.Documents, Money(r, w.Amount), Money(r, w.Contractors));
    }
}
