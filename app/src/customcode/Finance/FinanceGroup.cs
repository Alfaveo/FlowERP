namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public static class FinanceGroup
{
    public const string Currency = "CZK";

    public static List<Tenant> Visible(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var current = Fin.Current(db, ctx);
        var tenants = FinanceBank.GroupTenants(db, current);
        if (tenants.Count < 2) return new List<Tenant>();
        var user = TenantContext.UserOf(ctx);
        if (user == null || TenantContext.IsTechnical(user)) return new List<Tenant>();
        var owner = new HashSet<Guid>(TenantContext.ActiveMemberships(db, user).Where(m => m.Tenant != null && m.Role?.Code == TenantRole.OWNER.Code).Select(m => m.Tenant.Id));
        return tenants.All(t => owner.Contains(t.Id)) ? tenants : new List<Tenant>();
    }

    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx) => Visible(db, ctx).Count >= 2;

    public sealed class Model
    {
        public List<Tenant> Tenants = new List<Tenant>();
        public List<DateTime> Months = new List<DateTime>();

        public Dictionary<(string, DateTime), decimal> Pnl = new Dictionary<(string, DateTime), decimal>();

        public Dictionary<DateTime, decimal> Internal = new Dictionary<DateTime, decimal>();

        public Dictionary<(Guid, DateTime), decimal> CompanyResult = new Dictionary<(Guid, DateTime), decimal>();

        public Dictionary<Guid, (int Count, decimal Amount)> BankWithoutDocument = new Dictionary<Guid, (int, decimal)>();

        public Dictionary<(string, DateTime), decimal> Cash = new Dictionary<(string, DateTime), decimal>();
        public int Movements;

        public List<Between> Between = new List<Between>();
    }

    public sealed class Between
    {
        public Tenant Issuer, Receiver;
        public DateTime Month;
        public int Issued, Received;
        public decimal IssuedAmount, ReceivedAmount;
        public int NoSupplierInvoice, NoIssuedInvoice, OtherAmount, OtherMonth;
        public bool Matches => NoSupplierInvoice + NoIssuedInvoice + OtherAmount + OtherMonth == 0;
    }

    public static Guid? CompanyOf(FinanceBreakdown.Row r)
    {
        if (Guid.TryParse(r.PartyKey, out var g)) return g;
        if (r.Item.StartsWith("s:"))
        {
            var bar = r.Item.IndexOf('|');
            if (bar > 2 && Guid.TryParse(r.Item.Substring(2, bar - 2), out var s)) return s;
        }
        return null;
    }

    public static Model Build(AppDatabase db, List<Tenant> tenants, DateTime from, DateTime to)
    {
        var model = new Model { Tenants = tenants };
        (from, to, var months) = Fin.ReportMonths(from, to);
        if (months.Count == 0 || tenants.Count == 0) return model;
        model.Months = months;
        var ids = FinanceBank.GroupIds(db, tenants);
        var rates = new FinanceRates.Table(db, Currency);
        foreach (var tenant in tenants)
        {
            var code = Fin.BaseCode(db, tenant);
            decimal Czk(decimal v, DateTime m) => code == Currency ? v : rates.ToBase(v, code, m);

            var result = FinanceResult.Of(db, tenant, from, to);

            var partyIds = result.Months.SelectMany(m => m.ByCompany.Keys.Select(k => k.Company)).Distinct().ToList();
            var internalCompanies = partyIds.Count == 0 ? new HashSet<Guid>() : new HashSet<Guid>(db.CompanySet.Where(c => partyIds.Contains(c.Id)).Select(c => new { c.Id, c.IdentificationNumber }).ToList()
                .Where(c => ids.Contains(Fin.Digits(c.IdentificationNumber))).Select(c => c.Id));
            foreach (var m in result.Months.Where(m => m.Month >= from && m.Month <= to))
            {
                decimal own = 0m, inner = 0m;
                foreach (var kv in m.Actual)
                {
                    var line = kv.Key;
                    var revenue = line.StartsWith(FinanceResult.RevenuePrefix, StringComparison.Ordinal);
                    if (!revenue && line != FinanceResult.Wages && !line.StartsWith(FinanceResult.CostPrefix, StringComparison.Ordinal)) continue;
                    var between = m.ByCompany.Where(x => x.Key.Line == line && internalCompanies.Contains(x.Key.Company)).Sum(x => x.Value);
                    var outside = Czk(kv.Value - between, m.Month);
                    var key = revenue || line == FinanceResult.Wages ? line
                        : FinanceResult.CostPrefix + (result.CategoryNames.TryGetValue(line, out var name) ? name : "");
                    Fin.Add(model.Pnl, (key, m.Month), outside);
                    own += revenue ? outside : -outside;
                    inner += Czk(revenue ? between : -between, m.Month);
                }
                Fin.Add(model.CompanyResult, (tenant.Id, m.Month), own);
                Fin.Add(model.Internal, m.Month, inner);
            }

            var bank = FinanceResultUi.BankWithoutDocument(db, tenant, from, to);
            if (bank.Count > 0) model.BankWithoutDocument[tenant.Id] = (bank.Values.Sum(v => v.Count), bank.Sum(kv => Czk(kv.Value.Amount, kv.Key)));
            var hi = to.AddMonths(1);
            foreach (var m in FinanceBank.MovementsAround(db, tenant, from, to).Where(m => m.Month >= from && m.Month <= to))
            {
                if (m.Date >= from && m.Date < hi) model.Movements++;
                Fin.Add(model.Cash, (m.Class, m.Month), Czk(m.AmountBase, m.Month));
            }
        }
        model.Between = BetweenOf(db, tenants, from, to, rates);
        return model;
    }

    private sealed class Document
    {
        public Guid Other;
        public bool Issued;
        public DateTime Month;
        public string Currency = "";
        public decimal Amount, Czk;
        public HashSet<string> Keys = new HashSet<string>();

        public bool SameAmount(Document d) => Math.Abs((Currency == d.Currency ? Amount - d.Amount : Czk - d.Czk)) < 1m;
    }

    private static HashSet<string> KeysOf(params string[] numbers) =>
        new HashSet<string>(numbers.SelectMany(n => new[] { Fin.Alnum(n), Fin.Digits(n).TrimStart('0') }).Where(k => k.Length >= 3));

    private static List<Document> DocumentsOf(AppDatabase db, Tenant tenant, Dictionary<string, Guid> byIco, DateTime from, DateTime to, FinanceRates.Table rates)
    {
        var others = Scope.OfTenant(db, tenant, db.CompanySet).Select(c => new { c.Id, c.IdentificationNumber }).ToList()
            .Where(c => byIco.TryGetValue(Fin.Digits(c.IdentificationNumber), out var other) && other != tenant.Id)
            .ToDictionary(c => c.Id, c => byIco[Fin.Digits(c.IdentificationNumber)]);
        if (others.Count == 0) return new List<Document>();
        var companies = others.Keys.ToList();
        var rows = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
            .Where(e => e.Scenario == null && e.Month >= from && e.Month <= to && companies.Contains(e.Company.Id) && (e.OutgoingInvoice != null || e.IncomingInvoice != null))
            .Select(e => new
            {
                e.SourceKey, e.Month, e.Amount, e.AmountBase, Currency = e.Currency.Code, Company = e.Company.Id, Issued = e.OutgoingInvoice != null,
                Number = e.OutgoingInvoice.Number, SupplierNumber = e.IncomingInvoice.SupplierNumber, OwnNumber = e.IncomingInvoice.Number, Symbol = e.IncomingInvoice.VariableSymbol,
            }).ToList();

        var noteIds = rows.Where(r => r.SourceKey.StartsWith("cn:", StringComparison.Ordinal)).Select(r => Guid.Parse(r.SourceKey.Split(':')[1])).Distinct().ToList();
        var notes = noteIds.Count == 0 ? new Dictionary<string, string>()
            : Scope.OfTenant(db, tenant, db.CreditNoteSet).Where(n => noteIds.Contains(n.Id)).Select(n => new { n.Id, n.Number }).ToList().ToDictionary(n => "cn:" + n.Id, n => n.Number);
        var code = Fin.BaseCode(db, tenant);

        return rows.GroupBy(r => string.Join(":", r.SourceKey.Split(':').Take(2))).Select(g =>
        {
            var r = g.First();
            var sum = g.Sum(x => x.AmountBase);
            return new Document
            {
                Other = others[r.Company], Issued = r.Issued, Month = r.Month, Currency = (r.Currency ?? code).Trim().ToUpperInvariant(), Amount = g.Sum(x => x.Amount),
                Czk = code == Currency ? sum : rates.ToBase(sum, code, r.Month),
                Keys = !r.Issued ? KeysOf(string.IsNullOrWhiteSpace(r.SupplierNumber) ? r.OwnNumber : r.SupplierNumber, r.Symbol) : KeysOf(notes.TryGetValue(g.Key, out var note) ? note : r.Number),
            };
        }).Where(d => Math.Abs(d.Amount) >= 0.5m).ToList();
    }

    private static List<Between> BetweenOf(AppDatabase db, List<Tenant> tenants, DateTime from, DateTime to, FinanceRates.Table rates)
    {
        var byIco = tenants.Select(t => (t.Id, Ico: Fin.Digits(TenantSettings.Of(db, t, warn: false)?.IdentificationNumber))).Where(x => x.Ico.Length >= 6)
            .GroupBy(x => x.Ico).ToDictionary(g => g.Key, g => g.First().Id);
        var documents = tenants.ToDictionary(t => t.Id, t => DocumentsOf(db, t, byIco, from.AddMonths(-2), to.AddMonths(1), rates));
        var result = new List<Between>();
        foreach (var issuer in tenants)
            foreach (var receiver in tenants.Where(t => t.Id != issuer.Id))
            {
                var issued = documents[issuer.Id].Where(d => d.Issued && d.Other == receiver.Id).OrderBy(d => d.Month).ToList();
                var received = documents[receiver.Id].Where(d => !d.Issued && d.Other == issuer.Id).OrderBy(d => d.Month).ToList();
                var byMonth = new Dictionary<DateTime, Between>();
                Between At(DateTime m) => byMonth.TryGetValue(m, out var b) ? b : byMonth[m] = new Between { Issuer = issuer, Receiver = receiver, Month = m };
                foreach (var d in issued) { At(d.Month).Issued++; At(d.Month).IssuedAmount += d.Czk; }
                foreach (var d in received) { At(d.Month).Received++; At(d.Month).ReceivedAmount += d.Czk; }
                var open = new List<Document>();
                foreach (var d in issued)
                {
                    var other = received.Where(r => r.Keys.Overlaps(d.Keys)).OrderBy(r => r.SameAmount(d) ? 0 : 1).ThenBy(r => r.Month == d.Month ? 0 : 1).FirstOrDefault();
                    if (other == null) { open.Add(d); continue; }
                    received.Remove(other);
                    if (!other.SameAmount(d)) At(d.Month).OtherAmount++;
                    if (other.Month != d.Month) { At(d.Month).OtherMonth++; At(other.Month).OtherMonth++; }
                }
                foreach (var d in open)
                {
                    var other = received.FirstOrDefault(r => r.Month == d.Month && r.SameAmount(d));
                    if (other == null) At(d.Month).NoSupplierInvoice++;
                    else received.Remove(other);
                }
                foreach (var d in received) At(d.Month).NoIssuedInvoice++;
                result.AddRange(byMonth.Values.Where(b => !b.Matches && b.Month >= from && b.Month <= to).OrderBy(b => b.Month));
            }
        return result;
    }

    public sealed class Report
    {
        public bool HasGroup;
        public List<Tenant> Tenants = new List<Tenant>();
        public Model Model;
        public bool Ok => Model != null;
        public bool HasMovements => Model != null && Model.Movements > 0;
    }

    public static Report ReportOf(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var current = Fin.Current(db, ctx);
        return FinanceQuery.Cached(db, "group:" + current?.Id, () =>
        {
            var report = new Report { HasGroup = FinanceBank.GroupOf(db, current).Length > 0 };
            if (!report.HasGroup) return report;
            report.Tenants = Visible(db, ctx);
            if (report.Tenants.Count >= 2) report.Model = Build(db, report.Tenants, Fin.Start, Fin.ThisMonth);
            return report;
        });
    }

    public static string Title(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var report = ReportOf(db, ctx);
        return report.Ok ? string.Format(App.Translations.FinGrTitle, string.Join(" + ", report.Tenants.Select(t => t.Name ?? t.Code))) : "";
    }

    public static string BankWithoutDocumentText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var report = ReportOf(db, ctx);
        if (!report.Ok) return "";
        var bank = report.Model.BankWithoutDocument;
        var parts = report.Tenants.Where(t => bank.ContainsKey(t.Id))
            .Select(t => string.Format(App.Translations.FinGrBankWithoutDocumentCompany, t.Name ?? t.Code, Fin.N0(bank[t.Id].Amount), Fin.CurrencyText(Currency), bank[t.Id].Count)).ToList();
        return parts.Count == 0 ? "" : string.Format(App.Translations.FinGrBankWithoutDocument, string.Join("; ", parts));
    }

    public static string PnlHtml(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var report = ReportOf(db, ctx);
        if (!report.Ok) return "";
        var model = report.Model;
        var months = model.Months;
        var sb = new StringBuilder();
        FinanceBank.Head(sb, months, "");
        var keys = model.Pnl.Keys.Select(k => k.Item1).Distinct().ToList();
        var noLabels = new FinanceResult.Model();

        var revenue = keys.Where(k => k.StartsWith(FinanceResult.RevenuePrefix, StringComparison.Ordinal))
            .OrderBy(k => k.EndsWith(":" + FinanceResult.NoKind) ? 1 : 0).ThenBy(k => FinanceResultUi.Label(noLabels, k), StringComparer.CurrentCulture).ToList();
        var costs = keys.Where(k => k.StartsWith(FinanceResult.CostPrefix, StringComparison.Ordinal))
            .OrderBy(k => k == FinanceResult.CostPrefix ? 1 : 0).ThenBy(k => k, StringComparer.CurrentCulture).ToList();
        decimal Revenue(DateTime m) => revenue.Sum(k => Fin.Get(model.Pnl, (k, m)));
        decimal Costs(DateTime m) => Fin.Get(model.Pnl, (FinanceResult.Wages, m)) + costs.Sum(k => Fin.Get(model.Pnl, (k, m)));
        foreach (var k in revenue)
            FinanceBank.Line(sb, months, FinanceResultUi.Label(noLabels, k), m => Fin.Get(model.Pnl, (k, m)), "", "l ind");
        FinanceBank.Line(sb, months, App.Translations.FinBdRevenue, Revenue, "sum");
        FinanceBank.Line(sb, months, App.Translations.MresWages, m => -Fin.Get(model.Pnl, (FinanceResult.Wages, m)), "", "l ind");
        foreach (var k in costs)
        {
            var name = k.Substring(FinanceResult.CostPrefix.Length);
            FinanceBank.Line(sb, months, name.Length > 0 ? name : App.Translations.MsgFinNotClassified, m => -Fin.Get(model.Pnl, (k, m)), "", "l ind");
        }
        FinanceBank.Line(sb, months, App.Translations.FinBdCosts, m => -Costs(m), "sum");
        FinanceBank.Line(sb, months, App.Translations.FinBdResult, m => Revenue(m) - Costs(m), "sum");
        FinanceBank.Line(sb, months, App.Translations.FinGrInternal, m => Fin.Get(model.Internal, m), "", "l small");
        sb.Append("</table></div>");
        return sb.ToString();
    }

    public static string ByCompanyHtml(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var report = ReportOf(db, ctx);
        if (!report.Ok) return "";
        var model = report.Model;
        var sb = new StringBuilder();
        FinanceBank.Head(sb, model.Months, App.Translations.FinGrCompany);
        foreach (var t in report.Tenants)
            FinanceBank.Line(sb, model.Months, t.Name ?? t.Code, m => Fin.Get(model.CompanyResult, (t.Id, m)));
        sb.Append("</table></div>");
        return sb.ToString();
    }

    public static bool HasBetween(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var report = ReportOf(db, ctx);
        return report.Ok && report.Model.Between.Count > 0;
    }

    public static string BetweenHtml(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!HasBetween(db, ctx)) return "";
        var t = App.Translations;
        static string Name(Tenant x) => x.Name ?? x.Code ?? "";
        static string Cell(decimal v) => $"<td class=\"{(v < 0m ? "neg" : "")}\">{Fin.N0(v)}</td>";
        var sb = new StringBuilder("<div class=\"fbkwrap\"><table class=\"fbk between\"><tr>");
        sb.Append("<th class=\"l\">").Append(Fin.H(t.FinGrBetweenPair)).Append("</th><th class=\"l\">").Append(Fin.H(t.FinGrBetweenMonth)).Append("</th>");
        foreach (var head in new[] { t.FinGrBetweenIssuedCount, t.FinGrBetweenIssued, t.FinGrBetweenReceivedCount, t.FinGrBetweenReceived, t.FinGrBetweenDifference })
            sb.Append("<th>").Append(Fin.H(head)).Append("</th>");
        sb.Append("<th class=\"l\">").Append(Fin.H(t.FinGrBetweenWhat)).Append("</th></tr>");
        foreach (var b in ReportOf(db, ctx).Model.Between)
        {
            var what = new List<string>();
            if (b.NoSupplierInvoice > 0) what.Add(string.Format(t.FinGrNoSupplierInvoice, Name(b.Receiver), b.NoSupplierInvoice));
            if (b.NoIssuedInvoice > 0) what.Add(string.Format(t.FinGrNoIssuedInvoice, Name(b.Issuer), b.NoIssuedInvoice));
            if (b.OtherAmount > 0) what.Add(string.Format(t.FinGrOtherAmount, b.OtherAmount));
            if (b.OtherMonth > 0) what.Add(string.Format(t.FinGrOtherMonth, b.OtherMonth));
            sb.Append("<tr><td class=\"l\">").Append(Fin.H(string.Format(t.FinGrBetweenPairOf, Name(b.Issuer), Name(b.Receiver)))).Append("</td><td class=\"l\">").Append(Fin.H(Fin.MonthYear(b.Month))).Append("</td>")
                .Append($"<td>{b.Issued}</td>").Append(Cell(b.IssuedAmount)).Append($"<td>{b.Received}</td>").Append(Cell(b.ReceivedAmount)).Append(Cell(b.IssuedAmount - b.ReceivedAmount))
                .Append("<td class=\"l\">").Append(Fin.H(string.Join("; ", what))).Append("</td></tr>");
        }
        sb.Append("</table></div>");
        return sb.ToString();
    }

    public static string CashHtml(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var report = ReportOf(db, ctx);
        if (!report.HasMovements) return "";
        var model = report.Model;
        var months = model.Months;
        var sb = new StringBuilder();
        FinanceBank.Head(sb, months, "");
        foreach (var cls in FinanceBank.Operating)
            FinanceBank.Line(sb, months, FinanceBank.ClassName(cls), m => Fin.Get(model.Cash, (cls, m)), "", "l ind");
        FinanceBank.Line(sb, months, App.Translations.FinGrOperating, m => FinanceBank.Operating.Sum(c => Fin.Get(model.Cash, (c, m))), "sum");
        foreach (var cls in new[] { FinanceBank.Vat, FinanceBank.Tax, FinanceBank.Owner })
            FinanceBank.Line(sb, months, FinanceBank.ClassName(cls), m => Fin.Get(model.Cash, (cls, m)), "", "l ind");
        FinanceBank.Line(sb, months, App.Translations.FinGrInternalCash, m => Fin.Get(model.Cash, (FinanceBank.Internal, m)), "", "l small");
        FinanceBank.Line(sb, months, App.Translations.FinGrFxDiff, m => Fin.Get(model.Cash, (FinanceBank.Fx, m)) + Fin.Get(model.Cash, (FinanceBank.Own, m)), "", "l small");
        sb.Append("</table></div>");
        return sb.ToString();
    }

    public static string BalanceHtml(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var report = ReportOf(db, ctx);
        return report.HasMovements ? FinanceBalance.GroupHtml(db, report.Tenants, report.Model.Months) : "";
    }
}
