namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static InstanceYamlIo;
using static Yaml;
using static YField;

public static class InstanceYamlSections
{
    public static List<YSection> Build(YCtx c)
    {
        var sections = new List<YSection>();
        InstanceYamlSettings.Register(c, sections);
        InstanceYamlCatalog.Register(c, sections);
        InstanceYamlPriceLists.RegisterUnified(c, sections);
        InstanceYamlPriceLists.RegisterLists(c, sections);
        InstanceYamlPartners.Register(c, sections);
        InstanceYamlPriceLists.RegisterSupplierLists(c, sections);
        InstanceYamlSales.Register(c, sections);
        InstanceYamlPurchase.Register(c, sections);
        InstanceYamlProduction.Register(c, sections);
        InstanceYamlStock.Register(c, sections);
        InstanceYamlActivities.Register(c, sections);
        InstanceYamlFinance.Register(c, sections);
        InstanceYamlPeople.Register(c, sections);
        return sections;
    }

    public static YRecord Kind(YCtx c, YRecord rec) { c.Kinds[rec.Kind] = rec; return rec; }

    public static IEnumerable<object> OfTenant<T>(YCtx c, Jetveo.Runtime.Api.Data.IEntityTable<T> set)
        where T : class, Jetveo.Runtime.Api.Data.IBusinessEntity, ITenantOwned, new() =>
        c.Tenant == null ? Enumerable.Empty<object>() : Scope.OfTenant(c.Db, c.Tenant, set).ToList().Cast<object>();

    public static bool InPeriod(YCtx c, DateTime created) =>
        (c.Opt.From == null || created.Date >= c.Opt.From.Value.Date) && (c.Opt.To == null || created.Date <= c.Opt.To.Value.Date);

    public static YField[] LineFields() => new[]
    {
        S("name", "Name"), T("description", "Description"), D("quantity", "Quantity"), D("unitPrice", "UnitPrice"), D("discountPercent", "DiscountPercent"),
        R("item", "Item", "item"), R("service", "Service", "service"), R("unit", "UnitOfMeasure", "unit").Req(), C("reviewStatus", "ReviewStatus"), B("isMined", "IsMined"),
    };
}

public static class InstanceYamlSettings
{
    public static void Register(YCtx c, List<YSection> sections)
    {
        var db = c.Db;

        InstanceYamlSections.Kind(c, new YRecord { Kind = "unit", Type = typeof(UnitOfMeasure), KeyYaml = "symbol", KeyOf = (x, e) => ((UnitOfMeasure)e).Symbol, All = x => x.Db.UnitOfMeasureSet.ToList() });
        InstanceYamlSections.Kind(c, new YRecord { Kind = "currency", Type = typeof(Currency), KeyYaml = "code", KeyOf = (x, e) => ((Currency)e).Code, All = x => x.Db.CurrencySet.ToList() });
        InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "service",
            Type = typeof(Service),
            KeyYaml = "code",
            KeyOf = (x, e) => ((Service)e).Code,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.ServiceSet).Cast<Service>().OrderBy(s => s.Tenant == null ? 1 : 0).Cast<object>()
        });
        InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "item",
            Type = typeof(Item),
            KeyYaml = "code",
            KeyOf = (x, e) => ((Item)e).Code,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.ItemSet).Cast<Item>().OrderBy(s => s.Tenant == null ? 1 : 0).Cast<object>()
        });
        InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "servicePriceList",
            Type = typeof(CustomerServicePriceList),
            KeyYaml = "name",
            KeyOf = (x, e) => ((CustomerServicePriceList)e).Name,

            All = x => InstanceYamlSections.OfTenant(x, x.Db.CustomerServicePriceListSet).Cast<CustomerServicePriceList>().OrderBy(l => l.Tenant == null ? 1 : 0).Cast<object>()
        });

        InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "process",
            Type = typeof(Process),
            KeyYaml = "code",
            KeyOf = (x, e) => ((Process)e).Code,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.ProcessSet).Cast<Process>().OrderBy(p => p.Tenant == null ? 1 : 0).Cast<object>()
        });
        InstanceYamlSections.Kind(c, new YRecord { Kind = "warehouse", Type = typeof(Warehouse), KeyYaml = "name", Tenant = true, KeyOf = (x, e) => ((Warehouse)e).Name, All = x => InstanceYamlSections.OfTenant(x, x.Db.WarehouseSet) });

        var memberRole = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "memberRole",
            Type = typeof(TenantMembershipRole),
            KeyYaml = "area",
            Upsert = true,
            KeyOf = (x, e) => (x.KeyOf("member", ((TenantMembershipRole)e).Membership) + "/" + ((TenantMembershipRole)e).Area?.Code),
            KeyOfNode = (x, n, parent) => parent + "/" + Str(n, "area"),
        }.F(C("area", "Area").Req(), B("readOnly", "ReadOnly")));
        var member = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "member",
            Type = typeof(TenantMembership),
            KeyYaml = "user",
            Upsert = true,
            KeyOnly = true,
            KeyOf = (x, e) => YCtx.UserKey(((TenantMembership)e).User),
            All = x => Scope.OwnedBy(x.Tenant, x.Db.TenantMembershipSet, m => m.Tenant).ToList(),
            Find = (x, n) =>
            {
                var user = x.Members.TryGetValue(n, out var ym) ? ym.User : null;
                var tenant = x.Tenant;
                return user == null || tenant == null ? null : x.Db.TenantMembershipSet.Where(m => m.Tenant == tenant && m.User == user).FirstOrDefault();
            },
            OnCreated = (x, e, n, p) => { var m = (TenantMembership)e; m.Tenant = x.Tenant; m.Name = m.User?.Name ?? ""; },

            Write = (x, e, n) => InstanceYaml.WriteMember(x, (TenantMembership)e, n),
            OnValidate = (x, n, where) => { if (!x.Members.TryGetValue(n, out var ym) || ym.User == null) x.R.Errors.Add(string.Format(App.Translations.MsgExpMemberNoUser, where, Str(n, "user"))); },
        }.F(U("user", "User").Req().Platform(), C("role", "Role").Req(), B("active", "Active"))
         .C("roles", memberRole, "Membership", (x, e) => ((TenantMembership)e).Roles));
        sections.Add(new YSection { Path = "members", Rec = member, Select = member.All });

        var templates = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "template",
            Type = typeof(DefaultActivity),
            KeyYaml = "name",
            Upsert = true,
            KeyOf = (x, e) => ((DefaultActivity)e).Name,
            All = TemplatesOf,
        });
        c.ExtraExport.Add((x, w) =>
        {
            if (!x.Db.DefaultActivitySet.Any()) return;
            var text = ActivityTemplatesYaml.Export(x.Db, x.Tenant);
            var first = false;
            w.Text(0, "activityTemplates", text, ref first, block: true);
        });
        c.ExtraImport.Add((x, root) =>
        {
            var text = Str(root, "activityTemplates");
            if (text.Trim().Length == 0) return;

            if (x.Ctx == null || !TenancyUi.IsDeveloper(x.Ctx))
            { x.R.Warnings.Add(App.Translations.MsgExpActivityTemplatesDeveloper); return; }
            if (x.Opt.DryRun) return;
            x.R.Warnings.Add("activityTemplates: " + ActivityTemplatesYaml.Import(x.Db, x.Tenant, text));
        });
    }

    private static IEnumerable<object> TemplatesOf(YCtx x)
    {
        var processes = new HashSet<Guid>(InstanceYamlSections.OfTenant(x, x.Db.ProcessSet).Select(p => ((Process)p).Id));
        return x.Db.DefaultActivitySet.ToList()
            .Where(t => t.Process == null || processes.Contains(t.Process.Id))
            .OrderBy(t => t.Process == null ? 2 : t.Process.Tenant == null ? 1 : 0)

            .ThenBy(t => t.Process?.Code, StringComparer.Ordinal).ThenBy(t => t.Id)
            .Cast<object>()
            .ToList();
    }
}
