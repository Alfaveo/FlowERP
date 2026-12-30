namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

public static class TaskTidy
{
    public enum Verdict { Close, Template, Stay }

    public sealed class Item
    {
        public Activity Task;
        public string Kind;
        public Verdict Verdict;
        public string Why;

        public bool BySummary;
        public IncomingInvoice SupplierInvoice;
        public OutgoingInvoice Invoice;
        public SalesSubscription Subscription;
    }

    public sealed class Plan
    {
        public Tenant Tenant;
        public List<Item> Items = new List<Item>();
        public int Count(Verdict v) => Items.Count(i => i.Verdict == v);
    }

    private static readonly (string Kind, Regex Name)[] Patterns =
    {
        (ActivityEngine.CostClassify, new Regex(@"^Zařadit náklad:\s*(?<n>[^\s(]+)", RegexOptions.CultureInvariant)),
        (ActivityEngine.InvoiceOverdue, new Regex(@"^Upomenout fakturu\s+(?<n>[^\s(]+)", RegexOptions.CultureInvariant)),
        (ActivityEngine.InvoiceOverdue, new Regex(@"^Dořešit částečnou úhradu\s+(?<n>[^\s(]+)", RegexOptions.CultureInvariant)),
        (ActivityEngine.OrderProcessed, new Regex(@"^Zkontrolovat fakturu\s+(?<n>\S+)\s+před odesláním", RegexOptions.CultureInvariant)),
        (ActivityEngine.SubscriptionEnding, new Regex(@"^Ozvat se před prodloužením předplatného", RegexOptions.CultureInvariant)),
    };

    public static (string Kind, string Number) KindOf(string name)
    {
        var text = (name ?? "").Trim();
        foreach (var (kind, pattern) in Patterns)
        {
            var m = pattern.Match(text);
            if (m.Success)
                return (kind, m.Groups["n"].Success ? m.Groups["n"].Value.Trim() : "");
        }
        return (null, "");
    }

    private static List<Activity> Candidates(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return new List<Activity>();
        var id = tenant.Id;
        return db.ActivitySet.Where(a => a.Tenant != null && a.Tenant.Id == id && a.Status == ActivityState.NEW && a.Template == null
                && (a.SummaryKey == null || a.SummaryKey == ""))
            .ToList().OrderBy(a => a.Name).ThenBy(a => a.Id).ToList();
    }

    private static readonly ConditionalWeakTable<AppDatabase, Plan> Plans = new ConditionalWeakTable<AppDatabase, Plan>();

    public static Plan PlanOf(AppDatabase db, Tenant tenant)
    {
        if (Plans.TryGetValue(db, out var kept) && kept.Tenant == tenant)
            return kept;
        var plan = Make(db, tenant);
        Plans.AddOrUpdate(db, plan);
        return plan;
    }

    private static Plan Make(AppDatabase db, Tenant tenant)
    {
        var plan = new Plan { Tenant = tenant };
        var t = App.Translations;
        var covered = new Dictionary<string, HashSet<Guid>>();
        HashSet<Guid> Covered(string kind)
        {
            if (!covered.TryGetValue(kind, out var set))
                covered[kind] = set = ActivitySummaries.Covered(db, tenant, kind);
            return set;
        }
        var today = Clock.Today;

        var given = new HashSet<string>();
        foreach (var task in Candidates(db, tenant))
        {
            var item = new Item { Task = task };
            plan.Items.Add(item);
            var (kind, number) = KindOf(task.Name);
            item.Kind = kind;
            if (kind == null)
            {
                Stay(item, t.TidyWhyManual);
                continue;
            }

            if (!OwnLinks(db, tenant, task))
            {
                Stay(item, t.TidyWhyForeignLink);
                continue;
            }

            bool byName;
            Guid recordId;
            bool waits;
            if (kind == ActivityEngine.CostClassify)
            {
                var linked = task.IncomingInvoice;
                if (linked != null && !SameNumber(linked.Number, number)) { Stay(item, string.Format(t.TidyWhyOtherNumber, number, linked.Number)); continue; }
                var invoice = linked ?? One(NumberOf(number) == null ? null : Scope.Stamped(tenant, db.IncomingInvoiceSet).Where(i => i.Number == number).Take(2).ToList());
                if (invoice == null) { Stay(item, string.Format(t.TidyWhyNoRecord, number)); continue; }
                byName = linked == null;
                item.SupplierInvoice = invoice;
                recordId = invoice.Id;
                waits = invoice.Status != IncomingInvoiceStatus.CANCELLED && invoice.Items.Any(l => !CostClassifier.IsDone(l));
            }
            else if (kind == ActivityEngine.SubscriptionEnding)
            {
                var subs = task.SalesSubscription != null ? new List<SalesSubscription> { task.SalesSubscription }
                    : task.Sale != null ? SubscriptionsOf(db, tenant, task.Sale.Id)
                    : new List<SalesSubscription>();
                if (subs.Count == 0) { Stay(item, t.TidyWhyNoSubscription); continue; }
                byName = false;
                var ending = subs.Where(s => ActivitySummaries.Ending(s, today)).OrderBy(s => s.ValidTo).ToList();
                waits = ending.Count > 0;
                item.Subscription = ending.FirstOrDefault() ?? subs[0];
                var cover = waits ? Covered(kind) : new HashSet<Guid>();
                recordId = ending.Select(s => s.Id).FirstOrDefault(cover.Contains);
                if (recordId == Guid.Empty)
                    recordId = item.Subscription.Id;
            }
            else
            {
                var linked = task.OutgoingInvoice;
                if (linked != null && !SameNumber(linked.Number, number)) { Stay(item, string.Format(t.TidyWhyOtherNumber, number, linked.Number)); continue; }
                var invoice = linked ?? One(NumberOf(number) == null ? null : Scope.Stamped(tenant, db.OutgoingInvoiceSet).Where(i => i.Number == number).Take(2).ToList());
                if (invoice == null) { Stay(item, string.Format(t.TidyWhyNoRecord, number)); continue; }
                byName = linked == null;
                item.Invoice = invoice;
                recordId = invoice.Id;
                waits = kind == ActivityEngine.OrderProcessed
                    ? invoice.Status == OutgoingInvoiceStatus.DRAFT
                    : invoice.Status != OutgoingInvoiceStatus.PAID && invoice.Status != OutgoingInvoiceStatus.CANCELLED && invoice.Status != OutgoingInvoiceStatus.DRAFT
                        && InvoiceAmounts.Of(db, invoice).Remaining > 0m;
            }

            if (!waits)
            {
                Close(item, t.TidyWhyGone);
                continue;
            }
            if (Covered(kind).Contains(recordId))
            {

                if (byName)
                {
                    Stay(item, string.Format(t.TidyWhyNameOnly, number));
                    continue;
                }
                item.BySummary = true;
                Close(item, t.TidyWhySummary);
                continue;
            }
            var template = ActivityTemplates.Live(db, kind);
            if (template == null)
            {
                Stay(item, t.TidyWhyNoTemplate);
                continue;
            }

            if (ActivityEngine.FindAllOpen(db, template, LinksOf(db, item)).Any(a => a.Id != task.Id) || !given.Add(kind + ":" + recordId))
            {
                Stay(item, t.TidyWhyDuplicate);
                continue;
            }
            item.Verdict = Verdict.Template;
            item.Why = "";
        }
        return plan;
    }

    private static List<SalesSubscription> SubscriptionsOf(AppDatabase db, Tenant tenant, Guid saleId) =>
        Scope.Stamped(tenant, db.SalesSubscriptionSet).Where(s => s.Sale != null && s.Sale.Id == saleId).ToList();

    private static bool OwnLinks(AppDatabase db, Tenant tenant, Activity task) =>
        Scope.Belongs(db, task.IncomingInvoice, tenant) && Scope.Belongs(db, task.OutgoingInvoice, tenant)
        && Scope.Belongs(db, task.SalesSubscription, tenant) && Scope.Belongs(db, task.Sale, tenant);

    private static void Stay(Item item, string why) { item.Verdict = Verdict.Stay; item.Why = why; }

    private static void Close(Item item, string why) { item.Verdict = Verdict.Close; item.Why = why; }

    private static bool SameNumber(string a, string b) =>
        string.IsNullOrWhiteSpace(b) || string.Equals((a ?? "").Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string NumberOf(string number) => string.IsNullOrWhiteSpace(number) ? null : number;

    private static T One<T>(List<T> found) where T : class => found != null && found.Count == 1 ? found[0] : null;

    private static ActivityEngine.Links LinksOf(AppDatabase db, Item item) =>
        item.SupplierInvoice != null ? ActivityEngine.Links.Of(db, item.SupplierInvoice)
        : item.Invoice != null ? ActivityEngine.Links.Of(item.Invoice)
        : item.Subscription != null ? ActivityEngine.Links.Of(item.Subscription)
        : new ActivityEngine.Links();

    public static string Preview(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = TenantContext.Current(db, ctx);
        if (tenant == null)
            return App.Translations.MsgTenancyChooseTenant;
        var plan = PlanOf(db, tenant);
        return string.Format(App.Translations.TidyPreview, plan.Count(Verdict.Template), plan.Count(Verdict.Close), plan.Count(Verdict.Stay));
    }

    public static IQueryable<Activity> Staying(IQueryable<Activity> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = TenantContext.Current(db, ctx);
        if (tenant == null)
            return set.Where(a => false);
        var ids = PlanOf(db, tenant).Items.Where(i => i.Verdict == Verdict.Stay).Select(i => i.Task.Id).ToList();
        return set.Where(a => ids.Contains(a.Id));
    }

    public static string WhyStays(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity task)
    {
        var tenant = TenantContext.Current(db, ctx);
        if (tenant == null || task == null)
            return "";
        return PlanOf(db, tenant).Items.FirstOrDefault(i => i.Task.Id == task.Id)?.Why ?? "";
    }

    public static string Run(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        Access.Require(ctx, db, Permission.TenantManage);
        var tenant = TenantContext.RequireCurrent(db, ctx);
        var plan = Make(db, tenant);

        foreach (var item in plan.Items)
        {
            var task = item.Task;
            if (task.Tenant == null || task.Tenant.Id != tenant.Id)
                throw new BusinessException(string.Format(App.Translations.MsgTidyForeignTask, task.Name));
            if (item.Verdict == Verdict.Close && task.Template != null)
                throw new BusinessException(string.Format(App.Translations.MsgTidyHasTemplate, task.Name));
        }

        foreach (var kind in plan.Items.Where(i => i.Verdict == Verdict.Close && i.BySummary).Select(i => i.Kind).Distinct().ToList())
            if (ActivitySummaries.Sync(db, tenant, kind) == null)
                throw new BusinessException(string.Format(App.Translations.MsgTidySummaryMissing, kind));
        foreach (var item in plan.Items)
        {
            var task = item.Task;
            if (item.Verdict == Verdict.Close)
            {

                ActivityEngine.Close(db, task, ActivityOutcome.SUPERSEDED, "Tidy of the tasks without a template: " + ReasonOf(item));
            }
            else if (item.Verdict == Verdict.Template)
            {
                task.Template = ActivityTemplates.Live(db, item.Kind);
                if (item.SupplierInvoice != null && task.IncomingInvoice == null) task.IncomingInvoice = item.SupplierInvoice;
                if (item.Invoice != null && task.OutgoingInvoice == null) task.OutgoingInvoice = item.Invoice;
                if (item.Subscription != null && task.SalesSubscription == null) task.SalesSubscription = item.Subscription;
            }
        }
        var message = string.Format(App.Translations.MsgTidyDone, plan.Count(Verdict.Template), plan.Count(Verdict.Close), plan.Count(Verdict.Stay));
        App.Log.Info($"TaskTidy: {tenant.Code}: {plan.Count(Verdict.Template)} template(s) given, {plan.Count(Verdict.Close)} closed as SUPERSEDED, {plan.Count(Verdict.Stay)} left open.");
        return message;
    }

    private static string ReasonOf(Item item) =>
        item.BySummary ? "the summary of the company counts its record."
        : "its record no longer waits.";
}
