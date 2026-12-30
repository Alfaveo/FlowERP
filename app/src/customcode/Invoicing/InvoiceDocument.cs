namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public sealed class InvoiceDocument
{
    public const string KindInvoice = "INVOICE";
    public const string KindCreditNote = "CREDIT_NOTE";
    public const string KindInvoiceEmail = "INVOICE_EMAIL";

    public const string KindOffer = "OFFER";
    public bool IsOffer => Kind == KindOffer;
    public DateTime? ValidUntil;
    public string Conditions = "";

    public string Project = "", Intro = "";

    public sealed class Party
    {
        public string Name = "", Ico = "", Dic = "", Street = "", City = "", PostalCode = "", CountryCode = "", CountryName = "", Email = "", Phone = "";
        public IEnumerable<string> AddressLines()
        {
            if (!string.IsNullOrWhiteSpace(Street)) yield return Street;
            var cityLine = (PostalCode + " " + City).Trim();
            if (cityLine.Length > 0) yield return cityLine;
            if (!string.IsNullOrWhiteSpace(CountryName)) yield return CountryName;
        }
    }

    public sealed class Line
    {
        public int Number;
        public string Name = "", Description = "", Unit = "";
        public decimal Quantity, UnitPrice, DiscountPercent, VatRate, Net, Vat, Gross;
        public string TaxCode = "";
        public int IsdocVatCategory;
        public Guid ItemId;
    }

    public sealed class VatGroup
    {
        public decimal Rate, Base, Vat, Total;
    }

    public Guid Id;
    public string Kind = KindInvoice;
    public bool IsCreditNote => Kind == KindCreditNote;
    public string Number = "";
    public DateTime IssueDate, TaxPointDate, DueDate;
    public string Currency = "CZK";
    public string Language = "en";
    public Party Seller = new Party();
    public Party Buyer = new Party();
    public List<Line> Lines = new List<Line>();
    public List<VatGroup> VatGroups = new List<VatGroup>();
    public decimal TotalWithoutVat, TotalVat, TotalWithVat;
    public bool VatPayer = true;

    public bool ReverseCharge => VatPayer && Lines.Any(l => l.TaxCode == TaxType.VAT_REVERSE_CHARGE.Code);
    public string VariableSymbol = "";
    public string BankName = "", AccountDisplay = "", Iban = "", Bic = "";
    public string QrPayload;
    public PaymentQr.Kind QrKind = PaymentQr.Kind.None;
    public string Title = "", Header = "", Footer = "", Note = "";
    public string OriginalNumber = "", Reason = "";
    public DateTime? OriginalIssueDate;
    public byte[] Logo, Signature;
    public string TenantCode = "";
    public Dictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool FromTemplate;

    public string TemplateLanguage = "";

    public bool IssuedBeforeLanguages;

    public string WrittenIn => FromTemplate ? TemplateLanguage
        : !IssuedBeforeLanguages && (IsOffer ? OfferLabels : TaxLabels).ContainsKey(Language ?? "") ? Language : "en";

    public string L(string key) => Label(key).Text;

    public string LabelLanguage(string key) => Label(key).Language;

    private (string Text, string Language) Label(string key)
    {
        if (Labels.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v)) return (v, TemplateLanguage);

        var own = IsOffer ? OfferLabels : FromTemplate || IssuedBeforeLanguages ? null : TaxLabels;
        if (own != null && own.TryGetValue(Language ?? "", out var lang) && lang.TryGetValue(key, out var b)) return (b, Language);
        return (DefaultLabels.TryGetValue(key, out var d) ? d : key, "en");
    }

    public static readonly Dictionary<string, Dictionary<string, string>> TaxLabels = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
    {

    };

    public static readonly Dictionary<string, Dictionary<string, string>> OfferLabels = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
    {

    };

    public static readonly Dictionary<string, string> DefaultLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["title_invoice"] = "Invoice - tax document",
        ["title_credit_note"] = "Credit note - corrective tax document",
        ["number"] = "Number",
        ["issue_date"] = "Issue date",
        ["tax_point_date"] = "Date of taxable supply",
        ["due_date"] = "Due date",
        ["supplier"] = "Supplier",
        ["customer"] = "Customer",
        ["ico"] = "Reg. No.",
        ["dic"] = "VAT No.",
        ["item"] = "Item",
        ["quantity"] = "Quantity",
        ["unit_price"] = "Unit price",
        ["vat_rate"] = "VAT %",
        ["net"] = "Net",
        ["vat"] = "VAT",
        ["total"] = "Total",

        ["discount"] = "discount",
        ["line_free"] = "within the SLA / free of charge",
        ["vat_recap"] = "VAT summary",
        ["rate"] = "Rate",
        ["base"] = "Tax base",
        ["total_payable"] = "Total to pay",
        ["total_credit"] = "Total credited",
        ["payment"] = "Payment",
        ["bank"] = "Bank",
        ["account"] = "Account",
        ["iban"] = "IBAN",
        ["bic"] = "BIC",
        ["variable_symbol"] = "Variable symbol",
        ["qr"] = "QR payment",
        ["original_invoice"] = "Corrects invoice",
        ["reason"] = "Reason",
        ["not_vat_payer"] = "The supplier is not a VAT payer.",
        ["reverse_charge"] = "Reverse charge: VAT to be accounted for by the customer (Article 196 of Directive 2006/112/EC).",
        ["signature"] = "Issued by",
        ["page"] = "Page",
        ["email_subject"] = "Invoice {number} from {seller}",
        ["email_body"] = "Hello,\n\nplease find invoice {number} of {total} attached (PDF and ISDOC). You can also open it, with the QR payment, here:\n{link}\n\nKind regards\n{seller}",
        ["public_title"] = "Invoice {number}",
        ["download_pdf"] = "Download PDF",
        ["download_isdoc"] = "Download ISDOC",
        ["link_invalid"] = "This invoice link is not valid.",
        ["title_offer"] = "Offer",
        ["offer_date"] = "Offer date",
        ["valid_until"] = "Valid until",
        ["total_offer"] = "Total incl. VAT",
        ["total_net"] = "Total excl. VAT",
        ["note"] = "Note",
        ["conditions"] = "Conditions",
        ["offer_email_subject"] = "Offer \"{project}\" - {seller}",
        ["offer_email_body"] = "Hello,\n\nhere is our offer.\n\n{intro}\n\nThe full scope of work is behind the button below, where you can also confirm or decline the offer or add a comment. The PDF is attached as well.\n\n{summary}\n\n{button}\n\nKind regards\n{seller}",
        ["offer_open"] = "View and confirm the offer",
        ["offer_price_net"] = "Price excl. VAT",
        ["offer_price_gross"] = "Price incl. VAT",
        ["offer_price"] = "Price",
        ["offer_link_fallback"] = "If the button does not work, open the offer here:",
        ["offer_page_intro"] = "Confirm or decline the offer with the buttons below; use the field Comment for anything you want to tell us.",
        ["offer_confirmed"] = "You have confirmed the offer. Thank you, we will be in touch.",
        ["offer_declined"] = "You have declined the offer. Thank you for letting us know.",
        ["offer_closed"] = "This offer can no longer be confirmed (status: {status}).",
    };

    public string Html(bool forPdf = false) => IsOffer
        ? AppTemplates.Documents.OfferDocument.Render(new DocumentHtmlModel(this, forPdf))
        : AppTemplates.Documents.TaxDocument.Render(new DocumentHtmlModel(this, forPdf));

    public static string ImageType(byte[] b)
    {
        if (b == null || b.Length < 4) return null;
        if (b[0] == 0xFF && b[1] == 0xD8) return "image/jpeg";
        if (b[0] == 0x89 && b[1] == 0x50) return "image/png";
        if (b[0] == 0x47 && b[1] == 0x49) return "image/gif";
        return null;
    }

    public static string ImageUri(byte[] b) => ImageType(b) == null ? null : "data:" + ImageType(b) + ";base64," + Convert.ToBase64String(b);

    public static InvoiceDocument ForInvoice(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null) throw new BusinessException("No invoice.");
        var sale = SaleOf(invoice);
        var company = sale?.Customer?.Company;
        var tenant = invoice.Tenant ?? sale?.Tenant;
        var doc = new InvoiceDocument
        {
            Id = invoice.Id,
            Kind = KindInvoice,
            Number = invoice.Number ?? "",
            IssueDate = Real(invoice.IssueDate) ?? DateTime.Today,
            Currency = CurrencyOf(db, invoice),
        };
        doc.TaxPointDate = Real(invoice.TaxPointDate) ?? doc.IssueDate;
        doc.DueDate = Real(invoice.DueDate) ?? doc.IssueDate.AddDays(14);

        var issued = invoice.Status != OutgoingInvoiceStatus.DRAFT;
        doc.IssuedBeforeLanguages = issued && IssuedBefore(invoice.IssuedLanguage, invoice.IsdocDocument);
        Fill(db, doc, tenant, TenantSettings.Of(db, invoice), company, sale, issued ? invoice.IssuedLanguage : null);

        doc.Note = InvoiceReferences.Note(doc.Note, invoice, company, tenant);

        doc.Lines.AddRange(InvoiceLines(db, invoice, company, doc.VatPayer));
        Totals(doc);
        Payment(doc);
        return doc;
    }

    private static Sale SaleOf(OutgoingInvoice invoice) =>
        invoice.SaleInvoiceBridges?.Select(b => b.Sale).FirstOrDefault(s => s != null) ?? invoice.SaleOrders?.Select(o => o.Sale).FirstOrDefault(s => s != null);

    public static string CurrencyOf(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null) return "";
        if (invoice.Currency?.Code != null) return invoice.Currency.Code;
        var sale = SaleOf(invoice);
        return Currencies.CodeOf(sale?.Currency, (invoice.Tenant ?? sale?.Tenant)?.DefaultCurrency);
    }

    private static List<Line> InvoiceLines(AppDatabase db, OutgoingInvoice invoice, Company company, bool vatPayer)
    {
        var n = 0;
        return invoice.Items.OrderBy(i => i.Name)
            .Select(item =>
            {
                var line = MakeLine(++n, item.Name, item.Description, item.UnitOfMeasure?.Symbol, item.Quantity, item.UnitPrice, item.DiscountPercent,
                    VatRules.ForInvoiceLine(db, company, item) ?? item.TaxType, vatPayer);
                line.ItemId = item.Id;
                return line;
            })
            .ToList();
    }

    public static (decimal WithoutVat, decimal Vat, string Currency) TotalsOf(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null) return (0m, 0m, "");
        var sale = SaleOf(invoice);
        var tenant = invoice.Tenant ?? sale?.Tenant;
        var lines = InvoiceLines(db, invoice, sale?.Customer?.Company, VatPayerOf(InvoicingOf(db, tenant, sale)));
        return (lines.Sum(l => l.Net), lines.Sum(l => l.Vat), CurrencyOf(db, invoice));
    }

    public static decimal VatRateOf(AppDatabase db, OutgoingInvoiceItem line)
    {
        var invoice = line.Invoice;
        var sale = SaleOf(invoice);
        var tenant = invoice.Tenant ?? sale?.Tenant;
        if (!VatPayerOf(InvoicingOf(db, tenant, sale))) return 0m;
        return (VatRules.ForInvoiceLine(db, sale?.Customer?.Company, line) ?? line.TaxType)?.VATRate ?? 0m;
    }

    private static InvoicingSettings InvoicingOf(AppDatabase db, Tenant tenant, Sale sale) =>
        sale != null ? InvoicingSettingsQuery.GetApplicableInvoicingSettings(db, sale) : InvoicingSettingsQuery.GetDefaultSettings(db, tenant);

    private static bool VatPayerOf(InvoicingSettings invoicing) => invoicing?.PayVat ?? true;

    public static InvoiceDocument ForOrderAmounts(AppDatabase db, SalesOrder order)
    {
        var sale = order.Sale;
        var company = sale?.Customer?.Company;
        var doc = new InvoiceDocument { Id = order.Id };
        doc.VatPayer = VatPayerOf(InvoicingOf(db, order.Tenant ?? sale?.Tenant, sale));
        var n = 0;
        foreach (var item in order.Items)
        {
            var line = MakeLine(++n, item.Name, "", item.UnitOfMeasure?.Symbol, item.Quantity, item.UnitPrice, item.DiscountPercent,
                VatRules.ForOrderLine(db, company, item), doc.VatPayer);
            line.ItemId = item.Id;
            doc.Lines.Add(line);
        }
        Totals(doc);
        return doc;
    }

    public static InvoiceDocument ForCreditNote(AppDatabase db, CreditNote note)
    {
        if (note == null) throw new BusinessException("No credit note.");
        var invoice = note.Invoice;
        var baseDoc = ForInvoice(db, invoice);
        var doc = new InvoiceDocument
        {
            Id = note.Id,
            Kind = KindCreditNote,
            Number = note.Number ?? "",
            IssueDate = Real(note.IssueDate) ?? DateTime.Today,
            Currency = note.Currency?.Code ?? baseDoc.Currency,
            OriginalNumber = invoice?.Number ?? "",
            OriginalIssueDate = Real(invoice?.IssueDate),
            Reason = note.Reason ?? "",
        };
        doc.TaxPointDate = Real(note.TaxPointDate) ?? doc.IssueDate;
        doc.DueDate = doc.IssueDate;
        var sale = invoice?.SaleInvoiceBridges?.Select(b => b.Sale).FirstOrDefault(s => s != null);
        doc.IssuedBeforeLanguages = IssuedBefore(note.IssuedLanguage, note.IsdocDocument);
        Fill(db, doc, note.Tenant ?? invoice?.Tenant, TenantSettings.Of(db, invoice), sale?.Customer?.Company, sale, note.IssuedLanguage);
        var n = 0;
        foreach (var item in note.Items.OrderBy(i => i.Name))
            doc.Lines.Add(MakeLine(++n, item.Name, "", item.UnitOfMeasure?.Symbol, item.Quantity, item.UnitPrice, 0m, item.TaxType, doc.VatPayer));
        Totals(doc);

        Payment(doc);
        doc.QrPayload = null;
        doc.QrKind = PaymentQr.Kind.None;
        return doc;
    }

    public static InvoiceDocument ForOffer(AppDatabase db, SalesOffer offer)
    {
        if (offer == null) throw new BusinessException("No offer.");
        var sale = offer.Sale;
        var company = sale?.Customer?.Company;
        var tenant = offer.Tenant ?? sale?.Tenant;
        var doc = new InvoiceDocument
        {
            Id = offer.Id,
            Kind = KindOffer,
            Number = offer.Number ?? "",
            IssueDate = Real(offer.DateCreated) ?? DateTime.Today,
            ValidUntil = Real(offer.ValidUntil),
            Currency = Currencies.CodeOf(offer.Currency, sale?.Currency, tenant?.DefaultCurrency),
        };
        doc.TaxPointDate = doc.IssueDate;
        doc.DueDate = doc.ValidUntil ?? doc.IssueDate;
        Fill(db, doc, tenant, TenantSettings.Of(db, offer), company, sale);

        doc.Note = HtmlToText(offer.Note);
        doc.Conditions = HtmlToText(offer.Conditions);

        var n = 0;
        foreach (var item in offer.Items.OrderBy(i => i.Name))
        {
            var baseRate = item.Service?.TaxType ?? item.Item?.TaxType;
            var tax = VatRules.For(db, company, baseRate, goods: item.Item != null) ?? baseRate;
            doc.Lines.Add(MakeLine(++n, string.IsNullOrWhiteSpace(item.Name) ? (item.Service?.Name ?? item.Item?.Name) : item.Name,
                HtmlToText(item.Description), item.UnitOfMeasure?.Symbol, item.Quantity, item.UnitPrice, item.DiscountPercent, tax, doc.VatPayer));
        }
        Totals(doc);

        doc.Project = (offer.Name ?? "").Trim();
        if (doc.Project.Length == 0 && doc.Lines.Count == 1) doc.Project = doc.Lines[0].Name.Trim();
        if (doc.Project.Length == 0) doc.Project = (sale?.Name ?? "").Trim();
        if (doc.Project.Length == 0) doc.Project = doc.Number;
        doc.Intro = HtmlToText(offer.Intro);
        return doc;
    }

    public string FillOffer(string text, string link = "", string status = "") => Fill(text, link)
        .Replace("{project}", Project).Replace("{intro}", Intro)
        .Replace("{net}", Money(TotalWithoutVat))
        .Replace("{valid}", ValidUntil.HasValue ? Date(ValidUntil.Value) : "-")
        .Replace("{status}", status ?? "");

    public static string HtmlToText(string html)
    {
        var s = (html ?? "").Replace("\r", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<\s*br\s*/?>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</\s*(p|div|li|h[1-6])\s*>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<[^>]+>", "");
        s = System.Net.WebUtility.HtmlDecode(s);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\n{3,}", "\n\n");
        return StripMarkdown(s);
    }

    private static bool IssuedBefore(string issuedLanguage, Jetveo.Runtime.Api.Documents.IDocument isdoc) =>
        string.IsNullOrWhiteSpace(issuedLanguage) && StandaloneInvoicing.Has(isdoc);

    private static void Fill(AppDatabase db, InvoiceDocument doc, Tenant tenant, Settings settings, Company company, Sale sale, string issuedLanguage = null)
    {
        doc.TenantCode = tenant?.Code ?? "";
        if (settings != null)
        {
            doc.Seller = new Party
            {
                Name = settings.Name ?? "",
                Ico = settings.IdentificationNumber ?? "",
                Dic = settings.VATIdentificationNumber ?? "",
                Street = settings.Street ?? "",
                City = settings.City ?? "",
                PostalCode = settings.PostalCode ?? "",
                CountryCode = CountryCodeOf(settings.Country),
                CountryName = CountryNameOf(settings.Country),
                Email = settings.Email ?? "",
                Phone = settings.PhoneNumber ?? "",
            };

            var account = BankAccounts.For(db, settings, doc.Currency);
            if (account != null)
            {
                doc.BankName = account.BankName ?? "";
                doc.Iban = account.IbanOrCzech;
                doc.Bic = account.Bic ?? "";
                doc.AccountDisplay = account.Display;
            }
            else
                App.Log.Warning($"[Bank] {settings.Name} has no bank account in {doc.Currency}: document {doc.Number} without payment details.");
        }
        if (company != null)
        {
            doc.Buyer = new Party
            {
                Name = company.Name ?? "",
                Ico = company.IdentificationNumber ?? "",
                Dic = company.VATIdentificationNumber ?? "",
                Street = company.BillingStreet ?? "",
                City = company.BillingCity ?? "",
                PostalCode = company.BillingPostalCode ?? "",
                CountryCode = CountryCodeOf(company.BillingCountry),
                CountryName = CountryNameOf(company.BillingCountry),
                Email = company.Email ?? "",
                Phone = company.Phone ?? "",
            };
        }
        var invoicing = InvoicingOf(db, tenant, sale);
        doc.VatPayer = VatPayerOf(invoicing);
        doc.Language = string.IsNullOrWhiteSpace(issuedLanguage) ? LanguageOf(company, tenant) : issuedLanguage.Trim().ToLowerInvariant();

        var defaultSettings = InvoicingSettingsQuery.GetDefaultSettings(db, tenant);
        var hasCustomNote = !string.IsNullOrWhiteSpace(sale?.InvoiceNote)
            || (invoicing != null && defaultSettings != null && invoicing.Id != Guid.Empty && invoicing.Id != defaultSettings.Id)
            || (invoicing != null && invoicing.Id == Guid.Empty && !string.Equals((invoicing.InvoiceNote ?? "").Trim(), (defaultSettings?.InvoiceNote ?? "").Trim(), StringComparison.Ordinal));
        doc.Note = !hasCustomNote && doc.Language != Languages.Code(tenant?.DefaultLanguage) ? "" : StripMarkdown(invoicing?.InvoiceNote ?? "");

        doc.Logo = Bytes(tenant?.Logo);
        doc.Signature = Bytes(tenant?.Signature);

        var template = Template(db, tenant, doc.Kind, doc.Language);
        if (template != null)
        {
            doc.FromTemplate = true;
            doc.TemplateLanguage = (template.Language ?? "").Trim().ToLowerInvariant();
            foreach (var kv in ParseLabels(template.Labels)) doc.Labels[kv.Key] = kv.Value;
            doc.Header = StripMarkdown(template.Header ?? "");
            doc.Footer = StripMarkdown(template.Footer ?? "");
            doc.Title = (template.Title ?? "").Trim();
        }

        if (template == null && doc.Kind == KindCreditNote)
        {
            var inv = Template(db, tenant, KindInvoice, doc.Language);
            if (inv != null)
            {
                doc.FromTemplate = true;
                doc.TemplateLanguage = (inv.Language ?? "").Trim().ToLowerInvariant();
                foreach (var kv in ParseLabels(inv.Labels)) doc.Labels[kv.Key] = kv.Value;
                doc.Footer = StripMarkdown(inv.Footer ?? "");
            }
        }
        if (doc.Title.Length == 0) doc.Title = doc.L(doc.IsOffer ? "title_offer" : doc.Kind == KindCreditNote ? "title_credit_note" : "title_invoice");
    }

    public static decimal LineVat(decimal net, decimal rate) => Rounding.R2(net * rate / 100m);

    private static Line MakeLine(int number, string name, string description, string unit, decimal quantity, decimal unitPrice, decimal discount, TaxType tax, bool vatPayer)
    {
        var rate = vatPayer ? (tax?.VATRate ?? 0m) : 0m;
        var net = InvoiceAmounts.LineNetRounded(quantity, unitPrice, discount);
        var vat = LineVat(net, rate);
        return new Line
        {
            Number = number,
            Name = name ?? "",
            Description = StripMarkdown(description ?? ""),
            Unit = unit ?? "",
            Quantity = quantity,
            UnitPrice = unitPrice,
            DiscountPercent = discount,
            VatRate = rate,
            Net = net,
            Vat = vat,
            Gross = net + vat,
            TaxCode = tax?.Code ?? "",
            IsdocVatCategory = (int)(tax?.Isdoc ?? 1),
        };
    }

    private static void Totals(InvoiceDocument doc)
    {
        doc.VatGroups = doc.Lines.GroupBy(l => l.VatRate).OrderByDescending(g => g.Key)
            .Select(g => new VatGroup { Rate = g.Key, Base = g.Sum(l => l.Net), Vat = g.Sum(l => l.Vat), Total = g.Sum(l => l.Gross) }).ToList();
        doc.TotalWithoutVat = doc.Lines.Sum(l => l.Net);
        doc.TotalVat = doc.Lines.Sum(l => l.Vat);
        doc.TotalWithVat = doc.TotalWithoutVat + doc.TotalVat;
    }

    private static void Payment(InvoiceDocument doc)
    {
        doc.VariableSymbol = PaymentQr.VariableSymbolOf(doc.Number);
        doc.QrKind = PaymentQr.KindFor(doc.Currency);
        doc.QrPayload = PaymentQr.Payload(new PaymentQr.Payment
        {
            Iban = doc.Iban,
            Bic = doc.Bic,
            Beneficiary = doc.Seller.Name,
            Amount = doc.TotalWithVat,
            Currency = doc.Currency,
            DueDate = doc.DueDate,
            VariableSymbol = doc.Number,
            Message = doc.L("title_invoice").Split(' ')[0] + " " + doc.Number,
        });
        if (doc.QrPayload == null) doc.QrKind = PaymentQr.Kind.None;
    }

    public static DocumentTemplate Template(AppDatabase db, Tenant tenant, string docType, string language)
    {
        if (tenant == null)
            return null;
        var type = (docType ?? "").Trim().ToUpperInvariant();
        var lang = (language ?? "").Trim().ToLowerInvariant();
        var all = db.DocumentTemplateSet.Where(t => t.DocType == type && t.Tenant == tenant).ToList();
        return all.FirstOrDefault(t => (t.Language ?? "").ToLowerInvariant() == lang)
            ?? all.FirstOrDefault(t => (t.Language ?? "").ToLowerInvariant() == "en");
    }

    public static Dictionary<string, string> ParseLabels(string text)
    {
        var r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? "").Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            var i = line.IndexOf(':');
            if (i <= 0) continue;
            r[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim().Replace("\\n", "\n");
        }
        return r;
    }

    public string Fill(string text, string link = "", string writtenIn = null) => (text ?? "")
        .Replace("{number}", Number).Replace("{seller}", Seller.Name).Replace("{customer}", Buyer.Name)
        .Replace("{total}", Money(TotalWithVat, writtenIn)).Replace("{due}", Date(DueDate)).Replace("{link}", link ?? "");

    public static string LanguageOf(Company company, Tenant tenant)
    {
        var code = company?.Language?.Code;
        if (code == "CZ") return "cs";
        if (code == "DE") return "de";
        if (code == "EN") return "en";
        return Languages.Code(tenant?.DefaultLanguage, "en");
    }

    public string Money(decimal amount, string writtenIn = null) => (CommaIn(writtenIn ?? WrittenIn) ? Num(amount).Replace(".", ",") : Num(amount)) + " " + Currency;

    public string N(decimal amount) => Comma ? Num(amount).Replace(".", ",") : Num(amount);

    private bool Comma => CommaIn(WrittenIn);

    private bool CommaIn(string language) => !IssuedBeforeLanguages && (language is "cs" or "de");

    public static string Num(decimal amount) => amount.ToString("#,##0.00", CultureInfo.InvariantCulture).Replace(",", " ");

    public string Q(decimal q) => Comma ? Qty(q).Replace(".", ",") : Qty(q);

    public static string Qty(decimal q) => q == Math.Round(q) ? q.ToString("0", CultureInfo.InvariantCulture) : q.ToString("0.###", CultureInfo.InvariantCulture);

    public static string Date(DateTime d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private static DateTime? Real(DateTime? d) => d != null && d.Value.Year >= 2000 ? d.Value.Date : (DateTime?)null;
    private static DateTime? Real(DateTime d) => d.Year >= 2000 ? d.Date : (DateTime?)null;

    private static string CountryCodeOf(Country c)
    {
        try { return c == null || c.Code == "UNKNOWN" ? "" : (c.CountryCode ?? ""); } catch (Exception) { return ""; }
    }

    private static string CountryNameOf(Country c)
    {
        try { return c == null || c.Code == "UNKNOWN" ? "" : Countries.EnglishName(c); } catch (Exception) { return ""; }
    }

    private static byte[] Bytes(Jetveo.Runtime.Api.Documents.IDocument document)
    {
        try
        {
            if (document == null || !document.HasAnyRevision()) return null;
            return document.GetLatestRevision()?.Content;
        }
        catch (Exception ex)
        {
            App.Log.Warning("InvoiceDocument: the image could not be read - " + ex.Message);
            return null;
        }
    }

    public static string StripMarkdown(string md)
    {
        var lines = (md ?? "").Replace("\r", "").Split('\n')
            .Select(l => l.TrimEnd())
            .Select(l => l.TrimStart('#', ' ').Replace("**", "").Replace("__", ""))
            .Select(l => l.StartsWith("- ") || l.StartsWith("* ") ? "- " + l.Substring(2) : l);
        return string.Join("\n", lines).Trim();
    }
}
