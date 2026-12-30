namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static Yaml;
using static YamlSet;

public static partial class TenantYaml
{
    public const int FormatVersion = 1;
    public const string Mask = "***";

    public sealed class Result
    {
        public bool Ok;
        public bool Refused;
        public bool DryRun;
        public string TenantCode = "";
        public Tenant Tenant;
        public List<string> Errors = new List<string>();
        public List<string> Warnings = new List<string>();
        public Dictionary<string, int[]> Sections = new Dictionary<string, int[]>();
        public List<Change> Changes = new List<Change>();
        public List<Impact> Impacts = new List<Impact>();
        public List<TenantReadiness.Item> Readiness = new List<TenantReadiness.Item>();
        public List<string> Controls = new List<string>();
        public int Created => Sections.Values.Sum(s => s[0]);
        public int Updated => Sections.Values.Sum(s => s[1]);

        public string Message()
        {
            if (Refused) return string.Format(App.Translations.MsgTenancyImportRefused, string.Join("; ", Errors)) + (Warnings.Count > 0 ? " | " + string.Format(App.Translations.MsgTenancyWarningsList, string.Join("; ", Warnings)) : "");
            var sections = string.Join(", ", Sections.Where(s => s.Value.Sum() > 0).Select(s => $"{s.Key} {s.Value[0]}+/{s.Value[1]}~/{s.Value[2]}="));
            var plan = "";
            if (DryRun && Changes.Count > 0)
                plan += " | " + string.Format(App.Translations.MsgTenancyYamlChanges, string.Join("; ", Changes.Take(30)) + (Changes.Count > 30 ? "; ..." : ""));
            if (DryRun && Impacts.Count > 0)
                plan += " | " + string.Format(App.Translations.MsgTenancyYamlImpact, string.Join("; ", Impacts.Select(i => $"{i.Process} {i.Phase} {i.OpenCases}")));
            if (Controls.Count > 0) plan += " | " + string.Format(App.Translations.MsgExpControlAgrees, string.Join(", ", Controls));

            if (Errors.Count > 0) plan += " | " + string.Join("; ", Errors);
            return string.Format(DryRun ? App.Translations.MsgTenancyImportValidated : App.Translations.MsgTenancyImportDone, TenantCode, Created, Updated, sections) + plan
                + (Warnings.Count > 0 ? "; " + string.Format(App.Translations.MsgTenancyWarningsList, string.Join("; ", Warnings)) : ".");
        }

        public void Count(string section, int kind)
        {
            if (!Sections.TryGetValue(section, out var c)) Sections[section] = c = new int[3];
            c[kind]++;
        }

        public void Count(string section, bool created, bool changed) => Count(section, created ? 0 : changed ? 1 : 2);
    }

    public static string Export(AppDatabase db, Tenant tenant, bool instance = false)
    {
        if (tenant == null) throw new BusinessException(App.Translations.MsgTenancyNoTenant);
        var w = new YamlWriter(YamlStyle.Tenant);
        w.Comment($"FlowERP tenant configuration - export-tenant {tenant.Code}, {DateTime.Now:yyyy-MM-dd HH:mm}. Integration keys are masked.");
        w.Line(0, "formatVersion", FormatVersion.ToString(CultureInfo.InvariantCulture));
        w.Open(0, "tenant");
        TenantFields.Write(w, 1, tenant);
        w.Open(0, "modules");
        var on = TenantModules.Parse(tenant.Modules);
        foreach (var m in TenantModules.All) w.Line(1, m, Bool(on.Contains(m)));

        var s = TenantSettings.Of(db, tenant);
        if (s != null)
        {
            w.Open(0, "company");
            CompanyFields.Write(w, 1, s);

            BankAccountFields.WriteList(w, 0, "bankAccounts", BankAccounts.All(db, s), "currency", a => a.Currency?.Code ?? "");
        }
        var inv = InvoicingSettingsQuery.GetDefaultSettings(db, tenant);
        if (inv != null)
        {
            w.Open(0, "invoicing");
            InvoicingFields.Write(w, 1, inv);
        }

        var services = Scope.OfTenant(db, tenant, db.ServiceSet).ToList().Where(x => Owned(x, tenant)).OrderBy(x => x.Code).ToList();
        var items = Scope.OfTenant(db, tenant, db.ItemSet).ToList().Where(x => Owned(x, tenant)).OrderBy(x => x.Code).ToList();
        var units = services.Select(x => x.UnitOfMeasure).Concat(items.Select(x => x.UnitOfMeasure)).Where(u => u != null)
            .Concat(db.UnitOfMeasureSet.ToList()).GroupBy(u => u.Id).Select(g => g.First()).OrderBy(u => u.Symbol).ToList();
        UnitFields.WriteList(w, 0, "units", units, "symbol", u => u.Symbol);
        CurrencyFields.WriteList(w, 0, "currencies", db.CurrencySet.ToList().OrderBy(c => c.Code).ToList(), "code", c => c.Code);
        var taxCodes = services.Select(x => x.TaxType).Concat(items.Select(x => x.TaxType)).Where(t => t != null).Select(t => t.Code).Distinct().OrderBy(c => c).ToList();
        if (taxCodes.Count == 0) taxCodes.Add("STANDARD_RATE_21");
        w.List(0, "vatRates", taxCodes, (code, ind) =>
        {
            var t = TaxType.AllEntries.FirstOrDefault(x => x.Code == code);
            w.Item(ind, "code", code); w.Line(ind + 1, "rate", (t?.VATRate ?? 0m).ToString("0.##", CultureInfo.InvariantCulture));
        });
        NumberSeriesFields.WriteList(w, 0, "numberSeries", Scope.OwnedBy(tenant, db.NumberSeriesSet, x => x.Tenant).ToList().OrderBy(x => x.DocumentType?.Code).ToList(), "docType", x => x.DocumentType?.Code);
        w.Open(0, "catalog");
        ServiceFields.WriteList(w, 1, "services", services, "code", x => x.Code);
        ItemFields.WriteList(w, 1, "items", items, "code", x => x.Code);
        var priceLists = Scope.OfTenant(db, tenant, db.CustomerServicePriceListSet).ToList().Where(x => Owned(x, tenant)).OrderBy(x => x.Name).ToList();
        PriceListFields.WriteList(w, 0, "priceLists", priceLists, "name", p => p.Name, (p, level) =>
            PriceListItemFields.WriteList(w, level, "items", p.Items.Where(i => i.Service != null).OrderBy(i => i.Service.Code).ToList(), "service", i => i.Service.Code));

        WarehouseFields.WriteList(w, 0, "warehouses", TenantModules.Has(tenant, TenantModules.Warehouse) ? Scope.Stamped(tenant, db.WarehouseSet).ToList().OrderBy(x => x.Name).ToList() : new List<Warehouse>(), "name", x => x.Name);
        TemplateFields.WriteList(w, 0, "templates", Scope.Stamped(tenant, db.DocumentTemplateSet).ToList().OrderBy(x => x.DocType).ThenBy(x => x.Language).ToList(), "docType", x => x.DocType);
        IntegrationFields.WriteList(w, 0, "integrations", Scope.OwnedBy(tenant, db.TenantIntegrationSet, x => x.Tenant).ToList().OrderBy(x => x.Partner.Code).ToList(), "partner", x => x.Partner?.Code ?? "");
        if (!instance) ExportSetup(w, db, tenant);
        return w.ToString() + ProcessYaml.ExportSection(db, tenant);
    }

    private static bool Owned(ITenantOwned x, Tenant tenant) => x.Tenant != null && x.Tenant.Id == tenant.Id;

    public static Dictionary<string, object> ParseRoot(string yaml, Result r)
    {
        Dictionary<string, object> root;
        try
        {
            root = Yaml.Parse(yaml ?? "") as Dictionary<string, object>;
        }
        catch (Exception ex)
        {
            r.Refused = true; r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlInvalid, ex.Message)); return null;
        }
        if (root == null) { r.Refused = true; r.Errors.Add(App.Translations.MsgTenancyYamlEmpty); }
        return root;
    }

    public static Result Import(AppDatabase db, string yaml, IBusinessContext<UserProfile> ctx = null, bool dryRun = false, bool instance = false, ConfigVersions.Note note = null)
    {
        var r = new Result { DryRun = dryRun };
        var root = ParseRoot(yaml, r);
        if (root == null) return r;

        using var origin = instance ? null : Origins.As(Origin.IMPORT, Origins.TenantImport);

        var developer = ctx == null || TenancyUi.IsDeveloper(ctx);
        if (!developer) Authorize(db, root, ctx, r);
        if (r.Errors.Count == 0) Validate(db, root, r, instance);
        if (r.Errors.Count == 0 && ctx != null && developer) Authorize(db, root, ctx, r);
        if (r.Errors.Count > 0) { r.Refused = true; App.Log.Warning("TenantYaml: " + r.Message()); return r; }
        if (dryRun) { WarnKeptShared(db, root, ctx, r); if (!instance) Plan(db, root, r); r.Ok = true; return r; }

        var t = Map(root, "tenant");
        var code = Str(t, "code").Trim().ToUpperInvariant();
        r.TenantCode = code;
        ImportUnitsAndCurrencies(db, root, ctx, r);
        var (tenant, isNew) = ImportTenantRow(db, t, code, ctx, r, instance);
        using (TenantContext.ForStamp(tenant))
        {
            ImportModules(db, root, tenant, developer, r);
            ImportCompany(db, root, tenant, r);
            ImportInvoicing(db, Map(root, "invoicing"), tenant, r);
            ImportNumberSeries(db, root, tenant, isNew, code, r);
            ImportCatalog(db, Map(root, "catalog"), tenant, r);
            ImportPriceLists(db, root, tenant, r);
            ImportWarehouses(db, root, tenant, r);
            ImportTemplates(db, root, tenant, r);
            ImportIntegrations(db, root, tenant, r);
            if (!instance) ImportSetup(db, root, tenant, r);

            db.SaveChanges();

            ProcessYaml.Import(db, tenant, root, kind => r.Count("processes", kind), r.Warnings, ctx == null || TenancyUi.IsDeveloper(ctx));

            if (note?.ArchiveMissing == true) ConfigVersions.Archive(db, tenant, root, r, apply: true);

            db.SaveChanges();
            ConfigVersions.Record(db, tenant, ctx, note, r.Message());
            db.SaveChanges();
        }
        TenantContext.Reset(db);
        r.Ok = true;

        if (!instance) App.Log.Info("TenantYaml: " + r.Message());
        return r;
    }

    private static void Authorize(AppDatabase db, Dictionary<string, object> root, IBusinessContext<UserProfile> ctx, Result r)
    {
        var target = Str(Map(root, "tenant"), "code").Trim().ToUpperInvariant();
        var existing = TenantContext.ByCode(db, target);

        if ((existing == null && !TenancyUi.IsDeveloper(ctx)) || (existing != null && !TenancyUi.CanManage(db, ctx, existing))
            || (existing != null && !TenancyUi.IsDeveloper(ctx) && !TenancyUi.IsCurrent(db, ctx, existing)))
            r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlNotAdministered, target));

        else if (existing != null && !TenancyUi.IsDeveloper(ctx) && BoolOf(Map(root, "tenant"), "active", existing.Active) != existing.Active)
            r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlActiveDeveloper, target));
    }

    private static void ImportUnitsAndCurrencies(AppDatabase db, Dictionary<string, object> root, IBusinessContext<UserProfile> ctx, Result r)
    {
        var mayChange = MayChangeSharedUnits(db, ctx);
        foreach (var u in Seq(root, "units"))
        {
            var symbol = Str(u, "symbol").Trim();
            var unit = UnitBySymbol(db, symbol);
            if (unit == null)
            {
                db.UnitOfMeasureSet.Add(new UnitOfMeasure { Symbol = symbol, Name = Str(u, "name", symbol), ReviewStatus = ReviewStatus.IS_KNOWN });
                r.Count("units", 0);
            }
            else if (mayChange) r.Count("units", false, UnitFields.Read(db, u, unit));
            else r.Count("units", false, false);
        }
        foreach (var c in Seq(root, "currencies"))
        {
            var cc = Str(c, "code").Trim().ToUpperInvariant();
            var cur = Currencies.ByCode(db, cc);
            if (cur == null)
            {
                db.CurrencySet.Add(new Currency { Code = cc, Name = Str(c, "name", cc), Symbol = Str(c, "symbol", cc), IsDefault = false, ReviewStatus = ReviewStatus.IS_KNOWN });
                r.Count("currencies", 0);
            }
            else if (mayChange) r.Count("currencies", false, CurrencyFields.Read(db, c, cur));
            else r.Count("currencies", false, false);
        }
        db.SaveChanges();
        WarnKeptShared(db, root, ctx, r);
    }

    private static bool MayChangeSharedUnits(AppDatabase db, IBusinessContext<UserProfile> ctx) => ctx == null || TenancyUi.IsDeveloper(ctx);

    private static UnitOfMeasure UnitBySymbol(AppDatabase db, string symbol) =>
        db.UnitOfMeasureSet.ToList().FirstOrDefault(x => string.Equals(x.Symbol, symbol, StringComparison.OrdinalIgnoreCase));

    private static void WarnKeptShared(AppDatabase db, Dictionary<string, object> root, IBusinessContext<UserProfile> ctx, Result r)
    {
        if (MayChangeSharedUnits(db, ctx)) return;
        var kept = App.Translations.MsgTenancyYamlSharedKept;
        foreach (var u in Seq(root, "units"))
        {
            var unit = UnitBySymbol(db, Str(u, "symbol").Trim());
            if (unit != null && UnitFields.Read(db, u, new UnitOfMeasure { Name = unit.Name })) r.Warnings.Add($"units {unit.Symbol}: {kept}");
        }
        foreach (var c in Seq(root, "currencies"))
        {
            var cur = Currencies.ByCode(db, Str(c, "code").Trim().ToUpperInvariant());
            if (cur != null && CurrencyFields.Read(db, c, new Currency { Name = cur.Name, Symbol = cur.Symbol })) r.Warnings.Add($"currencies {cur.Code}: {kept}");
        }
    }

    private static (Tenant Tenant, bool IsNew) ImportTenantRow(AppDatabase db, Dictionary<string, object> t, string code, IBusinessContext<UserProfile> ctx, Result r, bool instance)
    {
        var tenant = TenantContext.ByCode(db, code);
        var isNew = tenant == null;
        if (isNew)
        {

            TenantSeed.Create(db, new[] { new TenantSeed.Definition { Code = code, Name = Str(t, "name", code) } },
                created => AddOwner(db, ctx, created));
            db.SaveChanges();
            tenant = TenantContext.ByCode(db, code) ?? throw new BusinessException(string.Format(App.Translations.MsgTenancyYamlNotCreated, code));
            r.Count("tenant", 0);
        }
        else
        {
            var changed = Apply(() => tenant.Name, v => tenant.Name = v, Str(t, "name", tenant.Name))
                | Apply(() => tenant.Active, v => tenant.Active = v, BoolOf(t, "active", tenant.Active));
            r.Count("tenant", false, changed);
        }
        r.Tenant = tenant;
        if (t.ContainsKey("language")) ImportLanguage(tenant, Str(t, "language"), r);
        if (Str(t, "currency").Length > 0) { var cur = Currencies.ByCode(db, Str(t, "currency")); if (cur != null && tenant.DefaultCurrency?.Id != cur.Id) tenant.DefaultCurrency = cur; }
        if (t.ContainsKey("note")) tenant.Note = Str(t, "note");

        if (!isNew && !instance) WarnWithoutMember(db, tenant, r);
        return (tenant, isNew);
    }

    private static void ImportLanguage(Tenant tenant, string text, Result r)
    {
        if (text.Trim().Length == 0) return;
        var language = Languages.Entry(text);
        if (language == null)
        {
            language = Language.EN;
            r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlLanguageUnknown, text.Trim(), Languages.Code(language)));
        }
        if (tenant.DefaultLanguage?.Code != language.Code) tenant.DefaultLanguage = language;
    }

    private static void ImportModules(AppDatabase db, Dictionary<string, object> root, Tenant tenant, bool developer, Result r)
    {
        var modules = Map(root, "modules");
        if (modules.Count == 0) return;
        var before = tenant.Modules ?? "";
        TenantModules.Set(db, tenant, modules.ToDictionary(kv => kv.Key, kv => kv.Value is string v && BoolOf(v, false)), developer, r.Warnings);
        r.Count("modules", before == tenant.Modules ? 2 : 1);
    }

    private static void ImportCompany(AppDatabase db, Dictionary<string, object> root, Tenant tenant, Result r)
    {
        var company = Map(root, "company");
        var bank = Map(root, "bank");
        if (company.Count > 0 || bank.Count > 0)
        {

            var settings = TenantSettings.Ensure(db, tenant);
            var changed = CompanyFields.Read(db, company, settings);
            if (company.Count > 0) r.Count("company", false, changed);
            db.SaveChanges();

            if (Str(bank, "accountNumber").Length > 0 || Str(bank, "iban").Length > 0)
                ImportAccount(db, settings, bank, Str(bank, "currency").Length > 0 ? Str(bank, "currency") : "CZK", true, r);
        }
        var accounts = Seq(root, "bankAccounts").ToList();
        if (accounts.Count > 0)
        {
            var settings = TenantSettings.Ensure(db, tenant);
            db.SaveChanges();
            foreach (var x in accounts) ImportAccount(db, settings, x, Str(x, "currency"), BoolOf(x, "default", false), r);
        }
        db.SaveChanges();
    }

    private static void ImportInvoicing(AppDatabase db, Dictionary<string, object> invoicing, Tenant tenant, Result r)
    {
        if (invoicing.Count == 0) return;
        var inv = Scope.Stamped(tenant, db.InvoicingSettingsSet).Where(x => x.IsDefault).FirstOrDefault();
        var created = inv == null;
        if (created)
        {
            var basis = InvoicingSettingsQuery.GetDefaultSettings(db, tenant);
            var currency = Currencies.ByCode(db, Str(invoicing, "currency", "")) ?? basis?.Currency ?? Currencies.DefaultOf(db, tenant) ?? db.CurrencySet.First();
            inv = db.InvoicingSettingsSet.Add(new InvoicingSettings
            {
                Tenant = tenant,
                IsDefault = true,
                Currency = currency,
                InvoiceNote = basis?.InvoiceNote ?? "",
                PayVat = basis?.PayVat ?? true,
                StandardLeadTimesDays = basis?.StandardLeadTimesDays ?? 14,
                StandardDeliveryTimeDays = basis?.StandardDeliveryTimeDays ?? 7,
                StandardRequiredDays = basis?.StandardRequiredDays ?? 14,
                AutoIssueInvoices = basis?.AutoIssueInvoices ?? false,
                AutoSendPartnerOffers = basis?.AutoSendPartnerOffers ?? false,
                InvoicesOnlyThroughFaktApp = basis?.InvoicesOnlyThroughFaktApp ?? false,
            });
        }
        r.Count("invoicing", created, InvoicingFields.Read(db, invoicing, inv));
    }

    private static void ImportNumberSeries(AppDatabase db, Dictionary<string, object> root, Tenant tenant, bool isNew, string code, Result r)
    {
        foreach (var s in Seq(root, "numberSeries"))
        {
            var type = NumberSeriesService.TypeOf(Str(s, "docType"));
            var series = NumberSeriesService.Find(db, tenant, type);
            if (series != null) { r.Count("numberSeries", false, NumberSeriesFields.Read(db, s, series)); continue; }
            db.NumberSeriesSet.Add(new NumberSeries
            {
                Tenant = tenant,
                DocumentType = type,
                Prefix = Str(s, "prefix"),
                Pattern = Str(s, "pattern", "{prefix}-{yy}-{seq:5}"),
                YearReset = BoolOf(s, "yearReset", true),
                Counter = LongOf(s, "counter", 0),
                LastYear = DateTime.Today.Year,
            });
            r.Count("numberSeries", 0);
        }

        db.SaveChanges();
        if (isNew || !NumberSeriesService.NumbersWithoutSeries(db, tenant)) NumberSeriesService.EnsureDefaults(db, tenant, code.Substring(0, 1));
        db.SaveChanges();
    }

    private static void ImportCatalog(AppDatabase db, Dictionary<string, object> catalog, Tenant tenant, Result r)
    {
        foreach (var x in Seq(catalog, "services"))
        {
            var sc = Str(x, "code").Trim();
            Upsert(db, r, "services", x, ServiceFields, Scope.Stamped(tenant, db.ServiceSet).Where(v => v.Code == sc).FirstOrDefault(),
                () => db.ServiceSet.Add(new Service { Tenant = tenant, Code = sc, Name = Str(x, "name", sc), Description = "", CrmId = "", ReviewStatus = ReviewStatus.IS_KNOWN, Type = ServiceType.SERVICE, BillingFrequency = BillingFrequency.UNKNOWN, TaxType = TaxType.STANDARD_RATE_21, UnitOfMeasure = UnitBy(db, Str(x, "unit")) }));
        }
        foreach (var x in Seq(catalog, "items"))
        {
            var ic = Str(x, "code").Trim();
            Upsert(db, r, "items", x, ItemFields, Scope.Stamped(tenant, db.ItemSet).Where(v => v.Code == ic).FirstOrDefault(),
                () => db.ItemSet.Add(new Item { Tenant = tenant, Code = ic, Name = Str(x, "name", ic), EAN = "", Description = "", ReviewStatus = ReviewStatus.IS_KNOWN, BillingFrequency = BillingFrequency.UNKNOWN, TaxType = TaxType.STANDARD_RATE_21, UnitOfMeasure = UnitBy(db, Str(x, "unit")) }));
        }
        db.SaveChanges();
    }

    private static void Upsert<T>(AppDatabase db, Result r, string section, Dictionary<string, object> node, YamlFields<T> fields, T found, Func<T> create) where T : class, ITenantOwned, new()
    {
        var created = found == null;
        var row = found ?? create();
        r.Count(section, created, fields.Read(db, node, row));
    }

    private static void ImportPriceLists(AppDatabase db, Dictionary<string, object> root, Tenant tenant, Result r)
    {
        var origins = new List<(CustomerServicePriceList List, string Origin)>();
        var own = new List<CustomerServicePriceList>();
        foreach (var p in Seq(root, "priceLists"))
        {
            var name = Str(p, "name").Trim();
            var list = Scope.Stamped(tenant, db.CustomerServicePriceListSet).Where(v => v.Name == name).FirstOrDefault();
            var created = list == null;
            if (created)
                list = db.CustomerServicePriceListSet.Add(new CustomerServicePriceList { Tenant = tenant, Name = name, CrmId = "", Status = PriceListStatus.ACTIVE, Type = PriceListType.ITEM_FIXED });
            own.Add(list);
            var changed = PriceListFields.Read(db, p, list);
            if (p.ContainsKey("origin")) origins.Add((list, Str(p, "origin").Trim()));
            changed |= ImportPriceListItems(db, p, list, tenant);
            r.Count("priceLists", created, changed);
        }
        foreach (var (list, origin) in origins)
        {
            var target = origin.Length == 0 ? null : own.FirstOrDefault(v => v.Name == origin)
                ?? Scope.Stamped(tenant, db.CustomerServicePriceListSet).Where(v => v.Name == origin).FirstOrDefault();
            if ((origin.Length == 0 || target != null) && (target == null || target.Id != list.Id))
                Apply(() => list.OriginPriceList, v => list.OriginPriceList = v, target);
        }
    }

    private static bool ImportPriceListItems(AppDatabase db, Dictionary<string, object> p, CustomerServicePriceList list, Tenant tenant)
    {
        var changed = false;
        foreach (var i in Seq(p, "items"))
        {
            var svc = PriceListService(db, tenant, i);
            if (svc == null) continue;
            var line = list.Items.FirstOrDefault(v => v.Service != null && v.Service.Id == svc.Id);
            if (line == null)
            {
                var added = db.CustomerServicePriceListItemSet.Add(new CustomerServicePriceListItem { PriceList = list, Service = svc, Name = svc.Name, Price = DecOf(i, "price", 0m), DiscountPercent = DecOf(i, "discountPercent", 0m) });
                list.Items.Add(added);
                changed = true;
            }
            else changed |= PriceListItemFields.Read(db, i, line);
        }
        return changed;
    }

    private static Service PriceListService(AppDatabase db, Tenant tenant, Dictionary<string, object> i) =>
        Scope.Stamped(tenant, db.ServiceSet).FirstOrDefault(v => v.Code == Str(i, "service"));

    private static void ImportWarehouses(AppDatabase db, Dictionary<string, object> root, Tenant tenant, Result r)
    {
        if (Seq(root, "warehouses").Any() && !TenantModules.Has(tenant, TenantModules.Warehouse)) { r.Warnings.Add(App.Translations.MsgTenancyYamlWarehousesSkipped); return; }
        foreach (var x in Seq(root, "warehouses"))
        {
            var name = Str(x, "name").Trim();
            var wh = Scope.Stamped(tenant, db.WarehouseSet).FirstOrDefault(v => v.Name == name);
            if (wh == null) { using (TenantContext.ForStamp(tenant)) db.WarehouseSet.Add(new Warehouse { Name = name, Address = Str(x, "address"), Tenant = tenant, TenantCode = tenant.Code }); r.Count("warehouses", 0); }
            else r.Count("warehouses", false, WarehouseFields.Read(db, x, wh));
        }
    }

    private static void ImportTemplates(AppDatabase db, Dictionary<string, object> root, Tenant tenant, Result r)
    {
        foreach (var x in Seq(root, "templates"))
        {
            var type = Str(x, "docType").Trim().ToUpperInvariant();
            var lang = Str(x, "language", "en").Trim().ToLowerInvariant();
            Upsert(db, r, "templates", x, TemplateFields, Scope.Stamped(tenant, db.DocumentTemplateSet).Where(v => v.DocType == type && v.Language == lang).FirstOrDefault(),
                () => db.DocumentTemplateSet.Add(new DocumentTemplate { Tenant = tenant, DocType = type, Language = lang, Title = "", Header = "", Footer = "", EmailSubject = "", EmailBody = "", Labels = "" }));
        }
    }

    private static void ImportIntegrations(AppDatabase db, Dictionary<string, object> root, Tenant tenant, Result r)
    {
        foreach (var x in Seq(root, "integrations"))
        {
            var partner = IntegrationPartner.AllEntries.First(v => v.Code == Str(x, "partner").Trim().ToUpperInvariant());
            var row = db.TenantIntegrationSet.Where(v => v.Tenant == tenant && v.Partner == partner).FirstOrDefault();
            var url = (Str(x, "url") ?? "").TrimEnd('\n');
            var urlAllowed = !x.ContainsKey("url") || url == (row?.Url ?? "") || OutboundUrls.Allowed(url, tenant, db);
            if (!urlAllowed)
                r.Warnings.Add(string.Format(row == null ? App.Translations.MsgTenancyYamlHostIntegrationSkipped : App.Translations.MsgTenancyYamlHostUrlSkipped, partner.Code));
            if (row == null && !urlAllowed)
                continue;
            var created = row == null;
            if (created) row = db.TenantIntegrationSet.Add(new TenantIntegration { Tenant = tenant, Partner = partner, Url = "", ApiKey = "", RemoteTenantCode = "", Note = "", Enabled = true });
            var changed = (urlAllowed && SetText(x, "url", () => row.Url, v => row.Url = v)) | IntegrationFields.Read(db, x, row);
            r.Count("integrations", created, changed);
        }
    }

    private static void AddOwner(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        var user = ctx == null ? null : TenantContext.UserOf(ctx);
        if (user == null || TenantContext.IsTechnical(user)) return;
        db.TenantMembershipSet.Add(new TenantMembership { Tenant = tenant, User = user, Role = TenantRole.OWNER, Active = true });
    }

    private static void WarnWithoutMember(AppDatabase db, Tenant tenant, Result r)
    {
        if (!db.TenantMembershipSet.Any(m => m.Tenant == tenant)) r.Warnings.Add(App.Translations.MsgTenancyYamlNoMember);
    }

    private static void ImportAccount(AppDatabase db, Settings settings, Dictionary<string, object> x, string currencyCode, bool isDefault, Result r)
    {
        string holder = Str(x, "accountHolder"), bankName = Str(x, "bankName"), prefix = Str(x, "accountPrefix"), number = Str(x, "accountNumber"),
            bankCode = Str(x, "bankCode"), iban = Str(x, "iban"), bic = Str(x, "bic");
        var currency = Currencies.ByCode(db, currencyCode);
        if (currency == null) { r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlAccountCurrencySkipped, currencyCode, number, bankCode, iban)); return; }
        var clean = PaymentQr.CleanIban(iban);
        if (clean.Length == 0) clean = PaymentQr.CzechIban(prefix, number, bankCode);
        var rows = BankAccounts.All(db, settings);
        var row = rows.FirstOrDefault(a => clean.Length > 0 && PaymentQr.CleanIban(a.IBAN) == clean)
            ?? rows.FirstOrDefault(a => (number ?? "").Trim().Length > 0 && (a.AccountNumber ?? "").Trim() == (number ?? "").Trim()
                && (a.BankCode ?? "").Trim() == (bankCode ?? "").Trim() && (a.AccountPrefix ?? "").Trim() == (prefix ?? "").Trim());
        var same = row != null && row.Currency?.Id == currency.Id && (row.IsDefault || !isDefault) && (row.AccountHolder ?? "") == (holder ?? "").Trim()
            && (row.BankName ?? "") == (bankName ?? "").Trim() && (row.BIC ?? "") == (bic ?? "").Trim().ToUpperInvariant() && PaymentQr.CleanIban(row.IBAN) == clean
            && (row.AccountNumber ?? "") == (number ?? "").Trim() && (row.BankCode ?? "") == (bankCode ?? "").Trim() && (row.AccountPrefix ?? "") == (prefix ?? "").Trim();
        if (same) { r.Count("bankAccounts", 2); return; }
        BankAccounts.Save(db, settings, row, currency, isDefault || (row != null && row.IsDefault && row.Currency?.Id == currency.Id), holder, bankName, prefix, number, bankCode, iban, bic);
        db.SaveChanges();
        r.Count("bankAccounts", row == null ? 0 : 1);
    }

    private static readonly string[] Sections = { "formatVersion", "tenant", "modules", "company", "bank", "bankAccounts", "invoicing", "units", "currencies", "vatRates", "numberSeries", "catalog", "priceLists", "warehouses", "templates", "integrations", "purposes", "costCategories", "financeSettings", "processes" };
    private static readonly string[] TemplateTypes = { InvoiceDocument.KindInvoice, InvoiceDocument.KindCreditNote, InvoiceDocument.KindInvoiceEmail };

    private static readonly string[] InstanceSections = { "scope", "members", "activityTemplates", "billsOfMaterials", "unifiedPriceLists", InstanceYamlControls.Section, "itemPriceLists", "supplierPriceLists",
        "companies", "sales", "invoices", "purchases", "productions", "stock", "activities" };

    public static void Validate(AppDatabase db, Dictionary<string, object> root, Result r, bool instance = false)
    {
        ValidateHeader(db, root, r, instance);
        ValidateCompany(root, r);
        InvoicingFields.Check(Map(root, "invoicing"), "invoicing", r.Errors);
        var unitsInFile = ValidateCatalogs(root, r);
        var serviceCodes = ValidateCatalog(db, Map(root, "catalog"), unitsInFile, r);
        ValidatePriceLists(db, root, serviceCodes, r);
        Duplicates(Seq(root, "warehouses").Select(x => Str(x, "name").Trim()).ToList(), "warehouses.name", r);
        ValidateTemplates(root, r);
        ValidateIntegrations(root, r);
        if (!instance) ValidateSetup(db, root, r);
        ProcessYaml.Validate(root, r.Errors, r.Warnings);
    }

    private static void ValidateHeader(AppDatabase db, Dictionary<string, object> root, Result r, bool instance)
    {
        foreach (var k in root.Keys.Where(k => !Sections.Contains(k) && !InstanceSections.Contains(k))) r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlUnknownSection, k));
        if (!instance)
            foreach (var k in root.Keys.Where(k => InstanceSections.Contains(k) && k != "scope"))
                r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlInstanceSection, k));
        var version = Str(root, "formatVersion", "1");
        if (!int.TryParse(version, out var v) || v < 1 || v > InstanceYaml.FormatVersion) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlFormatVersion, version, InstanceYaml.FormatVersion));

        var t = Map(root, "tenant");
        var code = Str(t, "code").Trim().ToUpperInvariant();
        r.TenantCode = code;
        if (code.Length < 2 || code.Length > 20 || !code.All(c => (c >= 'A' && c <= 'Z') || char.IsDigit(c) || c == '_'))
            r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlCodeRequired, code.Length == 0 ? App.Translations.MsgTenancyYamlMissing : code));
        var lang = Str(t, "language");
        if (lang.Length > 0 && lang.Trim().Length != 2) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlLanguage, lang));

        foreach (var kv in Map(root, "modules"))
        {
            if (!TenantModules.All.Contains(kv.Key.ToLowerInvariant())) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlUnknownModule, kv.Key, string.Join(", ", TenantModules.All)));
            else if (!IsBoolText(kv.Value)) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlModuleBool, kv.Key, kv.Value));
        }
    }

    private static void ValidateCompany(Dictionary<string, object> root, Result r)
    {
        var company = Map(root, "company");
        var country = Str(company, "country");
        if (country.Length > 0 && CountryOf(country) == null) r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlCountry, country));
        var ico = Str(company, "identificationNumber");
        if (ico.Length > 0 && !ico.All(char.IsDigit)) r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlIco, ico));
        var bank = Map(root, "bank");
        var iban = Str(bank, "iban");
        if (iban.Length > 0 && !PaymentQr.IsValidIban(iban)) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlIban, iban));
        var acc = Str(bank, "accountNumber");
        if (acc.Length > 0 && !acc.All(char.IsDigit)) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlAccountNumber, acc));
        var bc = Str(bank, "bankCode");
        if (bc.Length > 0 && (bc.Length != 4 || !bc.All(char.IsDigit))) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlBankCode, bc));
        var defaults = new HashSet<string>();
        foreach (var x in Seq(root, "bankAccounts"))
        {
            var cur = Str(x, "currency").Trim().ToUpperInvariant();
            var label = $"bankAccounts {Str(x, "accountNumber")}/{Str(x, "bankCode")} {Str(x, "iban")}".TrimEnd();
            if (cur.Length != 3) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlAccountCurrency, label, cur));
            var why = BankAccounts.Check(Str(x, "accountPrefix"), Str(x, "accountNumber"), Str(x, "bankCode"), Str(x, "iban"));
            if (why != null) r.Errors.Add($"{label}: {why}");
            if (BoolOf(x, "default", false) && !defaults.Add(cur)) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlSecondDefault, label, cur));
        }
    }

    private static List<string> ValidateCatalogs(Dictionary<string, object> root, Result r)
    {
        var unitsInFile = Seq(root, "units").Select(u => Str(u, "symbol").Trim()).Where(s => s.Length > 0).ToList();
        Duplicates(unitsInFile, "units.symbol", r);
        foreach (var u in Seq(root, "units")) if (Str(u, "symbol").Trim().Length == 0) r.Errors.Add(App.Translations.MsgTenancyYamlUnitSymbol);
        var currencies = Seq(root, "currencies").Select(c => Str(c, "code").Trim().ToUpperInvariant()).ToList();
        Duplicates(currencies, "currencies.code", r);
        foreach (var c in currencies) if (c.Length != 3 || !c.All(char.IsLetter)) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlCurrencyCode, c));

        foreach (var x in Seq(root, "vatRates"))
        {
            var tc = Str(x, "code");
            var tax = TaxType.AllEntries.FirstOrDefault(e => e.Code == tc);
            if (tax == null) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlVatCode, tc, string.Join(", ", TaxType.AllEntries.Select(e => e.Code))));
            else if (x.ContainsKey("rate") && DecOf(x, "rate", tax.VATRate) != tax.VATRate)
                r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlVatRate, tc, Str(x, "rate"), tax.VATRate.ToString("0.##", CultureInfo.InvariantCulture)));
        }

        var series = Seq(root, "numberSeries").ToList();
        Duplicates(series.Select(s => Str(s, "docType").Trim().ToUpperInvariant()).ToList(), "numberSeries.docType", r);
        foreach (var s in series)
        {
            var type = Str(s, "docType").Trim().ToUpperInvariant();
            if (NumberSeriesService.TypeOf(type) == null) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlSeriesType, type, string.Join(", ", DocumentType.AllEntries.Select(t => t.Code))));
            var pattern = Str(s, "pattern");
            if (pattern.Length > 0 && !pattern.Contains("{seq")) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlSeriesPattern, type, pattern));
        }
        return unitsInFile;
    }

    private static List<string> ValidateCatalog(AppDatabase db, Dictionary<string, object> catalog, List<string> unitsInFile, Result r)
    {
        var serviceCodes = ValidateCatalogRows(db, Seq(catalog, "services"), "services", "service", ServiceFields, unitsInFile, r);
        ValidateCatalogRows(db, Seq(catalog, "items"), "items", "item", ItemFields, unitsInFile, r);
        return serviceCodes;
    }

    private static List<string> ValidateCatalogRows<T>(AppDatabase db, IEnumerable<Dictionary<string, object>> rows, string section, string one, YamlFields<T> fields, List<string> unitsInFile, Result r)
    {
        var codes = new List<string>();
        foreach (var x in rows)
        {
            var code = Str(x, "code").Trim();
            if (code.Length == 0 || Str(x, "name").Trim().Length == 0) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlCatalogCodeName, section, one));
            codes.Add(code);
            fields.Check(x, $"catalog.{section} {code}", r.Errors);
            CheckUnit(db, x, unitsInFile, $"catalog.{section} {code}", r);
        }
        Duplicates(codes, $"catalog.{section}.code", r);
        return codes;
    }

    private static void ValidatePriceLists(AppDatabase db, Dictionary<string, object> root, List<string> serviceCodes, Result r)
    {
        var listNames = new List<string>();

        var tenant = TenantContext.ByCode(db, Str(Map(root, "tenant"), "code").Trim().ToUpperInvariant());
        foreach (var p in Seq(root, "priceLists"))
        {
            var name = Str(p, "name").Trim();
            if (name.Length == 0) r.Errors.Add(App.Translations.MsgTenancyYamlPriceListName);
            listNames.Add(name);
            PriceListFields.Check(p, "priceLists " + name, r.Errors);
            foreach (var i in Seq(p, "items"))
            {
                var sc = Str(i, "service");
                if (!serviceCodes.Contains(sc) && !Scope.Stamped(tenant, db.ServiceSet).Any(s => s.Code == sc)) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlPriceListService, name, sc));
                if (!decimal.TryParse(Str(i, "price", "0"), NumberStyles.Number, CultureInfo.InvariantCulture, out _)) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlPriceNumber, name, sc));
            }
        }
        Duplicates(listNames, "priceLists.name", r);
    }

    private static void ValidateTemplates(Dictionary<string, object> root, Result r)
    {
        var templateKeys = new List<string>();
        foreach (var x in Seq(root, "templates"))
        {
            var type = Str(x, "docType").Trim().ToUpperInvariant();
            if (!TemplateTypes.Contains(type)) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlTemplateType, type, string.Join(", ", TemplateTypes)));
            var l = Str(x, "language", "en").Trim();
            if (l.Length != 2) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlTemplateLanguage, type, l));
            templateKeys.Add(type + "/" + l.ToLowerInvariant());
            foreach (var line in (Str(x, "labels")).Replace("\r", "").Split('\n'))
            {
                var ln = line.Trim();
                if (ln.Length == 0 || ln.StartsWith("#")) continue;
                var key = ln.Contains(':') ? ln.Substring(0, ln.IndexOf(':')).Trim() : "";
                if (key.Length == 0) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlLabelLine, type, l, ln));
                else if (!InvoiceDocument.DefaultLabels.ContainsKey(key)) r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlLabelUnused, type, l, key));
            }
        }
        Duplicates(templateKeys, "templates (docType + language)", r);
    }

    private static void ValidateIntegrations(Dictionary<string, object> root, Result r)
    {
        var partners = new List<string>();
        foreach (var x in Seq(root, "integrations"))
        {
            var p = Str(x, "partner").Trim().ToUpperInvariant();
            partners.Add(p);
            if (!IntegrationPartner.AllEntries.Any(e => e.Code == p)) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlPartner, p, string.Join(", ", IntegrationPartner.AllEntries.Select(e => e.Code))));
            var url = Str(x, "url");
            if (url.Length > 0 && !Uri.TryCreate(url, UriKind.Absolute, out _)) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlUrl, p, url));
            if (BoolOf(x, "enabled", true) && url.Length == 0) r.Warnings.Add(string.Format(App.Translations.MsgTenancyYamlNoUrl, p));
        }
        Duplicates(partners, "integrations.partner", r);
    }

    private static void CheckUnit(AppDatabase db, Dictionary<string, object> x, List<string> unitsInFile, string where, Result r)
    {
        var u = Str(x, "unit").Trim();
        if (u.Length == 0) { r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlUnitRequired, where)); return; }
        if (!unitsInFile.Contains(u, StringComparer.OrdinalIgnoreCase) && UnitBy(db, u) == null) r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlUnitUnknown, where, u));
    }

    private static void Duplicates(List<string> values, string what, Result r)
    {
        foreach (var g in values.Where(v => v.Length > 0).GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            r.Errors.Add(string.Format(App.Translations.MsgTenancyYamlDuplicate, what, g.Key, g.Count()));
    }

    private static YamlFields<T> UnitField<T>(this YamlFields<T> fields, Func<T, UnitOfMeasure> get, Action<T, UnitOfMeasure> set) =>
        fields.With((w, l, x) => w.Line(l, "unit", get(x)?.Symbol ?? ""), (db, m, x) =>
        {
            var u = Str(m, "unit").Length == 0 ? null : UnitBy(db, Str(m, "unit"));
            if (u == null || get(x)?.Id == u.Id) return false;
            set(x, u);
            return true;
        });

    private static YamlFields<T> CurrencyField<T>(this YamlFields<T> fields, Func<T, Currency> get, Action<T, Currency> set) =>
        fields.With((w, l, x) => w.Line(l, "currency", get(x)?.Code ?? ""), (db, m, x) =>
        {
            var cur = Currencies.ByCode(db, Str(m, "currency"));
            if (cur == null || get(x)?.Id == cur.Id) return false;
            set(x, cur);
            return true;
        });

    private static readonly YamlFields<Tenant> TenantFields = new YamlFields<Tenant>()
        .Out("code", t => t.Code)
        .Out("name", t => t.Name)
        .Out("active", t => Bool(t.Active))
        .Out("language", t => Languages.Code(t.DefaultLanguage))
        .Out("currency", t => t.DefaultCurrency?.Code ?? "")
        .With((w, l, t) => w.Text(l, "note", t.Note));

    private static readonly YamlFields<Settings> CompanyFields = new YamlFields<Settings>()
        .Str("name", s => s.Name, (s, v) => s.Name = v)
        .Str("identificationNumber", s => s.IdentificationNumber, (s, v) => s.IdentificationNumber = v)
        .Str("vatIdentificationNumber", s => s.VATIdentificationNumber, (s, v) => s.VATIdentificationNumber = v)
        .Str("street", s => s.Street, (s, v) => s.Street = v)
        .Str("city", s => s.City, (s, v) => s.City = v)
        .Str("postalCode", s => s.PostalCode, (s, v) => s.PostalCode = v)
        .With((w, l, s) => w.Line(l, "country", CountryCode(s.Country)), (db, m, s) =>
        {
            if (Str(m, "country").Length == 0) return false;
            var country = CountryOf(Str(m, "country"));
            if (country == null || s.Country?.Code == country.Code) return false;
            s.Country = country;
            return true;
        })
        .Str("email", s => s.Email, (s, v) => s.Email = v)
        .Str("phone", s => s.PhoneNumber, (s, v) => s.PhoneNumber = v)
        .Bool("birthdayNotifications", s => s.BirthdayNotifications, (s, v) => s.BirthdayNotifications = v, false)
        .Str("smtpServer", s => s.SmtpServer, (s, v) => s.SmtpServer = v.Trim())
        .Long("smtpPort", s => s.SmtpPort, (s, v) => s.SmtpPort = v > 0 ? v : 587)
        .Str("smtpLogin", s => s.SmtpLogin, (s, v) => s.SmtpLogin = v.Trim())
        .Str("smtpEmail", s => s.SmtpEmail, (s, v) => s.SmtpEmail = v.Trim())
        .Bool("aiEnabled", s => s.AiEnabled, (s, v) => s.AiEnabled = v, false)
        .Str("aiGatewayUrl", s => s.AiGatewayUrl, (s, v) => s.AiGatewayUrl = v.Trim())
        .Str("aiGatewayModel", s => s.AiGatewayModel, (s, v) => s.AiGatewayModel = v.Trim())
        .Str("outboundHosts", s => s.OutboundHosts, (s, v) => s.OutboundHosts = v.Trim());

    private static readonly YamlFields<CompanyBankAccount> BankAccountFields = new YamlFields<CompanyBankAccount>()
        .Out("default", a => Bool(a.IsDefault))
        .Out("accountHolder", a => a.AccountHolder)
        .Out("bankName", a => a.BankName)
        .Out("accountPrefix", a => a.AccountPrefix)
        .Out("accountNumber", a => a.AccountNumber)
        .Out("bankCode", a => a.BankCode)
        .Out("iban", a => a.IBAN)
        .Out("bic", a => a.BIC);

    private static readonly YamlFields<InvoicingSettings> InvoicingFields = new YamlFields<InvoicingSettings>()
        .Long("dueDays", i => i.StandardLeadTimesDays, (i, v) => i.StandardLeadTimesDays = v)
        .Long("deliveryDays", i => i.StandardDeliveryTimeDays, (i, v) => i.StandardDeliveryTimeDays = v)
        .Long("requiredDays", i => i.StandardRequiredDays, (i, v) => i.StandardRequiredDays = v)
        .Bool("payVat", i => i.PayVat, (i, v) => i.PayVat = v, true)
        .Bool("autoIssueInvoices", i => i.AutoIssueInvoices, (i, v) => i.AutoIssueInvoices = v, false)
        .Bool("autoSendPartnerOffers", i => i.AutoSendPartnerOffers, (i, v) => i.AutoSendPartnerOffers = v, false)
        .Bool("invoicesOnlyThroughFaktApp", i => i.InvoicesOnlyThroughFaktApp, (i, v) => i.InvoicesOnlyThroughFaktApp = v, false)
        .CurrencyField(i => i.Currency, (i, v) => i.Currency = v)
        .Text("invoiceNote", i => i.InvoiceNote, (i, v) => i.InvoiceNote = v);

    private static readonly YamlFields<UnitOfMeasure> UnitFields = new YamlFields<UnitOfMeasure>()
        .Keep("name", u => u.Name, (u, v) => u.Name = v);

    private static readonly YamlFields<Currency> CurrencyFields = new YamlFields<Currency>()
        .Keep("name", c => c.Name, (c, v) => c.Name = v)
        .Keep("symbol", c => c.Symbol, (c, v) => c.Symbol = v)
        .Out("default", c => Bool(c.IsDefault));

    private static readonly YamlFields<NumberSeries> NumberSeriesFields = new YamlFields<NumberSeries>()
        .Str("prefix", x => x.Prefix, (x, v) => x.Prefix = v)
        .Str("pattern", x => x.Pattern, (x, v) => x.Pattern = v)
        .Bool("yearReset", x => x.YearReset, (x, v) => x.YearReset = v, true)
        .Out("counter", x => x.Counter.ToString(CultureInfo.InvariantCulture));

    private static readonly YamlFields<Service> ServiceFields = new YamlFields<Service>()
        .Str("name", x => x.Name, (x, v) => x.Name = v)
        .Code("type", x => x.Type, (x, v) => x.Type = v, "SERVICE")
        .Code("billingFrequency", x => x.BillingFrequency, (x, v) => x.BillingFrequency = v, "UNKNOWN")
        .Code("taxType", x => x.TaxType, (x, v) => x.TaxType = v, "")
        .UnitField(x => x.UnitOfMeasure, (x, v) => x.UnitOfMeasure = v)
        .Code("delivery", x => x.Delivery, (x, v) => x.Delivery = v, "NONE")
        .Bool("monthlyInvoicing", x => x.MonthlyInvoicing, (x, v) => x.MonthlyInvoicing = v, false)
        .Text("description", x => x.Description, (x, v) => x.Description = v);

    private static readonly YamlFields<Item> ItemFields = new YamlFields<Item>()
        .Str("name", x => x.Name, (x, v) => x.Name = v)
        .Str("ean", x => x.EAN, (x, v) => x.EAN = v)
        .Code("taxType", x => x.TaxType, (x, v) => x.TaxType = v, "")
        .UnitField(x => x.UnitOfMeasure, (x, v) => x.UnitOfMeasure = v)
        .Dec("weight", x => x.Weight, (x, v) => x.Weight = v, "0.###", x => x.Weight)
        .Text("description", x => x.Description, (x, v) => x.Description = v);

    private static readonly YamlFields<CustomerServicePriceList> PriceListFields = new YamlFields<CustomerServicePriceList>()
        .Code("type", p => p.Type, (p, v) => p.Type = v, "")
        .Code("status", p => p.Status, (p, v) => p.Status = v, "")
        .Bool("default", p => p.IsDefault, (p, v) => p.IsDefault = v, false)
        .Dec("discountPercent", p => p.DiscountPercent, (p, v) => p.DiscountPercent = v, "0.##", p => 0m)
        .Date("validFrom", p => p.ValidFrom, (p, v) => p.ValidFrom = v)
        .Date("validTo", p => p.ValidTo, (p, v) => p.ValidTo = v)

        .With((w, l, p) => w.Line(l, "currency", p.Currency?.Code ?? ""), (db, m, p) =>
        {
            if (!m.ContainsKey("currency")) return false;
            var code = Str(m, "currency").Trim();
            var currency = code.Length == 0 ? null : db.CurrencySet.FirstOrDefault(v => v.Code == code);
            return (code.Length == 0 || currency != null) && Apply(() => p.Currency, v => p.Currency = v, currency);
        })
        .Out("origin", p => p.OriginPriceList?.Name ?? "");

    private static readonly YamlFields<CustomerServicePriceListItem> PriceListItemFields = new YamlFields<CustomerServicePriceListItem>()
        .Dec("price", i => i.Price, (i, v) => i.Price = v, "0.####", i => i.Price)
        .Dec("discountPercent", i => i.DiscountPercent, (i, v) => i.DiscountPercent = v, "0.##", i => i.DiscountPercent);

    private static readonly YamlFields<Warehouse> WarehouseFields = new YamlFields<Warehouse>()
        .Str("address", x => x.Address, (x, v) => x.Address = v);

    private static readonly YamlFields<DocumentTemplate> TemplateFields = new YamlFields<DocumentTemplate>()
        .Out("language", x => x.Language)
        .Str("title", x => x.Title, (x, v) => x.Title = v)
        .Text("header", x => x.Header, (x, v) => x.Header = v, block: true)
        .Text("footer", x => x.Footer, (x, v) => x.Footer = v, block: true)
        .Str("emailSubject", x => x.EmailSubject, (x, v) => x.EmailSubject = v)
        .Text("emailBody", x => x.EmailBody, (x, v) => x.EmailBody = v, block: true)
        .Text("labels", x => x.Labels, (x, v) => x.Labels = v, block: true);

    private static readonly YamlFields<TenantIntegration> IntegrationFields = new YamlFields<TenantIntegration>()
        .Out("url", x => x.Url)
        .With((w, l, x) => w.Line(l, "apiKey", string.IsNullOrEmpty(x.ApiKey) ? "" : Mask), (db, m, x) =>
        {
            var key = Str(m, "apiKey");
            return key.Length > 0 && key != Mask && Apply(() => x.ApiKey, v => x.ApiKey = v, key);
        })
        .Str("remoteTenantCode", x => x.RemoteTenantCode, (x, v) => x.RemoteTenantCode = v)
        .Bool("enabled", x => x.Enabled, (x, v) => x.Enabled = v, true)
        .Str("note", x => x.Note, (x, v) => x.Note = v);

    private static UnitOfMeasure UnitBy(AppDatabase db, string symbol) =>
        string.IsNullOrWhiteSpace(symbol) ? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument) ?? db.UnitOfMeasureSet.FirstOrDefault()
            : db.UnitOfMeasureSet.ToList().FirstOrDefault(u => string.Equals(u.Symbol, symbol.Trim(), StringComparison.OrdinalIgnoreCase));

    private static Country CountryOf(string code)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        return Country.AllEntries.FirstOrDefault(x => x.CountryCode == c) ?? Country.AllEntries.FirstOrDefault(x => x.Code == c);
    }

    private static string CountryCode(Country c)
    {
        try { return c == null || c.Code == "UNKNOWN" ? "" : (c.CountryCode ?? ""); } catch (Exception) { return ""; }
    }
    private static bool IsBoolText(object v) => v is string s && IsBool(s);
    private static long LongOf(Dictionary<string, object> m, string key, long fallback) => long.TryParse(Str(m, key), out var v) ? v : fallback;
}
