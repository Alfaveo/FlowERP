namespace FlowERP;

using System;
using System.Linq;
using System.Linq.Expressions;

public static class SaleList
{

    public const string ChipActive = "active";
    public const string ChipToInvoice = "toinvoice";
    public const string ChipDelivery = "delivery";
    private const string ChipServices = "services";
    public const string ChipSubscriptions = "subscriptions";
    public const string ChipUnpaid = "unpaid";
    public const string ChipMine = "mine";
    public const string ChipClosed = "closed";
    public const string ChipAll = "all";
    private const string ChipOpenFormer = "open";
    private const string ChipProjectsFormer = "projects";

    private static readonly Expression<Func<Sale, bool>> IsSubscription =
        s => (s.Process != null && s.Process.Kind == ProcessKind.SUBSCRIPTION) || s.Subscriptions.Any()
            || s.Orders.Any(o => o.Status != SalesOrderStatus.CANCELLED && o.Status != SalesOrderStatus.DECLINED
                && o.Items.Any(i => i.SalesSubscription == null && i.Service != null && i.Service.Type == ServiceType.SUBSCRIPTION));

    private static readonly Expression<Func<Sale, bool>> IsToInvoice =
        s => s.Status != SaleStatus.CANCELED && s.Orders.Any(o => o.Status != SalesOrderStatus.CANCELLED && o.Status != SalesOrderStatus.DECLINED
            && o.Items.Any(i => i.SalesSubscription == null && i.Item == null && (i.Service == null || i.Service.Type != ServiceType.SUBSCRIPTION)
                && i.OutgoingInvoiceItem == null && i.Quantity > 0 && i.UnitPrice != 0));

    private static readonly Expression<Func<Sale, bool>> IsWaitingDelivery =
        s => s.Status != SaleStatus.CANCELED && s.Orders.Any(o => o.Status == SalesOrderStatus.AWAITING_STOCK
            || (o.Status == SalesOrderStatus.CONFIRMED && o.Items.Any(i => i.Item != null && i.OutgoingInvoiceItem == null)));

    private static readonly Expression<Func<Sale, bool>> IsClosed =
        s => !s.Subscriptions.Any(x => x.ValidTo == null || x.ValidTo >= DateTime.Today)
            && (s.Status == SaleStatus.DONE || s.Status == SaleStatus.CANCELED || s.Status == SaleStatus.PAID
                || (s.Subscriptions.Any() && (s.Process == null || s.Process.Kind == ProcessKind.SUBSCRIPTION)));

    public static IQueryable<Sale> ByChip(IQueryable<Sale> set, AppDatabase db, IBusinessContext<UserProfile> ctx, string chip)
    {
        var query = Scope.Of(db, ctx, set);
        switch (Code(chip))
        {
            case ChipToInvoice:
                return query.Where(IsToInvoice);
            case ChipDelivery:
                return query.Where(IsWaitingDelivery);
            case ChipSubscriptions:
                return query.Where(Not(IsClosed)).Where(IsSubscription);
            case ChipUnpaid:
                return query.Where(s => s.Status == SaleStatus.INVOICED || s.Status == SaleStatus.IN_TRANSIT_INVOICED);
            case ChipMine:
                var mine = ActivityInbox.Mine(db.ActivitySet, db, ctx);
                return query.Where(s => mine.Any(a => a.Sale == s));
            case ChipClosed:
                return query.Where(IsClosed);
            case ChipAll:
                return query;
            default:
                return query.Where(Not(IsClosed));
        }
    }

    private static Expression<Func<Sale, bool>> Not(Expression<Func<Sale, bool>> rule) =>
        Expression.Lambda<Func<Sale, bool>>(Expression.Not(rule.Body), rule.Parameters);

    public static int Count(AppDatabase db, IBusinessContext<UserProfile> ctx, string chip) => ByChip(db.SaleSet, db, ctx, chip).Count();

    public static string Title(AppDatabase db, IBusinessContext<UserProfile> ctx, string chip) => string.Format(App.Translations.SaleListTitle, Count(db, ctx, chip));

    public static string Chip(AppDatabase db, IBusinessContext<UserProfile> ctx, string chip)
    {
        var label = Code(chip) switch
        {
            ChipToInvoice => App.Translations.CaseRedesignListChipToInvoice,
            ChipDelivery => App.Translations.CaseRedesignListChipDelivery,
            ChipSubscriptions => App.Translations.CaseRedesignListChipSubscriptions,
            ChipUnpaid => App.Translations.SaleListChipUnpaid,
            ChipMine => App.Translations.SaleListChipMine,
            ChipClosed => App.Translations.SaleListChipClosed,
            ChipAll => App.Translations.SaleListChipAll,
            _ => App.Translations.SaleListChipActive,
        };
        return string.Format(label, Count(db, ctx, chip));
    }

    public static string Chip(AppDatabase db, IBusinessContext<UserProfile> ctx, string chosen, string chip, bool asChosen) =>
        Is(chosen, chip) == asChosen ? Chip(db, ctx, chip) : "";

    public static bool Is(string chosen, string chip) => Code(chosen) == Code(chip);

    public static bool Offers(AppDatabase db, IBusinessContext<UserProfile> ctx, string chosen, string chip) => Is(chosen, chip) || Code(chip) switch
    {
        ChipSubscriptions => TenantModules.IsOn(db, ctx, TenantModules.Services),
        ChipDelivery => TenantModules.Enabled(db, ctx, TenantModules.Warehouse) || TenantModules.Enabled(db, ctx, TenantModules.Production),
        _ => true,
    };

    public static string Czk(decimal amount) => amount == 0 ? "" : Fin.Money(Math.Round(amount), "CZK");

    private static string Code(string chip) =>
        string.IsNullOrEmpty(chip) || chip == ChipOpenFormer || chip == ChipProjectsFormer || chip == ChipServices ? ChipActive : chip;
}
