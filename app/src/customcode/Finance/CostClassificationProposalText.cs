namespace FlowERP;

using System.Linq;

public sealed class CostClassificationProposalText
{
    public string Key => "COST_CLASSIFICATION";

    public string Member(string member) => member switch
    {
        "CostCategory" => App.Translations.ProposalMemberCostCategory,
        "Classification" => App.Translations.ProposalMemberClassification,
        _ => null,
    };

    public string Value(AppDatabase db, Tenant tenant, string member, string value)
    {
        if (member == "Classification")
            return string.IsNullOrEmpty(value) ? null : CostClassification.AllEntries.ToList().FirstOrDefault(c => c.Code == value)?.Name;
        if (member != "CostCategory")
            return null;
        if (string.IsNullOrEmpty(value))
            return App.Translations.MsgProposalCostNone;
        if (db == null || tenant == null)
            return value;
        var id = tenant.Id;

        var category = Scope.Stamped(tenant, db.CostCategorySet).Where(c => c.Code == value && c.Tenant != null && c.Tenant.Id == id).ToList().OrderBy(c => c.Archived).FirstOrDefault();
        return category?.Name ?? value;
    }
}
