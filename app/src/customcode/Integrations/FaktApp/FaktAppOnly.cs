namespace FlowERP;

using System;
using System.Linq;

public static class FaktAppOnly
{
    public static bool SwitchedOn(AppDatabase db, Tenant tenant)
    {
        var defaults = InvoicingSettingsQuery.GetDefaultSettings(db, tenant);
        return defaults != null && defaults.InvoicesOnlyThroughFaktApp;
    }

    public static bool SwitchedOn(AppDatabase db, OutgoingInvoice invoice) =>
        SwitchedOn(db, PartnerTargets.TenantOf(db, invoice));

    public static bool FlowErpMails(AppDatabase db, OutgoingInvoice invoice) =>
        !SwitchedOn(db, invoice) && !OutgoingInvoiceDispatcher.TargetFor(db, invoice).Enabled;

    public static string Refusal(AppDatabase db, OutgoingInvoice invoice) =>
        OutgoingInvoiceDispatcher.TargetFor(db, invoice).Enabled
            ? App.Translations.MsgIntFaktAppSendsInvoices
            : App.Translations.MsgIntFaktAppOnlyNotConnected;
}
