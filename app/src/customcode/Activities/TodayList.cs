namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

public static class TodayList
{

    public const int SortOverdueRows = 5;

    public const string GroupToday = "today";

    public const string GroupOverdue = "overdue";
    public const string GroupWeek = "week";
    public const string GroupLater = "later";

    public const string GroupAll = "all";

    public static readonly string[] Groups = { GroupToday, GroupOverdue, GroupWeek, GroupLater };

    public static IQueryable<Activity> InGridOrder(IQueryable<Activity> query) =>
        query.OrderBy(a => (a.DueDate ?? new DateTime(9999, 12, 31)).ToString() + a.DateCreated.ToString() + a.Id.ToString());

    public static IQueryable<Activity> Of(IQueryable<Activity> set, AppDatabase db, IBusinessContext<UserProfile> ctx, string group, string area) =>
        ByArea(ByGroup(Tasks(set, db, ctx), group), area);

    public static IQueryable<Activity> Tasks(IQueryable<Activity> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var low = FinanceWatchers.OutlookLow;
        var closeMonth = FinanceWatchers.CloseMonth;

        var overdueSummary = ActivityEngine.InvoiceOverdue;
        var invWaits = ActivityEngine.InvoicingWaits;
        var faktAppCheck = ActivityEngine.FaktAppCheck;
        var current = TenantContext.Current(db, ctx);
        var multi = current != null && TenantContext.Mine(db, ctx).Count > 1;
        var boxShows = ShowsNumbers(db, ctx);
        return ActivityInbox.Mine(set, db, ctx)
            .Where(a => !(a.RunAt != null && a.Template != null
                && (a.Template.StepOperation == StepOperation.API_CALL || a.Template.StepOperation == StepOperation.AI_WRITE || a.Template.StepOperation == StepOperation.AI_ASSESSMENT)))
            .Where(a => a.SummaryKey == null || (a.SummaryKey != closeMonth && a.SummaryKey != overdueSummary))
            .Where(a => !boxShows || a.SummaryKey == null || a.SummaryKey != low || (multi && a.Tenant != null && a.Tenant != current))

            .Where(a => a.Sale == null || (a.Sale.Status != SaleStatus.DONE && a.Sale.Status != SaleStatus.CANCELED))
            .Where(a => a.SalesOrder == null || (a.SalesOrder.Status != SalesOrderStatus.CANCELLED && a.SalesOrder.Status != SalesOrderStatus.DECLINED))
            .Where(a => a.OutgoingInvoice == null || (a.OutgoingInvoice.Status != OutgoingInvoiceStatus.PAID
                && (a.OutgoingInvoice.Status != OutgoingInvoiceStatus.CANCELLED
                    || (a.Template != null && (a.Template.TriggerEvent == invWaits || a.Template.TriggerEvent == faktAppCheck)))))
            .Where(a => a.IncomingInvoice == null || (a.IncomingInvoice.Status != IncomingInvoiceStatus.PAID && a.IncomingInvoice.Status != IncomingInvoiceStatus.CANCELLED))
            .Where(a => a.SalesOffer == null || (a.SalesOffer.Status != SalesOfferStatus.CONFIRMED && a.SalesOffer.Status != SalesOfferStatus.DECLINED && a.SalesOffer.Status != SalesOfferStatus.CANCELLED));
    }

    public static IQueryable<Activity> Waiting(IQueryable<Activity> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        ActivityInbox.Mine(set, db, ctx).Where(a => a.RunAt != null && a.Template != null
            && (a.Template.StepOperation == StepOperation.API_CALL || a.Template.StepOperation == StepOperation.AI_WRITE || a.Template.StepOperation == StepOperation.AI_ASSESSMENT));

    public static int WaitingCount(AppDatabase db, IBusinessContext<UserProfile> ctx) => Waiting(db.ActivitySet, db, ctx).Count();

    public static string WaitingLabel(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        string.Format(App.Translations.TodayWaitingTitle, WaitingCount(db, ctx));

    public static string NextRun(Activity a)
    {
        var at = a?.RunAt;
        if (at == null) return "";
        var v = at.Value;
        return TodayFormat.Moment(v).Replace(' ', ' ');
    }

    public static int OverdueCount(AppDatabase db, IBusinessContext<UserProfile> ctx) => Count(db, ctx, GroupOverdue, "");

    public static string SortOverdueLabel(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        string.Format(App.Translations.TodaySortOverdue, OverdueCount(db, ctx));

    public static bool OffersSortOverdue(AppDatabase db, IBusinessContext<UserProfile> ctx, string area) =>
        OverdueCount(db, ctx) > SortOverdueRows && Count(db, ctx, GroupOverdue, area) > 0;

    public static int ActionableCount(AppDatabase db, IBusinessContext<UserProfile> ctx, string area = "") =>
        Count(db, ctx, GroupToday, area) + Count(db, ctx, GroupOverdue, area);

    public static int UpcomingCount(AppDatabase db, IBusinessContext<UserProfile> ctx, string area = "") =>
        Count(db, ctx, GroupWeek, area) + Count(db, ctx, GroupLater, area);

    public static string TabActionableLabel(AppDatabase db, IBusinessContext<UserProfile> ctx, string area) =>
        TabCount(App.Translations.TodayTabActionable, ActionableCount(db, ctx, area));

    public static string TabUpcomingLabel(AppDatabase db, IBusinessContext<UserProfile> ctx, string area) =>
        TabCount(App.Translations.TodayTabUpcoming, UpcomingCount(db, ctx, area));

    public static string TabToPayLabel(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        TabCount(App.Translations.TodayTabToPay, ActivityInbox.InvoicesToPayCount(db, ctx));

    public static bool HasSystemTab(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        JournalUi.HasRecent(db, ctx) || WaitingCount(db, ctx) > 0 || AiSuggestionStats.HasWeekly(db, ctx);

    private static string TabCount(string label, int count) => count > 0 ? $"{label} ({count})" : label;

    public static IQueryable<Activity> ByArea(IQueryable<Activity> query, string area)
    {
        var code = AreaCode(area);
        return code == "" ? query : query.Where(a => a.Area != null && a.Area.Code == code);
    }

    public static IQueryable<Activity> ByGroup(IQueryable<Activity> query, string group)
    {
        var today = Clock.Today;
        var afterTomorrow = today.AddDays(2);
        var week = today.AddDays(8);
        var valid = new DateTime(2000, 1, 1);
        switch (group)
        {
            case GroupToday: return query.Where(a => (a.SnoozedUntil != null && a.SnoozedUntil <= today)
                || (a.DueDate != null && a.DueDate >= today && a.DueDate < afterTomorrow));
            case GroupOverdue: return query.Where(a => (a.SnoozedUntil == null || a.SnoozedUntil > today)
                && a.DueDate != null && a.DueDate >= valid && a.DueDate < today);
            case GroupWeek: return query.Where(a => (a.SnoozedUntil == null || a.SnoozedUntil > today)
                && a.DueDate != null && a.DueDate >= afterTomorrow && a.DueDate < week);
            case GroupLater: return query.Where(a => (a.SnoozedUntil == null || a.SnoozedUntil > today)
                && (a.DueDate == null || a.DueDate < valid || a.DueDate >= week));
            case GroupAll: return query;
            default: return query.Where(a => false);
        }
    }

    public static int Count(AppDatabase db, IBusinessContext<UserProfile> ctx, string group, string area) => Of(db.ActivitySet, db, ctx, group, area).Count();

    public static string GroupLabel(AppDatabase db, IBusinessContext<UserProfile> ctx, string group, string area)
    {
        var name = group switch
        {
            GroupToday => App.Translations.TodayGroupSoon,
            GroupOverdue => App.Translations.InboxGroupOverdue,
            GroupWeek => App.Translations.InboxGroupThisWeek,
            _ => App.Translations.InboxGroupLater,
        };
        return string.Format(App.Translations.InboxFilterCount, name, Count(db, ctx, group, area));
    }

    public static readonly string[] AreaCodes = { "FINANCE", "INVOICING", "COSTS", "SALES", "ORDERS" };

    public const int AreaFilterRows = 5;

    public static string AreaCode(string area)
    {
        var code = (area ?? "").Trim().ToUpperInvariant();
        return Array.IndexOf(AreaCodes, code) >= 0 ? code : "";
    }

    public static string AreaLabel(Activity a)
    {
        var area = a?.Area;
        return area == null || area == Area.NONE ? "" : area.Name;
    }

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<string, int>> AreaCountsCache =
        new ConditionalWeakTable<AppDatabase, Dictionary<string, int>>();

    private static Dictionary<string, int> AreaCounts(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (AreaCountsCache.TryGetValue(db, out var kept))
            return kept;
        var counts = Of(db.ActivitySet, db, ctx, GroupAll, "")
            .Select(a => a.Area == null ? null : a.Area.Code)
            .ToList()
            .GroupBy(c => string.IsNullOrEmpty(c) ? "NONE" : c)
            .ToDictionary(g => g.Key, g => g.Count());
        AreaCountsCache.AddOrUpdate(db, counts);
        return counts;
    }

    public static int AreaCount(AppDatabase db, IBusinessContext<UserProfile> ctx, string area) =>
        AreaCounts(db, ctx).TryGetValue(AreaCode(area), out var n) ? n : 0;

    public static bool ShowsAreas(AppDatabase db, IBusinessContext<UserProfile> ctx, string chosen)
    {
        if (AreaCode(chosen) != "")
            return true;
        var counts = AreaCounts(db, ctx);
        return counts.Values.Sum() > AreaFilterRows && AreaCodes.Count(c => counts.ContainsKey(c)) >= 2;
    }

    public static bool IsArea(string chosen, string area) => AreaCode(chosen) == AreaCode(area);

    public static bool OffersArea(AppDatabase db, IBusinessContext<UserProfile> ctx, string chosen, string area) =>
        !IsArea(chosen, area) && AreaCount(db, ctx, area) > 0;

    public static string AreaChip(AppDatabase db, IBusinessContext<UserProfile> ctx, string area) =>
        string.Format(App.Translations.InboxFilterCount, ActivityArea.EntryOf(AreaCode(area)).Name, AreaCount(db, ctx, area));

    public static string Title(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var count = ActionableCount(db, ctx);
        return count == 0 ? App.Translations.TodayTitleEmpty : string.Format(App.Translations.TodayTitle, count);
    }

    public static string Badge(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try
        {
            var count = ActionableCount(db, ctx);
            return count == 0 ? null : count.ToString();
        }
        catch (Exception) { return null; }
    }

    public static string RecordCell(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        var record = ActivityInbox.RecordCell(db, ctx, a);
        if (!ShowsTenants(db, ctx))
            return record;
        var tenant = ActivityInbox.TenantLabel(db, a);
        if (string.IsNullOrWhiteSpace(tenant))
            return record;
        var label = "**" + ActivityInbox.Md(tenant) + "**";
        return string.IsNullOrEmpty(record) ? label : label + " · " + record;
    }

    public static string ToPayCell(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoice invoice)
    {
        var record = ActivityInbox.ToPayCell(db, ctx, invoice);
        if (!ShowsTenants(db, ctx))
            return record;
        var tenant = ActivityInbox.ToPayTenant(db, invoice);
        if (string.IsNullOrWhiteSpace(tenant))
            return record;
        var label = "**" + ActivityInbox.Md(tenant) + "**";
        return string.IsNullOrEmpty(record) ? label : label + " · " + record;
    }

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<Guid, bool>> ShowsTenantsCache =
        new ConditionalWeakTable<AppDatabase, Dictionary<Guid, bool>>();

    public static bool ShowsTenants(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var user = TenantContext.UserOf(ctx);
        if (user == null)
            return false;
        var cache = ShowsTenantsCache.GetOrCreateValue(db);
        if (!cache.TryGetValue(user.Id, out var shows))
            cache[user.Id] = shows = ActivityInbox.ShowsTenants(db, ctx);
        return shows;
    }

    public static bool ShowsNumbers(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try { return Fin.Current(db, ctx) != null && FinanceQuery.CanSee(db, ctx) && TenantModules.IsOn(db, ctx, TenantModules.Finance); }
        catch (Exception) { return false; }
    }

    private sealed class Numbers
    {
        public FinanceUi.Kpi Kpi = new FinanceUi.Kpi();
        public FinanceQuery.OverdueSummary Overdue = new FinanceQuery.OverdueSummary();
    }

    private static readonly ConditionalWeakTable<AppDatabase, Numbers> NumbersCache = new ConditionalWeakTable<AppDatabase, Numbers>();

    private static FinanceUi.Kpi Kpi(AppDatabase db, IBusinessContext<UserProfile> ctx) => NumbersOf(db, ctx).Kpi;

    private static Numbers NumbersOf(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (NumbersCache.TryGetValue(db, out var kept))
            return kept;
        var numbers = new Numbers();
        if (ShowsNumbers(db, ctx))
        {
            var tenant = Fin.Current(db, ctx);
            var kpi = numbers.Kpi;
            kpi.Currency = Fin.BaseCode(db, tenant);

            var position = FinancePosition.Of(db, tenant, FinanceQuery.ScenarioOf(db, ctx, FinanceQuery.SavedView(db, ctx)));
            kpi.HasCash = position.HasBalance;
            kpi.OpeningDate = position.OpeningDate;
            if (kpi.HasCash) kpi.CashToday = position.Cash;

            numbers.Overdue = FinanceQuery.OverdueOf(db, tenant);
            kpi.Overdue = numbers.Overdue.Amount;
        }
        NumbersCache.AddOrUpdate(db, numbers);
        return numbers;
    }

    public static bool HasCash(AppDatabase db, IBusinessContext<UserProfile> ctx) => Kpi(db, ctx).HasCash;
    public static bool IsBalanceStale(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Kpi(db, ctx) is FinanceUi.Kpi k && k.HasCash && (Clock.Today - k.OpeningDate.Date).TotalDays > FinanceAnswer.OldBalanceDays;
    public static Jetveo.Runtime.Api.UI.BoxSurface CashSurface(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        !HasCash(db, ctx) || IsBalanceStale(db, ctx) ? Jetveo.Runtime.Api.UI.BoxSurface.Warning
            : CashToday(db, ctx) < 0m ? Jetveo.Runtime.Api.UI.BoxSurface.Danger
            : Jetveo.Runtime.Api.UI.BoxSurface.Surface;
    public static Jetveo.Runtime.Api.UI.BoxSurface OutlookSurface(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var verdict = FinanceOutlook.AnswerOf(db, ctx)?.Verdict;
        return verdict == FinanceAnswer.YES ? Jetveo.Runtime.Api.UI.BoxSurface.Success
            : verdict == FinanceAnswer.NO ? Jetveo.Runtime.Api.UI.BoxSurface.Danger
            : Jetveo.Runtime.Api.UI.BoxSurface.Warning;
    }
    public static Jetveo.Runtime.Api.UI.BoxSurface OverdueSurface(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        HasOverdue(db, ctx) ? Jetveo.Runtime.Api.UI.BoxSurface.Danger : Jetveo.Runtime.Api.UI.BoxSurface.Success;
    public static decimal CashToday(AppDatabase db, IBusinessContext<UserProfile> ctx) => Kpi(db, ctx).CashToday;
    public static string CashText(AppDatabase db, IBusinessContext<UserProfile> ctx) => Kpi(db, ctx).CashText;
    public static string CashCaption(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var caption = Kpi(db, ctx).CashCaption;
        if (!ShowsTenants(db, ctx))
            return caption;
        var tenant = Fin.Current(db, ctx);
        var code = tenant?.Code;
        return string.IsNullOrWhiteSpace(code) ? caption : code + " · " + caption;
    }
    public static decimal Overdue(AppDatabase db, IBusinessContext<UserProfile> ctx) => Kpi(db, ctx).Overdue;
    public static string OverdueText(AppDatabase db, IBusinessContext<UserProfile> ctx) => Kpi(db, ctx).OverdueText;

    public static bool HasOverdue(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var o = NumbersOf(db, ctx).Overdue;
        return o.Count > 0 || o.Amount != 0m;
    }

    public static string OverdueCaption(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var o = NumbersOf(db, ctx).Overdue;
        if (o.Count == 0) return App.Translations.TodayOverdueCaptionNone;
        var invoices = string.Format(Form(o.Count, App.Translations.TodayOverdueInvoicesOne, App.Translations.TodayOverdueInvoicesFew, App.Translations.TodayOverdueInvoicesMany), o.Count);
        var oldest = string.Format(Form(o.OldestDays, App.Translations.TodayOverdueOldestOne, App.Translations.TodayOverdueOldestFew, App.Translations.TodayOverdueOldestMany), o.OldestDays);
        return string.Format(App.Translations.TodayOverdueCaption, invoices, oldest);
    }

    private sealed class OutlookTaskHolder { public Activity Task; }

    private static readonly ConditionalWeakTable<AppDatabase, OutlookTaskHolder> OutlookTaskCache = new ConditionalWeakTable<AppDatabase, OutlookTaskHolder>();

    public static Activity OutlookTask(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (OutlookTaskCache.TryGetValue(db, out var kept))
            return kept.Task;
        Activity task = null;
        try
        {
            if (ShowsNumbers(db, ctx))
            {
                var low = FinanceWatchers.OutlookLow;
                task = Scope.Of(db, ctx, ActivityInbox.Mine(db.ActivitySet, db, ctx))
                    .Where(a => a.SummaryKey == low)
                    .ToList()
                    .OrderBy(a => a.DateCreated)
                    .FirstOrDefault(a => ActivityKinds.MayHandle(db, ctx, a));
            }
        }
        catch (Exception) { task = null; }
        OutlookTaskCache.AddOrUpdate(db, new OutlookTaskHolder { Task = task });
        return task;
    }

    public static bool HasOutlookTask(AppDatabase db, IBusinessContext<UserProfile> ctx) => OutlookTask(db, ctx) != null;

    public static string OutlookTaskUrl(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        OutlookTask(db, ctx) is Activity task ? "/app/activity-detail/" + task.Id : "";

    private static FinancePosition.ToInvoice ToInvoice(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        ShowsNumbers(db, ctx) ? FinanceOutlook.ToInvoiceOf(db, ctx, Fin.ThisMonth) : null;

    public static bool HasToInvoice(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        ToInvoice(db, ctx) is FinancePosition.ToInvoice t && Math.Round(t.Amount) != 0m;

    public static string ToInvoiceLabel(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        string.Format(App.Translations.TodayToInvoiceLabel, FinanceOutlook.MonthIn(Fin.ThisMonth));

    public static decimal ToInvoiceAmount(AppDatabase db, IBusinessContext<UserProfile> ctx) => ToInvoice(db, ctx)?.Amount ?? 0m;

    public static string ToInvoiceText(AppDatabase db, IBusinessContext<UserProfile> ctx) => FinanceOutlook.MoneyText(db, ctx, ToInvoiceAmount(db, ctx));

    public static string ToInvoiceCaption(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var t = ToInvoice(db, ctx);
        if (t == null) return "";
        var docs = string.Format(Form(t.Count, App.Translations.TodayToInvoiceDocsOne, App.Translations.TodayToInvoiceDocsFew, App.Translations.TodayToInvoiceDocsMany), t.Count);
        return string.Format(App.Translations.TodayToInvoiceCaption, docs, FinanceOutlook.MoneyText(db, ctx, t.Issued));
    }

    public static string ToInvoiceNoneText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var t = ToInvoice(db, ctx);
        return t == null || Math.Round(t.Issued) == 0m
            ? App.Translations.TodayToInvoiceNone
            : string.Format(App.Translations.TodayToInvoiceCaption, App.Translations.TodayToInvoiceNone, FinanceOutlook.MoneyText(db, ctx, t.Issued));
    }

    public static string ToInvoiceUrl() => FinanceOutlook.ItemsUrl(Fin.ThisMonth, "INVOICE_DRAFTS", "ORDERS", "SUBSCRIPTIONS");

    private static string Form(int n, string one, string few, string many) => n == 1 ? one : n >= 2 && n <= 4 ? few : many;
}
