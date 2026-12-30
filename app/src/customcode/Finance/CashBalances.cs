namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public static class CashBalances
{

    public const int StaleDays = 7;

    public sealed class Written
    {
        public Guid Id;
        public string Key = "";
        public Guid? Account;
        public string Text = "";
        public DateTime Date;
        public DateTime Created;
        public decimal Amount;
        public string Currency = "";
        public decimal AmountBase;
    }

    public static List<Written> Of(AppDatabase db, Tenant tenant) => Of(db, tenant, null);

    private static List<Written> Of(AppDatabase db, Tenant tenant, FinanceRates.Table rates)
    {
        var rows = Scope.OfTenant(db, tenant, db.CashBalanceSet)
            .Select(b => new { b.Id, b.Account, b.Date, b.DateCreated, b.Amount, Code = b.Currency.Code, BankAccount = (Guid?)b.BankAccount.Id })
            .ToList();
        if (rows.Count == 0) return new List<Written>();
        rates = rates ?? FinanceRates.Of(db, tenant);
        var numbers = AccountNumbers(db, tenant);
        return rows.Select(b => new Written
            {
                Id = b.Id,
                Key = KeyOf(b.BankAccount, b.Account, numbers),
                Account = b.BankAccount,
                Text = (b.Account ?? "").Trim(),
                Date = b.Date.Date,
                Created = b.DateCreated,
                Amount = b.Amount,
                Currency = b.Code ?? rates.BaseCode,
                AmountBase = rates.ToBase(b.Amount, b.Code ?? rates.BaseCode, b.Date),
            })
            .OrderBy(b => b.Date).ThenBy(b => b.Created).ThenBy(b => b.Id).ToList();
    }

    private static List<Written> Shown(AppDatabase db, Tenant tenant) => FinanceQuery.Cached(db, $"cash-balances:{tenant?.Id}", () => Of(db, tenant));

    public static List<Written> Newest(IEnumerable<Written> balances) =>
        balances.GroupBy(b => b.Key).Select(g => g.OrderByDescending(b => b.Date).ThenByDescending(b => b.Created).ThenByDescending(b => b.Id).First()).ToList();

    public static HashSet<Guid> ReplacedOf(IEnumerable<Written> balances) =>
        new HashSet<Guid>(balances.GroupBy(b => (b.Key, b.Date))
            .SelectMany(g => g.OrderByDescending(b => b.Created).ThenByDescending(b => b.Id).Skip(1)).Select(b => b.Id));

    private static HashSet<Guid> ShownReplaced(AppDatabase db, Tenant tenant) => FinanceQuery.Cached(db, $"cash-balances-replaced:{tenant?.Id}", () => ReplacedOf(Shown(db, tenant)));

    private static List<Written> ComparedWith(IEnumerable<Written> earlier, HashSet<Guid> replaced, string key, DateTime day) =>
        earlier.Where(x => !replaced.Contains(x.Id) && !(x.Key == key && x.Date == day)).ToList();

    public static decimal RateOf(FinanceRates.Table rates, string code, DateTime day)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        if (c.Length == 0 || c == rates.BaseCode) return 1m;
        var from = rates.Czk(c, day);
        var to = rates.Czk(rates.BaseCode, day);
        return from == null || to == null || to.Value == 0m ? 1m : from.Value / to.Value;
    }

    public sealed class ForeignBalance
    {
        public decimal Rate, Amount, AmountBase;
    }

    public static (DateTime Date, decimal Amount, int Accounts, IReadOnlyDictionary<string, ForeignBalance> Foreign) Opening(AppDatabase db, Tenant tenant)
    {
        var rates = FinanceRates.Of(db, tenant);
        var newest = Newest(Of(db, tenant, rates));
        var foreign = new Dictionary<string, ForeignBalance>();
        if (newest.Count == 0) return (Clock.Today, 0m, 0, foreign);

        var today = Clock.Today;
        var minDate = newest.Min(b => b.Date);
        var keyOf = KeyerOf(db, tenant);
        var movements = Scope.OfTenant(db, tenant, db.BankMovementSet)
            .Where(m => m.Date > minDate && m.Date <= today)
            .Select(m => new { m.Date, m.Account, m.Amount })
            .ToList()
            .Select(m => (Key: keyOf(null, m.Account), Date: m.Date.Date, m.Amount))
            .GroupBy(m => m.Key)
            .ToDictionary(g => g.Key, g => g.ToList());
        var sum = 0m;
        var maxDate = minDate;
        foreach (var b in newest)
        {
            var amount = b.Amount;
            var effectiveDate = b.Date;
            var amountBase = b.AmountBase;
            if (movements.TryGetValue(b.Key, out var own))
            {
                var after = own.Where(m => m.Date > b.Date && m.Date <= today).ToList();
                if (after.Count > 0)
                {
                    amount = Fin.R2(amount + after.Sum(m => m.Amount));
                    effectiveDate = after.Max(m => m.Date);
                    amountBase = rates.ToBase(amount, b.Currency, effectiveDate);
                }
            }
            if (effectiveDate > maxDate) maxDate = effectiveDate;
            sum += amountBase;
            var code = (b.Currency ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0 || code == rates.BaseCode) continue;
            if (!foreign.TryGetValue(code, out var f)) foreign[code] = f = new ForeignBalance { Rate = RateOf(rates, code, today) };
            f.Amount += amount;
            f.AmountBase += amountBase;
        }
        return (maxDate, sum, newest.Count, foreign);
    }

    private static string NumberOf(string account)
    {
        var n = FinanceBank.Norm(account);
        var i = n.LastIndexOf('/');
        return i > 0 ? n.Substring(0, i) : n;
    }

    private sealed class AccountIndex
    {
        public readonly Dictionary<string, List<Guid>> Full = new Dictionary<string, List<Guid>>(), Numbers = new Dictionary<string, List<Guid>>();

        public readonly Dictionary<string, List<Guid>> SavedFull = new Dictionary<string, List<Guid>>(), SavedNumbers = new Dictionary<string, List<Guid>>();

        public static void Add(Dictionary<string, List<Guid>> map, string key, Guid id)
        {
            if (key.Length == 0) return;
            if (!map.TryGetValue(key, out var ids)) map[key] = ids = new List<Guid>();
            if (!ids.Contains(id)) ids.Add(id);
        }
    }

    private static AccountIndex AccountNumbers(AppDatabase db, Tenant tenant)
    {
        var index = new AccountIndex();
        foreach (var a in BankAccounts.All(db, TenantSettings.Of(db, tenant, warn: false)))
        {
            var full = new[] { FinanceBank.Norm((string.IsNullOrWhiteSpace(a.AccountPrefix) ? "" : a.AccountPrefix.Trim() + "-") + (a.AccountNumber ?? "") + "/" + (a.BankCode ?? "")), FinanceBank.Norm(a.IBAN) };
            foreach (var n in full)
            {
                AccountIndex.Add(index.Full, n, a.Id);
                AccountIndex.Add(index.Numbers, NumberOf(n), a.Id);
            }
        }

        var own = new HashSet<Guid>(BankAccounts.All(db, TenantSettings.Of(db, tenant, warn: false)).Select(a => a.Id));
        var saved = Scope.OfTenant(db, tenant, db.CashBalanceSet).Where(b => b.BankAccount != null)
            .Select(b => new { Id = b.BankAccount.Id, b.Account }).ToList();
        foreach (var s in saved.Where(s => own.Contains(s.Id)))
        {
            var n = FinanceBank.Norm(s.Account);
            AccountIndex.Add(index.SavedFull, n, s.Id);
            AccountIndex.Add(index.SavedNumbers, NumberOf(n), s.Id);
        }
        return index;
    }

    private static string KeyOf(Guid? bankAccount, string text, AccountIndex accounts)
    {
        if (bankAccount.HasValue) return "a:" + bankAccount.Value;
        string One(Dictionary<string, List<Guid>> map, string key) => key.Length > 0 && map.TryGetValue(key, out var ids) && ids.Count == 1 ? "a:" + ids[0] : null;
        var full = FinanceBank.Norm(text);
        var n = NumberOf(text);
        return One(accounts.Full, full) ?? One(accounts.SavedFull, full) ?? One(accounts.Numbers, n) ?? One(accounts.SavedNumbers, n)
            ?? "t:" + (n.Length > 0 ? n : (text ?? "").Trim().ToLowerInvariant());
    }

    public static Func<Guid?, string, string> KeyerOf(AppDatabase db, Tenant tenant)
    {
        var index = AccountNumbers(db, tenant);
        return (bankAccount, text) => KeyOf(bankAccount, text, index);
    }

    public static string Display(CompanyBankAccount account)
    {
        if (account == null) return "";
        var d = BankAccounts.ToAccount(account).Display;
        return d.Length > 0 ? d : (account.IBAN ?? "").Trim();
    }

    public static IOrderedEnumerable<T> InOrder<T>(IEnumerable<T> items, Func<T, bool> isDefault, Func<T, string> account, Func<T, string> currency, Func<T, string> tiebreak) =>
        items.OrderBy(i => isDefault(i) ? 0 : 1)
            .ThenBy(i => (account(i) ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => (currency(i) ?? "").Trim().ToUpperInvariant(), StringComparer.Ordinal)
            .ThenBy(i => tiebreak(i) ?? "", StringComparer.Ordinal);

    private sealed class AccountBook
    {
        public List<CompanyBankAccount> Accounts = new List<CompanyBankAccount>();
        public readonly Dictionary<string, CompanyBankAccount> ByKey = new Dictionary<string, CompanyBankAccount>();

        public string Label(string key, string text) => key != null && ByKey.TryGetValue(key, out var a) ? Display(a) : (text ?? "").Trim();

        public string Choice(string key, string text, string currency)
        {
            if (key != null && ByKey.TryGetValue(key, out var a)) return CashBalances.Choice(a);
            var code = (currency ?? "").Trim().ToUpperInvariant();
            return (text ?? "").Trim() + (code.Length > 0 ? $" ({Fin.CurrencyText(code)})" : "");
        }

        public bool IsDefault(string key) => key != null && ByKey.TryGetValue(key, out var a) && a.IsDefault;
    }

    private static AccountBook BookOf(AppDatabase db, Tenant tenant)
    {
        var book = new AccountBook { Accounts = BankAccounts.All(db, TenantSettings.Of(db, tenant, warn: false)) };
        foreach (var a in book.Accounts) book.ByKey["a:" + a.Id] = a;
        return book;
    }

    public static Func<string, string, (bool Default, string Label)> OrderOf(AppDatabase db, Tenant tenant)
    {
        var book = BookOf(db, tenant);
        return (key, name) => (book.IsDefault(key), book.Label(key, name));
    }

    public static bool Owns(AppDatabase db, IBusinessContext<UserProfile> ctx, CashBalance balance)
    {
        if (balance == null) return false;
        var current = Fin.Current(db, ctx);
        return current != null && TenantContext.Same(balance.Tenant, current);
    }

    public static string AccountText(AppDatabase db, IBusinessContext<UserProfile> ctx, CashBalance balance)
    {
        if (!Owns(db, ctx, balance)) return "";
        if (balance.BankAccount != null) return Display(balance.BankAccount);
        var tenant = Fin.Current(db, ctx);
        var written = Shown(db, tenant).FirstOrDefault(b => b.Id == balance.Id);
        return written != null ? ShownBook(db, tenant).Label(written.Key, written.Text) : (balance.Account ?? "").Trim();
    }

    private static AccountBook ShownBook(AppDatabase db, Tenant tenant) => FinanceQuery.Cached(db, $"cash-balance-accounts:{tenant?.Id}", () => BookOf(db, tenant));

    private static readonly FinanceCache<Dictionary<Guid, decimal?>> Differences = new FinanceCache<Dictionary<Guid, decimal?>>();

    public static IReadOnlyDictionary<Guid, decimal?> DifferencesOf(AppDatabase db, Tenant tenant)
    {
        var all = Shown(db, tenant);
        var vat = Fin.PaysVat(db, tenant) ? FinancePosition.VatQuarterly(db, tenant) ? "vatq" : "vat" : "novat";
        var stamp = $"{Clock.Today:yyyyMMdd}|{vat}|{all.Count}|" + string.Join(";", all.Select(b => $"{b.Id:N}:{b.Key}:{b.Date.Ticks}:{b.AmountBase}")).GetHashCode();
        return Differences.Get(tenant, stamp, () => Compute(db, tenant, all));
    }

    private static Dictionary<Guid, decimal?> Compute(AppDatabase db, Tenant tenant, List<Written> all)
    {
        var result = new Dictionary<Guid, decimal?>();
        var rates = FinanceRates.Of(db, tenant);
        var replaced = ReplacedOf(all);

        for (var i = 0; i < all.Count; i++)
        {
            var b = all[i];
            var expected = ExpectedOf(db, tenant, rates, ComparedWith(all.Take(i), replaced, b.Key, b.Date), b.Key, b.Date);

            result[b.Id] = expected.HasValue ? Fin.R2(b.AmountBase - rates.ToBase(expected.Value.Amount, expected.Value.Code, b.Date)) : (decimal?)null;
        }
        return result;
    }

    private static (decimal Amount, string Code)? ExpectedOf(AppDatabase db, Tenant tenant, FinanceRates.Table rates, List<Written> earlier, string key, DateTime day)
    {
        var before = earlier.Where(x => x.Date <= day).ToList();
        var newest = Newest(before);
        var own = newest.FirstOrDefault(x => x.Key == key);
        if (own == null) return null;
        var baseCode = rates.BaseCode;
        string GroupOf(string code)
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            return c.Length > 0 && c != baseCode && newest.Any(x => (x.Currency ?? "").Trim().ToUpperInvariant() == c) ? c : baseCode;
        }
        var group = GroupOf(own.Currency);

        var inGroup = newest.Where(x => GroupOf(x.Currency) == group).ToList();

        var foreign = group != baseCode;
        decimal AmountOf(Written x) => foreign ? x.Amount : x.AmountBase;
        var others = inGroup.Where(x => x.Key != key).Sum(AmountOf);

        var from = before.Where(x => x.Date < day || GroupOf(x.Currency) == group).Max(x => x.Date);
        var expected = FinancePosition.ExpectedAt(db, tenant, (from, inGroup.Sum(AmountOf), inGroup.Count), day, code => GroupOf(code) == group, !foreign, inCurrency: foreign);
        return (expected - others, group);
    }

    private static string Signed(decimal v) => Math.Abs(v) < 1m ? "0" : (v > 0m ? "+" : "") + Fin.N0(v);

    public static string DifferenceText(AppDatabase db, IBusinessContext<UserProfile> ctx, CashBalance balance)
    {
        if (!Owns(db, ctx, balance)) return "";
        var tenant = Fin.Current(db, ctx);
        if (ShownReplaced(db, tenant).Contains(balance.Id)) return App.Translations.CashBalanceReplaced;
        if (!DifferencesOf(db, tenant).TryGetValue(balance.Id, out var d) || !d.HasValue) return "";
        return Signed(d.Value) + " " + Fin.CurrencyText(Fin.BaseCode(db, tenant));
    }

    public static string DetailText(AppDatabase db, IBusinessContext<UserProfile> ctx, CashBalance balance)
    {
        var tenant = Owns(db, ctx, balance) ? Fin.Current(db, ctx) : null;
        if (tenant != null && ShownReplaced(db, tenant).Contains(balance.Id))
        {
            var text = App.Translations.CashBalanceReplaced ?? "";
            return text.Length == 0 ? "" : char.ToUpper(text[0]) + text.Substring(1);
        }
        return string.Format(App.Translations.CashBalanceUnexplained, DifferenceText(db, ctx, balance));
    }

    private sealed class Today
    {

        public decimal? Difference;

        public readonly List<(string Name, DateTime Date)> Stale = new List<(string, DateTime)>();

        public readonly List<(string Key, string Name)> Missing = new List<(string, string)>();
        public int Accounts;
    }

    private static Today TodayOf(AppDatabase db, IBusinessContext<UserProfile> ctx, out Tenant tenant)
    {
        tenant = Fin.Current(db, ctx);
        var result = new Today();
        if (tenant == null) return result;
        var all = Shown(db, tenant);

        var accountsToday = new HashSet<string>(Newest(all).Where(b => Clock.IsToday(b.Created)).Select(b => b.Key));
        var replaced = ShownReplaced(db, tenant);
        var today = all.Where(b => Clock.IsToday(b.Created) && accountsToday.Contains(b.Key) && !replaced.Contains(b.Id)).ToList();
        if (today.Count > 0)
        {
            var differences = DifferencesOf(db, tenant);
            var known = today.Select(b => differences.TryGetValue(b.Id, out var d) ? d : null).Where(d => d.HasValue).Select(d => d.Value).ToList();
            if (known.Count > 0) result.Difference = known.Sum();
        }
        var limit = Clock.Today.AddDays(-StaleDays);
        var book = ShownBook(db, tenant);
        var newest = Newest(all);

        foreach (var b in InOrder(newest.Where(b => b.Date < limit), b => book.IsDefault(b.Key), b => book.Label(b.Key, b.Text), b => b.Currency, b => b.Key))
            result.Stale.Add((book.Choice(b.Key, b.Text, b.Currency), b.Date));

        var keys = new HashSet<string>(newest.Select(b => b.Key));
        result.Missing.AddRange(InOrder(book.Accounts.Where(a => !keys.Contains("a:" + a.Id)), a => a.IsDefault, Display, CurrencyOf, a => a.Id.ToString()).Select(a => ("a:" + a.Id, Choice(a))));
        result.Accounts = newest.Count + result.Missing.Count;
        return result;
    }

    private static string DifferenceSentence(decimal difference, string code)
    {
        if (Math.Abs(difference) < 1m) return App.Translations.CashBalanceTodaySame;
        return string.Format(difference > 0m ? App.Translations.CashBalanceTodayMore : App.Translations.CashBalanceTodayLess, Fin.N0(Math.Abs(difference)), Fin.CurrencyText(code));
    }

    public static string TodayNote(AppDatabase db, IBusinessContext<UserProfile> ctx, CompanyBankAccount current = null)
    {
        var t = TodayOf(db, ctx, out var tenant);
        if (tenant == null) return "";
        var parts = new List<string>();
        if (t.Difference.HasValue) parts.Add(DifferenceSentence(t.Difference.Value, Fin.BaseCode(db, tenant)));
        foreach (var (name, date) in t.Stale) parts.Add(string.Format(App.Translations.CashBalanceStale, name, Fin.Date(date)));
        foreach (var (key, name) in t.Missing.Where(m => current == null || m.Key != "a:" + current.Id))
            parts.Add(string.Format(App.Translations.CashBalanceMissing, name));
        return string.Join(" ", parts);
    }

    public static string TodayCaption(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return "";
        var t = TodayOf(db, ctx, out var tenant);
        if (tenant == null) return "";
        if (t.Difference.HasValue) return DifferenceSentence(t.Difference.Value, Fin.BaseCode(db, tenant));
        var behind = t.Stale.Count + t.Missing.Count;
        if (behind > 0) return string.Format(App.Translations.CashBalanceBehind, behind, t.Accounts);
        return t.Accounts > 0 ? App.Translations.CashBalanceUpToDate : "";
    }

    public static IQueryable<CashBalance> NewestOf(IQueryable<CashBalance> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = Fin.Current(db, ctx);
        if (tenant == null || !FinanceQuery.CanSee(db, ctx)) return set.Where(b => false);
        var book = ShownBook(db, tenant);
        var ids = InOrder(Newest(Shown(db, tenant)), b => book.IsDefault(b.Key), b => book.Label(b.Key, b.Text), b => b.Currency, b => b.Id.ToString()).Select(b => b.Id).ToList();
        return FinanceQuery.Balances(set, db, ctx).Where(b => ids.Contains(b.Id)).ToList().OrderBy(b => ids.IndexOf(b.Id)).AsQueryable();
    }

    public static IQueryable<CashBalance> AllOf(IQueryable<CashBalance> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = Fin.Current(db, ctx);
        if (tenant == null || !FinanceQuery.CanSee(db, ctx)) return set.Where(b => false);
        var book = ShownBook(db, tenant);
        var written = Shown(db, tenant).ToDictionary(b => b.Id);
        var rows = FinanceQuery.Balances(set, db, ctx).ToList();
        string KeyOfRow(CashBalance b) => written.TryGetValue(b.Id, out var w) ? w.Key : null;
        string TextOfRow(CashBalance b) => written.TryGetValue(b.Id, out var w) ? w.Text : (b.Account ?? "");
        return rows.OrderByDescending(b => b.Date.Date)
            .ThenBy(b => book.IsDefault(KeyOfRow(b)) ? 0 : 1)
            .ThenBy(b => book.Label(KeyOfRow(b), TextOfRow(b)), StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => (b.Currency?.Code ?? "").Trim().ToUpperInvariant(), StringComparer.Ordinal)
            .ThenBy(b => b.DateCreated)
            .ThenBy(b => b.Id)
            .AsQueryable();
    }

    public static List<CompanyBankAccount> Accounts(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        InOrder(Scope.BankAccounts(db, ctx, db.CompanyBankAccountSet).ToList(), a => a.IsDefault, Display, CurrencyOf, a => a.Id.ToString()).ToList();

    public static CompanyBankAccount FirstAccount(AppDatabase db, IBusinessContext<UserProfile> ctx) => Accounts(db, ctx).FirstOrDefault();

    public static CompanyBankAccount NextAccount(AppDatabase db, IBusinessContext<UserProfile> ctx, CompanyBankAccount account)
    {
        if (account == null) return null;
        var list = Accounts(db, ctx);
        var i = list.FindIndex(a => a.Id == account.Id);
        return i >= 0 && i + 1 < list.Count ? list[i + 1] : null;
    }

    public static string CurrencyOf(CompanyBankAccount account) => (account?.Currency?.Code ?? "").Trim().ToUpperInvariant();

    public static string Choice(CompanyBankAccount account)
    {
        var code = CurrencyOf(account);
        return Display(account) + (code.Length > 0 ? $" ({Fin.CurrencyText(code)})" : "");
    }

    public static string AmountLabel(CompanyBankAccount account)
    {
        var code = CurrencyOf(account);
        return code.Length > 0 ? string.Format(App.Translations.CashBalanceAmountIn, code) : App.Translations.CashBalanceAmount;
    }

    public static string ExpectedText(AppDatabase db, IBusinessContext<UserProfile> ctx, CompanyBankAccount account, DateTime? date)
    {
        var tenant = Fin.Current(db, ctx);
        if (tenant == null || account == null || !Scope.CanView(db, ctx, account)) return "";
        var day = Fin.Real(date) ? date.Value.Date : Clock.Today;
        var all = Shown(db, tenant);
        var rates = FinanceRates.Of(db, tenant);

        var expected = ExpectedOf(db, tenant, rates, ComparedWith(all, ShownReplaced(db, tenant), "a:" + account.Id, day), "a:" + account.Id, day);
        if (!expected.HasValue) return string.Format(App.Translations.CashBalanceFirst, Display(account));
        var (amount, group) = expected.Value;
        var baseCode = rates.BaseCode;
        var code = CurrencyOf(account);
        var label = Display(account);

        var when = Fin.Date(day);

        if (group != baseCode)
        {

            if (!rates.Known(group))
                return string.Format(App.Translations.CashBalanceExpectedNoRate, label, when, Typed(amount), Fin.CurrencyText(group), group, Fin.CurrencyText(baseCode));

            return string.Format(App.Translations.CashBalanceExpectedIn, label, when, Typed(amount), Fin.CurrencyText(group), Fin.N0(amount * RateOf(rates, group, day)), Fin.CurrencyText(baseCode));
        }
        if (code.Length == 0 || code == baseCode)
            return string.Format(App.Translations.CashBalanceExpected, label, when, Typed(amount), Fin.CurrencyText(baseCode));

        if (!rates.Known(code))
            return string.Format(App.Translations.CashBalanceExpectedNoRate, label, when, Typed(amount), Fin.CurrencyText(baseCode), code, Fin.CurrencyText(code));
        var inAccount = Fin.R2(amount * rates.Czk(baseCode, day).Value / rates.Czk(code, day).Value);
        return string.Format(App.Translations.CashBalanceExpectedIn, label, when, Typed(inAccount), Fin.CurrencyText(code), Fin.N0(amount), Fin.CurrencyText(baseCode));
    }

    public static string BalanceText(decimal amount, string code)
    {
        var v = Fin.R2(amount);
        var c = (code ?? "").Trim().ToUpperInvariant();
        return (c == "CZK" || c.Length == 0) && v == decimal.Truncate(v) ? Fin.Money(v, code) : Fin.Money2(v, code);
    }

    private static string Typed(decimal amount)
    {
        var v = Fin.R2(amount);
        return v == decimal.Truncate(v) ? Fin.N0(v) : Fin.N2(v);
    }

    public static string EnterUrl(CompanyBankAccount account, DateTime day, string returnTo = null)
    {
        var url = App.Urls.Pages.CashBalanceEnter.GenerateModal(new CashBalanceEnterModel { BankAccount = account });
        var back = SafeReturn(returnTo);
        return url + (url.Contains("?") ? "&" : "?") + "Date=" + day.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            + (back.Length > 0 ? "&Return=" + Uri.EscapeDataString(back) : "");
    }

    public static string SafeReturn(string returnTo)
    {
        var r = (returnTo ?? "").Trim();
        if (r.Length == 0 || r.Length > 300 || !r.StartsWith("/app/", StringComparison.Ordinal)) return "";
        return r.Contains("//") || r.Contains("\\") || r.Contains(":") || r.Any(char.IsControl) ? "" : r;
    }

    public static RedirectResult Open(AppDatabase db, IBusinessContext<UserProfile> ctx, string returnTo = null)
    {
        Access.Require(ctx, db, Permission.ReportsView);
        if (!Access.CanWrite(ctx, db)) throw new BusinessException(App.Translations.CashBalanceNoWrite);
        if (Fin.Current(db, ctx) == null) throw new BusinessException(App.Translations.CashBalanceNotOwnAccount);
        var account = FirstAccount(db, ctx);
        if (account == null) throw new BusinessException(App.Translations.CashBalanceNoAccount);
        return new RedirectResult(EnterUrl(account, Clock.Today, returnTo), RedirectResult.Target.Modal);
    }

    public static string NoAccountText(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.CanSee(db, ctx) && Fin.Current(db, ctx) != null && FirstAccount(db, ctx) == null ? App.Translations.CashBalanceNoAccount : "";

    public static RedirectResult Enter(AppDatabase db, IBusinessContext<UserProfile> ctx, CompanyBankAccount account, decimal? amount, DateTime? date, bool next, string returnTo = null)
    {
        Access.Require(ctx, db, Permission.ReportsView);
        var tenant = Fin.Current(db, ctx);

        if (tenant == null)
            throw new BusinessException(App.Translations.CashBalanceNotOwnAccount);
        if (!Access.CanWrite(ctx, db))
            throw new BusinessException(App.Translations.CashBalanceNoWrite);
        if (account == null && FirstAccount(db, ctx) == null)
            throw new BusinessException(App.Translations.CashBalanceNoAccount);
        if (account == null || !Scope.Belongs(db, ctx, account))
            throw new BusinessException(App.Translations.CashBalanceNotOwnAccount);
        if (!amount.HasValue)
            throw new BusinessException(App.Translations.CashBalanceAmountMissing);
        var day = Fin.Real(date) ? date.Value.Date : Clock.Today;
        var label = Display(account);

        var following = next ? NextAccount(db, ctx, account) : null;
        db.CashBalanceSet.Add(new CashBalance
        {
            Tenant = tenant,
            TenantCode = tenant.Code ?? "",
            Name = $"{label} {day:d. M. yyyy}",
            BankAccount = account,
            Account = label,
            Currency = account.Currency,
            Date = day,
            Amount = amount.Value,
            Note = "",
        });
        db.SaveChanges();
        if (following != null)
            return new RedirectResult(EnterUrl(following, day, returnTo), RedirectResult.Target.Modal);

        var back = SafeReturn(returnTo);
        return new RedirectResult(back.Length > 0 ? back : Fin.Relative(App.Urls.Pages.Finance.Generate()), RedirectResult.Target.SameTab);
    }
}
