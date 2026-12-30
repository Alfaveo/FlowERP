namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class ActivityInbox
{

    public static IQueryable<Activity> Mine(IQueryable<Activity> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {

        var today = Clock.Today;
        return ActivityKinds.Routed(Scope.MemberActivities(db, ctx, set)
            .Where(a => a.Status == ActivityState.NEW && a.Visibility == ActivityVisibility.BUSINESS
                && (a.SnoozedUntil == null || a.SnoozedUntil <= today)), db, ctx)
            .OrderBy(a => a.DueDate);
    }

    public static List<Activity> ForUser(AppDatabase db, Guid? userId)
    {
        return db.ActivitySet
            .Where(a => a.Status == ActivityState.NEW && a.Visibility == ActivityVisibility.BUSINESS)
            .ToList()
            .Where(a => OwnerId(a) == null || (userId != null && OwnerId(a) == userId))
            .OrderBy(a => a.DueDate ?? DateTime.MaxValue)
            .ToList();
    }

    private static Guid? OwnerId(Activity a)
    {
        try { return a.Owner?.Id; }
        catch (Exception) { return null; }
    }

    public static string RecordCell(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        if (ActivitySummaries.IsSummary(a))
            return ActivitySummaries.Cell(db, ctx, a, OpensRecord(db, ctx, a));
        string what = null;
        string amount = null;
        DateTime? due = null;
        if (a.OutgoingInvoice != null) { what = string.Format(App.Translations.InboxRecordInvoice, NumberOf(a.OutgoingInvoice.Number)); due = a.OutgoingInvoice.DueDate; amount = InvoiceTotal(db, a.OutgoingInvoice, a.Template?.TriggerEvent == ActivityEngine.InvoiceOverdue); }
        else if (a.SalesOrder != null) what = string.Format(App.Translations.InboxRecordOrder, NumberOf(a.SalesOrder.Number));
        else if (a.SalesOffer != null) what = string.Format(App.Translations.InboxRecordOffer, NumberOf(a.SalesOffer.Number));
        else if (a.SalesSubscription != null) what = string.Format(App.Translations.InboxRecordSubscription, a.SalesSubscription.Name ?? "").Trim();
        else if (a.IncomingInvoice != null) { what = string.Format(App.Translations.InboxRecordIncomingInvoice, NumberOf(a.IncomingInvoice.Number)); due = a.IncomingInvoice.DueDate; amount = InvoiceTotal(a.IncomingInvoice); }
        else if (a.Sale != null) what = string.Format(App.Translations.InboxRecordCase, string.IsNullOrWhiteSpace(a.Sale.RunningNumber) ? a.Sale.Name : a.Sale.RunningNumber);
        else if (a.Purchase != null) what = string.Format(App.Translations.InboxRecordPurchase, string.IsNullOrWhiteSpace(a.Purchase.RunningNumber) ? a.Purchase.Name : a.Purchase.RunningNumber);
        else if (a.FinancePlan != null) what = a.FinancePlan.Name;

        var url = OpensRecord(db, ctx, a) ? RecordUrl(a) : "";
        var documentLink = a.OutgoingInvoice != null || a.SalesOrder != null || a.SalesOffer != null || a.SalesSubscription != null || a.IncomingInvoice != null || a.Sale != null;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(what)) parts.Add(LinkOrText(what.Trim(), documentLink ? url : ""));
        if (!string.IsNullOrWhiteSpace(a.Company?.Name)) parts.Add(LinkOrText(a.Company.Name, documentLink ? "" : url));
        if (!string.IsNullOrEmpty(amount)) parts.Add(Md(amount));

        if (due != null && due.Value.Year >= 2000)
            parts.Add(Md(string.Format(App.Translations.InboxRecordDue, TodayFormat.DateShort(due.Value))));

        if (a.IncomingInvoice != null && a.IncomingInvoice.Items != null && a.IncomingInvoice.Items.Any(CostClassifier.HasAiSuggestion)
            && SeesCosts(db, ctx, a.IncomingInvoice.Tenant))
            parts.Add(Md(App.Translations.InboxRecordAiSuggestion));
        return string.Join(" · ", parts);
    }

    public static bool SeesCosts(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        try { return Access.CanIn(ctx, db, Permission.CostsView, tenant); }
        catch (Exception) { return false; }
    }

    private static string InvoiceTotal(AppDatabase db, OutgoingInvoice invoice, bool remaining = false)
    {
        try
        {
            var amounts = InvoiceAmounts.Of(db, invoice);
            return Amount(remaining ? amounts.Remaining : amounts.Gross, amounts.Currency);
        }
        catch (Exception) { return null; }
    }

    private static string InvoiceTotal(IncomingInvoice invoice)
    {
        try
        {
            var amounts = InvoiceAmounts.Of(invoice);
            return Amount(amounts.Gross, amounts.Currency);
        }
        catch (Exception) { return null; }
    }

    private static string Amount(decimal value, string currency) => TodayFormat.Money(value, currency).Replace(' ', ' ');

    private static bool OpensRecord(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        try
        {
            var current = TenantContext.Current(db, ctx);
            return TenantContext.Same(a?.Tenant, current);
        }
        catch (Exception) { return false; }
    }

    private static string LinkOrText(string text, string url) => string.IsNullOrEmpty(url) ? Md(text) : "[" + Md(text) + "](<" + url + ">)";

    public static string Md(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if (c < 128 && (char.IsPunctuation(c) || char.IsSymbol(c))) sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static string WithoutRecord(Activity a, string name)
    {
        name ??= "";
        var at = name.IndexOf(": ", StringComparison.Ordinal);
        if (at > 0)
        {
            var tail = name.Substring(at + 2);
            var key = RecordKey(a);
            if (!string.IsNullOrWhiteSpace(key) && tail.Contains(key)) return name.Substring(0, at);
        }
        var company = a.Company?.Name;
        if (!string.IsNullOrWhiteSpace(company) && name.EndsWith(" (" + company + ")", StringComparison.Ordinal) && name.Length > company.Length + 3)
            return name.Substring(0, name.Length - company.Length - 3);
        return name;
    }

    private static string RecordKey(Activity a)
    {
        string key = null;
        if (a.OutgoingInvoice != null) key = a.OutgoingInvoice.Number;
        else if (a.SalesOrder != null) key = a.SalesOrder.Number;
        else if (a.SalesOffer != null) key = a.SalesOffer.Number;
        else if (a.SalesSubscription != null) key = a.SalesSubscription.Name;
        else if (a.IncomingInvoice != null) key = a.IncomingInvoice.Number;
        else if (a.Sale != null) key = string.IsNullOrWhiteSpace(a.Sale.RunningNumber) ? a.Sale.Name : a.Sale.RunningNumber;
        else if (a.Purchase != null) key = string.IsNullOrWhiteSpace(a.Purchase.RunningNumber) ? a.Purchase.Name : a.Purchase.RunningNumber;
        else if (a.FinancePlan != null) key = a.FinancePlan.Name;
        return string.IsNullOrWhiteSpace(key) ? a.Company?.Name : key;
    }

    private static string NumberOf(string number) => string.IsNullOrWhiteSpace(number) ? App.Translations.InboxRecordNoNumber : number;

    public static string TaskTitle(Activity a) => WithoutRecord(a, TemplateTitle(a));

    public static string AmountOf(AppDatabase db, Activity a)
    {
        if (a?.OutgoingInvoice != null) return InvoiceTotal(db, a.OutgoingInvoice);
        if (a?.IncomingInvoice != null) return InvoiceTotal(a.IncomingInvoice);
        return null;
    }

    public static string InboxTitle(Activity a)
    {

        if (AiSuggestions.Is(a))
            return AiSuggestions.Title(a);
        var title = WithoutRecord(a, TemplateTitle(a));
        if (OwnerId(a) != null)
            return title;
        var queue = string.IsNullOrWhiteSpace(a.Team) ? App.Translations.InboxUnassigned : string.Format(App.Translations.InboxTeamQueue, Title(a.Team));
        return title + " · " + queue;
    }

    public static string DueLabel(Activity a) => (DueText(a) ?? "").Replace(' ', ' ');

    private static string DueText(Activity a) => DueText(NoDue(a) ? null : a.DueDate);

    private static string DueText(DateTime? date)
    {
        if (date == null || date.Value.Year < 2000)
            return App.Translations.InboxGroupNoDueDate;
        var due = date.Value.Date;

        var days = (due - Clock.Today).Days;
        if (days < 0)
        {

            var n = -days;
            return string.Format(n == 1 ? App.Translations.InboxDueOverdueOne : n < 5 ? App.Translations.InboxDueOverdueFew : App.Translations.InboxDueOverdueMany, n);
        }
        if (days == 0) return App.Translations.InboxGroupToday;
        if (days == 1) return App.Translations.InboxDueTomorrow;
        if (days <= 7) return string.Format(App.Translations.InboxDueThisWeek, TodayFormat.Day(due));
        return TodayFormat.Date(due);
    }

    public static bool IsOverdue(Activity a) => !NoDue(a) && a.DueDate.Value.Date < Clock.Today;

    private static bool NoDue(Activity a) => a.DueDate == null || a.DueDate.Value.Year < 2000;

    public static string RecordUrl(Activity a)
    {
        if (a.OutgoingInvoice != null) return AppUrls.Path(App.Urls.Pages.Outgoing_Invoice_detail.Generate(a.OutgoingInvoice));
        if (a.SalesOrder != null) return AppUrls.Path(App.Urls.Pages.Sales_Order_detail.Generate(a.SalesOrder));
        if (a.SalesOffer != null) return AppUrls.Path(App.Urls.Pages.Sales_Offer_detail.Generate(a.SalesOffer));
        if (a.SalesSubscription != null) return AppUrls.Path(App.Urls.Pages.Sales_Subscription_detail.Generate(a.SalesSubscription));
        if (a.IncomingInvoice != null) return AppUrls.Path(App.Urls.Pages.Incoming_Invoice_detail.Generate(a.IncomingInvoice));
        if (a.Sale != null) return AppUrls.Path(App.Urls.Pages.Sale_detail.Generate(a.Sale));
        if (a.Company != null) return AppUrls.Path(App.Urls.Pages.Company_detail.Generate(a.Company));
        return string.Empty;
    }

    public static string TenantLabel(AppDatabase db, Activity a)
    {
        try { return Scope.TenantOf(db, a)?.Name ?? ""; }
        catch (Exception) { return ""; }
    }

    public static bool InCurrentTenant(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        try { return TenantContext.Same(Scope.TenantOf(db, a), TenantContext.Current(db, ctx)); }
        catch (Exception) { return false; }
    }

    public static Tenant ActivityTenant(AppDatabase db, Activity a)
    {
        try { return Scope.TenantOf(db, a); }
        catch (Exception) { return null; }
    }

    public static bool CanSwitchToActivityTenant(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        try
        {
            if (a == null || InCurrentTenant(db, ctx, a))
                return false;
            var target = Scope.TenantOf(db, a);
            return target != null && TenantContext.CanSwitch(db, ctx, target);
        }
        catch (Exception) { return false; }
    }

    public static string SwitchTenantLabel(AppDatabase db, Activity a)
    {
        var t = ActivityTenant(db, a);
        var name = !string.IsNullOrWhiteSpace(t?.Code) ? t.Code : t?.Name ?? "";
        return string.Format(App.Translations.ActivitySwitchCompany, name);
    }

    public static string ActivityPath(Activity a) =>
        a == null ? "" : AppUrls.Path(App.Urls.Pages.Activity_detail.Generate(a));

    public static bool MayClose(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        try { return Scope.CanView(db, ctx, a) && Scope.MayWriteIn(db, ctx, a) && ActivityKinds.MayHandle(db, ctx, a); }
        catch (Exception) { return false; }
    }

    public static bool MayDone(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        if (!MayCloseStep(db, ctx, a))
            return false;
        try { return EngineQueue.MayFinishOnDone(db, ctx, a); }
        catch (Exception) { return false; }
    }

    private static bool MayCloseStep(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        if (!MayClose(db, ctx, a) || !ActivitySummaries.MayDone(db, a))
            return false;
        try
        {
            if (!EngineQueue.IsWaiting(a))
                return true;
            var tenant = Scope.TenantOf(db, a);
            var action = EngineQueue.ActionPermission(a.Template);
            return Access.CanIn(ctx, db, Permission.ApiStepConfirm, tenant) && (action == null || Access.CanIn(ctx, db, action.Value, tenant));
        }
        catch (Exception) { return false; }
    }

    public static bool MayConfirm(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a)
    {
        if (!MayClose(db, ctx, a))
            return false;
        try
        {

            if (!EngineQueue.IsPayStep(a.Template))
            {
                var action = EngineQueue.ActionPermission(a.Template);
                if (action != null && !Access.CanIn(ctx, db, action.Value, Scope.TenantOf(db, a)))
                    return false;
                return MayCloseStep(db, ctx, a) && (!EngineQueue.MaybeSent(a) || Access.CanIn(ctx, db, Permission.ApiStepConfirm, Scope.TenantOf(db, a)));
            }
            TenantContext.Bind(db, ctx);
            using (TenantContext.WorkingIn(db, Scope.TenantOf(db, a)))
                return EngineQueue.WhyNotConfirmPay(db, ctx, a) == null;
        }
        catch (Exception) { return false; }
    }

    public static bool MayDismiss(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a) =>
        MayClose(db, ctx, a) && MayLeave(db, ctx, a, ActivityState.CANCELLED);

    public static bool MayLeave(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity a, ActivityState to)
    {
        try
        {

            if (to == ActivityState.CLOSE && !ActivitySummaries.MayDone(db, a))
                return false;

            if (to == ActivityState.CLOSE && !EngineQueue.MayFinishOnDone(db, ctx, a))
                return false;
            if (a == null || !EngineQueue.IsPayStep(a.Template))
                return true;
            TenantContext.Bind(db, ctx);
            return ActivityEngine.WhyNotLeavePayStep(db, ctx, a, StepRunner.PurchaseOf(db, a), to) == null;
        }
        catch (Exception) { return false; }
    }

    public static bool ShowsTenants(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try { return TenantContext.Mine(db, ctx).Count > 1; }
        catch (Exception) { return true; }
    }

    private sealed class ToPayList
    {
        public List<Guid> Ids = new List<Guid>();
        public HashSet<Guid> InCurrentTenant = new HashSet<Guid>();
        public Dictionary<Guid, Activity> WaitingStep = new Dictionary<Guid, Activity>();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Dictionary<Guid, ToPayList>> ToPayCache =
        new System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Dictionary<Guid, ToPayList>>();

    public static List<Tenant> PayerTenants(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var user = TenantContext.UserOf(ctx);
        if (user == null || TenantContext.IsTechnical(user))
            return new List<Tenant>();
        return Scope.MemberTenants(db, ctx).Where(t => t != null && Access.CanIn(ctx, db, Permission.InvoiceIssue, t)).ToList();
    }

    private static ToPayList ToPay(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var user = TenantContext.UserOf(ctx);
        if (user == null)
            return new ToPayList();
        var cache = ToPayCache.GetOrCreateValue(db);
        if (cache.TryGetValue(user.Id, out var list))
            return list;
        list = new ToPayList();
        var current = TenantContext.Current(db, ctx);
        var seen = new HashSet<Guid>();
        var purchaseOf = new Dictionary<Guid, Guid>();
        foreach (var invoice in PayerTenants(db, ctx).SelectMany(t => InvoiceAmounts.UnpaidReceived(db, t)))
        {
            if (!seen.Add(invoice.Id))
                continue;
            list.Ids.Add(invoice.Id);
            if (Scope.Belongs(db, invoice, current))
                list.InCurrentTenant.Add(invoice.Id);
            if (invoice.Purchase != null)
                purchaseOf[invoice.Id] = invoice.Purchase.Id;
        }
        var steps = WaitingSteps(db, ctx, purchaseOf.Values.Distinct().ToList());
        foreach (var kv in purchaseOf)
            if (steps.TryGetValue(kv.Value, out var step))
                list.WaitingStep[kv.Key] = step;
        cache[user.Id] = list;
        return list;
    }

    private static Dictionary<Guid, Activity> WaitingSteps(AppDatabase db, IBusinessContext<UserProfile> ctx, List<Guid> purchaseIds)
    {
        var steps = new Dictionary<Guid, Activity>();
        if (purchaseIds.Count == 0)
            return steps;
        try
        {
            var open = db.ActivitySet.Where(a => a.Status == ActivityState.NEW
                    && ((a.Purchase != null && purchaseIds.Contains(a.Purchase.Id))
                        || (a.IncomingInvoice != null && a.IncomingInvoice.Purchase != null && purchaseIds.Contains(a.IncomingInvoice.Purchase.Id))))
                .ToList()
                .Where(a => a.Status == ActivityState.NEW && EngineQueue.IsPayStep(a.Template));
            foreach (var step in open)
            {
                var purchase = step.Purchase?.Id ?? step.IncomingInvoice?.Purchase?.Id;
                if (purchase == null || steps.ContainsKey(purchase.Value) || !Scope.CanView(db, ctx, step))
                    continue;
                steps[purchase.Value] = step;
            }
        }
        catch (Exception ex) { App.Log.Warning($"[Inbox] the payment steps of the invoices to pay were not read: {ex.Message}"); }
        return steps;
    }

    public static IQueryable<IncomingInvoice> InvoicesToPay(IQueryable<IncomingInvoice> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var ids = ToPay(db, ctx).Ids;
        return ids.Count == 0 ? set.Where(i => false) : set.Where(i => ids.Contains(i.Id));
    }

    public static int InvoicesToPayCount(AppDatabase db, IBusinessContext<UserProfile> ctx) => ToPay(db, ctx).Ids.Count;

    public static string InvoicesToPayTitle(AppDatabase db, IBusinessContext<UserProfile> ctx) => string.Format(App.Translations.InboxToPayTitle, InvoicesToPayCount(db, ctx));

    public static string ToPayDue(IncomingInvoice invoice) => (DueText(invoice?.DueDate) ?? "").Replace(' ', ' ');

    public static bool ToPayOverdue(IncomingInvoice invoice) => InvoiceAmounts.Of(invoice).Overdue;

    public static string ToPayCell(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoice invoice)
    {
        if (invoice == null)
            return "";
        var what = string.Format(App.Translations.InboxRecordIncomingInvoice, NumberOf(invoice.Number)).Trim();
        var url = ToPay(db, ctx).InCurrentTenant.Contains(invoice.Id) ? AppUrls.Path(App.Urls.Pages.Incoming_Invoice_detail.Generate(invoice)) : "";
        return LinkOrText(what, url);
    }

    public static string ToPaySupplier(IncomingInvoice invoice) => PurchaseCases.SupplierOf(invoice)?.Name ?? "";

    public static string ToPayRemaining(IncomingInvoice invoice)
    {
        if (invoice == null)
            return "";
        var amounts = InvoiceAmounts.Of(invoice);
        return Amount(amounts.Remaining, amounts.Currency);
    }

    public static string ToPayStepCell(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoice invoice)
    {
        if (invoice == null || !ToPay(db, ctx).WaitingStep.TryGetValue(invoice.Id, out var step))
            return "";
        return LinkOrText(App.Translations.InboxToPayStepWaits, AppUrls.Path(App.Urls.Pages.Activity_detail.Generate(step)));
    }

    public static bool ToPayInCurrentTenant(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid invoiceId) => ToPay(db, ctx).InCurrentTenant.Contains(invoiceId);

    public static string ToPayTenant(AppDatabase db, IncomingInvoice invoice)
    {
        try { return invoice?.Tenant?.Name ?? ""; }
        catch (Exception) { return ""; }
    }

    public static string TemplateTitle(Activity a)
    {
        var name = a.Name ?? string.Empty;
        var template = a.Template;
        var templateName = template?.Name;
        if (string.IsNullOrEmpty(templateName) || !(name == templateName || name.StartsWith(templateName + ":", StringComparison.Ordinal)))
            return name;

        return ActivityTemplates.LocalName(template) ?? templateName;
    }

    private static string Title(string code)
    {
        if (string.IsNullOrEmpty(code)) return string.Empty;
        var words = code.ToLowerInvariant().Split('_');
        return string.Join(" ", words.Select((w, i) => i == 0 && w.Length > 0 ? char.ToUpperInvariant(w[0]) + w.Substring(1) : w));
    }
}
