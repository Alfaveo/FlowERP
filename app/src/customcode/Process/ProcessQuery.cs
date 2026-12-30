namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class ProcessFeatures
{
    public const string Lines = "lines";
    public const string Offers = "offers";
    public const string Orders = "orders";
    public const string Enquiries = "enquiries";
    public const string DeliveryNotes = "deliverynotes";
    public const string Costs = "costs";
    public const string AutoIssue = "autoissue";
    public const string Makej = "makej";

    public static readonly string[] All = { Lines, Offers, Orders, Enquiries, DeliveryNotes, Costs, AutoIssue, Makej };

    private static readonly string[] Retired = { "subscriptions", "customerpage" };

    public static HashSet<string> Parse(string stored) => new HashSet<string>(
        (stored ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().ToLowerInvariant()).Where(x => All.Contains(x)),
        StringComparer.OrdinalIgnoreCase);

    public static string Format(IEnumerable<string> features)
    {
        var set = new HashSet<string>((features ?? Array.Empty<string>()).Select(x => (x ?? "").Trim().ToLowerInvariant()));
        return string.Join(",", All.Where(set.Contains));
    }

    public static List<string> Unknown(string stored) =>
        (stored ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().ToLowerInvariant()).Where(x => !All.Contains(x) && !Retired.Contains(x)).ToList();
}

public static class ProcessQuery
{

    public static IEnumerable<T> Safe<T>(IEnumerable<T> items) => items ?? Enumerable.Empty<T>();

    public static Process Of(AppDatabase db, Sale sale)
    {
        if (sale == null)
            return null;
        if (sale.Process != null)
            return sale.Process;
        return Suggest(db, sale);
    }

    public static Process Suggest(AppDatabase db, Sale sale)
    {
        if (sale == null)
            return null;
        var company = sale.Customer?.Company;
        if (company?.Process != null && !company.Process.Archived)
            return company.Process;
        var tenant = sale.Tenant ?? company?.Tenant;

        if (Safe(sale.Subscriptions).Any() || Safe(sale.Orders).Any(o => o != null && Safe(o.Items).Any(i => i?.Service != null && i.Service.Type == ServiceType.SUBSCRIPTION)))
        {
            var subscription = ByKind(db, tenant, ProcessKind.SUBSCRIPTION);
            if (subscription != null) return subscription;
        }
        if (string.Equals(sale.DeliveryApp, "MAKEJ", StringComparison.OrdinalIgnoreCase))
        {
            var project = ByKind(db, tenant, ProcessKind.PROJECT);
            if (project != null) return project;
        }
        return DefaultFor(db, tenant);
    }

    public static Process Of(AppDatabase db, Purchase purchase)
    {
        if (purchase == null)
            return null;
        if (purchase.Process != null)
            return purchase.Process;
        var tenant = purchase.Tenant ?? purchase.Supplier?.Company?.Tenant;
        if (tenant?.DefaultPurchaseProcess != null && !tenant.DefaultPurchaseProcess.Archived)
            return tenant.DefaultPurchaseProcess;
        return ByKind(db, tenant, ProcessKind.PURCHASE);
    }

    public static Process OfLinks(AppDatabase db, ActivityEngine.Links links)
    {
        if (links == null)
            return null;
        var sale = links.Sale ?? links.Order?.Sale ?? links.Offer?.Sale ?? links.Subscription?.Sale
            ?? links.Invoice?.SaleInvoiceBridges?.Select(b => b.Sale).FirstOrDefault(s => s != null)

            ?? (links.IncomingInvoice != null && PurchaseCases.IsOwnCase(db, links.IncomingInvoice, links.IncomingInvoice.Sale) ? links.IncomingInvoice.Sale : null);
        if (sale != null)
            return Of(db, sale);
        var purchase = links.IncomingInvoice?.Purchase;
        return purchase != null ? Of(db, purchase) : null;
    }

    public static Process DefaultFor(AppDatabase db, Tenant tenant)
    {
        if (tenant?.DefaultProcess != null && !tenant.DefaultProcess.Archived)
            return tenant.DefaultProcess;
        return Live(db, tenant).Where(p => p.Kind != null && p.Kind.Code != ProcessKind.PURCHASE.Code).OrderBy(p => p.Code).FirstOrDefault();
    }

    public static Process ByKind(AppDatabase db, Tenant tenant, ProcessKind kind) =>
        Live(db, tenant).Where(p => p.Kind != null && p.Kind.Code == kind.Code).OrderBy(p => p.Code).FirstOrDefault();

    public static Process ByCode(AppDatabase db, Tenant tenant, string code)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        return All(db, tenant).FirstOrDefault(p => string.Equals(p.Code, c, StringComparison.OrdinalIgnoreCase));
    }

    public static List<Process> All(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return new List<Process>();
        return Scope.Stamped(tenant, db.ProcessSet).ToList();
    }

    public static List<Process> Live(AppDatabase db, Tenant tenant) => All(db, tenant).Where(p => !p.Archived).ToList();

    public static bool Has(Process process, string feature) =>
        process == null || ProcessFeatures.Parse(process.Features).Contains(feature);

    public static bool Has(AppDatabase db, Sale sale, string feature) => Has(Of(db, sale), feature);

    public static bool IsKind(Process process, ProcessKind kind) => process?.Kind != null && process.Kind.Code == kind.Code;

    public static bool IssuesAtOnce(AppDatabase db, Sale sale)
    {
        var process = sale?.Process ?? (sale != null ? Suggest(db, sale) : null);
        return process != null && Has(process, ProcessFeatures.AutoIssue);
    }

    public static bool InvoiceOnCompletion(Process process) =>
        process?.Invoicing == null || process.Invoicing.Code != InvoicingTrigger.ON_CONFIRMED.Code;

    public static List<ProcessPhase> Phases(Process process) =>
        process == null ? new List<ProcessPhase>() : Safe(process.Phases).OrderBy(p => p.Order).ThenBy(p => p.Label).ToList();

    public static ProcessPhase PhaseOf(Process process, SaleStatus status) =>
        status == null ? null : Phases(process).FirstOrDefault(p => p.Status != null && p.Status.Code == status.Code);

    public static ProcessPhase Current(AppDatabase db, Sale sale) => PhaseOf(Of(db, sale), sale?.Status);

    public static ProcessPhase Current(AppDatabase db, Purchase purchase) => PhaseOf(Of(db, purchase), purchase?.Status);

    public static string Label(AppDatabase db, Sale sale)
    {
        var phase = Current(db, sale);
        if (phase != null && !string.IsNullOrWhiteSpace(phase.Label))
            return phase.Label;
        return sale?.Status?.Name ?? "";
    }

    public static string Label(AppDatabase db, Purchase purchase)
    {
        var phase = Current(db, purchase);
        if (phase != null && !string.IsNullOrWhiteSpace(phase.Label))
            return phase.Label;
        return purchase?.Status?.Name ?? "";
    }
}
