namespace FlowERP;

using System;
using System.Linq;

public static class CompanyPage
{

    public static string Count(string label, string labelWithCount, int count) => count > 0 ? string.Format(labelWithCount, count) : label;

    public static string Cases(int all, int open) =>
        open > 0 ? string.Format(App.Translations.CompanyBusinessCasesOpenCount, all, open)
        : Count(App.Translations.CompanyBusinessCases, App.Translations.CompanyBusinessCasesCount, all);

    public static string Title(Company company)
    {
        if (company == null) return "";
        var name = string.IsNullOrWhiteSpace(company.Name) ? App.Translations.CompanyUntitled : company.Name.Trim();
        return string.IsNullOrWhiteSpace(company.IdentificationNumber) ? name : string.Format(App.Translations.CompanyTitleWithId, name, company.IdentificationNumber.Trim());
    }

    public static string Status(Company company)
    {
        if (company == null) return "";
        var parts = new[]
        {
            company.Customer != null ? App.Translations.CompanyStatusCustomer + (company.CustomerActive ? "" : " " + App.Translations.CompanyListRelationInactive) : null,
            company.Supplier != null ? App.Translations.CompanyStatusSupplier + (company.SupplierActive ? "" : " " + App.Translations.CompanyListRelationInactive) : null,
            company.ReviewStatus == ReviewStatus.IS_UNKNOWN ? App.Translations.CompanyStatusAwaitingApproval : null,
        };
        var line = string.Join(" · ", parts.Where(p => p != null));
        return line.Length == 0 ? "" : char.ToUpper(line[0]) + line.Substring(1);
    }

    public static string Day(DateTime? day) => CustomerUi.Day(day);

    public static string Until(DateTime? validTo) => validTo.HasValue ? Day(validTo) : App.Translations.ValueOpenEnded;

    public static IQueryable<SalesSubscription> EndedSubscriptions(AppDatabase db, IBusinessContext<UserProfile> ctx, Company company)
    {
        var customer = company?.Customer;
        if (customer == null)
            return db.SalesSubscriptionSet.Where(s => false);
        var today = DateTime.Today;
        return Scope.Of(db, ctx, db.SalesSubscriptionSet).Where(s => s.Customer == customer && s.ValidTo.HasValue && s.ValidTo.Value < today);
    }

    public static string PriceList(CustomerServicePriceListItem row, Company company)
    {
        var own = company?.Customer?.ServicePriceList;
        var agreed = own != null && row.PriceList != null && row.PriceList.Id == own.Id;
        return agreed ? string.Format(App.Translations.CompanyPriceListAgreed, row.PriceList?.Name) : row.PriceList?.Name;
    }

    public static string OfferInvoicing(bool onCompletion) => onCompletion ? App.Translations.ValueOnCompletion : App.Translations.ValueOnConfirmation;

    public static string InvoiceStatus(OutgoingInvoiceStatus status)
    {
        if (status == OutgoingInvoiceStatus.DRAFT) return App.Translations.CompanyInvoiceDraft;
        if (status == OutgoingInvoiceStatus.ISSUED) return App.Translations.CompanyInvoiceIssued;
        if (status == OutgoingInvoiceStatus.PARTIALLY_PAID) return App.Translations.CompanyInvoicePartiallyPaid;
        if (status == OutgoingInvoiceStatus.OVERDUE) return App.Translations.CompanyInvoiceOverdue;
        if (status == OutgoingInvoiceStatus.PAID) return App.Translations.CompanyInvoicePaid;
        if (status == OutgoingInvoiceStatus.CANCELLED) return App.Translations.CompanyInvoiceCancelled;
        return status?.Name ?? "";
    }

    public static string Team(string team) => string.IsNullOrEmpty(team) ? "" : string.Format(App.Translations.InboxTeam, team);

    public static string NextInvoice(CustomerSummary summary) =>
        summary == null || !summary.NextInvoice.HasValue ? "" : string.Format(App.Translations.CompanyNextInvoice, summary.NextInvoiceText);

    public static Customer OwnCustomer(AppDatabase db, IBusinessContext<UserProfile> ctx, Company company) => Scope.Intact(db, ctx, company)?.Customer;

    public static SupplierPriceList SupplierPrices(AppDatabase db, IBusinessContext<UserProfile> ctx, Company company)
    {
        var supplier = Scope.Own(db, ctx, company?.Supplier);
        return Scope.Of(db, ctx, db.SupplierPriceListSet).FirstOrDefault(l => l.Supplier == supplier);
    }
}
