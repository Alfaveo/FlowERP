namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static Yaml;

public sealed class YamlField<T>
{
    public Action<YamlWriter, int, T> Write;
    public Func<AppDatabase, Dictionary<string, object>, T, bool> Read;
    public Action<Dictionary<string, object>, string, List<string>> Check;
}

public sealed class YamlFields<T> : List<YamlField<T>>
{
    public YamlFields<T> With(Action<YamlWriter, int, T> write, Func<AppDatabase, Dictionary<string, object>, T, bool> read = null,
        Action<Dictionary<string, object>, string, List<string>> check = null)
    {
        Add(new YamlField<T> { Write = write, Read = read, Check = check });
        return this;
    }

    public YamlFields<T> Out(string key, Func<T, string> value) => With((w, l, x) => w.Line(l, key, value(x)));

    public YamlFields<T> Str(string key, Func<T, string> get, Action<T, string> set) =>
        With((w, l, x) => w.Line(l, key, get(x)), (db, m, x) => YamlSet.SetText(m, key, () => get(x), v => set(x, v)));

    public YamlFields<T> Keep(string key, Func<T, string> get, Action<T, string> set) =>
        With((w, l, x) => w.Line(l, key, get(x)), (db, m, x) => YamlSet.Apply(() => get(x), v => set(x, v), Yaml.Str(m, key, get(x))));

    public YamlFields<T> Text(string key, Func<T, string> get, Action<T, string> set, bool block = false) =>
        With((w, l, x) => w.Text(l, key, get(x), block), (db, m, x) => YamlSet.SetText(m, key, () => get(x), v => set(x, v)));

    public YamlFields<T> Bool(string key, Func<T, bool> get, Action<T, bool> set, bool fallback) =>
        With((w, l, x) => w.Line(l, key, YamlSet.Bool(get(x))),
            (db, m, x) => m.ContainsKey(key) && YamlSet.Apply(() => get(x), v => set(x, v), BoolOf(m, key, fallback)));

    public YamlFields<T> Long(string key, Func<T, long> get, Action<T, long> set) =>
        With((w, l, x) => w.Line(l, key, get(x).ToString(CultureInfo.InvariantCulture)), (db, m, x) => YamlSet.SetLong(m, key, () => get(x), v => set(x, v)),
            (m, where, errors) => { if (m.ContainsKey(key) && !long.TryParse(Yaml.Str(m, key), out _)) errors.Add($"{where}.{key} must be a whole number"); });

    public YamlFields<T> Dec(string key, Func<T, decimal> get, Action<T, decimal> set, string format, Func<T, decimal> fallback) =>
        With((w, l, x) => w.Line(l, key, get(x).ToString(format, CultureInfo.InvariantCulture)),
            (db, m, x) => m.ContainsKey(key) && YamlSet.Apply(() => get(x), v => set(x, v), YamlSet.DecOf(m, key, fallback(x))));

    public YamlFields<T> Date(string key, Func<T, DateTime?> get, Action<T, DateTime?> set) =>
        With((w, l, x) => w.Line(l, key, YamlSet.Day(get(x))), (db, m, x) => m.ContainsKey(key) && YamlSet.Apply(() => get(x), v => set(x, v), YamlSet.DateOf(m, key)),
            (m, where, errors) => { if (Yaml.Str(m, key).Length > 0 && YamlSet.DateOf(m, key) == null) errors.Add($"{where}.{key} '{Yaml.Str(m, key)}' is not a date (yyyy-MM-dd)"); });

    public YamlFields<T> Code<C>(string key, Func<T, C> get, Action<T, C> set, string empty) where C : class, ICodebookEntry<C> =>
        With((w, l, x) => w.Line(l, key, get(x)?.Code ?? empty), (db, m, x) => YamlSet.SetCode(m, key, C.AllEntries, () => get(x), v => set(x, v)), (m, where, errors) =>
        {
            var v = Yaml.Str(m, key);
            if (v.Length == 0) return;
            var codes = C.AllEntries.Select(e => e.Code).ToList();
            if (!codes.Contains(v.Trim().ToUpperInvariant())) errors.Add($"{where}: {key} '{v}' is unknown ({string.Join(", ", codes)})");
        });

    public void Check(Dictionary<string, object> m, string where, List<string> errors)
    {
        foreach (var f in this.Where(f => f.Check != null)) f.Check(m, where, errors);
    }

    public void Write(YamlWriter w, int level, T x)
    {
        foreach (var f in this) f.Write(w, level, x);
    }

    public void WriteList(YamlWriter w, int level, string key, IList<T> rows, string keyField, Func<T, string> keyOf, Action<T, int> extra = null) =>
        w.List(level, key, rows, (x, ind) =>
        {
            w.Item(ind, keyField, keyOf(x));
            Write(w, ind + 1, x);
            extra?.Invoke(x, ind + 1);
        });

    public bool Read(AppDatabase db, Dictionary<string, object> m, T x)
    {
        var changed = false;
        foreach (var f in this.Where(f => f.Read != null)) changed |= f.Read(db, m, x);
        return changed;
    }
}

public static class YamlSet
{

    public static bool SetText(Dictionary<string, object> m, string key, Func<string> get, Action<string> set)
    {
        if (m == null || !m.ContainsKey(key)) return false;
        var value = (Str(m, key) ?? "").TrimEnd('\n');
        if ((get() ?? "") == value) return false;
        set(value);
        return true;
    }

    public static bool SetLong(Dictionary<string, object> m, string key, Func<long> get, Action<long> set)
    {
        if (m == null || !m.ContainsKey(key) || !long.TryParse(Str(m, key), out var v) || get() == v) return false;
        set(v);
        return true;
    }

    public static bool Apply<V>(Func<V> get, Action<V> set, V value)
    {
        if (EqualityComparer<V>.Default.Equals(get(), value)) return false;
        set(value);
        return true;
    }

    public static bool SetCode<C>(Dictionary<string, object> m, string key, IEnumerable<C> entries, Func<C> get, Action<C> set) where C : ICodebookEntry<C>
    {
        var v = Str(m, key).Trim().ToUpperInvariant();
        if (v.Length == 0) return false;
        var entry = entries.FirstOrDefault(e => e.Code == v);
        if (entry == null || get()?.Code == entry.Code) return false;
        set(entry);
        return true;
    }

    public static decimal DecOf(Dictionary<string, object> m, string key, decimal fallback) =>
        decimal.TryParse(Str(m, key), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    public static DateTime? DateOf(Dictionary<string, object> m, string key) =>
        DateTime.TryParseExact(Str(m, key), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateTime?)null;

    public static string Bool(bool b) => b ? "true" : "false";
    public static string Day(DateTime? d) => d != null && d.Value.Year >= 2000 ? d.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
}
