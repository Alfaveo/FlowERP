namespace FlowERP;

using faktAppLib = Alfaveo.FaktApp.Client;

public class InvoiceToFaktAppMapper
{

    public static decimal NetUnitPrice(OutgoingInvoiceItem line) =>
        line.DiscountPercent == 0m ? line.UnitPrice : Rounding.R2(line.UnitPrice * (100m - line.DiscountPercent) / 100m);

    public static faktAppLib.Enum.Unit? UnitOf(UnitOfMeasure uom)
    {
        if (uom == null) return null;
        var keys = new[] { uom.Symbol, uom.Name }.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).ToList();
        var fields = new Func<faktAppLib.Enum.UnitInfo, string>[] { u => u.Code, u => u.Name, u => u.Shortcut, u => u.CzechShortcut };
        foreach (var field in fields)
            foreach (var key in keys)
            {
                var hits = faktAppLib.Enum.UnitMap.Map.Where(m => string.Equals(field(m.Value), key, StringComparison.OrdinalIgnoreCase)).Select(m => m.Key).ToList();
                if (hits.Count > 0)
                    return hits.Contains(faktAppLib.Enum.Unit.Piece) ? faktAppLib.Enum.Unit.Piece : hits[0];
            }
        return null;
    }

    public static faktAppLib.Enum.Unit LineUnit(OutgoingInvoiceItem line) =>
        UnitOf(line.UnitOfMeasure)
        ?? (line.Service?.Type == ServiceType.SUBSCRIPTION ? null : UnitOf(line.Item?.UnitOfMeasure) ?? UnitOf(line.Service?.UnitOfMeasure))
        ?? faktAppLib.Enum.Unit.Piece;

    public static faktAppLib.Documents.OutgoingInvoice InvoiceToFaktAppDTO(AppDatabase db, OutgoingInvoice invoice)
    {
        var settings = TenantSettings.Of(db, invoice);
        var sale = invoice.SaleInvoiceBridges.FirstOrDefault().Sale;
        var invoicingSettings = InvoicingSettingsQuery.GetApplicableInvoicingSettings(db, sale);
        var company = sale.Customer.Company;

        var data = new faktAppLib.Documents.InvoiceData
        {
            PaymentStatus = invoice.Status == OutgoingInvoiceStatus.PAID
                ? faktAppLib.Enum.InvoicePaymentStatus.Paid
                : invoice.Status == OutgoingInvoiceStatus.PARTIALLY_PAID
                    ? faktAppLib.Enum.InvoicePaymentStatus.PartiallyPaid
                    : faktAppLib.Enum.InvoicePaymentStatus.Unpaid,
            DocumentState = invoice.Status == OutgoingInvoiceStatus.DRAFT
                ? faktAppLib.Enum.DocumentState.OutgoingDraft
                : invoice.Status == OutgoingInvoiceStatus.CANCELLED
                    ? faktAppLib.Enum.DocumentState.OutgoingCancelled
                    : faktAppLib.Enum.DocumentState.OutgoingIssued,

            IssueDate = invoice.IssueDate ?? DateTime.Now,
            TaxableDate = invoice.TaxPointDate != default
                ? invoice.TaxPointDate
                : (invoice.IssueDate != default
                    ? invoice.IssueDate
                    : DateTime.Now),
            DueDate = invoice.DueDate != default
                ? invoice.DueDate
                : (invoice.IssueDate != default
                    ? invoice.IssueDate?.AddDays(invoicingSettings?.StandardLeadTimesDays ?? 14)
                    : DateTime.Now.AddDays(14)),
            PaymentMeans = faktAppLib.Enum.PaymentMeans.PaymentToBankAccount,
            InvoiceDocumentType = faktAppLib.Enum.InvoiceDocumentType.Invoice,
            Currency = faktAppLib.Enum.CurrencyMap.Map.FirstOrDefault(c => c.Value.Code == invoice.SaleInvoiceBridges.FirstOrDefault().Sale.Currency.Code).Key,

            Note = InvoiceReferences.Note(invoicingSettings?.InvoiceNote ?? "", invoice, company, invoice.Tenant ?? sale.Tenant),

        };

        var file = new faktAppLib.Documents.DocumentFile
        {
            GeneratePdf = true,
            ReturnBytes = true,

        };

        var metaData = new faktAppLib.Shared.Metadata
        {
            DateCreated = invoice.DateCreated,
            UserCreated = invoice.CreatedBy.Name,
        };

        var account = BankAccounts.For(db, settings, Currencies.CodeOf(invoice.Currency, sale?.Currency));
        var bankAccount = account == null ? null : new faktAppLib.Shared.BankAccount
        {
            IBAN = account.IbanOrCzech,
            BankCode = account.BankCode,
            BasicPart = account.AccountNumber,
            OwnerName = account.AccountHolder,
            Prefix = account.AccountPrefix,
            BankBIC = account.Bic,
            BankName = account.BankName,
        };
        if (account == null)
            App.Log.Info($"[FaktApp] invoice {invoice.Number}: {settings?.Name} has no bank account in {invoice.Currency?.Code} - FaktApp assigns its own for the currency.");

        var profile = new faktAppLib.Shared.Contact
        {
            Name = settings.Name,
            Email = settings.Email,
            Phone = settings.PhoneNumber,
            PhoneNumber = settings.PhoneNumber,
            City = settings.City,
            Street = settings.Street,
            PostalCode = settings.PostalCode,
            Country = faktAppLib.Enum.CountryMap.Map
                .FirstOrDefault(c => (c.Value.CountryCode == settings.Country.CountryCode)
                    || (c.Value.Code == settings.Country.Code))
                .Key,
            VATIdentificationNumber = settings.VATIdentificationNumber,
            IdentificationNumber = settings.IdentificationNumber,
        };

        var partner = new faktAppLib.Shared.Contact
        {
            Name = company.Name,

            Email = Mailer.Recipients(company, BusinessDocumentType.INVOICE).FirstOrDefault() ?? company.Email,
            Phone = company.Phone,
            PhoneNumber = company.Phone,
            City = company.BillingCity,
            Street = company.BillingStreet,
            PostalCode = company.BillingPostalCode,
            Country = faktAppLib.Enum.CountryMap.Map
                .FirstOrDefault(c => (c.Value.Code == company.BillingCountry.Code)
                    || (c.Value.CountryCode == company.BillingCountry.CountryCode))
                .Key,
            ExternalId = company.Id.ToString(),
            VATIdentificationNumber = company.VATIdentificationNumber,
            IdentificationNumber = company.IdentificationNumber,
        };

        var lineItems = invoice.Items.Select(i => new { Line = i, Tax = VatRules.ForInvoiceLine(db, company, i) }).Select(x => new faktAppLib.Documents.LineItem
        {

            Id = CaseLines.FaktAppLineId(x.Line.FaktAppID),
            ExternalId = x.Line.Id.ToString(),
            Description = x.Line.Name,
            Note = x.Line.Description ?? "",
            Quantity = x.Line.Quantity,

            UnitPrice = x.Line.UnitPrice,
            Discount = x.Line.DiscountPercent == 0m ? (decimal?)null : x.Line.DiscountPercent,
            TaxRate = x.Tax?.VATRate ?? 21m,

            TaxType = x.Tax?.Code is { } tc
                ? Alfaveo.FaktApp.Client.Enum.TaxTypeMap.Map
                    .FirstOrDefault(m => m.Value.Code == tc).Key
                : null,
            Unit = LineUnit(x.Line),
        }).ToList();

        return new faktAppLib.Documents.OutgoingInvoice
        {
            Id = invoice.FaktAppID,
            ExternalId = invoice.Id.ToString(),
            Metadata = metaData,
            Data = data,
            LineItems = lineItems,
            Partner = partner,
            Profile = profile,
            BankAccount = bankAccount,
            File = file,
            AutoAssignBankAccount = true,
            AutoAssignInvoiceNumber = true,
        };
    }
}
