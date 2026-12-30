namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

public static class FinanceCache
{
    public const int Minutes = 10, Size = 32, SettleSeconds = 15;

    private static readonly object Gate = new object();
    private static readonly Dictionary<Guid, long> Generations = new Dictionary<Guid, long>();

    private static readonly Dictionary<Guid, DateTime> Unsettled = new Dictionary<Guid, DateTime>();
    private static readonly List<Action<string>> Kinds = new List<Action<string>>();

    private static readonly ConditionalWeakTable<AppDatabase, HashSet<Guid>> Pending = new ConditionalWeakTable<AppDatabase, HashSet<Guid>>();

    private static Guid IdOf(Tenant tenant) => tenant?.Id ?? Guid.Empty;

    public static void Invalidate(Tenant tenant) => Invalidate(IdOf(tenant));

    private static void Invalidate(Guid t)
    {
        List<Action<string>> kinds;
        lock (Gate)
        {
            Generations[t] = (Generations.TryGetValue(t, out var g) ? g : 0) + 1;
            kinds = Kinds.ToList();
        }
        foreach (var forget in kinds) forget(t + "|");
    }

    public static void Changed(AppDatabase db, Tenant tenant)
    {
        var t = IdOf(tenant);
        if (db != null) Pending.GetOrCreateValue(db).Add(t);
        lock (Gate) Unsettled[t] = DateTime.UtcNow;
        Invalidate(t);
    }

    public static void Committed(AppDatabase db)
    {
        if (db == null || !Pending.TryGetValue(db, out var tenants)) return;
        List<Guid> list;
        lock (Gate)
        {
            list = tenants.ToList();
            tenants.Clear();
        }
        foreach (var t in list) Invalidate(t);
    }

    public static void Save(AppDatabase db)
    {
        db.SaveChanges();
        Committed(db);
    }

    public static bool IsUnsettled(Tenant tenant)
    {
        var t = IdOf(tenant);
        lock (Gate)
        {
            if (!Unsettled.TryGetValue(t, out var last)) return false;
            if (DateTime.UtcNow - last < TimeSpan.FromSeconds(SettleSeconds)) return true;
            Unsettled.Remove(t);
            return false;
        }
    }

    public static long GenerationOf(Tenant tenant)
    {
        var t = IdOf(tenant);
        lock (Gate) return Generations.TryGetValue(t, out var g) ? g : 0;
    }

    internal static void Register(Action<string> forget)
    {
        lock (Gate) Kinds.Add(forget);
    }
}

public sealed class FinanceCache<T> where T : class
{
    private readonly object gate = new object();
    private readonly Dictionary<string, (DateTime At, long Generation, T Model)> models = new Dictionary<string, (DateTime, long, T)>();

    private readonly ConditionalWeakTable<AppDatabase, Dictionary<string, T>> requests = new ConditionalWeakTable<AppDatabase, Dictionary<string, T>>();

    public FinanceCache() => FinanceCache.Register(Forget);

    public T Get(Tenant tenant, string key, Func<T> build, AppDatabase db = null)
    {
        key = (tenant?.Id ?? Guid.Empty) + "|" + key;
        var generation = FinanceCache.GenerationOf(tenant);
        lock (gate)
        {
            if (models.TryGetValue(key, out var c) && c.Generation == generation && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(FinanceCache.Minutes))
                return c.Model;
        }
        if (FinanceCache.IsUnsettled(tenant))
        {
            var mine = db == null ? null : requests.GetOrCreateValue(db);
            if (mine != null && mine.TryGetValue(key, out var built)) return built;
            var fresh = build();
            if (mine != null) mine[key] = fresh;
            return fresh;
        }
        var model = build();
        lock (gate)
        {

            if (generation == FinanceCache.GenerationOf(tenant))
            {
                if (models.Count >= FinanceCache.Size) models.Clear();
                models[key] = (DateTime.UtcNow, generation, model);
            }
        }
        return model;
    }

    private void Forget(string prefix)
    {
        lock (gate)
            foreach (var key in models.Keys.Where(k => k.StartsWith(prefix)).ToList())
                models.Remove(key);
    }
}
