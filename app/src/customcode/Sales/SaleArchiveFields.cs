namespace FlowERP;

using System;
using System.Linq;

public static class SaleArchiveFields
{
    private sealed class Stored
    {
        public DateTime? ArchivedAt;
        public Guid? ArchivedBy;
    }

    public static bool Keep(AppDatabase db, Sale sale)
    {
        if (sale == null)
            return true;
        var id = sale.Id;

        var stored = (id == Guid.Empty ? null : db.SaleSet.Where(s => s.Id == id).Select(s => new Stored
        {
            ArchivedAt = s.ArchivedAt,
            ArchivedBy = s.ArchivedBy == null ? (Guid?)null : s.ArchivedBy.Id,
        }).Take(1).ToList().FirstOrDefault()) ?? new Stored();
        var same = stored.ArchivedAt == sale.ArchivedAt && stored.ArchivedBy == sale.ArchivedBy?.Id;
        if (!same)
            App.Log.Warning($"[Sales] case {id}: a save changes its archive: refused.");
        return same;
    }
}
