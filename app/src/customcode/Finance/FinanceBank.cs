namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

public static class FinanceBank
{
    public const string Revenue = "REVENUE", Contractor = "CONTRACTOR", Salary = "SALARY", Other = "OTHER";
    public const string Internal = "INTERNAL", Fx = "FX", Own = "OWN", Vat = "VAT", Tax = "TAX", Owner = "OWNER";
    public static readonly string[] Classes = { Revenue, Contractor, Salary, Other, Internal, Fx, Own, Vat, Tax, Owner };
    public static readonly string[] Operating = { Revenue, Contractor, Salary, Other };
    public static readonly string[] Apart = { Internal, Fx, Own, Vat, Tax, Owner };

    private const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex FxText = new Regex(@"\b(eur|usd|gbp|czk|chf|pln)\s?2\s?(eur|usd|gbp|czk|chf|pln)\b|roklen\s*fx|\bfx\b|konverz|směn[ay]", Ci);
    private static readonly Regex PeriodText = new Regex(@"\b(20\d\d)\s*/\s*(0[1-9]|1[0-2])\b", Ci);
    private static readonly Regex InsuranceText = new Regex(@"\b(čssz|cssz|ossz|vzp|ozp|čpzp|cpzp|zpmv|vozp|rbp|zpš|zps)\b", Ci);
    private static readonly Regex LoanText = new Regex(@"p[uů]j[cč]k|\bvklad\b|úrok|urok|jistot|kauc", Ci);
    private static readonly Regex Token = new Regex(@"[A-Za-z0-9][A-Za-z0-9\-/]{3,}", RegexOptions.CultureInvariant);
    private static readonly Regex ForeignText = new Regex(@"částka\s+([0-9]+(?:[.,][0-9]+)?)\s+([A-Z]{3})\b", RegexOptions.CultureInvariant);
    private static readonly Regex CardMerchant = new Regex(@"(?:Purchasing|NET transakce|Platba kartou)\s*:\s*([^,]+)", Ci);

    private static string TextOf(string message, string counterpartyName) => (message ?? "") + " " + (counterpartyName ?? "");
    private static string TextOf(BankMovement m) => TextOf(m.Message, m.CounterpartyName);

    private static string Trim0(string s) { s = (s ?? "").TrimStart('0'); return s.Length == 0 ? "0" : s; }

    private static string Domestic(string prefix, string number)
    {
        prefix = prefix.TrimStart('0');
        return (prefix.Length > 0 ? prefix + "-" : "") + Trim0(number);
    }

    public static string Norm(string account, string bank = "")
    {
        var a = Regex.Replace(account ?? "", @"\s+", "").ToUpperInvariant();
        var b = Regex.Replace(bank ?? "", @"\s+", "").ToUpperInvariant();
        if (a.Length == 0 || a == "/") return "";
        if (b.Length == 0 && a.Contains("/")) { var i = a.LastIndexOf('/'); b = a.Substring(i + 1); a = a.Substring(0, i); }
        if (a.StartsWith("CZ") && a.Length == 24 && a.Skip(2).All(char.IsDigit))
            (a, b) = (Domestic(a.Substring(8, 6), a.Substring(14)), a.Substring(4, 4));
        else if (b.Length == 0 && a.Length == 20 && a.All(char.IsDigit))

            (a, b) = (Domestic(a.Substring(4, 6), a.Substring(10)), a.Substring(0, 4));
        else if (Regex.IsMatch(a, @"^(\d+-)?\d+$"))
            a = a.Contains("-") ? Domestic(a.Split('-')[0], a.Split('-')[1]) : Trim0(a);
        if (a.Length == 0 && b.Length == 0) return "";
        return b.Length > 0 ? a + "/" + b : a;
    }

    private static string NormParts(string prefix, string number, string bank) =>
        Norm((string.IsNullOrWhiteSpace(prefix) ? "" : prefix.Trim() + "-") + number, bank);

    public static HashSet<string> Accounts(string list) =>
        new HashSet<string>((list ?? "").Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => Norm(x)).Where(x => x.Length > 0));

    private static List<CompanyBankAccount> BankAccountsOf(AppDatabase db, Tenant tenant)
    {
        var settings = TenantSettings.Of(db, tenant, warn: false);
        return settings == null ? new List<CompanyBankAccount>() : BankAccounts.All(db, settings);
    }

    private static IEnumerable<string> KeysOf(CompanyBankAccount a) =>
        new[] { NormParts(a.AccountPrefix, a.AccountNumber, a.BankCode), Norm(a.IBAN) }.Where(n => n.Length > 0);

    public static HashSet<string> OwnAccounts(AppDatabase db, Tenant tenant) => new HashSet<string>(BankAccountsOf(db, tenant).SelectMany(KeysOf));

    private static string PrefixOf(string norm) { var i = norm.IndexOf('-'); return i > 0 ? norm.Substring(0, i) : ""; }
    private static string BankOf(string norm) { var i = norm.LastIndexOf('/'); return i >= 0 ? norm.Substring(i + 1) : ""; }

    private static string GroupCode(string group) => (group ?? "").Trim().ToUpperInvariant();

    public static string GroupOf(AppDatabase db, Tenant tenant) => GroupCode(TenantSettings.Of(db, tenant, warn: false)?.FinanceGroup);

    public static List<Tenant> GroupTenants(AppDatabase db, Tenant tenant)
    {
        var code = GroupOf(db, tenant);
        if (code.Length == 0 || tenant == null) return new List<Tenant>();
        var candidates = db.TenantSet.Where(t => t.Active).Select(t => new { Tenant = t, t.Settings.FinanceGroup }).ToList()
            .Where(x => Fin.On(x.Tenant) && GroupCode(x.FinanceGroup) == code)
            .Select(x => x.Tenant).ToList();
        if (!candidates.Any(t => t.Id == tenant.Id)) candidates.Add(tenant);
        var ids = candidates.Select(t => t.Id).ToList();
        var owners = db.TenantMembershipSet.Where(m => m.Active && ids.Contains(m.Tenant.Id)).ToList()
            .Where(m => m.User != null && m.Tenant != null && m.Role?.Code == TenantRole.OWNER.Code)
            .Select(m => new { Tenant = m.Tenant.Id, User = m.User.Id }).ToList();
        var mine = new HashSet<Guid>(owners.Where(o => o.Tenant == tenant.Id).Select(o => o.User));
        return candidates.Where(t => t.Id == tenant.Id || owners.Any(o => o.Tenant == t.Id && mine.Contains(o.User))).ToList();
    }

    public static HashSet<string> GroupIds(AppDatabase db, IEnumerable<Tenant> tenants) =>
        new HashSet<string>(tenants.Select(t => Fin.Digits(TenantSettings.Of(db, t, warn: false)?.IdentificationNumber)).Where(s => s.Length >= 6));

    public const string CatCloud = "CLOUD", CatAi = "AI", CatSaas = "SAAS", CatAds = "ADS", CatDomains = "DOMAINS", CatTravel = "TRAVEL", CatFees = "FEES", CatOther = "OTHER";

    private static readonly (Regex Text, string Key, string Name, string Category)[] Merchants =
    {
        (new Regex(@"microsoft|azure", Ci), "microsoft", "Microsoft (Azure, 365)", CatCloud),
        (new Regex(@"digitalocean", Ci), "digitalocean", "DigitalOcean", CatCloud),
        (new Regex(@"hetzner", Ci), "hetzner", "Hetzner", CatCloud),
        (new Regex(@"amazon web services|\baws\b", Ci), "aws", "Amazon Web Services", CatCloud),
        (new Regex(@"google\s*\*?\s*cloud", Ci), "googlecloud", "Google Cloud", CatAi),
        (new Regex(@"anthropic|claude", Ci), "anthropic", "Anthropic", CatAi),
        (new Regex(@"openai|chatgpt", Ci), "openai", "OpenAI", CatAi),
        (new Regex(@"mistral", Ci), "mistral", "Mistral AI", CatAi),
        (new Regex(@"openrouter", Ci), "openrouter", "OpenRouter", CatAi),
        (new Regex(@"elevenlabs", Ci), "elevenlabs", "ElevenLabs", CatAi),
        (new Regex(@"fireflies", Ci), "fireflies", "Fireflies.ai", CatSaas),
        (new Regex(@"facebk|facebook|meta platforms", Ci), "meta", "Meta", CatAds),
        (new Regex(@"linkedin", Ci), "linkedin", "LinkedIn", CatSaas),
        (new Regex(@"twilio", Ci), "twilio", "Twilio", CatSaas),
        (new Regex(@"telnyx", Ci), "telnyx", "Telnyx", CatSaas),
        (new Regex(@"github", Ci), "github", "GitHub", CatSaas),
        (new Regex(@"figma", Ci), "figma", "Figma", CatSaas),
        (new Regex(@"docusign", Ci), "docusign", "DocuSign", CatSaas),
        (new Regex(@"cal\.com", Ci), "calcom", "Cal.com", CatSaas),
        (new Regex(@"godaddy|namebright|hugedomains", Ci), "domains", "GoDaddy, NameBright", CatDomains),
        (new Regex(@"ryanair|airbnb|snbru|brussels airlines|booking\.com", Ci), "travel", "Ryanair, Airbnb", CatTravel),
    };

    public sealed class MerchantInfo { public string Key = "", Name = "", Category = CatOther; }

    public static MerchantInfo Merchant(string message, string counterpartyName, string counterpartyAccount, string bankType)
    {
        var text = TextOf(message, counterpartyName);
        var known = Merchants.FirstOrDefault(m => m.Text.IsMatch(text));
        if (known.Text != null) return new MerchantInfo { Key = known.Key, Name = known.Name, Category = known.Category };
        var type = bankType ?? "";
        if (type.IndexOf("poplat", StringComparison.OrdinalIgnoreCase) >= 0 || type.IndexOf("fee", StringComparison.OrdinalIgnoreCase) >= 0)
            return new MerchantInfo { Key = "bankfees", Name = "Bank", Category = CatFees };

        var account = Norm(counterpartyAccount);
        if (account.Length > 0)
            return new MerchantInfo { Key = "a" + Fin.Alnum(account), Name = string.IsNullOrWhiteSpace(counterpartyName) ? account : counterpartyName.Trim() };
        var card = CardMerchant.Match(text);
        var name = card.Success ? card.Groups[1].Value : !string.IsNullOrWhiteSpace(counterpartyName) ? counterpartyName : (message ?? "");
        name = Regex.Replace(name, @"[*#].*$", "").Trim();
        if (name.Length > 40) name = name.Substring(0, 40);
        var key = Fin.Alnum(name);
        if (key.Length == 0) { key = Fin.Alnum(counterpartyAccount); name = counterpartyAccount ?? ""; }
        return new MerchantInfo { Key = "x" + key, Name = name };
    }

    public static string CategoryName(string category) => category switch
    {
        CatCloud => App.Translations.FinBkCatCloud,
        CatAi => App.Translations.FinBkCatAi,
        CatSaas => App.Translations.FinBkCatSaas,
        CatAds => App.Translations.FinBkCatAds,
        CatDomains => App.Translations.FinBkCatDomains,
        CatTravel => App.Translations.FinBkCatTravel,
        CatFees => App.Translations.FinBkCatFees,
        _ => App.Translations.FinBkCatOther,
    };

    public static (string Code, decimal Amount) Foreign(string message)
    {
        var m = ForeignText.Match(message ?? "");
        return m.Success && decimal.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? (m.Groups[2].Value, v) : (null, 0m);
    }

    public static DateTime? PeriodOf(string text)
    {
        var m = PeriodText.Match(text ?? "");
        return m.Success ? new DateTime(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), 1) : (DateTime?)null;
    }

    public sealed class Rules
    {
        public HashSet<string> Own = new HashSet<string>(), Group = new HashSet<string>(), Fx = new HashSet<string>(), Owners = new HashSet<string>();
        public HashSet<string> ContractorAccounts = new HashSet<string>(), SupplierAccounts = new HashSet<string>();
    }

    public static string ClassOf(decimal amount, string counterpartyAccount, string text, Rules r, bool pairedContractor, bool pairedSupplier, bool pairedRevenue)
    {
        var cp = Norm(counterpartyAccount);
        text = text ?? "";
        bool Known(HashSet<string> accounts) => cp.Length > 0 && accounts.Contains(cp);
        var outgoing = amount < 0m;
        if (Known(r.Own)) return Own;
        if (Known(r.Fx)) return Fx;
        if (Known(r.Group)) return Internal;
        if (!pairedSupplier && !pairedContractor && !pairedRevenue && FxText.IsMatch(text)) return Fx;
        if (BankOf(cp) == "0710")
        {

            var prefix = PrefixOf(cp);
            if (prefix == "705") return Vat;
            if (prefix == "713" || prefix == "7720" || InsuranceText.IsMatch(text)) return Salary;
            if (prefix.StartsWith("7")) return Tax;
        }
        if (outgoing && !pairedSupplier && InsuranceText.IsMatch(text)) return Salary;
        if (pairedContractor || (outgoing && Known(r.ContractorAccounts))) return Contractor;
        var withPeriod = outgoing && PeriodText.IsMatch(text);
        if (Known(r.Owners)) return withPeriod && !LoanText.IsMatch(text) ? Salary : Owner;
        if (pairedSupplier) return Other;
        if (pairedRevenue) return Revenue;
        if (LoanText.IsMatch(text)) return Owner;
        if (withPeriod && cp.Length > 0 && !r.SupplierAccounts.Contains(cp)) return Salary;
        if (amount > 0m) return Known(r.SupplierAccounts) || Known(r.ContractorAccounts) ? Other : Revenue;
        return Other;
    }

    public static IEnumerable<string> NumberKeys(string number)
    {
        var a = Fin.Alnum(number);
        if (a.Length >= 5 || (a.Length == 4 && !a.All(char.IsDigit))) yield return a;
        var d = Fin.Digits(number);
        if (d.Length >= 6 && d != a) yield return d;
    }

    private static readonly Regex NoNumbers = new Regex(@"\b20\d\d\s*/\s*\d\d\b|\bdne\s+\d{1,2}\.\s?\d{1,2}\.\s?\d{4}|částka\s+[\d.,]+\s*[A-Z]{3}", Ci);

    public static IEnumerable<string> Tokens(string text) =>
        Token.Matches(NoNumbers.Replace(text ?? "", " ")).Cast<Match>().SelectMany(m => NumberKeys(m.Value)).Distinct();

    private static Dictionary<string, T> Index<T>(IEnumerable<T> docs, Func<T, IEnumerable<string>> keys) where T : class
    {
        var index = new Dictionary<string, T>();
        var ambiguous = new HashSet<string>();
        foreach (var doc in docs)
            foreach (var key in keys(doc).Where(k => !ambiguous.Contains(k)))
            {
                if (index.TryGetValue(key, out var other) && !ReferenceEquals(other, doc)) { index.Remove(key); ambiguous.Add(key); }
                else index[key] = doc;
            }
        return index;
    }

    private sealed class Learned
    {
        public List<BankMovement> Movements = new List<BankMovement>();
        public Dictionary<Guid, (OutgoingInvoice Out, IncomingInvoice In, bool Contractor)> Paired = new Dictionary<Guid, (OutgoingInvoice, IncomingInvoice, bool)>();
        public Dictionary<Guid, Company> SupplierOf = new Dictionary<Guid, Company>();
        public Dictionary<string, Company> CompanyByAccount = new Dictionary<string, Company>();
        public HashSet<string> ContractorAccounts = new HashSet<string>(), SupplierAccounts = new HashSet<string>(), ContractorIds = new HashSet<string>();
    }

    private static Learned Learn(AppDatabase db, Tenant tenant)
    {
        var l = new Learned();

        db.CurrencySet.ToList();
        foreach (var c in Scope.OfTenant(db, tenant, db.CompanySet).ToList().Where(c => !string.IsNullOrWhiteSpace(c.BankAccountNumber)))
        {
            var n = Norm(c.BankAccountNumber, c.BankCode);
            if (n.Length > 0) l.CompanyByAccount.TryAdd(n, c);
        }

        var outgoing = Index(Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Where(i => i.Status != OutgoingInvoiceStatus.DRAFT && i.Status != OutgoingInvoiceStatus.CANCELLED).ToList(),
            i => NumberKeys(i.Number));
        var incoming = Index(Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.Status != IncomingInvoiceStatus.CANCELLED).ToList(),
            i => new[] { i.Number, i.SupplierNumber, i.VariableSymbol }.SelectMany(NumberKeys).Distinct());
        var inIds = incoming.Values.Select(i => i.Id).Distinct().ToList();
        l.SupplierOf = db.IncomingInvoiceSet.Where(i => inIds.Contains(i.Id)).Select(i => new { i.Id, Company = i.Supplier.Company }).ToList()
            .Where(x => x.Company != null).ToDictionary(x => x.Id, x => x.Company);
        var sub = new HashSet<Guid>(db.IncomingInvoiceItemSet.Where(x => inIds.Contains(x.Invoice.Id) && x.CostCategory != null && x.CostCategory.Code == "SUB").Select(x => x.Invoice.Id).ToList());
        var persons = Scope.OfTenant(db, tenant, db.PersonSet).Where(p => p.Type == PersonType.CONTRACTOR).Select(p => new { Company = (Guid?)p.Company.Id, p.IdentificationNumber }).ToList();
        var contractorCompanies = new HashSet<Guid>(persons.Where(p => p.Company.HasValue).Select(p => p.Company.Value));
        l.ContractorIds.UnionWith(persons.Select(p => Fin.Digits(p.IdentificationNumber)).Where(s => s.Length >= 6));
        bool IsContractor(Company c) => contractorCompanies.Contains(c.Id) || l.ContractorIds.Contains(Fin.Digits(c.IdentificationNumber));

        l.Movements = Scope.OfTenant(db, tenant, db.BankMovementSet).ToList();
        var pairs = l.Movements.ToDictionary(m => m.Id, m => PairByNumber(m, outgoing, incoming));
        PairByAmount(l.Movements, pairs, incoming);
        foreach (var m in l.Movements)
        {
            var (o, n) = pairs[m.Id];
            var contractor = n != null && (sub.Contains(n.Id) || (l.SupplierOf.TryGetValue(n.Id, out var c) && IsContractor(c)));
            l.Paired[m.Id] = (o, n, contractor);
            var cp = Norm(m.CounterpartyAccount);
            if (n != null && cp.Length > 0)
                (contractor ? l.ContractorAccounts : l.SupplierAccounts).Add(cp);
        }
        l.ContractorAccounts.UnionWith(l.CompanyByAccount.Where(kv => IsContractor(kv.Value)).Select(kv => kv.Key));
        return l;
    }

    private static (OutgoingInvoice Out, IncomingInvoice In) PairByNumber(BankMovement m, Dictionary<string, OutgoingInvoice> outgoing, Dictionary<string, IncomingInvoice> incoming)
    {
        var tokens = Tokens(m.Message).ToList();
        var o = m.Amount > 0m ? tokens.Select(t => outgoing.TryGetValue(t, out var oi) ? oi : null).FirstOrDefault(oi => oi != null) : null;
        var n = m.Amount < 0m
            ? tokens.Select(t => incoming.TryGetValue(t, out var ii) ? ii : null).FirstOrDefault(ii => ii != null && (ii.TotalWithTax == 0m
                || !string.Equals(ii.Currency?.Code ?? "CZK", m.Currency?.Code ?? "CZK", StringComparison.OrdinalIgnoreCase)
                || Math.Abs(m.Amount) <= Math.Abs(ii.TotalWithTax) + 1m))
            : null;
        return (o, n);
    }

    private static void PairByAmount(List<BankMovement> movements, Dictionary<Guid, (OutgoingInvoice Out, IncomingInvoice In)> pairs, Dictionary<string, IncomingInvoice> incoming)
    {
        var used = new HashSet<Guid>(pairs.Values.Where(p => p.In != null).Select(p => p.In.Id));
        var open = incoming.Values.Distinct().Where(i => !used.Contains(i.Id) && i.TotalWithTax != 0m).ToList();
        foreach (var m in movements.Where(m => m.Amount < 0m && pairs[m.Id].In == null).OrderBy(m => m.Date))
        {
            var best = Nearest(m, open.Where(i => !used.Contains(i.Id)));
            if (best == null) continue;
            used.Add(best.Id);
            pairs[m.Id] = (pairs[m.Id].Out, best);
        }
    }

    private static string CodeOf(Currency currency) => (currency?.Code ?? "CZK").Trim().ToUpperInvariant();

    private static IncomingInvoice Nearest(BankMovement m, IEnumerable<IncomingInvoice> open)
    {
        var (code, foreign) = Foreign(m.Message);
        var account = CodeOf(m.Currency);
        var day = m.Date.Date;
        DateTime DueOf(IncomingInvoice i) => (Fin.RealOrNull(i.DueDate) ?? Fin.RealOrNull(i.IssueDate) ?? m.Date).Date;
        double Distance(DateTime due) => Math.Abs((due - day).TotalDays);
        bool SameTotal(IncomingInvoice i) =>
            (CodeOf(i.Currency) == account && Math.Abs(Math.Abs(i.TotalWithTax) - Math.Abs(m.Amount)) <= 1m)
            || (code != null && CodeOf(i.Currency) == code && Math.Abs(Math.Abs(i.TotalWithTax) - foreign) <= 0.05m);

        return open.Where(i => SameTotal(i) && DueOf(i) >= day.AddDays(-45) && DueOf(i) <= day.AddDays(30))
            .Aggregate((IncomingInvoice)null, (best, i) => best == null || Distance(DueOf(i)) < Distance((Fin.RealOrNull(best.DueDate) ?? m.Date).Date) ? i : best);
    }

    public static string Classify(AppDatabase db, Tenant tenant)
    {
        if (!Scope.OfTenant(db, tenant, db.BankMovementSet).Any()) return App.Translations.MsgFinBankNone;
        var learned = Learn(db, tenant);
        var classes = ClassesOf(learned, RulesOf(db, tenant, learned));
        var rates = FinanceRates.Of(db, tenant);
        foreach (var m in learned.Movements)
            Apply(m, learned, classes[m.Id], rates);

        FinanceCache.Changed(db, tenant);
        var counts = learned.Movements.GroupBy(m => m.Class).ToDictionary(g => g.Key, g => g.Count());
        return string.Format(App.Translations.MsgFinBankMovements, learned.Movements.Count, string.Join(", ", Classes.Where(counts.ContainsKey).Select(c => $"{c} {counts[c]}")))
            + (rates.Missing.Count > 0 ? "; " + string.Format(App.Translations.MsgFinNoRate, string.Join(", ", rates.Missing)) : "");
    }

    private static Rules RulesOf(AppDatabase db, Tenant tenant, Learned learned)
    {
        var settings = TenantSettings.Of(db, tenant, warn: false);
        var rules = new Rules { Own = OwnAccounts(db, tenant), Fx = Accounts(settings?.FinanceFxAccounts), Owners = Accounts(settings?.FinanceOwnerAccounts) };
        rules.ContractorAccounts.UnionWith(learned.ContractorAccounts);
        rules.SupplierAccounts.UnionWith(learned.SupplierAccounts);
        foreach (var t in GroupTenants(db, tenant).Where(t => !TenantContext.Same(t, tenant)))
        {
            rules.Group.UnionWith(OwnAccounts(db, t));
            var other = Learn(db, t);
            rules.ContractorAccounts.UnionWith(other.ContractorAccounts);
            rules.ContractorAccounts.UnionWith(learned.CompanyByAccount.Where(kv => other.ContractorIds.Contains(Fin.Digits(kv.Value.IdentificationNumber))).Select(kv => kv.Key));
        }
        rules.Group.ExceptWith(rules.Own);
        rules.SupplierAccounts.ExceptWith(rules.ContractorAccounts);
        return rules;
    }

    private static Dictionary<Guid, string> ClassesOf(Learned learned, Rules rules)
    {
        var list = learned.Movements;
        var classes = list.ToDictionary(m => m.Id, m =>
        {
            var (o, n, contractor) = learned.Paired[m.Id];
            return ClassOf(m.Amount, m.CounterpartyAccount, TextOf(m), rules, contractor, n != null && !contractor, o != null);
        });

        var salaryAccounts = new HashSet<string>(list.Where(m => classes[m.Id] == Salary && m.Amount < 0m)
            .Select(m => Norm(m.CounterpartyAccount)).Where(a => a.Length > 0 && BankOf(a) != "0710"));
        foreach (var m in list.Where(m => classes[m.Id] == Other && m.Amount < 0m && learned.Paired[m.Id].In == null
            && salaryAccounts.Contains(Norm(m.CounterpartyAccount)) && !LoanText.IsMatch(TextOf(m))))
            classes[m.Id] = Salary;
        return classes;
    }

    private static void Apply(BankMovement m, Learned learned, string ruled, FinanceRates.Table rates)
    {
        var (o, n, _) = learned.Paired[m.Id];
        var manual = (m.ClassManual ?? "").Trim().ToUpperInvariant();
        var cls = Classes.Contains(manual) ? manual : ruled;
        if (m.Class != cls) m.Class = cls;
        if (m.OutgoingInvoice?.Id != o?.Id) m.OutgoingInvoice = o;
        if (m.IncomingInvoice?.Id != n?.Id) m.IncomingInvoice = n;
        var cp = Norm(m.CounterpartyAccount);
        var company = n != null && learned.SupplierOf.TryGetValue(n.Id, out var sc) ? sc : cp.Length > 0 && learned.CompanyByAccount.TryGetValue(cp, out var ac) ? ac : null;
        if (m.Company?.Id != company?.Id) m.Company = company;
        DateTime? period = cls == Salary ? PeriodOf(TextOf(m)) ?? Fin.MonthOf(m.Date).AddMonths(-1) : (DateTime?)null;
        if (m.Period != period) m.Period = period;
        var amountBase = rates.ToBase(m.Amount, m.Currency?.Code ?? rates.BaseCode, m.Date);
        if (m.AmountBase != amountBase) m.AmountBase = amountBase;
    }

    public sealed class Received
    {
        public bool Ok, Created;
        public string Message = "", Tenant = "", Key = "", Class = "";
    }

    private static string Prop(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var found = e.EnumerateObject().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Select(p => (JsonElement?)p.Value).FirstOrDefault();
        if (found is not JsonElement v) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString()
            : v.ValueKind is JsonValueKind.Null or JsonValueKind.Object or JsonValueKind.Array ? null : v.GetRawText();
    }

    private static JsonElement Obj(JsonElement e, string name) => e.ValueKind != JsonValueKind.Object ? default
        : e.EnumerateObject().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Object).Select(p => p.Value).FirstOrDefault();

    private static string AccountOf(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object) return "";
        var basic = Prop(a, "BasicPart");
        var bank = Prop(a, "BankCode");
        if (!string.IsNullOrWhiteSpace(basic) && !string.IsNullOrWhiteSpace(bank))
            return NormParts(Prop(a, "Prefix"), basic, bank);
        var iban = Norm(Prop(a, "IBAN"));
        return iban.Length > 0 ? iban : Norm(Prop(a, "BBAN"));
    }

    private static string First(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";

    private sealed record Transaction(decimal Amount, DateTime Date, bool Outgoing, bool Card, string Own, string Counterparty,
        string Message, string Name, string External, string Currency);

    private static string Parse(string json, out Transaction tx)
    {
        tx = null;
        JsonElement t;
        try { t = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json).RootElement; }
        catch (Exception ex) { return "the body is no JSON: " + ex.Message; }
        if (t.ValueKind != JsonValueKind.Object) return "the body must be one transaction object";
        var amount = decimal.TryParse(Prop(t, "TransactionAmount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var a) ? a : 0m;
        if (amount == 0m) return "no TransactionAmount";

        var type = (Prop(t, "Type") ?? "").Trim().ToUpperInvariant();
        if ((type == "OUTGOING" && amount > 0m) || (type == "INCOMING" && amount < 0m))
        {
            App.Log.Warning($"[Bank] webhook: the amount's sign does not fit the type {type}, turned");
            amount = -amount;
        }

        var day = (Prop(t, "BookingDate") ?? "").Trim();
        if (day.Length < 10 || !DateTime.TryParseExact(day.Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return "no BookingDate";
        var own = AccountOf(Obj(t, "SourceAccount"));
        if (own.Length == 0) return "no SourceAccount";
        var outgoing = amount < 0m;
        var side = outgoing ? "Creditor" : "Debtor";
        var message = First(Prop(t, "UnstructuredMessage"), Prop(t, "RemittanceInformationUnstructured"));
        var vs = (Prop(t, "VariableSymbol") ?? "").Trim();
        if (vs.Trim('0').Length > 0 && !message.Contains(vs)) message = (message + " VS " + vs).Trim();
        var party = First(Prop(t, side + "Name"));
        var card = party.StartsWith("Fio MC", StringComparison.OrdinalIgnoreCase) || message.StartsWith("Purchasing:", StringComparison.OrdinalIgnoreCase);
        var other = First(Prop(t, "OtherInformation"));
        var external = First(Prop(t, "EntryReference"), Prop(t, "TransactionId"), Prop(t, "Id"));
        if (external.Length == 0) return "no id of the transaction";
        var counterparty = First(Norm(Prop(t, side + "IBAN")), Norm(Prop(t, side + "BBAN")), AccountOf(Obj(t, side + "Account")));

        var name = other.Length > 0 && other != message ? other : card ? "" : party;
        tx = new Transaction(amount, date, outgoing, card, own, counterparty, message, name, external, Prop(t, "Currency"));
        return null;
    }

    private static string TenantOf(AppDatabase db, IBusinessContext<UserProfile> ctx, string own, out Tenant tenant)
    {
        tenant = TenantContext.Current(db, ctx);
        if (tenant != null && OwnAccounts(db, tenant).Contains(own)) return null;
        if (TenantContext.PayloadOf(TenantContext.UserOf(ctx))?.TokenId != null) return $"the account {own} is no bank account of the company of the token";
        var owners = Fin.Tenants(db).Where(x => x != null && x.Active && OwnAccounts(db, x).Contains(own)).ToList();
        tenant = owners.Count == 1 ? owners[0] : null;
        return owners.Count == 1 ? null : owners.Count == 0 ? $"the account {own} is no bank account of any company" : $"the account {own} belongs to {owners.Count} companies";
    }

    public const int MatchDays = 3;

    public static Received Receive(AppDatabase db, IBusinessContext<UserProfile> ctx, string json)
    {

        using var origin = Origins.As(Origin.INTEGRATION, Origins.FaktApp);
        var r = new Received();
        Tenant tenant = null;
        var error = Parse(json, out var tx);
        if (error == null) error = TenantOf(db, ctx, tx.Own, out tenant);
        if (error != null) { r.Message = error; return r; }
        r.Tenant = tenant.Code ?? "";
        if (!Fin.On(tenant)) { r.Message = $"{r.Tenant} has no Finance"; return r; }

        var code = First(tx.Currency, AccountCurrency(db, tenant, tx.Own), "CZK").ToUpperInvariant();
        var currency = db.CurrencySet.FirstOrDefault(c => c.Code == code);
        if (currency == null && code != "CZK") { r.Message = $"unknown currency {code}"; return r; }
        var (movement, what) = Store(db, tenant, tx, currency, r);
        return Done(db, tenant, movement, r, what);
    }

    private static (BankMovement, string) Store(AppDatabase db, Tenant tenant, Transaction tx, Currency currency, Received r)
    {
        var mine = Scope.OfTenant(db, tenant, db.BankMovementSet);
        var external = tx.External;
        var movement = mine.Where(m => m.ExternalId == external).ToList().FirstOrDefault(m => Norm(m.Account) == tx.Own);
        if (movement != null && !movement.Key.StartsWith(WebhookPrefix))
        {

            if (string.IsNullOrWhiteSpace(movement.CounterpartyName) && tx.Name.Length > 0) movement.CounterpartyName = tx.Name;
            if (string.IsNullOrWhiteSpace(movement.CounterpartyAccount) && tx.Counterparty.Length > 0) movement.CounterpartyAccount = tx.Counterparty;
            return (movement, "found");
        }
        if (movement == null)
        {
            movement = OfStatement(mine, tx);
            if (movement != null)
            {

                if (string.IsNullOrEmpty(movement.ExternalId)) movement.ExternalId = tx.External;
                if (string.IsNullOrWhiteSpace(movement.CounterpartyName) && tx.Name.Length > 0) movement.CounterpartyName = tx.Name;
                return (movement, "taken over");
            }
            movement = db.BankMovementSet.Add(new BankMovement
            {
                Tenant = tenant, TenantCode = tenant?.Code ?? "", Key = WebhookPrefix + tx.External, ExternalId = tx.External, Date = tx.Date, Account = tx.Own, Amount = tx.Amount,
                Class = "", ClassManual = "", CounterpartyAccount = "", CounterpartyName = "", Message = "", BankType = "",
            });
            r.Created = true;
        }
        movement.Date = tx.Date;
        movement.Amount = tx.Amount;
        movement.Currency = currency;
        movement.CounterpartyAccount = tx.Counterparty;
        movement.CounterpartyName = tx.Name;
        movement.Message = tx.Message;
        movement.BankType = tx.Card ? "Card transaction" : tx.Outgoing ? "Outgoing payment" : "Incoming payment";
        return (movement, r.Created ? "created" : "updated");
    }

    private static BankMovement OfStatement(IQueryable<BankMovement> mine, Transaction tx)
    {
        var amount = tx.Amount;
        var lo = tx.Date.AddDays(-MatchDays);
        var hi = tx.Date.AddDays(MatchDays);
        var candidates = mine.Where(m => m.Amount == amount && m.Date >= lo && m.Date <= hi).ToList()
            .Where(m => Norm(m.Account) == tx.Own && !m.Key.StartsWith(WebhookPrefix)
                && SamePayment(m, tx.External, tx.Date, tx.Counterparty, tx.Message)).ToList();
        return candidates.OrderBy(m => string.IsNullOrEmpty(m.ExternalId) ? 0 : 1).ThenBy(m => Math.Abs((m.Date.Date - tx.Date).TotalDays)).FirstOrDefault();
    }

    public const string WebhookPrefix = "fa-";

    private static Received Done(AppDatabase db, Tenant tenant, BankMovement movement, Received r, string what)
    {
        db.SaveChanges();
        Classify(db, tenant);
        FinanceCache.Save(db);
        r.Ok = true;
        r.Key = movement.Key ?? "";
        r.Class = movement.Class ?? "";
        r.Message = $"{what} {r.Key} in {r.Tenant}: {r.Class}";
        App.Log.Info("[Bank] " + r.Message);
        return r;
    }

    private static string AccountCurrency(AppDatabase db, Tenant tenant, string own) =>
        BankAccountsOf(db, tenant).FirstOrDefault(x => KeysOf(x).Contains(own))?.Currency?.Code;

    private static double DaysApart(BankMovement a, BankMovement b) => Math.Abs((a.Date.Date - b.Date.Date).TotalDays);

    private static bool SamePayment(BankMovement statement, string external, DateTime day, string counterpartyAccount, string message)
    {
        if (!string.IsNullOrEmpty(statement.ExternalId) && statement.ExternalId == external) return true;
        var theirs = Norm(statement.CounterpartyAccount);
        var other = Norm(counterpartyAccount);
        if (theirs.Length > 0 && theirs == other) return true;
        static bool Czech(string account) => Regex.IsMatch(account, @"^(\d+-)?\d+/\d{4}$");
        if (Czech(theirs) && Czech(other)) return false;
        if (string.IsNullOrEmpty(statement.ExternalId) || statement.Date.Date == day.Date) return true;

        static string Text(string s) => Regex.Replace(Regex.Replace(s ?? "", @"\s+", " ").Trim(), @" ?VS \d+$", "");
        return Text(message).Length > 0 && string.Equals(Text(statement.Message), Text(message), StringComparison.OrdinalIgnoreCase);
    }

    private static bool Near(BankMovement a, BankMovement b) => a.Amount == b.Amount && DaysApart(a, b) <= MatchDays && Norm(a.Account) == Norm(b.Account);

    public static int MergeReceived(AppDatabase db, Tenant tenant)
    {
        var received = Scope.OfTenant(db, tenant, db.BankMovementSet).Where(m => m.Key.StartsWith(WebhookPrefix)).ToList();
        if (received.Count == 0) return 0;
        var statement = Scope.OfTenant(db, tenant, db.BankMovementSet).Where(m => !m.Key.StartsWith(WebhookPrefix)).ToList();
        bool Fits(BankMovement m, BankMovement w) => Near(m, w) && SamePayment(m, w.ExternalId, w.Date, w.CounterpartyAccount, w.Message);
        var waiting = received.ToList();
        var merged = 0;
        foreach (var w in received)
        {

            var near = statement.Where(m => Fits(m, w)).ToList();
            var match = near.Where(m => string.IsNullOrEmpty(m.ExternalId) || m.ExternalId == w.ExternalId).OrderBy(m => DaysApart(m, w)).FirstOrDefault()
                ?? (near.Count >= waiting.Count(o => near.Any(m => Fits(m, o))) ? near.OrderBy(m => DaysApart(m, w)).FirstOrDefault() : null);
            if (match == null) continue;
            if (string.IsNullOrEmpty(match.ExternalId)) match.ExternalId = w.ExternalId;
            if (string.IsNullOrWhiteSpace(match.ClassManual) && !string.IsNullOrWhiteSpace(w.ClassManual)) match.ClassManual = w.ClassManual;
            statement.Remove(match);
            waiting.Remove(w);
            db.BankMovementSet.Delete(w);
            merged++;
        }
        return merged;
    }

    public static IQueryable<BankMovement> Movements(IQueryable<BankMovement> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var from = Fin.ThisMonth.AddMonths(-12);

        return Scope.Of(db, ctx, set).Where(m => m.Date >= from).ToList().AsQueryable().OrderByDescending(m => m.Date);
    }

    public static string SetClass(AppDatabase db, IBusinessContext<UserProfile> ctx, BankMovement movement, string cls)
    {
        var tenant = Fin.Current(db, ctx);
        if (movement == null || !TenantContext.Same(movement.Tenant, tenant))
            throw new BusinessException(App.Translations.FinBkSetClassNoMovement);
        var code = (cls ?? "").Trim().ToUpperInvariant();
        if (code.Length > 0 && !Classes.Contains(code))
            throw new BusinessException(string.Format(App.Translations.FinBkSetClassUnknown, string.Join(", ", Classes)));
        movement.ClassManual = code;
        db.SaveChanges();
        Classify(db, tenant);
        FinanceCache.Save(db);
        return code.Length == 0 ? App.Translations.FinBkSetClassCleared : string.Format(App.Translations.FinBkSetClassDone, ClassName(code));
    }

    public sealed class Cost
    {
        public Guid Id;
        public DateTime Date;
        public decimal Amount;
        public string ForeignCode = "";
        public decimal ForeignAmount;
        public string Class = "", Message = "", Counterparty = "";
        public Guid? Company;
        public string CompanyName = "";
        public MerchantInfo Merchant = new MerchantInfo();
    }

    public const string OwnerDeposit = "DEPOSIT", OwnerRepayment = "REPAYMENT", OwnerInterest = "INTEREST";
    public static readonly string[] OwnerKinds = { OwnerDeposit, OwnerRepayment, OwnerInterest };
    private static readonly Regex InterestText = new Regex(@"úrok|urok|interest", Ci);

    public static string OwnerKind(decimal amount, string text) =>
        amount >= 0m ? OwnerDeposit : InterestText.IsMatch(text ?? "") ? OwnerInterest : OwnerRepayment;

    public sealed class OwnerFlow
    {
        public string Kind;
        public DateTime Month;
        public decimal Amount;
        public int Count;
    }

    public static List<OwnerFlow> OwnerFlows(AppDatabase db, Tenant tenant, DateTime from, DateTime to)
    {
        var lo = Fin.MonthOf(from);
        var hi = Fin.MonthOf(to).AddMonths(1);
        return Scope.OfTenant(db, tenant, db.BankMovementSet)
            .Where(m => m.Class == Owner && m.Date >= lo && m.Date < hi)
            .Select(m => new { m.Date, m.Amount, m.AmountBase, m.Message, m.CounterpartyName }).ToList()
            .GroupBy(m => (Kind: OwnerKind(m.Amount, TextOf(m.Message, m.CounterpartyName)), Month: Fin.MonthOf(m.Date)))
            .Select(g => new OwnerFlow { Kind = g.Key.Kind, Month = g.Key.Month, Amount = g.Sum(x => x.AmountBase), Count = g.Count() })
            .OrderBy(f => f.Month).ThenBy(f => Array.IndexOf(OwnerKinds, f.Kind)).ToList();
    }

    private static string MonthKey(string merchant, DateTime day) => merchant + "|" + Fin.MonthOf(day).ToString("yyyyMM", CultureInfo.InvariantCulture);

    public static List<Cost> Undocumented(AppDatabase db, Tenant tenant, DateTime from, DateTime to)
    {
        var lo = Fin.MonthOf(from);
        var hi = Fin.MonthOf(to).AddMonths(1);
        var rows = Scope.OfTenant(db, tenant, db.BankMovementSet)
            .Where(m => m.Date >= lo && m.Date < hi && (m.Class == Contractor || m.Class == Other))
            .Select(m => new
            {
                m.Id, m.Date, m.Amount, m.AmountBase, m.Class, m.Message, m.CounterpartyName, m.CounterpartyAccount, m.BankType,
                In = (Guid?)m.IncomingInvoice.Id, Company = (Guid?)m.Company.Id, CompanyName = m.Company.Name,
            }).ToList();
        if (rows.Count == 0) return new List<Cost>();

        var documented = new HashSet<string>(Scope.OfTenant(db, tenant, db.BankMovementSet).Where(m => m.IncomingInvoice != null)
            .Select(m => m.CounterpartyAccount).ToList().Select(a => Norm(a)).Where(a => a.Length > 0));
        var invoices = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.Supplier != null && i.Supplier.Company != null && i.Status != IncomingInvoiceStatus.CANCELLED)
            .Select(i => new { Company = i.Supplier.Company.Id, i.Supplier.Company.Name, i.DueDate, i.IssueDate }).ToList();
        var documentedCompanies = new HashSet<Guid>(invoices.Select(i => i.Company));

        var documentedMonths = new HashSet<string>(invoices
            .Select(i => (Key: Merchant(i.Name, "", "", "").Key, Days: new[] { Fin.RealOrNull(i.IssueDate), Fin.RealOrNull(i.DueDate) }))
            .Where(x => !x.Key.StartsWith("x") && !x.Key.StartsWith("a"))
            .SelectMany(x => x.Days.Where(d => d.HasValue).Select(d => MonthKey(x.Key, d.Value))));
        return rows
            .Where(r => !r.In.HasValue && !documented.Contains(Norm(r.CounterpartyAccount)) && !(r.Company.HasValue && documentedCompanies.Contains(r.Company.Value)))
            .Select(r => (Row: r, Merchant: r.Company.HasValue ? null : Merchant(r.Message, r.CounterpartyName, r.CounterpartyAccount, r.BankType)))
            .Where(x => x.Merchant == null || !documentedMonths.Contains(MonthKey(x.Merchant.Key, x.Row.Date)))
            .Select(x =>
            {
                var r = x.Row;
                var (code, foreign) = Foreign(r.Message);
                return new Cost
                {
                    Id = r.Id, Date = r.Date, Amount = -r.AmountBase, Class = r.Class, Message = r.Message ?? "", Counterparty = r.CounterpartyName ?? "",
                    Company = r.Company, CompanyName = r.CompanyName ?? "",
                    ForeignCode = code ?? "", ForeignAmount = code == null ? 0m : Math.Sign(-r.Amount) * foreign,
                    Merchant = x.Merchant ?? new MerchantInfo { Key = "c" + r.Company.Value.ToString("N"), Name = r.CompanyName ?? "" },
                };
            }).ToList();
    }

    public sealed class Check
    {
        public string Currency = "CZK";
        public List<DateTime> Months = new List<DateTime>();
        public Dictionary<(string Cls, DateTime Month), decimal> Bank = new Dictionary<(string, DateTime), decimal>();
        public Dictionary<(string Cls, DateTime Month), decimal> Docs = new Dictionary<(string, DateTime), decimal>();
        public List<Cost> WithoutDocument = new List<Cost>();
        public int Movements;
    }

    public static List<(DateTime Date, DateTime Month, string Class, decimal AmountBase)> MovementsAround(AppDatabase db, Tenant tenant, DateTime from, DateTime to)
    {
        var hi = to.AddMonths(1);
        return Scope.OfTenant(db, tenant, db.BankMovementSet).Where(m => m.Date >= from.AddMonths(-1) && m.Date < hi.AddMonths(1))
            .Select(m => new { m.Date, m.Period, m.Class, m.AmountBase }).ToList()
            .Select(m => (m.Date, Fin.MonthOf(m.Class == Salary && m.Period.HasValue ? m.Period.Value : m.Date), m.Class ?? Other, m.AmountBase)).ToList();
    }

    public static Check BuildCheck(AppDatabase db, Tenant tenant, DateTime from, DateTime to)
    {
        var check = new Check { Currency = Fin.BaseCode(db, tenant) };
        (from, to, check.Months) = Fin.ReportMonths(from, to);
        if (check.Months.Count == 0) return check;
        var hi = to.AddMonths(1);
        var movements = MovementsAround(db, tenant, from, to);
        check.Movements = movements.Count(m => m.Date >= from && m.Date < hi);
        foreach (var m in movements.Where(m => m.Month >= from && m.Month <= to))
            Fin.Add(check.Bank, (m.Class, m.Month), m.AmountBase);
        AddDocuments(check, db, tenant, from, to);
        check.WithoutDocument = Undocumented(db, tenant, from, to);
        return check;
    }

    private static void AddDocuments(Check check, AppDatabase db, Tenant tenant, DateTime from, DateTime to)
    {
        var groupIds = GroupIds(db, GroupTenants(db, tenant).Where(t => !TenantContext.Same(t, tenant)));
        var model = FinanceBreakdown.Cached(db, tenant, from, to);

        var vatOf = Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => e.Scenario == null && e.Month >= from.AddMonths(-FinanceBreakdown.ReserveMonths) && e.Month <= to)
            .Select(e => new { e.SourceKey, e.AmountBase, e.VatBase, Ic = e.Company.IdentificationNumber }).ToList()
            .GroupBy(e => string.Join(":", (e.SourceKey ?? "").Split(':').Take(2)))
            .ToDictionary(g => g.Key, g => (Net: g.Sum(e => e.AmountBase), Vat: g.Sum(e => e.VatBase), Ic: g.Select(e => e.Ic).FirstOrDefault(ic => ic != null)));
        foreach (var r in model.Rows.Where(r => r.Rule != FinanceBreakdown.RuleBank))
        {

            var known = vatOf.TryGetValue(r.DocKey, out var d);
            var gross = known && d.Net != 0m ? Fin.R2(r.Amount * (1m + d.Vat / d.Net)) : r.Amount;
            var ic = known ? Fin.Digits(d.Ic) : "";
            var cls = ic.Length >= 6 && groupIds.Contains(ic) ? Internal
                : r.Revenue ? Revenue : r.Group == FinanceBreakdown.Salaries ? Salary : r.Group == FinanceBreakdown.Development ? Contractor : Other;
            Fin.Add(check.Docs, (cls, r.Month), r.Revenue ? gross : -gross);
        }
    }

    public const string Stylesheet = ".fbk{border-collapse:collapse;font-size:12px;width:100%;background:var(--jv-component-layout-surface-background);color:var(--jv-surface-primary-primaryText)}"
        + ".fbk th,.fbk td{padding:3px 5px;border-bottom:1px solid var(--jv-component-datagrid-row-borderColor);text-align:right;white-space:nowrap}"
        + ".fbk th{color:var(--jv-surface-primary-secondaryText);font-weight:600;background:var(--jv-component-datagrid-header-background)}.fbk td.l,.fbk th.l{text-align:left;white-space:normal}"
        + ".fbk tr.sum td{font-weight:700;border-top:2px solid color-mix(in srgb,var(--jv-surface-primary-secondaryText) 55%,transparent)}"
        + ".fbk tr.grp td{font-weight:700;background:var(--jv-color-secondary-lightest)}.fbk td.ind{padding-left:18px;color:var(--jv-surface-primary-secondaryText)}.fbk .neg{color:var(--jv-color-danger-darkest)}"
        + ".fbk .warn{color:var(--jv-color-warning-darkest);font-weight:600}.fbk a{color:var(--jv-color-primary-dark);text-decoration:none}"
        + ".fbk tr.diff td{font-style:italic}.fbkwrap{overflow-x:auto;max-width:100%}.fbk .small{font-size:11.5px;color:var(--jv-surface-primary-secondaryText)}"

        + ".fbkwrap .fbk td:first-child,.fbkwrap .fbk th:first-child{position:sticky;left:0;z-index:1;background:var(--jv-component-layout-surface-background)}"
        + ".fbkwrap .fbk th:first-child{background:var(--jv-component-datagrid-header-background)}.fbkwrap .fbk tr.grp td:first-child{background:var(--jv-color-secondary-lightest)}"
        + ".fbk th.cur{scroll-initial-target:nearest;scroll-snap-align:end}";

    private static string Cell(decimal v, string cls = "", bool colour = true) => $"<td class=\"{(colour && v < 0m ? "neg " : "")}{cls}\">{(Math.Round(v, 0) == 0m ? "–" : Fin.N0(v))}</td>";

    public static string ClassName(string cls) => cls switch
    {
        Revenue => App.Translations.FinBkRevenue,
        Contractor => App.Translations.FinBkContractors,
        Salary => App.Translations.FinBkSalaries,
        Other => App.Translations.FinBkOther,
        Internal => App.Translations.FinBkInternal,
        Fx => App.Translations.FinBkFx,
        Own => App.Translations.FinBkOwn,
        Vat => App.Translations.FinBkVat,
        Tax => App.Translations.FinBkTax,
        Owner => App.Translations.FinBkOwner,
        _ => cls ?? "",
    };

    public static void Head(StringBuilder sb, IEnumerable<DateTime> months, string first)
    {
        sb.Append("<div class=\"fbkwrap\"><table class=\"fbk\"><tr><th class=\"l\">").Append(Fin.H(first)).Append("</th>");
        foreach (var m in months) sb.Append(m == Fin.ThisMonth ? "<th class=\"cur\">" : "<th>").Append(Fin.H(Fin.MonthHead(m))).Append("</th>");
        sb.Append("<th>").Append(Fin.H(App.Translations.FinBdTotal)).Append("</th></tr>");
    }

    public static void Line(StringBuilder sb, IList<DateTime> months, string label, Func<DateTime, decimal> value, string rowCls = "", string labelCls = "l", bool colour = true)
    {
        sb.Append($"<tr class=\"{rowCls}\"><td class=\"{labelCls}\">").Append(Fin.H(label)).Append("</td>");
        decimal total = 0m;
        foreach (var m in months) { var v = value(m); total += v; sb.Append(Cell(v, "", colour)); }
        sb.Append(Cell(total, "", colour)).Append("</tr>");
    }

    private static void Group(StringBuilder sb, IList<DateTime> months, string label) =>
        sb.Append("<tr class=\"grp\"><td class=\"l\">").Append(Fin.H(label)).Append("</td>").Append(string.Concat(Enumerable.Repeat("<td></td>", months.Count + 1))).Append("</tr>");

    private static string Table(Check check, string first, Action<StringBuilder> rows)
    {
        var sb = new StringBuilder();
        Head(sb, check.Months, first);
        rows(sb);
        return sb.Append("</table></div>").ToString();
    }

    public static Check CheckOf(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return null;
        var tenant = Fin.Current(db, ctx);
        var (from, to) = FinanceQuery.Range(view);
        return FinanceQuery.Cached(db, $"bk:{tenant?.Id}:{from:yyyyMM}:{to:yyyyMM}", () => BuildCheck(db, tenant, from, to));
    }

    public static bool HasMovements(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view) => CheckOf(db, ctx, view)?.Movements > 0;

    public static bool NoMovements(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view) => CheckOf(db, ctx, view)?.Movements == 0;

    public static string CheckNote(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {
        var check = CheckOf(db, ctx, view);
        return check == null ? "" : string.Format(App.Translations.FinBkNote, Fin.CurrencyText(check.Currency));
    }

    public static string CheckOperatingHtml(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {
        if (!HasMovements(db, ctx, view)) return "";
        var check = CheckOf(db, ctx, view);
        return Table(check, "", sb =>
        {
            foreach (var cls in Operating)
            {
                Group(sb, check.Months, ClassName(cls));
                Line(sb, check.Months, App.Translations.FinBkDocs, m => Fin.Get(check.Docs, (cls, m)), "", "l ind");
                Line(sb, check.Months, App.Translations.FinBkBank, m => Fin.Get(check.Bank, (cls, m)), "", "l ind");
                Line(sb, check.Months, App.Translations.FinBkDifference, m => Fin.Get(check.Bank, (cls, m)) - Fin.Get(check.Docs, (cls, m)), "diff", "l ind", colour: false);
            }
        });
    }

    public static string CheckApartHtml(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {
        if (!HasMovements(db, ctx, view)) return "";
        var check = CheckOf(db, ctx, view);
        return Table(check, "", sb =>
        {
            foreach (var cls in Apart)
                Line(sb, check.Months, ClassName(cls), m => Fin.Get(check.Bank, (cls, m)));
            Line(sb, check.Months, App.Translations.FinBkInternalDocs, m => Fin.Get(check.Docs, (Internal, m)), "", "l ind");
        });
    }

    public static bool HasWithoutDocument(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view) =>
        HasMovements(db, ctx, view) && CheckOf(db, ctx, view).WithoutDocument.Count > 0;

    private static decimal Spent(IEnumerable<Cost> costs, DateTime month) => -costs.Where(c => Fin.MonthOf(c.Date) == month).Sum(c => c.Amount);

    public static string CheckWithoutDocumentHtml(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceView view)
    {
        if (!HasWithoutDocument(db, ctx, view)) return "";
        var check = CheckOf(db, ctx, view);
        return Table(check, App.Translations.FinBdSupplier, sb =>
        {
            foreach (var g in check.WithoutDocument.GroupBy(c => c.Merchant.Key).OrderByDescending(g => g.Sum(c => c.Amount)))
            {
                var first = g.First();
                var kind = first.Class == Contractor ? App.Translations.FinBkContractors : CategoryName(first.Merchant.Category);
                Line(sb, check.Months, first.Merchant.Name + " (" + kind + ")", m => Spent(g, m));
            }
            Line(sb, check.Months, App.Translations.FinBdTotal, m => Spent(check.WithoutDocument, m), "sum");
        });
    }
}
