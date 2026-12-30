namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class XlsxCompaniesImporter
{

    public static ReportResult ImportReport(AppDatabase db, IBusinessContext<UserProfile> ctx, IDocument document)
    {
        var result = Import(db, ctx, document);

        if (result.NewCompanyNames.Count == 0 &&
            result.UpdatedCompanyNames.Count == 0 &&
            result.SkippedRows.Count == 0)
            return null;

        int maxRows = Math.Max(
            result.NewCompanyNames.Count,
            Math.Max(
                result.UpdatedCompanyNames.Count,
                result.SkippedRows.Count
            )
        );

        var rows = new List<ReportResult.Row>();

        for (int i = 0; i < maxRows; i++)
        {
            var newCompany = i < result.NewCompanyNames.Count
                ? result.NewCompanyNames[i]
                : "";

            var updatedCompany = i < result.UpdatedCompanyNames.Count
                ? result.UpdatedCompanyNames[i]
                : "";

            var skippedRow = i < result.SkippedRows.Count
                ? result.SkippedRows[i]
                : "";

            rows.Add(new ReportResult.Row(new string[] {
                newCompany,
                updatedCompany,
                skippedRow
            }));
        }

        return new ReportResult(
            new[] {
                new ReportResult.Column(App.Translations.NewCompanies),
                new ReportResult.Column(App.Translations.UpdatedCompanies),
                new ReportResult.Column(App.Translations.SkippedRows)
            },
            rows.ToArray(),
            App.Translations.SummaryOfImportedCompanies
        );
    }

    public static CompaniesImportResult Import(AppDatabase db, IBusinessContext<UserProfile> ctx, IDocument document)
    {

        using var origin = Origins.As(Origin.IMPORT, Origins.CompaniesImport);
        var ctxUser = ctx.User;
        var companiesFromFile = XlsxImporter.ImportData<XlsxCompany>(document);
        ValidateDuplicates(companiesFromFile);

        var tenant = TenantContext.RequireCurrent(db, ctx);
        var existingCompanies = Scope.Of(db, ctx, db.CompanySet).ToList();

        var result = new CompaniesImportResult
        {
            NewCompanyNames = new List<string>(),
            UpdatedCompanyNames = new List<string>(),
            SkippedRows = new List<string>()
        };
        foreach (XlsxCompany imported in companiesFromFile)
            ImportRow(db, imported, existingCompanies, tenant, ctxUser, result);
        return result;
    }

    private static void ValidateDuplicates(IEnumerable<XlsxCompany> companiesFromFile)
    {
        var companiesWithIco = companiesFromFile
            .Where(c => !string.IsNullOrWhiteSpace(c.RegistrationNumber))
            .ToList();
        XlsxImporter.ValidateDuplicatesInImport<XlsxCompany, string>(companiesWithIco, c => c.RegistrationNumber.Trim());

        var companiesWithoutIcoButWithDic = companiesFromFile
            .Where(c => string.IsNullOrWhiteSpace(c.RegistrationNumber) && !string.IsNullOrWhiteSpace(c.VATNumber))
            .ToList();
        XlsxImporter.ValidateDuplicatesInImport<XlsxCompany, string>(companiesWithoutIcoButWithDic, c => c.VATNumber.Trim());
    }

    private static void ImportRow(AppDatabase db, XlsxCompany imported, List<Company> existingCompanies, Tenant tenant, BusinessUser<UserProfile> ctxUser, CompaniesImportResult result)
    {
        if (string.IsNullOrWhiteSpace(imported.RegistrationNumber) &&
            string.IsNullOrWhiteSpace(imported.VATNumber) &&
            string.IsNullOrWhiteSpace(imported.Name))
            return;

        if (string.IsNullOrWhiteSpace(imported.RegistrationNumber) &&
            string.IsNullOrWhiteSpace(imported.VATNumber))
        {
            result.SkippedRows.Add(string.Format(App.Translations.MsgExpRowNoNumbers, imported.Name ?? App.Translations.MsgExpNoName));
            return;
        }

        var shipStreet = FirstNonEmpty(imported.ShippingStreet, imported.BillingStreet);
        var shipCity = FirstNonEmpty(imported.ShippingCity, imported.BillingCity);
        var shipZip = FirstNonEmpty(imported.ShippingZipCode, imported.BillingZipCode);
        var shipCountry = FirstNonEmpty(imported.ShippingCountry, imported.BillingCountry);

        var match = FindMatch(existingCompanies, imported);
        if (match != null)
        {
            if (CheckAndUpdateExistingCompanyFields(match, imported, shipStreet, shipCity, shipZip, shipCountry, ctxUser))
                result.UpdatedCompanyNames.Add(match.Name);
            return;
        }

        db.CompanySet.Add(NewCompany(imported, shipStreet, shipCity, shipZip, shipCountry, tenant, ctxUser));
        result.NewCompanyNames.Add(imported.Name ?? App.Translations.MsgExpNoName);
    }

    private static Company FindMatch(List<Company> existingCompanies, XlsxCompany imported)
    {
        Company match = null;
        if (!string.IsNullOrWhiteSpace(imported.RegistrationNumber))
        {
            match = existingCompanies.FirstOrDefault(c =>
                !string.IsNullOrEmpty(c.IdentificationNumber) &&
                c.IdentificationNumber.Trim() == imported.RegistrationNumber.Trim());
        }
        if (match == null && !string.IsNullOrWhiteSpace(imported.VATNumber))
        {
            match = existingCompanies.FirstOrDefault(c =>
                !string.IsNullOrEmpty(c.VATIdentificationNumber) &&
                c.VATIdentificationNumber.Trim() == imported.VATNumber.Trim());
        }
        if (match == null && !string.IsNullOrWhiteSpace(imported.Name))
        {
            match = existingCompanies.FirstOrDefault(c =>
                !string.IsNullOrWhiteSpace(c.Name) &&
                c.Name.Trim().Equals(imported.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        return match;
    }

    private static Company NewCompany(XlsxCompany imported, string shipStreet, string shipCity, string shipZip, string shipCountry, Tenant tenant, BusinessUser<UserProfile> ctxUser) =>
        new Company
        {
            Name = imported.Name ?? "",
            IdentificationNumber = imported.RegistrationNumber ?? "",
            VATIdentificationNumber = imported.VATNumber ?? "",
            Email = imported.Email ?? "",
            Phone = imported.Phone ?? "",

            ShippingStreet = shipStreet ?? "",
            ShippingCity = shipCity ?? "",
            ShippingPostalCode = shipZip ?? "",
            ShippingCountry = MatchCountry(shipCountry),

            BillingStreet = imported.BillingStreet ?? "",
            BillingCity = imported.BillingCity ?? "",
            BillingPostalCode = imported.BillingZipCode ?? "",
            BillingCountry = MatchCountry(imported.BillingCountry),

            BankAccountNumber = imported.BankAccountNumber ?? "",
            BankCode = imported.BankCode ?? "",

            ReviewStatus = ReviewStatus.IS_UNKNOWN,
            Tenant = tenant,
            TenantCode = tenant.Code,

            CreatedBy = ctxUser,
            ModifiedBy = ctxUser,
            DateCreated = DateTime.Now,
            DateModified = DateTime.Now
        };

    public class CompaniesImportResult
    {
        public List<string> NewCompanyNames { get; set; }
        public List<string> UpdatedCompanyNames { get; set; }
        public List<string> SkippedRows { get; set; }
    }

    private static bool CheckAndUpdateExistingCompanyFields(
        Company existing, XlsxCompany imported,
        string shipStreet, string shipCity, string shipZip, string shipCountry,
        BusinessUser<UserProfile> user)
    {
        var modified = false;

        modified |= UpdateString(v => existing.Name = v, existing.Name, imported.Name);
        modified |= UpdateString(v => existing.IdentificationNumber = v, existing.IdentificationNumber, imported.RegistrationNumber);
        modified |= UpdateString(v => existing.VATIdentificationNumber = v, existing.VATIdentificationNumber, imported.VATNumber);
        modified |= UpdateString(v => existing.Email = v, existing.Email, imported.Email);
        modified |= UpdateString(v => existing.Phone = v, existing.Phone, imported.Phone);

        modified |= UpdateString(v => existing.ShippingStreet = v, existing.ShippingStreet, shipStreet);
        modified |= UpdateString(v => existing.ShippingCity = v, existing.ShippingCity, shipCity);
        modified |= UpdateString(v => existing.ShippingPostalCode = v, existing.ShippingPostalCode, shipZip);
        modified |= UpdateCountry(v => existing.ShippingCountry = v, existing.ShippingCountry, shipCountry);

        modified |= UpdateString(v => existing.BillingStreet = v, existing.BillingStreet, imported.BillingStreet);
        modified |= UpdateString(v => existing.BillingCity = v, existing.BillingCity, imported.BillingCity);
        modified |= UpdateString(v => existing.BillingPostalCode = v, existing.BillingPostalCode, imported.BillingZipCode);
        modified |= UpdateCountry(v => existing.BillingCountry = v, existing.BillingCountry, imported.BillingCountry);

        modified |= UpdateString(v => existing.BankAccountNumber = v, existing.BankAccountNumber, imported.BankAccountNumber);
        modified |= UpdateString(v => existing.BankCode = v, existing.BankCode, imported.BankCode);

        if (modified)
        {
            existing.ModifiedBy = user;
            existing.DateModified = DateTime.Now;
        }

        return modified;
    }

    private static bool UpdateString(Action<string> setter, string current, string imported)
    {
        if (string.IsNullOrWhiteSpace(imported)) return false;
        if (current == imported) return false;
        setter(imported);
        return true;
    }

    private static bool UpdateCountry(Action<Country> setter, Country current, string importedCode)
    {
        if (string.IsNullOrWhiteSpace(importedCode)) return false;
        var resolved = MatchCountry(importedCode);
        if (resolved == current) return false;
        setter(resolved);
        return true;
    }

    private static Country MatchCountry(string countryCode)
    {
        return Country.AllEntries.FirstOrDefault(c => c.CountryCode == countryCode || Countries.EnglishName(c) == countryCode || c.Code == countryCode) ?? Country.UNKNOWN;
    }

    private static string FirstNonEmpty(string primary, string fallback)
    {
        return !string.IsNullOrWhiteSpace(primary) ? primary : fallback;
    }
}
