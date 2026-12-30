namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class ContactRoles
{
    public const string Approver = "APPROVER";
    public const string Owner = "OWNER";
    public const string Billing = "BILLING";
    public const string Accountant = "ACCOUNTANT";
    public const string Warehouse = "WAREHOUSE";
    public const string Technical = "TECHNICAL";

    public static readonly string[] All = { Approver, Owner, Billing, Accountant, Warehouse, Technical };

    public static bool IsKnown(string code) => Array.IndexOf(All, (code ?? "").Trim().ToUpperInvariant()) >= 0;

    public static List<string> Normalize(IEnumerable<string> codes)
    {
        var set = new HashSet<string>((codes ?? Enumerable.Empty<string>()).Select(c => (c ?? "").Trim().ToUpperInvariant()), StringComparer.Ordinal);
        return All.Where(set.Contains).ToList();
    }

    public static List<BusinessDocumentType> DocumentsOf(IEnumerable<string> roles)
    {
        var r = Normalize(roles);
        var docs = new List<BusinessDocumentType>();
        if (r.Contains(Approver) || r.Contains(Owner)) { docs.Add(BusinessDocumentType.OFFER); docs.Add(BusinessDocumentType.ORDER); }
        if (r.Contains(Billing) || r.Contains(Accountant)) docs.Add(BusinessDocumentType.INVOICE);
        if (r.Contains(Warehouse)) docs.Add(BusinessDocumentType.DELIVERY_NOTE);
        return docs;
    }

    public static List<string> FromDocuments(IEnumerable<string> documentCodes)
    {
        var d = new HashSet<string>((documentCodes ?? Enumerable.Empty<string>()).Select(x => (x ?? "").Trim().ToUpperInvariant()));
        var roles = new List<string>();
        if (d.Contains(BusinessDocumentType.OFFER.Code) || d.Contains(BusinessDocumentType.ORDER.Code)) roles.Add(Approver);
        if (d.Contains(BusinessDocumentType.INVOICE.Code)) roles.Add(Billing);
        if (d.Contains(BusinessDocumentType.DELIVERY_NOTE.Code)) roles.Add(Warehouse);
        return roles;
    }

    public static List<string> Of(Contact contact)
    {
        if (contact == null)
            return new List<string>();
        var own = new List<string>();
        try { own = (contact.Roles ?? new List<ContactRole>()).Where(r => r != null).Select(r => r.Code).ToList(); }
        catch (Exception) { own = new List<string>(); }
        if (own.Count > 0)
            return Normalize(own);
        var documents = new List<string>();
        try { documents = (contact.ReceivesCommunicationFor ?? new List<BusinessDocumentType>()).Select(t => t.Code).ToList(); }
        catch (Exception) { }
        return FromDocuments(documents);
    }

    public static ContactRole Entry(string code)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        return ContactRole.AllEntries.ToList().FirstOrDefault(e => e.Code == c);
    }

    public static bool Set(Contact contact, IEnumerable<string> codes)
    {
        if (contact == null)
            return false;
        var wanted = Normalize(codes);
        var changed = false;
        var roles = contact.Roles;
        foreach (var role in roles.ToList())
            if (role == null || !wanted.Contains(role.Code)) { roles.Remove(role); changed = true; }
        foreach (var code in wanted)
            if (!roles.Any(r => r != null && r.Code == code)) { roles.Add(Entry(code)); changed = true; }

        var docs = DocumentsOf(wanted);
        var current = contact.ReceivesCommunicationFor;
        foreach (var t in current.Where(t => !docs.Any(x => x.Id == t.Id)).ToList()) { current.Remove(t); changed = true; }
        foreach (var t in docs.Where(t => !current.Any(x => x.Id == t.Id))) { current.Add(t); changed = true; }
        return changed;
    }
}
