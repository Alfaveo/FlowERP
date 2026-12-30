namespace FlowERP;

using System;

public static class CompositionRules
{
    private static readonly Permission[] InvoiceRights = { Permission.InvoiceDraftEdit, Permission.InvoiceIssue, Permission.InvoiceCancel };

    public static bool MayAddCreditNoteLine(AppDatabase db, IBusinessContext<UserProfile> ctx, CreditNote note, CreditNoteItem line) =>
        note != null && line != null && Scope.CanChangeLine(db, ctx, note, InvoiceRights) && Scope.KeepsReferences(db, line, note.Tenant)
        && Scope.KeepsLinks(db, line, "InvoiceItem");

    public static bool MayAddIncomingInvoiceLine(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoice invoice, IncomingInvoiceItem line) =>
        invoice != null && line != null && Scope.CanChangeLine(db, ctx, invoice) && Scope.KeepsReferences(db, line, invoice.Tenant)
        && Scope.KeepsLinks(db, line, "OrderItem", "DeliveryNoteItem", "Purpose")
        && (line.Classification == null || line.Classification == CostClassification.NONE) && CostRules.MayCreateClassified(db, ctx, line)
        && Compositions.AddsNone(db, line, line.PurposeShares, "Item");

    public static bool MayAddSalesEnquiryLine(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesEnquiry enquiry, SalesEnquiryItem line) =>
        enquiry != null && line != null && Scope.CanChangeLine(db, ctx, enquiry) && Scope.KeepsReferences(db, line, enquiry.Tenant)
        && GoodsSales.LineAllowed(db, line);

    public static bool MayAddSalesOfferLine(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOffer offer, SalesOfferItem line) =>
        offer != null && line != null && Scope.CanChangeLine(db, ctx, offer) && offer.Status == SalesOfferStatus.NEW
        && Scope.KeepsReferences(db, line, offer.Tenant) && Scope.KeepsLinks(db, line, "EnquiryItem", "SaleBuilder") && GoodsSales.LineAllowed(db, line);

    public static bool MayAddSalesOrderLine(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrder order, SalesOrderItem line) =>
        order != null && line != null && Scope.CanChangeLine(db, ctx, order) && Scope.KeepsReferences(db, line, order.Tenant)
        && Scope.KeepsLinks(db, line, "OfferItem", "SalesSubscription", "SaleBuilder", "OutgoingInvoiceItem") && GoodsSales.LineAllowed(db, line);

    public static bool MayAddSalesDeliveryLine(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesDeliveryNote note, SalesDeliveryNoteItem line) =>
        note != null && line != null && Scope.CanChangeLine(db, ctx, note) && Scope.KeepsReferences(db, line, note.Tenant)
        && Scope.KeepsLinks(db, line, "StockIssueItem");

    public static bool MayAddPurchaseEnquiryLine(AppDatabase db, IBusinessContext<UserProfile> ctx, PurchaseEnquiry enquiry, PurchaseEnquiryItem line) =>
        enquiry != null && line != null && Scope.CanChangeLine(db, ctx, enquiry) && Scope.KeepsReferences(db, line, enquiry.Tenant);

    public static bool MayAddPurchaseOfferLine(AppDatabase db, IBusinessContext<UserProfile> ctx, PurchaseOffer offer, PurchaseOfferItem line) =>
        offer != null && line != null && Scope.CanChangeLine(db, ctx, offer) && Scope.KeepsReferences(db, line, offer.Tenant)
        && Scope.KeepsLinks(db, line, "EnquiryItem");

    public static bool MayAddPurchaseOrderLine(AppDatabase db, IBusinessContext<UserProfile> ctx, PurchaseOrder order, PurchaseOrderItem line) =>
        order != null && line != null && Scope.CanChangeLine(db, ctx, order) && Scope.KeepsReferences(db, line, order.Tenant)
        && Scope.KeepsLinks(db, line, "OfferItem");

    public static bool MayAddPurchaseDeliveryLine(AppDatabase db, IBusinessContext<UserProfile> ctx, PurchaseDeliveryNote note, PurchaseDeliveryNoteItem line) =>
        note != null && line != null && Scope.CanChangeLine(db, ctx, note) && Scope.KeepsReferences(db, line, note.Tenant)
        && Scope.KeepsLinks(db, line, "StockReceiptItem");

    public static bool MayAddOrderCost(AppDatabase db, IBusinessContext<UserProfile> ctx, SalesOrder order, SalesOrderCost cost) =>
        order != null && cost != null && Scope.CanSave(db, ctx, Compositions.Stamped(db, ctx, cost), Permission.CostsView) && Origins.KeepsNew(cost, ctx);

    public static bool MayAddSupplierPrice(AppDatabase db, IBusinessContext<UserProfile> ctx, SupplierPriceList list, SupplierPriceListItem price) =>
        list != null && price != null && Scope.CanChange(db, ctx, price) && Scope.MayWrite(db, ctx, price) && Scope.KeepsReferences(db, price, list.Tenant);

    public static bool MayAddScenario(AppDatabase db, IBusinessContext<UserProfile> ctx, FinancePlan plan, FinanceScenario scenario) =>
        plan != null && scenario != null && FinanceQuery.CanSee(db, ctx) && Scope.CanSave(db, ctx, Compositions.Stamped(db, ctx, scenario)) && Origins.KeepsNew(scenario, ctx);

    public static bool MayAddContract(AppDatabase db, IBusinessContext<UserProfile> ctx, Person person, PersonContract contract) =>
        person != null && contract != null && People.CanView(db, ctx) && Scope.CanSave(db, ctx, Compositions.Stamped(db, ctx, contract));

    public static bool MayAddHrMeeting(AppDatabase db, IBusinessContext<UserProfile> ctx, Person person, HrMeeting meeting) =>
        person != null && meeting != null && People.CanView(db, ctx) && Scope.CanSave(db, ctx, Compositions.Stamped(db, ctx, meeting));
}
