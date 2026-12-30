namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class PriceListTenants
{
    public sealed class Outcome
    {

        public int Changes;
        public string Report = "";
    }

    public static Outcome Run(AppDatabase db, bool apply)
    {
        var lines = new List<string>();
        var counts = new Dictionary<string, int> { ["origins"] = 0 };

        ReplaceForeignItemOrigins(db, apply, lines, counts);
        ReplaceForeignServiceOrigins(db, apply, lines, counts);
        if (apply)
            db.SaveChanges();

        var changes = counts["origins"];
        var head = $"{(apply ? "Done" : "Dry run, nothing changed")}: {changes} base(s) of another tenant {(apply ? "replaced" : "to replace")}.";
        if (!apply)
            head += changes == 0 ? " Nothing to apply." : $" Confirm the apply with the number {changes}.";
        App.Log.Info($"[Tenancy] PriceListTenants.Run: {head}");
        return new Outcome
        {
            Changes = changes,
            Report = lines.Count == 0 ? head : head + Environment.NewLine + string.Join(Environment.NewLine, lines),
        };
    }

    public static string Assign(AppDatabase db, bool apply) => Run(db, apply).Report;

    public static CommandResult Apply(AppDatabase db, long? confirmed)
    {
        var plan = Run(db, false);
        if (plan.Changes == 0)
            return new CommandResult(true, "Nothing to change." + Environment.NewLine + plan.Report);
        if (confirmed != plan.Changes)
            return new CommandResult(false, $"Not applied: type the number of changes the dry run reports ({plan.Changes}), not {confirmed?.ToString() ?? "nothing"}. "
                + $"");
        return new CommandResult(true, Run(db, true).Report);
    }

    private static void ReplaceForeignItemOrigins(AppDatabase db, bool apply, List<string> lines, Dictionary<string, int> counts)
    {
        var all = db.TenantSet.ToList().SelectMany(t => Scope.Stamped(t, db.CustomerItemPriceListSet).ToList()).ToList();
        foreach (var list in all.Where(l => l.OriginPriceList != null))
        {
            var tenant = list.Tenant;
            var origin = list.OriginPriceList;
            var originTenant = origin.Tenant;
            if (tenant == null || originTenant == null || TenantContext.Same(originTenant, tenant))
                continue;
            var standard = all.FirstOrDefault(l => l.IsDefault && l.Id != list.Id && TenantContext.Same(l.Tenant, tenant));
            lines.Add($"item list '{list.Name}' ({tenant.Code}, {list.Type?.Code}, {CustomersOf(db, list)} customer(s)): base '{origin.Name}' of {originTenant.Code} -> "
                + $"{(standard != null ? $"'{standard.Name}'" : "none")}{(list.Type == PriceListType.ITEM_PERCENTAGE ? " (its prices follow the new base)" : "")}");
            counts["origins"]++;
            if (apply)
                list.OriginPriceList = standard;
        }
    }

    private static void ReplaceForeignServiceOrigins(AppDatabase db, bool apply, List<string> lines, Dictionary<string, int> counts)
    {
        var all = db.TenantSet.ToList().SelectMany(t => Scope.Stamped(t, db.CustomerServicePriceListSet).ToList()).ToList();
        foreach (var list in all.Where(l => l.OriginPriceList != null))
        {
            var tenant = list.Tenant;
            var origin = list.OriginPriceList;
            var originTenant = origin.Tenant;
            if (tenant == null || originTenant == null || TenantContext.Same(originTenant, tenant))
                continue;
            var currency = list.Currency?.Id ?? Guid.Empty;
            var standard = all.FirstOrDefault(l => l.IsDefault && l.Id != list.Id && TenantContext.Same(l.Tenant, tenant) && (l.Currency?.Id ?? Guid.Empty) == currency);
            lines.Add($"service list '{list.Name}' ({tenant.Code}, {list.Type?.Code}, {CustomersOf(db, list)} customer(s)): base '{origin.Name}' of {originTenant.Code} -> "
                + $"{(standard != null ? $"'{standard.Name}'" : "none")}{(list.Type == PriceListType.ITEM_PERCENTAGE ? " (its prices follow the new base)" : "")}");
            counts["origins"]++;
            if (apply)
                list.OriginPriceList = standard;
        }
    }

    private static int CustomersOf(AppDatabase db, CustomerItemPriceList list) => db.CustomerSet.Count(c => c.ItemPriceList == list);
    private static int CustomersOf(AppDatabase db, CustomerServicePriceList list) => db.CustomerSet.Count(c => c.ServicePriceList == list);
}
