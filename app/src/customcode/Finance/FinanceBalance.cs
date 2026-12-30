namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

public static class FinanceBalance
{
    public const string OwnerCategory = "OWNER";

    public static bool IsOwner(FinanceItem item) =>
        FinanceLedger.EstimateOnly(item) && string.Equals((item.CostCategory?.Code ?? "").Trim(), OwnerCategory, StringComparison.OrdinalIgnoreCase);

    public static decimal Take<T>(Dictionary<T, decimal> left, IEnumerable<T> docs, Func<T, decimal> amount, decimal want)
    {
        var list = docs.ToList();
        decimal Left(T d) => left.TryGetValue(d, out var x) ? x : amount(d);

        var take = Math.Max(0m, Math.Min(list.Sum(Left), want));
        var need = take;
        foreach (var d in list.Where(d => Left(d) < 0m).ToList()) { need -= Left(d); left[d] = 0m; }
        foreach (var d in list.Where(d => Left(d) > 0m).ToList())
        {
            if (need <= 0m) break;
            var t = Math.Min(Left(d), need);
            left[d] = Left(d) - t;
            need -= t;
        }
        return take;
    }

    public static string KnownMerchant(string text)
    {
        var m = FinanceBank.Merchant(text, "", "", "");
        return m.Category != FinanceBank.CatOther && m.Category != FinanceBank.CatFees ? m.Key : "";
    }

    public static string OwnerKindOf(FinanceItem item) =>
        FinanceBank.OwnerKind(item.Kind == FinanceEntryKind.REVENUE ? 1m : -1m, (item.Name ?? "") + " " + (item.Note ?? ""));

    public sealed class Account
    {
        public string Key = "", Name = "", Currency = "";
        public bool Written;
        public Dictionary<DateTime, decimal> End = new Dictionary<DateTime, decimal>(), EndBase = new Dictionary<DateTime, decimal>();
    }

    public sealed class Model
    {
        public string Currency = "CZK";
        public DateTime Now;
        public List<DateTime> Months = new List<DateTime>();
        public bool HasBalance;
        public DateTime OpeningDate;
        public decimal Opening;
        public DateTime ExpectedTo;

        public FinancePosition Position;
        public Dictionary<DateTime, decimal> Real = new Dictionary<DateTime, decimal>();

        public DateTime AsOf;
        public List<Account> Accounts = new List<Account>();

        public List<string> MissingRates = new List<string>();

        public Dictionary<(string, DateTime), decimal> OwnerActual = new Dictionary<(string, DateTime), decimal>(), OwnerPlan = new Dictionary<(string, DateTime), decimal>();
    }

    private static readonly FinanceCache<Model> Models = new FinanceCache<Model>();

    public static Model Cached(AppDatabase db, Tenant tenant, IList<DateTime> months)
    {

        var position = FinancePosition.Of(db, tenant, FinanceQuery.Realistic(db, tenant));
        return Models.Get(tenant, $"{Clock.Today:yyyyMMdd}|{string.Join(",", months.Select(m => m.ToString("yyyyMM", CultureInfo.InvariantCulture)))}|{position.Key}", () => Build(db, tenant, months, position));
    }

    public static Model Build(AppDatabase db, Tenant tenant, IList<DateTime> monthList, FinancePosition position)
    {
        var today = Clock.Today;
        var now = Fin.ThisMonth;
        var model = new Model { Now = now, Currency = Fin.BaseCode(db, tenant) };
        model.Months = monthList.Select(Fin.MonthOf).Distinct().OrderBy(m => m).ToList();
        if (model.Months.Count == 0) return model;
        var rates = new FinanceRates.Table(db, model.Currency);
        var settings = Fin.SettingsOf(db, tenant);
        var first = model.Months[0];

        model.ExpectedTo = Fin.MonthOf(position.AheadTo);
        if (model.ExpectedTo < now) model.ExpectedTo = now;

        foreach (var o in FinanceBank.OwnerFlows(db, tenant, first < now ? first : now, model.ExpectedTo)) Fin.Add(model.OwnerActual, (o.Kind, o.Month), o.Amount);

        var paidLeft = FinanceBank.OwnerKinds.ToDictionary(k => k, k => model.OwnerActual.TryGetValue((k, now), out var a) ? a : 0m);
        foreach (var item in Scope.OfTenant(db, tenant, db.FinanceItemSet).Where(i => i.Scenario == null && i.EstimateOnly).ToList().Where(IsOwner))
        {
            var kind = OwnerKindOf(item);
            var sign = item.Kind == FinanceEntryKind.REVENUE ? 1m : -1m;
            foreach (var m in FinanceLedger.Occurrences(item, now.AddMonths(-1), model.ExpectedTo))
            {
                var cash = FinanceLedger.CashDateOf(item, m, settings).Date;
                var month = Fin.MonthOf(cash);
                if (month < now || month > model.ExpectedTo) continue;
                var amount = sign * Math.Abs(rates.ToBase(item.Amount, item.Currency?.Code ?? model.Currency, m));
                if (month == now)
                {

                    var paid = Math.Sign(paidLeft[kind]) == Math.Sign(amount) ? Math.Min(Math.Abs(paidLeft[kind]), Math.Abs(amount)) : 0m;
                    paidLeft[kind] -= Math.Sign(amount) * paid;
                    var rest = Math.Abs(amount) - paid;
                    if (rest < 0.5m) continue;
                    amount = sign * rest;
                }
                Fin.Add(model.OwnerPlan, (kind, month), amount);
            }
        }

        model.HasBalance = position.HasBalance;
        model.OpeningDate = position.OpeningDate;
        model.Opening = position.Opening;
        model.Position = position;
        Real(db, tenant, model, rates, today);
        model.MissingRates = rates.Missing.OrderBy(c => c).ToList();
        return model;
    }

    private static (decimal Expected, decimal Shortfall)? ExpectedOf(Model model, DateTime month)
    {
        var position = model.Position;
        if (position == null || !position.HasBalance || month < model.Now || month > model.ExpectedTo) return null;
        var missing = Math.Max(0m, -position.Expected.Lowest(position.Today, Fin.EndOf(month)).Balance);
        return (Fin.R2(position.Expected.BalanceAt(Fin.EndOf(month))), Fin.R2(missing));
    }

    private static decimal? Expected(Model model, DateTime month) => ExpectedOf(model, month)?.Expected;

    private static decimal? Shortfall(Model model, DateTime month) => ExpectedOf(model, month)?.Shortfall;

    private static void Real(AppDatabase db, Tenant tenant, Model model, FinanceRates.Table rates, DateTime today)
    {
        var months = model.Months.Where(m => m <= model.Now).ToList();
        var nowShown = months.Contains(model.Now);
        if (!nowShown) months.Add(model.Now);

        var keyOf = CashBalances.KeyerOf(db, tenant);
        var balances = Scope.OfTenant(db, tenant, db.CashBalanceSet)
            .Select(b => new { b.Account, b.Date, b.Amount, Code = b.Currency.Code, b.DateCreated, b.Id, BankAccount = (Guid?)b.BankAccount.Id }).ToList()
            .Select(b => new { Key = keyOf(b.BankAccount, b.Account), b.Account, Date = b.Date.Date, b.Amount, b.Code, b.DateCreated, b.Id }).ToList();
        var low = (model.Months[0] < model.Now ? model.Months[0] : model.Now).AddDays(-1);
        if (balances.Count > 0 && balances.Min(b => b.Date) < low) low = balances.Min(b => b.Date);
        var movements = Scope.OfTenant(db, tenant, db.BankMovementSet).Where(m => m.Date > low)
            .Select(m => new { m.Date, m.Account, m.Amount, Code = m.Currency.Code }).ToList()
            .Select(m => new { Date = m.Date.Date, Key = keyOf(null, m.Account), m.Account, m.Amount, m.Code }).ToList();
        foreach (var key in balances.Select(b => b.Key).Union(movements.Select(m => m.Key)).Distinct())
        {
            var written = balances.Where(b => b.Key == key).GroupBy(b => b.Date).Select(g => g.OrderByDescending(b => b.DateCreated).ThenByDescending(b => b.Id).First()).OrderBy(b => b.Date).ToList();
            var own = movements.Where(m => m.Key == key).ToList();
            var code = (written.Select(b => b.Code).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? own.Select(m => m.Code).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? model.Currency).Trim().ToUpperInvariant();
            var account = new Account
            {
                Key = key,
                Currency = code,
                Written = written.Count > 0,
                Name = (own.Select(m => m.Account).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? written.Select(b => b.Account).FirstOrDefault() ?? key).Trim(),
            };
            model.Accounts.Add(account);
            if (!account.Written) continue;
            foreach (var m in months)
            {
                var end = m < model.Now ? Fin.EndOf(m) : today;

                var anchor = written.LastOrDefault(b => b.Date <= end) ?? written.First();
                var v = anchor.Amount + own.Where(x => x.Date > anchor.Date && x.Date <= end).Sum(x => x.Amount) - own.Where(x => x.Date > end && x.Date <= anchor.Date).Sum(x => x.Amount);
                var vBase = rates.ToBase(v, code, end);
                if (m == model.Now)
                {
                    var last = new[] { written.Max(b => b.Date) }.Concat(own.Where(x => x.Date <= today).Select(x => x.Date)).Max();
                    if (last > model.AsOf) model.AsOf = last;
                }
                if (m == model.Now && !nowShown) continue;
                account.End[m] = Fin.R2(v);
                account.EndBase[m] = vBase;
                Fin.Add(model.Real, m, vBase);
            }
        }

        var orderOf = CashBalances.OrderOf(db, tenant);
        model.Accounts = CashBalances.InOrder(model.Accounts, a => orderOf(a.Key, a.Name).Default, a => orderOf(a.Key, a.Name).Label, a => a.Currency, a => a.Key).ToList();
        model.HasBalance = model.Accounts.Any(a => a.Written);
    }

    private const string Styles = "<style>.fbd tr.baldiff td{font-weight:700;background:var(--jv-color-warning-lightest);color:var(--jv-color-warning-tintText)}.fbd tr.baldiff td.neg{color:var(--jv-color-danger-darkest)}"
        + ".fbd tr.bal td{font-weight:600}.fbd td.balx{color:var(--jv-surface-primary-secondaryText)}.fbd tr.balsub td{color:var(--jv-surface-primary-secondaryText);padding-top:10px}</style>";

    private static string Amount(decimal? v, string cls = "", string title = "")
    {
        if (v == null) return "<td class=\"balx\"></td>";
        var c = (cls + (v.Value < 0m ? " neg" : "")).Trim();
        return $"<td class=\"{c}\"{(title.Length > 0 ? " title=\"" + Fin.H(title) + "\"" : "")}>{(Math.Round(v.Value, 0) == 0m ? "0" : Fin.N0(v.Value))}</td>";
    }

    private static void Head(StringBuilder sb, IEnumerable<DateTime> months)
    {
        sb.Append("<div class=\"fbdwrap\"><table class=\"fbd\"><tr><th class=\"l\"></th>");

        foreach (var m in months) sb.Append(m == Fin.ThisMonth ? "<th class=\"cur\">" : "<th>").Append(Fin.H(Fin.MonthHead(m))).Append("</th>");
        sb.Append("</tr>");
    }

    private static void Row(StringBuilder sb, IList<DateTime> months, string label, Func<DateTime, decimal?> value, string rowCls = "", Func<DateTime, string> cellCls = null, Func<DateTime, string> title = null, string labelCls = "l")
    {
        sb.Append($"<tr class=\"{rowCls}\"><td class=\"{labelCls}\">").Append(Fin.H(label)).Append("</td>");
        foreach (var m in months) sb.Append(Amount(value(m), cellCls?.Invoke(m) ?? "", title?.Invoke(m) ?? ""));
        sb.Append("</tr>");
    }

    public static string Html(AppDatabase db, Tenant tenant, IList<DateTime> months, bool withOwners, bool withReal = true)
    {
        try
        {
            var model = Cached(db, tenant, months);
            if (model.Months.Count == 0) return "";
            var sb = new StringBuilder(FinanceBreakdown.Css).Append(Styles);
            if (withOwners) Owners(sb, model);
            Balance(sb, model, withReal);
            return sb.ToString();
        }
        catch (Exception ex)
        {
            App.Log.Error("[Finance] balance of " + (tenant?.Code ?? "default") + " failed", ex);
            return "";
        }
    }

    private static void Owners(StringBuilder sb, Model model)
    {
        var months = model.Months;
        if (!model.OwnerActual.Keys.Concat(model.OwnerPlan.Keys).Any(k => months.Contains(k.Item2))) return;
        sb.Append("<div class=\"fbdh\">").Append(Fin.H(App.Translations.FinOwTitle)).Append("</div>");
        sb.Append("<div class=\"fbdnote\">").Append(Fin.H(App.Translations.FinOwNote)).Append("</div>");
        sb.Append("<div class=\"fbdwrap\"><table class=\"fbd\"><tr><th class=\"l\"></th>");
        foreach (var m in months) sb.Append("<th>").Append(Fin.H(Fin.MonthHead(m))).Append("</th>");
        sb.Append("<th>").Append(Fin.H(App.Translations.FinBdTotal)).Append("</th></tr>");
        void Line(string label, Func<string, bool> kinds, string cls)
        {
            sb.Append($"<tr class=\"{cls}\"><td class=\"l\">").Append(Fin.H(label)).Append("</td>");
            decimal total = 0m;
            foreach (var m in months)
            {
                var actual = FinanceBank.OwnerKinds.Where(kinds).Sum(k => Fin.Get(model.OwnerActual, (k, m)));
                var plan = FinanceBank.OwnerKinds.Where(kinds).Sum(k => Fin.Get(model.OwnerPlan, (k, m)));
                total += actual + plan;
                var v = actual + plan;
                var title = plan != 0m ? string.Format(App.Translations.FinBdExpectedTip, Fin.N0(actual), Fin.N0(plan)) : "";
                sb.Append(Math.Round(v, 0) == 0m ? "<td>–</td>" : Amount(v, plan != 0m ? "exp" : "", title));
            }
            sb.Append(Math.Round(total, 0) == 0m ? "<td>–</td>" : Amount(total)).Append("</tr>");
        }
        Line(App.Translations.FinOwDeposits, k => k == FinanceBank.OwnerDeposit, "");
        Line(App.Translations.FinOwRepayments, k => k == FinanceBank.OwnerRepayment, "");
        Line(App.Translations.FinOwInterest, k => k == FinanceBank.OwnerInterest, "");
        Line(App.Translations.FinBdTotal, k => true, "sum");
        sb.Append("</table></div>");
    }

    private static void Balance(StringBuilder sb, Model model, bool withReal)
    {
        var months = model.Months;
        sb.Append("<div class=\"fbdh\">").Append(Fin.H(App.Translations.FinBalTitle)).Append("</div>");
        if (!model.HasBalance)
        {
            sb.Append("<div class=\"fbdnote warn\">").Append(Fin.H(App.Translations.FinBalNoBalance)).Append("</div>");
            return;
        }
        sb.Append("<div class=\"fbdnote\">").Append(Fin.H(string.Format(withReal ? App.Translations.FinBalNote : App.Translations.FinBalNoteExpected, Fin.CurrencyText(model.Currency), Fin.Date(model.AsOf), Fin.MonthYear(model.ExpectedTo)))).Append("</div>");
        Head(sb, months);
        decimal? Real(DateTime m) => model.Real.TryGetValue(m, out var v) ? v : (decimal?)null;
        if (withReal) Row(sb, months, App.Translations.FinBalReal, Real, "bal");
        Row(sb, months, App.Translations.FinBalExpected, m => Expected(model, m), "bal", m => "exp");
        if (months.Any(m => Shortfall(model, m) >= 0.5m))
            Row(sb, months, App.Translations.FinBalShort, m => Shortfall(model, m), "baldiff");

        if (model.Accounts.Count > 0)
        {
            sb.Append($"<tr class=\"balsub\"><td class=\"l\" colspan=\"{months.Count + 1}\">").Append(Fin.H(string.Format(App.Translations.FinBalAccounts, model.Accounts.Count))).Append("</td></tr>");
            foreach (var a in model.Accounts)
            {

                var foreign = a.Currency != model.Currency;
                var label = foreign ? string.Format(App.Translations.FinBalInBase, a.Name, a.Currency, Fin.CurrencyText(model.Currency)) : a.Name + " (" + Fin.CurrencyText(a.Currency) + ")";
                if (!a.Written) label = string.Format(App.Translations.FinBalNoWritten, label);
                Row(sb, months, label, m => a.EndBase.TryGetValue(m, out var v) ? v : (decimal?)null, "",
                    null, m => foreign && a.End.TryGetValue(m, out var o) ? Fin.Money2(o, a.Currency) : "");
            }
        }
        sb.Append("</table></div>");
        if (model.MissingRates.Count > 0)
            sb.Append("<div class=\"fbdnote warn\">").Append(Fin.H(string.Format(App.Translations.FinBalNoRate, string.Join(", ", model.MissingRates)))).Append("</div>");
    }

    public static string GroupHtml(AppDatabase db, List<Tenant> tenants, IList<DateTime> months)
    {
        try
        {
            if (months.Count == 0 || tenants.Count == 0) return "";
            var rates = new FinanceRates.Table(db, FinanceGroup.Currency);
            var models = tenants.Select(t => (Tenant: t, Model: Cached(db, t, months))).ToList();
            decimal Czk(Model m, decimal v, DateTime month) => m.Currency == FinanceGroup.Currency ? v : rates.ToBase(v, m.Currency, month < m.Now ? Fin.EndOf(month) : Clock.Today);
            decimal? Sum(Func<Model, DateTime, decimal?> pick, DateTime month)
            {
                var parts = models.Where(x => pick(x.Model, month).HasValue).ToList();
                return parts.Count == 0 ? (decimal?)null : parts.Sum(x => Czk(x.Model, pick(x.Model, month).Value, month));
            }
            decimal? RealOf(Model m, DateTime month) => m.Real.TryGetValue(month, out var v) ? v : (decimal?)null;
            var sb = new StringBuilder(FinanceBreakdown.Css).Append(Styles);
            sb.Append("<div class=\"fbdh\">").Append(Fin.H(App.Translations.FinBalTitle)).Append("</div>");
            sb.Append("<div class=\"fbdnote\">").Append(Fin.H(App.Translations.FinBalGroupNote)).Append("</div>");
            Head(sb, months);
            Row(sb, months, App.Translations.FinBalReal, m => Sum(RealOf, m), "bal");
            Row(sb, months, App.Translations.FinBalExpected, m => Sum(Expected, m), "bal", m => "exp");

            bool Misses(Model x) => months.Any(m => Shortfall(x, m) >= 0.5m);
            if (models.Any(x => Misses(x.Model)))
                Row(sb, months, App.Translations.FinBalShort, m => Sum(Shortfall, m), "baldiff");

            sb.Append($"<tr class=\"balsub\"><td class=\"l\" colspan=\"{months.Count + 1}\">").Append(Fin.H(App.Translations.FinBalByCompany)).Append("</td></tr>");
            foreach (var (t, m) in models)
            {
                var name = t.Name ?? t.Code ?? "";
                if (!m.HasBalance) { sb.Append($"<tr><td class=\"l\" colspan=\"{months.Count + 1}\">").Append(Fin.H(name + ": " + App.Translations.FinBalNoBalance)).Append("</td></tr>"); continue; }
                Row(sb, months, name + ": " + App.Translations.FinBalRealShort, x => m.Real.TryGetValue(x, out var v) ? Czk(m, v, x) : (decimal?)null);
                Row(sb, months, name + ": " + App.Translations.FinBalExpectedShort, x => Expected(m, x) is decimal v ? Czk(m, v, x) : (decimal?)null, "", x => "exp");
                if (Misses(m))
                    Row(sb, months, name + ": " + App.Translations.FinBalShort, x => Shortfall(m, x) is decimal v ? Czk(m, v, x) : (decimal?)null, "baldiff");
            }
            sb.Append("</table></div>");
            return sb.ToString();
        }
        catch (Exception ex)
        {
            App.Log.Error("[Finance] balance of the group failed", ex);
            return "";
        }
    }
}
