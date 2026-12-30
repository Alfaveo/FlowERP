namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

public static class FinanceWatchers
{
    public const string DataMissing = "FINANCE_DATA_MISSING";
    public const string OutlookLow = "FINANCE_OUTLOOK_LOW";
    public const string WagesHigh = "FINANCE_WAGES_HIGH";
    public const string DraftCheck = "INVOICE_DRAFT_CHECK";
    public const string BillingConflict = "INVOICE_BILLING_CONFLICT";
    public const string CloseMonth = "FINANCE_CLOSE_MONTH";

    public static readonly string[] Kinds = { DataMissing, OutlookLow, WagesHigh, DraftCheck, BillingConflict };

    private static readonly string[] FinanceKinds = { DataMissing, OutlookLow, WagesHigh };

    public static readonly string[] Replaced = { ActivityEngine.CashLow, ActivityEngine.FinanceMonthly, ActivityEngine.BudgetOver, CloseMonth };

    public static bool IsKind(string kind) => kind != null && Kinds.Contains(kind);

    public const string OutlookUrl = FinanceOutlook.OutlookUrl;
    public const string MonthlyResultUrl = "/app/finance/monthly-result";

    private const int InRow = 5;

    public sealed class Draft
    {
        public Guid Id;
        public string Number = "";
        public decimal Net;
        public string Currency = "";
        public DateTime Created;

        public string DuplicateOf;
    }

    public sealed class Conflict
    {
        public Guid Order, Subscription;
        public string OrderNumber = "", SubscriptionName = "", Service = "";
        public decimal Net;
        public string Currency = "";
        public DateTime Created;
    }

    public sealed class Facts
    {
        public bool Holds;

        public string Reason = "";
        public decimal? Impact;
        public FinanceAnswer Answer;
        public decimal Wages, Revenue;
        public DateTime Month;
        public List<Draft> Drafts = new List<Draft>();
        public List<Conflict> Conflicts = new List<Conflict>();

        public DateTime Newest;
    }

    private static Facts Compute(AppDatabase db, Tenant company, string kind, bool cachedAnswer, bool strict = false)
    {
        try
        {
            if (FinanceKinds.Contains(kind) && (company == null || !Fin.On(company)))
                return new Facts();
            switch (kind)
            {
                case DataMissing:
                {
                    var a = AnswerOf(db, company, cachedAnswer);
                    var f = new Facts { Answer = a, Holds = a != null && a.Missing.Count > 0 };
                    if (f.Holds)
                        f.Reason = a.Missing.Contains(FinanceAnswer.MissingBalance) ? "The company has no account balance: the outlook cannot say how much money there will be."
                            : a.Missing.Contains(FinanceAnswer.MissingStale) ? $"The newest account balance is older than {FinanceAnswer.StaleDays} days: the outlook rests on an old balance."
                            : "The outlook has not been computed: the planned income and costs are missing in it.";
                    return f;
                }
                case OutlookLow:
                {
                    var a = AnswerOf(db, company, cachedAnswer);
                    var f = new Facts { Answer = a, Holds = a != null && (a.Verdict == FinanceAnswer.NO || a.Verdict == FinanceAnswer.TIGHT) };
                    if (f.Holds)
                    {
                        var low = a.Deciding;
                        f.Impact = Math.Max(0m, Rounding.R2(low.Missing));
                        f.Reason = $"Will we make it in the next {FinancePosition.HorizonDays} days? {(a.Verdict == FinanceAnswer.NO ? "No" : "Tight (if customers pay late)")}: the balance falls to {Fin.N0(low.Balance)} {Fin.BaseCode(db, company)} on {low.Day:d. M. yyyy}, below the minimum {Fin.N0(a.Minimum)} (salaries and contributions).";
                    }
                    return f;
                }
                case WagesHigh:
                {

                    var last = Fin.ThisMonth.AddMonths(-1);
                    var oldest = Fin.ThisMonth.AddMonths(-3);
                    var model = FinanceResult.Of(db, company, oldest, last);
                    var months = Enumerable.Range(1, 3).Select(i => model.Of(Fin.ThisMonth.AddMonths(-i))).Where(m => m != null && m.Actual.Count > 0).ToList();
                    var history = model.Of(oldest)?.Actual.Count > 0;
                    var wages = model.Of(last)?.WagesOf(false) ?? 0m;
                    var revenue = months.Count == 0 ? 0m : Rounding.R2(months.Sum(m => m.RevenueOf(false)) / months.Count);
                    var f = new Facts { Month = last, Wages = wages, Revenue = revenue, Holds = history && model.HasWages && wages > 0m && wages > revenue };
                    if (f.Holds)
                    {
                        f.Impact = Rounding.R2(wages - revenue);
                        f.Reason = $"The wages with contributions of {last:MM/yyyy} ({Fin.N0(wages)} {Fin.BaseCode(db, company)}) are above the average revenue of the last 3 months ({Fin.N0(revenue)}).";
                    }
                    return f;
                }
                case DraftCheck:
                {
                    var drafts = SuspectDrafts(db, company);
                    var f = new Facts { Drafts = drafts, Holds = drafts.Count > 0 };
                    if (f.Holds)
                    {
                        f.Impact = drafts.Sum(d => d.Net);
                        f.Newest = drafts.Max(d => d.Created);
                        f.Reason = "Draft invoices with a zero total or repeating another draft of the same case: " + string.Join(", ", drafts.Take(InRow).Select(d => d.Number + (d.DuplicateOf == null ? " (zero)" : " (a duplicate of " + d.DuplicateOf + ")"))) + (drafts.Count > InRow ? $" and {drafts.Count - InRow} more" : "") + ".";
                    }
                    return f;
                }
                case BillingConflict:
                {
                    var conflicts = Conflicts(db, company);
                    var f = new Facts { Conflicts = conflicts, Holds = conflicts.Count > 0 };
                    if (f.Holds)
                    {
                        f.Impact = conflicts.Sum(c => c.Net);
                        f.Newest = conflicts.Max(c => c.Created);
                        f.Reason = "An order and a running subscription bill the same service of the same customer over the same days: " + string.Join("; ", conflicts.Take(InRow).Select(c => $"order {c.OrderNumber} and subscription {c.SubscriptionName} ({c.Service})")) + (conflicts.Count > InRow ? $" and {conflicts.Count - InRow} more" : "") + ".";
                    }
                    return f;
                }
                case CloseMonth:

                    return new Facts();
            }
            return new Facts();
        }
        catch (Exception e)
        {
            App.Log.Warning($"FinanceWatchers: the facts of {kind} in {company?.Code ?? "the instance"} failed: {e.Message}");
            if (strict)
                throw;
            return null;
        }
    }

    private static FinanceAnswer AnswerOf(AppDatabase db, Tenant company, bool cached) =>
        cached ? FinanceQuery.Cached(db, "outlook:answer:" + company.Id, () => FinancePosition.AnswerOf(db, company)) : FinancePosition.AnswerOf(db, company);

    public static List<Draft> SuspectDrafts(AppDatabase db, Tenant company)
    {
        if (company == null)
            return new List<Draft>();
        var drafts = Scope.OfTenant(db, company, db.OutgoingInvoiceSet).Where(i => i.Status == OutgoingInvoiceStatus.DRAFT)
            .Select(i => new { i.Id, i.Number, Currency = i.Currency == null ? "" : i.Currency.Code, i.DateCreated })
            .ToList();
        if (drafts.Count == 0)
            return new List<Draft>();
        var ids = drafts.Select(d => d.Id).ToList();
        var lines = db.OutgoingInvoiceItemSet.Where(l => ids.Contains(l.Invoice.Id))
            .Select(l => new { Invoice = l.Invoice.Id, l.Quantity, l.UnitPrice, l.DiscountPercent }).ToList()
            .GroupBy(l => l.Invoice)
            .ToDictionary(g => g.Key, g => (Net: g.Sum(l => InvoiceAmounts.LineNetRounded(l.Quantity, l.UnitPrice, l.DiscountPercent)), Count: g.Count()));
        var cases = db.SaleInvoiceBridgeSet.Where(b => b.OutgoingInvoice != null && ids.Contains(b.OutgoingInvoice.Id) && b.Sale != null)
            .Select(b => new { Invoice = b.OutgoingInvoice.Id, Sale = b.Sale.Id }).ToList()
            .GroupBy(b => b.Invoice).ToDictionary(g => g.Key, g => g.Min(b => b.Sale));
        var list = drafts.Select(d => new
        {
            d.Id, Number = d.Number ?? "", d.Currency, d.DateCreated,
            Net = lines.TryGetValue(d.Id, out var l) ? l.Net : 0m,
            Lines = lines.TryGetValue(d.Id, out var c) ? c.Count : 0,
            Sale = cases.TryGetValue(d.Id, out var s) ? s : (Guid?)null,
        }).OrderBy(d => d.DateCreated).ThenBy(d => d.Number, StringComparer.Ordinal).ToList();
        var result = new List<Draft>();
        foreach (var d in list)
        {
            if (d.Net == 0m)
            {
                result.Add(new Draft { Id = d.Id, Number = d.Number, Net = 0m, Currency = d.Currency, Created = d.DateCreated });
                continue;
            }
            var first = d.Sale == null ? null : list.FirstOrDefault(o => o.Id != d.Id && o.Sale == d.Sale && o.Net == d.Net && o.Currency == d.Currency && o.Lines == d.Lines);
            if (first != null && list.IndexOf(first) < list.IndexOf(d))
                result.Add(new Draft { Id = d.Id, Number = d.Number, Net = d.Net, Currency = d.Currency, Created = d.DateCreated, DuplicateOf = first.Number });
        }
        return result;
    }

    public static List<Conflict> Conflicts(AppDatabase db, Tenant company)
    {
        if (company == null)
            return new List<Conflict>();
        var today = Clock.Today;
        var companyId = company.Id;
        var lines = Scope.OfTenant(db, company, db.SalesOrderSet)
            .Where(o => (o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.PROCESSED) && o.Sale != null && o.Sale.Customer != null)
            .Where(o => o.Sale.Tenant != null && o.Sale.Tenant.Id == companyId)
            .SelectMany(o => o.Items)

            .Where(l => l.Service != null && l.SalesSubscription == null && l.OutgoingInvoiceItem == null && l.Quantity != 0m && l.UnitPrice != 0m)
            .Select(l => new
            {
                Order = l.Order.Id, l.Order.Number, Customer = l.Order.Sale.Customer.Id, Service = l.Service.Id,
                l.ValidFrom, l.ValidTo, l.Order.ConfirmedDate, l.Order.DateCreated, l.Quantity, l.UnitPrice, l.DiscountPercent,
                Currency = l.Order.Currency != null ? l.Order.Currency.Code : l.Order.Sale.Currency != null ? l.Order.Sale.Currency.Code : "",
            }).ToList();
        if (lines.Count == 0)
            return new List<Conflict>();

        var wanted = lines.Select(l => l.Service).Distinct().ToList();
        var visible = Scope.OfTenant(db, company, db.ServiceSet).Where(s => wanted.Contains(s.Id)).Select(s => new { s.Id, s.Name }).ToList()
            .ToDictionary(s => s.Id, s => s.Name ?? "");
        lines = lines.Where(l => visible.ContainsKey(l.Service)).ToList();
        if (lines.Count == 0)
            return new List<Conflict>();
        var services = visible.Keys.ToList();
        var subscriptions = Scope.OfTenant(db, company, db.SalesSubscriptionSet)
            .Where(s => s.Service != null && services.Contains(s.Service.Id) && s.Customer != null && (s.ValidTo == null || s.ValidTo >= today))
            .Select(s => new { s.Id, s.Name, Service = s.Service.Id, Customer = s.Customer.Id, s.ValidFrom, s.ValidTo, Orders = s.OrderItems.Select(i => i.Order.Id).ToList() })
            .ToList();
        var result = new List<Conflict>();
        foreach (var g in lines.GroupBy(l => l.Order))
            foreach (var s in subscriptions)
            {
                if (s.Orders.Contains(g.Key))
                    continue;
                var meet = g.Where(l => l.Service == s.Service && l.Customer == s.Customer).Where(l =>
                {
                    var from = (l.ValidFrom ?? l.ConfirmedDate ?? l.DateCreated).Date;
                    var to = (l.ValidTo ?? from).Date;
                    return (s.ValidFrom == null || s.ValidFrom.Value.Date <= to) && (s.ValidTo == null || s.ValidTo.Value.Date >= from);
                }).ToList();
                if (meet.Count == 0)
                    continue;
                var net = meet.Sum(l => InvoiceAmounts.LineNetRounded(l.Quantity, l.UnitPrice, l.DiscountPercent));
                if (net == 0m)
                    continue;
                result.Add(new Conflict
                {
                    Order = g.Key, Subscription = s.Id, OrderNumber = meet[0].Number ?? "", SubscriptionName = s.Name ?? "", Service = visible[meet[0].Service],
                    Net = net, Currency = meet[0].Currency ?? "",
                    Created = meet.Max(l => l.DateCreated),
                });
            }
        return result.OrderBy(c => c.OrderNumber, StringComparer.Ordinal).ToList();
    }

    public static Activity Sync(AppDatabase db, Tenant tenant, string kind) => Sync(db, tenant, kind, out _);

    public static Activity Sync(AppDatabase db, Tenant tenant, string kind, out bool opened) => Sync(db, tenant, kind, out opened, false);

    public static Activity Sync(AppDatabase db, Tenant tenant, string kind, out bool opened, bool strict)
    {
        opened = false;
        if (db == null || !IsKind(kind))
            return null;
        var company = Resolve(db, tenant);
        if (company == null)
            return null;
        var facts = Compute(db, company, kind, false, strict);
        if (facts == null)
            return null;
        var open = OpenOf(db, company, kind);
        if (!facts.Holds)
        {
            foreach (var watcher in open)
            {
                ActivitySummaries.ClosingByWriter(db, watcher);
                ActivityEngine.Close(db, watcher, ActivityOutcome.DONE, "The watcher's condition no longer holds.");
            }
            return null;
        }
        var keep = open.FirstOrDefault();
        foreach (var extra in open.Skip(1))
        {
            ActivitySummaries.ClosingByWriter(db, extra);
            ActivityEngine.Close(db, extra, ActivityOutcome.SUPERSEDED, "A duplicate of the watcher '" + keep.Name + "'.");
        }
        if (keep == null)
        {
            if (DismissedThisMonth(db, company, kind, facts.Newest))
                return null;
            var template = ActivityTemplates.Ensure(db, kind);
            if (template == null)
            {
                App.Log.Debug($"FinanceWatchers: the template of {kind} is archived - no watcher.");
                return null;
            }
            keep = ActivityEngine.Add(db, template, new ActivityEngine.Links(), Clock.Today.AddDays(template.DueInDays), template.Description, ActivitySource.SYSTEM, tenant: company);
            keep.Tenant = company;
            keep.TenantCode = company.Code ?? "";
            keep.SummaryKey = kind;
            opened = true;
            App.Log.Info($"FinanceWatchers: watcher '{keep.Name}' ({kind}) opened in {company.Code}.");
        }
        else if (keep.TenantCode != (company.Code ?? ""))
        {
            App.Log.Info($"FinanceWatchers: watcher '{keep.Name}' ({kind}) of {company.Code} carried the code '{keep.TenantCode}': corrected.");
            keep.TenantCode = company.Code ?? "";
        }
        if (keep.Reason != facts.Reason)
            keep.Reason = facts.Reason;
        if (keep.ReasonOrigin != Origin.RULE)
            keep.ReasonOrigin = Origin.RULE;
        if (keep.MoneyImpact != facts.Impact)
            keep.MoneyImpact = facts.Impact;
        return keep;
    }

    public static int SyncAll(AppDatabase db, Tenant tenant, out int superseded) => SyncAll(db, tenant, out superseded, false);

    public static int SyncAll(AppDatabase db, Tenant tenant, out int superseded, bool strict)
    {
        superseded = SupersedeReplaced(db, tenant);
        var open = 0;
        foreach (var kind in Kinds)
        {
            if (Sync(db, tenant, kind, out _, strict) != null)
                open++;
        }
        return open;
    }

    public static string NightSync(AppDatabase db, Tenant company)
    {
        var open = SyncAll(db, company, out var superseded, true);
        return $"{open} watcher(s) open" + (superseded > 0 ? $", {superseded} old task(s) superseded" : "");
    }

    public static string SyncAll(AppDatabase db, Tenant tenant)
    {
        var open = SyncAll(db, tenant, out var superseded);
        return $"{open} watcher(s) open" + (superseded > 0 ? $", {superseded} old task(s) superseded" : "");
    }

    public const string NightJob = "finance-watchers";

    public static string Reconcile(AppDatabase db) =>
        "FinanceWatchers.Reconcile: " + NightWork.EnqueuePerCompany(db, NightJob);

    public static int SupersedeReplaced(AppDatabase db, Tenant tenant)
    {
        var company = Resolve(db, tenant);
        if (company == null)
            return 0;
        var tasks = Scope.OfTenant(db, company, db.ActivitySet)
            .Where(a => a.Status == ActivityState.NEW && a.Template != null && Replaced.Contains(a.Template.TriggerEvent)).ToList();
        var closed = 0;
        foreach (var task in tasks.Where(a => a.Status == ActivityState.NEW))
        {
            ActivityEngine.Close(db, task, ActivityOutcome.SUPERSEDED, "Replaced by the finance watchers of Today.");
            closed++;
        }
        if (closed > 0)
            App.Log.Info($"FinanceWatchers: {closed} old finance task(s) superseded in {company.Code}.");
        return closed;
    }

    private static bool DismissedThisMonth(AppDatabase db, Tenant owner, string kind, DateTime newest)
    {
        var from = Fin.ThisMonth;
        var at = Scope.OfTenant(db, owner, db.ActivitySet)
            .Where(a => a.SummaryKey == kind && a.Outcome == ActivityOutcome.DISMISSED && a.ClosedAt != null && a.ClosedAt >= from)
            .Select(a => a.ClosedAt).ToList().Max();
        return at != null && newest <= at.Value;
    }

    private static List<Activity> OpenOf(AppDatabase db, Tenant owner, string kind)
    {
        Scope.OfTenant(db, owner, db.ActivitySet).Where(a => a.SummaryKey == kind && a.Status == ActivityState.NEW).ToList();
        return Scope.OfTenant(db, owner, db.ActivitySet.Local.AsQueryable())
            .Where(a => a.SummaryKey == kind && a.Status == ActivityState.NEW)
            .ToList()
            .OrderBy(a => a.DateCreated == default(DateTime) ? DateTime.MaxValue : a.DateCreated)
            .ToList();
    }

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<(Guid, string), Facts>> FactsCache =
        new ConditionalWeakTable<AppDatabase, Dictionary<(Guid, string), Facts>>();

    private static Facts FactsOf(AppDatabase db, Activity watcher)
    {
        var company = Resolve(db, watcher.Tenant);
        if (company == null)
            return null;
        var key = (company.Id, watcher.SummaryKey ?? "");
        var cache = FactsCache.GetOrCreateValue(db);
        if (cache.TryGetValue(key, out var kept))
            return kept;
        var facts = Compute(db, company, watcher.SummaryKey, true);
        cache[key] = facts;
        return facts;
    }

    public static bool MayDone(AppDatabase db, Activity watcher)
    {
        try { return FactsOf(db, watcher) is Facts f && !f.Holds; }
        catch (Exception) { return false; }
    }

    public static bool NothingHolds(AppDatabase db, Activity watcher)
    {
        try
        {
            var company = Resolve(db, watcher.Tenant);
            return company != null && Compute(db, company, watcher.SummaryKey, false) is Facts f && !f.Holds;
        }
        catch (Exception) { return false; }
    }

    public static string Cell(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity watcher, bool opens)
    {
        var kind = watcher?.SummaryKey;
        if (!IsKind(kind))
            return "";
        var f = FactsOf(db, watcher);
        var t = App.Translations;
        var sees = SeesFinance(db, ctx, watcher, opens);

        if (f == null || !f.Holds)
            return string.Join(" · ", new[] { f == null || !ActivityInbox.MayDone(db, ctx, watcher) ? "" : ActivityInbox.Md(t.TodayWatchSettled), PageLink(kind, opens, sees) }.Where(p => !string.IsNullOrEmpty(p)));
        var company = Resolve(db, watcher.Tenant);
        if (company == null)
            return "";
        var cur = Fin.BaseCode(db, company);
        var parts = new List<string>();
        switch (kind)
        {
            case DataMissing:
                var stale = f.Answer != null && f.Answer.Missing.Contains(FinanceAnswer.MissingStale) && !f.Answer.Missing.Contains(FinanceAnswer.MissingBalance);
                parts.Add(ActivityInbox.Md(stale ? t.TodayWatchReasonStale : FinanceOutlook.Reason(f.Answer, cur)));
                parts.Add(FinancePage(t.TodayWatchOpenOutlook, OutlookUrl, opens, sees));
                break;
            case OutlookLow:
                parts.Add("**" + ActivityInbox.Md(f.Answer.Verdict == FinanceAnswer.NO ? t.MsgOutNo : t.MsgOutTight) + "** " + ActivityInbox.Md(FinanceOutlook.Reason(f.Answer, cur)));
                parts.Add(FinancePage(t.TodayWatchWhatHelps, OutlookUrl, opens, sees));
                break;
            case WagesHigh:
                parts.Add(ActivityInbox.Md(string.Format(t.TodayWatchWages, Money(f.Wages, cur), Money(f.Revenue, cur))));
                parts.Add(FinancePage(t.TodayWatchOpenResult, MonthlyResultUrl, opens, sees));
                break;
            case DraftCheck:
                foreach (var d in f.Drafts.Take(InRow))
                    parts.Add(Link(d.Number, Url(App.Urls.Pages.Outgoing_Invoice_detail.Generate(d.Id)), opens) + " " + ActivityInbox.Md(d.DuplicateOf == null ? t.TodayWatchDraftZero : string.Format(t.TodayWatchDraftDuplicate, d.DuplicateOf)));
                if (f.Drafts.Count > InRow)
                    parts.Add(ActivityInbox.Md(string.Format(t.TodayWatchMore, f.Drafts.Count - InRow)));
                break;
            case BillingConflict:
                foreach (var c in f.Conflicts.Take(InRow))
                    parts.Add(ActivityInbox.Md(string.Format(t.TodayWatchConflict, c.Service)) + " " + Link(c.OrderNumber, Url(App.Urls.Pages.Sales_Order_detail.Generate(c.Order)), opens)
                        + " + " + Link(c.SubscriptionName, Url(App.Urls.Pages.Sales_Subscription_detail.Generate(c.Subscription)), opens));
                if (f.Conflicts.Count > InRow)
                    parts.Add(ActivityInbox.Md(string.Format(t.TodayWatchMore, f.Conflicts.Count - InRow)));
                break;
            case CloseMonth:

                var close = string.Format(t.MsgOutCloseMonth, MonthWord(t.MsgOutMonthsLower, f.Month));
                parts.Add(sees ? Link(close, OutlookUrl, opens) : ActivityInbox.Md(close));
                break;
        }
        return string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
    }

    private static string PageLink(string kind, bool opens, bool sees) => kind switch
    {
        DataMissing or OutlookLow or CloseMonth => FinancePage(App.Translations.TodayWatchOpenOutlook, OutlookUrl, opens, sees),
        WagesHigh => FinancePage(App.Translations.TodayWatchOpenResult, MonthlyResultUrl, opens, sees),
        _ => "",
    };

    private static string FinancePage(string text, string url, bool opens, bool sees) => sees && opens ? Link(text, url, true) : "";

    private static bool SeesFinance(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity watcher, bool opens)
    {
        try { return opens ? FinanceQuery.CanSee(db, ctx) : Access.CanIn(ctx, db, Permission.ReportsView, Scope.TenantOf(db, watcher)); }
        catch (Exception) { return false; }
    }

    private static string Link(string text, string url, bool opens) =>
        opens && !string.IsNullOrEmpty(url) ? "[" + ActivityInbox.Md(text) + "](<" + url + ">)" : ActivityInbox.Md(text);

    private static string Url(string url) => AppUrls.Path(url);

    private static string Money(decimal v, string cur) => TodayFormat.MoneyWhole(v, cur).Replace(' ', ' ');

    private static string MonthWord(string list, DateTime month) => TodayFormat.Month(month, list);

    private static Tenant Resolve(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return null;
        var id = tenant.Id;
        return db.TenantSet.Local.FirstOrDefault(x => x.Id == id) ?? db.TenantSet.Where(x => x.Id == id).FirstOrDefault() ?? tenant;
    }
}
