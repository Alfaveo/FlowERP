namespace FlowERP;

public class XlsxCompany
{
    [ExcelColumn("Name")]
    public string Name { get; set; }

    [ExcelColumn("Email")]
    public string Email { get; set; }

    [ExcelColumn("Phone")]
    public string Phone { get; set; }

    [ExcelColumn("Identification Number")]
    public string RegistrationNumber { get; set; }

    [ExcelColumn("Vat Number")]
    public string VATNumber { get; set; }

    [ExcelColumn("Street")]
    public string BillingStreet { get; set; }

    [ExcelColumn("City")]
    public string BillingCity { get; set; }

    [ExcelColumn("Zip Code")]
    public string BillingZipCode { get; set; }

    [ExcelColumn("Country")]
    public string BillingCountry { get; set; }

    [ExcelColumn("ShippingStreet")]
    public string ShippingStreet { get; set; }

    [ExcelColumn("Shipping City")]
    public string ShippingCity { get; set; }

    [ExcelColumn("ShippingZipcode")]
    public string ShippingZipCode { get; set; }

    [ExcelColumn("Shipping Country")]
    public string ShippingCountry { get; set; }

    [ExcelColumn("Account Number")]
    public string BankAccountNumber { get; set; }

    [ExcelColumn("Bank Code")]
    public string BankCode { get; set; }
}
