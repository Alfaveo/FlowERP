namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static InstanceYamlIo;
using static Yaml;
using static YField;

public static class InstanceYamlSales
{

    public static string DocKey(object e, string numberProp = "Number")
    {
        var number = (YCtx.Get(e, numberProp) as string ?? "").Trim();
        return number.Length > 0 ? number : "draft-" + ((Jetveo.Runtime.Api.Data.IBusinessEntity)e).Id.ToString("N").Substring(0, 8);
    }

    public static string DocKeyOfNode(Dictionary<string, object> n)
    {
        var number = Str(n, "number").Trim();
        if (number.Length > 0) return InstanceYaml.AutoKey(n, number);
        var id = GuidOf(Str(n, "id"));
        return id == null ? "" : "draft-" + id.Value.ToString("N").Substring(0, 8);
    }

    public static YRecord Doc(YCtx c, string kind, Type type, Func<YCtx, IEnumerable<object>> all, string state = null) => InstanceYamlSections.Kind(c, new YRecord
    {
        Kind = kind,
        Type = type,
        KeyYaml = "number",
        Tenant = true,
        Stamp = true,
        State = state,
        KeyOf = (x, e) => DocKey(e),
        KeyOfNode = (x, n, parent) => DocKeyOfNode(n),
        All = all,
        OnValidate = (x, n, where) => { if (DocKeyOfNode(n).Length == 0) x.R.Errors.Add(string.Format(App.Translations.MsgExpDocumentNeedsId, where)); },
    });

    public static YRecord Line(YCtx c, string kind, Type type, params YField[] extra) =>
        InstanceYamlSections.Kind(c, new YRecord { Kind = kind, Type = type }.F(InstanceYamlSections.LineFields()).F(extra));

    public static void Register(YCtx c, List<YSection> sections)
    {
        RegisterSales(c, sections);
        RegisterInvoices(c, sections);

        c.AfterImport.Add(NumberAuto);
        c.AfterImport.Add(RaiseCounters);
    }

    private static void RegisterSales(YCtx c, List<YSection> sections)
    {

        var enquiryLine = Line(c, "salesEnquiryLine", typeof(SalesEnquiryItem));
        var enquiry = Doc(c, "salesEnquiry", typeof(SalesEnquiry), x => InstanceYamlSections.OfTenant(x, x.Db.SalesEnquirySet), "Status")
            .F(S("number", "Number"), C("status", "Status"), T("note", "Note"), Dt("validUntil", "ValidUntil"), R("currency", "Currency", "currency"), B("isMined", "IsMined"))
            .C("items", enquiryLine, "Enquiry", (x, e) => ((SalesEnquiry)e).Items);

        var offerLine = Line(c, "salesOfferLine", typeof(SalesOfferItem),
            S("crmId", "CrmId"), S("delivery", "Delivery"), R("enquiryLine", "EnquiryItem", "salesEnquiryLine"),
            S("atpQuote", "AtpQuote"), S("atpBottleneck", "AtpBottleneck"), Dt("atpPromiseDate", "AtpPromiseDate"), Tm("atpQuotedAt", "AtpQuotedAt"));

        var offer = Doc(c, "salesOffer", typeof(SalesOffer), x => InstanceYamlSections.OfTenant(x, x.Db.SalesOfferSet), "Status")
            .F(S("number", "Number"), C("status", "Status"), Dt("validUntil", "ValidUntil"), T("note", "Note"), T("conditions", "Conditions"), S("crmId", "CrmId"),
               B("invoiceOnCompletion", "InvoiceOnCompletion"), R("currency", "Currency", "currency"), R("enquiry", "Enquiry", "salesEnquiry"), B("isMined", "IsMined"))
            .C("items", offerLine, "Offer", (x, e) => ((SalesOffer)e).Items);

        var subscription = Subscription(c);

        var orderLine = Line(c, "salesOrderLine", typeof(SalesOrderItem),
            S("crmId", "CrmId"), S("delivery", "Delivery"), R("offerLine", "OfferItem", "salesOfferLine"), R("subscription", "SalesSubscription", "salesSubscription"),
            R("invoiceLine", "OutgoingInvoiceItem", "invoiceLine"), C("billingFrequency", "BillingFrequency"),
            Dt("validFrom", "ValidFrom"), Dt("validTo", "ValidTo"), Dt("billingStart", "BillingStart"), Dt("lastBilling", "LastBilling"), Dt("nextBilling", "NextBilling"),
            B("lastDayOfMonth", "LastDayOfMonth"), S("atpQuote", "AtpQuote"), S("atpBottleneck", "AtpBottleneck"), Dt("atpPromiseDate", "AtpPromiseDate"), Tm("atpQuotedAt", "AtpQuotedAt"));
        var order = Doc(c, "salesOrder", typeof(SalesOrder), x => InstanceYamlSections.OfTenant(x, x.Db.SalesOrderSet), "Status")
            .F(S("number", "Number"), C("status", "Status"), S("crmId", "CrmId"), B("invoiceOnCompletion", "InvoiceOnCompletion"), B("isRecurring", "IsRecurring"),
               Dt("nextGenerationDate", "NextGenerationDate"), Dt("requiredDate", "RequiredDate"), C("billingFrequency", "BillingFrequency"), C("invoicingMode", "InvoicingMode"),
               R("currency", "Currency", "currency"), R("offer", "Offer", "salesOffer"), R("originOrder", "OriginOrder", "salesOrder"), R("invoice", "OutgoingInvoice", "invoice"),
               B("isMined", "IsMined"), S("customerOrderNumber", "CustomerOrderNumber"), Dt("confirmedDate", "ConfirmedDate"))
            .C("items", orderLine, "Order", (x, e) => ((SalesOrder)e).Items);

        order.OnCreated = (x, e, n, p) => FinanceForecast.StampConfirmed((SalesOrder)e, true);

        enquiryLine.OnValidateNew = (x, n, where) => RefuseGoods(x, Str(n, "item").Trim().Length > 0, where);
        offerLine.OnValidateNew = (x, n, where) => RefuseGoods(x, Str(n, "item").Trim().Length > 0, where);
        orderLine.OnValidateNew = (x, n, where) => RefuseGoods(x, Str(n, "item").Trim().Length > 0, where);
        order.OnValidateNew = (x, n, where) => RefuseGoods(x, string.Equals(Str(n, "status").Trim(), SalesOrderStatus.AWAITING_STOCK.Code, StringComparison.OrdinalIgnoreCase), where);
        var deliveryLine = Line(c, "salesDeliveryNoteLine", typeof(SalesDeliveryNoteItem),
            D("weight", "Weight"), R("weightUnit", "WeightUnit", "unit"), R("stockIssueLine", "StockIssueItem", "stockIssueLine"));
        var delivery = Doc(c, "salesDeliveryNote", typeof(SalesDeliveryNote), x => InstanceYamlSections.OfTenant(x, x.Db.SalesDeliveryNoteSet), "Status")
            .F(S("number", "Number"), C("status", "Status"), R("currency", "Currency", "currency"), R("stockIssue", "StockIssue", "stockIssue"), B("isMined", "IsMined"))
            .C("items", deliveryLine, "DeliveryNote", (x, e) => ((SalesDeliveryNote)e).Items);

        var saleInvoicing = InstanceYamlSections.Kind(c, new YRecord { Kind = "saleInvoicing", Type = typeof(InvoicingSettings), Tenant = true, Stamp = true }
            .F(InstanceYamlPartners.InvoicingFields()));

        var sale = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "sale",
            Type = typeof(Sale),
            KeyYaml = "number",
            Tenant = true,
            Stamp = true,
            State = "Status",
            KeyOf = (x, e) => ((Sale)e).RunningNumber ?? "",
            All = x => InstanceYamlSections.OfTenant(x, x.Db.SaleSet),
        }.F(L("seq", "Number"), S("prefix", "Prefix"), S("name", "Name"), C("status", "Status"), S("crmId", "CrmId"), S("deliveryApp", "DeliveryApp"),
            R("customer", "Customer", "customer").Req(), R("currency", "Currency", "currency").Req(), R("process", "Process", "process"))
         .C("enquiries", enquiry, "Sale", (x, e) => ((Sale)e).Enquiries)
         .C("offers", offer, "Sale", (x, e) => ((Sale)e).Offers)
         .C("subscriptions", subscription, "Sale", (x, e) => ((Sale)e).Subscriptions)
         .C("orders", order, "Sale", (x, e) => ((Sale)e).Orders)
         .C("deliveryNotes", delivery, "Sale", (x, e) => ((Sale)e).DeliveryNotes)
         .C("invoicing", saleInvoicing, "Sale", (x, e) => { var s = (Sale)e; return x.Db.InvoicingSettingsSet.Where(i => i.Sale == s).ToList(); }, single: true));

        sale.Fields.Insert(0, S("number", "RunningNumber"));
        sections.Add(new YSection { Path = "sales", Rec = sale, Business = true, Select = x => sale.All(x).Cast<Sale>().Where(s => InstanceYamlSections.InPeriod(x, s.DateCreated)) });
    }

    private static void RefuseGoods(YCtx x, bool goods, string where)
    {
        if (goods && !GoodsSales.Sells(x.Tenant, null))
            x.R.Errors.Add(where + ": " + App.Translations.MsgSalesGoodsNeedWarehouse);
    }

    private static YRecord Subscription(YCtx c) => InstanceYamlSections.Kind(c, new YRecord
    {
        Kind = "salesSubscription",
        Type = typeof(SalesSubscription),
        KeyYaml = "key",
        Tenant = true,
        Stamp = true,
        KeyOf = SubscriptionKey,
        All = x => InstanceYamlSections.OfTenant(x, x.Db.SalesSubscriptionSet),
        OnCreated = (x, e, n, p) => { var s = (SalesSubscription)e; if (s.Customer == null) s.Customer = s.Sale?.Customer; },
        OnValidate = (x, n, where) =>
        {
            if (TryDate(Str(n, "nextBilling"), out var next) && string.IsNullOrEmpty(Str(n, "validTo")))
            {
                if (next.Date < DateTime.Today) x.R.Warnings.Add(string.Format(App.Translations.MsgExpNextBillingPast, where, Day(next)));
                else if (next.Date == DateTime.Today) x.R.Warnings.Add(string.Format(App.Translations.MsgExpNextBillingToday, where));
            }
        },
    }.F(InstanceYamlSections.LineFields()).F(
        D("includedQuantity", "IncludedQuantity"), C("taxType", "TaxType"), C("billingFrequency", "BillingFrequency"), R("overflowService", "OverflowService", "service"),
        Dt("validFrom", "ValidFrom"), Dt("validTo", "ValidTo"), Dt("billingStart", "BillingStart"), Dt("lastBilling", "LastBilling"), Dt("nextBilling", "NextBilling"),
        B("lastDayOfMonth", "LastDayOfMonth"), S("invoiceText", "InvoiceText")));

    private static void RegisterInvoices(YCtx c, List<YSection> sections)
    {
        var invoiceLine = Line(c, "invoiceLine", typeof(OutgoingInvoiceItem),
            C("taxType", "TaxType"), S("faktAppId", "FaktAppID"), R("subscription", "SalesSubscription", "salesSubscription"),
            R("deliveryNoteLine", "DeliveryNoteItem", "salesDeliveryNoteLine"));
        var creditLine = InstanceYamlSections.Kind(c, new YRecord { Kind = "creditNoteLine", Type = typeof(CreditNoteItem) }
            .F(S("name", "Name"), D("quantity", "Quantity"), D("unitPrice", "UnitPrice"), C("taxType", "TaxType"), R("unit", "UnitOfMeasure", "unit"), R("invoiceLine", "InvoiceItem", "invoiceLine")));
        var creditNote = Doc(c, "creditNote", typeof(CreditNote), x => InstanceYamlSections.OfTenant(x, x.Db.CreditNoteSet))
            .F(S("number", "Number"), S("name", "Name"), Dt("issueDate", "IssueDate"), Dt("taxPointDate", "TaxPointDate"), T("reason", "Reason"),
               D("totalWithoutVat", "TotalWithoutVat"), D("totalWithVat", "TotalWithVat"), R("currency", "Currency", "currency"))
            .C("items", creditLine, "CreditNote", (x, e) => ((CreditNote)e).Items);
        var invoice = Doc(c, "invoice", typeof(OutgoingInvoice), x => InstanceYamlSections.OfTenant(x, x.Db.OutgoingInvoiceSet), "Status")
            .F(S("number", "Number"), C("status", "Status"), Dt("issueDate", "IssueDate"), Dt("dueDate", "DueDate").Req(), Dt("taxPointDate", "TaxPointDate"),
               S("faktAppId", "FaktAppID"), R("currency", "Currency", "currency"), R("deliveryNote", "DeliveryNote", "salesDeliveryNote"),
               B("isMined", "IsMined"))
            .C("items", invoiceLine, "Invoice", (x, e) => ((OutgoingInvoice)e).Items)
            .C("creditNotes", creditNote, "Invoice", (x, e) => { var i = (OutgoingInvoice)e; return x.Db.CreditNoteSet.Where(n => n.Invoice == i).ToList(); });
        invoice.OnExport = ExportInvoiceSales;
        invoice.OnValidate = ValidateInvoice;
        invoice.OnCreated = InvoiceCreated;
        invoice.OnValidateNew = ValidateNewInvoice;

        invoiceLine.OnValidateNew = (x, n, where) => RefuseGoods(x, Str(n, "item").Trim().Length > 0, where);
        sections.Add(new YSection { Path = "invoices", Rec = invoice, Business = true, Select = x => invoice.All(x).Cast<OutgoingInvoice>().Where(i => InstanceYamlSections.InPeriod(x, i.DateCreated)) });
    }

    private static void ExportInvoiceSales(YCtx x, object e, InstanceYamlWriter w, int level)
    {
        var keys = ((OutgoingInvoice)e).SaleInvoiceBridges.Select(b => x.KeyOf("sale", b.Sale)).Where(k => k.Length > 0).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (keys.Count == 0) return;
        w.Open(level, "sales");
        foreach (var k in keys) w.Scalar(level + 1, k);
    }

    private static void ValidateInvoice(YCtx x, Dictionary<string, object> n, string where)
    {
        if (DocKeyOfNode(n).Length == 0) x.R.Errors.Add(string.Format(App.Translations.MsgExpDocumentNeedsId, where));

        var status = Str(n, "status").Trim();
        if (Str(n, "taxPointDate").Trim().Length == 0 && status.Length > 0 && !string.Equals(status, OutgoingInvoiceStatus.DRAFT.Code, StringComparison.OrdinalIgnoreCase))
            x.R.Errors.Add(string.Format(App.Translations.MsgExpTaxPointRequired, where));
        foreach (var k in Scalars(n, "sales"))
            if (!x.InFile("sale", k) && x.Resolve("sale", k) == null) x.R.Errors.Add(string.Format(App.Translations.MsgExpNoSuchSale, where, k));
    }

    private static void ValidateNewInvoice(YCtx x, Dictionary<string, object> n, string where)
    {
        if (x.Ctx == null || Access.Can(x.Ctx, x.Db, Permission.InvoiceIssue)) return;

        if (x.Tenant == null && TenancyUi.IsDeveloper(x.Ctx)) return;
        var status = Str(n, "status").Trim();
        if (status.Length > 0 && !string.Equals(status, OutgoingInvoiceStatus.DRAFT.Code, StringComparison.OrdinalIgnoreCase))
            x.R.Errors.Add(string.Format(App.Translations.MsgExpInvoiceStateIssue, where, status.ToUpperInvariant()));
        if (Seq(n, "creditNotes").Any())
            x.R.Errors.Add(string.Format(App.Translations.MsgExpCreditNotesIssue, where));

        if (Str(n, "faktAppId").Trim().Length > 0 || Seq(n, "items").Any(l => Str(l, "faktAppId").Trim().Length > 0))
            x.R.Errors.Add(string.Format(App.Translations.MsgExpFaktAppIdIssue, where));
    }

    private static void InvoiceCreated(YCtx x, object e, Dictionary<string, object> n, object parent)
    {
        var inv = (OutgoingInvoice)e;
        foreach (var k in Scalars(n, "sales"))
        {
            var key = k;
            void Bridge() { if (x.Resolve("sale", key) is Sale s) InstanceYamlSnapshot.Create(x.Db.SaleInvoiceBridgeSet, Guid.NewGuid(), b => { b.Sale = s; b.OutgoingInvoice = inv; }); }
            if (x.Resolve("sale", key) != null) Bridge(); else x.Deferred.Add(Bridge);
        }
        MarkFaktApp(x, inv);
    }

    private static void MarkFaktApp(YCtx x, OutgoingInvoice inv)
    {
        var draft = inv.Status == null || inv.Status.Code == OutgoingInvoiceStatus.DRAFT.Code;
        if (x.Opt.DetachFaktApp ? !draft : (!draft && string.IsNullOrWhiteSpace(inv.FaktAppID)))
            inv.FaktAppID = FaktAppHandoff.ImportedMarker;
    }

    private static void NumberAuto(YCtx x)
    {
        if (x.Made.TryGetValue("sale", out var sales))
            foreach (Sale s in sales.Values) if (InstanceYaml.IsAuto(s.RunningNumber)) NumberSeriesService.Assign(x.Db, s);
        if (x.Made.TryGetValue("salesOrder", out var orders))
            foreach (SalesOrder o in orders.Values) if (InstanceYaml.IsAuto(o.Number)) NumberSeriesService.Assign(x.Db, o);
    }

    private static string SubscriptionKey(YCtx x, object e)
    {
        var s = (SalesSubscription)e;
        string Base(SalesSubscription y) => (y.Sale?.RunningNumber ?? "") + "/" + (!string.IsNullOrWhiteSpace(y.Service?.Code) ? y.Service.Code : Slug(y.Name));
        var b = Base(s);
        var same = (s.Sale?.Subscriptions ?? new List<SalesSubscription>()).Where(y => Base(y) == b).OrderBy(y => y.Id).ToList();
        var n = same.FindIndex(y => y.Id == s.Id) + 1;
        return n > 1 ? b + "~" + n : b;
    }

    private static void RaiseCounters(YCtx x)
    {
        if (x.Tenant == null) return;
        var docs = new List<(DocumentType type, string number, DateTime when)>();
        void Add(string kind, DocumentType type, Func<object, DateTime> when)
        {
            if (!x.Made.TryGetValue(kind, out var m)) return;
            foreach (var e in m.Values) { var n = (YCtx.Get(e, "Number") as string ?? "").Trim(); if (n.Length > 0) docs.Add((type, n, when(e))); }
        }
        Add("salesEnquiry", DocumentType.ENQUIRY, e => ((SalesEnquiry)e).DateCreated);
        Add("salesOffer", DocumentType.OFFER, e => ((SalesOffer)e).DateCreated);
        Add("salesOrder", DocumentType.ORDER, e => ((SalesOrder)e).DateCreated);
        Add("salesDeliveryNote", DocumentType.DELIVERY_NOTE, e => ((SalesDeliveryNote)e).DateCreated);
        Add("invoice", DocumentType.INVOICE, e => ((OutgoingInvoice)e).IssueDate ?? ((OutgoingInvoice)e).DateCreated);
        Add("creditNote", DocumentType.CREDIT_NOTE, e => ((CreditNote)e).IssueDate ?? ((CreditNote)e).DateCreated);
        if (x.Made.TryGetValue("sale", out var sales))
            foreach (Sale s in sales.Values) if (!string.IsNullOrWhiteSpace(s.RunningNumber)) docs.Add((DocumentType.SALE, s.RunningNumber, s.DateCreated));
        foreach (var g in docs.GroupBy(d => d.type))
        {
            var series = NumberSeriesService.Find(x.Db, x.Tenant, g.Key);
            if (series == null) continue;
            foreach (var d in g)
                if (NumberSeriesService.TryParse(series, d.number, x.Tenant.Code, out var year, out var seq))
                    NumberSeriesService.RaiseTo(series, year ?? d.when.Year, seq);
        }
    }
}
