namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

public static class PriceListDerive
{

    public static RedirectResult Derive(
        AppDatabase db, IBusinessContext<UserProfile> ctx,
        PriceList source, string code, string name,
        DateTime? validFrom, DateTime? validTo, long priority, decimal modifierPercent)
    {
        if (!Access.CanWrite(ctx, db))
            throw new BusinessException("You do not have permission to create price lists.");
        if (source == null || !Scope.CanView(db, ctx, source))
            throw new BusinessException("Choose a valid source price list.");
        var cleanCode = (code ?? "").Trim();
        var cleanName = (name ?? "").Trim();
        if (cleanCode.Length == 0)
            throw new BusinessException("Code is required.");
        if (cleanName.Length == 0)
            throw new BusinessException("Name is required.");
        if (priority < 1)
            throw new BusinessException("Priority must be at least 1.");
        if (!PriceListRules.DatesInOrder(validFrom, validTo))
            throw new BusinessException("Valid to must not be before valid from.");
        if (modifierPercent < -100m)
            throw new BusinessException("Modifier percent cannot be less than -100 %.");

        var tenant = TenantContext.RequireCurrent(db, ctx);
        if (!PriceListRules.CodeFreeInTenant(db, tenant, cleanCode, Guid.Empty))
            throw new BusinessException($"Code '{cleanCode}' is already used by another price list in this company.");

        var sourceId = source.Id;
        var sourceLines = db.PriceListItemSet.Where(i => i.PriceList.Id == sourceId).ToList();

        var derived = db.PriceListSet.Add(new PriceList
        {
            Code = cleanCode,
            Name = cleanName,
            Currency = source.Currency,
            ValidFrom = validFrom,
            ValidTo = validTo,
            Priority = priority,
            Archived = false,
            DerivedFrom = source,
            CrmId = "",
            Tenant = tenant,
        });

        var factor = (100m + modifierPercent) / 100m;
        foreach (var line in sourceLines)
        {
            if ((line.Service != null) == (line.Item != null))
                continue;
            var newPrice = Math.Max(0m, Math.Round(line.Price * factor, 2, MidpointRounding.AwayFromZero));
            var copy = db.PriceListItemSet.Add(new PriceListItem
            {
                PriceList = derived,
                Service = line.Service,
                Item = line.Item,
                Name = line.Name ?? "",
                Price = newPrice,
                MinQuantity = line.MinQuantity,
            });
            derived.Items.Add(copy);
        }

        db.SaveChanges();
        return new RedirectResult(App.Urls.Pages.Price_List_detail.Generate(derived.Id), RedirectResult.Target.SameTab);
    }

    public static void AddLine(
        AppDatabase db, IBusinessContext<UserProfile> ctx,
        PriceList list, Service service, Item item, string name, decimal price, decimal? minQuantity)
    {
        if (!Access.CanWrite(ctx, db) || list == null || !Scope.CanChange(db, ctx, list))
            throw new BusinessException("You cannot edit this price list.");
        if ((service != null) == (item != null))
            throw new BusinessException("Choose either a service or goods (not both).");
        if (price < 0m)
            throw new BusinessException("Price must not be negative.");
        if (minQuantity.HasValue && minQuantity.Value < 0m)
            throw new BusinessException("Min. quantity must not be negative.");

        var tenant = list.Tenant;
        if ((service != null && tenant != null && !Scope.Belongs(db, service, tenant))
            || (item != null && tenant != null && !Scope.Belongs(db, item, tenant)))
            throw new BusinessException("The selected item or service belongs to another company.");

        var listId = list.Id;
        var targetMin = minQuantity ?? 0m;
        var duplicate = db.PriceListItemSet
            .Where(i => i.PriceList.Id == listId && ((service != null && i.Service != null && i.Service.Id == service.Id) || (item != null && i.Item != null && i.Item.Id == item.Id)))
            .ToList()
            .Any(i => (i.MinQuantity ?? 0m) == targetMin);
        if (duplicate)
            throw new BusinessException("This price list already has a line for this item/service with the same min. quantity.");

        var added = db.PriceListItemSet.Add(new PriceListItem
        {
            PriceList = list,
            Service = service,
            Item = item,
            Name = !string.IsNullOrWhiteSpace(name) ? name.Trim() : (service?.Name ?? item?.Name ?? ""),
            Price = price,
            MinQuantity = minQuantity,
        });
        list.Items.Add(added);
        list.DateModified = DateTime.Now;
    }

    public static void AssignCustomers(AppDatabase db, IBusinessContext<UserProfile> ctx, PriceList list, IEnumerable<Customer> customers)
    {
        if (!Access.CanWrite(ctx, db) || list == null || !Scope.CanView(db, ctx, list))
            throw new BusinessException("Cannot assign customers to this price list.");
        var listId = list.Id;
        var existing = db.CustomerPriceListLinkSet.Where(l => l.PriceList.Id == listId).Select(l => l.Customer.Id).ToList().ToHashSet();
        foreach (var customer in customers ?? Enumerable.Empty<Customer>())
        {
            if (customer == null || !Scope.Belongs(db, ctx, customer) || !existing.Add(customer.Id))
                continue;
            db.CustomerPriceListLinkSet.Add(new CustomerPriceListLink { Customer = customer, PriceList = list });
            if (customer.Company != null) customer.Company.DateModified = DateTime.Now;
        }
        list.DateModified = DateTime.Now;
    }

    public static void AssignPriceListsToCustomer(AppDatabase db, IBusinessContext<UserProfile> ctx, Customer customer, IEnumerable<PriceList> lists)
    {
        if (!Access.CanWrite(ctx, db) || customer == null || !Scope.Belongs(db, ctx, customer))
            throw new BusinessException("Cannot assign price lists to this customer.");
        var customerId = customer.Id;
        var existing = db.CustomerPriceListLinkSet.Where(l => l.Customer.Id == customerId).Select(l => l.PriceList.Id).ToList().ToHashSet();
        foreach (var list in lists ?? Enumerable.Empty<PriceList>())
        {
            if (list == null || !Scope.CanView(db, ctx, list) || !existing.Add(list.Id))
                continue;
            db.CustomerPriceListLinkSet.Add(new CustomerPriceListLink { Customer = customer, PriceList = list });
        }
        if (customer.Company != null) customer.Company.DateModified = DateTime.Now;
    }

    public static CustomerIndividualPrice AddIndividualPrice(
        AppDatabase db, IBusinessContext<UserProfile> ctx,
        Customer customer, Service service, Item item, Currency currency,
        decimal? price, decimal? discountPercent, DateTime? validFrom, DateTime? validTo, string note)
    {
        if (!Access.CanWrite(ctx, db) || customer == null || !Scope.Belongs(db, ctx, customer))
            throw new BusinessException("You cannot edit individual prices of this customer.");
        if ((service != null) == (item != null))
            throw new BusinessException("Choose either a service or goods (not both).");
        var targetCurrency = currency ?? customer.Currency;
        if (targetCurrency == null)
            throw new BusinessException("Currency is required.");
        if (price.HasValue == discountPercent.HasValue)
            throw new BusinessException("Enter either a fixed price or a discount percentage (not both).");
        if (price.HasValue && price.Value < 0m)
            throw new BusinessException("Price must not be negative.");
        if (discountPercent.HasValue && (discountPercent.Value < 0m || discountPercent.Value > 100m))
            throw new BusinessException("Discount must be between 0 and 100 %.");
        if (!PriceListRules.DatesInOrder(validFrom, validTo))
            throw new BusinessException("Valid to must not be before valid from.");

        var tenant = customer.Company?.Tenant ?? TenantContext.Current(db, ctx);
        if ((service != null && tenant != null && !Scope.Belongs(db, service, tenant))
            || (item != null && tenant != null && !Scope.Belongs(db, item, tenant)))
            throw new BusinessException("The selected item or service belongs to another company.");

        var added = db.CustomerIndividualPriceSet.Add(new CustomerIndividualPrice
        {
            Customer = customer,
            Service = service,
            Item = item,
            Currency = targetCurrency,
            Price = price,
            DiscountPercent = discountPercent,
            ValidFrom = validFrom?.Date,
            ValidTo = validTo?.Date,
            Note = (note ?? "").Trim(),
            Tenant = tenant,
        });
        customer.IndividualPrices.Add(added);
        if (customer.Company != null) customer.Company.DateModified = DateTime.Now;
        return added;
    }

    public static void SyncLegacySeed(AppDatabase db)
    {
        var czk = db.CurrencySet.FirstOrDefault(c => c.Code == "CZK") ?? db.CurrencySet.FirstOrDefault();
        if (czk == null)
            return;

        var usedCodes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var pl in db.PriceListSet.ToList())
        {
            var key = pl.Tenant?.Id.ToString() ?? "";
            if (!usedCodes.TryGetValue(key, out var set))
                usedCodes[key] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(pl.Code))
                set.Add(pl.Code.Trim());
        }

        string AllocCode(Tenant tenant, string name)
        {
            var key = tenant?.Id.ToString() ?? "";
            if (!usedCodes.TryGetValue(key, out var set))
                usedCodes[key] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var baseCode = Slug(name);
            var code = baseCode;
            var n = 2;
            while (!set.Add(code))
                code = baseCode + "_" + n++;
            return code;
        }

        static bool Usable(Tenant listTenant, Tenant tenant) =>
            listTenant != null && tenant != null && listTenant.Id == tenant.Id;

        var svcMap = new Dictionary<Guid, PriceList>();
        var svcOld = db.CustomerServicePriceListSet.ToList();
        foreach (var old in svcOld)
        {
            var pl = db.PriceListSet.Add(new PriceList
            {
                Code = AllocCode(old.Tenant, old.Name),
                Name = old.Name ?? "",
                Currency = old.Currency ?? old.Tenant?.DefaultCurrency ?? czk,
                ValidFrom = old.ValidFrom,
                ValidTo = old.ValidTo,
                Priority = old.IsDefault ? 10L : 5L,
                Archived = old.Status == PriceListStatus.ARCHIVED,
                CrmId = old.CrmId ?? "",
                Tenant = old.Tenant,
                TenantCode = old.TenantCode ?? "",
            });
            svcMap[old.Id] = pl;
            foreach (var row in old.Items.Where(r => r.Service != null).ToList())
                db.PriceListItemSet.Add(new PriceListItem { PriceList = pl, Service = row.Service, Name = row.Name ?? row.Service.Name ?? "", Price = row.Price });
        }
        foreach (var old in svcOld)
        {
            if (old.OriginPriceList != null && svcMap.TryGetValue(old.OriginPriceList.Id, out var orig) && Usable(old.OriginPriceList.Tenant, old.Tenant))
                svcMap[old.Id].DerivedFrom = orig;
        }

        var itemMap = new Dictionary<Guid, PriceList>();
        var itemOld = db.CustomerItemPriceListSet.ToList();
        foreach (var old in itemOld)
        {
            var pl = db.PriceListSet.Add(new PriceList
            {
                Code = AllocCode(old.Tenant, old.Name),
                Name = old.Name ?? "",
                Currency = old.Tenant?.DefaultCurrency ?? czk,
                ValidFrom = old.ValidFrom,
                ValidTo = old.ValidTo,
                Priority = old.IsDefault ? 10L : 5L,
                Archived = old.Status == PriceListStatus.ARCHIVED,
                CrmId = old.CrmId ?? "",
                Tenant = old.Tenant,
                TenantCode = old.TenantCode ?? "",
            });
            itemMap[old.Id] = pl;
            foreach (var row in old.Items.Where(r => r.Item != null).ToList())
                db.PriceListItemSet.Add(new PriceListItem { PriceList = pl, Item = row.Item, Name = row.Name ?? row.Item.Name ?? "", Price = row.Price });
        }
        foreach (var old in itemOld)
        {
            if (old.OriginPriceList != null && itemMap.TryGetValue(old.OriginPriceList.Id, out var orig) && Usable(old.OriginPriceList.Tenant, old.Tenant))
                itemMap[old.Id].DerivedFrom = orig;
        }

        db.SaveChanges();

        var existingLinks = new HashSet<(Guid, Guid)>();
        void Link(Customer c, PriceList pl)
        {
            if (c == null || pl == null || !existingLinks.Add((c.Id, pl.Id)))
                return;
            db.CustomerPriceListLinkSet.Add(new CustomerPriceListLink { Customer = c, PriceList = pl });
        }

        foreach (var customer in db.CustomerSet.ToList())
        {
            var tenant = PricingQuery.TenantOf(db, customer);
            if (customer.ServicePriceList != null && Usable(customer.ServicePriceList.Tenant, tenant) && svcMap.TryGetValue(customer.ServicePriceList.Id, out var spl))
                Link(customer, spl);
            var defSvc = PricingQuery.DefaultServicePriceList(db, customer);
            if (defSvc != null && svcMap.TryGetValue(defSvc.Id, out var dspl))
                Link(customer, dspl);

            if (customer.ItemPriceList != null && Usable(customer.ItemPriceList.Tenant, tenant) && itemMap.TryGetValue(customer.ItemPriceList.Id, out var ipl))
                Link(customer, ipl);
            var defItem = PricingQuery.DefaultItemPriceList(db, customer);
            if (defItem != null && itemMap.TryGetValue(defItem.Id, out var dipl))
                Link(customer, dipl);
        }

        db.SaveChanges();
    }

    public static string Slug(string name)
    {
        var formD = (name ?? "").Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        var prevSep = true;
        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(char.ToUpperInvariant(ch));
                prevSep = false;
            }
            else if (!prevSep)
            {
                sb.Append('_');
                prevSep = true;
            }
        }
        var result = sb.ToString().Trim('_');
        return result.Length > 0 ? result : "PRICE_LIST";
    }
}
