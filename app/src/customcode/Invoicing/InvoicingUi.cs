namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

public static class InvoicingUi
{

    public static Tenant Current(AppDatabase db, IBusinessContext<UserProfile> ctx) => TenantContext.Current(db, ctx);

    public static IQueryable<NumberSeries> Series(IQueryable<NumberSeries> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var t = Current(db, ctx);
        if (t == null || !Access.Can(ctx, db, Permission.TenantManage))
            return set.Where(s => false);
        return set.Where(s => s.Tenant == t);
    }

    public static IQueryable<DocumentTemplate> Templates(IQueryable<DocumentTemplate> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Scope.Stamped(Current(db, ctx), set);

    public static IQueryable<TenantIntegration> Integrations(IQueryable<TenantIntegration> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var t = Current(db, ctx);
        if (t == null || !TenancyUi.Can(db, ctx, t, Permission.IntegrationsManage))
            return set.Where(s => false);
        return set.Where(s => s.Tenant == t);
    }

    public static IQueryable<CreditNote> CreditNoteList(IQueryable<CreditNote> set, AppDatabase db, IBusinessContext<UserProfile> ctx) => Scope.Of(db, ctx, set);

    public static string ModulesOn(AppDatabase db, IBusinessContext<UserProfile> ctx) => TenantModules.OnText(Current(db, ctx));

    public static string ModulesOff(AppDatabase db, IBusinessContext<UserProfile> ctx) => TenantModules.OffText(Current(db, ctx));

    private static Jetveo.Runtime.Api.Documents.IDocument LookImage(AppDatabase db, IBusinessContext<UserProfile> ctx, bool signature)
    {
        var t = Current(db, ctx);
        return t == null ? null : signature ? t.Signature : t.Logo;
    }

    public static string LookImageState(AppDatabase db, IBusinessContext<UserProfile> ctx, bool signature)
    {
        try
        {
            var d = LookImage(db, ctx, signature);
            if (d == null || !d.HasAnyRevision()) return App.Translations.SettingsLookNotSet;
            return InvoiceDocument.ImageType(d.GetLatestRevision().Content) != null ? "" : App.Translations.SettingsLookInvalidImage;
        }
        catch (Exception) { return App.Translations.SettingsLookStored; }
    }

    public static string LookImageUrl(AppDatabase db, IBusinessContext<UserProfile> ctx, bool signature) =>
        LookImageState(db, ctx, signature).Length == 0 ? App.Urls.Documents.Generate(LookImage(db, ctx, signature)) : "";

    public static List<string> PaymentQrLines(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var t = Current(db, ctx);
        if (t == null) return new List<string>();
        var s = TenantSettings.Of(db, t);
        var currencies = BankAccounts.All(db, s).Select(a => a.Currency?.Code ?? "").Where(c => c.Length > 0).Distinct().ToList();
        if (currencies.Count == 0 && BankAccounts.Legacy(s) is BankAccounts.Account legacy) currencies.Add(legacy.Currency);
        return currencies.Select(c =>
        {
            var iban = BankAccounts.For(db, s, c)?.IbanOrCzech ?? "";
            return c + ": " + (iban.Length > 0 ? (PaymentQr.KindFor(c) == PaymentQr.Kind.Epc ? "EPC (SEPA)" : "SPAYD") + " to " + iban : "the account has no IBAN - no QR");
        }).ToList();
    }

    public static string PaymentQrText(AppDatabase db, IBusinessContext<UserProfile> ctx) => string.Join("; ", PaymentQrLines(db, ctx));

    public sealed class InvoiceView
    {
        public Company Company;
        public Sale Sale;
        public string Title = "", CaseText = "", Customer = "", CaseLink = "", Orders = "";
        public string State = "", Tag = "", Tone = "plain", Overdue = "";
        public string Total = "", LinesTotal = "", Issued = "", Due = "", TaxPoint = "", Paid = "", Credited = "", DraftNote = "";
        public bool Discounts, VatColumn;
        public Dictionary<Guid, string> Vat = new Dictionary<Guid, string>();
        public Dictionary<Guid, string> Net = new Dictionary<Guid, string>();
        public Dictionary<Guid, string> Price = new Dictionary<Guid, string>();
        public int Items;
    }

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<Guid, InvoiceView>> Views =
        new ConditionalWeakTable<AppDatabase, Dictionary<Guid, InvoiceView>>();

    public static InvoiceView View(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null)
            return new InvoiceView();
        var cache = Views.GetOrCreateValue(db);
        if (!cache.TryGetValue(invoice.Id, out var v))
            cache[invoice.Id] = v = ComputeView(db, invoice);
        return v;
    }

    public static string Day(DateTime? d) => d.HasValue && d.Value.Year > 1 ? d.Value.ToString("d. M. yyyy", CultureInfo.InvariantCulture) : "";

    public static bool IsUnpaid(OutgoingInvoice invoice) =>
        invoice != null && (invoice.Status == OutgoingInvoiceStatus.ISSUED || invoice.Status == OutgoingInvoiceStatus.OVERDUE || invoice.Status == OutgoingInvoiceStatus.PARTIALLY_PAID);

    public static int DaysAfterDue(DateTime due) =>
        due.Year > 1 && due.Date < Clock.Today ? (Clock.Today - due.Date).Days : 0;

    public static int OverdueDays(OutgoingInvoice invoice) => IsUnpaid(invoice) ? DaysAfterDue(invoice.DueDate) : 0;

    public static string OverdueText(int days) =>
        days <= 0 ? "" : string.Format(days == 1 ? App.Translations.InvoiceOverdueOne : days < 5 ? App.Translations.InvoiceOverdueFew : App.Translations.InvoiceOverdueMany, days);

    private static InvoiceView ComputeView(AppDatabase db, OutgoingInvoice invoice)
    {
        var v = new InvoiceView();
        v.Sale = FinanceLedger.SaleOf(invoice);
        v.Company = v.Sale?.Customer?.Company;
        v.Customer = v.Company?.Name ?? "";
        var number = string.IsNullOrWhiteSpace(invoice.Number) ? App.Translations.InvoiceDraftNoNumber : invoice.Number;
        v.Title = v.Customer.Length > 0 ? number + " · " + v.Customer : number;
        if (v.Sale != null)
        {
            v.CaseText = string.Join(" · ", new[] { v.Sale.RunningNumber, v.Sale.Name }.Where(x => !string.IsNullOrWhiteSpace(x)));
            v.CaseLink = string.Format(App.Translations.InvoiceCaseOf, string.IsNullOrWhiteSpace(v.Sale.RunningNumber) ? v.Sale.Name : v.Sale.RunningNumber);
        }
        v.Orders = string.Join(", ", InvoiceReferences.CustomerOrderNumbers(invoice));

        var days = OverdueDays(invoice);
        v.Overdue = OverdueText(days);
        v.State = invoice.Status?.Name ?? "";
        v.Tag = WithOverdue(v.State, invoice.Status == OutgoingInvoiceStatus.OVERDUE, days);
        v.Tone = days > 0 || invoice.Status == OutgoingInvoiceStatus.OVERDUE ? "danger"
            : invoice.Status == OutgoingInvoiceStatus.PAID ? "success"
            : invoice.Status == OutgoingInvoiceStatus.ISSUED || invoice.Status == OutgoingInvoiceStatus.PARTIALLY_PAID ? "info"
            : "plain";

        var items = (invoice.Items ?? new List<OutgoingInvoiceItem>()).ToList();
        var code = invoice.Currency?.Code ?? v.Sale?.Currency?.Code ?? "";
        try
        {
            var doc = InvoiceDocument.ForInvoice(db, invoice);
            code = doc.Currency ?? code;
            v.Total = Currencies.Format(doc.TotalWithVat, code);
            v.LinesTotal = string.Format(App.Translations.InvoiceLinesTotal, Currencies.Format(doc.TotalWithoutVat, code));
            foreach (var line in doc.Lines)
            {
                v.Vat[line.ItemId] = line.VatRate.ToString("0.##", CultureInfo.InvariantCulture) + " %";
                v.Net[line.ItemId] = Currencies.Format(line.Net, code);
            }

            var standard = VatRules.DomesticStandard(db, invoice)?.VATRate ?? 0m;
            v.VatColumn = doc.VatPayer && doc.Lines.Any(l => l.VatRate != standard);
        }
        catch (Exception ex)
        {
            App.Log.Warning($"InvoicingUi: the totals of invoice {invoice.Number} could not be computed: {ex.Message}");
            v.Total = "";
        }
        foreach (var item in items)
            v.Price[item.Id] = Currencies.Format(item.UnitPrice, code);
        v.Discounts = items.Any(i => i.DiscountPercent != 0m);
        v.Items = items.Count;

        v.Issued = Day(invoice.IssueDate);
        v.Due = Day(invoice.DueDate);
        if (invoice.IssueDate.HasValue && invoice.TaxPointDate.Year > 1 && invoice.TaxPointDate.Date != invoice.IssueDate.Value.Date)
            v.TaxPoint = Day(invoice.TaxPointDate);

        if (Day(invoice.PaidDate).Length > 0 || invoice.AmountPaid > 0m)
            v.Paid = string.Join(" · ", new[] { Day(invoice.PaidDate), invoice.AmountPaid != 0m ? Currencies.Format(invoice.AmountPaid, code) : "" }.Where(x => x.Length > 0));

        var notes = CreditNotes.Of(db, invoice).ToList();
        if (notes.Count > 0)
            v.Credited = string.Join(", ", notes.Select(n => n.Number)) + " · "
                + string.Join(", ", notes.GroupBy(n => n.Currency?.Code ?? code).Select(g => Currencies.Format(g.Sum(n => n.TotalWithVat), g.Key)));

        if (invoice.Status == OutgoingInvoiceStatus.DRAFT)
            v.DraftNote = !CaseInvoices.IsWorkingDraft(invoice) ? App.Translations.InvoiceDraftInFaktApp
                : items.Any() && StandaloneInvoicing.IsZero(invoice) ? App.Translations.InvoiceDraftZero
                : ServiceManagementService.IsMonthlyDraft(invoice) ? App.Translations.InvoiceDraftMonthly
                : "";
        return v;
    }

    public static string TagText(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice) =>
        ShowsTransitions(db, ctx, invoice) ? WithOverdue("", true, OverdueDays(invoice)) : View(db, invoice).Tag;

    public static bool ShowsTag(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice, bool plain) =>
        (View(db, invoice).Tone == "plain") == plain && TagText(db, ctx, invoice).Length > 0;

    public static Jetveo.Runtime.Api.UI.BoxSurface TagSurface(AppDatabase db, OutgoingInvoice invoice) => View(db, invoice).Tone switch
    {
        "danger" => Jetveo.Runtime.Api.UI.BoxSurface.Danger,
        "success" => Jetveo.Runtime.Api.UI.BoxSurface.Success,
        _ => Jetveo.Runtime.Api.UI.BoxSurface.Info,
    };

    public static string ItemColumns(AppDatabase db, OutgoingInvoice invoice)
    {
        var v = View(db, invoice);
        return (v.Discounts ? "d" : "") + (v.VatColumn ? "v" : "");
    }

    public static string LineVat(AppDatabase db, OutgoingInvoiceItem item) =>
        item == null ? "" : View(db, item.Invoice).Vat.TryGetValue(item.Id, out var s) ? s : "";

    public static string LineNet(AppDatabase db, OutgoingInvoiceItem item) =>
        item == null ? "" : View(db, item.Invoice).Net.TryGetValue(item.Id, out var s) ? s : "";

    public static string LinePrice(AppDatabase db, OutgoingInvoiceItem item) =>
        item == null ? "" : View(db, item.Invoice).Price.TryGetValue(item.Id, out var s) ? s : "";

    public static string LineName(OutgoingInvoiceItem item) =>
        item == null ? "" : string.IsNullOrWhiteSpace(item.Item?.Code) ? item.Name ?? "" : item.Item.Code + " · " + (item.Name ?? "");

    public static string LineQuantity(OutgoingInvoiceItem item) =>
        item == null ? "" : (InvoiceDocument.Qty(item.Quantity) + " " + (item.UnitOfMeasure?.Symbol ?? "")).Trim();

    public static bool ShowsWhoIssues(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice) =>
        invoice != null && invoice.Status == OutgoingInvoiceStatus.DRAFT && !Access.Can(ctx, db, Permission.InvoiceIssue);

    public static bool CanEditDraftLines(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice) =>
        invoice != null && CaseInvoices.IsWorkingDraft(invoice) && Scope.CanChangeLine(db, ctx, invoice, Permission.InvoiceDraftEdit);

    public static bool ShowsTransitions(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice) =>
        IsUnpaid(invoice)
        && (FaktAppCallback.CanRecordPayment(db, ctx, invoice) || Access.Can(ctx, db, Permission.InvoiceIssue) || Access.Can(ctx, db, Permission.InvoiceCancel));

    public static bool ShowsStoredPdf(OutgoingInvoice invoice) =>
        invoice != null && invoice.Status != OutgoingInvoiceStatus.DRAFT && StandaloneInvoicing.Has(invoice.Document);

    public static string ItemsTab(AppDatabase db, OutgoingInvoice invoice) => string.Format(App.Translations.InvoiceItemsTab, View(db, invoice).Items);

    public const string TabDrafts = "drafts";
    public const string TabUnpaid = "unpaid";
    public const string TabAll = "all";

    private sealed class ListCounts { public int Drafts, Unpaid, All; }

    private static readonly ConditionalWeakTable<AppDatabase, ListCounts> Counts = new ConditionalWeakTable<AppDatabase, ListCounts>();

    private static ListCounts CountsOf(AppDatabase db, IBusinessContext<UserProfile> ctx) => Counts.GetValue(db, _ =>
    {
        var all = Scope.Of(db, ctx, db.OutgoingInvoiceSet);
        return new ListCounts { Drafts = Drafts(all).Count(), Unpaid = Unpaid(all).Count(), All = all.Count() };
    });

    public static string ListTab(AppDatabase db, IBusinessContext<UserProfile> ctx, string tab) =>
        tab == TabDrafts || tab == TabUnpaid || tab == TabAll ? tab
            : CountsOf(db, ctx).Drafts > 0 ? TabDrafts : TabUnpaid;

    public static bool IsTab(AppDatabase db, IBusinessContext<UserProfile> ctx, string tab, string which) => ListTab(db, ctx, tab) == which;

    public static IQueryable<OutgoingInvoice> Drafts(IQueryable<OutgoingInvoice> scoped) =>
        scoped.Where(i => i.Status == OutgoingInvoiceStatus.DRAFT);

    public static IQueryable<OutgoingInvoice> Unpaid(IQueryable<OutgoingInvoice> scoped) =>
        scoped.Where(i => i.Status == OutgoingInvoiceStatus.ISSUED || i.Status == OutgoingInvoiceStatus.OVERDUE || i.Status == OutgoingInvoiceStatus.PARTIALLY_PAID);

    public static string ListTitle(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        string.Format(App.Translations.InvoiceListTitle, CountsOf(db, ctx).All);

    public static string ListTitle(AppDatabase db, IBusinessContext<UserProfile> ctx, string tab) =>
        string.Format(App.Translations.InvoiceListTitle, TabCount(db, ctx, ListTab(db, ctx, tab)));

    public static string TabLabel(AppDatabase db, IBusinessContext<UserProfile> ctx, string which)
    {
        var n = CountsOf(db, ctx);
        return which == TabDrafts ? string.Format(App.Translations.InvoiceTabDrafts, n.Drafts)
            : which == TabUnpaid ? string.Format(App.Translations.InvoiceTabUnpaid, n.Unpaid)
            : string.Format(App.Translations.InvoiceTabAll, n.All);
    }

    public static int TabCount(AppDatabase db, IBusinessContext<UserProfile> ctx, string which)
    {
        var n = CountsOf(db, ctx);
        return which == TabDrafts ? n.Drafts : which == TabUnpaid ? n.Unpaid : n.All;
    }

    public static string StateCell(string state, bool unpaid, bool overdueState, DateTime due) =>
        unpaid ? WithOverdue(state, overdueState, DaysAfterDue(due)) : state ?? "";

    private static string WithOverdue(string state, bool overdueState, int days)
    {
        var text = OverdueText(days);
        if (text.Length == 0) return state ?? "";
        return overdueState ? char.ToUpper(text[0]) + text.Substring(1) : (state ?? "") + " · " + text;
    }

    public static string Money(decimal amount, string code) => Currencies.Format(amount, code);

    public static bool HasPublicLink(OutgoingInvoice invoice) =>
        invoice != null && invoice.Status != OutgoingInvoiceStatus.DRAFT && invoice.Status != OutgoingInvoiceStatus.CANCELLED;

    public static string PublicLink(AppDatabase db, OutgoingInvoice invoice) => HasPublicLink(invoice) ? InvoiceLinks.Url(db, invoice) : "";

    public static string NoteOf(AppDatabase db, OutgoingInvoice invoice)
    {
        var sale = FinanceLedger.SaleOf(invoice);
        return sale == null ? "" : (InvoicingSettingsQuery.GetApplicableInvoicingSettings(db, sale)?.InvoiceNote ?? "").Trim();
    }

    public static string NoteText(AppDatabase db, OutgoingInvoice invoice)
    {
        var note = NoteOf(db, invoice);
        return note.Length == 0 ? App.Translations.InvoiceNoteNone : note;
    }

    public static void SetNote(AppDatabase db, OutgoingInvoice invoice, string note)
    {
        var sale = FinanceLedger.SaleOf(invoice);
        if (sale == null)
            throw new BusinessException(App.Translations.InvoiceNoteNoCase);
        sale.InvoiceNote = (note ?? "").Trim();
    }
}
