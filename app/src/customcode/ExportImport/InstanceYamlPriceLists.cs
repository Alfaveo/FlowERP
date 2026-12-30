namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static InstanceYamlIo;
using static Yaml;
using static YField;

public static class InstanceYamlPriceLists
{
    public static void RegisterUnified(YCtx c, List<YSection> sections)
    {
        var line = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "priceListLine",
            Type = typeof(PriceListItem),
            KeyYaml = "service",
            Upsert = true,
            KeyOf = (x, e) => { var l = (PriceListItem)e; return l.PriceList?.Code + "/" + Product(l.Service?.Code, l.Item?.Code) + "/" + Num(l.MinQuantity ?? 0m); },
            KeyOfNode = (x, n, parent) => parent + "/" + Product(n) + "/" + MinQuantity(n),
            FindUnder = (x, p, n) => ((PriceList)p).Items.FirstOrDefault(l => Same(Product(l.Service?.Code, l.Item?.Code), Product(n)) && Num(l.MinQuantity ?? 0m) == MinQuantity(n)),
            OnCreated = (x, e, n, p) => { var l = (PriceListItem)e; if (string.IsNullOrEmpty(l.Name)) l.Name = l.Service?.Name ?? l.Item?.Name ?? ""; },
            OnValidate = (x, n, where) => { OneOf(x, n, where, "service", "item"); InRange(x, n, where, "price", 0m); InRange(x, n, where, "minQuantity", 0m); },
            OnValidateNew = (x, n, where) => Needed(x, n, where, "service", "item"),
        }.F(R("service", "Service", "service"), R("item", "Item", "item"), S("name", "Name"), D("price", "Price").Req(), D("minQuantity", "MinQuantity")));

        var list = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "priceList",
            Type = typeof(PriceList),
            KeyYaml = "code",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => (((PriceList)e).Code ?? "").Trim(),
            All = x => InstanceYamlSections.OfTenant(x, x.Db.PriceListSet),
            OnValidate = (x, n, where) => { InRange(x, n, where, "priority", 1m); DatesInOrder(x, n, where); },
        }.F(S("code", "Code").Req(), S("name", "Name").Req(), R("currency", "Currency", "currency").Req(), Dt("validFrom", "ValidFrom"), Dt("validTo", "ValidTo"),
            L("priority", "Priority"), B("archived", "Archived"), S("crmId", "CrmId"), R("derivedFrom", "DerivedFrom", "priceList"))
         .C("items", line, "PriceList", (x, e) => ((PriceList)e).Items));

        sections.Add(new YSection { Path = "unifiedPriceLists", Rec = list, Select = list.All });
    }

    public static void RegisterCustomerPrices(YCtx c, YRecord customer)
    {
        var link = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "customerPriceList",
            Type = typeof(CustomerPriceListLink),
            KeyYaml = "priceList",
            Upsert = true,
            KeyOf = (x, e) => InstanceYamlPartners.CompanyKey(x, ((CustomerPriceListLink)e).Customer?.Company) + "/" + ((CustomerPriceListLink)e).PriceList?.Code,
            KeyOfNode = (x, n, parent) => parent + "/" + Str(n, "priceList").Trim(),
            FindUnder = (x, p, n) => ((Customer)p).PriceListLinks.FirstOrDefault(l => Same(l.PriceList?.Code, Str(n, "priceList"))),
        }.F(R("priceList", "PriceList", "priceList").Req()));

        var price = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "individualPrice",
            Type = typeof(CustomerIndividualPrice),
            KeyYaml = "service",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => { var i = (CustomerIndividualPrice)e; return InstanceYamlPartners.CompanyKey(x, i.Customer?.Company) + "/" + PriceKey(i); },
            KeyOfNode = (x, n, parent) => parent + "/" + PriceKey(n),
            FindUnder = (x, p, n) => ((Customer)p).IndividualPrices.FirstOrDefault(i => Same(PriceKey(i), PriceKey(n))),
            OnValidate = (x, n, where) =>
            {
                OneOf(x, n, where, "service", "item");
                OneOf(x, n, where, "price", "discountPercent");
                InRange(x, n, where, "price", 0m);
                InRange(x, n, where, "discountPercent", 0m, 100m);
                DatesInOrder(x, n, where);
            },
            OnValidateNew = (x, n, where) => { Needed(x, n, where, "service", "item"); Needed(x, n, where, "price", "discountPercent"); },
        }.F(R("service", "Service", "service"), R("item", "Item", "item"), R("currency", "Currency", "currency").Req(), D("price", "Price"), D("discountPercent", "DiscountPercent"),
            Dt("validFrom", "ValidFrom"), Dt("validTo", "ValidTo"), T("note", "Note")));

        customer.C("priceLists", link, "Customer", (x, e) => ((Customer)e).PriceListLinks)
            .C("individualPrices", price, "Customer", (x, e) => ((Customer)e).IndividualPrices);
    }

    private static bool Same(string a, string b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
    private static string Product(string service, string item) => !string.IsNullOrEmpty(service) ? "service " + service : "item " + item;
    private static string Product(Dictionary<string, object> n) => Product(Str(n, "service").Trim(), Str(n, "item").Trim());
    private static string MinQuantity(Dictionary<string, object> n) => Num(TryDec(Str(n, "minQuantity").Trim(), out var d) ? d : 0m);
    private static string PriceKey(CustomerIndividualPrice i) => Product(i.Service?.Code, i.Item?.Code) + "/" + i.Currency?.Code + "/" + Day(i.ValidFrom);
    private static string PriceKey(Dictionary<string, object> n) => Product(n) + "/" + Str(n, "currency").Trim() + "/" + Str(n, "validFrom").Trim();

    private static void OneOf(YCtx x, Dictionary<string, object> n, string where, string a, string b)
    {
        var (hasA, hasB) = (Str(n, a).Trim().Length > 0, Str(n, b).Trim().Length > 0);
        if ((hasA && hasB) || (!hasA && !hasB && (Has(n, a) || Has(n, b)))) x.R.Errors.Add(string.Format(App.Translations.MsgExpExactlyOne, where, a, b));
        else if (hasA) n[b] = "";
        else if (hasB) n[a] = "";
    }

    private static void Needed(YCtx x, Dictionary<string, object> n, string where, string a, string b)
    {
        if (!Has(n, a) && !Has(n, b)) x.R.Errors.Add(string.Format(App.Translations.MsgExpExactlyOne, where, a, b));
    }

    private static void InRange(YCtx x, Dictionary<string, object> n, string where, string field, decimal min, decimal max = decimal.MaxValue)
    {
        if (TryDec(Str(n, field).Trim(), out var d) && (d < min || d > max)) x.R.Errors.Add(string.Format(App.Translations.MsgExpNotAllowed, where, field, Num(d)));
    }

    private static void DatesInOrder(YCtx x, Dictionary<string, object> n, string where)
    {
        if (TryDate(Str(n, "validFrom").Trim(), out var from) && TryDate(Str(n, "validTo").Trim(), out var to) && to < from)
            x.R.Errors.Add(string.Format(App.Translations.MsgExpNotAllowed, where, "validTo", Day(to)));
    }

    public static void RegisterLists(YCtx c, List<YSection> sections)
    {
        var line = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "itemPriceListLine",
            Type = typeof(CustomerItemPriceListItem),
            KeyYaml = "item",
            Upsert = true,
            KeyOf = (x, e) => ((CustomerItemPriceListItem)e).PriceList?.Name + "/" + ((CustomerItemPriceListItem)e).Item?.Code,
            KeyOfNode = (x, n, parent) => parent + "/" + Str(n, "item"),
        }.F(R("item", "Item", "item").Req(), S("name", "Name"), D("price", "Price"), D("discountPercent", "DiscountPercent"), D("discountAmount", "DiscountAmount")));

        var list = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "itemPriceList",
            Type = typeof(CustomerItemPriceList),
            KeyYaml = "name",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            State = "Status",
            KeyOf = (x, e) => ((CustomerItemPriceList)e).Name,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.CustomerItemPriceListSet),
        }.F(S("name", "Name").Req(), C("type", "Type"), C("status", "Status"), B("default", "IsDefault"), D("discountPercent", "DiscountPercent"),
            Dt("validFrom", "ValidFrom"), Dt("validTo", "ValidTo"), S("crmId", "CrmId"), R("origin", "OriginPriceList", "itemPriceList"))
         .C("items", line, "PriceList", (x, e) => ((CustomerItemPriceList)e).Items));

        sections.Add(new YSection { Path = "itemPriceLists", Rec = list, Select = x => list.All(x).Cast<CustomerItemPriceList>().Where(p => p.Tenant != null) });
    }

    public static void RegisterSupplierLists(YCtx c, List<YSection> sections)
    {
        var line = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "supplierPriceListLine",
            Type = typeof(SupplierPriceListItem),
            KeyYaml = "item",
            Upsert = true,
            KeyOf = (x, e) => ((SupplierPriceListItem)e).PriceList?.Name + "/" + ((SupplierPriceListItem)e).Item?.Code,
            KeyOfNode = (x, n, parent) => parent + "/" + Str(n, "item"),
        }.F(R("item", "Item", "item").Req(), S("name", "Name"), D("price", "Price")));

        var list = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "supplierPriceList",
            Type = typeof(SupplierPriceList),
            KeyYaml = "name",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => ((SupplierPriceList)e).Name,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.SupplierPriceListSet),
        }.F(S("name", "Name").Req(), R("supplier", "Supplier", "supplier").Req())
         .C("items", line, "PriceList", (x, e) => ((SupplierPriceList)e).Items));

        sections.Add(new YSection { Path = "supplierPriceLists", Rec = list, Select = x => list.All(x).Cast<SupplierPriceList>().Where(p => p.Tenant != null) });
    }
}
