namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class CaseCatalog
{

    public static List<Guid> CustomerListIds(AppDatabase db, Sale sale)
    {
        if (sale?.Customer == null || sale.Currency == null)
            return new List<Guid>();
        return PricingQuery.ApplicablePriceLists(db, sale.Customer, sale.Currency)
            .Where(pl => sale.Tenant != null && pl.Tenant != null && pl.Tenant.Id == sale.Tenant.Id)
            .Select(pl => pl.Id).ToList();
    }

    public static List<Guid> OtherListIds(AppDatabase db, Sale sale)
    {
        if (sale?.Currency == null)
            return new List<Guid>();
        var customer = CustomerListIds(db, sale);
        var currencyId = sale.Currency.Id;
        var today = Clock.Today.Date;
        return Scope.Stamped(sale.Tenant, db.PriceListSet)
            .Where(pl => !pl.Archived && pl.Currency != null && pl.Currency.Id == currencyId)
            .ToList()
            .Where(pl => (!pl.ValidFrom.HasValue || pl.ValidFrom.Value.Date <= today) && (!pl.ValidTo.HasValue || pl.ValidTo.Value.Date >= today))
            .Where(pl => !customer.Contains(pl.Id))
            .OrderBy(pl => pl.Priority).ThenBy(pl => pl.Name ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(pl => pl.Id).ToList();
    }

    public static IQueryable<PriceListItem> CustomerRows(AppDatabase db, Sale sale) => RowsOf(db, sale, CustomerListIds(db, sale));

    public static IQueryable<PriceListItem> OtherRows(AppDatabase db, Sale sale) => RowsOf(db, sale, OtherListIds(db, sale));

    public static bool HasOther(AppDatabase db, Sale sale) => OtherListIds(db, sale).Count > 0;

    private static IQueryable<PriceListItem> RowsOf(AppDatabase db, Sale sale, List<Guid> ids)
    {
        if (sale == null || ids.Count == 0)
            return db.PriceListItemSet.Where(i => false);
        var today = Clock.Today;
        var rows = db.PriceListItemSet.Where(i => ids.Contains(i.PriceList.Id)
            && (i.Item != null || (i.Service != null && !i.Service.Archived && (i.Service.ValidFrom == null || i.Service.ValidFrom <= today) && (i.Service.ValidTo == null || i.Service.ValidTo >= today))));
        return GoodsSales.Sells(sale.Tenant, sale) ? rows : rows.Where(i => i.Item == null);
    }

    public static string WhyNot(AppDatabase db, Sale sale, PriceListItem row, decimal quantity)
    {
        if (sale == null)
            return App.Translations.MsgCaseNoBusinessCase;
        if (sale.Status == SaleStatus.CANCELED || sale.Status == SaleStatus.DONE)
            return App.Translations.MsgCaseClosedOpenNew;
        if (row?.PriceList == null || (row.Service == null && row.Item == null))
            return App.Translations.CaseCatalogMsgNotOffered;
        if (!CustomerRows(db, sale).Any(i => i.Id == row.Id) && !OtherRows(db, sale).Any(i => i.Id == row.Id))
            return row.Item != null && !GoodsSales.Sells(sale.Tenant, sale) ? App.Translations.CaseCatalogMsgNoGoods : App.Translations.CaseCatalogMsgNotOffered;
        if (quantity <= 0m)
            return App.Translations.MsgCaseLineQuantityPositive;
        if (row.MinQuantity.HasValue && quantity < row.MinQuantity.Value)
            return string.Format(App.Translations.CaseCatalogMsgMinQuantity, row.MinQuantity.Value.ToString("#,0.##"));
        return null;
    }

    public static SalesOrderItem Add(AppDatabase db, Sale sale, PriceListItem row, decimal? quantity)
    {
        var amount = quantity ?? 1m;
        var why = WhyNot(db, sale, row, amount);
        if (why != null)
            throw new BusinessException(why);
        var (price, source) = PriceOf(db, sale, row);
        var line = row.Item != null
            ? CaseLines.AddGoods(db, sale, row.Item, amount, price, row.Price, source)
            : CaseLines.Add(db, sale, row.Service, null, amount, price, fromPriceList: source, fromListPrice: row.Price);
        App.Log.Info($"[Process] {sale.RunningNumber}: line {line.Name} {line.Quantity:0.##} x {line.UnitPrice:0.##} from the price list {source}.");
        return line;
    }

    private static (decimal Price, string Source) PriceOf(AppDatabase db, Sale sale, PriceListItem row) =>
        PricingQuery.OwnPrice(db, sale.Customer, row.Service, row.Item, sale.Currency, null, row.Price)
            ?? (row.Price, !string.IsNullOrWhiteSpace(row.PriceList.Name) ? row.PriceList.Name : row.PriceList.Code ?? "");

    public static void CheckPrices(AppDatabase db, Sale sale, IEnumerable<PriceListItem> rows)
    {
        foreach (var row in rows.Where(r => sale != null && r?.PriceList != null))
            PriceOf(db, sale, row);
    }

    public static void AddMany(AppDatabase db, Sale sale, IEnumerable<PriceListItem> rows)
    {
        var list = (rows ?? Enumerable.Empty<PriceListItem>()).Where(r => r != null).ToList();
        if (list.Count == 0)
            throw new BusinessException(App.Translations.CaseCatalogMsgNoneSelected);
        CheckPrices(db, sale, list);
        foreach (var row in list)
        {
            var qty = row.MinQuantity.HasValue && row.MinQuantity.Value > 1m ? row.MinQuantity.Value : 1m;
            Add(db, sale, row, qty);
        }
    }
}
