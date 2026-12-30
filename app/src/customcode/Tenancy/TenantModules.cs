namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class TenantModules
{
    public const string Goods = "goods", Services = "services", Warehouse = "warehouse", Purchase = "purchase", Production = "production", Finance = "finance";
    public static readonly string[] All = { Goods, Services, Warehouse, Purchase, Production, Finance };

    public static readonly string[] Guarded = { Warehouse, Production };

    public static readonly string[] DefaultOn = All.Where(m => !Guarded.Contains(m)).ToArray();

    public static bool IsGuarded(string module) => Guarded.Contains((module ?? "").Trim().ToLowerInvariant());

    public static HashSet<string> Parse(string stored)
    {
        var s = (stored ?? "").Trim();
        if (s.Length == 0) return new HashSet<string>(DefaultOn, StringComparer.OrdinalIgnoreCase);
        if (s == "-") return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return new HashSet<string>(s.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().ToLowerInvariant()).Where(x => All.Contains(x)), StringComparer.OrdinalIgnoreCase);
    }

    public static string Format(IEnumerable<string> enabled)
    {
        var set = new HashSet<string>((enabled ?? Array.Empty<string>()).Select(x => x.Trim().ToLowerInvariant()).Where(x => All.Contains(x)));
        if (set.Count == 0) return "-";
        return string.Join(",", All.Where(set.Contains));
    }

    public static bool Has(Tenant tenant, string module) => tenant == null ? !IsGuarded(module) : Parse(tenant.Modules).Contains(module);

    public static bool OnFor(AppDatabase db, Tenant tenant, string module) => Has(tenant, module);

    public static bool Enabled(AppDatabase db, IBusinessContext<UserProfile> ctx, string module)
    {
        try
        {
            var tenant = TenantContext.Current(db, ctx);
            return tenant != null && Parse(tenant.Modules).Contains(module);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static Tenant HeldElsewhere(AppDatabase db, Tenant tenant, string module) => null;

    public static string Set(AppDatabase db, Tenant tenant, IDictionary<string, bool> switches, bool developer, ICollection<string> refused = null)
    {
        var current = Parse(tenant.Modules);
        foreach (var kv in switches)
        {
            var key = kv.Key.Trim().ToLowerInvariant();
            if (!All.Contains(key)) throw new BusinessException(string.Format(App.Translations.MsgTenancyUnknownModule, kv.Key, string.Join(", ", All)));
            if (!kv.Value) { current.Remove(key); continue; }
            current.Add(key);
        }

        var before = Parse(tenant.Modules);
        if (current.Contains(Production) && !current.Contains(Warehouse) && (!before.Contains(Production) || before.Contains(Warehouse)))
        {
            var turningOn = !before.Contains(Production);
            var message = turningOn ? App.Translations.MsgTenancyProductionNeedsWarehouse : App.Translations.MsgTenancyWarehouseUnderProduction;
            App.Log.Warning($"[Modules] {tenant.Code}: {(turningOn ? "production not turned on without the warehouse" : "warehouse not turned off under production")}.");
            if (refused == null) throw new BusinessException(message);
            refused.Add(message);
            if (turningOn) current.Remove(Production); else current.Add(Warehouse);
        }
        tenant.Modules = Format(current);
        if (current.Contains(Warehouse))
            TenantSeed.EnsureDefaultWarehouse(db, tenant);
        App.Log.Info($"[Modules] {tenant.Code}: {Describe(tenant)}");
        return tenant.Modules;
    }

    public static string Describe(Tenant tenant)
    {
        var on = Parse(tenant?.Modules);
        return string.Join(", ", All.Select(m => m + (on.Contains(m) ? " on" : " off")));
    }

    public static bool MenuShows(AppDatabase db, IBusinessContext<UserProfile> ctx, params string[] modules)
    {
        if (modules == null || modules.Length == 0) return true;
        if (modules.Where(IsGuarded).Any(m => Enabled(db, ctx, m))) return true;
        var other = modules.Where(m => !IsGuarded(m)).ToArray();
        if (other.Length == 0) return false;
        try
        {
            var tenant = TenantContext.Current(db, ctx);
            if (tenant == null) return false;
            var on = Parse(tenant.Modules);
            return other.Any(on.Contains);
        }
        catch (Exception)
        {
            return true;
        }
    }

    public static bool MenuShowsSwitcher(AppDatabase db)
    {
        try { return db.TenantSet.Count() > 1; } catch (Exception) { return true; }
    }

    public static bool IsOn(AppDatabase db, IBusinessContext<UserProfile> ctx, string module) =>
        IsGuarded(module) ? Enabled(db, ctx, module) : Has(TenantContext.Current(db, ctx), module);

    public static string Label(string module) => module switch
    {
        Goods => App.Translations.ModuleNameGoods,
        Services => App.Translations.ModuleNameServices,
        Warehouse => App.Translations.ModuleNameWarehouse,
        Purchase => App.Translations.ModuleNamePurchase,
        Production => App.Translations.ModuleNameProduction,
        Finance => App.Translations.ModuleNameFinance,
        _ => module ?? "",
    };

    public static string OnText(Tenant tenant) =>
        tenant == null ? "" : string.Join(", ", All.Where(Parse(tenant.Modules).Contains).Select(Label));

    public static string OffText(Tenant tenant) =>
        tenant == null ? "" : string.Join(", ", All.Where(m => !Parse(tenant.Modules).Contains(m)).Select(Label));
}
