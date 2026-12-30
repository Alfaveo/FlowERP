namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

public static class Compositions
{

    public static List<T> Added<T>(AppDatabase db, object parent, IEnumerable<T> rows, string link) where T : class
    {
        var posted = (rows ?? Enumerable.Empty<T>()).Where(r => r != null).ToList();
        if (posted.Count == 0)
            return posted;
        var linkProperty = typeof(T).GetProperty(link)
            ?? throw new InvalidOperationException($"[Compositions] {typeof(T).Name} has no reference {link}.");
        var parentId = IdOf(parent) ?? Guid.Empty;
        var stored = parentId == Guid.Empty ? new HashSet<Guid>() : new HashSet<Guid>(StoredIds<T>(db, link, parentId));
        var added = posted.Where(r => !stored.Contains(IdOf(r) ?? Guid.Empty)).ToList();
        foreach (var r in added)
            if (linkProperty.CanWrite && linkProperty.GetValue(r) == null)
                linkProperty.SetValue(r, parent);
        return added;
    }

    public static bool AddsOnly<T>(AppDatabase db, object parent, IEnumerable<T> rows, string link, Func<T, bool> create) where T : class
    {
        var added = Added(db, parent, rows, link);
        var linkProperty = typeof(T).GetProperty(link);
        var elsewhere = added.Count(r => !NamesParent(linkProperty.GetValue(r), parent));
        if (elsewhere > 0)
            App.Log.Warning($"[Compositions] a save of {parent?.GetType().Name} {IdOf(parent)} adds {elsewhere} row(s) of {typeof(T).Name} whose {link} names another record: refused.");
        var refused = elsewhere > 0 ? 0 : added.Count(r => !create(r));
        if (refused > 0)
            App.Log.Warning($"[Compositions] a save of {parent?.GetType().Name} {IdOf(parent)} adds {refused} row(s) of {typeof(T).Name} its rule refuses: refused.");
        return elsewhere == 0 && refused == 0;
    }

    public static T Stamped<T>(AppDatabase db, IBusinessContext<UserProfile> ctx, T row) where T : class, ITenantOwned
    {
        if (row != null && row.Tenant == null && string.IsNullOrEmpty(row.TenantCode))
            row.TenantCode = TenantContext.Stamp(row, db, ctx);
        return row;
    }

    private static bool NamesParent(object reference, object parent)
    {
        if (ReferenceEquals(reference, parent))
            return true;
        var id = IdOf(reference);
        return id != null && id != Guid.Empty && id == IdOf(parent);
    }

    public static bool AddsNone<T>(AppDatabase db, object parent, IEnumerable<T> rows, string link) where T : class =>
        AddsOnly(db, parent, rows, link, r => false);

    private static Guid? IdOf(object record) => record?.GetType().GetProperty("Id")?.GetValue(record) as Guid?;

    private static List<Guid> StoredIds<T>(AppDatabase db, string link, Guid parentId) where T : class
    {
        var set = db.GetType().GetProperty(typeof(T).Name + "Set")?.GetValue(db) as IQueryable<T>
            ?? throw new InvalidOperationException($"[Compositions] the database has no set of {typeof(T).Name}.");
        var e = Expression.Parameter(typeof(T), "e");
        var nav = Expression.Property(e, link);
        var where = Expression.Lambda<Func<T, bool>>(Expression.AndAlso(Expression.NotEqual(nav, Expression.Constant(null, nav.Type)),
            Expression.Equal(Expression.Property(nav, "Id"), Expression.Constant(parentId))), e);
        return set.Where(where).Select(Expression.Lambda<Func<T, Guid>>(Expression.Property(e, "Id"), e)).ToList();
    }
}
