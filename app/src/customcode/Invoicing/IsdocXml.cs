namespace FlowERP;

using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml;

public static class IsdocXml
{
    public const string Namespace = "http://isdoc.cz/namespace/2013";
    public const string Version = "6.0.2";

    public static byte[] Build(InvoiceDocument d)
    {
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, IndentChars = "  " };
        using var ms = new System.IO.MemoryStream();
        using (var w = XmlWriter.Create(ms, settings))
        {
            w.WriteStartDocument();
            w.WriteStartElement("Invoice", Namespace);
            w.WriteAttributeString("version", Version);
            El(w, "DocumentType", d.IsCreditNote ? "2" : "1");
            El(w, "ID", d.Number);
            El(w, "UUID", d.Id.ToString("D").ToUpperInvariant());
            El(w, "IssuingSystem", "FlowERP");
            El(w, "IssueDate", Day(d.IssueDate));
            El(w, "TaxPointDate", Day(d.TaxPointDate));
            El(w, "VATApplicable", d.VatPayer ? "true" : "false");
            El(w, "ElectronicPossibilityAgreementReference", "");
            if (d.Note.Length > 0) El(w, "Note", d.Note);
            var foreign = !string.Equals(d.Currency, "CZK", StringComparison.OrdinalIgnoreCase);
            El(w, "LocalCurrencyCode", foreign ? d.Currency.ToUpperInvariant() : "CZK");
            El(w, "CurrRate", "1");
            El(w, "RefCurrRate", "1");

            Party(w, "AccountingSupplierParty", d.Seller);
            Party(w, "AccountingCustomerParty", d.Buyer);

            if (d.IsCreditNote && d.OriginalNumber.Length > 0)
            {
                w.WriteStartElement("OriginalDocumentReferences");
                w.WriteStartElement("OriginalDocumentReference");
                El(w, "ID", d.OriginalNumber);
                if (d.OriginalIssueDate != null) El(w, "IssueDate", Day(d.OriginalIssueDate.Value));
                w.WriteEndElement();
                w.WriteEndElement();
            }

            w.WriteStartElement("InvoiceLines");
            foreach (var l in d.Lines)
            {
                w.WriteStartElement("InvoiceLine");
                El(w, "ID", l.Number.ToString(CultureInfo.InvariantCulture));
                w.WriteStartElement("InvoicedQuantity");
                if (l.Unit.Length > 0) w.WriteAttributeString("unitCode", l.Unit);
                w.WriteString(Amount(l.Quantity, 4));
                w.WriteEndElement();
                El(w, "LineExtensionAmount", Amount(l.Net));
                El(w, "LineExtensionAmountTaxInclusive", Amount(l.Gross));
                El(w, "LineExtensionTaxAmount", Amount(l.Vat));
                El(w, "UnitPrice", Amount(l.UnitPrice, 4));
                El(w, "UnitPriceTaxInclusive", Amount(l.UnitPrice * (1m + l.VatRate / 100m), 4));
                w.WriteStartElement("ClassifiedTaxCategory");
                El(w, "Percent", Amount(l.VatRate));
                El(w, "VATCalculationMethod", "0");
                w.WriteEndElement();
                w.WriteStartElement("Item");
                El(w, "Description", l.Name);
                w.WriteEndElement();
                w.WriteEndElement();
            }
            w.WriteEndElement();

            w.WriteStartElement("TaxTotal");
            foreach (var g in d.VatGroups)
            {
                w.WriteStartElement("TaxSubTotal");
                El(w, "TaxableAmount", Amount(g.Base));
                El(w, "TaxAmount", Amount(g.Vat));
                El(w, "TaxInclusiveAmount", Amount(g.Total));
                El(w, "AlreadyClaimedTaxableAmount", "0");
                El(w, "AlreadyClaimedTaxAmount", "0");
                El(w, "AlreadyClaimedTaxInclusiveAmount", "0");
                El(w, "DifferenceTaxableAmount", Amount(g.Base));
                El(w, "DifferenceTaxAmount", Amount(g.Vat));
                El(w, "DifferenceTaxInclusiveAmount", Amount(g.Total));
                w.WriteStartElement("TaxCategory");
                El(w, "Percent", Amount(g.Rate));
                w.WriteEndElement();
                w.WriteEndElement();
            }
            El(w, "TaxAmount", Amount(d.TotalVat));
            w.WriteEndElement();

            w.WriteStartElement("LegalMonetaryTotal");
            El(w, "TaxExclusiveAmount", Amount(d.TotalWithoutVat));
            El(w, "TaxInclusiveAmount", Amount(d.TotalWithVat));
            El(w, "AlreadyClaimedTaxExclusiveAmount", "0");
            El(w, "AlreadyClaimedTaxInclusiveAmount", "0");
            El(w, "DifferenceTaxExclusiveAmount", Amount(d.TotalWithoutVat));
            El(w, "DifferenceTaxInclusiveAmount", Amount(d.TotalWithVat));
            El(w, "PayableRoundingAmount", "0");
            El(w, "PaidDepositsAmount", "0");
            El(w, "PayableAmount", Amount(d.TotalWithVat));
            w.WriteEndElement();

            if (!d.IsCreditNote && (d.Iban.Length > 0 || d.AccountDisplay.Length > 0))
            {
                w.WriteStartElement("PaymentMeans");
                w.WriteStartElement("Payment");
                El(w, "PaidAmount", Amount(d.TotalWithVat));
                El(w, "PaymentMeansCode", "42");
                w.WriteStartElement("Details");
                El(w, "PaymentDueDate", Day(d.DueDate));
                var account = d.AccountDisplay.Split('/');
                El(w, "ID", account[0]);
                El(w, "BankCode", account.Length > 1 ? account[1] : "");
                El(w, "Name", d.BankName);
                El(w, "IBAN", d.Iban);
                El(w, "BIC", d.Bic);
                El(w, "VariableSymbol", d.VariableSymbol);
                w.WriteEndElement();
                w.WriteEndElement();
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndDocument();
        }
        return ms.ToArray();
    }

    public static string FileName(InvoiceDocument d) => Safe(d.Number) + ".isdoc";

    public static string Safe(string number)
    {
        var s = new string((number ?? "doc").Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());
        return s.Length == 0 ? "doc" : s;
    }

    private static void Party(XmlWriter w, string element, InvoiceDocument.Party p)
    {
        w.WriteStartElement(element);
        w.WriteStartElement("Party");
        w.WriteStartElement("PartyIdentification");
        El(w, "ID", p.Ico);
        w.WriteEndElement();
        w.WriteStartElement("PartyName");
        El(w, "Name", p.Name);
        w.WriteEndElement();
        w.WriteStartElement("PostalAddress");
        El(w, "StreetName", p.Street);
        El(w, "BuildingNumber", "");
        El(w, "CityName", p.City);
        El(w, "PostalZone", p.PostalCode);
        w.WriteStartElement("Country");
        El(w, "IdentificationCode", p.CountryCode);
        El(w, "Name", p.CountryName);
        w.WriteEndElement();
        w.WriteEndElement();
        if (p.Dic.Length > 0)
        {
            w.WriteStartElement("PartyTaxScheme");
            El(w, "CompanyID", p.Dic);
            El(w, "TaxScheme", "VAT");
            w.WriteEndElement();
        }
        if (p.Email.Length > 0 || p.Phone.Length > 0)
        {
            w.WriteStartElement("Contact");
            if (p.Phone.Length > 0) El(w, "Telephone", p.Phone);
            if (p.Email.Length > 0) El(w, "ElectronicMail", p.Email);
            w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void El(XmlWriter w, string name, string value)
    {
        w.WriteStartElement(name);
        w.WriteString(value ?? "");
        w.WriteEndElement();
    }

    private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Amount(decimal v, int decimals = 2) => Math.Round(v, decimals, MidpointRounding.AwayFromZero).ToString("0." + new string('#', decimals), CultureInfo.InvariantCulture);
}
