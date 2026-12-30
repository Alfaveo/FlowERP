namespace FlowERP;

public static class CustomerPriceListCreate
{
    public static RedirectResult Items(AppDatabase db, IBusinessContext<UserProfile> ctx, CreateCustomerItemPriceListModel m)
    {
        var list = db.CustomerItemPriceListSet.Add(new CustomerItemPriceList
        {
            Name = m.PriceListName,
            ValidFrom = m.SetValidityPeriod ? m.ValidFrom : null,
            ValidTo = m.SetValidityPeriod ? m.ValidTo : null,
            Type = m.PriceListType,
            IsDefault = m.IsDefault,
            OriginPriceList = m.OriginPriceList,
            DiscountPercent = m.DiscountPercent,
            Status = StatusOf(m.IsDefault),
            CrmId = "",
            Tenant = TenantContext.RequireCurrent(db, ctx),
        });
        foreach (var customer in m.Customers)
        {
            customer.ItemPriceList = list;
            list.Customers.Add(customer);
        }
        var lines = FirstLines(m.CreateAllItemsWithoutPrice, m.PriceListType, m.UseDiscountForAllItems, m.DiscountPercent,
            () => Scope.Of(db, ctx, db.ItemSet).ToList(),
            new[]
            {
                (m.Item1, m.Item1Price), (m.Item2, m.Item2Price), (m.Item3, m.Item3Price), (m.Item4, m.Item4Price), (m.Item5, m.Item5Price),
                (m.Item6, m.Item6Price), (m.Item7, m.Item7Price), (m.Item8, m.Item8Price), (m.Item9, m.Item9Price), (m.Item10, m.Item10Price),
            },
            () => m.OriginPriceList.Items,
            new[]
            {
                (m.OriginItem1, m.Item1DiscountPercent), (m.OriginItem2, m.Item2DiscountPercent), (m.OriginItem3, m.Item3DiscountPercent),
                (m.OriginItem4, m.Item4DiscountPercent), (m.OriginItem5, m.Item5DiscountPercent), (m.OriginItem6, m.Item6DiscountPercent),
                (m.OriginItem7, m.Item7DiscountPercent), (m.OriginItem8, m.Item8DiscountPercent), (m.OriginItem9, m.Item9DiscountPercent),
                (m.OriginItem10, m.Item10DiscountPercent),
            },
            line => line.Item);
        foreach (var line in lines)
            list.Items.Add(new CustomerItemPriceListItem
            {
                Item = line.Product, Name = line.Product.Name, Price = line.Price, DiscountPercent = line.DiscountPercent, DiscountAmount = line.DiscountAmount,
                PriceList = list,
            });

        db.SaveChanges();
        PriceListGenerator.GenerateCustomerItemPriceListItems(db, list);
        return Redirect(m.RedirectToCompany, m.CustomerToRedirect, m.Customers, App.Urls.Pages.Customer_Item_Price_List_detail.Generate(list.Id));
    }

    public static RedirectResult Services(AppDatabase db, IBusinessContext<UserProfile> ctx, CreateCustomerServicePriceListModel m)
    {
        var list = db.CustomerServicePriceListSet.Add(new CustomerServicePriceList
        {
            Name = m.PriceListName,
            ValidFrom = m.SetValidityPeriod ? m.ValidFrom : null,
            ValidTo = m.SetValidityPeriod ? m.ValidTo : null,
            Type = m.PriceListType,
            IsDefault = m.IsDefault,
            OriginPriceList = m.OriginPriceList,
            DiscountPercent = m.DiscountPercent,
            Status = StatusOf(m.IsDefault),
            CrmId = "",
            Tenant = TenantContext.RequireCurrent(db, ctx),
        });
        foreach (var customer in m.Customers)
        {
            customer.ServicePriceList = list;
            list.Customers.Add(customer);
        }
        var lines = FirstLines(m.CreateAllItemsWithoutPrice, m.PriceListType, m.UseDiscountForAllItems, m.DiscountPercent,
            () => Scope.Of(db, ctx, db.ServiceSet).ToList(),
            new[]
            {
                (m.Service1, m.ServicePrice1), (m.Service2, m.ServicePrice2), (m.Service3, m.ServicePrice3), (m.Service4, m.ServicePrice4),
                (m.Service5, m.ServicePrice5), (m.Service6, m.ServicePrice6), (m.Service7, m.ServicePrice7), (m.Service8, m.ServicePrice8),
                (m.Service9, m.ServicePrice9), (m.Service10, m.ServicePrice10),
            },
            () => m.OriginPriceList.Items,
            new[]
            {
                (m.OriginService1, m.ServiceDiscountPercent1), (m.OriginService2, m.ServiceDiscountPercent2), (m.OriginService3, m.ServiceDiscountPercent3),
                (m.OriginService4, m.ServiceDiscountPercent4), (m.OriginService5, m.ServiceDiscountPercent5), (m.OriginService6, m.ServiceDiscountPercent6),
                (m.OriginService7, m.ServiceDiscountPercent7), (m.OriginService8, m.ServiceDiscountPercent8), (m.OriginService9, m.ServiceDiscountPercent9),
                (m.OriginService10, m.ServiceDiscountPercent10),
            },
            line => line.Service);
        foreach (var line in lines)
            list.Items.Add(new CustomerServicePriceListItem
            {
                Service = line.Product, Name = line.Product.Name, Price = line.Price, DiscountPercent = line.DiscountPercent, DiscountAmount = line.DiscountAmount,
                PriceList = list,
            });

        db.SaveChanges();
        PriceListGenerator.GenerateCustomerServicePriceListItems(db, list);
        return Redirect(m.RedirectToCompany, m.CustomerToRedirect, m.Customers, App.Urls.Pages.Customer_Service_Price_List_detail.Generate(list.Id));
    }

    private record Line<T>(T Product, decimal Price, decimal DiscountPercent = 0, decimal DiscountAmount = 0);

    private static PriceListStatus StatusOf(bool isDefault) => isDefault ? PriceListStatus.ACTIVE : PriceListStatus.DRAFT;

    private static IEnumerable<Line<T>> FirstLines<T, TOrigin>(bool allWithoutPrice, PriceListType type, bool discountForAll, decimal discount,
        Func<IEnumerable<T>> all, (T product, decimal price)[] picked,
        Func<IEnumerable<TOrigin>> originLines, (TOrigin line, decimal discount)[] pickedOrigin, Func<TOrigin, T> productOf)
        where T : class
        where TOrigin : class, CustomerPriceListItem
    {
        if (allWithoutPrice)
            return all().Select(product => new Line<T>(product, 0));
        if (type == PriceListType.ITEM_FIXED)
            return picked.Where(x => x.product != null).Select(x => new Line<T>(x.product, x.price));
        if (type != PriceListType.ITEM_PERCENTAGE)
            return Enumerable.Empty<Line<T>>();
        var discounted = discountForAll
            ? originLines().Select(line => (line, discount))
            : pickedOrigin.Where(x => x.line != null).Select(x => (x.line, x.discount != 0 ? x.discount : discount));
        return discounted.Select(x => new Line<T>(productOf(x.Item1), x.Item1.Price * (100 - x.Item2) / 100, x.Item2, x.Item1.Price * x.Item2 / 100m));
    }

    private static RedirectResult Redirect(bool toCompany, Customer customer, IEnumerable<Customer> customers, string listUrl) =>
        new(toCompany && customer != null && customers.Contains(customer)
            ? App.Urls.Pages.Company_detail.Generate(customer.Company.Id)
            : listUrl, RedirectResult.Target.SameTab);
}
