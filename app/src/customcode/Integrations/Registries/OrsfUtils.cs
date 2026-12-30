namespace FlowERP;

using System.Linq;

public static class OrsfUtils
{
    public static void CreateNameSelector(AppDatabase db, Company company)
    {
        if (company == null || string.IsNullOrEmpty(company.Name))
            throw new NullReferenceException();
        CompanyRegistry.PickByName(db, company, OrsfClient.Search(company.Name, 10, 0).Hits,
            hit => SelectByIco(db, hit.Ico, company),
            hit => new TemporaryCompany
            {
                Name = hit.Name ?? "",
                IdentificationNumber = hit.Ico ?? "",
                VATIdentificationNumber = hit.IcDph ?? "",
                PayVat = hit.IsVatPayer,
                BillingCity = hit.City ?? "",
                BillingCountry = Country.SLOVAKIA,
            });
    }

    public static void SelectByIco(AppDatabase db, string ico, Company company)
    {
        var result = OrsfClient.GetByIco(ico);
        if (result == null)
            return;

        company.Name = result.Name ?? "";
        company.IdentificationNumber = CompanyRegistry.Compact(result.Ico);
        company.VATIdentificationNumber_SK = CompanyRegistry.Compact(result.Dic);
        company.VATIdentificationNumber = CompanyRegistry.Compact(result.IcDph);
        company.BillingStreet = result.Street ?? "";
        company.BillingCity = result.City ?? "";
        company.BillingPostalCode = result.Psc ?? "";
        company.BillingCountry = Country.SLOVAKIA;

        CompanyRegistry.ClearCandidates(db, company);
        db.SaveChanges();
    }
}
