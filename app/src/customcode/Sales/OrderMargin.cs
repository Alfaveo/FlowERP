namespace FlowERP;

using System;
using System.Globalization;
using System.Linq;

public static class OrderMargin
{
    public const string Profit = "PROFIT", Loss = "LOSS", Investment = "INVESTMENT", NoCosts = "NO_COSTS";

    public static decimal Costs(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrder order) =>
        order == null || !Access.Can(ctx, db, Permission.CostsView) ? 0m : order.Costs.Sum(c => c.Quantity * c.UnitCost);

    public static string CostsText(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrder order) =>
        Access.Can(ctx, db, Permission.CostsView) ? Amount(order, Costs(db, ctx, order)) : "";

    public static MarginLine CaseMargin(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrder order) =>
        order?.Sale != null && order.Sale.Tenant != null && Access.Can(ctx, db, Permission.CostsView) && Fin.On(order.Sale.Tenant) && Scope.CanView(db, ctx, order.Sale)
            ? FinanceMargin.OfCase(db, ctx, order.Sale) : null;

    public static string CaseMarginText(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrder order)
    {
        var line = CaseMargin(db, ctx, order);
        return line == null ? "" : Currencies.Format(line.Margin, Fin.BaseCode(db, order.Sale.Tenant));
    }

    public static string CaseMarginCaption(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrder order)
    {
        var line = CaseMargin(db, ctx, order);
        if (line == null) return "";
        var code = Fin.BaseCode(db, order.Sale.Tenant);
        var parts = new[]
        {
            string.Format(App.Translations.MsgOrderCaseMargin, Currencies.Format(line.Revenue, code), Currencies.Format(line.Direct, code), Fin.CurrencyText(code)),
            FinanceMargin.PercentText(line.Percent), FinanceMargin.ResultText(line),
        };
        return string.Join(" · ", parts.Where(p => p != ""));
    }

    public static string Amount(SalesOrder order, decimal value) => Currencies.Format(value, order?.Sale?.Currency?.Code);

    public static SalesOrderCost AddCost(AppDatabase db, SalesOrder order, string name, decimal quantity, decimal unitCost,
        DateTime? date = null, string note = null, string externalId = null, IncomingInvoice incomingInvoice = null, CostCategory category = null)
    {
        if (order == null) throw new BusinessException("No order.");
        if (string.IsNullOrWhiteSpace(name)) throw new BusinessException("A cost needs a name (what was done or bought).");
        if (quantity < 0m || unitCost < 0m) throw new BusinessException("A cost is booked with a positive quantity and unit cost.");
        var key = (externalId ?? "").Trim();
        var cost = key.Length == 0 ? null : order.Costs.FirstOrDefault(c => c.CrmId == key);
        if (cost == null)
        {

            cost = db.SalesOrderCostSet.Add(Origins.ForCostKey(new SalesOrderCost
            {
                Sale = order.Sale,
                Order = order,

                Tenant = order.Tenant ?? order.Sale?.Tenant,
                TenantCode = (order.Tenant ?? order.Sale?.Tenant)?.Code ?? "",
                CrmId = key,
            }, key));
            order.Costs.Add(cost);
        }
        cost.Name = name.Trim();
        cost.Quantity = quantity;
        cost.UnitCost = unitCost;
        cost.Date = date?.Date ?? DateTime.Today;
        cost.Note = note ?? "";
        cost.IncomingInvoice = incomingInvoice;

        if (category != null) cost.CostCategory = category;
        order.DateModified = DateTime.Now;
        App.Log.Info($"Order {order.Number}: cost '{cost.Name}' {quantity.ToString(CultureInfo.InvariantCulture)} x {unitCost.ToString(CultureInfo.InvariantCulture)}.");
        return cost;
    }
}
