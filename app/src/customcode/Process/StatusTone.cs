namespace FlowERP;

using System;

public static class StatusTone
{
    public static string Of(string code)
    {
        switch (code)
        {
            case "PAID": case "DONE": case "CLOSE": case "DELIVERED": case "ACTIVE": case "COMPLETED": case "PROCESSED":
            case "RECEIVED": case "FULFILLED": case "ACCEPTED": case "CONFIRMED": case "STOCKED":
                return "Success";
            case "NEW": case "ISSUED": case "SENT": case "TO_SEND": case "APPROVED": case "INVOICED": case "ENQUIRY":
            case "OFFER_SENT": case "ORDER_READY": case "PREPARING_ORDER": case "IN_TRANSIT": case "IN_TRANSIT_INVOICED":
            case "INCOMING": case "IN_PRODUCTION": case "ORDERED": case "RESERVED": case "ROLLING":
                return "Info";
            case "PARTIALLY_PAID": case "AWAITING_STOCK": case "PENDING_CONFIRMATION_DEPRE": case "EXPIRED": case "DEPLETED":
                return "Warning";
            case "OVERDUE": case "DECLINED": case "ORDER_DECLINED": case "OFFER_DECLINED": case "REJECTED": case "FAILED":
                return "Danger";
            default:
                return "None";
        }
    }

    public static string OfInvoice(string code, bool unpaid, DateTime due) =>
        unpaid && InvoicingUi.DaysAfterDue(due) > 0 ? "Danger" : Of(code);
}
