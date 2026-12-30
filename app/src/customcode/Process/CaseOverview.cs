namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class CaseOverview
{

    public static string ModeText(SalesOrderItem line)
    {
        if (line == null)
            return "";
        var mode = line.Item != null ? App.Translations.CaseRedesignModeGoods
            : CaseLines.IsSubscriptionService(line.Service) ? App.Translations.CaseRedesignModeSubscription
            : ServiceManagementService.IsMonthlyLine(line) ? App.Translations.CaseRedesignModeMonthly
            : App.Translations.CaseRedesignModeOneOff;
        return WithSource(mode, line.PriceSource);
    }

    public static string ModeText(SalesSubscription s)
    {
        if (s == null)
            return "";
        var state = CaseLines.Active(s) ? App.Translations.CaseRedesignStateActive : App.Translations.CaseRedesignStateEnded;
        return WithSource($"{App.Translations.CaseRedesignModeSubscription} · {state}", s.PriceSource);
    }

    private static string WithSource(string mode, string source) =>
        string.IsNullOrWhiteSpace(source) ? mode : $"{mode} · {source.Trim()}";

    public static decimal OneOffTotal(AppDatabase db, Sale sale) => CaseLines.Total(db, sale);

    public static decimal MonthlyTotal(Sale sale) => sale == null ? 0m :
        CaseLines.CurrentForTotals(ProcessQuery.Safe(sale.Subscriptions)).Sum(s => CaseLines.PeriodNet(s) / Months(ServiceManagementService.FrequencyOf(s)));

    public static string OneOffTotalText(AppDatabase db, Sale sale) => Currencies.Format(OneOffTotal(db, sale), sale?.Currency?.Code);

    public static string MonthlyTotalText(Sale sale) => Currencies.Format(MonthlyTotal(sale), sale?.Currency?.Code);

    private static decimal Months(BillingFrequency f) =>
        f?.Code == BillingFrequency.QUARTERLY.Code ? 3m : f?.Code == BillingFrequency.SEMIYEARLY.Code ? 6m : f?.Code == BillingFrequency.YEARLY.Code ? 12m : 1m;

    public static IQueryable<CreditNote> CreditNotes(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) =>
        Scope.Of(db, ctx, db.CreditNoteSet).Where(c => c.Invoice != null && c.Invoice.SaleInvoiceBridges.Any(b => b.Sale == sale));

    public static int DocumentCount(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) => sale == null ? 0 :
        Scope.Of(db, ctx, db.SalesOfferSet).Count(e => e.Sale == sale)
        + Scope.Of(db, ctx, db.SalesOrderSet).Count(e => e.Sale == sale)
        + Scope.Of(db, ctx, db.SalesDeliveryNoteSet).Count(d => d.Sale == sale)
        + Scope.Of(db, ctx, db.OutgoingInvoiceSet).Count(i => i.SaleInvoiceBridges.Any(b => b.Sale == sale))
        + CreditNotes(db, ctx, sale).Count();

    public const string Revenue = "revenue", Labour = "labour", Purchases = "purchases", Other = "other", Costs = "costs", Margin = "margin";

    private sealed class Figures
    {
        public decimal Revenue, Labour, Hours, Purchases, Other;
        public decimal Costs => Labour + Purchases + Other;
        public decimal Margin => Revenue - Costs;
        public decimal? Percent => Revenue == 0m ? (decimal?)null : Math.Round(Margin / Revenue * 100m, 1);
    }

    private static Figures Of(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        if (sale == null || !Access.Can(ctx, db, Permission.CostsView) || !Scope.CanView(db, ctx, sale))
            return null;
        var summary = ProcessUi.Summary(db, sale);
        var costs = ProcessQuery.Safe(sale.Orders).SelectMany(o => ProcessQuery.Safe(o.Costs)).ToList();
        bool Purchase(SalesOrderCost c) => c.IncomingInvoice != null || (c.CrmId ?? "").StartsWith("incoming:");
        var labour = costs.Where(c => !Purchase(c) && FinanceLedger.IsLabour(c)).ToList();
        var purchases = costs.Where(Purchase).ToList();
        var other = costs.Where(c => !Purchase(c) && !FinanceLedger.IsLabour(c)).ToList();
        decimal Sum(List<SalesOrderCost> list) => list.Sum(c => c.Quantity * c.UnitCost);
        return new Figures
        {
            Revenue = summary.Invoiced + summary.Drafts + summary.Uninvoiced,
            Labour = Sum(labour),
            Hours = labour.Sum(c => c.Quantity),
            Purchases = Sum(purchases),
            Other = Sum(other),
        };
    }

    public static bool ShowsMargin(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) => Of(db, ctx, sale) != null;

    public static decimal Figure(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, string part)
    {
        var f = Of(db, ctx, sale);
        if (f == null)
            return 0m;
        return part switch
        {
            Revenue => f.Revenue,
            Labour => f.Labour,
            Purchases => f.Purchases,
            Other => f.Other,
            Costs => f.Costs,
            Margin => f.Margin,
            _ => 0m,
        };
    }

    public static string FigureText(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, string part) =>
        Of(db, ctx, sale) == null ? "" : Currencies.Format(Figure(db, ctx, sale, part), sale.Currency?.Code);

    public static string HoursText(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        var f = Of(db, ctx, sale);
        return f == null || f.Hours == 0m ? "" : string.Format(App.Translations.CaseMarginHours, f.Hours.ToString("#,0.##"));
    }

    public static string PercentText(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        var f = Of(db, ctx, sale);
        return f?.Percent == null ? "" : string.Format(App.Translations.CaseMarginPercent, f.Percent.Value.ToString("0.#"));
    }

    public static Jetveo.Runtime.Api.UI.BoxSurface MarginSurface(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) =>
        Of(db, ctx, sale) is Figures f && f.Margin < 0m ? Jetveo.Runtime.Api.UI.BoxSurface.Danger : Jetveo.Runtime.Api.UI.BoxSurface.Plain;
}
