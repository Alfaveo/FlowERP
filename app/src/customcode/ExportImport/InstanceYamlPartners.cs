namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static InstanceYamlIo;
using static Yaml;
using static YField;

public static class InstanceYamlPartners
{
    public static string CompanyKey(YCtx c, Company co)
    {
        if (co == null) return "";
        var ico = (co.IdentificationNumber ?? "").Trim();
        if (ico.Length > 0)
        {
            if (!c.Cache.TryGetValue("icoDup", out var o))
            {
                o = new HashSet<string>(InstanceYamlSections.OfTenant(c, c.Db.CompanySet).Cast<Company>()
                    .Select(x => (x.IdentificationNumber ?? "").Trim()).Where(x => x.Length > 0).GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key));
                c.Cache["icoDup"] = o;
            }
            if (!((HashSet<string>)o).Contains(ico)) return "ico-" + ico;
        }
        var slug = Slug(co.Name);
        return (slug.Length > 0 ? slug : "company") + "-" + Hex6(co.Id);
    }

    public static void Register(YCtx c, List<YSection> sections)
    {
        var contact = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "contact",
            Type = typeof(Contact),
            KeyYaml = "name",
            Upsert = true,
            State = "Status",
            KeyOf = (x, e) => { var k = (Contact)e; return CompanyKey(x, k.Company) + "/" + (string.IsNullOrWhiteSpace(k.Email) ? k.Name : k.Email.Trim()); },
            KeyOfNode = (x, n, parent) => parent + "/" + (Str(n, "email").Trim().Length > 0 ? Str(n, "email").Trim() : Str(n, "name").Trim()),
        }.F(S("name", "Name").Req(), S("email", "Email"), S("phone", "Phone"), S("title", "Title"), T("note", "Note"), S("crmId", "CrmId"),
            C("status", "Status"), Cs("receivesCommunicationFor", "ReceivesCommunicationFor")));

        var customer = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "customer",
            Type = typeof(Customer),
            Upsert = true,
            KeyYaml = "company",
            KeyOfNode = (x, n, parent) => parent,
            KeyOf = (x, e) => CompanyKey(x, ((Customer)e).Company),
            All = x => InstanceYamlSections.OfTenant(x, x.Db.CompanySet).Cast<Company>().Where(co => co.Customer != null).Select(co => (object)co.Customer).ToList(),
            OnCreated = (x, e, n, p) => { var cu = (Customer)e; var co = (Company)p; co.Customer = cu; },
            OnValidate = (x, n, where) =>
            {
                foreach (var sp in Seq(n, "servicePrices"))
                {
                    var code = Str(sp, "service").Trim();
                    if (code.Length == 0) { x.R.Errors.Add(string.Format(App.Translations.MsgExpServicePriceNoService, where)); continue; }
                    if (!x.InFile("service", code) && ServiceOf(x, code) == null) x.R.Errors.Add(string.Format(App.Translations.MsgExpServicePriceNoSuchService, where, code));
                    if (!TryDec(Str(sp, "price"), out _)) x.R.Errors.Add(string.Format(App.Translations.MsgExpServicePriceNotNumber, where, code, Str(sp, "price")));
                }
            },
        }.F(R("currency", "Currency", "currency").Req(), R("servicePriceList", "ServicePriceList", "servicePriceList"), R("itemPriceList", "ItemPriceList", "itemPriceList"),
            D("maximumOutstandingAllowed", "MaximumOutstandingAllowed"), D("currentAmountOwed", "CurrentAmountOwed"), S("supplierNumber", "SupplierNumber")));
        InstanceYamlPriceLists.RegisterCustomerPrices(c, customer);

        var supplier = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "supplier",
            Type = typeof(Supplier),
            Upsert = true,
            KeyYaml = "company",
            KeyOfNode = (x, n, parent) => parent,
            KeyOf = (x, e) => CompanyKey(x, ((Supplier)e).Company),
            All = x => InstanceYamlSections.OfTenant(x, x.Db.CompanySet).Cast<Company>().Where(co => co.Supplier != null).Select(co => (object)co.Supplier).ToList(),
            OnCreated = (x, e, n, p) => { var su = (Supplier)e; var co = (Company)p; co.Supplier = su; },
        }.F(R("currency", "Currency", "currency").Req(), D("defaultDiscountPercent", "DefaultDiscountPercent"), D("minimumOrderAmount", "MinimumOrderAmount"),
            L("standardDueDays", "StandardDueDays"), L("standardLeadTimeDays", "StandardLeadTimeDays"), C("performanceRating", "PerformanceRating")));

        var invoicing = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "companyInvoicing",
            Type = typeof(InvoicingSettings),
            Upsert = true,
            Tenant = true,
            Stamp = true,
        }.F(InvoicingFields()));

        var company = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "company",
            Type = typeof(Company),
            KeyYaml = "key",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => CompanyKey(x, (Company)e),
            All = x => InstanceYamlSections.OfTenant(x, x.Db.CompanySet),
            Find = (x, n) =>
            {
                var all = x.DbIndex("company").Values.Cast<Company>().ToList();
                var crm = Str(n, "crmId").Trim();
                var ico = Str(n, "identificationNumber").Trim();
                var name = Str(n, "name").Trim();
                return (crm.Length > 0 ? all.FirstOrDefault(co => co.CrmId == crm) : null)
                    ?? (ico.Length > 0 ? all.FirstOrDefault(co => (co.IdentificationNumber ?? "").Trim() == ico) : null)
                    ?? (name.Length > 0 ? all.FirstOrDefault(co => string.Equals((co.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)) : null);
            },
        }.F(S("name", "Name").Req(), S("crmId", "CrmId"), S("identificationNumber", "IdentificationNumber"), S("vatIdentificationNumber", "VATIdentificationNumber"),
            S("vatIdentificationNumberSk", "VATIdentificationNumber_SK"), S("email", "Email"), S("phone", "Phone"), T("note", "Note"),
            S("bankAccountNumber", "BankAccountNumber"), S("bankCode", "BankCode"), B("isCustomer", "IsCustomer"), B("isSupplier", "IsSupplier"),
            C("language", "Language"), C("reviewStatus", "ReviewStatus"),
            S("billingStreet", "BillingStreet"), S("billingCity", "BillingCity"), S("billingPostalCode", "BillingPostalCode"), C("billingCountry", "BillingCountry"),
            S("shippingStreet", "ShippingStreet"), S("shippingCity", "ShippingCity"), S("shippingPostalCode", "ShippingPostalCode"), C("shippingCountry", "ShippingCountry"),
            Tm("updatedFromAres", "UpdatedFromAres"), R("process", "Process", "process"))
         .C("contacts", contact, "Company", (x, e) => ((Company)e).Contacts)
         .C("customer", customer, "Company", (x, e) => ((Company)e).Customer == null ? new object[0] : new object[] { ((Company)e).Customer }, single: true)
         .C("supplier", supplier, "Company", (x, e) => ((Company)e).Supplier == null ? new object[0] : new object[] { ((Company)e).Supplier }, single: true)
         .C("invoicing", invoicing, "Company", (x, e) => { var co = (Company)e; return x.Db.InvoicingSettingsSet.Where(s => s.Company == co && s.Sale == null).ToList(); }, single: true));

        sections.Add(new YSection { Path = "companies", Rec = company, Select = company.All });
        c.AfterImport.Add(ServicePrices);
    }

    private static Service ServiceOf(YCtx x, string code) => Scope.Stamped(x.Tenant, x.Db.ServiceSet)
        .Where(s => s.Code == code).FirstOrDefault();

    private static void ServicePrices(YCtx x)
    {
        if (!x.File.TryGetValue("customer", out var nodes)) return;
        foreach (var (key, node) in nodes.Select(p => (p.Key, p.Value)))
        {
            var prices = Seq(node, "servicePrices").ToList();
            if (prices.Count == 0) continue;
            if (!(x.Made.TryGetValue("customer", out var made) && made.TryGetValue(key, out var o) && o is Customer customer)) continue;
            var list = customer.ServicePriceList;
            if (list == null || list.IsDefault || list.Customers.Any(cu => cu.Id != customer.Id) || !InstanceYaml.MayChange(x, list))
            {
                var origin = list ?? PricingQuery.DefaultServicePriceList(x.Db, customer);
                list = x.Db.CustomerServicePriceListSet.Add(new CustomerServicePriceList
                {
                    Name = $"{customer.Company?.Name} ({customer.Currency?.Code})".Trim(),
                    Type = PriceListType.ITEM_FIXED,
                    Status = PriceListStatus.ACTIVE,
                    IsDefault = false,
                    DiscountPercent = 0m,
                    CrmId = string.Empty,
                    Tenant = customer.Company?.Tenant ?? x.Tenant,
                    Currency = customer.Currency,
                    ValidFrom = DateTime.Today,
                    OriginPriceList = origin,
                });
                customer.ServicePriceList = list;
                x.R.Count("priceLists", 0);
            }
            foreach (var sp in prices)
            {
                var service = ServiceOf(x, Str(sp, "service").Trim());
                if (service == null || !TryDec(Str(sp, "price"), out var price)) continue;
                var row = list.Items.FirstOrDefault(i => i.Service != null && i.Service.Id == service.Id);
                if (row == null)
                {
                    row = x.Db.CustomerServicePriceListItemSet.Add(new CustomerServicePriceListItem { PriceList = list, Service = service, Name = service.Name, Price = price, DiscountPercent = 0m });
                    list.Items.Add(row);
                    x.R.Count("servicePrices", 0);
                }
                else
                {
                    var changed = row.Price != price;
                    row.Price = price;
                    x.R.Count("servicePrices", changed ? 1 : 2);
                }
            }
        }
    }

    public static YField[] InvoicingFields() => new[]
    {
        L("dueDays", "StandardLeadTimesDays"), L("deliveryDays", "StandardDeliveryTimeDays"), L("requiredDays", "StandardRequiredDays"),
        B("payVat", "PayVat"),
        R("currency", "Currency", "currency").Req(), T("invoiceNote", "InvoiceNote"),
    };
}
