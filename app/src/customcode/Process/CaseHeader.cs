namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using Jetveo.Runtime.Api.Localization;

public static class CaseHeader
{

    public const int MaxSteps = 8;

    public static string Title(Sale sale)
    {
        if (sale == null)
            return "";
        var name = (sale.Name ?? "").Trim();
        var customer = (sale.Customer?.Company?.Name ?? "").Trim();
        foreach (var dash in new[] { " - ", " · ", ", " })
        {
            if (customer.Length > 0 && name.Length > customer.Length + dash.Length
                && name.EndsWith(dash + customer, StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - customer.Length - dash.Length).TrimEnd();
                break;
            }
        }
        return name.Length == 0 ? sale.RunningNumber : $"{sale.RunningNumber} · {name}";
    }

    public static string Day(DateTime? day) => CustomerUi.Day(day);

    public static string Customer(Sale sale) => sale?.Customer?.Company?.Name ?? "";

    public static bool HasCustomer(Sale sale) => sale?.Customer?.Company != null;

    public static string Origin(Sale sale)
    {
        if (sale == null)
            return "";
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(sale.CrmId))
            parts.Add(App.Translations.CaseOriginCloseveo);
        else if (ProcessQuery.Safe(sale.Orders).Any(o => CaseLines.Live(o) && !CaseLines.HandMade(o)))
            parts.Add(App.Translations.CaseOriginPartner);
        if (string.Equals((sale.DeliveryApp ?? "").Trim(), "MAKEJ", StringComparison.OrdinalIgnoreCase))
            parts.Add(App.Translations.CaseOriginMakej);
        return string.Join(" · ", parts);
    }

    public static string Kind(AppDatabase db, Sale sale)
    {
        var process = ProcessQuery.Of(db, sale);
        if (ProcessQuery.IsKind(process, ProcessKind.SUBSCRIPTION)) return "P";
        if (ProcessQuery.IsKind(process, ProcessKind.PROJECT)) return "PJ";
        if (ProcessQuery.IsKind(process, ProcessKind.SERVICE)) return "E";
        if (ProcessQuery.IsKind(process, ProcessKind.GOODS)) return "Z";
        return "";
    }

    public static bool IsKind(AppDatabase db, Sale sale, string kind) => Kind(db, sale) == kind;

    private static string Code(Sale sale) => sale?.Status?.Code?.Trim() ?? "";

    public static bool IsOpen(Sale sale)
    {
        var code = Code(sale);
        return sale != null && code != "DONE" && code != "CANCELED" && code != "ORDER_DECLINED" && code != "OFFER_DECLINED";
    }

    public static string Stage(AppDatabase db, Sale sale) => sale == null ? "" : ProcessQuery.Label(db, sale);

    public static Jetveo.Runtime.Api.UI.BoxSurface Tone(Sale sale)
    {
        var code = Code(sale);
        return code == "CANCELED" || code == "ORDER_DECLINED" || code == "OFFER_DECLINED" ? Jetveo.Runtime.Api.UI.BoxSurface.Danger
            : code == "DONE" ? Jetveo.Runtime.Api.UI.BoxSurface.Success
            : Jetveo.Runtime.Api.UI.BoxSurface.Info;
    }

    private static List<SalesOrderItem> GoodsLines(Sale sale) =>
        ProcessQuery.Safe(sale?.Orders).Where(CaseLines.Live)
            .SelectMany(o => ProcessQuery.Safe(o.Items))
            .Where(i => i.Item != null || i.Service?.Type == ServiceType.GOODS || i.DeliveredQuantity > 0m)
            .ToList();

    public static bool ShowsDeliveryPill(AppDatabase db, Sale sale) =>
        sale != null && (GoodsLines(sale).Count > 0 || ProcessQuery.Safe(sale.DeliveryNotes).Any(d => OfCase(d, sale)));

    private static string DeliveryState(AppDatabase db, Sale sale)
    {
        if (sale == null) return "none";
        var goods = GoodsLines(sale);
        var notes = ProcessQuery.Safe(sale.DeliveryNotes).Where(d => OfCase(d, sale)).ToList();
        if (goods.Count > 0)
        {
            var ordered = goods.Sum(l => l.Quantity);
            var delivered = goods.Sum(l => l.DeliveredQuantity);
            if (delivered == 0m && notes.Any(n => n.Status == DeliveryNoteStatus.DELIVERED))
            {
                var deliveredFromNotes = notes.Where(n => n.Status == DeliveryNoteStatus.DELIVERED)
                    .SelectMany(n => ProcessQuery.Safe(n.Items)).Sum(i => i.Quantity);
                delivered = Math.Min(ordered, deliveredFromNotes);
            }
            if (ordered > 0m && delivered >= ordered - 0.005m) return "done";
            if (delivered > 0m || notes.Any(n => n.Status == DeliveryNoteStatus.IN_TRANSIT || n.Status == DeliveryNoteStatus.DELIVERED)) return "partial";
            return "none";
        }
        if (notes.Count == 0) return "none";
        if (notes.All(n => n.Status == DeliveryNoteStatus.DELIVERED)) return "done";
        if (notes.Any(n => n.Status == DeliveryNoteStatus.DELIVERED || n.Status == DeliveryNoteStatus.IN_TRANSIT)) return "partial";
        return "none";
    }

    public static string DeliveryPill(AppDatabase db, Sale sale) => DeliveryState(db, sale) switch
    {
        "done" => App.Translations.CasePillDeliveryDone,
        "partial" => App.Translations.CasePillDeliveryPartial,
        _ => App.Translations.CasePillDeliveryNone,
    };

    public static Jetveo.Runtime.Api.UI.BoxSurface DeliveryTone(AppDatabase db, Sale sale) => DeliveryState(db, sale) switch
    {
        "done" => Jetveo.Runtime.Api.UI.BoxSurface.Success,
        "partial" => Jetveo.Runtime.Api.UI.BoxSurface.Warning,
        _ => Jetveo.Runtime.Api.UI.BoxSurface.Plain,
    };

    public static bool ShowsInvoicingPill(AppDatabase db, Sale sale) =>
        sale != null && (ProcessUi.Summary(db, sale).ShowsAgreed
            || ProcessQuery.Safe(sale.SaleInvoiceBridges).Any(b => b.OutgoingInvoice != null && OfCase(b.OutgoingInvoice, sale) && b.OutgoingInvoice.Status != OutgoingInvoiceStatus.CANCELLED));

    private static string InvoicingState(AppDatabase db, Sale sale)
    {
        if (sale == null) return "none";
        var summary = ProcessUi.Summary(db, sale);
        var billed = summary.Invoiced + summary.Drafts;
        if (summary.Invoiced > 0m && summary.Drafts <= 0.005m && summary.Uninvoiced <= 0.005m && !ShowsUnpaid(db, sale))
            return "paid";
        if (billed > 0m && summary.Uninvoiced <= 0.005m)
            return "done";
        if (billed > 0m)
            return "partial";
        return "none";
    }

    public static string InvoicingPill(AppDatabase db, Sale sale) => InvoicingState(db, sale) switch
    {
        "paid" => App.Translations.CasePillInvoicingPaid,
        "done" => App.Translations.CasePillInvoicingDone,
        "partial" => App.Translations.CasePillInvoicingPartial,
        _ => App.Translations.CasePillInvoicingNone,
    };

    public static Jetveo.Runtime.Api.UI.BoxSurface InvoicingTone(AppDatabase db, Sale sale) => InvoicingState(db, sale) switch
    {
        "paid" => Jetveo.Runtime.Api.UI.BoxSurface.Success,
        "done" => Jetveo.Runtime.Api.UI.BoxSurface.Info,
        "partial" => Jetveo.Runtime.Api.UI.BoxSurface.Warning,
        _ => Jetveo.Runtime.Api.UI.BoxSurface.Plain,
    };

    public static bool NoProcess(AppDatabase db, Sale sale) => sale != null && ProcessQuery.Of(db, sale) == null;

    public static bool HasProcesses(AppDatabase db, IBusinessContext<UserProfile> ctx) => ProcessUi.SaleProcesses(db.ProcessSet, db, ctx).Any();

    public static bool ChoosesProcess(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) => IsOpen(sale) && sale.Process == null && HasProcesses(db, ctx);

    public static bool ShowsSteps(AppDatabase db, Sale sale)
    {
        var kind = Kind(db, sale);
        return IsOpen(sale) && sale.Process != null && (kind == "PJ" || kind == "E" || kind == "Z") && Phases(db, sale).Count > 0;
    }

    private static List<ProcessPhase> Phases(AppDatabase db, Sale sale) => ProcessQuery.Phases(ProcessQuery.Of(db, sale)).Take(MaxSteps).ToList();

    private static int CurrentPhase(AppDatabase db, Sale sale) =>
        Phases(db, sale).FindIndex(p => p.Status != null && sale?.Status != null && p.Status.Code == sale.Status.Code);

    public static bool HasStep(AppDatabase db, Sale sale, int slot) => ShowsSteps(db, sale) && slot < Phases(db, sale).Count;

    public static string StepLabel(AppDatabase db, Sale sale, int slot)
    {
        var phases = Phases(db, sale);
        return slot < phases.Count ? $"{slot + 1}  {phases[slot].Label}" : "";
    }

    public static bool IsCurrentStep(AppDatabase db, Sale sale, int slot) => slot == CurrentPhase(db, sale);

    public static Jetveo.Runtime.Api.UI.BoxSurface StepTone(AppDatabase db, Sale sale, int slot)
    {
        var current = CurrentPhase(db, sale);
        return slot == current ? Jetveo.Runtime.Api.UI.BoxSurface.Info : slot < current ? Jetveo.Runtime.Api.UI.BoxSurface.Success : Jetveo.Runtime.Api.UI.BoxSurface.Plain;
    }

    public sealed class StageInfo
    {
        public string Name { get; init; } = "";
        public string State { get; init; } = "open";
    }

    public static List<StageInfo> Stages(AppDatabase db, Sale sale)
    {
        var none = new List<StageInfo>();
        var code = Code(sale);
        if (sale == null || !IsOpen(sale) || IsKind(db, sale, "P") || !(code == "ORDER_READY" || code == "INVOICED" || code == "PAID"))
            return none;
        var lines = ProcessQuery.Safe(sale.Orders).Where(CaseLines.Live).SelectMany(o => ProcessQuery.Safe(o.Items))
            .Where(i => i.SalesSubscription == null && !CaseLines.IsSubscriptionService(i.Service) && i.Item == null)
            .ToList();
        if (lines.Count < 2 || lines.Count > MaxSteps)
            return none;
        var byLines = lines.Any(l => l.OutgoingInvoiceItem != null) || !ProcessQuery.Safe(sale.SaleInvoiceBridges).Any(b => b.OutgoingInvoice != null);
        if (!byLines)
            return none;
        return lines.Select(l =>
        {
            var invoice = l.OutgoingInvoiceItem?.Invoice;
            var state = invoice == null || invoice.Status == OutgoingInvoiceStatus.CANCELLED ? "open"
                : invoice.Status == OutgoingInvoiceStatus.PAID ? "paid"
                : invoice.Status == OutgoingInvoiceStatus.DRAFT ? "draft" : "invoiced";
            return new StageInfo { Name = (l.Name ?? "").Trim(), State = state };
        }).ToList();
    }

    public static bool ShowsStages(AppDatabase db, Sale sale) => Stages(db, sale).Count > 0;

    public static string StageName(AppDatabase db, Sale sale, int slot)
    {
        var stages = Stages(db, sale);
        return slot < stages.Count ? stages[slot].Name : "";
    }

    public static string StageState(AppDatabase db, Sale sale, int slot)
    {
        var stages = Stages(db, sale);
        if (slot >= stages.Count) return "";
        return stages[slot].State switch
        {
            "paid" => App.Translations.CaseStagePaid,
            "invoiced" => App.Translations.CaseStageInvoiced,
            "draft" => App.Translations.CaseStageDraft,
            _ => App.Translations.CaseStageOpen,
        };
    }

    public static bool HasStage(AppDatabase db, Sale sale, int slot) => slot < Stages(db, sale).Count;

    public static Jetveo.Runtime.Api.UI.BoxSurface StageTone(AppDatabase db, Sale sale, int slot)
    {
        var stages = Stages(db, sale);
        return slot >= stages.Count ? Jetveo.Runtime.Api.UI.BoxSurface.Plain : stages[slot].State switch
        {
            "paid" => Jetveo.Runtime.Api.UI.BoxSurface.Success,
            "invoiced" or "draft" => Jetveo.Runtime.Api.UI.BoxSurface.Info,
            _ => Jetveo.Runtime.Api.UI.BoxSurface.Plain,
        };
    }

    private static ProcessAction NextAction(AppDatabase db, Sale sale)
    {
        var phase = ProcessQuery.Current(db, sale);
        return phase?.Action != null && phase.Action.Code != ProcessAction.NONE.Code ? phase.Action : null;
    }

    private static readonly string[] ForwardSteps =
    {
        nameof(ProcessAction.SEND_OFFER), nameof(ProcessAction.CONFIRM), nameof(ProcessAction.COMPLETE), nameof(ProcessAction.CREATE_INVOICE),
    };

    private static readonly string[] PrimarySteps =
    {
        nameof(ProcessAction.SEND_OFFER), nameof(ProcessAction.CONFIRM), nameof(ProcessAction.COMPLETE), nameof(ProcessAction.CREATE_INVOICE),
        nameof(ProcessAction.CLOSE),
    };

    private static string MainAction(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        var next = NextAction(db, sale);
        if (next != null && PrimarySteps.Contains(next.Code))
            return next.Code;
        return ForwardSteps.FirstOrDefault(code => Shows(db, ctx, sale, code));
    }

    public static bool IsNext(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, string actionCode) => MainAction(db, ctx, sale) == actionCode;

    public static bool MayRun(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, string actionCode)
    {
        if (!Access.CanWrite(ctx, db))
            return false;
        return actionCode switch
        {
            nameof(ProcessAction.COMPLETE) or nameof(ProcessAction.CREATE_INVOICE) or nameof(ProcessAction.CONFIRM) => Access.Can(ctx, db, Permission.OrderConfirm),
            nameof(ProcessAction.SEND_OFFER) => Access.Can(ctx, db, Permission.OfferSend),
            nameof(ProcessAction.CANCEL) => Access.Can(ctx, db, Permission.OrderCancel),
            _ => true,
        };
    }

    public static bool Shows(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, string actionCode) =>
        ProcessUi.Offers(db, ctx, sale, actionCode) && MayRun(db, ctx, sale, actionCode);

    public static bool ShowsNext(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, string actionCode) =>
        Shows(db, ctx, sale, actionCode) && IsNext(db, ctx, sale, actionCode);

    public static bool ShowsOther(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, string actionCode) =>
        Shows(db, ctx, sale, actionCode) && !IsNext(db, ctx, sale, actionCode);

    public static string NextNote(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        if (sale == null || !IsOpen(sale) || sale.Process == null)
            return "";
        var next = NextAction(db, sale);
        if (next == null)
            return "";
        var phase = ProcessQuery.Current(db, sale);
        var label = string.IsNullOrWhiteSpace(phase?.ActionLabel) ? next.Name : phase.ActionLabel;
        var why = ProcessActions.WhyNot(db, sale, next);
        if (why != null)
            return string.Format(App.Translations.MsgCaseNextStepWhy, label, why);
        if (!MayRun(db, ctx, sale, next.Code))
            return string.Format(App.Translations.CaseNextStepAsk, label);
        return "";
    }

    private static string Money(Sale sale, decimal value) => Currencies.Format(value, sale?.Currency?.Code);

    private static List<SalesSubscription> ActiveSubscriptions(Sale sale) =>
        ProcessQuery.Safe(sale?.Subscriptions).Where(s => CaseLines.Active(s) && OfCase(s, sale)).ToList();

    public static bool ShowsSubscription(AppDatabase db, Sale sale) => sale != null && IsOpen(sale) && ProcessUi.Summary(db, sale).HasSubscriptions;

    public static string SubscriptionText(AppDatabase db, Sale sale) => ProcessUi.Summary(db, sale).PerPeriodText;

    public static bool ShowsNextInvoice(AppDatabase db, Sale sale) => ShowsSubscription(db, sale) && ProcessUi.Summary(db, sale).NextInvoice != null;

    public static string NextInvoiceText(AppDatabase db, Sale sale)
    {
        var s = ProcessUi.Summary(db, sale);
        return s.NextInvoice == null ? "" : $"{Day(s.NextInvoice)} · {Money(sale, s.NextInvoiceAmount)}";
    }

    private static DateTime? SubscriptionEnd(Sale sale) =>
        ActiveSubscriptions(sale).Where(s => s.ValidTo.HasValue).Select(s => s.ValidTo).OrderBy(d => d).FirstOrDefault();

    public static bool ShowsSubscriptionEnd(AppDatabase db, Sale sale) => ShowsSubscription(db, sale) && SubscriptionEnd(sale) != null;

    public static string SubscriptionEndText(Sale sale) => Day(SubscriptionEnd(sale));

    public static SalesOffer OpenOfferOf(Sale sale) => OpenOffer(sale);

    private static SalesOffer OpenOffer(Sale sale)
    {
        if (sale == null || !IsOpen(sale))
            return null;
        var offers = ProcessQuery.Safe(sale.Offers).Where(o => OfCase(o, sale)).ToList();
        if (offers.Any(o => o.Status == SalesOfferStatus.CONFIRMED))
            return null;
        return offers.Where(o => o.Status == SalesOfferStatus.SENT || o.Status == SalesOfferStatus.NEW || o.Status == SalesOfferStatus.EXPIRED)
            .OrderByDescending(o => o.DateCreated).FirstOrDefault();
    }

    private static bool Expired(SalesOffer offer) =>
        offer != null && (offer.Status == SalesOfferStatus.EXPIRED || (HasDay(offer.ValidUntil) && offer.ValidUntil.Date < DateTime.Today));

    private static bool HasDay(DateTime d) => d.Year > 1900;

    private static decimal OfferTotal(SalesOffer offer) =>
        ProcessQuery.Safe(offer?.Items).Sum(i => i.Quantity * i.UnitPrice * (100m - i.DiscountPercent) / 100m);

    public static bool ShowsOffer(Sale sale, bool expired) => OpenOffer(sale) is SalesOffer o && Expired(o) == expired;

    public static string OfferLabel(Sale sale) => string.Format(App.Translations.CaseFactOffer, OpenOffer(sale)?.Number ?? "");

    public static string OfferText(Sale sale)
    {
        var offer = OpenOffer(sale);
        if (offer == null)
            return "";
        var amount = Money(sale, OfferTotal(offer));
        if (!HasDay(offer.ValidUntil))
            return amount;
        return string.Format(Expired(offer) ? App.Translations.CaseFactOfferExpired : App.Translations.CaseFactOfferValid, amount, Day(offer.ValidUntil));
    }

    private static DateTime? Deadline(AppDatabase db, Sale sale)
    {
        var kind = Kind(db, sale);
        if (sale == null || !IsOpen(sale) || !(kind == "PJ" || kind == "E" || kind == "Z"))
            return null;
        return ProcessQuery.Safe(sale.Orders)
            .Where(o => CaseLines.Live(o) && o.Status != SalesOrderStatus.PROCESSED && o.Status != SalesOrderStatus.NEW && o.RequiredDate.HasValue)
            .Select(o => o.RequiredDate).OrderBy(d => d).FirstOrDefault();
    }

    public static bool ShowsDeadline(AppDatabase db, Sale sale, bool overdue) =>
        Deadline(db, sale) is DateTime d && (d.Date < DateTime.Today) == overdue;

    public static string DeadlineText(AppDatabase db, Sale sale)
    {
        var d = Deadline(db, sale);
        if (d == null) return "";
        return d.Value.Date < DateTime.Today ? string.Format(App.Translations.CaseFactDeadlineOverdue, Day(d)) : Day(d);
    }

    private static bool OfCase(ITenantOwned record, Sale sale) =>
        record != null && sale != null && (record.Tenant == null ? sale.Tenant == null : sale.Tenant != null && record.Tenant.Id == sale.Tenant.Id);

    public static bool ShowsUnpaid(AppDatabase db, Sale sale) =>
        sale != null && ProcessUi.Summary(db, sale).Received.Any(m => m.Remaining > 0m);

    public static decimal UnpaidAmount(AppDatabase db, Sale sale) =>
        sale == null ? 0m : ProcessUi.Summary(db, sale).Received.Where(m => m.Remaining > 0m).Sum(m => m.Remaining);

    public static string UnpaidText(AppDatabase db, Sale sale)
    {
        if (sale == null) return "";
        var unpaid = ProcessUi.Summary(db, sale).Received.Where(m => m.Remaining > 0m).Select(m => (m.Currency, m.Remaining)).ToList();
        return unpaid.Count == 0 ? "" : Currencies.Format(unpaid);
    }

    public static string UnpaidOverdueCaption(AppDatabase db, Sale sale)
    {
        if (sale == null) return "";
        var unpaid = ProcessUi.Summary(db, sale).Received.Where(m => m.Remaining > 0m).ToList();
        if (unpaid.Count == 0) return "";
        var overdue = ProcessQuery.Safe(sale.SaleInvoiceBridges).Select(b => b.OutgoingInvoice)
            .Where(i => i != null && OfCase(i, sale) && InvoiceAmounts.IsOpen(i))
            .Distinct().Select(i => InvoiceAmounts.Of(db, i))
            .Where(a => a.Remaining > 0m && a.Overdue).ToList();
        if (overdue.Count == 0) return "";
        var byCurrency = Currencies.SumPerCurrency(overdue, a => a.Currency, a => a.Remaining, sale.Currency?.Code);
        var formatted = unpaid.Count == 1 && byCurrency.Count == 1 && byCurrency[0].Code == unpaid[0].Currency
            ? Currencies.Format(byCurrency[0].Amount) : Currencies.Format(byCurrency);
        return string.Format(App.Translations.CaseFactOverdueNote, formatted);
    }

    public static bool ShowsMargin(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) =>
        sale != null && Access.Can(ctx, db, Permission.CostsView) && ProcessUi.Summary(db, sale).Costs > 0m;

    public static decimal MarginValue(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) =>
        !ShowsMargin(db, ctx, sale) ? 0m : ProcessUi.Summary(db, sale).Margin;

    public static string MarginText(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) =>
        !ShowsMargin(db, ctx, sale) ? "" : ProcessUi.Summary(db, sale).MarginText;

    public static string MarginCaption(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) =>
        !ShowsMargin(db, ctx, sale) ? "" : string.Format(App.Translations.CaseFactMarginCosts, ProcessUi.Summary(db, sale).CostsText);

    public static Jetveo.Runtime.Api.UI.BoxSurface MarginSurface(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) =>
        ShowsMargin(db, ctx, sale) && ProcessUi.Summary(db, sale).Margin < 0m
            ? Jetveo.Runtime.Api.UI.BoxSurface.Danger
            : Jetveo.Runtime.Api.UI.BoxSurface.Plain;

    private static List<OutgoingInvoice> Drafts(Sale sale) =>
        ProcessQuery.Safe(sale?.SaleInvoiceBridges).Select(b => b.OutgoingInvoice)
            .Where(i => i != null && i.Status == OutgoingInvoiceStatus.DRAFT && OfCase(i, sale)).Distinct().OrderBy(i => i.DateCreated).ToList();

    public static bool ShowsDraft(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) => Drafts(sale).Count > 0 && Access.Can(ctx, db, Permission.InvoiceIssue);

    public static OutgoingInvoice FirstDraft(Sale sale) => Drafts(sale).FirstOrDefault();

    public static string DraftLabel(Sale sale)
    {
        var count = Drafts(sale).Count;
        return count == 0 ? "" : count == 1 ? App.Translations.CaseFactDraft : string.Format(App.Translations.CaseFactDrafts, count);
    }

    public static string DraftAmount(Sale sale)
    {
        var drafts = Drafts(sale);
        if (drafts.Count == 0) return "";

        return Currencies.Format(Currencies.SumPerCurrency(drafts, d => Currencies.CodeOf(d.Currency, sale.Currency, sale.Tenant?.DefaultCurrency),
            d => ProcessQuery.Safe(d.Items).Sum(x => x.Quantity * x.UnitPrice * (100m - x.DiscountPercent) / 100m), sale.Currency?.Code));
    }

    private static List<Activity> Tasks(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        if (sale == null) return new List<Activity>();
        var user = ctx.User;
        return ActivityKinds.Listed(db, ctx, Scope.Of(db, ctx, db.ActivitySet))
            .Where(a => a.Sale == sale && a.Status == ActivityState.NEW && a.Visibility == ActivityVisibility.BUSINESS)
            .ToList()
            .Where(a => ActivityInbox.IsOverdue(a) || (a.Owner != null && user != null && a.Owner == user))
            .OrderBy(a => a.DueDate ?? DateTime.MaxValue).ToList();
    }

    public static bool ShowsTask(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) => Tasks(db, ctx, sale).Count > 0;

    public static Activity FirstTask(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) => Tasks(db, ctx, sale).FirstOrDefault();

    public static string TaskTitle(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        var first = FirstTask(db, ctx, sale);
        return first == null ? "" : ActivityInbox.TemplateTitle(first);
    }

    public static string TaskDue(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        var tasks = Tasks(db, ctx, sale);
        if (tasks.Count == 0) return "";
        var due = ActivityInbox.DueLabel(tasks[0]);
        return tasks.Count > 1 ? due + " " + string.Format(App.Translations.CaseFactTaskMore, tasks.Count - 1) : due;
    }

    public static string DetailsResponsible(Sale sale)
    {
        string name;
        try { name = sale?.CreatedBy?.Name; } catch (Exception) { name = null; }
        return string.IsNullOrWhiteSpace(name) ? App.Translations.CaseDetailsNobody : name;
    }

    public static string DetailsOrderNumbers(Sale sale)
    {
        if (sale == null) return "";
        var all = new List<string>();
        var own = (sale.CustomerOrderNumber ?? "").Trim();
        if (own.Length > 0) all.Add(own);
        all.AddRange(ProcessQuery.Safe(sale.Orders).Where(CaseLines.Live).Select(o => (o.CustomerOrderNumber ?? "").Trim()).Where(n => n.Length > 0));
        return string.Join(", ", all.Distinct());
    }

    public static string DetailsDueDays(AppDatabase db, Sale sale)
    {
        if (sale == null) return "";
        if (sale.InvoiceDueDays.HasValue)
            return string.Format(App.Translations.CaseDetailsDueDaysValue, sale.InvoiceDueDays.Value);
        var own = db.InvoicingSettingsSet.FirstOrDefault(s => s.Sale == sale);
        return own == null ? "" : string.Format(App.Translations.CaseDetailsDueDaysValue, own.StandardLeadTimesDays);
    }

    public static string InvoicingDefaultsCaption(AppDatabase db, Sale sale)
    {
        var inherited = InvoicingSettingsQuery.GetInheritedInvoicingSettings(db, sale, sale?.Customer?.Company);
        var due = inherited?.StandardLeadTimesDays ?? 14;
        var delivery = inherited?.StandardDeliveryTimeDays ?? 7;
        var required = inherited?.StandardRequiredDays ?? 14;
        return string.Format(App.Translations.CaseInvoicingInherited, due, delivery, required);
    }

    public static string Tab(string label, int count) => label + (count > 0 ? $" ({count})" : "");

    public static bool ShowsTab(AppDatabase db, Sale sale, string feature, bool any, bool mayCreate) =>
        sale != null && (any || (mayCreate && ProcessUi.Shows(db, sale, feature)));

    public static int OpenActivities(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale) =>
        sale == null ? 0 : ActivityKinds.Listed(db, ctx, Scope.Of(db, ctx, db.ActivitySet)).Count(a => a.Sale == sale && a.Status == ActivityState.NEW);

    public static string InvoicesFooter(AppDatabase db, Sale sale, int line)
    {
        var received = ProcessUi.Summary(db, sale).Received;
        var sentences = received.Count == 0
            ? new List<string> { string.Format(App.Translations.CaseInvoicedPaid, Money(sale, 0m), Money(sale, 0m), Money(sale, 0m)) }
            : received.Select(m => string.Format(App.Translations.CaseInvoicedPaid,
                Currencies.Format(m.InvoicedGross, m.Currency), Currencies.Format(m.Paid, m.Currency), Currencies.Format(m.Remaining, m.Currency))).ToList();
        if (line < 0 || line >= sentences.Count)
            return "";
        return line < FooterLines - 1 ? sentences[line] : string.Join(" | ", sentences.Skip(line));
    }

    private const int FooterLines = 3;
}
