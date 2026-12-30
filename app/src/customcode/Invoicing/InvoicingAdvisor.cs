namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class InvoicingAdvisor
{
    public const string Draft = "INVOICE_DRAFT";
    public const string Merge = "MERGE_DRAFTS";
    public const string NightJob = "invoicing-advisor";

    private static bool Waiting(SalesOrderStatus status) =>
        status == SalesOrderStatus.CONFIRMED || status == SalesOrderStatus.AWAITING_STOCK || status == SalesOrderStatus.PROCESSED;

    private static SalesOrder Order(AppDatabase db, Tenant tenant, Guid id)
    {
        if (db == null || tenant == null) return null;
        var order = db.SalesOrderSet.FirstOrDefault(o => o.Id == id);
        return order?.Tenant != null && order.Tenant.Id == tenant.Id ? order : null;
    }

    private static DateTime Since(SalesOrder order, SalesOrderItem line) => (line.NextBilling ?? order.ConfirmedDate ?? order.DateCreated).Date;

    private static List<SalesOrderItem> Due(SalesOrder order)
    {
        if (order == null || !Waiting(order.Status) || !CaseLines.Live(order)) return new List<SalesOrderItem>();
        var limit = Clock.Today.AddDays(-Advisors.InvoiceDays(order.Tenant));
        var plain = ServiceManagementService.InvoiceableLines(order).Select(l => l.Id).ToHashSet();
        return order.Items
            .Where(l => CaseLines.CanInvoice(l) && (plain.Contains(l.Id) || l.NextBilling != null) && Since(order, l) <= limit)
            .OrderBy(l => l.Id).ToList();
    }

    public static string DraftInputs(AppDatabase db, Tenant tenant, Guid record)
    {
        var order = Order(db, tenant, record);
        if (order == null) return null;
        var due = Due(order);
        return Journal.Values(("Order", order.Id.ToString()), ("Status", order.Status?.Code),
            ("Lines", string.Join(";", due.Select(l => l.Id.ToString() + "=" + CaseLines.Net(l).ToString("0.##", CultureInfo.InvariantCulture)))));
    }

    public static bool DraftApplies(AppDatabase db, Tenant tenant, Guid record)
    {
        var order = Order(db, tenant, record);
        var due = Due(order);
        return due.Count > 0 && due.Sum(CaseLines.Net) > 0m && CaseLines.WhyOverAgreed(db, order.Sale, due) == null;
    }

    public static AiSuggestions.Step DraftExecute(AppDatabase db, Tenant tenant, Guid record, string after)
    {
        var order = Order(db, tenant, record) ?? throw new BusinessException(App.Translations.MsgProposalRecordGone);
        var due = Due(order);
        var amount = due.Sum(CaseLines.Net);
        var draft = ServiceManagementService.InvoiceSelected(db, order, due) ?? throw new BusinessException(App.Translations.MsgAiSuggestionChanged);

        AutoIssue.Hold(draft);
        CaseState.Sync(order.Sale);
        return new AiSuggestions.Step
        {
            RecordLabel = order.Number ?? "",
            Before = Journal.Values(("Draft", "")),
            After = Journal.Values(("Draft", draft.Id.ToString())),
            Amount = amount,
        };
    }

    private static List<AiSuggestions.Candidate> DraftCandidates(AppDatabase db, Tenant tenant)
    {
        var orders = Scope.OfTenant(db, tenant, db.SalesOrderSet)
            .Where(o => o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.AWAITING_STOCK || o.Status == SalesOrderStatus.PROCESSED)
            .ToList();
        var list = new List<AiSuggestions.Candidate>();
        foreach (var order in orders)
        {
            var due = Due(order);
            if (due.Count == 0 || CaseLines.WhyOverAgreed(db, order.Sale, due) != null) continue;
            var amount = due.Sum(CaseLines.Net);
            if (amount <= 0m) continue;
            var days = (Clock.Today - due.Min(l => Since(order, l))).Days;
            var currency = order.Currency?.Code ?? "";
            var customer = order.Sale?.Customer?.Company?.Name ?? "";
            var why = string.Format(App.Translations.MsgAiWhyInvoiceDraft, due.Count, days, amount.ToString("#,0.##"), currency);
            list.Add(new AiSuggestions.Candidate
            {
                Record = order.Id,
                Links = ActivityEngine.Links.Of(order),
                After = Journal.Values(("Draft", "new")),
                What = string.Format(App.Translations.MsgAiSuggestsInvoiceDraft, order.Number, customer),
                Why = why,
                Explain = why,
                Origin = Origin.RULE,
                Amount = amount,
                Currency = currency,
            });
        }
        return list;
    }

    private static OutgoingInvoice Invoice(AppDatabase db, Tenant tenant, Guid id)
    {
        if (db == null || tenant == null) return null;
        var invoice = db.OutgoingInvoiceSet.FirstOrDefault(i => i.Id == id);
        return invoice?.Tenant != null && invoice.Tenant.Id == tenant.Id ? invoice : null;
    }

    private static decimal Total(OutgoingInvoice invoice) => invoice.TotalWithoutVat ?? invoice.Items.Sum(i => InvoiceAmounts.LineNet(i.Quantity, i.UnitPrice, i.DiscountPercent));

    public static string MergeInputs(AppDatabase db, Tenant tenant, Guid record)
    {
        var invoice = Invoice(db, tenant, record);
        if (invoice == null) return null;
        var others = CaseInvoices.OtherDrafts(db, invoice).OrderBy(i => i.Id).ToList();
        return Journal.Values(("Invoice", invoice.Id.ToString()), ("Status", invoice.Status?.Code), ("Others", string.Join(";", others.Select(i => i.Id.ToString()))));
    }

    public static bool MergeApplies(AppDatabase db, Tenant tenant, Guid record)
    {
        var invoice = Invoice(db, tenant, record);
        return invoice != null && CaseInvoices.CanMerge(db, invoice);
    }

    public static AiSuggestions.Step MergeExecute(AppDatabase db, Tenant tenant, Guid record, string after)
    {
        var invoice = Invoice(db, tenant, record) ?? throw new BusinessException(App.Translations.MsgProposalRecordGone);
        var others = CaseInvoices.OtherDrafts(db, invoice);
        var amount = Total(invoice) + others.Sum(Total);
        CaseInvoices.Merge(db, invoice);
        return new AiSuggestions.Step
        {
            RecordLabel = invoice.Number ?? "",
            Before = Journal.Values(("Drafts", string.Join(";", others.Select(i => i.Id.ToString())))),
            After = Journal.Values(("Draft", invoice.Id.ToString())),
            Amount = amount,
        };
    }

    private static List<AiSuggestions.Candidate> MergeCandidates(AppDatabase db, Tenant tenant)
    {
        var drafts = Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Where(i => i.Status == OutgoingInvoiceStatus.DRAFT).ToList()
            .Where(i => CaseInvoices.IsWorkingDraft(i) && i.DeliveryNote == null).ToList();
        var groups = drafts
            .Select(i => (Invoice: i, Customer: i.SaleInvoiceBridges.Select(b => b.Sale?.Customer).FirstOrDefault(c => c != null)))
            .Where(x => x.Customer != null)
            .GroupBy(x => (x.Customer.Id, Currency: x.Invoice.Currency?.Id ?? Guid.Empty, x.Invoice.DateCreated.Year, x.Invoice.DateCreated.Month))
            .Where(g => g.Count() >= 2);
        var list = new List<AiSuggestions.Candidate>();
        foreach (var g in groups)
        {
            var oldest = g.OrderBy(x => x.Invoice.DateCreated).ThenBy(x => x.Invoice.Id).First();
            if (!CaseInvoices.CanMerge(db, oldest.Invoice)) continue;
            var amount = g.Sum(x => Total(x.Invoice));
            var currency = oldest.Invoice.Currency?.Code ?? "";
            var customer = oldest.Customer.Company?.Name ?? "";
            var why = string.Format(App.Translations.MsgAiWhyMergeDrafts, g.Count(), Fin.MonthYear(new DateTime(g.Key.Year, g.Key.Month, 1)), amount.ToString("#,0.##"), currency);
            list.Add(new AiSuggestions.Candidate
            {
                Record = oldest.Invoice.Id,
                Links = ActivityEngine.Links.Of(oldest.Invoice),
                After = Journal.Values(("Merged", "yes")),
                What = string.Format(App.Translations.MsgAiSuggestsMergeDrafts, g.Count(), customer),
                Why = why,
                Explain = why,
                Origin = Origin.RULE,
                Amount = amount,
                Currency = currency,
            });
        }
        return list;
    }

    public static string NightPropose(AppDatabase db, Tenant company)
    {
        if (!Advisors.IsOn(company, Advisors.Invoicing))
            return "[Invoicing advisor] off";
        var drafts = AiSuggestions.Sync(db, company, Draft, DraftCandidates(db, company));
        var merges = AiSuggestions.Sync(db, company, Merge, MergeCandidates(db, company));
        return $"[Invoicing advisor] {drafts} {merges}";
    }
}
