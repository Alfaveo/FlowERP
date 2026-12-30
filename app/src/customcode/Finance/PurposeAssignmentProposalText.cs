namespace FlowERP;

using System;
using System.Globalization;
using System.Linq;

public sealed class PurposeAssignmentProposalText
{
    public string Key => "PURPOSE_ASSIGNMENT";

    public string Member(string member) => member switch
    {
        "Purpose" => App.Translations.ProposalMemberPurpose,
        "Split" => App.Translations.ProposalMemberSplit,
        _ => null,
    };

    public string Value(AppDatabase db, Tenant tenant, string member, string value)
    {
        if (member == "Purpose")
        {
            if (string.IsNullOrWhiteSpace(value))
                return App.Translations.MsgProposalPurposeNone;
            return Guid.TryParse(value.Trim(), out var id) ? PurposeName(db, tenant, id) ?? value : value;
        }
        if (member != "Split")
            return null;
        if (string.IsNullOrWhiteSpace(value))
            return App.Translations.ProposalSplitNone;
        var parts = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var texts = parts.Select(p => Share(db, tenant, p)).ToList();

        return texts.Any(t => t == null) ? value : string.Join(", ", texts);
    }

    private static string Share(AppDatabase db, Tenant tenant, string part)
    {
        var colon = part.IndexOf(':');
        var equals = part.LastIndexOf('=');
        if (colon <= 0 || equals <= colon + 1 || !Guid.TryParse(part.Substring(colon + 1, equals - colon - 1).Trim(), out var id)
            || !decimal.TryParse(part.Substring(equals + 1).Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var share))
            return null;
        var kind = part.Substring(0, colon).Trim();
        var name = kind == "case" ? CaseName(db, tenant, id) : kind == "purpose" ? PurposeName(db, tenant, id) : null;
        return name == null ? null : $"{name} {share:0.##} %";
    }

    private static string PurposeName(AppDatabase db, Tenant tenant, Guid id)
    {
        if (db == null || tenant == null)
            return null;
        var tid = tenant.Id;
        return db.PurposeSet.Where(p => p.Id == id).ToList().FirstOrDefault(p => p.Tenant != null && p.Tenant.Id == tid)?.Name;
    }

    private static string CaseName(AppDatabase db, Tenant tenant, Guid id)
    {
        if (db == null || tenant == null)
            return null;
        var tid = tenant.Id;
        return db.SaleSet.Where(s => s.Id == id).ToList().FirstOrDefault(s => s.Tenant != null && s.Tenant.Id == tid)?.RunningNumber;
    }
}
