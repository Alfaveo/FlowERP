namespace FlowERP;

public static class PriceListLines
{
    public static bool CanEditUnifiedPrices(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid listId)
    {
        var list = db.PriceListSet.FirstOrDefault(l => l.Id == listId);
        return list != null && Scope.CanChange(db, ctx, list) && Scope.MayWrite(db, ctx, list);
    }

    public static bool CanEditUnifiedRow(AppDatabase db, IBusinessContext<UserProfile> ctx, PriceListItem row) =>
        row?.PriceList != null && Scope.CanChange(db, ctx, row.PriceList) && Scope.MayWrite(db, ctx, row.PriceList);

    public static string KindText(Service service, Item item)
    {
        if (service != null)
        {
            var typeName = service.Type?.Name ?? App.Translations.UnifiedPriceListKindService;
            if (service.Type == ServiceType.SUBSCRIPTION
                && service.BillingFrequency != null
                && service.BillingFrequency != BillingFrequency.UNKNOWN
                && !string.IsNullOrWhiteSpace(service.BillingFrequency.Name))
                return $"{typeName} · {service.BillingFrequency.Name}";
            return typeName;
        }
        return item != null ? App.Translations.UnifiedPriceListKindGoods : "";
    }

    public static string KindText(PriceListItem line) => line == null ? "" : KindText(line.Service, line.Item);

    public static string UnitText(PriceListItem line) =>
        line?.Service?.UnitOfMeasure?.Symbol ?? line?.Item?.UnitOfMeasure?.Symbol ?? "";

    public static string CatalogSummary(PriceListItem line)
    {
        if (line == null) return "";
        var parts = new System.Collections.Generic.List<string>();
        var kind = KindText(line);
        if (!string.IsNullOrWhiteSpace(kind)) parts.Add(kind);
        var unit = UnitText(line);
        if (!string.IsNullOrWhiteSpace(unit)) parts.Add(unit);
        var tax = line.Service?.TaxType?.Name ?? line.Item?.TaxType?.Name;
        if (!string.IsNullOrWhiteSpace(tax)) parts.Add(tax);
        return string.Join(" · ", parts);
    }

    public static string ServicePriceListsMarkdown(AppDatabase db, IBusinessContext<UserProfile> ctx, Service service) =>
        string.Join(", ", ActiveServicePriceListEntries(db, ctx, service)
            .Select(x => $"[{EscapeMarkdown(x.Name)}]({Fin.Relative(App.Urls.Pages.Price_List_Item_detail.Generate(x.ItemId))})"));

    private static List<(Guid ItemId, string Name)> ActiveServicePriceListEntries(AppDatabase db, IBusinessContext<UserProfile> ctx, Service service)
    {
        if (service == null)
            return new List<(Guid, string)>();
        var today = Clock.Today.Date;
        var currentTenantId = TenantContext.CurrentId(db, ctx);
        var serviceId = service.Id;
        return db.PriceListItemSet
            .Where(i => i.Service != null && i.Service.Id == serviceId
                && i.PriceList != null && !i.PriceList.Archived
                && i.PriceList.Tenant.Id == currentTenantId)
            .ToList()
            .Where(i => (!i.PriceList.ValidFrom.HasValue || i.PriceList.ValidFrom.Value.Date <= today)
                && (!i.PriceList.ValidTo.HasValue || i.PriceList.ValidTo.Value.Date >= today)
                && !string.IsNullOrWhiteSpace(i.PriceList.Name))
            .OrderBy(i => i.PriceList.Priority)
            .ThenBy(i => i.PriceList.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.MinQuantity ?? 0m)
            .GroupBy(i => i.PriceList.Id)
            .Select(g => (ItemId: g.First().Id, Name: g.First().PriceList.Name.Trim()))
            .ToList();
    }

    private static string EscapeMarkdown(string text) =>
        (text ?? "").Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");

    public static IQueryable<PriceList> PriceListsToAssign(AppDatabase db, IBusinessContext<UserProfile> ctx, Customer ownCustomer)
    {
        var lists = Scope.Of(db, ctx, db.PriceListSet).Where(l => !l.Archived);
        return ownCustomer == null ? lists : lists.Where(l => !db.CustomerPriceListLinkSet.Any(x => x.Customer == ownCustomer && x.PriceList == l));
    }

    public static IQueryable<Customer> CustomersToAssign(AppDatabase db, IBusinessContext<UserProfile> ctx, PriceList ownList)
    {
        var customers = Scope.Customers(db, ctx, db.CustomerSet);
        return ownList == null ? customers : customers.Where(c => !db.CustomerPriceListLinkSet.Any(x => x.Customer == c && x.PriceList == ownList));
    }

    public static IQueryable<CustomerPriceListLink> CustomerLinksOf(AppDatabase db, IBusinessContext<UserProfile> ctx, Customer ownCustomer)
    {
        if (ownCustomer == null)
            return db.CustomerPriceListLinkSet.Where(l => false);
        var cid = ownCustomer.Id;
        return Scope.CustomerPriceListLinks(db, ctx, db.CustomerPriceListLinkSet)
            .Where(l => l.Customer.Id == cid && !l.PriceList.Archived)
            .OrderBy(l => l.PriceList.Priority)
            .ThenBy(l => l.PriceList.Name);
    }

    public static IQueryable<CustomerIndividualPrice> IndividualPricesOf(AppDatabase db, IBusinessContext<UserProfile> ctx, Customer ownCustomer)
    {
        if (ownCustomer == null)
            return db.CustomerIndividualPriceSet.Where(p => false);
        var cid = ownCustomer.Id;
        return Scope.Of(db, ctx, db.CustomerIndividualPriceSet)
            .Where(p => p.Customer.Id == cid)
            .OrderBy(p => p.ValidTo)
            .ThenBy(p => p.DateCreated);
    }

    public static bool CanEditItemPrices(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid listId, bool discount)
    {
        var list = db.CustomerItemPriceListSet.FirstOrDefault(l => l.Id == listId);
        return list != null && (!discount || list.Type == PriceListType.ITEM_PERCENTAGE) && Scope.CanChange(db, ctx, list) && Scope.MayWrite(db, ctx, list);
    }

    public static bool CanEditServicePrices(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid listId, bool discount)
    {
        var list = db.CustomerServicePriceListSet.FirstOrDefault(l => l.Id == listId);
        return list != null && (!discount || list.Type == PriceListType.ITEM_PERCENTAGE) && Scope.CanChange(db, ctx, list) && Scope.MayWrite(db, ctx, list);
    }

    public static bool CanEditSupplierPrices(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid listId)
    {
        var list = db.SupplierPriceListSet.FirstOrDefault(l => l.Id == listId);
        return list != null && Scope.CanChange(db, ctx, list) && Scope.MayWrite(db, ctx, list);
    }

    public static bool CanEditServicePriceRow(AppDatabase db, IBusinessContext<UserProfile> ctx, CustomerServicePriceListItem row) =>
        row?.PriceList != null && Scope.CanChange(db, ctx, row) && Scope.MayWrite(db, ctx, row);

    public static bool CanEditItemPriceRow(AppDatabase db, IBusinessContext<UserProfile> ctx, CustomerItemPriceListItem row, bool discount) =>
        row?.PriceList != null && (!discount || row.PriceList.Type == PriceListType.ITEM_PERCENTAGE)
        && Scope.CanChange(db, ctx, row) && Scope.MayWrite(db, ctx, row);

    public static IQueryable<Item> ItemsToAdd(AppDatabase db, IBusinessContext<UserProfile> ctx, CustomerItemPriceList ownList)
    {
        var items = Scope.Of(db, ctx, db.ItemSet);
        return ownList == null ? items : items.Where(i => !db.CustomerItemPriceListItemSet.Any(p => p.Item == i && p.PriceList == ownList));
    }

    public static IQueryable<Item> ItemsToAdd(AppDatabase db, IBusinessContext<UserProfile> ctx, SupplierPriceList ownList)
    {
        var items = Scope.Of(db, ctx, db.ItemSet);
        return ownList == null ? items : items.Where(i => !db.SupplierPriceListItemSet.Any(p => p.Item == i && p.PriceList == ownList));
    }

    public static bool MayAddItemPrice(AppDatabase db, IBusinessContext<UserProfile> ctx, CustomerItemPriceList list, CustomerItemPriceListItem price) =>
        list != null && price != null && Scope.CanChange(db, ctx, price) && Scope.MayWrite(db, ctx, price) && Scope.KeepsReferences(db, price, list.Tenant);

    public static bool MayAddServicePrice(AppDatabase db, IBusinessContext<UserProfile> ctx, CustomerServicePriceList list, CustomerServicePriceListItem price) =>
        list != null && price != null && Scope.CanChange(db, ctx, price) && Scope.MayWrite(db, ctx, price) && Scope.KeepsReferences(db, price, list.Tenant);
}
