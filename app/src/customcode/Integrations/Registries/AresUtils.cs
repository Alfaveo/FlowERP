#nullable enable annotations

namespace FlowERP;

public static class AresUtils
{
    public static void SelectByIco(AppDatabase db, string ico, Company company)
    {
        var country = company.BillingCountry ?? Country.UNKNOWN;
        var subject = (country == Country.CZECH_REPUBLIC || country == Country.UNKNOWN) && IsCzechIco(ico) ? AresClient.GetSubjectByIco(ico) : null;
        if (subject == null)
            throw new BusinessException(string.Format(App.Translations.MsgIntRegistryNotFound, ico));
        Fill(db, company, subject, country);
    }

    public static void CreateNameSelector(AppDatabase db, Company company)
    {
        if (company == null)
            throw new NullReferenceException();
        if (string.IsNullOrEmpty(company.Name))
            return;
        var country = company.BillingCountry ?? Country.UNKNOWN;
        CompanyRegistry.PickByName(db, company, AresClient.SearchSubjectsByName(company.Name),
            subject =>
            {
                CompanyRegistry.ClearCandidates(db, company);
                Fill(db, company, subject, country);
            },
            subject => new TemporaryCompany
            {
                Name = subject.ObchodniJmeno ?? "",
                IdentificationNumber = subject.Ico ?? "",
                VATIdentificationNumber = subject.dic ?? "",
                PayVat = PaysVat(subject),
                BillingStreet = FormatAresStreet(subject.sidlo),
                BillingCity = subject.sidlo?.nazevObce ?? "",
                BillingPostalCode = PostalCode(subject.sidlo),
                BillingCountry = Country.CZECH_REPUBLIC,
            });
    }

    private static bool IsCzechIco(string ico) => !string.IsNullOrEmpty(ico) && ico.Length == 8 && ico.All(char.IsDigit);

    private static bool PaysVat(AresDto.SubjektApiResponse subject) => subject.seznamRegistraci?.stavZdrojeDph == "AKTIVNI";

    private static string PostalCode(AresDto.Sidlo? sidlo) => sidlo != null && sidlo.psc > 0 ? sidlo.psc.ToString() : "";

    public static string FormatAresStreet(AresDto.Sidlo? sidlo)
    {
        if (sidlo == null)
            return "";
        var house = sidlo.cisloDomovni;
        var orientation = sidlo.cisloOrientacni;
        var number = house > 0 && orientation > 0 ? $"{house}/{orientation}" : house > 0 ? $"{house}" : orientation > 0 ? $"{orientation}" : "";
        if (!string.IsNullOrEmpty(sidlo.nazevUlice))
            return number.Length == 0 ? sidlo.nazevUlice : $"{sidlo.nazevUlice} {number}";
        if (house > 0)
            return $"building {number}";
        return orientation > 0 ? $"street no. {number}" : "";
    }

    private static void Fill(AppDatabase db, Company company, AresDto.SubjektApiResponse subject, Country country)
    {
        var street = FormatAresStreet(subject.sidlo);
        var city = subject.sidlo?.nazevObce ?? "";
        var postal = PostalCode(subject.sidlo);
        var resolvedCountry = country == Country.UNKNOWN ? Country.CZECH_REPUBLIC : country;

        company.Name = subject.ObchodniJmeno ?? "";
        company.IdentificationNumber = subject.Ico ?? "";
        company.VATIdentificationNumber = subject.dic ?? "";

        company.BillingStreet = street;
        company.BillingCity = city;
        company.BillingPostalCode = postal;
        company.BillingCountry = resolvedCountry;

        company.ShippingStreet = street;
        company.ShippingCity = city;
        company.ShippingPostalCode = postal;
        company.ShippingCountry = resolvedCountry;

        company.UpdatedFromAres = DateTime.Now;
        EnsureInvoicingSettings(db, company, PaysVat(subject));
    }

    public static void EnsureInvoicingSettings(AppDatabase db, Company company, bool payVat)
    {
        var existing = db.InvoicingSettingsSet.FirstOrDefault(s => s.Company == company);
        if (existing != null)
        {
            if (payVat) existing.PayVat = true;
            return;
        }

        var globalSettings = InvoicingSettingsQuery.GetDefaultSettings(db, company?.Tenant);

        db.InvoicingSettingsSet.Add(new InvoicingSettings
        {
            Company = company,
            Currency = globalSettings?.Currency ?? db.CurrencySet.FirstOrDefault(c => c.IsDefault),
            InvoiceNote = "",
            IsDefault = false,
            PayVat = payVat ? true : globalSettings?.PayVat ?? true,
            StandardDeliveryTimeDays = globalSettings?.StandardDeliveryTimeDays ?? 14,
            StandardLeadTimesDays = globalSettings?.StandardLeadTimesDays ?? 14,
            StandardRequiredDays = globalSettings?.StandardRequiredDays ?? 14,
        });
    }
}
