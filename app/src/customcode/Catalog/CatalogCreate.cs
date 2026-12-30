namespace FlowERP;

public static class CatalogCreate
{

    public static void Items(AppDatabase db, IBusinessContext<UserProfile> ctx, CreateItemsModel m)
    {
        var rows = new (string name, string code, string ean, string description, IDocument photo)[]
        {
            (m.Item1Name, m.Item1Code, m.Item1EAN, m.Item1Description, m.Item1Photo),
            (m.Item2Name, m.Item2Code, m.Item2EAN, m.Item2Description, m.Item2Photo),
            (m.Item3Name, m.Item3Code, m.Item3EAN, m.Item3Description, m.Item3Photo),
            (m.Item4Name, m.Item4Code, m.Item4EAN, m.Item4Description, m.Item4Photo),
            (m.Item5Name, m.Item5Code, m.Item5EAN, m.Item5Description, m.Item5Photo),
            (m.Item6Name, m.Item6Code, m.Item6EAN, m.Item6Description, m.Item6Photo),
            (m.Item7Name, m.Item7Code, m.Item7EAN, m.Item7Description, m.Item7Photo),
            (m.Item8Name, m.Item8Code, m.Item8EAN, m.Item8Description, m.Item8Photo),
            (m.Item9Name, m.Item9Code, m.Item9EAN, m.Item9Description, m.Item9Photo),
            (m.Item10Name, m.Item10Code, m.Item10EAN, m.Item10Description, m.Item10Photo),
        };
        var tenant = TenantContext.RequireCurrent(db, ctx);
        var unit = db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument) ?? db.UnitOfMeasureSet.OrderBy(u => u.Name).FirstOrDefault()
            ?? throw new BusinessException("Add a unit of measure first - an item needs one.");
        foreach (var (name, code, ean, description, photo) in rows.Where(r => !string.IsNullOrEmpty(r.name)))
        {
            var item = db.ItemSet.Add(new Item
            {
                Name = name, Code = code ?? "", EAN = ean ?? "", Description = description ?? "", UnitOfMeasure = unit, Photo = photo, Tenant = tenant,
            });

            if (photo != null && photo.HasAnyRevision())
                item.Photo.AddRevision(name, photo.GetLatestRevision().Content);
        }
    }

    public static void Services(AppDatabase db, IBusinessContext<UserProfile> ctx, CreateServicesModel m)
    {
        var rows = new (string name, ServiceType type, BillingFrequency frequency, UnitOfMeasure unit)[]
        {
            (m.Service1Name, m.Service1Type, m.Service1BillingFrequency, m.Service1UnitOfMeasure),
            (m.Service2Name, m.Service2Type, m.Service2BillingFrequency, m.Service2UnitOfMeasure),
            (m.Service3Name, m.Service3Type, m.Service3BillingFrequency, m.Service3UnitOfMeasure),
            (m.Service4Name, m.Service4Type, m.Service4BillingFrequency, m.Service4UnitOfMeasure),
            (m.Service5Name, m.Service5Type, m.Service5BillingFrequency, m.Service5UnitOfMeasure),
            (m.Service6Name, m.Service6Type, m.Service6BillingFrequency, m.Service6UnitOfMeasure),
            (m.Service7Name, m.Service7Type, m.Service7BillingFrequency, m.Service7UnitOfMeasure),
            (m.Service8Name, m.Service8Type, m.Service8BillingFrequency, m.Service8UnitOfMeasure),
            (m.Service9Name, m.Service9Type, m.Service9BillingFrequency, m.Service9UnitOfMeasure),
            (m.Service10Name, m.Service10Type, m.Service10BillingFrequency, m.Service10UnitOfMeasure),
        };
        var tenant = TenantContext.RequireCurrent(db, ctx);
        foreach (var (name, type, frequency, unit) in rows.Where(r => r.name != ""))
            db.ServiceSet.Add(new Service
            {
                Name = name, Type = type, BillingFrequency = frequency, ReviewStatus = ReviewStatus.IS_KNOWN,
                UnitOfMeasure = unit ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument), Tenant = tenant,
            });
    }
}
