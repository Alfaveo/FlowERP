namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using FA = Alfaveo.FaktApp.Client;

public static class FaktAppCallback
{

    [ThreadStatic] private static Guid? payingInvoice;

    public static bool PaymentFromFaktApp(OutgoingInvoice invoice) => invoice != null && payingInvoice == invoice.Id;

    public static void SetPaymentState(OutgoingInvoice invoice, OutgoingInvoiceStatus status)
    {
        payingInvoice = invoice.Id;
        try { invoice.Status = status; }
        finally { payingInvoice = null; }
    }

    public static bool ApplyPayment(AppDatabase db, OutgoingInvoice invoice, FA.Enum.InvoicePaymentStatus? payment, DateTime? paidDate, decimal? amountPaid, Tenant tenant = null)
    {

        using var origin = Origins.As(Origin.INTEGRATION, Origins.FaktApp);
        var before = PaymentOf(invoice);
        var reports = ReportsIn(db);
        var reported = ApplyReportedPayment(db, invoice, payment, paidDate, amountPaid);
        if (ReportsIn(db) == reports)
            Applied(db, invoice, tenant, before, Reported(invoice.FaktAppID, null, payment, paidDate, amountPaid, before.Status?.Code, before.Amount, before.Date), payment?.ToString() ?? "no payment");
        return reported;
    }

    private static bool ApplyReportedPayment(AppDatabase db, OutgoingInvoice invoice, FA.Enum.InvoicePaymentStatus? payment, DateTime? paidDate, decimal? amountPaid)
    {
        var partial = payment == FA.Enum.InvoicePaymentStatus.PartiallyPaid;
        amountPaid = AmountOf(payment, amountPaid);
        var stored = Stored(db, invoice);
        if (invoice.Status == OutgoingInvoiceStatus.PAID || stored.Paid)
            return ApplyOnPaid(db, invoice, payment, paidDate, amountPaid, stored);
        var amountBefore = invoice.AmountPaid;

        FinanceLedger.RecordPayment(db, invoice, paidDate, amountPaid, InvoicePaymentSource.FAKTAPP);
        if (payment == FA.Enum.InvoicePaymentStatus.Paid)
        {
            if (invoice.Status != OutgoingInvoiceStatus.PAID) SetPaymentState(invoice, OutgoingInvoiceStatus.PAID);
            return true;
        }
        if (!partial)
            return false;
        if (invoice.Status != OutgoingInvoiceStatus.PARTIALLY_PAID
            && (invoice.Status != OutgoingInvoiceStatus.OVERDUE || invoice.AmountPaid != amountBefore))
            SetPaymentState(invoice, OutgoingInvoiceStatus.PARTIALLY_PAID);
        return true;
    }

    private static bool ApplyOnPaid(AppDatabase db, OutgoingInvoice invoice, FA.Enum.InvoicePaymentStatus? payment, DateTime? paidDate, decimal? amountPaid, StoredValues stored)
    {
        var held = stored.Paid ? stored.AmountPaid : invoice.AmountPaid;
        var heldDate = Fin.RealOrNull(stored.Paid ? stored.PaidDate : invoice.PaidDate);
        var reportedDate = Fin.RealOrNull(paidDate);

        var keep = heldDate ?? reportedDate;
        if (keep.HasValue && invoice.PaidDate?.Date != keep.Value.Date) invoice.PaidDate = keep.Value.Date;
        if (payment == FA.Enum.InvoicePaymentStatus.PartiallyPaid || payment == FA.Enum.InvoicePaymentStatus.Unpaid || (amountPaid.HasValue && amountPaid.Value < held))
        {
            ReportOnPaid(db, invoice, PaidReport.Less, payment, amountPaid ?? 0m, held, reportedDate);
            return true;
        }
        if (amountPaid.HasValue && amountPaid.Value > held)
        {

            FinanceLedger.RecordPayment(db, invoice, reportedDate, amountPaid, InvoicePaymentSource.FAKTAPP);
            if (keep.HasValue) invoice.PaidDate = keep.Value.Date;
            ReportOnPaid(db, invoice, PaidReport.More, payment, amountPaid.Value, held, reportedDate);
            return true;
        }
        if (reportedDate.HasValue && heldDate.HasValue && reportedDate.Value.Date != heldDate.Value.Date)
            ReportOnPaid(db, invoice, PaidReport.OtherDate, payment, amountPaid ?? held, held, reportedDate);
        return payment == FA.Enum.InvoicePaymentStatus.Paid;
    }

    public static decimal? AmountOf(FA.Enum.InvoicePaymentStatus? payment, decimal? amountPaid) =>
        payment == FA.Enum.InvoicePaymentStatus.Paid && amountPaid == 0m ? null : amountPaid;

    public static string Reported(string faktAppId, FA.Enum.DocumentState? state, FA.Enum.InvoicePaymentStatus? payment, DateTime? paidDate, decimal? amountPaid,
        string heldStatus, decimal heldAmount, DateTime? heldDate) =>
        Journal.Values(("FaktAppID", faktAppId ?? ""), ("DocumentState", state?.ToString()), ("PaymentStatus", payment?.ToString()),
            ("PaidDate", Fin.RealOrNull(paidDate)?.Date), ("AmountPaid", Number(amountPaid)),
            ("HeldStatus", heldStatus), ("HeldAmountPaid", Number(heldAmount)), ("HeldPaidDate", Fin.RealOrNull(heldDate)?.Date));

    private static string Number(decimal? amount) => amount?.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture);

    private static (OutgoingInvoiceStatus Status, decimal Amount, DateTime? Date) PaymentOf(OutgoingInvoice invoice) =>
        (invoice.Status, invoice.AmountPaid, Fin.RealOrNull(invoice.PaidDate)?.Date);

    private static void Applied(AppDatabase db, OutgoingInvoice invoice, Tenant tenant, (OutgoingInvoiceStatus Status, decimal Amount, DateTime? Date) before, string inputs, string what)
    {
        var after = PaymentOf(invoice);
        var status = before.Status?.Code != after.Status?.Code;
        var amount = before.Amount != after.Amount;
        var date = before.Date != after.Date;
        if (db == null || (!status && !amount && !date))
            return;
        var company = invoice.Tenant ?? tenant;
        if (company == null)
        {
            App.Log.Warning($"[FaktApp] invoice {invoice.Number} has no company: FaktApp's change of its payment has no journal entry.");
            return;
        }
        var was = new List<(string, object)>();
        var now = new List<(string, object)>();
        if (status) { was.Add(("Status", before.Status?.Code)); now.Add(("Status", after.Status?.Code)); }
        if (amount) { was.Add(("AmountPaid", before.Amount)); now.Add(("AmountPaid", after.Amount)); }
        if (date) { was.Add(("PaidDate", before.Date)); now.Add(("PaidDate", after.Date)); }
        var code = invoice.Currency?.Code;
        Journal.AppendOnce(db, company, Journal.InvoiceFaktAppPayment, new JournalEntry
        {
            Origin = Origin.INTEGRATION,
            Actor = JournalUi.ActorFaktApp,
            Area = Area.INVOICING,
            EntityType = nameof(OutgoingInvoice),
            EntityId = invoice.Id.ToString(),
            RecordLabel = invoice.Number ?? "",
            Amount = after.Amount,
            Before = Journal.Values(was.ToArray()),
            After = Journal.Values(now.ToArray()),
            Inputs = inputs,
            Reason = $"FaktApp reports {what}: paid {Currencies.Format(before.Amount, code)} -> {Currencies.Format(after.Amount, code)}, status {before.Status?.Code} -> {after.Status?.Code}.",
            Reversible = false,
            Correction = App.Translations.MsgJournalCorrectionFaktAppPayment,
        });
    }

    private enum PaidReport { Less, More, OtherDate, Cancelled }

    private static void ReportOnPaid(AppDatabase db, OutgoingInvoice invoice, PaidReport kind, FA.Enum.InvoicePaymentStatus? payment, decimal reported, decimal held, DateTime? date)
    {
        var code = invoice.Currency?.Code;
        if (db != null) Reports.GetOrCreateValue(db).Count++;
        var what = kind switch
        {
            PaidReport.Less => $"FaktApp reports {payment?.ToString() ?? "no payment"} ({Currencies.Format(reported, code)}) of the paid invoice; FlowERP keeps {Currencies.Format(held, code)}.",
            PaidReport.More => $"FaktApp reports {Currencies.Format(reported, code)} paid of the paid invoice, {Currencies.Format(reported - held, code)} more than FlowERP had ({Currencies.Format(held, code)}): the overpayment is a payment of {(date.HasValue ? Fin.Date(date.Value) : "today")}.",
            PaidReport.OtherDate => $"FaktApp reports the payment of the paid invoice on {(date.HasValue ? Fin.Date(date.Value) : "-")}; FlowERP keeps its paid date.",
            _ => $"FaktApp cancelled the invoice FlowERP holds paid ({Currencies.Format(held, code)}); FlowERP keeps it as it is.",
        };
        App.Log.Info($"[FaktApp] invoice {invoice.Number}: {what}");
        var task = kind switch
        {
            PaidReport.Less => string.Format(App.Translations.MsgFaktAppPaidLower, invoice.Number, Currencies.Format(reported, code), Currencies.Format(held, code)),
            PaidReport.More => string.Format(App.Translations.MsgFaktAppOverpaid, invoice.Number, Currencies.Format(reported - held, code), Currencies.Format(reported, code), Currencies.Format(held, code)),
            PaidReport.Cancelled => string.Format(App.Translations.MsgFaktAppPaidCancelled, invoice.Number, Currencies.Format(held, code)),
            _ => null,
        };
        if (task != null)
            FaktAppSplit.Notice(db, invoice, task);
        if (db == null || invoice.Tenant == null)
            return;
        try
        {
            Journal.AppendOnce(db, invoice.Tenant, Journal.InvoicePaymentReport, new JournalEntry
            {
                Origin = Origin.INTEGRATION,
                Actor = JournalUi.ActorFaktApp,
                Area = Area.INVOICING,
                EntityType = nameof(OutgoingInvoice),
                EntityId = invoice.Id.ToString(),
                RecordLabel = invoice.Number ?? "",
                Amount = reported,

                Inputs = $"{invoice.FaktAppID} {(kind == PaidReport.Cancelled ? "Cancelled " : "")}{payment?.ToString() ?? ""} {reported.ToString(System.Globalization.CultureInfo.InvariantCulture)} {date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? ""}",
                Reason = what,
                Reversible = false,
                Correction = App.Translations.MsgJournalCorrectionPaidReport,
            });
        }
        catch (Exception ex)
        {
            App.Log.Error($"[FaktApp] the journal entry of FaktApp's report on the paid invoice {invoice.Number} failed", ex);
        }
    }

    public static int ReportsIn(AppDatabase db) => db != null && Reports.TryGetValue(db, out var c) ? c.Count : 0;

    private sealed class ReportCount { public int Count; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, ReportCount> Reports =
        new System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, ReportCount>();

    public static bool IsImported(string faktAppId) => faktAppId == FaktAppHandoff.ImportedMarker;

    public static bool InFaktApp(string faktAppId) =>
        !string.IsNullOrWhiteSpace(faktAppId) && !IsImported(faktAppId);

    public static bool InFaktApp(OutgoingInvoice invoice) => invoice != null && InFaktApp(invoice.FaktAppID);

    public static bool FaktAppReportsPayment(string faktAppId, Func<bool> faktAppOn) =>
        InFaktApp(faktAppId) || (!IsImported(faktAppId) && faktAppOn());

    public static bool CanRecordPayment(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice) =>
        invoice != null && CanRecordPayment(db, ctx, invoice, () => Stored(db, invoice).FaktAppID);

    private static bool CanRecordPayment(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice, Func<string> storedFaktAppId)
    {
        if (PaymentFromFaktApp(invoice))
            return InFaktApp(invoice);
        if (!Access.Can(ctx, db, Permission.InvoiceIssue) || TenantContext.IsTechnical(TenantContext.UserOf(ctx)))
            return false;
        return !FaktAppReportsPayment(storedFaktAppId(), () => Mailer.FaktAppSendsInvoices(db, invoice));
    }

    public static bool KeepsFaktAppIdAndPayment(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice)
    {
        if (invoice == null)
            return true;
        var stored = Stored(db, invoice);
        return KeepsFaktAppId(invoice, stored) && KeepsPayment(db, ctx, invoice, stored);
    }

    private static bool KeepsFaktAppId(OutgoingInvoice invoice, StoredValues values)
    {
        var stored = values.FaktAppID ?? "";
        var now = invoice.FaktAppID ?? "";
        if (stored == now)
            return true;
        return stored.Length == 0 && now.Length > 0 && HandedOver.TryGetValue(invoice, out var given) && given.Value == now;
    }

    private sealed class Given { public string Value; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OutgoingInvoice, Given> HandedOver =
        new System.Runtime.CompilerServices.ConditionalWeakTable<OutgoingInvoice, Given>();

    public static void HandedOverInThisSave(OutgoingInvoice invoice)
    {
        if (invoice == null || string.IsNullOrEmpty(invoice.FaktAppID))
            return;
        HandedOver.AddOrUpdate(invoice, new Given { Value = invoice.FaktAppID });
    }

    private static bool KeepsPayment(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice, StoredValues stored)
    {
        if (stored.PaidDate?.Date == invoice.PaidDate?.Date && stored.AmountPaid == invoice.AmountPaid)
            return true;
        var status = invoice.Status;
        var issued = status == OutgoingInvoiceStatus.ISSUED || status == OutgoingInvoiceStatus.OVERDUE
            || status == OutgoingInvoiceStatus.PARTIALLY_PAID || status == OutgoingInvoiceStatus.PAID;
        return issued && CanRecordPayment(db, ctx, invoice, () => stored.FaktAppID);
    }

    private sealed class StoredValues
    {
        public string FaktAppID;
        public DateTime? PaidDate;

        public bool Paid;
        public bool PartlyPaid;
        public decimal AmountPaid;
    }

    private static StoredValues Stored(AppDatabase db, OutgoingInvoice invoice)
    {
        var id = invoice.Id;
        if (id == Guid.Empty)
            return new StoredValues();
        var row = db.OutgoingInvoiceSet.Where(i => i.Id == id).Select(i => new StoredValues { FaktAppID = i.FaktAppID, PaidDate = i.PaidDate, AmountPaid = i.AmountPaid, Paid = i.Status == OutgoingInvoiceStatus.PAID, PartlyPaid = i.Status == OutgoingInvoiceStatus.PARTIALLY_PAID }).Take(1).ToList().FirstOrDefault();
        return row ?? new StoredValues();
    }

    [ThreadStatic] private static Guid? cancellingInvoice;

    public static bool CancellingFromFaktApp(OutgoingInvoice invoice) => invoice != null && cancellingInvoice == invoice.Id;

    private static readonly System.Text.Json.JsonSerializerOptions Json = new System.Text.Json.JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new FA.Client.Http.TolerantEnumConverter(throwOnInvalid: true) },
    };

    public static string Apply(AppDatabase db, string data)
    {
        var dto = System.Text.Json.JsonSerializer.Deserialize<FA.Documents.Invoice>(data, Json);
        if (dto == null)
            return Ignored("an empty body");
        App.Log.Info("InvoiceFromInvoicingAppIds", new { invoicingAppId = dto.Id, drsId = dto.ExternalId });

        var tenant = TenantOf(db, dto.Profile);
        if (tenant == null)
            return Ignored($"the document's profile ({dto.Profile?.IdentificationNumber}/{dto.Profile?.VATIdentificationNumber}) is the company of no single tenant");
        if (!OutgoingInvoiceDispatcher.TargetFor(db, tenant).Enabled)
            return Ignored($"tenant {tenant.Code} has no FaktApp integration");

        var invoice = Find(db, tenant, dto);

        if (invoice != null && invoice.FaktAppID == FaktAppHandoff.ImportedMarker)
            return Ignored($"invoice {invoice.Number} of tenant {tenant.Code} came from the import, FaktApp does not have it");
        if (invoice != null)
        {
            var applied = ApplyDocument(db, invoice, dto);

            FinanceCache.Save(db);
            return applied;
        }

        if (!FaktAppIncoming.IsIncoming(dto))
            return Ignored($"no invoice of tenant {tenant.Code} with id {dto.ExternalId} or FaktApp id {dto.Id}");
        var other = string.IsNullOrWhiteSpace(dto.Id) ? null : db.IncomingInvoiceSet.FirstOrDefault(i => i.FaktAppID == dto.Id && i.Tenant != tenant);
        if (other != null)
            return Ignored($"the supplier invoice with FaktApp id {dto.Id} is not of tenant {tenant.Code}");

        using (TrustLevels.WorkingIn(db, tenant))
            return FaktAppIncoming.Apply(db, dto, tenant);
    }

    public static void CheckBeforeApply(AppDatabase db, OutgoingInvoice invoice, FA.Documents.Invoice dto)
    {
        if (invoice == null || dto == null || invoice.Status != OutgoingInvoiceStatus.DRAFT || dto.Data?.DocumentState != FA.Enum.DocumentState.OutgoingIssued)
            return;
        var refused = FaktAppSplit.RefusalOf(db, invoice, dto.LineItems);
        if (refused != null)
            throw new BusinessException(refused);
    }

    public static string ApplyDocument(AppDatabase db, OutgoingInvoice invoice, FA.Documents.Invoice dto, bool read = false, bool? draftBefore = null)
    {

        CheckBeforeApply(db, invoice, dto);

        using var origin = Origins.As(Origin.INTEGRATION, Origins.FaktApp);
        TakeOver(invoice, dto);
        var state = dto.Data?.DocumentState;
        var payment = read ? PaymentOfRead(dto) : dto.Data?.PaymentStatus;
        var issued = state == FA.Enum.DocumentState.OutgoingIssued;
        var wasDraft = draftBefore ?? invoice.Status == OutgoingInvoiceStatus.DRAFT;

        var split = wasDraft && issued ? FaktAppSplit.MoveMissing(db, invoice, dto.LineItems) : "";

        if (issued && invoice.Status != OutgoingInvoiceStatus.CANCELLED)
            split += FaktAppSplit.TakePrices(invoice, dto.LineItems);
        if (issued)
            TakeIssue(invoice, dto, wasDraft);

        split += ApplyState(db, invoice, state, payment, wasDraft, dto.Data?.PaidDate, dto.Data?.AmountPaid);

        return $"invoice {invoice.Number}: FaktApp {dto.Id}, state {state}, payment {payment}, FlowERP status {invoice.Status?.Code}{split}";
    }

    public static FA.Enum.InvoicePaymentStatus? PaymentOfRead(FA.Documents.Invoice dto)
    {
        var payment = dto?.Data?.PaymentStatus;
        var paid = payment == FA.Enum.InvoicePaymentStatus.Paid || payment == FA.Enum.InvoicePaymentStatus.PartiallyPaid;
        return paid && dto.Data.PaidDate == null ? null : payment;
    }

    private static void TakeOver(OutgoingInvoice invoice, FA.Documents.Invoice dto)
    {
        if (string.IsNullOrEmpty(invoice.FaktAppID) && !string.IsNullOrEmpty(dto.Id))
            invoice.FaktAppID = dto.Id;
        if (dto.File != null && !string.IsNullOrEmpty(dto.File.Name) && dto.File.Content != null && dto.File.Content.Length > 0)
            invoice.Document.AddRevision(dto.File.Name, dto.File.Content);
        var number = dto.Data?.DocumentNumber;
        if (!string.IsNullOrWhiteSpace(number) && number != invoice.Number)
        {
            App.Log.Info($"[FaktApp] invoice {invoice.Number} is {number} in FaktApp.");
            invoice.Number = number;
        }
    }

    private static void TakeIssue(OutgoingInvoice invoice, FA.Documents.Invoice dto, bool wasDraft)
    {

        if (invoice.Status == OutgoingInvoiceStatus.DRAFT || (wasDraft && invoice.Status == OutgoingInvoiceStatus.ISSUED))
        {
            invoice.IssueDate = (DateTime?)dto.Data?.IssueDate ?? invoice.IssueDate ?? DateTime.Today;
            invoice.TaxPointDate = (DateTime?)dto.Data?.TaxableDate ?? invoice.IssueDate.Value;
            invoice.DueDate = (DateTime?)dto.Data?.DueDate ?? invoice.DueDate;
            if (invoice.Status == OutgoingInvoiceStatus.DRAFT)
                invoice.Status = OutgoingInvoiceStatus.ISSUED;
            App.Log.Info($"[FaktApp] draft {invoice.Number} issued in FaktApp - issued in FlowERP too.");
        }
        else if (!wasDraft && invoice.Status != OutgoingInvoiceStatus.CANCELLED)
        {
            if (dto.Data?.IssueDate != null) invoice.IssueDate = (DateTime?)dto.Data.IssueDate;
            if (dto.Data?.TaxableDate != null) invoice.TaxPointDate = (DateTime)dto.Data.TaxableDate;
            if (dto.Data?.DueDate != null) invoice.DueDate = (DateTime)dto.Data.DueDate;
        }
    }

    public static Func<OutgoingInvoice, bool> ApplyStateFailFor;

    private static string ApplyState(AppDatabase db, OutgoingInvoice invoice, FA.Enum.DocumentState? state, FA.Enum.InvoicePaymentStatus? payment, bool wasDraft, DateTime? paidDate, decimal? amountPaid)
    {
        if (ApplyStateFailFor != null && ApplyStateFailFor(invoice))
            throw new InvalidOperationException("a failure the test instance forces in ApplyState");
        if (state == FA.Enum.DocumentState.OutgoingCancelled)
        {

            var paidBefore = Stored(db, invoice);
            if (invoice.Status == OutgoingInvoiceStatus.PAID || invoice.Status == OutgoingInvoiceStatus.PARTIALLY_PAID || paidBefore.Paid || paidBefore.PartlyPaid)
            {
                var heldAmount = paidBefore.Paid || paidBefore.PartlyPaid ? paidBefore.AmountPaid : invoice.AmountPaid;
                ReportOnPaid(db, invoice, PaidReport.Cancelled, payment, amountPaid ?? 0m, heldAmount, Fin.RealOrNull(paidDate));
                return "";
            }

            var before = PaymentOf(invoice);
            FinanceLedger.RecordPayment(null, invoice, paidDate, amountPaid, InvoicePaymentSource.FAKTAPP);

            MarkCancelledInFaktApp(invoice);
            if (invoice.Status != OutgoingInvoiceStatus.CANCELLED)
            {
                cancellingInvoice = invoice.Id;
                try { invoice.Status = OutgoingInvoiceStatus.CANCELLED; }
                finally { cancellingInvoice = null; }
                CaseInvoices.MarkCancelled(invoice);
            }

            Applied(db, invoice, null, before, Reported(invoice.FaktAppID, state, payment, paidDate, amountPaid, before.Status?.Code, before.Amount, before.Date), "the invoice cancelled");
            return "";
        }
        if (ApplyPayment(db, invoice, payment, paidDate, amountPaid))
            return "";
        if (state == FA.Enum.DocumentState.OutgoingIssued)
            ActivityEngine.OnFaktAppIssued(db, invoice);
        return "";
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> CancelledAt = new System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime>();

    private static void MarkCancelledInFaktApp(OutgoingInvoice invoice)
    {
        foreach (var old in CancelledAt.Where(kv => kv.Value < DateTime.Now.AddDays(-1)).Select(kv => kv.Key).ToList())
            CancelledAt.TryRemove(old, out _);
        CancelledAt[invoice.Id] = DateTime.Now;
    }

    public static bool CancelledInFaktApp(OutgoingInvoice invoice) => invoice != null && CancelledAt.ContainsKey(invoice.Id);

    private static OutgoingInvoice Find(AppDatabase db, Tenant tenant, FA.Documents.Invoice dto)
    {
        if (Guid.TryParse(dto.ExternalId, out var id))
        {
            var byId = Scope.Stamped(tenant, db.OutgoingInvoiceSet).FirstOrDefault(i => i.Id == id);
            if (byId != null)
                return byId;
        }
        return string.IsNullOrEmpty(dto.Id) ? null : Scope.Stamped(tenant, db.OutgoingInvoiceSet).FirstOrDefault(i => i.FaktAppID == dto.Id);
    }

    private static Tenant TenantOf(AppDatabase db, FA.Shared.Contact profile)
    {
        var ico = FaktAppIncoming.Norm(profile?.IdentificationNumber);
        var dic = FaktAppIncoming.Norm(profile?.VATIdentificationNumber);
        if (ico.Length == 0 && dic.Length == 0)
            return null;
        var matches = db.TenantSet.Where(t => t.Settings != null).ToList()
            .Where(t => (ico.Length > 0 && FaktAppIncoming.Norm(t.Settings.IdentificationNumber) == ico)
                || (dic.Length > 0 && FaktAppIncoming.Norm(t.Settings.VATIdentificationNumber) == dic))
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static string Ignored(string why)
    {
        App.Log.Warning($"[FaktApp] webhook update-outgoing-invoice-api ignored: {why}.");
        return "ignored: " + why;
    }
}

public static class FaktAppSplit
{
    public sealed class Plan
    {
        public List<OutgoingInvoiceItem> Missing = new List<OutgoingInvoiceItem>();

        public List<FA.Documents.LineItem> Unknown = new List<FA.Documents.LineItem>();
        public decimal Total => InvoiceAmounts.NetOf(Missing);
        public bool Ambiguous => Missing.Count > 0 && Unknown.Count > 0;
        public string Names => string.Join(", ", Missing.Select(i => i.Name));
        public string UnknownText => string.Join(", ", Unknown.Select(l => $"'{l.Description}' {l.Quantity} x {l.UnitPrice}"));
    }

    private static List<FA.Documents.LineItem> LinesOf(IEnumerable<FA.Documents.LineItem> faktAppLines) =>
        (faktAppLines ?? Enumerable.Empty<FA.Documents.LineItem>()).Where(l => l != null).ToList();

    private static FA.Documents.LineItem ById(IEnumerable<FA.Documents.LineItem> lines, OutgoingInvoiceItem item) =>
        lines.FirstOrDefault(l => !string.IsNullOrEmpty(item.FaktAppID) && l.Id == item.FaktAppID)
            ?? lines.FirstOrDefault(l => l.ExternalId == item.Id.ToString());

    private static List<OutgoingInvoiceItem> Pair(List<FA.Documents.LineItem> left, IEnumerable<OutgoingInvoiceItem> items, Func<OutgoingInvoiceItem, FA.Documents.LineItem> find)
    {
        var unpaired = new List<OutgoingInvoiceItem>();
        foreach (var item in items)
        {
            var hit = find(item);
            if (hit != null) left.Remove(hit);
            else unpaired.Add(item);
        }
        return unpaired;
    }

    public static Plan PlanOf(OutgoingInvoice invoice, IEnumerable<FA.Documents.LineItem> faktAppLines)
    {
        var items = invoice?.Items?.ToList() ?? new List<OutgoingInvoiceItem>();
        var left = LinesOf(faktAppLines);
        if (left.Count == 0)
            return new Plan { Missing = items.Where(i => string.IsNullOrEmpty(i.FaktAppID)).ToList() };

        var unmatched = Pair(left, items, item => ById(left, item));

        var byName = Pair(left, unmatched, item => left.FirstOrDefault(l => string.IsNullOrEmpty(l.ExternalId) && (l.Description ?? "").Trim() == (item.Name ?? "").Trim()));
        var missing = Pair(left, byName, item =>
        {

            var net = InvoiceToFaktAppMapper.NetUnitPrice(item);
            return left.FirstOrDefault(l => string.IsNullOrEmpty(l.ExternalId) && l.Quantity == item.Quantity
                && ((l.UnitPrice == item.UnitPrice && (l.Discount ?? 0m) == item.DiscountPercent) || (l.UnitPrice == net && (l.Discount ?? 0m) == 0m)));
        });
        return new Plan { Missing = missing, Unknown = left };
    }

    public static string RefusalOf(AppDatabase db, OutgoingInvoice invoice, IEnumerable<FA.Documents.LineItem> faktAppLines)
    {
        if (invoice == null)
            return null;
        var plan = PlanOf(invoice, faktAppLines);
        if (plan.Missing.Count == 0 || plan.Ambiguous || plan.Total == 0m)
            return null;
        return SalesOf(db, invoice, plan.Missing).Count == 0 ? NoCase(invoice) : null;
    }

    private static string NoCase(OutgoingInvoice invoice) =>
        $"Invoice {invoice.Number}: the lines FaktApp left out belong to no business case - nothing moved.";

    public static string MoveMissing(AppDatabase db, OutgoingInvoice invoice, IEnumerable<FA.Documents.LineItem> faktAppLines)
    {
        if (invoice == null)
            return "";

        var plan = PlanOf(invoice, faktAppLines);
        if (plan.Missing.Count == 0)
        {
            if (plan.Unknown.Count == 0)
                return "";
            Notice(db, invoice, $"FaktApp issued invoice {invoice.Number} with {plan.Unknown.Count} line(s) FlowERP does not have: {plan.UnknownText}. FlowERP's lines are all there; check the extra line(s) in FaktApp.");
            return $"; FaktApp has {plan.Unknown.Count} line(s) of its own";
        }
        var sources = plan.Missing.ToDictionary(i => i.Id, i => CaseInvoices.SourceLine(db, i));
        var sales = SalesOf(db, invoice, plan.Missing);
        if (!plan.Ambiguous && plan.Total != 0m && sales.Count == 0)
            throw new BusinessException(NoCase(invoice));
        var orders = db.SalesOrderSet.Where(o => o.OutgoingInvoice == invoice).ToList();

        if (plan.Ambiguous)
            return Hold(db, invoice, plan);
        if (plan.Total == 0m)
            return BackAtZero(db, invoice, plan, sources);
        return MoveToNewDraft(db, invoice, plan, sales, orders);
    }

    private static string Hold(AppDatabase db, OutgoingInvoice invoice, Plan plan)
    {
        var missing = plan.Missing;
        foreach (var item in missing)
            item.FaktAppID = Held;
        invoice.DateModified = DateTime.Now;
        App.Log.Warning($"[FaktApp] invoice {invoice.Number} issued in FaktApp without {missing.Count} line(s) ({Amount(plan.Total, invoice)} net) and with {plan.Unknown.Count} line(s) of its own - held for a person: {plan.Names}.");
        Notice(db, invoice, $"FaktApp issued invoice {invoice.Number} without {missing.Count} line(s) FlowERP had on it ({Amount(plan.Total, invoice)} without VAT): {plan.Names}; FaktApp has {plan.Unknown.Count} line(s) of its own instead: {plan.UnknownText}. FlowERP cannot tell whether they bill the same work, so nothing went to FaktApp and the lines are held (no invoice takes them by itself). Decide by closing this task: DONE = the lines go back among the lines to invoice (the next invoice of the customer takes them); DISMISS = FaktApp's own lines bill them, they stay invoiced.");
        return $"; {missing.Count} line(s) not in FaktApp and {plan.Unknown.Count} of FaktApp's own - held for a person, nothing moved";
    }

    private static string BackAtZero(AppDatabase db, OutgoingInvoice invoice, Plan plan, Dictionary<Guid, SalesOrderItem> sources)
    {
        var missing = plan.Missing;
        var names = plan.Names;
        var kept = missing.Where(i => sources[i.Id] == null).Select(i => i.Name).ToList();
        var keptText = kept.Count == 0 ? "" : $" Left on the invoice (no line of a business case): {string.Join(", ", kept)}.";
        foreach (var item in missing.Where(i => sources[i.Id] != null))
            CaseInvoices.Detach(db, item);
        App.Log.Warning($"[FaktApp] invoice {invoice.Number} issued in FaktApp without {missing.Count} line(s) at 0 ({names}) - they wait for the next invoice.");
        Notice(db, invoice, $"FaktApp issued invoice {invoice.Number} without {missing.Count} line(s) at 0 that FlowERP had on it: {names}. They are back among the lines to invoice and go on the customer's next invoice.{keptText}");
        return $"; {missing.Count} line(s) at 0 FaktApp left out wait for the next invoice";
    }

    private static string MoveToNewDraft(AppDatabase db, OutgoingInvoice invoice, Plan plan, List<Sale> sales, List<SalesOrder> orders)
    {
        var missing = plan.Missing;
        var names = plan.Names;
        var amount = Amount(plan.Total, invoice);
        var target = NewDraft(db, invoice, sales.FirstOrDefault());

        var bridged = Bridged.GetOrCreateValue(target);
        foreach (var sale in sales.Where(s => !bridged.Contains(s.Id) && !target.SaleInvoiceBridges.Any(b => b.Sale != null && b.Sale.Id == s.Id)))
        {
            db.SaleInvoiceBridgeSet.Add(new SaleInvoiceBridge { OutgoingInvoice = target, Sale = sale });
            bridged.Add(sale.Id);
        }
        foreach (var item in missing)
            CaseInvoices.MoveTo(db, item, target);

        foreach (var order in orders.Where(o => !o.Items.Any(l => l.OutgoingInvoiceItem != null && l.OutgoingInvoiceItem.Invoice != null && l.OutgoingInvoiceItem.Invoice.Id == invoice.Id)))
        {
            order.OutgoingInvoice = target;
            Scope.SetByProcess(order, "OutgoingInvoice");
        }
        invoice.DateModified = DateTime.Now;
        target.DateModified = DateTime.Now;

        AutoIssue.Request(target);

        var label = string.IsNullOrEmpty(target.Number) ? target.Id.ToString() : target.Number;
        App.Log.Warning($"[FaktApp] invoice {invoice.Number} issued in FaktApp without {missing.Count} line(s) ({amount} net): moved onto the new draft {label} for FaktApp - {names}.");
        Notice(db, target, $"FaktApp issued invoice {invoice.Number} without {missing.Count} line(s) that FlowERP had on it ({amount} without VAT): {names}. They moved onto this new invoice, which goes to FaktApp as a draft: check it there and issue it. If a line was removed in FaktApp on purpose, delete it from the draft in FaktApp.");
        return $"; {missing.Count} line(s) FaktApp left out ({amount}) moved onto the new draft {label}";
    }

    public const string Held = "held:faktapp-check";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, HashSet<Guid>> Handled =
        new System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, HashSet<Guid>>();

    public static List<OutgoingInvoiceItem> HeldOf(OutgoingInvoice invoice) =>
        (invoice?.Items?.ToList() ?? new List<OutgoingInvoiceItem>()).Where(i => i.FaktAppID == Held).ToList();

    public static bool ReportHeld(AppDatabase db, OutgoingInvoice invoice)
    {
        var held = HeldOf(invoice);
        if (held.Count == 0)
            return false;
        var template = ActivityTemplates.Ensure(db, ActivityEngine.FaktAppCheck);
        var before = template == null ? null : ActivityEngine.FindAllOpen(db, template, ActivityEngine.Links.Of(invoice))
            .Where(a => a.Source != null && a.Source.Code == ActivitySource.SYSTEM.Code).Select(a => a.Description ?? "").FirstOrDefault();
        var what = $"The lines of business cases held on the invoice {invoice.Number} still wait for a decision:{string.Join(", ", held.Select(i => i.Name))}. Only a person who may issue invoices decides: DONE = they go back among the lines to invoice; DISMISS = they are invoiced elsewhere.";
        if (before != null && before.Contains(what))
            return false;
        Notice(db, invoice, what);
        return true;
    }

    public static void OnTaskClosed(AppDatabase db, Activity activity)
    {
        if (activity?.Template == null || activity.Template.TriggerEvent != ActivityEngine.FaktAppCheck || activity.OutgoingInvoice == null)
            return;

        using var origin = Origins.As(Origin.RULE, Origins.FaktAppCheck);
        var invoice = activity.OutgoingInvoice;

        var handled = Handled.GetOrCreateValue(db);
        var held = invoice.Items.Where(i => i.FaktAppID == Held && !handled.Contains(i.Id)).ToList();
        if (held.Count == 0)
            return;

        var ctx = TenantContext.ExecutingContext(db);
        if (activity.Source == null || activity.Source.Code != ActivitySource.SYSTEM.Code || ctx == null || TenantContext.IsTechnical(TenantContext.UserOf(ctx))
            || !Access.CanIn(ctx, db, Permission.InvoiceIssue, invoice.Tenant))
        {
            App.Log.Warning($"[FaktApp] invoice {invoice.Number}: '{activity.Name}' closed by someone who may not decide about its held lines (a task of the system, InvoiceIssue): {held.Count} line(s) stay held, the task opens again.");
            ReportHeld(db, invoice);
            return;
        }
        var back = activity.Outcome != null && activity.Outcome.Code == ActivityOutcome.DONE.Code;
        foreach (var item in held)
        {
            handled.Add(item.Id);
            if (back && CaseInvoices.SourceLine(db, item) != null)
                CaseInvoices.Detach(db, item);
            else

                item.FaktAppID = back && item.SalesSubscription == null ? "" : CaseLines.KeptFaktApp;
        }
        invoice.DateModified = DateTime.Now;
        App.Log.Info($"[FaktApp] invoice {invoice.Number}: {held.Count} held line(s) {(back ? "back among the lines to invoice" : "kept as invoiced elsewhere")} ({activity.Outcome?.Code} by a person).");
    }

    public sealed class HalfApplied : BusinessException
    {
        public HalfApplied(string message, Exception inner) : base(message, inner) { }
    }

    public static string CatchUp(AppDatabase db, Tenant company)
    {
        var drafts = Scope.OfTenant(db, company, db.OutgoingInvoiceSet)
            .Where(i => i.Status == OutgoingInvoiceStatus.DRAFT && i.FaktAppID != null && i.FaktAppID != "" && i.FaktAppID != FaktAppHandoff.ImportedMarker)
            .OrderBy(i => i.Number)
            .ToList();
        var log = new List<string>();
        var moved = 0;
        foreach (var invoice in drafts)
        {
            var number = invoice.Number;
            bool applied;
            try
            {
                applied = CatchUpOne(db, invoice, log);
            }
            catch (HalfApplied)
            {
                throw;
            }
            catch (Exception ex)
            {

                App.Log.Error($"[FaktApp] catch-up of {number} failed: {(ex.InnerException ?? ex).Message}", ex);
                log.Add($"{number}: FAILED - {(ex.InnerException ?? ex).Message}");
                continue;
            }
            if (!applied)
                continue;
            moved++;
            try { db.SaveChanges(); }
            catch (Exception ex) { throw new HalfApplied($"the save after the catch-up of {number} failed", ex); }
        }
        log.Add($"{moved} of {drafts.Count} draft(s) FaktApp holds moved on in FaktApp (applied)");
        return string.Join("\n", log);
    }

    private static bool CatchUpOne(AppDatabase db, OutgoingInvoice invoice, List<string> log)
    {
        var number = invoice.Number;
        var target = OutgoingInvoiceDispatcher.TargetFor(db, invoice);
        if (!target.Enabled)
            return false;
        FA.Documents.Invoice dto;
        try
        {
            dto = OutgoingInvoiceDispatcher.ServiceFor(target).GetOutgoingAsync(invoice.FaktAppID).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            var detail = FaktAppShortList.Detail(ex);
            App.Log.Warning($"[FaktApp] draft {number} ({invoice.FaktAppID}) not read from FaktApp: {detail}");
            log.Add($"{number}: not read from FaktApp - {detail}");
            if (detail.StartsWith("404"))
                Notice(db, invoice, $"FaktApp no longer has the draft {number} ({invoice.FaktAppID}) that FlowERP handed over. Its lines are not invoiced anywhere: find out what happened in FaktApp; then cancel this draft here or hand it over again.");
            else

                Notice(db, invoice, $"The nightly catch-up of draft {number} ({invoice.FaktAppID}) cannot read it from FaktApp (the server log says why). Check the invoice in FaktApp and here; until then the night tries it again.");
            return false;
        }
        var state = dto?.Data?.DocumentState;
        var payment = FaktAppCallback.PaymentOfRead(dto);
        var cancelled = state == FA.Enum.DocumentState.OutgoingCancelled;
        var issued = state == FA.Enum.DocumentState.OutgoingIssued
            || payment == FA.Enum.InvoicePaymentStatus.Paid || payment == FA.Enum.InvoicePaymentStatus.PartiallyPaid;
        if (!cancelled && !issued)
            return false;

        FaktAppCallback.CheckBeforeApply(db, invoice, dto);

        try
        {
            var result = FaktAppCallback.ApplyDocument(db, invoice, dto, read: true);
            log.Add($"{number}: {result}");
            App.Log.Warning($"[FaktApp] {number}: FaktApp has it {state}, payment {payment}, its webhook never came - applied: {result}");
            Notice(db, invoice, $"FaktApp has invoice {invoice.Number} {(cancelled ? "cancelled" : "issued")}; the nightly catch-up applied it in FlowERP ({result}).");
        }
        catch (Exception ex)
        {
            throw new HalfApplied($"the catch-up of {number} failed while applying FaktApp's document", ex);
        }
        return true;
    }

    public static string TakePrices(OutgoingInvoice invoice, IEnumerable<FA.Documents.LineItem> faktAppLines)
    {
        var theirs = LinesOf(faktAppLines);
        var changed = (invoice?.Items?.ToList() ?? new List<OutgoingInvoiceItem>())
            .Select(item => TakePrice(item, ById(theirs, item)))
            .Where(change => change != null)
            .ToList();
        if (changed.Count == 0) return "";
        invoice.DateModified = DateTime.Now;
        App.Log.Info($"[FaktApp] invoice {invoice.Number}: FaktApp's price taken - {string.Join("; ", changed)}.");
        return $"; FaktApp's price taken: {string.Join("; ", changed)}";
    }

    private static string TakePrice(OutgoingInvoiceItem item, FA.Documents.LineItem line)
    {
        if (line == null || line.UnitPrice == null) return null;
        var quantity = line.Quantity ?? item.Quantity;
        var discount = line.Discount ?? 0m;
        var ours = InvoiceAmounts.LineNetRounded(item.Quantity, item.UnitPrice, item.DiscountPercent);
        var faktApp = InvoiceAmounts.LineNetRounded(quantity, line.UnitPrice.Value, discount);

        var tolerance = 0.01m * Math.Max(1m, Math.Abs(quantity));
        if (Math.Abs(ours - faktApp) <= tolerance) return null;

        var keepDiscount = discount == 0m && item.DiscountPercent > 0m && item.DiscountPercent < 100m;
        var unitPrice = keepDiscount ? Math.Round(line.UnitPrice.Value * 100m / (100m - item.DiscountPercent), 4, MidpointRounding.AwayFromZero) : line.UnitPrice.Value;
        var newDiscount = keepDiscount ? item.DiscountPercent : discount;
        var change = $"'{item.Name}' {item.Quantity:0.##} x {item.UnitPrice:0.##} -{item.DiscountPercent:0.##} % -> {quantity:0.##} x {unitPrice:0.##} -{newDiscount:0.##} %";
        item.Quantity = quantity;
        item.UnitPrice = unitPrice;
        item.DiscountPercent = newDiscount;
        return change;
    }

    private static string Amount(decimal total, OutgoingInvoice invoice) =>
        Currencies.Format(total) + " " + (invoice?.Currency?.Code ?? "");

    public static void Notice(AppDatabase db, OutgoingInvoice invoice, string what)
    {
        try
        {
            var template = ActivityTemplates.Ensure(db, ActivityEngine.FaktAppCheck);
            if (template == null)
            {
                App.Log.Warning($"[FaktApp] no Inbox task (template {ActivityEngine.FaktAppCheck} archived): {what}");
                return;
            }
            var activity = ActivityEngine.Create(db, template, ActivityEngine.Links.Of(invoice), DateTime.Today.AddDays(template.DueInDays), out var isNew, what, systemOnly: true);
            if (activity != null && !isNew && !(activity.Description ?? "").Contains(what))
                activity.Description = what + "\n\n" + activity.Description;
        }
        catch (Exception ex)
        {
            App.Log.Error($"[FaktApp] the Inbox task on {invoice?.Number} failed: {what}", ex);
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OutgoingInvoice, HashSet<Guid>> Bridged =
        new System.Runtime.CompilerServices.ConditionalWeakTable<OutgoingInvoice, HashSet<Guid>>();

    private static List<Sale> SalesOf(AppDatabase db, OutgoingInvoice invoice, List<OutgoingInvoiceItem> items)
    {
        var sales = items
            .Select(item => db.SalesOrderItemSet.Where(l => l.OutgoingInvoiceItem == item).Select(l => l.Order.Sale).FirstOrDefault() ?? item.SalesSubscription?.Sale)
            .Where(sale => sale != null)
            .GroupBy(sale => sale.Id).Select(g => g.First())
            .ToList();
        var own = invoice.SaleInvoiceBridges.Select(b => b.Sale).FirstOrDefault(s => s != null);
        if (sales.Count == 0 && own != null)
            sales.Add(own);
        return sales;
    }

    private static OutgoingInvoice NewDraft(AppDatabase db, OutgoingInvoice like, Sale sale)
    {
        var settings = InvoicingSettingsQuery.GetApplicableInvoicingSettings(db, sale);
        var tenant = like.Tenant ?? sale?.Tenant;
        using (tenant != null ? TenantContext.ForStamp(tenant) : null)
        {
            return db.OutgoingInvoiceSet.Add(new OutgoingInvoice
            {
                Tenant = tenant,
                TenantCode = tenant?.Code ?? string.Empty,
                Status = OutgoingInvoiceStatus.DRAFT,
                Currency = like.Currency ?? sale?.Currency,
                DueDate = DateTime.Now.AddDays(settings?.StandardLeadTimesDays ?? 14),
                TaxPointDate = DateTime.Today,
            });
        }
    }
}
