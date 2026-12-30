namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class SaleCatalogPicks
{

    public static void Sync(AppDatabase db, Sale sale, bool save = false)
    {
        if (sale == null || sale.Tenant == null) return;
        if (sale.Status == SaleStatus.DONE || sale.Status == SaleStatus.CANCELED) return;
        var saleId = sale.Id;
        var desired = CaseCatalog.CustomerRows(db, sale).ToList();
        var desiredIds = new HashSet<Guid>(desired.Select(r => r.Id));
        var existing = db.SaleCatalogPickSet.Where(p => p.Sale.Id == saleId).ToList();
        var byItem = existing.GroupBy(p => p.PriceListItem.Id).ToDictionary(g => g.Key, g => g.First());

        var changed = false;
        foreach (var row in desired)
        {
            if (byItem.ContainsKey(row.Id)) continue;
            db.SaleCatalogPickSet.Add(new SaleCatalogPick
            {
                Tenant = sale.Tenant,
                TenantCode = sale.Tenant.Code ?? "",
                Sale = sale,
                PriceListItem = row,
                Quantity = 0m,
            });
            changed = true;
        }
        foreach (var stale in existing.Where(p => p.PriceListItem == null || !desiredIds.Contains(p.PriceListItem.Id)).ToList())
        {
            db.SaleCatalogPickSet.Delete(stale);
            changed = true;
        }
        if (save && changed) db.SaveChanges();
    }

    public static IQueryable<SaleCatalogPick> Rows(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        if (sale == null || !Scope.CanView(db, ctx, sale))
            return db.SaleCatalogPickSet.Where(p => false);
        var validIds = CaseCatalog.CustomerRows(db, sale).Select(r => r.Id).ToList();
        if (validIds.Count == 0)
            return db.SaleCatalogPickSet.Where(p => false);
        var saleId = sale.Id;
        return Scope.Of(db, ctx, db.SaleCatalogPickSet)
            .Where(p => p.Sale.Id == saleId && p.PriceListItem != null && validIds.Contains(p.PriceListItem.Id));
    }

    public static bool HasPicks(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) =>
        Rows(db, ctx, sale).Any();

    public static bool CanEdit(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid saleId)
    {
        var sale = db.SaleSet.FirstOrDefault(s => s.Id == saleId);
        return sale != null && sale.Status != SaleStatus.CANCELED && sale.Status != SaleStatus.DONE
            && Scope.CanSave(db, ctx, sale) && Access.CanWrite(ctx, db);
    }

    public static string AddNonZeroLabel(AppDatabase db, Sale sale) => App.Translations.CaseCatalogAddNonZero;

    public static CommandResult AddNonZero(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        if (sale == null || !Scope.CanSave(db, ctx, sale))
            throw new BusinessException(App.Translations.MsgCaseNoBusinessCase);
        if (!Access.CanWrite(ctx, db))
            throw new BusinessException(App.Translations.CashBalanceNoWrite);
        var saleId = sale.Id;
        var validIds = new HashSet<Guid>(CaseCatalog.CustomerRows(db, sale).Select(r => r.Id).ToList());
        var picks = Scope.Of(db, ctx, db.SaleCatalogPickSet)
            .Where(p => p.Sale.Id == saleId && p.Quantity > 0m && p.PriceListItem != null)
            .ToList()
            .Where(p => validIds.Contains(p.PriceListItem.Id))
            .ToList();
        if (picks.Count == 0)
            throw new BusinessException(App.Translations.CaseCatalogAddNonZeroEmpty);
        CaseCatalog.CheckPrices(db, sale, picks.Select(p => p.PriceListItem));
        var added = 0;
        foreach (var pick in picks)
        {
            if (CaseCatalog.WhyNot(db, sale, pick.PriceListItem, pick.Quantity) != null) continue;
            CaseCatalog.Add(db, sale, pick.PriceListItem, pick.Quantity);
            pick.Quantity = 0m;
            added++;
        }
        if (added == 0)
            throw new BusinessException(App.Translations.CaseCatalogAddNonZeroEmpty);
        db.SaveChanges();
        return new CommandResult(true, string.Format(App.Translations.CaseCatalogAddedNonZero, added));
    }
}
