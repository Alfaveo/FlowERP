namespace FlowERP;

public static class CompanyMerge
{
    public static Company Merge(AppDatabase db, IBusinessContext<UserProfile> ctx, Company duplicate, Company target)
    {
        if (duplicate == null || target == null || duplicate.Id == target.Id)
            throw new BusinessException(App.Translations.MsgCompanyMergeSame);

        if (!Scope.Belongs(db, ctx, duplicate, target) || duplicate.Tenant?.Id != target.Tenant?.Id)
            throw new BusinessException(App.Translations.MsgCompanyMergeOtherTenant);

        var id = duplicate.Id;
        var targetId = target.Id;
        var activities = db.ActivitySet.Where(x => x.Company != null && x.Company.Id == id).ToList();
        var attachments = db.AttachmentSet.Where(x => x.Company != null && x.Company.Id == id).ToList();
        var movements = db.BankMovementSet.Where(x => x.Company != null && x.Company.Id == id).ToList();
        var entries = db.FinanceEntrySet.Where(x => x.Company != null && x.Company.Id == id).ToList();
        var items = db.FinanceItemSet.Where(x => x.Company != null && x.Company.Id == id).ToList();
        var people = db.PersonSet.Where(x => x.Company != null && x.Company.Id == id).ToList();
        var contacts = db.ContactSet.Where(x => x.Company != null && x.Company.Id == id).ToList();
        var found = db.TemporaryCompanySet.Where(x => x.Company != null && x.Company.Id == id).ToList();
        var settings = db.InvoicingSettingsSet.Where(x => x.Company != null && x.Company.Id == id).ToList();
        var targetHasSettings = db.InvoicingSettingsSet.Any(x => x.Company != null && x.Company.Id == targetId);

        var customers = db.CustomerSet.Where(c => c.Company.Id == id).ToList();
        if (duplicate.Customer != null && !customers.Contains(duplicate.Customer))
            customers.Add(duplicate.Customer);
        var keptCustomer = target.Customer ?? db.CustomerSet.FirstOrDefault(c => c.Company.Id == targetId);
        var suppliers = db.SupplierSet.Where(s => s.Company.Id == id).ToList();
        if (duplicate.Supplier != null && !suppliers.Contains(duplicate.Supplier))
            suppliers.Add(duplicate.Supplier);
        var keptSupplier = target.Supplier ?? db.SupplierSet.FirstOrDefault(s => s.Company.Id == targetId);

        foreach (var x in activities) x.Company = target;
        foreach (var x in attachments) x.Company = target;
        foreach (var x in movements) x.Company = target;
        foreach (var x in entries) x.Company = target;
        foreach (var x in items) x.Company = target;
        foreach (var x in people) x.Company = target;
        foreach (var x in contacts) x.Company = target;
        foreach (var x in found) x.Company = target;
        foreach (var x in settings)
        {
            if (targetHasSettings) db.InvoicingSettingsSet.Delete(x);
            else { x.Company = target; targetHasSettings = true; }
        }

        foreach (var customer in customers)
        {
            if (keptCustomer == null) { customer.Company = target; keptCustomer = customer; }
            else if (customer.Id != keptCustomer.Id) MergeCustomer(db, customer, keptCustomer);
        }
        foreach (var supplier in suppliers)
        {
            if (keptSupplier == null) { supplier.Company = target; keptSupplier = supplier; }
            else if (supplier.Id != keptSupplier.Id) MergeSupplier(db, supplier, keptSupplier);
        }
        duplicate.Customer = null;
        duplicate.Supplier = null;
        if (keptCustomer != null) target.Customer = keptCustomer;
        if (keptSupplier != null) target.Supplier = keptSupplier;

        FillEmpty(duplicate, target);
        db.CompanySet.Delete(duplicate);
        db.SaveChanges();
        return target;
    }

    private static void MergeCustomer(AppDatabase db, Customer from, Customer into)
    {
        var id = from.Id;
        foreach (var x in db.SaleSet.Where(x => x.Customer.Id == id).ToList()) x.Customer = into;
        foreach (var x in db.SaleBuilderSet.Where(x => x.Customer != null && x.Customer.Id == id).ToList()) x.Customer = into;
        foreach (var x in db.SalesSubscriptionSet.Where(x => x.Customer.Id == id).ToList()) x.Customer = into;
        foreach (var x in db.CommunicationSet.Where(x => x.Customer != null && x.Customer.Id == id).ToList()) x.Customer = into;
        foreach (var x in db.StockIssueSet.Where(x => x.Customer.Id == id).ToList()) x.Customer = into;
        into.ItemPriceList ??= from.ItemPriceList;
        into.ServicePriceList ??= from.ServicePriceList;
        var intoId = into.Id;
        var haveLists = db.CustomerPriceListLinkSet.Where(x => x.Customer.Id == intoId).Select(x => x.PriceList.Id).ToList().ToHashSet();
        foreach (var link in db.CustomerPriceListLinkSet.Where(x => x.Customer.Id == id).ToList())
        {
            if (link.PriceList != null && haveLists.Add(link.PriceList.Id))
                link.Customer = into;
            else
                db.CustomerPriceListLinkSet.Delete(link);
        }
        foreach (var ind in db.CustomerIndividualPriceSet.Where(x => x.Customer.Id == id).ToList())
            ind.Customer = into;
        if (string.IsNullOrWhiteSpace(into.SupplierNumber)) into.SupplierNumber = from.SupplierNumber;
        db.CustomerSet.Delete(from);
    }

    private static void MergeSupplier(AppDatabase db, Supplier from, Supplier into)
    {
        var id = from.Id;
        foreach (var x in db.SupplierPriceListSet.Where(x => x.Supplier.Id == id).ToList()) x.Supplier = into;
        foreach (var x in db.CostRuleSet.Where(x => x.Supplier != null && x.Supplier.Id == id).ToList()) x.Supplier = into;
        foreach (var x in db.CommunicationSet.Where(x => x.Supplier != null && x.Supplier.Id == id).ToList()) x.Supplier = into;
        foreach (var x in db.IncomingInvoiceSet.Where(x => x.Supplier != null && x.Supplier.Id == id).ToList()) x.Supplier = into;
        foreach (var x in db.PurchaseSet.Where(x => x.Supplier.Id == id).ToList()) x.Supplier = into;
        foreach (var x in db.StockReceiptSet.Where(x => x.Supplier.Id == id).ToList()) x.Supplier = into;
        foreach (var x in db.QueueReservationItemSet.Where(x => x.Suppliers.Any(s => s.Id == id)).ToList())
        {
            x.Suppliers.Remove(from);
            if (!x.Suppliers.Contains(into)) x.Suppliers.Add(into);
        }
        if (into.PerformanceRating == PerformanceRating.UNKNOWN) into.PerformanceRating = from.PerformanceRating;
        db.SupplierSet.Delete(from);
    }

    private static void FillEmpty(Company from, Company into)
    {
        into.Email = Pick(into.Email, from.Email);
        into.Phone = Pick(into.Phone, from.Phone);
        into.IdentificationNumber = Pick(into.IdentificationNumber, from.IdentificationNumber);
        into.VATIdentificationNumber = Pick(into.VATIdentificationNumber, from.VATIdentificationNumber);
        into.VATIdentificationNumber_SK = Pick(into.VATIdentificationNumber_SK, from.VATIdentificationNumber_SK);
        into.Note = Pick(into.Note, from.Note);
        into.BankAccountNumber = Pick(into.BankAccountNumber, from.BankAccountNumber);
        into.BankCode = Pick(into.BankCode, from.BankCode);
        into.CrmId = Pick(into.CrmId, from.CrmId);
        into.BillingStreet = Pick(into.BillingStreet, from.BillingStreet);
        into.BillingCity = Pick(into.BillingCity, from.BillingCity);
        into.BillingPostalCode = Pick(into.BillingPostalCode, from.BillingPostalCode);
        into.ShippingStreet = Pick(into.ShippingStreet, from.ShippingStreet);
        into.ShippingCity = Pick(into.ShippingCity, from.ShippingCity);
        into.ShippingPostalCode = Pick(into.ShippingPostalCode, from.ShippingPostalCode);
        if (into.BillingCountry == Country.UNKNOWN) into.BillingCountry = from.BillingCountry;
        if (into.ShippingCountry == Country.UNKNOWN) into.ShippingCountry = from.ShippingCountry;
        into.Process ??= from.Process;
        into.IsCustomer = into.IsCustomer || from.IsCustomer;
        into.IsSupplier = into.IsSupplier || from.IsSupplier;
    }

    private static string Pick(string own, string other) => string.IsNullOrWhiteSpace(own) ? other : own;
}
