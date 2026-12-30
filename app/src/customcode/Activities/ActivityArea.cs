namespace FlowERP;

using System;
using System.Collections.Generic;

public static class ActivityArea
{

    private static readonly Dictionary<string, string> ByTrigger = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["OFFER_NEW"] = "SALES", ["OFFER_SENT"] = "SALES", ["OFFER_EXPIRED"] = "SALES", ["SUBSCRIPTION_ENDING"] = "SALES",
        ["ORDER_CONFIRMED_ON_COMPLETION"] = "ORDERS",
        ["ORDER_PROCESSED"] = "INVOICING", ["ORDER_NOT_INVOICED"] = "INVOICING", ["FAKTAPP_CHECK"] = "INVOICING", ["INVOICING_WAITS"] = "INVOICING",
        ["COST_CLASSIFY"] = "COSTS", ["PURCHASE_PAY_CONFIRM"] = "COSTS",
        ["CASH_LOW"] = "FINANCE", ["BUDGET_OVER"] = "FINANCE", ["FINANCE_MONTHLY"] = "FINANCE",
    };

    public static Area Of(Activity a) => EntryOf(CodeOf(a));

    public static void Fill(Activity a)
    {
        if (a != null && (a.Area == null || a.Area == Area.NONE))
            a.Area = Of(a);
    }

    public static string CodeOf(Activity a)
    {
        if (a == null) return "NONE";
        var template = a.Template;
        var trigger = (template?.TriggerEvent ?? "").Trim();
        if (ByTrigger.TryGetValue(trigger, out var byTrigger)) return byTrigger;
        if (trigger.StartsWith("INVOICE_", StringComparison.Ordinal)) return "INVOICING";
        if (template?.Process != null && (template.Process.Kind?.Code ?? "") != "PURCHASE") return "ORDERS";
        if (a.OutgoingInvoice != null) return "INVOICING";
        if (a.IncomingInvoice != null) return "COSTS";
        if (a.Purchase != null) return "COSTS";
        if (a.FinancePlan != null) return "FINANCE";
        if (a.SalesOrder != null) return "ORDERS";
        if (a.SalesOffer != null) return "SALES";
        if (a.SalesSubscription != null) return "SALES";
        if (a.Sale != null) return "SALES";
        if (a.Company != null) return "SALES";
        var team = (a.Team ?? "").Trim().ToUpperInvariant();
        return team == "FINANCE" ? "FINANCE" : team == "SALES" ? "SALES" : "NONE";
    }

    public static Area EntryOf(string code) => code switch
    {
        "SALES" => Area.SALES,
        "ORDERS" => Area.ORDERS,
        "INVOICING" => Area.INVOICING,
        "COSTS" => Area.COSTS,
        "FINANCE" => Area.FINANCE,
        _ => Area.NONE,
    };
}
