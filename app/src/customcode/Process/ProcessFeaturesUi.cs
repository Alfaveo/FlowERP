namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public static class ProcessFeaturesUi
{

    internal static readonly Dictionary<string, (string Cs, string En)> Names = new Dictionary<string, (string, string)>
    {
        [ProcessFeatures.Lines] = ("Lines on the case", "Lines on the case"),
        [ProcessFeatures.Offers] = ("Offers", "Offers"),
        [ProcessFeatures.Orders] = ("Orders as documents", "Orders as documents"),
        [ProcessFeatures.Enquiries] = ("Enquiries", "Enquiries"),
        [ProcessFeatures.DeliveryNotes] = ("Delivery notes and stock", "Delivery notes and stock"),
        [ProcessFeatures.Costs] = ("Costs and margin", "Costs and margin"),
        [ProcessFeatures.AutoIssue] = ("Invoice at once (FaktApp)", "Invoice at once (FaktApp)"),
        [ProcessFeatures.Makej] = ("Delivered through Makej", "Delivered through Makej"),
    };

    private static bool Cs(Tenant tenant) => Languages.IsCzech(tenant?.DefaultLanguage);

    public static string Title(Process process) => Cs(process?.Tenant) ? "Funkce procesu" : "Process features";

    public static string OnText(Process process) => Join(process, true);

    public static string OffText(Process process) => Join(process, false);

    private static string Join(Process process, bool enabled)
    {
        if (process == null)
            return "";
        var cs = Cs(process.Tenant);
        var on = ProcessFeatures.Parse(process.Features);
        return string.Join(", ", ProcessFeatures.All.Where(f => on.Contains(f) == enabled).Select(f => cs ? Names[f].Cs : Names[f].En));
    }

    public static bool HasProcesses(AppDatabase db, IBusinessContext<UserProfile> ctx) => ProcessQuery.Live(db, InvoicingUi.Current(db, ctx)).Count > 0;

    public static string EmptyText(AppDatabase db, IBusinessContext<UserProfile> ctx) => App.Translations.SettingsProcessesEmpty;

    public static string DefaultsText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = InvoicingUi.Current(db, ctx);
        var sale = Md(tenant?.DefaultProcess?.Name ?? "-");
        var purchase = Md(tenant?.DefaultPurchaseProcess?.Name ?? "-");
        return string.Format(App.Translations.SettingsProcessesDefaults, sale, purchase);
    }

    private static string Md(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s ?? "")
        {
            if ("\\`*_[]<>#".IndexOf(c) >= 0)
                sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }
}
