namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class BankAccounts
{

    public sealed class Account
    {
        public Guid Id;
        public string Currency = "", AccountHolder = "", BankName = "", AccountPrefix = "", AccountNumber = "", BankCode = "", Iban = "", Bic = "";
        public bool IsDefault;

        public string Display
        {
            get
            {
                var acc = (AccountNumber ?? "").Trim();
                if (acc.Length == 0) return "";
                return (string.IsNullOrWhiteSpace(AccountPrefix) ? "" : AccountPrefix.Trim() + "-") + acc + (string.IsNullOrWhiteSpace(BankCode) ? "" : "/" + BankCode.Trim());
            }
        }

        public string IbanOrCzech => !string.IsNullOrWhiteSpace(Iban) ? PaymentQr.CleanIban(Iban) : PaymentQr.CzechIban(AccountPrefix, AccountNumber, BankCode);
    }

    public static IQueryable<CompanyBankAccount> Of(IQueryable<CompanyBankAccount> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Scope.BankAccounts(db, ctx, set).OrderBy(a => a.Currency.Code).ThenByDescending(a => a.IsDefault).ThenBy(a => a.AccountNumber);

    public static List<CompanyBankAccount> All(AppDatabase db, Settings settings)
    {
        if (settings == null) return new List<CompanyBankAccount>();
        var id = settings.Id;
        return db.CompanyBankAccountSet.Where(a => a.Settings.Id == id).ToList()
            .OrderBy(a => a.Currency?.Code ?? "").ThenByDescending(a => a.IsDefault).ThenBy(a => a.AccountNumber ?? "").ToList();
    }

    public static Account For(AppDatabase db, Settings settings, string currency)
    {
        if (settings == null) return null;
        var code = (currency ?? "").Trim().ToUpperInvariant();
        var rows = All(db, settings);
        if (rows.Count == 0)
        {
            var legacy = Legacy(settings);
            return legacy != null && string.Equals(legacy.Currency, code, StringComparison.OrdinalIgnoreCase) ? legacy : null;
        }
        var row = rows.Where(a => string.Equals(a.Currency?.Code, code, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.IsDefault).FirstOrDefault();
        return row == null ? null : ToAccount(row);
    }

    public static Account ForInvoice(AppDatabase db, OutgoingInvoice invoice)
    {
        var currency = Currencies.CodeOf(invoice?.Currency, invoice?.SaleInvoiceBridges.FirstOrDefault()?.Sale?.Currency);
        return For(db, TenantSettings.Of(db, invoice), currency);
    }

    public static Account ToAccount(CompanyBankAccount a) => new Account
    {
        Id = a.Id,
        Currency = a.Currency?.Code ?? "",
        IsDefault = a.IsDefault,
        AccountHolder = a.AccountHolder ?? "",
        BankName = a.BankName ?? "",
        AccountPrefix = a.AccountPrefix ?? "",
        AccountNumber = a.AccountNumber ?? "",
        BankCode = a.BankCode ?? "",
        Iban = a.IBAN ?? "",
        Bic = a.BIC ?? "",
    };

    public static Account Legacy(Settings s)
    {
        if (s == null || (string.IsNullOrWhiteSpace(s.AccountNumber) && string.IsNullOrWhiteSpace(s.IBAN))) return null;
        return new Account
        {
            Currency = string.IsNullOrWhiteSpace(s.BankCurrency) ? "CZK" : s.BankCurrency.Trim().ToUpperInvariant(),
            IsDefault = true,
            AccountHolder = s.AccountHolder ?? "",
            BankName = s.BankName ?? "",
            AccountPrefix = s.AccountPrefix ?? "",
            AccountNumber = s.AccountNumber ?? "",
            BankCode = s.BankCode ?? "",
            Iban = s.IBAN ?? "",
            Bic = s.BIC ?? "",
        };
    }

    public static void ClearLegacy(Settings s)
    {
        if (s == null) return;
        s.AccountHolder = ""; s.BankName = ""; s.AccountPrefix = ""; s.AccountNumber = ""; s.BankCode = ""; s.IBAN = ""; s.BIC = "";
    }

    public static CompanyBankAccount Save(AppDatabase db, Settings settings, CompanyBankAccount account, Currency currency, bool isDefault,
        string holder, string bankName, string prefix, string number, string bankCode, string iban, string bic)
    {
        if (settings == null) throw new BusinessException(App.Translations.MsgTenancyAccountNoCompany);
        if (currency == null) throw new BusinessException(App.Translations.MsgTenancyAccountChooseCurrency);
        var why = Check(prefix, number, bankCode, iban);
        if (why != null) throw new BusinessException(why);
        var cleanIban = PaymentQr.CleanIban(iban);
        var others = All(db, settings).Where(a => account == null || a.Id != account.Id).ToList();
        var same = others.FirstOrDefault(a => (cleanIban.Length > 0 && PaymentQr.CleanIban(a.IBAN) == cleanIban)
            || ((number ?? "").Trim().Length > 0 && (a.AccountNumber ?? "").Trim() == (number ?? "").Trim() && (a.BankCode ?? "").Trim() == (bankCode ?? "").Trim() && (a.AccountPrefix ?? "").Trim() == (prefix ?? "").Trim()));
        if (same != null) throw new BusinessException(string.Format(App.Translations.MsgTenancyAccountExists, ToAccount(same).Display, ToAccount(same).Iban));
        if (account == null)
            account = db.CompanyBankAccountSet.Add(new CompanyBankAccount { Settings = settings });
        account.Currency = currency;
        account.AccountHolder = (holder ?? "").Trim();
        account.BankName = (bankName ?? "").Trim();
        account.AccountPrefix = (prefix ?? "").Trim();
        account.AccountNumber = (number ?? "").Trim();
        account.BankCode = (bankCode ?? "").Trim();

        account.IBAN = cleanIban.Length > 0 ? cleanIban : PaymentQr.CzechIban(prefix, number, bankCode);
        account.BIC = (bic ?? "").Trim().ToUpperInvariant();
        var sameCurrency = others.Where(a => a.Currency != null && a.Currency.Id == currency.Id).ToList();
        account.IsDefault = isDefault || !sameCurrency.Any(a => a.IsDefault);
        if (account.IsDefault)
            foreach (var a in sameCurrency) a.IsDefault = false;
        FinanceChanged(db, settings);
        return account;
    }

    private static void FinanceChanged(AppDatabase db, Settings settings)
    {
        if (settings == null) return;
        var id = settings.Id;
        var tenants = db.TenantSet.Where(t => t.Settings != null && t.Settings.Id == id).ToList();
        foreach (var t in tenants) FinanceCache.Invalidate(t);
    }

    public static void SetDefault(AppDatabase db, CompanyBankAccount account)
    {
        if (account == null) throw new BusinessException(App.Translations.MsgTenancyNoAccount);
        foreach (var a in All(db, account.Settings).Where(a => a.Id != account.Id && a.Currency != null && account.Currency != null && a.Currency.Id == account.Currency.Id))
            a.IsDefault = false;
        account.IsDefault = true;
    }

    public static string Remove(AppDatabase db, CompanyBankAccount account)
    {
        if (account == null) throw new BusinessException(App.Translations.MsgTenancyNoAccount);
        var label = $"{ToAccount(account).Display} {account.Currency?.Code}".Trim();
        var next = account.IsDefault
            ? All(db, account.Settings).FirstOrDefault(a => a.Id != account.Id && a.Currency != null && account.Currency != null && a.Currency.Id == account.Currency.Id)
            : null;
        if (next != null) next.IsDefault = true;

        var settings = account.Settings;
        if (All(db, settings).All(a => a.Id == account.Id)) ClearLegacy(settings);
        db.CompanyBankAccountSet.Delete(account);
        FinanceChanged(db, settings);
        return next == null ? string.Format(App.Translations.MsgTenancyAccountRemoved, label) : string.Format(App.Translations.MsgTenancyAccountRemovedNewDefault, label, ToAccount(next).Display, next.Currency?.Code);
    }

    public static string Check(string prefix, string number, string bankCode, string iban)
    {
        var acc = (number ?? "").Trim();
        var bc = (bankCode ?? "").Trim();
        var ib = PaymentQr.CleanIban(iban);
        if (acc.Length == 0 && ib.Length == 0) return App.Translations.MsgTenancyAccountFillNumber;
        if (ib.Length > 0 && !PaymentQr.IsValidIban(ib)) return string.Format(App.Translations.MsgTenancyAccountIbanInvalid, iban);
        if (acc.Length > 0 && !acc.All(char.IsDigit)) return string.Format(App.Translations.MsgTenancyAccountNumberDigits, acc);
        if ((prefix ?? "").Trim().Length > 0 && !(prefix ?? "").Trim().All(char.IsDigit)) return string.Format(App.Translations.MsgTenancyAccountPrefixDigits, prefix);
        if (acc.Length > 0 && (bc.Length != 4 || !bc.All(char.IsDigit))) return string.Format(App.Translations.MsgTenancyAccountBankCode, bc);
        return null;
    }
}
