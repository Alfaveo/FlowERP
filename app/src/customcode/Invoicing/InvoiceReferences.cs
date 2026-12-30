namespace FlowERP;

using System.Collections.Generic;
using System.Linq;

public static class InvoiceReferences
{
    private static readonly Dictionary<string, (string Order, string Orders, string Supplier)> Labels = new Dictionary<string, (string, string, string)>
    {
        ["en"] = ("Purchase order no.", "Purchase orders no.", "Supplier no."),
    };

    public static List<string> CustomerOrderNumbers(OutgoingInvoice invoice) => (invoice?.Items ?? new List<OutgoingInvoiceItem>())
        .SelectMany(i => (i.SalesOrderItems ?? new List<SalesOrderItem>())
            .Concat(i.SalesSubscription?.OrderItems ?? new List<SalesOrderItem>()))
        .Select(l => (l.Order?.CustomerOrderNumber ?? "").Trim())
        .Where(n => n.Length > 0)
        .Distinct()
        .ToList();

    public static string Line(OutgoingInvoice invoice, Company company, Tenant tenant)
    {
        var orders = CustomerOrderNumbers(invoice);
        var supplier = (company?.Customer?.SupplierNumber ?? "").Trim();
        if (orders.Count == 0 && supplier.Length == 0)
            return "";
        var lang = InvoiceDocument.LanguageOf(company, tenant);
        var l = Labels.TryGetValue(lang, out var x) ? x : Labels["en"];
        var parts = new List<string>();
        if (orders.Count > 0)
            parts.Add($"{(orders.Count == 1 ? l.Order : l.Orders)} {string.Join(", ", orders)}");
        if (supplier.Length > 0)
            parts.Add($"{l.Supplier} {supplier}");
        return string.Join(" · ", parts);
    }

    public static string Note(string invoiceNote, OutgoingInvoice invoice, Company company, Tenant tenant)
    {
        var references = Line(invoice, company, tenant);
        var note = (invoiceNote ?? "").Trim();
        if (references.Length == 0) return invoiceNote ?? "";
        return note.Length == 0 ? references : note + "\n\n" + references;
    }
}
