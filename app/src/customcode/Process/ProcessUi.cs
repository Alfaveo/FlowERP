namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class ProcessUi
{

    public static bool Offers(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, string actionCode)
    {
        var process = ProcessQuery.Of(db, sale);
        if (process == null || sale == null)
            return false;
        var action = ProcessAction.AllEntries.ToList().FirstOrDefault(a => a.Code == actionCode);
        if (action == null || !ProcessActions.Can(db, sale, action))
            return false;
        if (ProcessQuery.Phases(process).Any(p => p.Action != null && p.Action.Code == action.Code))
            return true;
        switch (action.Code)
        {
            case nameof(ProcessAction.CANCEL): return true;
            case nameof(ProcessAction.CREATE_INVOICE): return ProcessQuery.Has(process, ProcessFeatures.Lines);
            case nameof(ProcessAction.SEND_OFFER): return ProcessQuery.Has(process, ProcessFeatures.Offers);
            case nameof(ProcessAction.CONFIRM): return ProcessQuery.Has(process, ProcessFeatures.Lines) || ProcessQuery.Has(process, ProcessFeatures.Offers);
            default: return false;
        }
    }

    public static bool Offers(AppDatabase db, IBusinessContext<UserProfile> ctx, Purchase purchase, string actionCode)
    {
        var process = ProcessQuery.Of(db, purchase);
        if (process == null || purchase == null)
            return false;
        var action = ProcessAction.AllEntries.ToList().FirstOrDefault(a => a.Code == actionCode);
        if (action == null || !ProcessActions.Can(db, purchase, action))
            return false;
        return action.Code == ProcessAction.CANCEL.Code || ProcessQuery.Phases(process).Any(p => p.Action != null && p.Action.Code == action.Code);
    }

    public static bool Shows(AppDatabase db, Sale sale, string feature) => ProcessQuery.Has(db, sale, feature);

    public static bool Shows(AppDatabase db, Purchase purchase, string feature) => ProcessQuery.Has(ProcessQuery.Of(db, purchase), feature);

    private static bool Cs(AppDatabase db, ITenantOwned record) =>
        Languages.IsCzech(record?.Tenant?.DefaultLanguage);

    public sealed class PhaseMark
    {
        public int Limit { get; init; }
        public string Label { get; init; } = "";
        public bool Final { get; init; }
        public bool Cancelled { get; init; }
    }

    private sealed class PhaseState
    {
        public Process Process;
        public List<ProcessPhase> Phases = new List<ProcessPhase>();
        public int Current = -1;
        public bool Cancelled;
        public SaleStatus Status;
        public bool Czech;
    }

    private static PhaseState StateOf(Process process, SaleStatus status, bool cs)
    {
        var phases = ProcessQuery.Phases(process);
        return new PhaseState
        {
            Process = process,
            Phases = phases,
            Current = phases.FindIndex(p => p.Status != null && status != null && p.Status.Code == status.Code),
            Cancelled = status?.Code == "CANCELED",
            Status = status,
            Czech = cs,
        };
    }

    private static PhaseState StateOf(AppDatabase db, Purchase purchase) => purchase == null ? null : StateOf(ProcessQuery.Of(db, purchase), purchase.Status, Cs(db, purchase));

    private static bool BarVisible(PhaseState s) => s != null && (s.Cancelled || s.Phases.Count > 0);

    private static string BarLabel(PhaseState s)
    {
        if (s == null) return "";
        if (s.Cancelled) return App.Translations.MsgCaseBarCancelled;
        if (s.Current >= 0)
            return string.Format(App.Translations.MsgCaseBarPhase, s.Current + 1, s.Phases.Count, s.Phases[s.Current].Label);
        return s.Status?.Name ?? "";
    }

    private static long BarValue(PhaseState s) => s == null ? 0 : s.Cancelled ? Math.Max(s.Phases.Count, 1) : s.Current + 1;

    private static long BarMaximum(PhaseState s) => Math.Max(s?.Phases.Count ?? 0, 1);

    private static List<PhaseMark> BarMarks(PhaseState s)
    {
        var marks = new List<PhaseMark>();
        if (s == null) return marks;
        if (s.Cancelled)
        {
            marks.Add(new PhaseMark { Limit = 0, Label = BarLabel(s), Cancelled = true });
            return marks;
        }
        if (s.Current < 0)
            marks.Add(new PhaseMark { Limit = 0, Label = s.Status?.Name ?? "" });
        for (var i = 0; i < s.Phases.Count; i++)
            marks.Add(new PhaseMark { Limit = i + 1, Label = s.Phases[i].Label ?? "", Final = i == s.Phases.Count - 1 });
        return marks;
    }

    private static string Trail(PhaseState s)
    {
        if (s == null || s.Cancelled) return "";
        var parts = s.Phases.Select((p, i) => i < s.Current ? "✓ " + p.Label : i == s.Current ? "● " + p.Label : p.Label).ToList();
        var trail = string.Join("  ›  ", parts);
        if (s.Current < 0)
            trail = (trail.Length > 0 ? trail + "  |  " : "") + (s.Status?.Name ?? "");
        return trail;
    }

    private static string WithProcess(PhaseState s, string hint) =>
        ((s.Process != null ? string.Format(App.Translations.MsgCaseWithProcess, s.Process.Name) + " " : "") + hint).Trim();

    public static bool PhaseBarVisible(AppDatabase db, Purchase purchase) => BarVisible(StateOf(db, purchase));
    public static string PhaseBarLabel(AppDatabase db, Purchase purchase) => BarLabel(StateOf(db, purchase));
    public static long PhaseBarValue(AppDatabase db, Purchase purchase) => BarValue(StateOf(db, purchase));
    public static long PhaseBarMaximum(AppDatabase db, Purchase purchase) => BarMaximum(StateOf(db, purchase));
    public static List<PhaseMark> PhaseBarMarks(AppDatabase db, Purchase purchase) => BarMarks(StateOf(db, purchase));
    public static string PhaseTrail(AppDatabase db, Purchase purchase) => Trail(StateOf(db, purchase));

    public static string PhaseHint(AppDatabase db, Purchase purchase)
    {
        var s = StateOf(db, purchase);
        if (s == null)
            return "";
        var phase = s.Current >= 0 ? s.Phases[s.Current] : null;
        var next = phase?.Action != null && phase.Action.Code != ProcessAction.NONE.Code ? phase.Action : null;
        var hint = "";
        if (next != null)
        {
            var why = ProcessActions.WhyNot(db, purchase, next);
            var label = string.IsNullOrWhiteSpace(phase.ActionLabel) ? next.Name : phase.ActionLabel;
            hint = why == null ? string.Format(App.Translations.MsgCaseNextStep, label) : string.Format(App.Translations.MsgCaseNextStepWhy, label, why);
        }
        return WithProcess(s, hint);
    }

    public static bool Czech(AppDatabase db, ITenantOwned record) => Cs(db, record);

    public static string Amount(decimal value, string currency) => Currencies.Format(value, currency);

    public static string LineTotal(SalesOrderItem line) => line == null ? "" : Amount(CaseLines.Net(line), line.Order?.Sale?.Currency?.Code);

    public static string LineCase(SalesOrderItem line) => line?.Order?.Sale?.RunningNumber ?? "";

    public static string LineSource(AppDatabase db, SalesOrderItem line)
    {
        if (line?.Order == null || CaseLines.HandMade(line.Order))
            return "";
        return $"{(Cs(db, line.Order.Sale) ? "z partnera" : "from a partner")}: {line.Order.Number}";
    }

    public static string SubscriptionPeriod(SalesSubscription s) => s == null ? "" : Amount(CaseLines.PeriodNet(s), s.Sale?.Currency?.Code);

    public static string SubscriptionDiscount(AppDatabase db, SalesSubscription s) =>
        s == null || s.DiscountPercent == 0m ? "" : $"{(Cs(db, s.Sale) ? "sleva" : "discount")} {s.DiscountPercent:0.##} %";

    public static string InvoiceNumber(AppDatabase db, OutgoingInvoiceItem item, SalesSubscription s) =>
        item?.Invoice == null ? "" : string.IsNullOrWhiteSpace(item.Invoice.Number) ? (Cs(db, s?.Sale) ? "koncept" : "draft") : item.Invoice.Number;

    public static string InvoiceLineAmount(OutgoingInvoiceItem item, SalesSubscription s) =>
        item == null ? "" : Amount(InvoiceAmounts.LineNet(item.Quantity, item.UnitPrice, item.DiscountPercent), s?.Sale?.Currency?.Code);

    public sealed class CaseSummary
    {
        public bool Czech { get; init; }
        public string Currency { get; init; } = "";
        public bool HasSubscriptions { get; init; }
        public decimal PerPeriod { get; init; }
        public string PerPeriodText { get; init; } = "";
        public DateTime? NextInvoice { get; init; }
        public decimal NextInvoiceAmount { get; init; }

        public decimal OneOff { get; init; }

        public decimal Billed { get; init; }
        public decimal Uninvoiced { get; init; }

        public decimal AgreedNotOnInvoice { get; init; }

        public decimal Invoiced { get; init; }
        public decimal Drafts { get; init; }

        public List<CustomerMoney> Received { get; init; } = new List<CustomerMoney>();
        public bool ShowsCosts { get; init; }
        public decimal Costs { get; init; }

        public decimal Margin => Invoiced + Drafts + Uninvoiced - Costs;

        public string Text(decimal value) => $"{Currencies.Format(value)} {Currency}";
        public string OneOffText => Text(OneOff);
        public string UninvoicedText => Text(Uninvoiced);

        public string AgreedNote => string.Format(App.Translations.CaseFactAgreedInvoicedNote, Currencies.Format(OneOff), Currencies.Format(Billed));
        public bool ShowsAgreed => OneOff != 0m || Billed != 0m;
        public string InvoicedText => Text(Invoiced);
        public string CostsText => Text(Costs);
        public string MarginText => Text(Margin);
        public string NextInvoiceAmountText => Text(NextInvoiceAmount);
        public string NextInvoiceText => NextInvoice.HasValue ? $"{NextInvoice.Value:d. M. yyyy}" : "";
        public string DraftsText => Drafts != 0m ? $"+{Currencies.Format(Drafts)} {(Czech ? "koncept" : "draft")}" : "";
    }

    public sealed class CustomerMoney
    {
        public string Currency { get; init; } = "";
        public decimal InvoicedGross { get; init; }
        public decimal Paid { get; init; }
        public decimal Remaining { get; init; }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Dictionary<Guid, CaseSummary>> Summaries =
        new System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Dictionary<Guid, CaseSummary>>();

    public static CaseSummary Summary(AppDatabase db, Sale sale)
    {
        if (sale == null)
            return new CaseSummary();
        var cache = Summaries.GetOrCreateValue(db);
        if (!cache.TryGetValue(sale.Id, out var summary))
            cache[sale.Id] = summary = ComputeSummary(db, sale);
        return summary;
    }

    private static CaseSummary ComputeSummary(AppDatabase db, Sale sale)
    {
        var cs = Cs(db, sale);
        var cur = sale.Currency?.Code ?? "";
        var invoices = sale.SaleInvoiceBridges.Select(b => b.OutgoingInvoice).Where(i => i != null && i.Status != OutgoingInvoiceStatus.CANCELLED).Distinct().ToList();

        var issued = invoices.Where(i => i.Status != OutgoingInvoiceStatus.DRAFT).Select(i => InvoiceAmounts.Of(db, i)).ToList();
        var costs = ProcessQuery.Safe(sale.Orders).SelectMany(o => ProcessQuery.Safe(o.Costs)).Sum(c => c.Quantity * c.UnitCost);
        var active = ProcessQuery.Safe(sale.Subscriptions).Where(s => CaseLines.Active(s)).ToList();
        var current = CaseLines.CurrentForTotals(active);
        var perPeriod = current.GroupBy(s => ServiceManagementService.FrequencyOf(s)?.Code ?? "")
            .Select(g => $"{Currencies.Format(g.Sum(CaseLines.PeriodNet))} {cur} {CaseLines.Frequency(ServiceManagementService.FrequencyOf(g.First()), cs).ToLowerInvariant()}");
        var due = active.Where(s => s.NextBilling.HasValue && (!s.ValidTo.HasValue || s.NextBilling.Value.Date <= s.ValidTo.Value.Date)).OrderBy(s => s.NextBilling).ToList();
        var day = due.Count > 0 ? due[0].NextBilling.Value.Date : (DateTime?)null;
        var agreement = CaseLines.Agreement(db, sale);
        return new CaseSummary
        {
            Czech = cs,
            Currency = cur,
            HasSubscriptions = active.Count > 0,
            PerPeriod = current.Sum(CaseLines.PeriodNet),
            PerPeriodText = string.Join(", ", perPeriod),
            NextInvoice = day,
            NextInvoiceAmount = day.HasValue ? due.Where(s => s.NextBilling.Value.Date == day.Value).Sum(CaseLines.PeriodNet) : 0m,
            OneOff = agreement.Agreed,
            Billed = agreement.Billed,
            Uninvoiced = agreement.Remaining,
            AgreedNotOnInvoice = CaseLines.AgreedNotOnInvoice(db, sale),
            Invoiced = issued.Sum(a => a.Net),
            Drafts = invoices.Where(i => i.Status == OutgoingInvoiceStatus.DRAFT).Sum(InvoiceAmounts.Net),
            Received = Currencies.PerCurrency(issued, a => a.Currency, cur)
                .Select(g => new CustomerMoney { Currency = g.Key, InvoicedGross = g.Sum(a => a.Gross + a.Credited), Paid = g.Sum(a => a.Paid), Remaining = g.Sum(a => a.Remaining) })
                .ToList(),
            ShowsCosts = ProcessQuery.Has(db, sale, ProcessFeatures.Costs) || costs != 0m,
            Costs = costs,
        };
    }

    public static string Label(AppDatabase db, Sale sale) => ProcessQuery.Label(db, sale);

    public static IQueryable<Process> Processes(IQueryable<Process> set, AppDatabase db, IBusinessContext<UserProfile> ctx) => Scope.Of(db, ctx, set).OrderBy(p => p.Code);

    public static IQueryable<Process> SaleProcesses(IQueryable<Process> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Scope.Of(db, ctx, set).Where(p => !p.Archived && p.Kind != ProcessKind.PURCHASE);

    public static IQueryable<Process> PurchaseProcesses(IQueryable<Process> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Scope.Of(db, ctx, set).Where(p => !p.Archived && p.Kind == ProcessKind.PURCHASE);

    public static IQueryable<DefaultActivity> Templates(IQueryable<DefaultActivity> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var ids = Processes(db.ProcessSet, db, ctx).Select(p => p.Id).ToList();
        return set.Where(t => t.Process == null || ids.Contains(t.Process.Id));
    }

    public static bool CanChangeTemplate(AppDatabase db, IBusinessContext<UserProfile> ctx, DefaultActivity template)
    {
        if (template == null || TenancyUi.IsDeveloper(ctx))
            return true;
        var id = template.Id;
        return template.Process != null && !db.DefaultActivitySet.Any(t => t.Id == id && t.Process == null);
    }

    public static bool CanChangeRule(AppDatabase db, IBusinessContext<UserProfile> ctx, ActivityRule rule)
    {
        if (rule == null || TenancyUi.IsDeveloper(ctx))
            return true;
        return rule.Template?.Process != null || Access.Can(ctx, db, Permission.TenantManage);
    }

    public static bool DeletesRules(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid templateId)
    {
        var process = db.DefaultActivitySet.Where(t => t.Id == templateId).Select(t => t.Process).FirstOrDefault();
        return Scope.DeletesRules(db, ctx, process, Permission.TenantManage);
    }

    public static bool MayAddRule(AppDatabase db, IBusinessContext<UserProfile> ctx, DefaultActivity template, ActivityRule rule) =>
        rule != null && Scope.CanSave(db, ctx, Compositions.Stamped(db, ctx, rule), Permission.TenantManage);

    public static bool MayAddPhase(AppDatabase db, IBusinessContext<UserProfile> ctx, Process process, ProcessPhase phase) =>
        phase != null && Scope.CanChangeLine(db, ctx, phase.Process, Permission.TenantManage);

    public static string Path(string url) => AppUrls.Path(url);

    public static Sale CreateCase(AppDatabase db, IBusinessContext<UserProfile> ctx, Customer customer, string name, Process process, Currency currency)
    {
        if (customer == null)
            throw new BusinessException(App.Translations.MsgCaseChooseCustomer);
        var tenant = customer.Company?.Tenant ?? TenantContext.Current(db, ctx);
        var sale = db.SaleSet.Add(new Sale
        {
            Customer = customer,
            Currency = currency ?? customer.Currency ?? tenant?.DefaultCurrency,
            Name = (name ?? "").Trim(),
            Tenant = tenant,
            TenantCode = tenant?.Code ?? "",
            DeliveryApp = "",
            CrmId = "",
        });
        sale.Process = process ?? ProcessQuery.Suggest(db, sale);
        if (sale.Process != null && ProcessQuery.Has(sale.Process, ProcessFeatures.Makej))
            sale.DeliveryApp = "MAKEJ";
        if (sale.Currency == null)
            throw new BusinessException(App.Translations.MsgCaseChooseCurrencyCustomer);
        App.Log.Info($"[Process] new business case for {customer.Company?.Name}, process {sale.Process?.Code ?? "-"}.");
        return sale;
    }

    public static Purchase CreatePurchase(AppDatabase db, IBusinessContext<UserProfile> ctx, Supplier supplier, string name, Process process, Currency currency, Sale sale)
    {
        if (supplier == null)
            throw new BusinessException(App.Translations.MsgCaseChooseSupplier);
        var tenant = supplier.Company?.Tenant ?? TenantContext.Current(db, ctx);
        var purchase = db.PurchaseSet.Add(new Purchase
        {
            Supplier = supplier,
            Currency = currency ?? supplier.Currency ?? tenant?.DefaultCurrency ?? throw new BusinessException(App.Translations.MsgCaseChooseCurrencySupplier),
            Name = (name ?? "").Trim(),
            Tenant = tenant,
            TenantCode = tenant?.Code ?? "",
            Sale = sale,
            CrmId = "",
        });
        purchase.Process = process ?? ProcessQuery.Of(db, purchase);
        return purchase;
    }
}
