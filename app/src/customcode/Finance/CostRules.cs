namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

public static class CostRules
{

    public const int Threshold = 3;

    private const int TextLength = 200;

    public static string Norm(string name)
    {
        var text = SubscriptionReview.Norm(name);
        return text.Length > TextLength ? text.Substring(0, TextLength) : text;
    }

    public record Count(CostCategory Category, int Confirmed);

    private static readonly Count Nothing = new Count(null, 0);

    public static Count Recount(AppDatabase db, Supplier supplier, string text, Tenant tenant)
    {
        if (db == null || supplier == null || string.IsNullOrEmpty(text))
            return Nothing;
        var own = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.Supplier == supplier).Select(i => i.Id);

        var all = db.IncomingInvoiceItemSet.Where(l => own.Contains(l.Invoice.Id)).ToList()
            .Where(l => Norm(l.Name) == text).ToList();
        var since = UndoneSince(db, all);
        var lines = all.Where(l => l.Invoice.Status != IncomingInvoiceStatus.CANCELLED && l.Classification == CostClassification.PERSON && l.CostCategory != null
            && (since == null || l.Invoice.DateCreated > since.Value)).ToList();
        var invoices = lines.GroupBy(l => l.Invoice.Id)
            .Select(g => new { g.First().Invoice, Categories = g.Select(l => l.CostCategory.Id).Distinct().ToList(), g.First().CostCategory })
            .OrderByDescending(x => x.Invoice.IssueDate ?? x.Invoice.DateCreated).ThenByDescending(x => x.Invoice.DateCreated).ThenBy(x => x.Invoice.Id)
            .ToList();
        if (invoices.Count == 0 || invoices[0].Categories.Count != 1)
            return Nothing;
        var category = invoices[0].CostCategory;
        return new Count(category, invoices.TakeWhile(x => x.Categories.Count == 1 && x.Categories[0] == category.Id).Count());
    }

    private sealed class Cache
    {
        public readonly Dictionary<(Guid Supplier, string Text), CostRule> Rules = new Dictionary<(Guid Supplier, string Text), CostRule>();
        public readonly Dictionary<Guid, Dictionary<Guid, DateTime>> Undone = new Dictionary<Guid, Dictionary<Guid, DateTime>>();
        public readonly Dictionary<Guid, Dictionary<Guid, DateTime>> RuleUndone = new Dictionary<Guid, Dictionary<Guid, DateTime>>();
    }

    private static Dictionary<Guid, DateTime> UndoneOf(AppDatabase db, Tenant tenant) => Cached(db, tenant, c => c.Undone, Journal.UndoneLines);

    private static Dictionary<Guid, DateTime> RuleUndoneOf(AppDatabase db, Tenant tenant) => Cached(db, tenant, c => c.RuleUndone, Journal.RuleUndoneLines);

    private static Dictionary<Guid, DateTime> Cached(AppDatabase db, Tenant tenant, Func<Cache, Dictionary<Guid, Dictionary<Guid, DateTime>>> of,
        Func<AppDatabase, Tenant, Dictionary<Guid, DateTime>> load)
    {
        if (db == null || tenant == null)
            return new Dictionary<Guid, DateTime>();
        var map = of(Caches.GetValue(db, _ => new Cache()));
        if (!map.TryGetValue(tenant.Id, out var undone))
        {
            undone = load(db, tenant);
            map[tenant.Id] = undone;
        }
        return undone;
    }

    private static DateTime? UndoneSince(AppDatabase db, List<IncomingInvoiceItem> lines)
    {
        DateTime? since = null;
        foreach (var group in lines.Where(l => l.Invoice?.Tenant != null).GroupBy(l => l.Invoice.Tenant.Id))
        {

            var undone = RuleUndoneOf(db, group.First().Invoice.Tenant);
            foreach (var line in group)
                if (undone.TryGetValue(line.Id, out var at) && (since == null || at > since.Value))
                    since = at;
        }
        return since;
    }

    public static bool IsUndone(AppDatabase db, IncomingInvoiceItem line) =>
        line?.Invoice?.Tenant != null && UndoneOf(db, line.Invoice.Tenant).ContainsKey(line.Id);

    private static readonly ConditionalWeakTable<AppDatabase, Cache> Caches = new ConditionalWeakTable<AppDatabase, Cache>();

    public static CostRule Find(AppDatabase db, Supplier supplier, string text)
    {
        if (db == null || supplier == null || string.IsNullOrEmpty(text))
            return null;
        var cache = Caches.GetValue(db, _ => new Cache());
        if (cache.Rules.TryGetValue((supplier.Id, text), out var known))
            return known;
        var rule = db.CostRuleSet.Where(r => r.Supplier == supplier && r.Text == text).ToList()
            .OrderByDescending(r => r.Active).ThenByDescending(r => r.DateModified).FirstOrDefault();
        cache.Rules[(supplier.Id, text)] = rule;
        return rule;
    }

    public static CostRule Record(AppDatabase db, IncomingInvoiceItem line)
    {
        if (db == null || line == null)
            return null;
        CostPurposes.ApplyDefault(db, line);
        var supplier = line.Invoice?.Supplier;
        var text = Norm(line.Name);
        if (supplier == null || text.Length == 0)
            return null;
        var count = Recount(db, supplier, text, line.Invoice.Tenant);

        var rule = OwnRule(db, Find(db, supplier, text), line);
        if (count.Category == null || count.Confirmed == 0)
        {
            if (rule != null && rule.Active)
            {
                rule.Active = false;
                rule.ConfirmedCount = 0;
            }
            return rule;
        }
        var tenant = line.Invoice.Tenant;
        if (tenant == null || supplier.Company?.Tenant?.Id != tenant.Id || count.Category.Tenant?.Id != tenant.Id)
        {

            App.Log.Info($"[Costs] no rule of \"{text}\": the invoice {line.Invoice.Number}, its supplier and the category {count.Category.Name} are not of one tenant.");
            return rule;
        }
        if (rule == null)
        {

            rule = db.CostRuleSet.Add(new CostRule { Tenant = tenant, TenantCode = tenant.Code ?? "", Supplier = supplier, Text = text, Category = count.Category, ConfirmedCount = count.Confirmed, Active = true });
            Caches.GetValue(db, _ => new Cache()).Rules[(supplier.Id, text)] = rule;
        }
        rule.Category = count.Category;
        rule.ConfirmedCount = count.Confirmed;
        rule.Active = true;
        return rule;
    }

    public record Decision(CostCategory Category, int Confirmed, CostRule Rule);

    public static Decision Classifying(AppDatabase db, IncomingInvoiceItem line)
    {
        var supplier = line?.Invoice?.Supplier;
        var text = Norm(line?.Name);
        if (supplier == null || text.Length == 0 || IsUndone(db, line))
            return null;

        var rule = OwnRule(db, Find(db, supplier, text), line);
        if (rule != null && (!rule.Active || rule.Category == null))
            return null;
        var count = Recount(db, supplier, text, line.Invoice.Tenant);
        if (count.Category == null || count.Category.Archived || count.Confirmed < Threshold)
            return null;
        if (rule != null && rule.Category.Id != count.Category.Id)
            return null;
        return new Decision(count.Category, count.Confirmed, rule);
    }

    public static CostRule OwnRule(AppDatabase db, CostRule rule, IncomingInvoiceItem line) =>
        rule != null && rule.Tenant != null && rule.Tenant.Id == line?.Invoice?.Tenant?.Id ? rule : null;

    public static CostRule Invalidate(AppDatabase db, IncomingInvoiceItem line)
    {
        var tenant = line?.Invoice?.Tenant;
        if (db == null || tenant == null)
            return null;
        MarkUndone(db, line);
        RuleUndoneOf(db, tenant)[line.Id] = DateTime.Now;
        var rule = Find(db, line.Invoice.Supplier, Norm(line.Name));
        if (rule != null && rule.Tenant?.Id == tenant.Id)
        {
            rule.Active = false;
            rule.ConfirmedCount = 0;
        }
        return rule;
    }

    public static void MarkUndone(AppDatabase db, IncomingInvoiceItem line)
    {
        var tenant = line?.Invoice?.Tenant;
        if (db != null && tenant != null)
            UndoneOf(db, tenant)[line.Id] = DateTime.Now;
    }

    public static bool MayChangeClassification(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoiceItem line)
    {
        if (line == null)
            return true;
        var noteChanged = line.Id != Guid.Empty
            && (line.ClassificationNote ?? "") != (db.IncomingInvoiceItemSet.Where(l => l.Id == line.Id).Select(l => l.ClassificationNote).FirstOrDefault() ?? "");
        if (!noteChanged && !Scope.Changes(db, line, nameof(IncomingInvoiceItem.CostCategory)))
            return true;
        return MayClassify(db, ctx, line);
    }

    public static bool MayCreateClassified(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoiceItem line) =>
        line == null || (line.CostCategory == null && string.IsNullOrEmpty(line.ClassificationNote)) || MayClassify(db, ctx, line);

    private static bool MayClassify(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoiceItem line) =>
        line.Invoice != null && Access.CanIn(ctx, db, Permission.CostsView, line.Invoice.Tenant);
}
