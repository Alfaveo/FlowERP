namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

public static class Scope
{

    public static IQueryable<T> Of<T>(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<T> set) where T : class, ITenantOwned =>
        Filter(set, TenantContext.Current(db, ctx));

    public static IQueryable<T> Of<T>(AppDatabase db, IQueryable<T> set) where T : class, ITenantOwned =>
        Filter(set, TenantContext.Current(db));

    public static IQueryable<T> OfTenant<T>(AppDatabase db, Tenant tenant, IQueryable<T> set) where T : class, ITenantOwned =>
        Filter(set, tenant);

    public static IQueryable<T> Stamped<T>(Tenant tenant, IQueryable<T> set) where T : class, ITenantOwned =>
        Filter(set, tenant);

    public static IQueryable<T> OwnedBy<T>(Tenant tenant, IQueryable<T> set, Expression<Func<T, Tenant>> tenantOf)
    {
        if (tenant == null)
            return set.Where(x => false);
        var body = Expression.Equal(tenantOf.Body, Expression.Field(Expression.Constant(new Captured { Tenant = tenant }), nameof(Captured.Tenant)));
        return set.Where(Expression.Lambda<Func<T, bool>>(body, tenantOf.Parameters));
    }

    private sealed class Captured
    {
        public Tenant Tenant;
    }

    private static IQueryable<T> Filter<T>(IQueryable<T> set, Tenant tenant) where T : class, ITenantOwned
    {
        if (tenant == null)
            return set.Where(x => false);
        var x = Expression.Parameter(typeof(T), "x");
        var property = Expression.Property(x, typeof(T).GetProperty(nameof(ITenantOwned.Tenant)));
        var captured = Expression.Field(Expression.Constant(new Captured { Tenant = tenant }), nameof(Captured.Tenant));
        var body = Expression.Equal(property, captured);
        return set.Where(Expression.Lambda<Func<T, bool>>(body, x));
    }

    public static IQueryable<T> Writable<T>(AppDatabase db, IQueryable<T> set) where T : class, ITenantOwned =>
        Filter(set, TenantContext.Current(db));

    public static bool CanWrite(AppDatabase db, ITenantOwned record)
    {
        if (record == null)
            return true;
        return Belongs(db, record, TenantContext.Current(db));
    }

    public static IQueryable<Customer> Customers(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Customer> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(c => false) : set.Where(c => c.Company.Tenant == t);
    }

    public static IQueryable<Supplier> Suppliers(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Supplier> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(s => false) : set.Where(s => s.Company.Tenant == t);
    }

    public static IQueryable<StockIssue> StockIssues(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<StockIssue> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(x => false) : set.Where(x => x.Order != null && x.Order.Tenant == t);
    }

    public static IQueryable<StockReceipt> StockReceipts(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<StockReceipt> set)
    {
        var t = TenantContext.Current(db, ctx);
        if (t == null) return set.Where(x => false);
        return set.Where(x => x.Supplier != null && x.Supplier.Company.Tenant == t
            && (x.Purchase == null || x.Purchase.Tenant == t)
            && (x.ProductionRequest == null || x.ProductionRequest.Tenant == t));
    }

    public static IQueryable<StockReceiptItem> StockReceiptItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<StockReceiptItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        if (t == null) return set.Where(x => false);
        return set.Where(x => x.StockReceipt.Supplier != null && x.StockReceipt.Supplier.Company.Tenant == t
            && (x.StockReceipt.Purchase == null || x.StockReceipt.Purchase.Tenant == t)
            && (x.StockReceipt.ProductionRequest == null || x.StockReceipt.ProductionRequest.Tenant == t));
    }

    public static IQueryable<InventoryItem> InventoryItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<InventoryItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(x => false) : set.Where(x => x.Item.Tenant == t && x.Warehouse.Tenant == t);
    }

    public static IQueryable<BillOfMaterialsInput> BillOfMaterialsInputs(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<BillOfMaterialsInput> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(x => false) : set.Where(x => x.BillOfMaterials.Tenant == t);
    }

    public static IQueryable<BillOfMaterialsOutput> BillOfMaterialsOutputs(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<BillOfMaterialsOutput> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(x => false) : set.Where(x => x.BillOfMaterials.Tenant == t);
    }

    public static IQueryable<QueueReservation> QueueReservations(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<QueueReservation> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(r => false) : set.Where(r => r.StockIssue.Order != null && r.StockIssue.Order.Tenant == t);
    }

    public static IQueryable<QueueReservationItem> QueueItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<QueueReservationItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.Reservation.StockIssue.Order != null && i.Reservation.StockIssue.Order.Tenant == t);
    }

    public static IQueryable<Contact> Contacts(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Contact> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(c => false) : set.Where(c => c.Company.Tenant == t);
    }

    public static IQueryable<Contact> Contacts(AppDatabase db, IQueryable<Contact> set)
    {
        var t = TenantContext.Current(db);
        return t == null ? set.Where(c => false) : set.Where(c => c.Company.Tenant == t);
    }

    public static IQueryable<Contact> Contacts(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Contact> set, Communication communication)
    {
        var scoped = Contacts(db, ctx, set);
        var current = communication?.Contact;
        var company = communication == null ? null
            : communication.Customer != null ? Own(db, ctx, communication.Customer)?.Company : Own(db, ctx, communication.Supplier)?.Company;
        return company == null ? scoped.Where(c => c == current) : scoped.Where(c => c == current || c.Company == company);
    }

    public static IQueryable<Communication> Communications(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Communication> set)
    {
        var t = TenantContext.Current(db, ctx);
        if (t == null) return set.Where(c => false);
        return set.Where(c => (c.Customer != null && c.Customer.Company.Tenant == t)
            || (c.Supplier != null && c.Supplier.Company.Tenant == t));
    }

    public static IQueryable<Attachment> Attachments(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Attachment> set)
    {
        var t = TenantContext.Current(db, ctx);
        if (t == null) return set.Where(a => false);
        return set.Where(a => (a.Company != null || a.Item != null)
            && (a.Company == null || a.Company.Tenant == t)
            && (a.Item == null || a.Item.Tenant == t));
    }

    public static IQueryable<ActivityRule> ActivityRules(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<ActivityRule> set)
    {
        var t = TenantContext.Current(db, ctx);
        if (t == null) return set.Where(r => false);
        return set.Where(r => r.Template.Process != null
            ? r.Template.Process.Tenant == t
            : r.Tenant == t);
    }

    public static IQueryable<PriceListItem> UnifiedPriceListItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<PriceListItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.PriceList.Tenant == t);
    }

    public static IQueryable<CustomerPriceListLink> CustomerPriceListLinks(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<CustomerPriceListLink> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(l => false) : set.Where(l => l.Customer.Company.Tenant == t && l.PriceList.Tenant == t);
    }

    public static IQueryable<CustomerItemPriceListItem> PriceListItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<CustomerItemPriceListItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.PriceList.Tenant == t);
    }

    public static IQueryable<CustomerServicePriceListItem> ServicePriceListItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<CustomerServicePriceListItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.PriceList.Tenant == t);
    }

    public static IQueryable<SupplierPriceListItem> SupplierPriceListItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<SupplierPriceListItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.PriceList.Tenant == t);
    }

    public static IQueryable<SalesEnquiryItem> EnquiryItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<SalesEnquiryItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.Enquiry.Tenant == t);
    }

    public static IQueryable<SalesOfferItem> OfferItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<SalesOfferItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.Offer.Tenant == t);
    }

    public static IQueryable<SalesOrderItem> OrderItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<SalesOrderItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.Order.Tenant == t);
    }

    public static IQueryable<OutgoingInvoiceItem> InvoiceItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<OutgoingInvoiceItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.Invoice.Tenant == t);
    }

    public static IQueryable<IncomingInvoiceItem> IncomingInvoiceItems(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<IncomingInvoiceItem> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(i => false) : set.Where(i => i.Invoice.Tenant == t);
    }

    public static IQueryable<SaleInvoiceBridge> InvoiceBridges(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<SaleInvoiceBridge> set)
    {
        var t = TenantContext.Current(db, ctx);
        return t == null ? set.Where(b => false) : set.Where(b => b.OutgoingInvoice.Tenant == t && b.Sale.Tenant == t);
    }

    public static IQueryable<CompanyBankAccount> BankAccounts(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<CompanyBankAccount> set)
    {
        var settings = TenantSettings.Of(db, ctx);
        if (settings == null) return set.Where(a => false);
        var id = settings.Id;
        return set.Where(a => a.Settings.Id == id);
    }

    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx, CompanyBankAccount account)
    {
        if (account == null)
            return true;
        var settings = TenantSettings.Of(db, ctx);
        return settings != null && account.Settings != null && account.Settings.Id == settings.Id;
    }

    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx, ITenantOwned record) =>
        record == null || Belongs(db, record, TenantContext.Current(db, ctx));

    public static bool CanRead(AppDatabase db, ITenantOwned record) =>
        record == null || Belongs(db, record, TenantContext.Current(db));

    public static bool Belongs(AppDatabase db, ITenantOwned record, Tenant tenant)
    {
        if (record == null)
            return true;
        if (tenant == null || record.Tenant == null)
            return false;
        return record.Tenant.Id == tenant.Id;
    }

    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx, Attachment attachment)
    {
        if (attachment == null)
            return true;
        var t = TenantContext.Current(db, ctx);
        if (t == null || (attachment.Company == null && attachment.Item == null))
            return false;
        return (attachment.Company == null || Belongs(db, attachment.Company, t)) && (attachment.Item == null || Belongs(db, attachment.Item, t));
    }

    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx, Communication communication)
    {
        if (communication == null)
            return true;
        var t = TenantContext.Current(db, ctx);
        if (t == null)
            return false;
        var customer = communication.Customer?.Company;
        var supplier = communication.Supplier?.Company;
        return (customer != null && TenantContext.Same(customer.Tenant, t))
            || (supplier != null && TenantContext.Same(supplier.Tenant, t));
    }

    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx, StockReceipt receipt)
    {
        if (receipt == null)
            return true;
        var t = TenantContext.Current(db, ctx);
        if (t == null || receipt.Supplier?.Company == null)
            return false;
        return CanView(db, ctx, receipt.Supplier.Company) && CanView(db, ctx, receipt.Purchase) && CanView(db, ctx, receipt.ProductionRequest);
    }

    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx, ActivityRule rule) =>
        rule?.Template?.Process != null ? CanView(db, ctx, rule.Template.Process) : CanView(db, ctx, (ITenantOwned)rule);

    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx, SaleBuilder builder) =>
        CanView(db, ctx, (ITenantOwned)builder) && (builder?.Customer == null || CanView(db, ctx, builder.Customer.Company));

    public static IReadOnlyList<Tenant> MemberTenants(AppDatabase db, IBusinessContext<UserProfile> ctx) => TenantContext.Mine(db, ctx);

    public static IQueryable<Activity> MemberActivities(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<Activity> set)
    {
        var tenants = MemberTenants(db, ctx).Where(t => t != null).ToList();
        if (tenants.Count == 0)
            return set.Where(a => false);
        var x = Expression.Parameter(typeof(Activity), "x");
        var property = Expression.Property(x, typeof(Activity).GetProperty(nameof(ITenantOwned.Tenant)));
        Expression body = null;
        foreach (var tenant in tenants)
        {
            var same = Expression.Equal(property, Expression.Field(Expression.Constant(new Captured { Tenant = tenant }), nameof(Captured.Tenant)));
            body = body == null ? same : Expression.OrElse(body, same);
        }
        return set.Where(Expression.Lambda<Func<Activity, bool>>(body, x));
    }

    public static Tenant TenantOf(AppDatabase db, Activity activity) => activity?.Tenant;

    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        if (activity == null)
            return true;
        TenantContext.Bind(db, ctx);
        var user = TenantContext.UserOf(ctx);
        if (user == null)
            return false;
        if (TenantContext.IsTechnical(user))
            return Belongs(db, activity, TenantContext.Current(db, ctx));
        var tenant = TenantOf(db, activity);
        return tenant != null && TenantContext.Membership(db, ctx, tenant) != null;
    }

    public static bool Belongs(AppDatabase db, IBusinessContext<UserProfile> ctx, params object[] records)
    {
        if (records == null)
            return true;
        if (TenantContext.UserOf(ctx) == null)
            return false;
        var tenant = TenantContext.Current(db, ctx);
        return tenant != null && records.All(r => BelongsTo(db, r, tenant));
    }

    public static T Own<T>(AppDatabase db, IBusinessContext<UserProfile> ctx, T record) where T : class =>
        record != null && Belongs(db, ctx, new object[] { record }) ? record : null;

    public static TValue Own<T, TValue>(AppDatabase db, IBusinessContext<UserProfile> ctx, T record, Func<T, TValue> read) where T : class
    {
        var own = Own(db, ctx, record);
        return own == null ? default : read(own);
    }

    public static T Intact<T>(AppDatabase db, IBusinessContext<UserProfile> ctx, T record) where T : class
    {
        if (record == null)
            return null;
        if (TenantContext.UserOf(ctx) == null)
            return null;
        var tenant = TenantContext.Current(db, ctx);
        if (tenant == null || (record is ITenantOwned owned && !Belongs(db, owned, tenant)))
            return null;
        return KeepsReferences(db, record, tenant) ? record : null;
    }

    public static bool CanChange(AppDatabase db, IBusinessContext<UserProfile> ctx, params object[] records) =>
        records == null || Belongs(db, ctx, records);

    public static bool CanSave(AppDatabase db, IBusinessContext<UserProfile> ctx, ITenantOwned record, params Permission[] anyOf) =>
        Stamped(db, ctx, record) && CanChange(db, ctx, record) && KeepsTenantCode(record) && MayWrite(db, ctx, record, anyOf)
        && KeepsReferences(db, record, record?.Tenant);

    private static bool Stamped(AppDatabase db, IBusinessContext<UserProfile> ctx, ITenantOwned record)
    {
        if (record != null && record.Tenant == null)
            TenantContext.StampTenant(record, db, ctx);
        return true;
    }

    public static bool KeepsReferences(AppDatabase db, object record, Tenant tenant)
    {
        if (record == null)
            return true;
        if (tenant == null)
            return false;
        foreach (var p in record.GetType().GetProperties())
        {
            if (!p.CanRead || p.GetIndexParameters().Length > 0 || !IsTenantData(p.PropertyType))
                continue;
            var value = p.GetValue(record);
            if (value == null || BelongsTo(db, value, tenant))
                continue;
            var id = IdOf(value);
            if (id == null || StoredReference(db, record, p) != id)
            {
                App.Log.Warning($"[Tenancy] {record.GetType().Name}.{p.Name} of tenant {tenant.Code} set to a record of another tenant: refused.");
                return false;
            }
        }
        return true;
    }

    public static bool MayReference(AppDatabase db, object target, Tenant tenant)
    {
        if (target == null || !IsTenantData(target.GetType()))
            return true;
        if (tenant == null)
            return target is DefaultActivity template && template.Process == null;
        return BelongsTo(db, target, tenant);
    }

    public static bool KeepsLinks(AppDatabase db, object record, params string[] links)
    {
        if (record == null || links == null)
            return true;
        foreach (var name in links)
        {
            var p = record.GetType().GetProperty(name);
            if (p == null)
            {
                App.Log.Error($"[Scope] KeepsLinks: {record.GetType().Name} has no reference {name}: refused.");
                return false;
            }
            var now = IdOf(p.GetValue(record));
            if (now != StoredReference(db, record, p) && !SetInThisSave(record, name, now))
            {
                App.Log.Warning($"[Scope] {record.GetType().Name}.{name} is a link the processes set: a save does not change it.");
                return false;
            }
        }
        return true;
    }

    public static bool Changes(AppDatabase db, object record, string link)
    {
        if (record == null)
            return false;
        var p = record.GetType().GetProperty(link ?? "");
        if (p == null)
        {
            App.Log.Error($"[Scope] Changes: {record.GetType().Name} has no reference {link}.");
            return true;
        }
        var now = IdOf(p.GetValue(record));
        return now != StoredReference(db, record, p) && !SetInThisSave(record, link, now);
    }

    public static bool HoldsStored(AppDatabase db, object record, string name)
    {
        var p = record?.GetType().GetProperty(name);
        if (p == null)
            return false;
        return IdOf(p.GetValue(record)) == StoredReference(db, record, p);
    }

    public static void SetByProcess(object record, string link)
    {
        var p = record?.GetType().GetProperty(link);
        if (p == null)
        {
            if (record != null) App.Log.Error($"[Scope] SetByProcess: {record.GetType().Name} has no reference {link}.");
            return;
        }
        var marks = SetByProcesses.GetOrCreateValue(record);
        lock (marks) marks[link] = IdOf(p.GetValue(record));
    }

    private static bool SetInThisSave(object record, string link, Guid? now)
    {
        if (!SetByProcesses.TryGetValue(record, out var marks))
            return false;
        lock (marks) return marks.TryGetValue(link, out var set) && set == now;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Dictionary<string, Guid?>> SetByProcesses =
        new System.Runtime.CompilerServices.ConditionalWeakTable<object, Dictionary<string, Guid?>>();

    private static readonly HashSet<Type> TenantDataWithoutTenant = new HashSet<Type>
    {
        typeof(Customer), typeof(Supplier), typeof(Contact), typeof(TemporaryCompany), typeof(DefaultActivity), typeof(CompanyBankAccount),
        typeof(OutgoingInvoiceItem), typeof(CreditNoteItem), typeof(IncomingInvoiceItem), typeof(SalesEnquiryItem), typeof(SalesOfferItem),
        typeof(SalesOrderItem), typeof(SalesDeliveryNoteItem), typeof(PurchaseEnquiryItem), typeof(PurchaseOfferItem), typeof(PurchaseOrderItem),
        typeof(PurchaseDeliveryNoteItem), typeof(PriceListItem), typeof(CustomerPriceListLink), typeof(CustomerItemPriceListItem), typeof(CustomerServicePriceListItem), typeof(SupplierPriceListItem),
        typeof(InventoryItem), typeof(StockIssue), typeof(StockIssueItem), typeof(StockReceipt), typeof(StockReceiptItem), typeof(StockTransferItem),
        typeof(BillOfMaterialsInput), typeof(BillOfMaterialsOutput), typeof(ProductionOrderItem), typeof(QueueReservation), typeof(QueueReservationItem),
    };

    private static bool IsTenantData(Type type) => typeof(ITenantOwned).IsAssignableFrom(type) || TenantDataWithoutTenant.Contains(type);

    private static Guid? IdOf(object record) => record?.GetType().GetProperty("Id")?.GetValue(record) as Guid?;

    private static Guid? StoredReference(AppDatabase db, object record, System.Reflection.PropertyInfo p)
    {
        var id = IdOf(record);
        var type = record.GetType();
        var set = db.GetType().GetProperty(type.Name + "Set")?.GetValue(db);
        if (id == null || id == Guid.Empty || set == null)
            return null;
        var e = Expression.Parameter(type, "e");
        var where = Expression.Lambda(typeof(Func<,>).MakeGenericType(type, typeof(bool)), Expression.Equal(Expression.Property(e, "Id"), Expression.Constant(id.Value)), e);
        var nav = Expression.Property(e, p.Name);
        var refId = Expression.Condition(Expression.Equal(nav, Expression.Constant(null, nav.Type)), Expression.Constant(null, typeof(Guid?)),
            Expression.Convert(Expression.Property(nav, "Id"), typeof(Guid?)));
        var select = Expression.Lambda(typeof(Func<,>).MakeGenericType(type, typeof(Guid?)), refId, e);
        var stored = (List<Guid?>)typeof(Scope).GetMethod(nameof(Project), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .MakeGenericMethod(type).Invoke(null, new[] { set, where, select });
        return stored.Count == 0 ? null : stored[0];
    }

    private static List<Guid?> Project<T>(IQueryable<T> set, Expression<Func<T, bool>> where, Expression<Func<T, Guid?>> select) =>
        set.Where(where).Select(select).Take(1).ToList();

    public static bool CanSave(AppDatabase db, IBusinessContext<UserProfile> ctx, ActivityRule rule, params Permission[] anyOf)
    {
        if (!(Stamped(db, ctx, rule) && ProcessUi.CanChangeRule(db, ctx, rule) && CanDelete(db, ctx, rule, anyOf) && KeepsTenantCode(rule)
              && KeepsReferences(db, rule, rule?.Template?.Process != null ? rule.Template.Process.Tenant : rule?.Tenant)
              && KeepsRuleTenant(db, rule)))
            return false;
        if (rule == null || rule.Id == Guid.Empty)
            return true;
        var id = rule.Id;
        var stored = db.ActivityRuleSet.Where(r => r.Id == id)
            .Select(r => new { HasTemplate = r.Template != null, r.Template.Process, r.Tenant }).FirstOrDefault();
        return stored == null || !stored.HasTemplate || MayDeleteRule(db, ctx, stored.Process, stored.Tenant, anyOf);
    }

    private static bool KeepsRuleTenant(AppDatabase db, ActivityRule rule)
    {
        if (rule?.Tenant == null || rule.Template?.Process == null)
            return true;
        var process = rule.Template.Process.Tenant;
        if (process != null && rule.Tenant.Id == process.Id)
            return true;
        var id = rule.Id;
        var own = rule.Tenant.Id;
        return id != Guid.Empty && db.ActivityRuleSet.Any(r => r.Id == id && r.Tenant != null && r.Tenant.Id == own);
    }

    public static bool CanSaveTemplate(AppDatabase db, IBusinessContext<UserProfile> ctx, DefaultActivity template)
    {
        if (template == null)
            return true;
        if (!ProcessUi.CanChangeTemplate(db, ctx, template))
            return false;
        var id = template.Id;
        var stored = id == Guid.Empty ? null : db.DefaultActivitySet.Where(t => t.Id == id).Select(t => t.Process).FirstOrDefault();
        foreach (var process in new[] { template.Process, stored })
            if (process != null && !(CanChange(db, ctx, process) && MayWrite(db, ctx, process, Permission.TenantManage)))
                return false;
        return true;
    }

    public static bool CanDelete(AppDatabase db, IBusinessContext<UserProfile> ctx, ITenantOwned record, params Permission[] anyOf) =>
        CanChange(db, ctx, record) && MayWrite(db, ctx, record, anyOf);

    public static bool CanSave(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        if (activity == null)
            return true;
        Stamped(db, ctx, activity);
        if (!CanView(db, ctx, activity) || !KeepsTenantCode(activity) || !MayWriteIn(db, ctx, activity))
            return false;
        var stored = Stored(db, activity);
        if (stored.Exists && stored.TenantId != activity.Tenant?.Id)
            return false;
        var tenant = TenantOf(db, activity);
        return tenant != null && new ITenantOwned[] { activity.Sale, activity.Company, activity.SalesOrder, activity.SalesOffer, activity.OutgoingInvoice,
                activity.IncomingInvoice, activity.SalesSubscription, activity.Purchase, activity.FinancePlan, activity.PreviousActivity }
            .All(r => r == null || Belongs(db, r, tenant))
            && KeepsReferences(db, activity, tenant)
            && KeepsOwner(db, activity, tenant);
    }

    public static bool KeepsOwner(AppDatabase db, Activity activity, Tenant tenant)
    {
        if (activity == null)
            return true;
        if (!TryOwnerOf(activity, out var owner))
        {
            App.Log.Warning($"[Tenancy] Activity.Owner of tenant {tenant?.Code} set to a user the runtime cannot read: refused.");
            return false;
        }
        if (owner == null || IsMember(db, owner, tenant))
            return true;
        if (StoredOwner(db, activity) == owner.Id)
            return true;
        App.Log.Warning($"[Tenancy] Activity.Owner of tenant {tenant?.Code} set to a person who is no active member there: refused.");
        return false;
    }

    private static bool TryOwnerOf(Activity activity, out BusinessUser<UserProfile> owner)
    {
        try { owner = activity.Owner; return true; }
        catch (Exception) { owner = null; return false; }
    }

    private static Guid? StoredOwner(AppDatabase db, Activity activity)
    {
        var id = activity.Id;
        return id == Guid.Empty ? null
            : db.ActivitySet.Where(a => a.Id == id).Select(a => a.Owner == null ? (Guid?)null : a.Owner.Id).FirstOrDefault();
    }

    public static OwnerOptions ActivityOwnerOptions(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity) =>
        new OwnerOptions(ActivityOwners(db, ctx, activity));

    public static OwnerOptions AssignableUsers(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (TenancyUi.IsDeveloper(ctx))
            return new OwnerOptions(People().OrderBy(u => u.Name).ToList());
        var tenantIds = TenantContext.Mine(db, ctx).Where(t => t != null).Select(t => t.Id).ToList();
        if (tenantIds.Count == 0)
            return new OwnerOptions(new List<BusinessUser<UserProfile>>());
        var userIds = new HashSet<Guid>(db.TenantMembershipSet
            .Where(m => tenantIds.Contains(m.Tenant.Id))
            .ToList()
            .Select(m => m.User?.Id)
            .Where(u => u != null)
            .Select(u => u.Value));
        return new OwnerOptions(People().Where(u => userIds.Contains(u.Id)).OrderBy(u => u.Name).ToList());
    }

    public sealed class OwnerOptions : IEnumerable<BusinessUser<UserProfile>>, IEnumerable<BusinessUser>
    {
        private readonly List<BusinessUser<UserProfile>> users;
        public OwnerOptions(List<BusinessUser<UserProfile>> users) => this.users = users;
        public IEnumerator<BusinessUser<UserProfile>> GetEnumerator() => users.GetEnumerator();
        IEnumerator<BusinessUser> IEnumerable<BusinessUser>.GetEnumerator() => users.Select(u => u.User).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public static List<BusinessUser<UserProfile>> ActivityOwners(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        var tenant = activity == null || (activity.Tenant == null && !Stored(db, activity).Exists)
            ? TenantContext.Current(db, ctx)
            : TenantOf(db, activity);
        if (tenant == null || TenantContext.Membership(db, ctx, tenant) == null)
            return new List<BusinessUser<UserProfile>>();
        var members = Members(db, tenant);
        var stored = activity == null ? null : StoredOwner(db, activity);
        if (stored != null && !members.Any(u => u.Id == stored.Value))
        {
            var holder = App.Security.Users.ToList().FirstOrDefault(u => u.Id == stored.Value);
            if (holder != null)
                members.Add(holder);
        }
        return members;
    }

    public static List<BusinessUser<UserProfile>> Members(AppDatabase db, Tenant tenant)
    {
        if (tenant == null || !tenant.Active)
            return new List<BusinessUser<UserProfile>>();
        var id = tenant.Id;
        var ids = new HashSet<Guid>(db.TenantMembershipSet.Where(m => m.Tenant.Id == id && m.Active).ToList()
            .Select(m => m.User?.Id).Where(u => u != null).Select(u => u.Value));
        return People().Where(u => ids.Contains(u.Id)).OrderBy(u => u.Name).ToList();
    }

    public static bool IsMember(AppDatabase db, BusinessUser<UserProfile> user, Tenant tenant)
    {
        if (user == null || tenant == null || !tenant.Active || !IsPerson(user))
            return false;
        var id = tenant.Id;
        return db.TenantMembershipSet.Any(m => m.User == user && m.Tenant.Id == id && m.Active);
    }

    private static IEnumerable<BusinessUser<UserProfile>> People() => App.Security.Users.ToList().Where(IsPerson);

    public static bool IsPerson(BusinessUser<UserProfile> user)
    {
        try { return user != null && user.Type == BusinessUserType.RegularUser && user.IsActive; }
        catch (Exception) { return false; }
    }

    public static bool CanDelete(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity) => CanView(db, ctx, activity) && MayWriteIn(db, ctx, activity);

    public static IQueryable<T> OfActivity<T>(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, IQueryable<T> set) where T : class, ITenantOwned
    {
        if (activity == null || (activity.Tenant == null && !Stored(db, activity).Exists))
            return Of(db, ctx, set);
        var tenant = TenantOf(db, activity);
        if (tenant == null || TenantContext.Membership(db, ctx, tenant) == null)
            return set.Where(x => false);
        return Filter(set, tenant);
    }

    private static (bool Exists, Guid? TenantId) Stored(AppDatabase db, Activity activity)
    {
        var id = activity.Id;
        if (id == Guid.Empty)
            return (false, null);
        var rows = db.ActivitySet.Where(a => a.Id == id).Select(a => new { TenantId = a.Tenant == null ? (Guid?)null : a.Tenant.Id }).Take(1).ToList();
        return rows.Count == 0 ? (false, null) : (true, rows[0].TenantId);
    }

    public static bool CanDelete(AppDatabase db, IBusinessContext<UserProfile> ctx, ActivityRule rule, params Permission[] anyOf) =>
        rule?.Template == null ? CanChange(db, ctx, rule) && MayConfigure(db, ctx, rule, anyOf) : MayDeleteRule(db, ctx, rule.Template.Process, rule.Tenant, anyOf);

    private static bool MayConfigure(AppDatabase db, IBusinessContext<UserProfile> ctx, object record, Permission[] anyOf) =>
        MayWrite(db, ctx, record, anyOf) || (anyOf != null && anyOf.Contains(Permission.TenantManage) && Access.Can(ctx, db, Permission.TenantManage));

    private static bool MayDeleteRule(AppDatabase db, IBusinessContext<UserProfile> ctx, Process process, Tenant company, Permission[] anyOf) =>
        company != null && DeletesRules(db, ctx, process, anyOf) && (process != null || company.Id == TenantContext.CurrentId(db, ctx));

    public static bool DeletesRules(AppDatabase db, IBusinessContext<UserProfile> ctx, Process process, params Permission[] anyOf)
    {
        if (process != null)
            return CanChange(db, ctx, process) && MayConfigure(db, ctx, process, anyOf);
        return TenantContext.UserOf(ctx) != null && TenantContext.Current(db, ctx) != null && MayConfigure(db, ctx, null, anyOf);
    }

    public static bool MayWrite(AppDatabase db, IBusinessContext<UserProfile> ctx, object record, params Permission[] anyOf) =>
        Access.CanWrite(ctx, db) && (anyOf == null || anyOf.Length == 0 || anyOf.Any(p => Access.Can(ctx, db, p)));

    public static bool MayWriteIn(AppDatabase db, IBusinessContext<UserProfile> ctx, ITenantOwned record) =>
        record != null && Access.CanWriteIn(ctx, db, record.Tenant);

    public static bool CanChangeLine(AppDatabase db, IBusinessContext<UserProfile> ctx, ITenantOwned document, params Permission[] anyOf) =>
        document != null && CanChange(db, ctx, document) && MayWrite(db, ctx, document, anyOf);

    public static bool KeepsTenantCode(ITenantOwned record) =>
        record == null || (record.TenantCode ?? "") == (record.Tenant?.Code ?? "");

    private static bool BelongsTo(AppDatabase db, object record, Tenant tenant)
    {
        switch (record)
        {
            case null:
                return true;
            case ITenantOwned owned:
                return Belongs(db, owned, tenant);
            case Customer customer:
                return OwnedBy(db, customer.Company, tenant);
            case Supplier supplier:
                return OwnedBy(db, supplier.Company, tenant);
            case Contact contact:
                return OwnedBy(db, contact.Company, tenant);
            case TemporaryCompany found:
                return OwnedBy(db, found.Company, tenant);
            case OutgoingInvoiceItem line:
                return OwnedBy(db, line.Invoice, tenant);
            case IncomingInvoiceItem line:
                return OwnedBy(db, line.Invoice, tenant);
            case SalesOrderItem line:
                return OwnedBy(db, line.Order, tenant);
            case SalesOfferItem line:
                return OwnedBy(db, line.Offer, tenant);
            case SalesEnquiryItem line:
                return OwnedBy(db, line.Enquiry, tenant);
            case SalesDeliveryNoteItem line:
                return OwnedBy(db, line.DeliveryNote, tenant);
            case PurchaseEnquiryItem line:
                return OwnedBy(db, line.Enquiry, tenant);
            case PurchaseOfferItem line:
                return OwnedBy(db, line.PurchaseOffer, tenant);
            case PurchaseOrderItem line:
                return OwnedBy(db, line.Order, tenant);
            case PurchaseDeliveryNoteItem line:
                return OwnedBy(db, line.DeliveryNote, tenant);
            case CreditNoteItem line:
                return OwnedBy(db, line.CreditNote, tenant);
            case PriceListItem price:
                return OwnedBy(db, price.PriceList, tenant);
            case CustomerPriceListLink link:
                return BelongsTo(db, link.Customer, tenant);
            case CustomerItemPriceListItem price:
                return OwnedBy(db, price.PriceList, tenant);
            case CustomerServicePriceListItem price:
                return OwnedBy(db, price.PriceList, tenant);
            case SupplierPriceListItem price:
                return OwnedBy(db, price.PriceList, tenant);
            case InventoryItem stock:
                return OwnedBy(db, stock.Item, tenant) && OwnedBy(db, stock.Warehouse, tenant);
            case StockTransferItem line:
                return OwnedBy(db, line.StockTransfer, tenant);
            case BillOfMaterialsInput line:
                return OwnedBy(db, line.BillOfMaterials, tenant);
            case BillOfMaterialsOutput line:
                return OwnedBy(db, line.BillOfMaterials, tenant);
            case ProductionOrderItem line:
                return OwnedBy(db, line.Order, tenant);
            case StockIssue issue:
                return OwnedBy(db, issue.Order, tenant);
            case StockIssueItem line:
                return OwnedBy(db, line.StockIssue?.Order, tenant);
            case StockReceipt receipt:
                return OwnedBy(db, receipt.Supplier?.Company, tenant)
                    && (receipt.Purchase == null || Belongs(db, receipt.Purchase, tenant))
                    && (receipt.ProductionRequest == null || Belongs(db, receipt.ProductionRequest, tenant));
            case StockReceiptItem line:
                return OwnedBy(db, line.StockReceipt, tenant);
            case QueueReservation reservation:
                return OwnedBy(db, reservation.StockIssue, tenant);
            case QueueReservationItem line:
                return OwnedBy(db, line.Reservation, tenant);
            case DefaultActivity template:
                return template.Process == null || BelongsTo(db, template.Process, tenant);
            case Settings settings:
                return IsSettingsOf(settings, tenant);
            case CompanyBankAccount account:
                return account.Settings != null && IsSettingsOf(account.Settings, tenant);
            case TenantIntegration integration:
                return TenantContext.Same(integration.Tenant, tenant);
            case System.Collections.IEnumerable many when !(record is string):
                foreach (var one in many)
                    if (!BelongsTo(db, one, tenant))
                        return false;
                return true;
            default:
                App.Log.Error($"[Tenancy] Scope.Belongs does not know {record.GetType().Name}: refused.");
                return false;
        }
    }

    private static bool OwnedBy(AppDatabase db, object owner, Tenant tenant) =>
        owner != null && BelongsTo(db, owner, tenant);

    private static bool IsSettingsOf(Settings settings, Tenant tenant) =>
        tenant?.Settings != null && settings != null && tenant.Settings.Id == settings.Id;
}
