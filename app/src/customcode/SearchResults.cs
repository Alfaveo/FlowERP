namespace FlowERP;

using System;
using System.Linq;

public sealed class SearchResults
{
    public sealed class Group<T>
    {
        private readonly Lazy<IQueryable<T>> rows;
        private readonly Lazy<int> count;

        internal Group(IQueryable<T> set, Func<bool> allowed, Func<IQueryable<T>> query)
        {
            var enabled = new Lazy<bool>(allowed);
            rows = new(() => enabled.Value ? query() : set.Where(x => false));
            count = new(() => enabled.Value ? Rows.Count() : 0);
        }

        public IQueryable<T> Rows => rows.Value;
        public int Count => count.Value;
        public string Label(string title) => $"{title} ({Count})";
    }

    public Group<Company> Companies { get; }
    public Group<Contact> Contacts { get; }
    public Group<Person> Persons { get; }
    public Group<Sale> Sales { get; }
    public Group<Purchase> Purchases { get; }
    public Group<OutgoingInvoice> Issued { get; }
    public Group<IncomingInvoice> Received { get; }
    public Group<SalesOffer> Offers { get; }
    public Group<SalesOrder> Orders { get; }
    public Group<SalesSubscription> Subscriptions { get; }
    public Group<Activity> Activities { get; }
    public Group<Service> Services { get; }
    public Group<Item> Goods { get; }

    public int Total => Companies.Count + Contacts.Count + Persons.Count + Sales.Count + Purchases.Count
        + Issued.Count + Received.Count + Offers.Count + Orders.Count + Subscriptions.Count
        + Activities.Count + Services.Count + Goods.Count;

    public static bool Ready(string text) => (text ?? "").Trim().Length >= 2;

    public static SearchResults For(AppDatabase db, IBusinessContext<UserProfile> ctx, string text)
    {
        var key = (text ?? "").Trim().ToLowerInvariant();
        return FinanceQuery.Cached(db, $"search:{TenantContext.CurrentId(db, ctx)}:{ctx.User?.Id}:{key}",
            () => new SearchResults(db, ctx, key));
    }

    private SearchResults(AppDatabase db, IBusinessContext<UserProfile> ctx, string key)
    {

        bool Can(Permission permission) => Access.Can(ctx, db, permission);
        bool SalesAccess() => Can(Permission.SalesView);
        bool Directory() => SalesAccess() || Can(Permission.PurchasingView) || Can(Permission.InvoicingView);
        Group<T> Find<T>(IQueryable<T> set, Func<bool> canRead, Func<IQueryable<T>> query) =>
            new(set, () => Ready(key) && canRead(), query);

        Companies = Find(db.CompanySet, Directory, () => Scope.Of(db, ctx, db.CompanySet).Where(x =>
            x.Name.ToLower().Contains(key) || x.IdentificationNumber.Contains(key) || x.VATIdentificationNumber.ToLower().Contains(key)
            || x.BillingCity.ToLower().Contains(key) || x.Email.ToLower().Contains(key) || x.Phone.Contains(key)));
        Contacts = Find(db.ContactSet, Directory, () => Scope.Contacts(db, ctx, db.ContactSet).Where(x =>
            x.Name.ToLower().Contains(key) || x.Email.ToLower().Contains(key) || x.Phone.Contains(key)
            || x.Company.Name.ToLower().Contains(key)));
        Persons = Find(db.PersonSet, () => People.CanView(db, ctx), () => People.List(db.PersonSet, db, ctx).Where(x =>
            x.Name.ToLower().Contains(key) || x.Email.ToLower().Contains(key) || x.Phone.Contains(key)));

        Sales = Find(db.SaleSet, SalesAccess, () => Scope.Of(db, ctx, db.SaleSet).Where(x =>
            x.RunningNumber.ToLower().Contains(key) || x.Name.ToLower().Contains(key) || x.CrmId.ToLower().Contains(key)
            || x.CustomerOrderNumber.ToLower().Contains(key) || x.Customer.Company.Name.ToLower().Contains(key)));
        Purchases = Find(db.PurchaseSet, () => PurchaseOverview.CanSee(db, ctx), () => Scope.Of(db, ctx, db.PurchaseSet).Where(x =>
            x.RunningNumber.ToLower().Contains(key) || x.Name.ToLower().Contains(key) || x.Supplier.Company.Name.ToLower().Contains(key)));

        Issued = Find(db.OutgoingInvoiceSet, () => Can(Permission.InvoicingView) || Can(Permission.InvoiceDraftEdit) || Can(Permission.InvoiceIssue),
            () => Scope.Of(db, ctx, db.OutgoingInvoiceSet).Where(x => x.Number.ToLower().Contains(key)
                || x.SaleInvoiceBridges.Any(b => b.Sale.RunningNumber.ToLower().Contains(key) || b.Sale.Customer.Company.Name.ToLower().Contains(key))));
        Received = Find(db.IncomingInvoiceSet, () => Can(Permission.PurchasingView) || Can(Permission.CostsView),
            () => Scope.Of(db, ctx, db.IncomingInvoiceSet).Where(x =>
                x.Number.ToLower().Contains(key) || x.SupplierNumber.ToLower().Contains(key) || x.VariableSymbol.ToLower().Contains(key)
                || x.Note.ToLower().Contains(key) || x.Supplier.Company.Name.ToLower().Contains(key)
                || (x.Supplier == null && x.Purchase.Supplier.Company.Name.ToLower().Contains(key))));

        Offers = Find(db.SalesOfferSet, SalesAccess, () => Scope.Of(db, ctx, db.SalesOfferSet).Where(x =>
            x.Number.ToLower().Contains(key) || x.Name.ToLower().Contains(key) || x.Sale.RunningNumber.ToLower().Contains(key)
            || x.Sale.Customer.Company.Name.ToLower().Contains(key)));
        Orders = Find(db.SalesOrderSet, SalesAccess, () => Scope.Of(db, ctx, db.SalesOrderSet).Where(x =>
            x.Number.ToLower().Contains(key) || x.CustomerOrderNumber.ToLower().Contains(key) || x.Sale.RunningNumber.ToLower().Contains(key)
            || x.Sale.Customer.Company.Name.ToLower().Contains(key)));
        Subscriptions = Find(db.SalesSubscriptionSet, SalesAccess, () => Scope.Of(db, ctx, db.SalesSubscriptionSet).Where(x =>
            x.Name.ToLower().Contains(key) || x.ExternalId.ToLower().Contains(key) || x.Customer.Company.Name.ToLower().Contains(key)
            || x.Sale.RunningNumber.ToLower().Contains(key)));

        Activities = Find(db.ActivitySet, () => true, () => ActivityKinds.Listed(db, ctx, Scope.Of(db, ctx, db.ActivitySet)).Where(x =>
            x.Name.ToLower().Contains(key) || x.Description.ToLower().Contains(key) || x.Company.Name.ToLower().Contains(key)));
        Services = Find(db.ServiceSet, () => SalesAccess() && TenantModules.Enabled(db, ctx, TenantModules.Services),
            () => Scope.Of(db, ctx, db.ServiceSet).Where(x => !x.Archived && (x.Name.ToLower().Contains(key)
                || x.Code.ToLower().Contains(key) || x.ProductFamily.ToLower().Contains(key) || x.Description.ToLower().Contains(key))));
        Goods = Find(db.ItemSet, () => (SalesAccess() || Can(Permission.WarehouseView)) && TenantModules.Enabled(db, ctx, TenantModules.Goods),
            () => Scope.Of(db, ctx, db.ItemSet).Where(x => x.Name.ToLower().Contains(key) || x.Code.ToLower().Contains(key)
                || x.EAN.Contains(key) || x.Description.ToLower().Contains(key)));
    }
}
