namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

public static class ActivitySummaries
{

    public static readonly string[] Kinds = { ActivityEngine.CostClassify, ActivityEngine.OrderProcessed, ActivityEngine.OrderNotInvoiced, ActivityEngine.SubscriptionEnding };

    public const int Few = 4;

    public const string CostClassifyUrl = "/app/cost-suppliers-to-classify-list";
    public const string DraftsUrl = "/app/outgoing-invoices-list?Tab=drafts";

    public static bool IsSummary(Activity a) => a != null && !string.IsNullOrEmpty(a.SummaryKey);

    public static string DetailUrl(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        if (!IsSummary(a) || !ActivityInbox.InCurrentTenant(db, ctx, a))
            return "";
        switch (a.SummaryKey)
        {
            case ActivityEngine.OrderProcessed: return DraftsUrl;
            case ActivityEngine.CostClassify: return Access.Can(ctx, db, Permission.CostsView) ? CostClassifyUrl : "";
            case FinanceWatchers.DataMissing:
            case FinanceWatchers.OutlookLow:
            case FinanceWatchers.CloseMonth:
                return FinanceQuery.CanSee(db, ctx) ? FinanceWatchers.OutlookUrl : "";
            case FinanceWatchers.WagesHigh:
                return FinanceQuery.CanSee(db, ctx) ? FinanceWatchers.MonthlyResultUrl : "";
            case FinanceWatchers.DraftCheck: return DraftsUrl;
            default: return "";
        }
    }

    public static string DetailLinkLabel(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        if (DetailUrl(db, ctx, a) == "")
            return "";
        var t = App.Translations;
        switch (a.SummaryKey)
        {
            case ActivityEngine.OrderProcessed:
            case FinanceWatchers.DraftCheck: return t.ActivityOpenDraftInvoices;
            case ActivityEngine.CostClassify: return t.ActivityOpenCostsToClassify;
            case FinanceWatchers.DataMissing:
            case FinanceWatchers.OutlookLow:
            case FinanceWatchers.CloseMonth: return t.TodayWatchOpenOutlook;
            case FinanceWatchers.WagesHigh: return t.TodayWatchOpenResult;
            default: return "";
        }
    }

    private static bool IsKind(string kind) => kind != null && Kinds.Contains(kind);

    private static int Threshold(string kind) => kind == ActivityEngine.OrderProcessed || kind == ActivityEngine.OrderNotInvoiced || kind == ActivityEngine.SubscriptionEnding ? Few : 1;

    public static Activity Sync(AppDatabase db, Tenant tenant, string kind) => Sync(db, tenant, kind, out _);

    public static Activity Sync(AppDatabase db, Tenant tenant, string kind, out bool opened)
    {
        opened = false;
        if (db == null || !IsKind(kind))
            return null;
        tenant = Resolve(db, tenant);
        if (tenant == null)
            return null;
        var open = OpenOf(db, tenant, kind);
        var waiting = Waiting(db, tenant, kind);
        if (waiting.Count == 0)
        {
            foreach (var summary in open)
            {
                ClosedByWriter.GetOrCreateValue(db).Add(summary);
                ActivityEngine.Close(db, summary, ActivityOutcome.DONE, "Nothing of the kind waits any more.");
            }
            return null;
        }
        var keep = open.FirstOrDefault();
        foreach (var extra in open.Skip(1))
        {
            ClosedByWriter.GetOrCreateValue(db).Add(extra);
            ActivityEngine.Close(db, extra, ActivityOutcome.SUPERSEDED, "A duplicate of the summary '" + keep.Name + "'.");
        }
        if (keep == null)
        {
            if (waiting.Count < Threshold(kind))
                return null;
            var template = ActivityTemplates.Live(db, kind);
            if (template == null)
            {
                App.Log.Debug($"ActivitySummaries: no template for {kind} - no summary (run SeedActivityTemplates).");
                return null;
            }
            keep = ActivityEngine.Add(db, template, new ActivityEngine.Links(), Clock.Today.AddDays(template.DueInDays), DescriptionOf(db, tenant, kind, waiting), ActivitySource.SYSTEM, tenant: tenant);
            keep.Tenant = tenant;
            keep.TenantCode = tenant.Code ?? "";
            keep.SummaryKey = kind;
            opened = true;
            App.Log.Info($"ActivitySummaries: summary '{keep.Name}' ({kind}) opened in {tenant.Code}.");
        }
        else if (tenant != null && keep.TenantCode != (tenant.Code ?? ""))
        {

            App.Log.Info($"ActivitySummaries: summary '{keep.Name}' ({kind}) of {tenant.Code} carried the code '{keep.TenantCode}': corrected.");
            keep.TenantCode = tenant.Code ?? "";
        }
        else if (kind == ActivityEngine.OrderNotInvoiced || kind == ActivityEngine.SubscriptionEnding)
        {

            var text = DescriptionOf(db, tenant, kind, waiting);
            if (keep.Description != text)
                keep.Description = text;
        }
        SupersedePerDocument(db, tenant, kind, waiting.Ids);
        return keep;
    }

    public static void SyncIfOpen(AppDatabase db, Tenant tenant, string kind)
    {
        if (db == null || !IsKind(kind))
            return;
        var company = Resolve(db, tenant);
        if (company == null)
            return;
        if (OpenOf(db, company, kind).Count > 0)
            Sync(db, company, kind);
    }

    public static int RetireOverdue(AppDatabase db, Tenant tenant)
    {
        if (db == null)
            return 0;
        tenant = Resolve(db, tenant);
        if (tenant == null)
            return 0;
        var open = OpenOf(db, tenant, ActivityEngine.InvoiceOverdue);
        foreach (var summary in open)
        {
            ClosedByWriter.GetOrCreateValue(db).Add(summary);
            ActivityEngine.Close(db, summary, ActivityOutcome.SUPERSEDED, "Replaced by one task for every overdue invoice.");
        }
        return open.Count;
    }

    public const string NightJob = "activity-summaries";

    public static string Reconcile(AppDatabase db, Tenant company)
    {
        int open = 0, superseded = 0;
        foreach (var kind in Kinds)
        {
            if (Sync(db, company, kind) != null)
                open++;
            else if (kind == ActivityEngine.CostClassify)
                superseded += SupersedePerDocument(db, Resolve(db, company), kind, null);
        }
        return $"{open} open summar{(open == 1 ? "y" : "ies")}, {superseded} classification task(s) per invoice superseded without a summary.";
    }

    private static int SupersedePerDocument(AppDatabase db, Tenant tenant, string kind, HashSet<Guid> ids)
    {
        var tasks = Scope.OfTenant(db, tenant, db.ActivitySet).Where(a => a.Status == ActivityState.NEW && a.Template != null && a.Template.TriggerEvent == kind
            && (a.SummaryKey == null || a.SummaryKey == "")).ToList();
        var closed = 0;
        foreach (var task in tasks.Where(a => a.Status == ActivityState.NEW && !IsSummary(a) && Counted(a, kind, ids)))
        {
            ActivityEngine.Close(db, task, ActivityOutcome.SUPERSEDED, "Replaced by the summary of the company (" + What(kind) + ").");
            closed++;
        }
        if (closed > 0)
            App.Log.Info($"ActivitySummaries: {closed} task(s) per document of {kind} superseded in {tenant?.Code ?? "the instance"}.");
        return closed;
    }

    private static bool Counted(Activity task, string kind, HashSet<Guid> ids)
    {
        if (ids == null)
            return true;
        if (kind == ActivityEngine.OrderNotInvoiced)
            return task.SalesOrder != null && ids.Contains(task.SalesOrder.Id);
        if (kind == ActivityEngine.SubscriptionEnding)
            return task.SalesSubscription != null && ids.Contains(task.SalesSubscription.Id);
        return task.OutgoingInvoice != null && ids.Contains(task.OutgoingInvoice.Id);
    }

    private static string What(string kind) =>
        kind == ActivityEngine.OrderProcessed ? "one task for every draft invoice to issue"
        : kind == ActivityEngine.OrderNotInvoiced ? "one task for every order to invoice"
        : kind == ActivityEngine.SubscriptionEnding ? "one task for every subscription that ends"
        : "one task for every supplier invoice to classify";

    private static List<Activity> OpenOf(AppDatabase db, Tenant tenant, string kind)
    {
        Scope.OfTenant(db, tenant, db.ActivitySet).Where(a => a.SummaryKey == kind && a.Status == ActivityState.NEW).ToList();
        return Scope.OfTenant(db, tenant, db.ActivitySet.Local.AsQueryable())
            .Where(a => a.SummaryKey == kind && a.Status == ActivityState.NEW)
            .ToList()
            .OrderBy(a => a.DateCreated == default(DateTime) ? DateTime.MaxValue : a.DateCreated)
            .ToList();
    }

    private sealed class Waits
    {
        public int Count;
        public HashSet<Guid> Ids;

        public List<(SalesOrder Order, SalesOrderItem Line)> Lines = new List<(SalesOrder Order, SalesOrderItem Line)>();

        public List<SalesSubscription> Subscriptions = new List<SalesSubscription>();
    }

    private static Waits Waiting(AppDatabase db, Tenant tenant, string kind)
    {
        if (kind == ActivityEngine.CostClassify)
            return new Waits { Count = CostWaits(db, tenant) ? 1 : 0 };
        var w = new Waits();
        if (kind == ActivityEngine.OrderNotInvoiced)
            w.Lines = OrderLines(db, tenant);
        if (kind == ActivityEngine.SubscriptionEnding)
            w.Subscriptions = Renewals(db, tenant);
        var ids = kind == ActivityEngine.OrderProcessed ? Drafts(db, tenant).Select(i => i.Id)
            : kind == ActivityEngine.OrderNotInvoiced ? w.Lines.Select(x => x.Order.Id)
            : kind == ActivityEngine.SubscriptionEnding ? w.Subscriptions.Select(s => s.Id)
            : Enumerable.Empty<Guid>();
        w.Ids = new HashSet<Guid>(ids);
        w.Count = w.Ids.Count;
        return w;
    }

    private static bool CostWaits(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return false;
        var tracked = db.IncomingInvoiceItemSet.Local.Where(l => l.Invoice != null && l.Invoice.Tenant == tenant).ToList();
        if (tracked.Any(l => l.Invoice.Status != IncomingInvoiceStatus.CANCELLED && !CostClassifier.IsDone(l)))
            return true;
        var settled = tracked.Select(l => l.Id).ToList();
        return OpenLines(db, tenant).Where(l => !settled.Contains(l.Id)).Any();
    }

    private static List<OutgoingInvoice> Invoices(AppDatabase db, Tenant tenant, Expression<Func<OutgoingInvoice, bool>> saved, Func<OutgoingInvoice, bool> now)
    {
        if (tenant == null)
            return new List<OutgoingInvoice>();
        var stored = Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Where(saved).ToList();
        var tracked = db.OutgoingInvoiceSet.Local.Where(i => i.Tenant == tenant).ToList();
        return stored.Concat(tracked).Distinct().Where(i => i.Status != null && now(i)).ToList();
    }

    private static List<OutgoingInvoice> Drafts(AppDatabase db, Tenant tenant) =>
        Invoices(db, tenant, i => i.Status == OutgoingInvoiceStatus.DRAFT, i => i.Status == OutgoingInvoiceStatus.DRAFT);

    public static List<OutgoingInvoice> Overdue(AppDatabase db, Tenant tenant)
    {
        if (db == null)
            return new List<OutgoingInvoice>();
        tenant = Resolve(db, tenant);
        var today = Clock.Today;
        return Invoices(db, tenant,

            i => (i.Status == OutgoingInvoiceStatus.ISSUED || i.Status == OutgoingInvoiceStatus.PARTIALLY_PAID || i.Status == OutgoingInvoiceStatus.OVERDUE)
                && i.DueDate < today
                && (i.FaktAppID == null || i.FaktAppID == "" || i.FaktAppID == FaktAppHandoff.ImportedMarker || i.Status == OutgoingInvoiceStatus.OVERDUE),
            i => (i.Status == OutgoingInvoiceStatus.ISSUED || i.Status == OutgoingInvoiceStatus.PARTIALLY_PAID || i.Status == OutgoingInvoiceStatus.OVERDUE)
                && (i.Status == OutgoingInvoiceStatus.OVERDUE || !FaktAppCallback.InFaktApp(i.FaktAppID))
                && InvoiceAmounts.Of(db, i).Remaining > 0m && FinanceQuery.DueDayOf(i) < today);
    }

    private static List<(SalesOrder Order, SalesOrderItem Line)> OrderLines(AppDatabase db, Tenant tenant)
    {
        if (tenant == null || !Fin.On(tenant))
            return new List<(SalesOrder Order, SalesOrderItem Line)>();
        var lines = FinanceForecast.StaleLines(db, tenant);
        if (lines.Count == 0)
            return lines;
        var asked = new HashSet<Guid>(Scope.OfTenant(db, tenant, db.ActivitySet)
            .Where(a => a.Template != null && a.Template.TriggerEvent == ActivityEngine.OrderNotInvoiced && a.SalesOrder != null && a.Status != ActivityState.NEW
                && a.Outcome != ActivityOutcome.SUPERSEDED && (a.SummaryKey == null || a.SummaryKey == ""))
            .Select(a => a.SalesOrder.Id).ToList());
        return lines.Where(x => !asked.Contains(x.Order.Id)).ToList();
    }

    public static List<SalesOrder> OrdersOf(AppDatabase db, Tenant tenant) => Ordered(OrderLines(db, Resolve(db, tenant)));

    private static List<SalesOrder> Ordered(List<(SalesOrder Order, SalesOrderItem Line)> lines) =>
        lines.Select(x => x.Order).Distinct().OrderBy(o => o.ConfirmedDate ?? o.DateCreated).ThenBy(o => o.Number).ToList();

    public static bool Ending(SalesSubscription s, DateTime today) =>
        s != null && s.ValidTo != null && s.ValidTo.Value.Date >= today.Date && s.ValidTo.Value.Date <= today.Date.AddDays(ActivityEngine.SubscriptionRenewalWindowDays);

    private static List<SalesSubscription> Renewals(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return new List<SalesSubscription>();
        var today = Clock.Today;
        var limit = today.AddDays(ActivityEngine.SubscriptionRenewalWindowDays + 1);
        var stored = Scope.OfTenant(db, tenant, db.SalesSubscriptionSet).Where(s => s.ValidTo != null && s.ValidTo >= today && s.ValidTo < limit).ToList();
        var tracked = db.SalesSubscriptionSet.Local.Where(s => s.Tenant == tenant).ToList();
        return stored.Concat(tracked).Distinct().Where(s => Ending(s, today)).OrderBy(s => s.ValidTo).ThenBy(s => s.Name).ToList();
    }

    public static HashSet<Guid> Covered(AppDatabase db, Tenant tenant, string kind)
    {
        var none = new HashSet<Guid>();
        if (db == null || !IsKind(kind))
            return none;
        tenant = Resolve(db, tenant);
        if (tenant == null)
            return none;
        var waiting = Waiting(db, tenant, kind);
        if (waiting.Count == 0)
            return none;
        if (OpenOf(db, tenant, kind).Count == 0 && (waiting.Count < Threshold(kind) || ActivityTemplates.Live(db, kind) == null))
            return none;
        if (kind == ActivityEngine.CostClassify)
            return new HashSet<Guid>(OpenLines(db, tenant).Select(l => l.Invoice.Id).Distinct().ToList());
        return waiting.Ids;
    }

    private static IQueryable<IncomingInvoiceItem> OpenLines(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return db.IncomingInvoiceItemSet.Where(l => false);
        return db.IncomingInvoiceItemSet.Where(l => l.Invoice.Tenant == tenant
            && l.Invoice.Status != IncomingInvoiceStatus.CANCELLED
            && (l.CostCategory == null || l.Classification == null || l.Classification == CostClassification.NONE || l.Classification == CostClassification.AI));
    }

    public sealed class Facts
    {
        public int Count;
        public int Parties;
        public int Lines;
        public List<(string Code, decimal Amount)> Amounts = new List<(string Code, decimal Amount)>();

        public List<string> Numbers = new List<string>();
    }

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<(Guid, string), Facts>> FactsCache =
        new ConditionalWeakTable<AppDatabase, Dictionary<(Guid, string), Facts>>();

    public static Facts FactsOf(AppDatabase db, Tenant company, string kind)
    {
        var tenant = Resolve(db, company);
        var key = (tenant?.Id ?? Guid.Empty, kind ?? "");
        var cache = FactsCache.GetOrCreateValue(db);
        if (cache.TryGetValue(key, out var kept))
            return kept;
        var facts = Compute(db, tenant, kind);
        cache[key] = facts;
        return facts;
    }

    private static Facts Compute(AppDatabase db, Tenant tenant, string kind)
    {
        var first = tenant == null ? "" : Fin.BaseCode(db, tenant);
        return kind == ActivityEngine.CostClassify ? CostFacts(db, tenant, first)
            : kind == ActivityEngine.OrderProcessed ? DraftFacts(db, tenant, first)
            : kind == ActivityEngine.OrderNotInvoiced ? OrderFacts(OrderLines(db, tenant), first)
            : kind == ActivityEngine.SubscriptionEnding ? RenewalFacts(Renewals(db, tenant))
            : new Facts();
    }

    private static Facts RenewalFacts(List<SalesSubscription> subscriptions) => new Facts
    {
        Count = subscriptions.Count,
        Parties = subscriptions.Select(s => s.Customer?.Id ?? s.Sale?.Customer?.Id ?? Guid.Empty).Distinct().Count(),
        Numbers = subscriptions.Select(RenewalLine).ToList(),
    };

    private static string RenewalLine(SalesSubscription s)
    {
        var customer = s.Customer?.Company?.Name ?? s.Sale?.Customer?.Company?.Name ?? "";
        var name = (s.Name ?? "").Trim();
        var what = customer.Length > 0 ? customer + ": " + name : name;
        return what + " (ends " + (s.ValidTo.HasValue ? TodayFormat.Date(s.ValidTo.Value) : "") + ")";
    }

    private static Facts CostFacts(AppDatabase db, Tenant tenant, string first)
    {
        var rows = OpenLines(db, tenant)
            .Select(l => new
            {
                InvoiceId = l.Invoice.Id,
                SupplierId = l.Invoice.Supplier != null ? (Guid?)l.Invoice.Supplier.Id : (l.Invoice.Purchase != null && l.Invoice.Purchase.Supplier != null ? (Guid?)l.Invoice.Purchase.Supplier.Id : null),
                Currency = l.Invoice.Currency == null ? null : l.Invoice.Currency.Code,
                l.Quantity,
                l.UnitPrice,
                l.DiscountPercent,
            })
            .ToList();
        return new Facts
        {
            Lines = rows.Count,
            Count = rows.Select(r => r.InvoiceId).Distinct().Count(),
            Parties = rows.Where(r => r.SupplierId != null).Select(r => r.SupplierId).Distinct().Count(),
            Amounts = Currencies.SumPerCurrency(rows, r => (r.Currency ?? "").Trim(), r => InvoiceAmounts.LineNetRounded(r.Quantity, r.UnitPrice, r.DiscountPercent), first),
        };
    }

    private static Facts DraftFacts(AppDatabase db, Tenant tenant, string first)
    {
        var amounts = Drafts(db, tenant).Select(i => InvoiceAmounts.Of(db, i)).ToList();
        return new Facts { Count = amounts.Count, Amounts = Currencies.SumPerCurrency(amounts, a => (a.Currency ?? "").Trim(), a => a.Gross, first) };
    }

    private static Facts OrderFacts(List<(SalesOrder Order, SalesOrderItem Line)> lines, string first)
    {
        return new Facts
        {
            Count = lines.Select(x => x.Order.Id).Distinct().Count(),
            Amounts = Currencies.SumPerCurrency(lines, x => (((x.Order.Currency ?? x.Order.Sale?.Currency)?.Code) ?? first).Trim().ToUpperInvariant(), x => Rounding.R2(CaseLines.Net(x.Line)), first),
            Numbers = Ordered(lines).Select(o => o.Number ?? "").ToList(),
        };
    }

    public static string Cell(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity summary, bool opens)
    {
        var kind = summary?.SummaryKey;

        if (FinanceWatchers.IsKind(kind))
            return FinanceWatchers.Cell(db, ctx, summary, opens);
        if (!IsKind(kind))
            return "";
        if (kind == ActivityEngine.CostClassify && !ActivityInbox.SeesCosts(db, ctx, Scope.TenantOf(db, summary)))
            return "";
        var t = App.Translations;
        var f = FactsOf(db, summary.Tenant, kind);
        string count, url, parties = null, amount;
        if (kind == ActivityEngine.CostClassify)
        {
            count = Form(f.Count, t.TodayOverdueInvoicesOne, t.TodayOverdueInvoicesFew, t.TodayOverdueInvoicesMany);
            parties = Form(f.Parties, t.TodaySummarySuppliersOne, t.TodaySummarySuppliersFew, t.TodaySummarySuppliersMany);
            url = CostClassifyUrl;
            amount = t.TodaySummaryAmount;
        }
        else if (kind == ActivityEngine.OrderProcessed)
        {
            count = Form(f.Count, t.TodaySummaryDraftsOne, t.TodaySummaryDraftsFew, t.TodaySummaryDraftsMany);
            url = DraftsUrl;
            amount = t.TodaySummaryAmountGross;
        }
        else if (kind == ActivityEngine.SubscriptionEnding)
        {
            count = Form(f.Count, t.TodaySummaryRenewalsOne, t.TodaySummaryRenewalsFew, t.TodaySummaryRenewalsMany);
            parties = Form(f.Parties, t.TodaySummaryCustomersOne, t.TodaySummaryCustomersFew, t.TodaySummaryCustomersMany);

            url = null;
            amount = null;
        }
        else
        {
            count = Form(f.Count, t.TodaySummaryOrdersOne, t.TodaySummaryOrdersFew, t.TodaySummaryOrdersMany);

            url = null;
            amount = t.TodaySummaryAmount;
        }
        var counted = string.Format(count, f.Count);
        var parts = new List<string> { opens && url != null ? "[" + ActivityInbox.Md(counted) + "](<" + url + ">)" : ActivityInbox.Md(counted) };
        if (parties != null)
            parts.Add(ActivityInbox.Md(string.Format(parties, f.Parties)));
        if (f.Amounts.Count > 0 && amount != null)
            parts.Add(ActivityInbox.Md(string.Format(amount, TodayFormat.Money(f.Amounts))).Replace(' ', ' '));
        return string.Join(" · ", parts);
    }

    public static bool MayDone(AppDatabase db, Activity a)
    {
        if (!IsSummary(a))
            return true;
        if (FinanceWatchers.IsKind(a.SummaryKey))
            return FinanceWatchers.MayDone(db, a);
        try { return a.SummaryKey == ActivityEngine.CostClassify ? !CostWaits(db, Resolve(db, a.Tenant)) : FactsOf(db, a.Tenant, a.SummaryKey).Count == 0; }
        catch (Exception) { return false; }
    }

    private static bool NothingWaits(AppDatabase db, Activity a)
    {
        if (FinanceWatchers.IsKind(a.SummaryKey))
            return FinanceWatchers.NothingHolds(db, a);
        try { return Waiting(db, Resolve(db, a.Tenant), a.SummaryKey).Count == 0; }
        catch (Exception) { return false; }
    }

    private static readonly ConditionalWeakTable<AppDatabase, HashSet<Activity>> ClosedByWriter =
        new ConditionalWeakTable<AppDatabase, HashSet<Activity>>();

    public static void ClosingByWriter(AppDatabase db, Activity a)
    {
        if (db != null && a != null)
            ClosedByWriter.GetOrCreateValue(db).Add(a);
    }

    public static void RequireOpen(AppDatabase db, Activity a)
    {
        if (!IsSummary(a) || a.Status != ActivityState.CLOSE)
            return;
        if (ClosedByWriter.TryGetValue(db, out var closed) && closed.Contains(a))
            return;
        if (!NothingWaits(db, a))
            throw new BusinessException(App.Translations.MsgSummaryClosesItself);
    }

    private static string DescriptionOf(AppDatabase db, Tenant tenant, string kind, Waits waiting)
    {
        var first = tenant == null ? "" : Fin.BaseCode(db, tenant);
        if (kind == ActivityEngine.OrderNotInvoiced)
            return OrdersText(OrderFacts(waiting.Lines, first));
        if (kind == ActivityEngine.SubscriptionEnding)
            return ListText(RenewalsIntro, RenewalFacts(waiting.Subscriptions).Numbers, "subscription(s)");
        return StaticText(kind);
    }

    private static string StaticText(string kind) =>
        kind == ActivityEngine.OrderProcessed ? DraftsIntro
        : kind == ActivityEngine.OrderNotInvoiced ? OrdersIntro
        : kind == ActivityEngine.SubscriptionEnding ? RenewalsIntro
        : ClassifyIntro;

    internal const string DraftsIntro = "Draft invoices wait to be checked and issued. The row counts them and their total with VAT; it opens the drafts. Closes itself when no draft waits.";

    internal const string ClassifyIntro = "Lines of supplier invoices wait for their cost category. The row counts the invoices, the suppliers and the amount; it opens the list of the suppliers to classify. Closes itself when every line is classified.";

    internal const string OrdersIntro = "Confirmed orders have no invoice two months after the month they were expected to be invoiced in (the cash outlook moves them to this month every month). Invoice them, set the date they will be invoiced on (Next billing of their lines or Required date), or close them. The row counts them and their open lines without VAT. Closes itself when none waits.";

    internal const string OverdueIntro = "Invoices past their due date wait for their payment. FlowERP sends no reminders: who owes what is in the list of the unpaid invoices. Closes itself when every invoice is paid.";

    internal const string RenewalsIntro = "Subscriptions end within 30 days. Agree a renewal with each customer (set a new end date of the subscription, or clear it) or let it end. The row counts them and their customers. Closes itself when none ends within 30 days.";

    public static void OnClosed(Activity a)
    {
        if (!IsSummary(a) || a.Status == ActivityState.NEW)
            return;
        var text = StaticText(a.SummaryKey);
        if ((a.SummaryKey == ActivityEngine.OrderNotInvoiced || a.SummaryKey == ActivityEngine.SubscriptionEnding) && a.Description != text)
            a.Description = text;
    }

    private static string OrdersText(Facts f)
    {
        var lines = new List<string> { OrdersIntro, "" };
        lines.Add("- " + ActivityInbox.Md(string.Join(", ", f.Numbers.Take(NumbersInText))));
        if (f.Numbers.Count > NumbersInText)
            lines.Add($"- and {f.Numbers.Count - NumbersInText} more order(s).");
        return string.Join("\n", lines);
    }

    private static string ListText(string intro, List<string> items, string what)
    {
        var lines = new List<string> { intro, "" };
        lines.AddRange(items.Take(NumbersInText).Select(x => "- " + ActivityInbox.Md(x)));
        if (items.Count > NumbersInText)
            lines.Add($"- and {items.Count - NumbersInText} more {what}.");
        return string.Join("\n", lines);
    }

    private const int NumbersInText = 50;

    private static Tenant Resolve(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return null;
        var id = tenant.Id;
        return db.TenantSet.Local.FirstOrDefault(x => x.Id == id) ?? db.TenantSet.Where(x => x.Id == id).FirstOrDefault() ?? tenant;
    }

    private static string Form(int n, string one, string few, string many) => n == 1 ? one : n >= 2 && n <= 4 ? few : many;
}
