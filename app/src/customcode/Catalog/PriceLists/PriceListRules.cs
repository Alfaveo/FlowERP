namespace FlowERP;

using System;
using System.Linq;

public static class PriceListRules
{

    public static bool DatesInOrder(DateTime? validFrom, DateTime? validTo) =>
        !validFrom.HasValue || !validTo.HasValue || validTo.Value.Date >= validFrom.Value.Date;

    public static bool DatesInOrder(PriceList list) =>
        list == null || DatesInOrder(list.ValidFrom, list.ValidTo);

    public static bool CodeFree(AppDatabase db, IBusinessContext<UserProfile> ctx, PriceList list)
    {
        if (list == null)
            return false;
        if (!Scope.CanView(db, ctx, list))
            return true;
        var code = (list.Code ?? "").Trim().ToUpper();
        if (code == "")
            return true;
        var isNew = list.Id == Guid.Empty || !db.PriceListSet.Any(x => x.Id == list.Id);
        var tenant = isNew ? (list.Tenant ?? TenantContext.Current(db, ctx)) : list.Tenant;
        return CodeFreeInTenant(db, tenant, code, list.Id);
    }

    public static bool CodeFreeInTenant(AppDatabase db, Tenant tenant, string code, Guid ignoreId)
    {
        var norm = (code ?? "").Trim().ToUpper();
        if (norm == "")
            return false;
        if (tenant == null)
            return !db.PriceListSet.Any(x => x.Id != ignoreId && x.Tenant == null && x.Code != null && x.Code.Trim().ToUpper() == norm);
        var tenantId = tenant.Id;
        return !db.PriceListSet.Any(x => x.Id != ignoreId && x.Tenant != null && x.Tenant.Id == tenantId && x.Code != null && x.Code.Trim().ToUpper() == norm);
    }

    public static bool ValidHeader(AppDatabase db, IBusinessContext<UserProfile> ctx, PriceList list) =>
        list != null
        && !string.IsNullOrWhiteSpace(list.Code)
        && !string.IsNullOrWhiteSpace(list.Name)
        && list.Currency != null
        && list.Priority >= 1
        && DatesInOrder(list)
        && (list.DerivedFrom == null || list.DerivedFrom.Id != list.Id)
        && CodeFree(db, ctx, list);

    public static bool ValidLine(PriceListItem line) =>
        line != null
        && ((line.Service != null) != (line.Item != null))
        && line.Price >= 0m
        && (!line.MinQuantity.HasValue || line.MinQuantity.Value >= 0m);

    public static bool MayAddLine(AppDatabase db, IBusinessContext<UserProfile> ctx, PriceList list, PriceListItem line) =>
        list != null && line != null
        && Scope.CanChange(db, ctx, line) && Scope.MayWrite(db, ctx, line)
        && Scope.KeepsReferences(db, line, list.Tenant)
        && ValidLine(line);

    public static bool CanSaveLink(AppDatabase db, IBusinessContext<UserProfile> ctx, CustomerPriceListLink link)
    {
        if (link == null || link.Customer == null || link.PriceList == null)
            return false;
        if (!Scope.Belongs(db, ctx, link.Customer) || !Scope.MayWrite(db, ctx, link.Customer))
            return false;
        if (!Scope.CanView(db, ctx, link.PriceList))
            return false;
        var customerId = link.Customer.Id;
        var listId = link.PriceList.Id;
        var id = link.Id;
        return !db.CustomerPriceListLinkSet.Any(x => x.Id != id && x.Customer.Id == customerId && x.PriceList.Id == listId);
    }

    public static bool ValidIndividualPrice(AppDatabase db, IBusinessContext<UserProfile> ctx, CustomerIndividualPrice price) =>
        price != null
        && price.Customer != null
        && Scope.Belongs(db, ctx, price.Customer)
        && price.Currency != null
        && ((price.Service != null) != (price.Item != null))
        && (price.Price.HasValue != price.DiscountPercent.HasValue)
        && (!price.Price.HasValue || price.Price.Value >= 0m)
        && (!price.DiscountPercent.HasValue || (price.DiscountPercent.Value >= 0m && price.DiscountPercent.Value <= 100m))
        && DatesInOrder(price.ValidFrom, price.ValidTo);

    public static bool MayAddIndividualPrice(AppDatabase db, IBusinessContext<UserProfile> ctx, Customer customer, CustomerIndividualPrice price) =>
        customer != null && price != null
        && Scope.CanSave(db, ctx, Compositions.Stamped(db, ctx, price))
        && ValidIndividualPrice(db, ctx, price)
        && Origins.KeepsNew(price, ctx);
}
