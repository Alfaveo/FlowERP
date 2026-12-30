namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using System.Text.RegularExpressions;

public static class FinanceBreakdown
{
    public const int ReserveMonths = 6, HistoryMonths = 24;

    public const string Subscription = "SUBSCRIPTION", Projects = "PROJECTS", Unclassified = "UNCLASSIFIED";
    public const string Development = "DEVELOPMENT", Salaries = "SALARIES", OtherCosts = "OTHER";
    public const string RuleLink = "LINK", RuleService = "SERVICE", RuleRepeated = "REPEATED", RuleKeyword = "KEYWORD", RuleCase = "CASE", RuleNone = "NONE";
    public const string RuleCategory = "CATEGORY", RuleContractor = "CONTRACTOR", RuleHire = "HIRE", RuleOther = "OTHER", RuleInvoice = "INVOICE", RuleBank = "BANK", RuleExpected = "EXPECTED";

    public sealed class Row
    {
        public bool Revenue;
        public string Group = "", Rule = "";
        public DateTime Month;
        public DateTime? Due;
        public decimal Amount;
        public string PartyKey = "", Party = "", PartyUrl = "";
        public string Doc = "", DocUrl = "", Text = "";

        public string Item = "", Kind = "", Who = "", WhoUrl = "", DocKey = "";
        public bool Correction;
        public Guid? Plan;

        public string ForeignCode = "";
        public decimal ForeignAmount;

        public string Context = "";

        public bool Advance;
        public string Settles = "";

        public DateTime? Taxable;
    }

    public sealed class Model
    {
        public string Currency = "CZK";
        public DateTime From, To;
        public List<DateTime> Months = new List<DateTime>();
        public List<Row> Rows = new List<Row>();
    }

    private const RegexOptions Ci = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex PeriodicWords = new Regex(@"\b(licen[cs]\w*|sla|support\w*|podpor\w*|hosting\w*|paušál\w*|pausal\w*|předplatn\w*|predplatn\w*|subscription\w*|měsíční\w*|mesicni\w*|monthly)\b", Ci);
    private static readonly Regex ProjectWords = new Regex(@"\b(vývoj\w*|vyvoj\w*|develop\w*|implement\w*|analýz\w*|analyz\w*|konzultac\w*|consulting|workshop\w*|školení|skoleni|zaškolení|zaskoleni|programov\w*|migrac\w*|migration\w*|integrac\w*|integration\w*|nasazení|nasazeni|deployment|projekt\w*|project\w*|investigac\w*|splátk\w*|splatk\w*|installment\w*|etap\w*|fáze|faze|milník\w*|milnik\w*|milestone\w*)\b", Ci);

    private static readonly Regex InstalmentWords = new Regex(@"\b(splátk\w*|splatk\w*|záloh\w*|zaloh\w*|etap\w*|fáze|faze|milník\w*|milnik\w*|milestone\w*|installment\w*|instalment\w*|tranche\w*|stage)\b|\b\d+\s*\.\s*(splátk|splatk|část|cast|díl|dil)|\b\d+(st|nd|rd|th)\b", Ci);
    private static readonly Regex Numbers = new Regex(@"[0-9]+", RegexOptions.CultureInvariant);
    private static readonly Regex NotLetters = new Regex(@"[^\p{L}]+", RegexOptions.CultureInvariant);
    private static readonly int[] Steps = { 1, 2, 3, 6, 12 };
    private static readonly HashSet<string> ProjectKinds = new HashSet<string> { nameof(ProcessKind.PROJECT), nameof(ProcessKind.SERVICE), nameof(ProcessKind.GOODS), nameof(ProcessKind.CUSTOM) };

    private static string Normalized(string text) =>
        NotLetters.Replace(Numbers.Replace((text ?? "").ToLowerInvariant(), " "), " ").Trim();

    private static bool IsRegular(IEnumerable<DateTime> months)
    {
        var m = months.Select(d => d.Year * 12 + d.Month).Distinct().OrderBy(x => x).ToList();
        if (m.Count < 3) return false;
        var gaps = m.Zip(m.Skip(1), (a, b) => b - a).ToList();
        var step = gaps.GroupBy(g => g).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        var off = gaps.Where(g => g != step).ToList();
        return Steps.Contains(step) && (off.Count == 0 || (off.Count == 1 && Math.Abs(off[0] - step) <= 1));
    }

    private static readonly (string Code, Regex Words)[] Kinds =
    {
        ("SLA", new Regex(@"\bsla\b", Ci)),
        ("LICENCE", new Regex(@"\b(licen[cs]\w*|license\w*)", Ci)),
        ("SUPPORT", new Regex(@"\b(support\w*|podpor\w*)", Ci)),
        ("HOSTING", new Regex(@"\b(hosting\w*|server\w*|cloud\w*)", Ci)),
    };

    private static string ItemKind(string text, string serviceName) =>
        Kinds.FirstOrDefault(k => k.Words.IsMatch(text ?? "")).Code
        ?? Kinds.FirstOrDefault(k => k.Words.IsMatch(serviceName ?? "")).Code
        ?? "T:" + Normalized(string.IsNullOrWhiteSpace(text) ? serviceName : text);

    public static string SubscriptionKind(string name, string serviceName) =>
        ItemKind(SubscriptionPeriod.BaseName(name, serviceName), serviceName);

    private static bool Has(Regex words, string text) => !string.IsNullOrWhiteSpace(text) && words.IsMatch(text);
    private static bool IsInstalment(string text) => Has(InstalmentWords, text);

    private static (string Group, string Rule) Classify(bool linked, string serviceType, string serviceName, bool repeated, string text, string kind)
    {
        if (linked) return (Subscription, RuleLink);
        if (serviceType == nameof(ServiceType.SUBSCRIPTION)) return (Subscription, RuleService);
        if (repeated) return (Subscription, RuleRepeated);
        if (Has(PeriodicWords, text) || Has(PeriodicWords, serviceName)) return (Subscription, RuleKeyword);
        if (serviceType == nameof(ServiceType.SERVICE)) return (Projects, RuleService);
        if (Has(ProjectWords, text) || Has(ProjectWords, serviceName) || IsInstalment(text)) return (Projects, RuleKeyword);
        if (kind != null && ProjectKinds.Contains(kind)) return (Projects, RuleCase);
        if (kind == nameof(ProcessKind.SUBSCRIPTION)) return (Subscription, RuleCase);
        return (Unclassified, RuleNone);
    }

    private static (string Group, string Rule) CostGroup(Doc category, bool contractor) =>
        category?.Number == "SUB" ? (Development, RuleCategory) : contractor ? (Development, RuleContractor) : (OtherCosts, RuleOther);

    private static DateTime DueOfIssued(Doc d) =>
        Fin.RealOrNull(d.Due) ?? (Fin.RealOrNull(d.Issue) ?? Fin.RealOrNull(d.Tax) ?? d.Created.Date).AddDays(14);

    private static DateTime DueOfIncoming(Doc d) =>
        Fin.RealOrNull(d.Due) ?? (Fin.RealOrNull(d.Tax) ?? Fin.RealOrNull(d.Issue) ?? d.Created.Date).AddDays(14);

    private static Guid? IdAt(string key, int index)
    {
        var parts = (key ?? "").Split(':');
        return parts.Length > index && Guid.TryParse(parts[index], out var g) ? g : (Guid?)null;
    }

    public static string Url(string url) => string.IsNullOrEmpty(url) ? "" : Fin.Relative(url);

    private static readonly FinanceCache<Model> Models = new FinanceCache<Model>();

    public static Model Cached(AppDatabase db, Tenant tenant, DateTime from, DateTime to) =>
        Models.Get(tenant, $"{from:yyyyMM}|{to:yyyyMM}|{Fin.ThisMonth:yyyyMM}", () => Build(db, tenant, from, to));

    private sealed class Entry
    {
        public string Key = "", Name = "";
        public DateTime Month;
        public DateTime? Cash;
        public decimal Amount, AmountBase;
        public Guid? Company, Sale, PlanItem, Category, Currency;
    }

    private sealed class Doc
    {
        public Guid Id;
        public string Number = "", Name = "";
        public DateTime? Due, Issue, Tax;
        public DateTime Created;
        public Guid? Ref1, Ref2;
    }

    private static List<Guid> Present(IEnumerable<Guid?> ids) => ids.Where(g => g.HasValue).Select(g => g.Value).Distinct().ToList();
    private static Dictionary<Guid, Doc> ById(IQueryable<Doc> docs) => docs.ToList().ToDictionary(d => d.Id);
    private static T Of<T>(Dictionary<Guid, T> d, Guid? id) where T : class => id.HasValue && d.TryGetValue(id.Value, out var x) ? x : null;
    private static string CategoryKey(Doc category) => "cat:" + (category?.Id.ToString() ?? "");

    public static Model Build(AppDatabase db, Tenant tenant, DateTime from, DateTime to)
    {
        var model = new Model { Currency = Fin.BaseCode(db, tenant) };
        (model.From, model.To, model.Months) = Fin.ReportMonths(from, to);
        if (model.Months.Count > 0) new Builder(db, tenant, model).Run();
        return model;
    }

    private sealed class Builder
    {
        private readonly AppDatabase db;
        private readonly Tenant tenant;
        private readonly Model model;
        private readonly DateTime lo;
        private readonly List<Entry> invoiceRows, noteRows, otherRevenue, incomingRows, recurringRows, orderCostRows;
        private Dictionary<Guid, Doc> notes, noteItems, invoices, items, orderCosts, sales, incoming, lines, planItems, categories, companies, contractors;
        private Dictionary<Guid, string> serviceNames, serviceTypes, subscriptionKinds;
        private HashSet<Guid> fromSubscription, projectProcesses, subscriptionProcesses, hireItems, contractorCompanies;
        private HashSet<string> contractorIds, repeatedKeys;

        private Dictionary<string, decimal> lineTotals;

        private readonly Dictionary<Guid, Row> itemRows = new Dictionary<Guid, Row>();
        private readonly List<(Guid Invoice, Row Row)> invoiceLines = new List<(Guid, Row)>();
        private ILookup<Guid, Row> invoiceGroups;

        public Builder(AppDatabase db, Tenant tenant, Model model)
        {
            this.db = db;
            this.tenant = tenant;
            this.model = model;
            lo = model.From.AddMonths(-ReserveMonths);
            var history = model.From.AddMonths(-HistoryMonths);
            invoiceRows = Load(FinanceEntryKind.REVENUE, history, e => e.Source == FinanceSource.OUT_INVOICE);
            noteRows = Load(FinanceEntryKind.REVENUE, lo, e => e.Source == FinanceSource.CREDIT_NOTE);
            otherRevenue = Load(FinanceEntryKind.REVENUE, lo, e => e.Source != FinanceSource.OUT_INVOICE && e.Source != FinanceSource.CREDIT_NOTE);
            incomingRows = Load(FinanceEntryKind.COST, lo, e => e.Source == FinanceSource.IN_INVOICE);
            recurringRows = Load(FinanceEntryKind.COST, lo, e => e.Source == FinanceSource.RECURRING);
            orderCostRows = Load(FinanceEntryKind.COST, lo, e => e.Source != FinanceSource.IN_INVOICE && e.Source != FinanceSource.RECURRING);
            LoadRevenueDocuments();
            LoadCostDocuments();
            LoadParties();
            lineTotals = invoiceRows.GroupBy(e => LineKey(e.Key)).ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));
            repeatedKeys =new HashSet<string>(invoiceRows.Where(e => !IsInstalment(ItemText(e)))
                .GroupBy(RepeatKey).Where(g => IsRegular(g.Select(e => e.Month))).Select(g => g.Key));
        }

        private List<Entry> Load(FinanceEntryKind kind, DateTime start, Expression<Func<FinanceEntry, bool>> source)
        {
            var hi = model.To;
            return Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => e.Scenario == null)
            .Where(e => e.Kind == kind && e.Month >= start && e.Month <= hi).Where(source)
            .Select(e => new Entry
            {
                Key = e.SourceKey,
                Name = e.Name,
                Month = e.Month,
                Cash = e.CashDate,
                Amount = e.Amount,
                AmountBase = e.AmountBase,
                Company = (Guid?)e.Company.Id,
                Sale = (Guid?)e.Sale.Id,
                PlanItem = (Guid?)e.PlanItem.Id,
                Category = (Guid?)e.CostCategory.Id,
                Currency = (Guid?)e.Currency.Id,
            }).ToList();
        }

        private static IEnumerable<Guid?> Keys(IEnumerable<Entry> rows, int index) => rows.Select(e => IdAt(e.Key, index));

        private void LoadRevenueDocuments()
        {
            var noteIds = Present(Keys(noteRows, 1));
            notes = ById(db.CreditNoteSet.Where(n => noteIds.Contains(n.Id))
                .Select(n => new Doc { Id = n.Id, Number = n.Number, Tax = (DateTime?)n.TaxPointDate, Issue = (DateTime?)n.IssueDate, Ref1 = (Guid?)n.Invoice.Id }));
            var noteItemIds = Present(Keys(noteRows, 2));
            noteItems = ById(db.CreditNoteItemSet.Where(i => noteItemIds.Contains(i.Id)).Select(i => new Doc { Id = i.Id, Name = i.Name, Ref1 = (Guid?)i.InvoiceItem.Id }));
            var invoiceIds = Present(Keys(invoiceRows, 1).Concat(notes.Values.Select(n => n.Ref1)));
            invoices = ById(db.OutgoingInvoiceSet.Where(i => invoiceIds.Contains(i.Id))
                .Select(i => new Doc { Id = i.Id, Number = i.Number, Due = (DateTime?)i.DueDate, Issue = (DateTime?)i.IssueDate, Tax = (DateTime?)i.TaxPointDate, Created = i.DateCreated }));
            var itemIds = Present(Keys(invoiceRows, 2).Concat(noteItems.Values.Select(i => i.Ref1)));
            items = ById(db.OutgoingInvoiceItemSet.Where(i => itemIds.Contains(i.Id))
                .Select(i => new Doc { Id = i.Id, Name = i.Name, Ref1 = (Guid?)i.Service.Id, Ref2 = (Guid?)i.SalesSubscription.Id }));
            fromSubscription = new HashSet<Guid>(db.SalesOrderItemSet
                .Where(l => l.SalesSubscription != null && l.OutgoingInvoiceItem != null && itemIds.Contains(l.OutgoingInvoiceItem.Id))
                .Select(l => l.OutgoingInvoiceItem.Id).ToList());
            LoadServices();
            LoadCases();
        }

        private void LoadServices()
        {
            var serviceIds = Present(items.Values.Select(i => i.Ref1));
            var services = db.ServiceSet.Where(s => serviceIds.Contains(s.Id))
                .Select(s => new { s.Id, s.Name, IsSubscription = s.Type == ServiceType.SUBSCRIPTION, IsService = s.Type == ServiceType.SERVICE }).ToList();
            serviceNames = services.ToDictionary(s => s.Id, s => s.Name);
            serviceTypes = services.Where(s => s.IsSubscription || s.IsService)
                .ToDictionary(s => s.Id, s => s.IsSubscription ? nameof(ServiceType.SUBSCRIPTION) : nameof(ServiceType.SERVICE));

            var lineSubIds = Present(items.Values.Select(i => i.Ref2));
            subscriptionKinds = db.SalesSubscriptionSet.Where(s => lineSubIds.Contains(s.Id)).Select(s => new { s.Id, s.Name, s.InvoiceText, Service = s.Service.Name }).ToList()
                .ToDictionary(s => s.Id, s => SubscriptionKind(string.IsNullOrWhiteSpace(s.InvoiceText) ? s.Name : s.InvoiceText, s.Service));
        }

        private void LoadCases()
        {
            var orderCostIds = Present(Keys(orderCostRows, 1));
            orderCosts = ById(db.SalesOrderCostSet.Where(c => orderCostIds.Contains(c.Id)).Select(c => new Doc { Id = c.Id, Name = c.Name, Ref1 = (Guid?)c.Order.Sale.Id }));
            var saleIds = Present(invoiceRows.Concat(noteRows).Concat(otherRevenue).Select(e => e.Sale).Concat(orderCosts.Values.Select(c => c.Ref1)));
            sales = ById(db.SaleSet.Where(s => saleIds.Contains(s.Id)).Select(s => new Doc { Id = s.Id, Number = s.RunningNumber, Name = s.Name, Ref1 = (Guid?)s.Process.Id }));
            var processIds = Present(sales.Values.Select(s => s.Ref1));
            projectProcesses = new HashSet<Guid>(db.ProcessSet.Where(p => processIds.Contains(p.Id)
                && (p.Kind == ProcessKind.PROJECT || p.Kind == ProcessKind.SERVICE || p.Kind == ProcessKind.GOODS || p.Kind == ProcessKind.CUSTOM)).Select(p => p.Id).ToList());
            subscriptionProcesses = new HashSet<Guid>(db.ProcessSet.Where(p => processIds.Contains(p.Id) && p.Kind == ProcessKind.SUBSCRIPTION).Select(p => p.Id).ToList());
        }

        private void LoadCostDocuments()
        {
            var inIds = Present(Keys(incomingRows, 1));
            incoming = ById(db.IncomingInvoiceSet.Where(i => inIds.Contains(i.Id))
                .Select(i => new Doc { Id = i.Id, Number = i.Number, Name = i.Note, Due = (DateTime?)i.DueDate, Issue = (DateTime?)i.IssueDate, Tax = (DateTime?)i.TaxPointDate, Created = i.DateCreated, Ref1 = (Guid?)i.Supplier.Company.Id }));
            var lineIds = Present(Keys(incomingRows, 2));
            lines = ById(db.IncomingInvoiceItemSet.Where(l => lineIds.Contains(l.Id)).Select(l => new Doc { Id = l.Id, Name = l.Name, Number = l.Description, Ref1 = (Guid?)l.CostCategory.Id }));
            var itemPlanIds = Present(recurringRows.Concat(otherRevenue).Select(e => e.PlanItem));
            planItems = ById(db.FinanceItemSet.Where(i => itemPlanIds.Contains(i.Id)).Select(i => new Doc { Id = i.Id, Name = i.Name, Ref1 = (Guid?)i.Company.Id, Ref2 = (Guid?)i.Person.Id }));
            hireItems = new HashSet<Guid>(db.FinanceItemSet.Where(i => itemPlanIds.Contains(i.Id) && i.Method == FinanceMethod.HIRE).Select(i => i.Id).ToList());
            var categoryIds = Present(incomingRows.Concat(recurringRows).Concat(orderCostRows).Select(e => e.Category).Concat(lines.Values.Select(l => l.Ref1)));
            categories = ById(db.CostCategorySet.Where(c => categoryIds.Contains(c.Id)).Select(c => new Doc { Id = c.Id, Number = c.Code, Name = c.Name }));
        }

        private void LoadParties()
        {
            var companyIds = Present(invoiceRows.Concat(noteRows).Concat(otherRevenue).Concat(incomingRows).Concat(recurringRows).Select(e => e.Company)
                .Concat(incoming.Values.Select(i => i.Ref1)).Concat(planItems.Values.Select(i => i.Ref1)));
            companies = ById(db.CompanySet.Where(c => companyIds.Contains(c.Id)).Select(c => new Doc { Id = c.Id, Name = c.Name, Number = c.IdentificationNumber }));
            contractors = ById(Scope.OfTenant(db, tenant, db.PersonSet).Where(p => p.Type == PersonType.CONTRACTOR)
                .Select(p => new Doc { Id = p.Id, Name = p.Name, Number = p.IdentificationNumber, Ref1 = (Guid?)p.Company.Id }));
            contractorCompanies = new HashSet<Guid>(Present(contractors.Values.Select(p => p.Ref1)));
            contractorIds = new HashSet<string>(contractors.Values.Select(p => Fin.Digits(p.Number)).Where(s => s.Length >= 6));
        }

        private bool IsContractor(Guid? company) => company.HasValue && (contractorCompanies.Contains(company.Value)
            || (companies.TryGetValue(company.Value, out var c) && contractorIds.Contains(Fin.Digits(c.Number))));
        private string CompanyName(Guid? id) => Of(companies, id)?.Name ?? "";
        private static string CompanyUrl(Guid? id) => id.HasValue ? Url(App.Urls.Pages.Company_detail.Generate(id.Value)) : "";
        private string ServiceName(Doc item) => item?.Ref1 is Guid s && serviceNames.TryGetValue(s, out var name) ? name : null;
        private string ItemText(Entry e) => Of(items, IdAt(e.Key, 2))?.Name ?? e.Name;
        private static string PlanUrl(Doc plan) => plan == null ? "" : Url(App.Urls.Pages.Finance_Item_detail.Generate(plan.Id));

        private string KindOf(Guid? sale)
        {
            var process = Of(sales, sale)?.Ref1;
            if (!process.HasValue) return null;
            return projectProcesses.Contains(process.Value) ? nameof(ProcessKind.PROJECT)
                : subscriptionProcesses.Contains(process.Value) ? nameof(ProcessKind.SUBSCRIPTION) : "";
        }

        private (string, string) ClassifyItem(Doc item, string text, Guid? sale, bool repeated)
        {
            var serviceType = item?.Ref1 is Guid s && serviceTypes.TryGetValue(s, out var type) ? type : null;
            var linked = item != null && (item.Ref2.HasValue || fromSubscription.Contains(item.Id));
            return Classify(linked, serviceType, ServiceName(item), repeated, text, KindOf(sale));
        }

        private static string CustomerPrefix(Guid? company, string text) => (company?.ToString() ?? "-") + "|" + Normalized(text) + "|";

        private static string LineKey(string key) => string.Join(":", (key ?? "").Split(':').Take(3));
        private string RepeatKey(Entry e) => CustomerPrefix(e.Company, ItemText(e))
            + Math.Round(lineTotals.TryGetValue(LineKey(e.Key), out var total) ? total : e.Amount, 0).ToString(CultureInfo.InvariantCulture) + "|" + (e.Currency?.ToString() ?? "");

        public void Run()
        {
            foreach (var e in invoiceRows.Where(e => e.Month >= lo)) Add(InvoiceRow(e));
            invoiceGroups = invoiceLines.ToLookup(x => x.Invoice, x => x.Row);
            foreach (var e in noteRows) Add(NoteRow(e));
            foreach (var e in otherRevenue) Add(OtherRevenueRow(e));
            foreach (var e in incomingRows) Add(IncomingRow(e));
            foreach (var e in recurringRows) Add(RecurringRow(e));
            foreach (var e in orderCostRows) Add(OrderCostRow(e));

            foreach (var c in FinanceBank.Undocumented(db, tenant, model.From, model.To)) Add(BankRow(c));
        }

        private void Add(Row row)
        {
            row.Month = Fin.MonthOf(row.Due ?? row.Month);
            if (row.Month >= model.From && row.Month <= model.To) model.Rows.Add(row);
        }

        private Row Revenue(Entry e) => new Row
        {
            Revenue = true,
            Amount = e.AmountBase,
            Text = e.Name ?? "",
            PartyKey = e.Company?.ToString() ?? "",
            Party = CompanyName(e.Company),
            PartyUrl = CompanyUrl(e.Company),
            Who = CompanyName(e.Company),
            WhoUrl = CompanyUrl(e.Company)
        };

        private Row InvoiceRow(Entry e)
        {
            var inv = Of(invoices, IdAt(e.Key, 1));
            var item = Of(items, IdAt(e.Key, 2));
            var text = item?.Name ?? e.Name;
            var row = Revenue(e);
            row.Due = inv != null ? DueOfIssued(inv) : e.Cash ?? e.Month;
            row.Doc = inv?.Number ?? "";
            row.DocUrl = inv == null ? "" : Url(App.Urls.Pages.Outgoing_Invoice_detail.Generate(inv.Id));
            if (item != null) row.Text = item.Name ?? "";
            (row.Group, row.Rule) = ClassifyItem(item, text, e.Sale, repeatedKeys.Contains(RepeatKey(e)));
            row.DocKey = "out:" + (inv?.Id.ToString() ?? e.Key);
            row.Context = ServiceName(item) + "\n" + (Of(sales, e.Sale)?.Name ?? "");
            if (row.Group == Subscription)
            {
                row.Kind = item?.Ref2 is Guid sub && subscriptionKinds.TryGetValue(sub, out var kind) ? kind : ItemKind(text, ServiceName(item));
                row.Item = row.PartyKey.Length > 0 ? "c:" + row.PartyKey + "|" + row.Kind : "";
            }
            if (item != null) itemRows[item.Id] = row;
            if (inv != null) invoiceLines.Add((inv.Id, row));
            return row;
        }

        private Row NoteRow(Entry e)
        {
            var note = Of(notes, IdAt(e.Key, 1));
            var noteItem = Of(noteItems, IdAt(e.Key, 2));
            var original = Of(invoices, note?.Ref1);
            var item = Of(items, noteItem?.Ref1);
            var row = Revenue(e);

            row.Due = original != null ? DueOfIssued(original) : Fin.RealOrNull(note?.Tax) ?? Fin.RealOrNull(note?.Issue) ?? e.Month;
            row.Doc = note?.Number ?? "";
            row.DocUrl = note == null ? "" : Url(App.Urls.Pages.Credit_Note_detail.Generate(note.Id));
            row.Text = noteItem?.Name ?? e.Name ?? "";
            row.Correction = true;
            var invoiceLinesOf = original == null ? Enumerable.Empty<Row>() : invoiceGroups[original.Id];

            if (item != null && itemRows.TryGetValue(item.Id, out var corrected))
                (row.Group, row.Rule, row.Item, row.Kind) = (corrected.Group, corrected.Rule, corrected.Item, corrected.Kind);
            else if (item == null && invoiceLinesOf.Any())
                AsLargestGroup(row, invoiceLinesOf.ToList());
            else
            {
                var repeated = item != null && repeatedKeys.Any(k => k.StartsWith(CustomerPrefix(e.Company, item.Name)));
                (row.Group, row.Rule) = ClassifyItem(item, item?.Name ?? noteItem?.Name ?? e.Name, e.Sale, repeated);
            }
            return row;
        }

        private static void AsLargestGroup(Row row, List<Row> invoiceLinesOf)
        {
            row.Group = invoiceLinesOf.GroupBy(x => x.Group).OrderByDescending(x => x.Sum(y => Math.Abs(y.Amount))).First().Key;
            row.Rule = RuleInvoice;
            var its = invoiceLinesOf.Where(x => x.Group == row.Group && x.Item.Length > 0).Select(x => (x.Item, x.Kind)).Distinct().ToList();
            if (its.Count == 1) (row.Item, row.Kind) = its[0];
        }

        private Row OtherRevenueRow(Entry e)
        {
            var plan = Of(planItems, e.PlanItem);
            var row = Revenue(e);
            row.Due = e.Cash ?? e.Month;
            row.Doc = plan?.Name ?? e.Name ?? "";
            row.DocUrl = PlanUrl(plan);
            (row.Group, row.Rule) = Classify(plan != null, null, null, false, e.Name, KindOf(e.Sale));
            row.Plan = plan?.Id;
            if (string.IsNullOrEmpty(row.Who)) (row.Who, row.WhoUrl) = (row.Doc, row.DocUrl);
            return row;
        }

        private Row IncomingRow(Entry e)
        {
            var inv = Of(incoming, IdAt(e.Key, 1));
            var line = Of(lines, IdAt(e.Key, 2));
            var company = e.Company ?? inv?.Ref1;
            var category = Of(categories, line?.Ref1 ?? e.Category);
            var (group, rule) = CostGroup(category, IsContractor(company));
            var development = group == Development;
            return new Row
            {
                Amount = e.AmountBase,
                Group = group,
                Rule = rule,
                Due = inv != null ? DueOfIncoming(inv) : e.Cash ?? e.Month,
                Doc = inv?.Number ?? "",
                DocUrl = inv == null ? "" : Url(App.Urls.Pages.Incoming_Invoice_detail.Generate(inv.Id)),
                Advance = inv != null && FinanceLedger.IsAdvance(inv.Number),

                Settles = inv == null ? "" : string.Join(" ", FinanceLedger.AdvanceRefs(inv.Number, (inv.Name ?? "") + " " + (line?.Name ?? "") + " " + (line?.Number ?? ""))),
                Taxable = inv == null ? (DateTime?)null : Fin.RealOrNull(inv.Tax) ?? Fin.RealOrNull(inv.Issue),

                PartyKey = development ? company?.ToString() ?? "" : CategoryKey(category),
                Party = development ? CompanyName(company) : category?.Name ?? "",
                PartyUrl = development ? CompanyUrl(company) : "",
                Text = development ? line?.Name ?? e.Name ?? "" : CompanyName(company) + (string.IsNullOrEmpty(line?.Name) ? "" : " - " + line.Name),
                Who = CompanyName(company),
                WhoUrl = CompanyUrl(company),
                DocKey = "in:" + (inv?.Id.ToString() ?? e.Key),
                Kind = development ? Development : category?.Name ?? "",
                Item = company.HasValue ? "s:" + company.Value + "|" + (development ? Development : CategoryKey(category)) : "",
            };
        }

        private Row RecurringRow(Entry e)
        {
            var plan = Of(planItems, e.PlanItem);
            var category = Of(categories, e.Category);
            var row = new Row
            {
                Amount = e.AmountBase,
                Text = e.Name ?? "",
                Doc = plan?.Name ?? e.Name ?? "",
                DocUrl = PlanUrl(plan),
                Plan = plan?.Id,
            };
            if (plan != null && hireItems.Contains(plan.Id))
            {
                (row.Group, row.Rule, row.Due) = (Salaries, RuleHire, e.Month);
                (row.PartyKey, row.Party, row.PartyUrl) = ("item:" + plan.Id, plan.Name ?? "", row.DocUrl);
            }
            else
            {
                row.Due = e.Cash ?? e.Month;
                RecurringParty(row, plan, category, plan?.Ref1 ?? e.Company);
            }
            var development = row.Group == Development;
            row.Who = development ? row.Party : plan?.Name ?? e.Name ?? "";
            row.WhoUrl = development ? row.PartyUrl : row.DocUrl;
            row.Kind = row.Group == OtherCosts ? category?.Name ?? "" : row.Group;
            return row;
        }

        private void RecurringParty(Row row, Doc plan, Doc category, Guid? company)
        {
            var person = Of(contractors, plan?.Ref2);
            (row.Group, row.Rule) = CostGroup(category, person != null || IsContractor(company));
            if (row.Group == OtherCosts)
                (row.PartyKey, row.Party) = (CategoryKey(category), category?.Name ?? "");
            else if (company.HasValue)
                (row.PartyKey, row.Party, row.PartyUrl) = (company.Value.ToString(), CompanyName(company), CompanyUrl(company));
            else
                (row.PartyKey, row.Party, row.PartyUrl) = (person != null ? "person:" + person.Id : "item:" + (plan?.Id.ToString() ?? ""), person?.Name ?? plan?.Name ?? "", row.DocUrl);
        }

        private Row OrderCostRow(Entry e)
        {
            var cost = Of(orderCosts, IdAt(e.Key, 1));
            var sale = Of(sales, cost?.Ref1 ?? e.Sale);
            var category = Of(categories, e.Category);
            var caseLabel = sale == null ? "" : (string.IsNullOrWhiteSpace(sale.Number) ? sale.Name : sale.Number + " " + sale.Name);
            var development = category?.Number == "SUB";
            var docUrl = sale == null ? "" : Url(App.Urls.Pages.Sale_detail.Generate(sale.Id));
            return new Row
            {
                Amount = e.AmountBase,
                Due = e.Cash ?? e.Month,
                Text = cost?.Name ?? e.Name ?? "",
                Doc = string.IsNullOrEmpty(caseLabel) ? e.Name ?? "" : caseLabel,
                DocUrl = docUrl,
                Group = development ? Development : OtherCosts,
                Rule = development ? RuleCategory : RuleOther,
                PartyKey = development ? "cost:" + (sale?.Id.ToString() ?? "") : CategoryKey(category),
                Party = development ? string.Format(App.Translations.FinBdHandCost, caseLabel) : category?.Name ?? "",
                PartyUrl = development ? docUrl : "",
            };
        }

        private static Row BankRow(FinanceBank.Cost c)
        {
            var dev = c.Class == FinanceBank.Contractor;
            return new Row
            {
                Amount = c.Amount,
                Due = c.Date,
                Text = c.Message,
                Doc = Fin.Date(c.Date),
                Group = dev ? Development : OtherCosts,
                Rule = RuleBank,
                PartyKey = c.Company.HasValue ? c.Company.Value.ToString() : "bank:" + c.Merchant.Key,
                Party = c.Merchant.Name,
                PartyUrl = CompanyUrl(c.Company),
                Who = c.Merchant.Name,
                WhoUrl = CompanyUrl(c.Company),
                Kind = dev ? Development : FinanceBank.CategoryName(c.Merchant.Category),
                DocKey = "bm:" + c.Id,
                ForeignCode = c.ForeignCode,
                ForeignAmount = c.ForeignAmount,
                Item = c.Company.HasValue ? "s:" + c.Company.Value + "|" + (dev ? Development : "bank:" + c.Merchant.Category) : "b:" + c.Merchant.Key + "|" + (dev ? Development : c.Merchant.Category),
            };
        }
    }

    public const string Css = "<style>.fbd{border-collapse:collapse;font-size:12.5px;width:100%;background:var(--jv-component-layout-surface-background);color:var(--jv-surface-primary-primaryText)}"
        + ".fbd th,.fbd td{padding:3px 8px;border-bottom:1px solid var(--jv-component-datagrid-row-borderColor);text-align:right;white-space:nowrap}"
        + ".fbd th{color:var(--jv-surface-primary-secondaryText);font-weight:600;background:var(--jv-component-datagrid-header-background)}.fbd td.l,.fbd th.l{text-align:left;white-space:normal}"
        + ".fbd tr.sum td{font-weight:700;border-top:2px solid color-mix(in srgb,var(--jv-surface-primary-secondaryText) 55%,transparent)}"
        + ".fbd tr.grp td{font-weight:700;background:var(--jv-color-secondary-lightest)}.fbd tr.sub td{color:var(--jv-surface-primary-secondaryText)}.fbd td.ind{padding-left:22px}"
        + ".fbd .neg{color:var(--jv-color-danger-darkest)}.fbd .warn{color:var(--jv-color-warning-darkest)}.fbd a{color:var(--jv-color-primary-dark);text-decoration:none}"
        + ".fbdh{font-weight:700;margin:16px 0 4px;font-size:14px}.fbdnote{color:var(--jv-surface-primary-secondaryText);font-size:12px;margin:4px 0}.fbdwrap{overflow-x:auto;max-width:100%}"

        + ".fbdwrap .fbd td:first-child,.fbdwrap .fbd th:first-child{position:sticky;left:0;z-index:1;background:var(--jv-component-layout-surface-background)}"
        + ".fbdwrap .fbd th:first-child{background:var(--jv-component-datagrid-header-background)}"

        + ".fbd th.cur{scroll-initial-target:nearest;scroll-snap-align:end}"
        + ".fbdwrap .fbd tr.grp td:first-child{background:var(--jv-color-secondary-lightest)}.fbdwrap .fbdest td:first-child{background:color-mix(in srgb,var(--jv-color-info-lightest) 30%,var(--jv-component-layout-surface-background))}"
        + ".fbddocsh{margin:2px 0;color:var(--jv-color-primary-dark)}.fbddocs td{font-size:12px}"

        + ".fbdest{border:1px dashed var(--jv-color-info-darkest);background:color-mix(in srgb,var(--jv-color-info-lightest) 30%,var(--jv-component-layout-surface-background))}.fbdest th.est{background:var(--jv-color-info-lightest);color:var(--jv-color-info-tintText)}.fbdest th.est span{display:block;font-weight:400;font-size:11px;font-style:italic}"
        + ".fbdest td.est{font-style:italic;color:var(--jv-color-info-tintText)}.fbdest td.known{color:var(--jv-surface-primary-primaryText)}.fbdest td.neg{color:var(--jv-color-danger-darkest)}"
        + ".fbdh.est{color:var(--jv-color-info-tintText)}.fbdkind{color:var(--jv-surface-primary-secondaryText);font-size:11.5px}"

        + ".fbd td.exp{font-style:italic;color:var(--jv-color-info-tintText)}.fbd td.exp.neg{color:var(--jv-color-danger-darkest)}"
        + ".fbd .expm{display:block;font-size:10.5px;font-weight:400;color:var(--jv-surface-primary-secondaryText)}.fbd tr.expr td{font-style:italic;color:var(--jv-color-info-tintText)}</style>";

    public static string Link(string text, string url) => string.IsNullOrEmpty(url) ? Fin.H(text) : $"<a href=\"{Fin.H(url)}\">{Fin.H(text)}</a>";

    public static string Stylesheet => Css.Replace("<style>", "").Replace("</style>", "");
}
