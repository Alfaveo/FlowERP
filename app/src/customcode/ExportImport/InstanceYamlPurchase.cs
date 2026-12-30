namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static InstanceYamlIo;
using static YField;

public static class InstanceYamlPurchase
{
    public static void Register(YCtx c, List<YSection> sections)
    {
        var enquiry = InstanceYamlSales.Doc(c, "purchaseEnquiry", typeof(PurchaseEnquiry), x => InstanceYamlSections.OfTenant(x, x.Db.PurchaseEnquirySet))
            .F(S("number", "Number"), T("note", "Note"), Dt("validUntil", "ValidUntil"), R("currency", "Currency", "currency"), B("isMined", "IsMined"))
            .C("items", InstanceYamlSales.Line(c, "purchaseEnquiryLine", typeof(PurchaseEnquiryItem)), "Enquiry", (x, e) => ((PurchaseEnquiry)e).Items);

        var offer = InstanceYamlSales.Doc(c, "purchaseOffer", typeof(PurchaseOffer), x => InstanceYamlSections.OfTenant(x, x.Db.PurchaseOfferSet))
            .F(S("number", "Number"), Dt("validUntil", "ValidUntil").Req(), T("note", "Note"), T("conditions", "Conditions"), R("currency", "Currency", "currency"),
               R("enquiry", "Enquiry", "purchaseEnquiry"), B("isMined", "IsMined"))
            .C("items", InstanceYamlSales.Line(c, "purchaseOfferLine", typeof(PurchaseOfferItem), R("enquiryLine", "EnquiryItem", "purchaseEnquiryLine")),
               "PurchaseOffer", (x, e) => ((PurchaseOffer)e).Items);

        var order = InstanceYamlSales.Doc(c, "purchaseOrder", typeof(PurchaseOrder), x => InstanceYamlSections.OfTenant(x, x.Db.PurchaseOrderSet), "Status")
            .F(S("number", "Number"), C("status", "Status"), S("crmId", "CrmId"), Dt("requiredDate", "RequiredDate"), R("currency", "Currency", "currency"),
               R("offer", "Offer", "purchaseOffer"), R("stockReceipt", "StockReceipt", "stockReceipt"), B("isMined", "IsMined"))
            .C("items", InstanceYamlSales.Line(c, "purchaseOrderLine", typeof(PurchaseOrderItem), R("offerLine", "OfferItem", "purchaseOfferLine")),
               "Order", (x, e) => ((PurchaseOrder)e).Items);

        var invoice = InstanceYamlSales.Doc(c, "incomingInvoice", typeof(IncomingInvoice), x => InstanceYamlSections.OfTenant(x, x.Db.IncomingInvoiceSet))
            .F(S("number", "Number"), Dt("issueDate", "IssueDate"), Dt("dueDate", "DueDate").Req(), Dt("taxPointDate", "TaxPointDate").Req(), S("faktAppId", "FaktAppID"),
               R("currency", "Currency", "currency"), R("order", "Order", "purchaseOrder"), B("isMined", "IsMined"))
            .C("items", InstanceYamlSales.Line(c, "incomingInvoiceLine", typeof(IncomingInvoiceItem),
                   C("taxType", "TaxType"), S("faktAppId", "FaktAppID"), R("orderLine", "OrderItem", "purchaseOrderLine"), R("deliveryNoteLine", "DeliveryNoteItem", "purchaseDeliveryNoteLine")),
               "Invoice", (x, e) => ((IncomingInvoice)e).Items);
        invoice.OnValidateNew = ValidateNewInvoice;

        var delivery = InstanceYamlSales.Doc(c, "purchaseDeliveryNote", typeof(PurchaseDeliveryNote), x => InstanceYamlSections.OfTenant(x, x.Db.PurchaseDeliveryNoteSet), "Status")
            .F(S("number", "Number"), C("status", "Status"), R("currency", "Currency", "currency"), R("order", "Order", "purchaseOrder"),
               R("invoice", "Invoice", "incomingInvoice"), B("isMined", "IsMined"))
            .C("items", InstanceYamlSales.Line(c, "purchaseDeliveryNoteLine", typeof(PurchaseDeliveryNoteItem),
                   D("weight", "Weight"), R("weightUnit", "WeightUnit", "unit"), R("stockReceiptLine", "StockReceiptItem", "stockReceiptLine")),
               "DeliveryNote", (x, e) => ((PurchaseDeliveryNote)e).Items);

        var purchase = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "purchase",
            Type = typeof(Purchase),
            KeyYaml = "number",
            Tenant = true,
            Stamp = true,
            State = "Status",
            KeyOf = (x, e) => ((Purchase)e).RunningNumber ?? "",
            All = x => InstanceYamlSections.OfTenant(x, x.Db.PurchaseSet),
        }.F(S("number", "RunningNumber"), L("seq", "Number"), S("prefix", "Prefix"), S("name", "Name"), C("status", "Status"), S("crmId", "CrmId"),
            R("supplier", "Supplier", "supplier").Req(), R("currency", "Currency", "currency").Req(), R("sale", "Sale", "sale"), R("process", "Process", "process"))
         .C("enquiries", enquiry, "Purchase", (x, e) => ((Purchase)e).Enquiries)
         .C("offers", offer, "Purchase", (x, e) => ((Purchase)e).Offers)
         .C("orders", order, "Purchase", (x, e) => ((Purchase)e).Orders)
         .C("invoices", invoice, "Purchase", (x, e) => ((Purchase)e).Invoices)
         .C("deliveryNotes", delivery, "Purchase", (x, e) => ((Purchase)e).DeliveryNotes));
        sections.Add(new YSection { Path = "purchases", Rec = purchase, Business = true, Select = x => purchase.All(x).Cast<Purchase>().Where(p => InstanceYamlSections.InPeriod(x, p.DateCreated)) });

        c.AfterImport.Add(x =>
        {
            if (x.Tenant != null && x.Made.TryGetValue("purchase", out var made))
                NumberSeriesService.RaiseTo(x.Db, x.Tenant, DocumentType.PURCHASE, made.Values.Cast<Purchase>().Select(p => (p.RunningNumber, p.DateCreated)));
        });
    }

    private static void ValidateNewInvoice(YCtx x, Dictionary<string, object> n, string where)
    {
        if (x.Ctx == null || TenancyUi.IsDeveloper(x.Ctx)) return;
        if (Yaml.Str(n, "faktAppId").Trim().Length > 0 || Yaml.Seq(n, "items").Any(l => Yaml.Str(l, "faktAppId").Trim().Length > 0))
            x.R.Errors.Add(string.Format(App.Translations.MsgExpPurchaseFaktAppIdDeveloper, where));
    }
}

public static class InstanceYamlProduction
{
    public static void Register(YCtx c, List<YSection> sections)
    {
        var line = InstanceYamlSections.Kind(c, new YRecord { Kind = "productionOrderLine", Type = typeof(ProductionOrderItem) }
            .F(S("name", "Name"), D("quantity", "Quantity"), D("quantityDone", "QuantityDone"), D("quantityReceived", "QuantityReceived"),
               Dt("promisedDate", "PromisedDate"), R("bom", "BillOfMaterials", "bom"), S("mesExternalId", "MesExternalId"), S("mesNumber", "MesNumber"), S("mesStatus", "MesStatus")));

        var order = InstanceYamlSales.Doc(c, "productionOrder", typeof(ProductionOrder), x => InstanceYamlSections.OfTenant(x, x.Db.ProductionOrderSet))
            .F(S("number", "Number"), C("status", "Status"), Dt("dueDate", "DueDate"), L("priority", "Priority"), Dt("promisedDate", "PromisedDate"),
               D("quantityDone", "QuantityDone"), D("quantityScrap", "QuantityScrap"), D("quantityReceived", "QuantityReceived"),
               S("mesStatus", "MesStatus"), S("mesNumber", "MesNumber"), D("mesProgress", "MesProgress"), Tm("mesSentAt", "MesSentAt"), Tm("mesUpdatedAt", "MesUpdatedAt"), T("mesNote", "MesNote"))
            .C("items", line, "Order", (x, e) => ((ProductionOrder)e).Items);

        var production = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "production",
            Type = typeof(Production),
            KeyYaml = "number",
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => ((Production)e).RunningNumber ?? "",
            All = x => InstanceYamlSections.OfTenant(x, x.Db.ProductionSet),
        }.F(S("number", "RunningNumber"), L("seq", "Number"), S("prefix", "Prefix"), S("name", "Name"), S("crmId", "CrmId"))
         .C("orders", order, "Production", (x, e) => ((Production)e).Orders));
        sections.Add(new YSection
        {
            Path = "productions",
            Module = TenantModules.Production,
            Rec = production,
            Business = true,
            Select = x => production.All(x).Cast<Production>().Where(p => InstanceYamlSections.InPeriod(x, p.DateCreated)),
        });
    }
}
