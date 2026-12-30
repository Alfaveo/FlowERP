namespace FlowERP;

using System;

public static class Origins
{
    public const string FaktApp = "FaktApp";
    public const string Makej = "Makej";
    public const string SubscriptionInvoicing = "Subscription invoicing";
    public const string OrderInvoicing = "Order invoicing";
    public const string OrderConfirmation = "Order confirmation";
    public const string OrderFromOffer = "Order from offer";
    public const string AutoIssuing = "Automatic issuing";
    public const string SupplierInvoiceCost = "Supplier invoice cost";
    public const string TaskEngine = "Task engine";
    public const string InstanceImport = "Instance import";
    public const string TenantImport = "Company settings import";
    public const string CompaniesImport = "Companies import";
    public const string PaymentsBackfill = "Payments backfill";
    public const string AiOrderFromPdf = "AI: order from PDF";
    public const string AiCostClassification = "AI: cost classification";

    public const string PartnerApi = "Partner API";
    public const string PayrollSync = "Payroll sync";
    public const string RollingForecast = "Rolling forecast";
    public const string FinanceRecompute = "Finance recompute";
    public const string FaktAppCheck = "FaktApp check";

    private sealed class Frame
    {
        public Origin Origin;
        public string Actor;
        public Frame Outer;
    }

    [ThreadStatic] private static Frame scope;

    private sealed class Leave : IDisposable
    {
        private readonly Frame frame;
        private bool done;
        public Leave(Frame frame) { this.frame = frame; }
        public void Dispose()
        {
            if (done) return;
            done = true;
            scope = frame.Outer;
        }
    }

    public static IDisposable As(Origin origin, string actor)
    {
        var frame = new Frame { Origin = origin ?? Origin.NONE, Actor = actor ?? "", Outer = scope };
        scope = frame;
        return new Leave(frame);
    }

    public static Origin Current(IBusinessContext<UserProfile> ctx) => Of(ctx).Origin;

    public static (Origin Origin, string Actor) Of(IBusinessContext<UserProfile> ctx)
    {
        var s = scope;
        if (s != null)
            return (s.Origin, s.Actor);
        var user = TenantContext.UserOf(ctx);
        if (user == null)
            return (Origin.NONE, "");
        if (!TenantContext.IsTechnical(user))
            return (Origin.PERSON, "");
        if (TenantContext.IsScheduler(user))
            return (Origin.RULE, "");
        return (Origin.INTEGRATION, ActorOf(user));
    }

    public static string ActorOf(BusinessUser<UserProfile> user)
    {
        string name;
        try { name = user?.Name ?? ""; }
        catch (Exception) { name = ""; }
        if (string.Equals(name, "Robot", StringComparison.Ordinal)) return FaktApp;
        if (string.Equals(name, "API", StringComparison.Ordinal)) return PartnerApi;
        return name;
    }

    public static string Stamp(Originated item, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try
        {
            if (item == null)
                return "";
            var (origin, actor) = Of(ctx);
            if (!IsKnown(item.Origin))
            {
                item.Origin = origin;
                return actor ?? "";
            }

            return Same(item.Origin, origin) ? actor ?? "" : "";
        }
        catch (Exception ex)
        {
            App.Log.Warning($"[Origins] the origin of a new {item?.GetType().Name} is not known: {ex.Message}");
            return "";
        }
    }

    public static T Set<T>(T item, Origin origin, string actor) where T : Originated
    {
        if (item != null)
        {
            item.Origin = origin ?? Origin.NONE;
            item.OriginActor = actor ?? "";
        }
        return item;
    }

    public static bool KeepsNew(Originated item, IBusinessContext<UserProfile> ctx)
    {
        if (item == null)
            return true;
        var code = item.Origin?.Code ?? Origin.NONE.Code;
        var actor = item.OriginActor ?? "";
        if (code == Origin.NONE.Code && actor.Length == 0)
            return true;
        var (origin, given) = Of(ctx);
        return code == (origin?.Code ?? Origin.NONE.Code) && actor == (given ?? "");
    }

    public static bool KeepsStored(AppDatabase db, Originated item)
    {
        if (item == null || db == null) return true;
        var id = (item as IEntity)?.Id ?? Guid.Empty;
        if (id == Guid.Empty) return true;
        var stored = StoredOf(db, item, id);
        if (stored == null) return true;
        return (stored.Code ?? "") == (item.Origin?.Code ?? "") && (stored.Actor ?? "") == (item.OriginActor ?? "");
    }

    private sealed class Stored
    {
        public string Code;
        public string Actor;
    }

    private static Stored StoredOf(AppDatabase db, Originated item, Guid id)
    {
        switch (item)
        {
            case OutgoingInvoice _: return db.OutgoingInvoiceSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case CreditNote _: return db.CreditNoteSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case IncomingInvoice _: return db.IncomingInvoiceSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case InvoicePayment _: return db.InvoicePaymentSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case BankMovement _: return db.BankMovementSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case SalesOrderCost _: return db.SalesOrderCostSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case Activity _: return db.ActivitySet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case Purpose _: return db.PurposeSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case CostPurposeShare _: return db.CostPurposeShareSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case PriceList _: return db.PriceListSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case CustomerIndividualPrice _: return db.CustomerIndividualPriceSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case CustomerItemPriceList _: return db.CustomerItemPriceListSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case CustomerServicePriceList _: return db.CustomerServicePriceListSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case FinanceItem _: return db.FinanceItemSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case FinanceScenario _: return db.FinanceScenarioSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case CashBalance _: return db.CashBalanceSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case Sale _: return db.SaleSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case SalesOffer _: return db.SalesOfferSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case SalesOrder _: return db.SalesOrderSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case SalesSubscription _: return db.SalesSubscriptionSet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            case Company _: return db.CompanySet.Where(x => x.Id == id).Select(x => new Stored { Code = x.Origin == null ? null : x.Origin.Code, Actor = x.OriginActor }).ToList().FirstOrDefault();
            default: return null;
        }
    }

    public static void OfPayment(InvoicePayment payment, InvoicePaymentSource source)
    {
        if (payment == null)
            return;
        var code = source?.Code;
        if (code == InvoicePaymentSource.FAKTAPP.Code)
            Set(payment, Origin.INTEGRATION, FaktApp);
        else if (code == InvoicePaymentSource.BACKFILL.Code)
            Set(payment, Origin.IMPORT, PaymentsBackfill);
        else if (code == InvoicePaymentSource.MANUAL.Code)
            Set(payment, Origin.PERSON, "");
    }

    public static Origin OfActivitySource(ActivitySource source)
    {
        var code = source?.Code;
        if (code == ActivitySource.SYSTEM.Code) return Origin.RULE;
        if (code == ActivitySource.AI.Code) return Origin.AI;
        return Origin.NONE;
    }

    public static string ActorOfActivitySource(ActivitySource source) =>
        source?.Code == ActivitySource.SYSTEM.Code ? TaskEngine : "";

    public static SalesOrderCost ForCostKey(SalesOrderCost cost, string key)
    {
        var k = key ?? "";
        if (k.StartsWith("incoming:", StringComparison.Ordinal))
            Set(cost, Origin.RULE, SupplierInvoiceCost);
        else if (k.StartsWith(MakejLabour.KeyPrefix, StringComparison.Ordinal))
            Set(cost, Origin.INTEGRATION, Makej);
        return cost;
    }

    public static Origin ByCode(string code)
    {
        switch ((code ?? "").Trim().ToUpperInvariant())
        {
            case "NONE": return Origin.NONE;
            case "PERSON": return Origin.PERSON;
            case "RULE": return Origin.RULE;
            case "AI": return Origin.AI;
            case "INTEGRATION": return Origin.INTEGRATION;
            case "IMPORT": return Origin.IMPORT;
            default: return null;
        }
    }

    public static bool IsKnown(Origin origin) => origin != null && origin.Code != Origin.NONE.Code;

    public static bool IsManual(Originated item) => item != null && item.Origin != null && item.Origin.Code == Origin.PERSON.Code;

    public static bool IsImport(Originated item) => item != null && item.Origin != null && item.Origin.Code == Origin.IMPORT.Code;

    public static readonly System.Linq.Expressions.Expression<Func<OutgoingInvoice, bool>> NotImported = i =>
        i.Origin == null || i.Origin != Origin.IMPORT;

    private static bool Same(Origin a, Origin b) => a != null && b != null && a.Code == b.Code;
}
