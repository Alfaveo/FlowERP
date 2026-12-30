namespace FlowERP;

using System;
using System.Linq;

public static class CostsUi
{

    public static IQueryable<CostCategory> Categories(IQueryable<CostCategory> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Scope.OfTenant(db, InvoicingUi.Current(db, ctx), set);

    public static bool MayChoose(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoiceItem line, CostCategory category)
    {
        if (line == null || category == null)
            return false;
        var own = line.CostCategory?.Id;
        return Categories(db.CostCategorySet, db, ctx).Any(c => c.Id == category.Id && (!c.Archived || c.Id == own));
    }

    public static CostCategory OwnCategory(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoiceItem line) =>
        Access.Can(ctx, db, Permission.CostsView) ? Scope.Own(db, ctx, line, r => r.CostCategory) : null;

    public static IQueryable<T> WithCostsView<T>(IQueryable<T> set, AppDatabase db, IBusinessContext<UserProfile> ctx) where T : class =>
        Access.Can(ctx, db, Permission.CostsView) ? set : set.Where(x => false);

    public static IQueryable<CostCategory> ChoosableCategories(IQueryable<CostCategory> set, AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoiceItem line)
    {
        Guid? own = Access.Can(ctx, db, Permission.CostsView) ? Scope.Own(db, ctx, line, r => r.CostCategory)?.Id : null;
        return Categories(set, db, ctx).Where(c => !c.Archived || c.Id == own);
    }

    public static IQueryable<FaktAppAccount> Accounts(IQueryable<FaktAppAccount> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Scope.OfTenant(db, InvoicingUi.Current(db, ctx), set);

    public static string AccountsText(CostCategory category) =>
        category == null ? "" : string.Join(", ", category.Accounts.OrderBy(a => a.Code).Select(a => a.Code));

    public static string CategoriesText(AppDatabase db, FaktAppAccount account) =>
        account == null ? "" : string.Join(", ", db.CostCategorySet.Where(c => c.Accounts.Any(a => a.Id == account.Id)).Select(c => c.Name).ToList());

    public static bool CanClassify(IncomingInvoice invoice) => invoice != null && invoice.Status != IncomingInvoiceStatus.CANCELLED;

    public static bool CanSuggest(IncomingInvoice invoice) =>
        CanClassify(invoice) && AiGateway.IsConfiguredFor(invoice.Tenant?.Settings) && invoice.Items.Any(l => !CostClassifier.IsDone(l));

    public static bool CanConfirm(IncomingInvoice invoice) =>
        CanClassify(invoice) && invoice.Items.Any() && invoice.Items.Any(l => !CostClassifier.IsDone(l))

        && invoice.Items.All(l => l.CostCategory != null || CostClassifier.SuggestedCodeInNote(l) != null);

    public static string InvoicePath(IncomingInvoice invoice) =>
        AppUrls.Path(App.Urls.Pages.Incoming_Invoice_detail.Generate(invoice));

    public static string LineAmountText(IncomingInvoiceItem line)
    {
        if (line == null)
            return "";
        var net = Fin.Net(line.Quantity, line.UnitPrice, line.DiscountPercent);
        return $"{InvoiceDocument.Qty(line.Quantity)} × {InvoiceDocument.Num(line.UnitPrice)} = " + string.Format(App.Translations.MsgFinNetExclVat, InvoiceDocument.Num(net), line.Invoice?.Currency?.Code);
    }

    public static string LineInvoiceText(IncomingInvoiceItem line)
    {
        if (line == null)
            return "";
        var invoice = line.Invoice;
        var supplier = PurchaseCases.SupplierOf(invoice)?.Name;
        return string.Format(App.Translations.MsgFinLineInvoice, invoice?.Number, supplier) + (line.Account != null ? ", " + string.Format(App.Translations.MsgFinLineAccount, line.Account.Code) : "");
    }
}
