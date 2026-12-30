namespace FlowERP;

public static class CompanyRules
{

    public static bool CanCreate(Company company, IBusinessContext<UserProfile> ctx)
    {
        if (TenantContext.IsPartnerCall(ctx) && string.IsNullOrWhiteSpace(company?.Name))
            throw new BusinessException("A company needs a name - send name.");
        return true;
    }

    public static bool CanUpdate(Company company, IBusinessContext<UserProfile> ctx) => CanCreate(company, ctx);

    public static bool CanDelete(AppDatabase db, Company company)
    {
        if (company == null) return false;
        var id = company.Id;
        return !db.SaleSet.Any(s => s.Customer.Company.Id == id)
            && !db.PurchaseSet.Any(p => p.Supplier.Company.Id == id)
            && !db.IncomingInvoiceSet.Any(i => i.Supplier != null && i.Supplier.Company.Id == id)
            && !db.FinanceEntrySet.Any(e => e.Company != null && e.Company.Id == id)
            && !db.FinanceItemSet.Any(e => e.Company != null && e.Company.Id == id)
            && !db.BankMovementSet.Any(m => m.Company != null && m.Company.Id == id);
    }

    public static bool MayAddContact(AppDatabase db, IBusinessContext<UserProfile> ctx, Company company, Contact contact) =>
        contact != null && Scope.Belongs(db, ctx, contact.Company) && Scope.MayWrite(db, ctx, contact);
}
