namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

public static class FinanceLedger
{
    public sealed class Row
    {
        public FinanceEntryKind Kind;
        public FinanceSource Source;
        public string Key = "", Name = "";
        public DateTime Month;
        public DateTime? CashDate;
        public bool Paid;
        public decimal Amount, AmountBase, VatBase;
        public Currency Currency;
        public CostCategory CostCategory;
        public Company Company;
        public Sale Sale;
        public Service Service;
        public FinanceItem PlanItem;

        public Purpose Purpose;

        public FinanceLayer Layer;
        public FinanceCashGroup CashGroup;
        public DateTime? ExpectedDate, LateDate;

        public decimal? AmountHigh;
        public SalesOrder SalesOrder;
        public SalesSubscription Subscription;
        public OutgoingInvoice OutgoingInvoice;
        public IncomingInvoice IncomingInvoice;

        public Row Copy() => (Row)MemberwiseClone();
    }

    public static string Rebuild(AppDatabase db, Tenant tenant)
    {
        var rates = FinanceRates.Of(db, tenant);
        var settings = Fin.SettingsOf(db, tenant);
        var delays = FinancePosition.CustomerDelays(db, tenant);
        var payments = Payments.Of(db, tenant);
        var rows = new List<Row>();
        foreach (var invoice in Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Where(i => i.Status != OutgoingInvoiceStatus.DRAFT && i.Status != OutgoingInvoiceStatus.CANCELLED).ToList())
            rows.AddRange(Rows(db, invoice, rates, payments.Of(invoice), delays));
        foreach (var note in Scope.OfTenant(db, tenant, db.CreditNoteSet).ToList())
            rows.AddRange(Rows(db, note, rates, delays));
        var incoming = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.Status != IncomingInvoiceStatus.CANCELLED).ToList();
        var family = new Advances(incoming);
        foreach (var invoice in incoming)
            rows.AddRange(Rows(db, tenant, invoice, rates, payments.Of(invoice), family));
        foreach (var cost in Scope.OfTenant(db, tenant, db.SalesOrderCostSet).ToList())
            rows.AddRange(Rows(db, tenant, cost, rates));
        foreach (var item in Scope.OfTenant(db, tenant, db.FinanceItemSet).Where(i => i.Scenario == null).ToList().Where(i => !EstimateOnly(i)))

            rows.AddRange(RecurringRows(db, item, settings, rates, Fin.Start, Fin.ThisMonth));

        NetAgainstInvoices(rows, rows.Where(IsSupplierDocument).Select(r => (r.Company.Id, r.Month, r.AmountBase)));
        var result = Upsert(db, tenant, null, rows, e => true);
        var revenue = rows.Where(r => r.Kind == FinanceEntryKind.REVENUE).Sum(r => r.AmountBase);
        var costs = rows.Where(r => r.Kind == FinanceEntryKind.COST).Sum(r => r.AmountBase);
        return string.Format(App.Translations.MsgFinRebuilt, rows.Count, Fin.N0(revenue), Fin.N0(costs), rates.BaseCode, result)
            + (rates.Missing.Count > 0 ? "; " + string.Format(App.Translations.MsgFinRebuiltNoRate, string.Join(", ", rates.Missing)) : "");
    }

    public static void OnInvoiceChanged(AppDatabase db, OutgoingInvoice invoice) => Safely(db, () => invoice?.Tenant, () => $"invoice {invoice?.Number}", tenant =>
    {
        if (invoice == null) return;
        var rates = FinanceRates.Of(db, tenant);
        var delays = FinancePosition.CustomerDelays(db, tenant);
        var rows = invoice.Status == OutgoingInvoiceStatus.DRAFT || invoice.Status == OutgoingInvoiceStatus.CANCELLED
            ? new List<Row>() : Rows(db, invoice, rates, Payments.Of(db, tenant, invoice), delays);
        Upsert(db, tenant, rows, $"out:{invoice.Id}:");

        if (invoice.Id != Guid.Empty)
            foreach (var note in CreditNotes.Of(db, invoice).ToList())
                Upsert(db, tenant, Rows(db, note, rates, delays), $"cn:{note.Id}:");

        if (invoice.Status != OutgoingInvoiceStatus.DRAFT)
            FinanceForecast.OnInvoiceLeftDraft(db, invoice);
    });

    public static void OnCreditNoteChanged(AppDatabase db, CreditNote note) => Safely(db, () => note?.Tenant, () => $"credit note {note?.Number}", tenant =>
    {
        if (note == null) return;
        Upsert(db, tenant, Rows(db, note, FinanceRates.Of(db, tenant), FinancePosition.CustomerDelays(db, tenant)), $"cn:{note.Id}:");
    });

    public static void OnInvoiceChanged(AppDatabase db, IncomingInvoice invoice) => Safely(db, () => invoice?.Tenant, () => $"supplier invoice {invoice?.Number}", tenant =>
    {
        if (invoice == null) return;
        var rates = FinanceRates.Of(db, tenant);
        var family = new List<IncomingInvoice> { invoice };
        Advances advances = null;

        var pairs = PairsWithAdvance(invoice) && (IsAdvance(invoice.Number) || Scope.OfTenant(db, tenant, db.IncomingInvoiceSet)
            .Where(i => i.Status != IncomingInvoiceStatus.CANCELLED && i.Number != null && i.Number.Trim().ToUpper().StartsWith("ZF"))
            .Select(i => i.Number).ToList().Any(IsAdvance));
        if (pairs)
        {
            var all = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.Status != IncomingInvoiceStatus.CANCELLED).ToList();

            if (invoice.Status == IncomingInvoiceStatus.CANCELLED && IsAdvance(invoice.Number) && Settled(all.Concat(new[] { invoice }).ToList()).TryGetValue(invoice.Id, out var settledBy)) family.Add(settledBy);
            if (invoice.Status != IncomingInvoiceStatus.CANCELLED && !all.Contains(invoice)) all.Add(invoice);
            all = all.Where(i => i.Status != IncomingInvoiceStatus.CANCELLED).ToList();
            advances = new Advances(all);
            family.AddRange(all.Where(i => IsAdvance(i.Number)));
            family.AddRange(advances.Settled.Values);
        }
        advances ??= new Advances(new List<IncomingInvoice>());

        var months = new HashSet<DateTime>();
        foreach (var inv in family.Distinct())
        {
            var prefix = $"in:{inv.Id}";
            foreach (var m in WithUnsaved(db, tenant, Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => e.Scenario == null && e.SourceKey.StartsWith(prefix)).ToList(),
                e => (e.SourceKey ?? "").StartsWith(prefix, StringComparison.Ordinal)).Select(e => Fin.MonthOf(e.Month)))
                months.Add(m);
            var rows = inv.Status == IncomingInvoiceStatus.CANCELLED ? new List<Row>() : Rows(db, tenant, inv, rates, Payments.Of(db, tenant, inv), advances);
            foreach (var r in rows) months.Add(Fin.MonthOf(r.Month));
            Upsert(db, tenant, rows, prefix);
        }

        var company = invoice.Supplier?.Company;
        if (company != null)
            foreach (var m in months.Where(m => m <= Fin.ThisMonth).OrderBy(m => m))
                ItemsOfSupplierMonth(db, tenant, company, m, rates);

        if (months.Contains(Fin.ThisMonth))
            FinanceForecast.OnSupplierInvoiceOfThisMonth(db, tenant);
    });

    private static bool IsSupplierDocument(Row r) =>
        r.Kind == FinanceEntryKind.COST && r.Company != null && (r.Source == FinanceSource.IN_INVOICE || r.Source == FinanceSource.ORDER_COST);

    internal static void NetAgainstInvoices(List<Row> rows, IEnumerable<(Guid Company, DateTime Month, decimal Amount)> documents)
    {
        var left = documents.GroupBy(d => (d.Company, Fin.MonthOf(d.Month))).ToDictionary(g => g.Key, g => g.Sum(d => d.Amount));
        var items = rows.Where(r => r.Source == FinanceSource.RECURRING && r.Kind == FinanceEntryKind.COST && FinanceForecast.InForecastThisMonth(r.PlanItem))
            .OrderByDescending(r => Math.Abs(r.PlanItem.Amount)).ThenBy(r => r.PlanItem.Id).ToList();
        var gone = new HashSet<Row>();
        foreach (var r in items)
        {
            var key = (FinanceForecast.SupplierOfItem(r.PlanItem).Id, Fin.MonthOf(r.Month));
            if (!left.TryGetValue(key, out var docs) || docs <= 0m || r.AmountBase <= 0m) continue;
            var take = Math.Min(docs, r.AmountBase);
            left[key] = docs - take;
            var rest = Fin.R2(r.AmountBase - take);
            if (rest <= 0m) { gone.Add(r); continue; }
            var ratio = rest / r.AmountBase;
            r.Amount = Fin.R2(r.Amount * ratio);
            r.VatBase = Fin.R2(r.VatBase * ratio);
            r.AmountBase = rest;
        }
        rows.RemoveAll(gone.Contains);
    }

    internal static void ItemsOfSupplierMonth(AppDatabase db, Tenant tenant, Company company, DateTime month, FinanceRates.Table rates)
    {
        var items = Scope.OfTenant(db, tenant, db.FinanceItemSet).Where(i => i.Scenario == null).ToList()
            .Where(i => !EstimateOnly(i) && FinanceForecast.InForecastThisMonth(i) && FinanceForecast.SupplierOfItem(i)?.Id == company.Id).ToList();
        if (items.Count == 0) return;
        var settings = Fin.SettingsOf(db, tenant);
        var rows = items.SelectMany(i => RecurringRows(db, i, settings, rates, month, month)).ToList();
        var next = month.AddMonths(1);
        var companyId = company.Id;
        var documents = WithUnsaved(db, tenant, Scope.OfTenant(db, tenant, db.FinanceEntrySet)
                .Where(e => e.Scenario == null && e.Kind == FinanceEntryKind.COST && e.Company != null && e.Company.Id == companyId && e.Month >= month && e.Month < next
                    && (e.Source == FinanceSource.IN_INVOICE || e.Source == FinanceSource.ORDER_COST)).ToList(),
                e => e.Scenario == null && e.Kind == FinanceEntryKind.COST && e.Company != null && e.Company.Id == companyId && Fin.MonthOf(e.Month) == month
                    && (e.Source == FinanceSource.IN_INVOICE || e.Source == FinanceSource.ORDER_COST))
            .Select(e => (companyId, e.Month, e.AmountBase));
        NetAgainstInvoices(rows, documents);
        foreach (var i in items)
            Upsert(db, tenant, rows.Where(r => r.PlanItem == i).ToList(), $"rec:{i.Id}:{month:yyyy-MM}");
    }

    public static void OnOrderCostChanged(AppDatabase db, SalesOrderCost cost, bool deleted) => Safely(db, () => cost?.Tenant, () => $"order cost {cost?.Name}", tenant =>
    {
        if (cost == null) return;
        var prefix = $"cost:{cost.Id}";
        var before = WithUnsaved(db, tenant, Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => e.Scenario == null && e.SourceKey.StartsWith(prefix)).ToList(),
            e => (e.SourceKey ?? "").StartsWith(prefix, StringComparison.Ordinal));

        var writes = !deleted && cost.IncomingInvoice == null && !(cost.CrmId ?? "").StartsWith("incoming:");
        if (!writes && before.Count == 0) return;
        var rates = FinanceRates.Of(db, tenant);
        var rows = writes ? Rows(db, tenant, cost, rates) : new List<Row>();
        var months = before.Where(e => e.Kind == FinanceEntryKind.COST && e.Company != null).Select(e => (e.Company, Month: Fin.MonthOf(e.Month)))
            .Concat(rows.Where(IsSupplierDocument).Select(r => (r.Company, Month: Fin.MonthOf(r.Month))))
            .ToList();
        Upsert(db, tenant, rows, prefix);
        foreach (var (company, month) in months.GroupBy(x => (x.Company.Id, x.Month)).Select(g => g.First()).Where(x => x.Month <= Fin.ThisMonth).OrderBy(x => x.Month))
            ItemsOfSupplierMonth(db, tenant, company, month, rates);
    });

    public static void OnPaymentChanged(AppDatabase db, InvoicePayment payment)
    {
        if (payment?.OutgoingInvoice != null) OnInvoiceChanged(db, payment.OutgoingInvoice);
        if (payment?.IncomingInvoice != null) OnInvoiceChanged(db, payment.IncomingInvoice);
    }

    public static Func<string, bool> FailFor;

    public static Func<string, int> HoldFor;

    private static void Safely(AppDatabase db, Func<Tenant> tenantOf, Func<string> describe, Action<Tenant> work)
    {
        var what = "a document";
        Tenant tenant = null;
        try
        {

            what = describe();
            tenant = tenantOf();
            if (tenant == null || !Fin.On(tenant)) return;
            if (FailFor != null && FailFor(what)) throw new InvalidOperationException("a failure the test instance forces");
            work(tenant);

            var hold = HoldFor?.Invoke(what) ?? 0;
            if (hold > 0) System.Threading.Thread.Sleep(hold);
        }
        catch (Exception ex) { Failed(tenant, what, ex); }
    }

    private static void Failed(Tenant tenant, string what, Exception ex)
    {
        App.Log.Warning($"[Finance] {what} ({tenant?.Code}): the journal not followed ({(ex.InnerException ?? ex).Message}) - the night run or Recompute rebuilds the tenant's journal.");
    }

    public static void RecordPayment(AppDatabase db, OutgoingInvoice invoice, DateTime? paidDate, decimal? amountPaid, InvoicePaymentSource source)
    {
        if (invoice == null) return;
        var before = invoice.AmountPaid;
        Tenant tenant = null;
        var standing = new List<InvoicePayment>();
        if (db != null && amountPaid.HasValue)
        {
            tenant = invoice.Tenant;
            var id = invoice.Id;
            var stored = id == Guid.Empty ? null : Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Where(i => i.Id == id).Select(i => (decimal?)i.AmountPaid).FirstOrDefault();
            standing = Payments.StandingOf(db, tenant, invoice);
            before = PaidBefore(before, stored, standing);
        }
        if (Fin.Real(paidDate)) invoice.PaidDate = paidDate.Value.Date;
        if (amountPaid.HasValue) invoice.AmountPaid = amountPaid.Value;
        if (db == null || !amountPaid.HasValue) return;
        var grew = Growth(amountPaid.Value, before);
        if (grew > 0m)
            Payments.Add(db, new InvoicePayment { OutgoingInvoice = invoice, Currency = invoice.Currency }, invoice.Tenant, Fin.RealOrNull(paidDate) ?? Clock.Today, grew, source);
        else
            Payments.Lower(db, standing, amountPaid.Value, () => new InvoicePayment { OutgoingInvoice = invoice, Currency = invoice.Currency }, invoice.Tenant, source, invoice.Currency?.Code);
    }

    public static void RecordPayment(AppDatabase db, IncomingInvoice invoice, DateTime? paidDate, decimal? amountPaid, InvoicePaymentSource source)
    {
        if (invoice == null) return;
        var before = invoice.AmountPaid;
        Tenant tenant = null;
        var standing = new List<InvoicePayment>();
        if (db != null && amountPaid.HasValue)
        {
            tenant = invoice.Tenant;
            var id = invoice.Id;
            var stored = id == Guid.Empty ? null : Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.Id == id).Select(i => (decimal?)i.AmountPaid).FirstOrDefault();
            standing = Payments.StandingOf(db, tenant, invoice);
            before = PaidBefore(before, stored, standing);
        }
        if (Fin.Real(paidDate)) invoice.PaidDate = paidDate.Value.Date;
        if (amountPaid.HasValue) invoice.AmountPaid = amountPaid.Value;
        if (db == null || !amountPaid.HasValue) return;
        var currency = invoice.Currency ?? invoice.Tenant?.DefaultCurrency;
        var grew = Growth(amountPaid.Value, before);
        if (grew > 0m)
            Payments.Add(db, new InvoicePayment { IncomingInvoice = invoice, Currency = currency }, invoice.Tenant, Fin.RealOrNull(paidDate) ?? Clock.Today, grew, source);
        else
            Payments.Lower(db, standing, amountPaid.Value, () => new InvoicePayment { IncomingInvoice = invoice, Currency = currency }, invoice.Tenant, source, currency?.Code);
    }

    private static decimal Growth(decimal amountPaid, decimal before) => amountPaid > before ? amountPaid - before : 0m;

    public static void PaidByPerson(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null || FaktAppCallback.PaymentFromFaktApp(invoice)) return;
        var id = invoice.Id;
        var stored = db == null || id == Guid.Empty ? null
            : db.OutgoingInvoiceSet.Where(i => i.Id == id).Select(i => new { i.PaidDate, i.AmountPaid }).Take(1).ToList().FirstOrDefault();

        if (Fin.Real(invoice.PaidDate) && (stored == null || stored.PaidDate?.Date != invoice.PaidDate?.Date)) return;
        if (!Fin.Real(invoice.PaidDate) || (stored?.AmountPaid ?? invoice.AmountPaid) > 0m)
            invoice.PaidDate = Clock.Today;
    }

    public static void PaymentByPerson(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice)
    {
        if (invoice == null || db == null || FaktAppCallback.PaymentFromFaktApp(invoice) || !FaktAppCallback.CanRecordPayment(db, ctx, invoice)) return;
        var id = invoice.Id;
        var stored = id == Guid.Empty ? null
            : db.OutgoingInvoiceSet.Where(i => i.Id == id).Select(i => new { i.PaidDate, i.AmountPaid }).Take(1).ToList().FirstOrDefault();
        var storedAmount = stored?.AmountPaid ?? 0m;
        if (invoice.Status == OutgoingInvoiceStatus.PAID)
        {

            if (invoice.AmountPaid == storedAmount)
            {
                var amounts = InvoiceAmounts.Of(db, invoice);
                invoice.AmountPaid = Math.Max(storedAmount, amounts.Gross + amounts.Credited);
            }
        }

        else if (!Fin.Real(invoice.PaidDate) || (stored != null && stored.PaidDate?.Date == invoice.PaidDate?.Date))
            invoice.PaidDate = Clock.Today;
    }

    public static void RecordPaymentByPerson(AppDatabase db, OutgoingInvoice invoice, bool statusPaid, decimal amountBefore)
    {
        if (!statusPaid || invoice == null || db == null) return;
        if (invoice.Status != OutgoingInvoiceStatus.PAID && invoice.Status != OutgoingInvoiceStatus.PARTIALLY_PAID) return;
        var tenant = invoice.Tenant;
        if (tenant == null || FaktAppCallback.FaktAppReportsPayment(invoice.FaktAppID, () => Mailer.FaktAppSendsInvoices(db, invoice))) return;
        var grew = Growth(invoice.AmountPaid, PaidBefore(amountBefore, null, Payments.StandingOf(db, tenant, invoice)));
        if (grew <= 0m) return;
        Payments.Add(db, new InvoicePayment { OutgoingInvoice = invoice, Currency = invoice.Currency }, invoice.Tenant, Fin.RealOrNull(invoice.PaidDate) ?? Clock.Today, grew, InvoicePaymentSource.MANUAL);
        App.Log.Info($"[Finance] invoice {invoice.Number} ({tenant.Code}): a person's payment of {grew} recorded (paid {invoice.AmountPaid}).");
    }

    public static bool PartPaymentHasAmount(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null || FaktAppCallback.PaymentFromFaktApp(invoice)) return true;
        var id = invoice.Id;
        var stored = db == null || id == Guid.Empty ? 0m
            : db.OutgoingInvoiceSet.Where(i => i.Id == id).Select(i => (decimal?)i.AmountPaid).FirstOrDefault() ?? 0m;
        return invoice.AmountPaid > stored;
    }

    private static decimal PaidBefore(decimal inMemory, decimal? stored, List<InvoicePayment> payments) =>
        Math.Max(inMemory, Math.Max(stored ?? 0m, payments.Sum(p => p.Amount)));

    private sealed class Payments
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, List<InvoicePayment>> Added =
            new System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, List<InvoicePayment>>();

        private readonly Dictionary<Guid, List<(DateTime Day, decimal Amount)>> byInvoice = new Dictionary<Guid, List<(DateTime, decimal)>>();

        public static void Add(AppDatabase db, InvoicePayment payment, Tenant tenant, DateTime day, decimal amount, InvoicePaymentSource source)
        {
            payment.Tenant = tenant;
            payment.TenantCode = tenant?.Code ?? "";
            payment.Date = day.Date;
            payment.Amount = amount;
            payment.Source = source ?? InvoicePaymentSource.MANUAL;
            payment.Note = "";
            payment.CancelReason = "";
            Origins.OfPayment(payment, payment.Source);
            Added.GetOrCreateValue(db).Add(db.InvoicePaymentSet.Add(payment));
        }

        public static Payments Of(AppDatabase db, Tenant tenant)
        {
            var p = new Payments();
            var stored = Scope.OfTenant(db, tenant, db.InvoicePaymentSet).Where(x => x.CancelledAt == null)
                .Select(x => new { Out = (Guid?)x.OutgoingInvoice.Id, In = (Guid?)x.IncomingInvoice.Id, x.Id, x.Date, x.Amount }).ToList();
            var ids = new HashSet<Guid>(stored.Select(x => x.Id));
            foreach (var x in stored) p.Add(x.Out ?? x.In, x.Date, x.Amount);
            foreach (var x in Unsaved(db, ids).Where(x => (x.Tenant?.Id ?? Guid.Empty) == (tenant?.Id ?? Guid.Empty))) p.Add(x.OutgoingInvoice?.Id ?? x.IncomingInvoice?.Id, x.Date, x.Amount);
            return p;
        }

        public static List<(DateTime Day, decimal Amount)> Of(AppDatabase db, Tenant tenant, OutgoingInvoice invoice) =>
            StandingOf(db, tenant, invoice).Select(x => (x.Date.Date, x.Amount)).ToList();

        public static List<(DateTime Day, decimal Amount)> Of(AppDatabase db, Tenant tenant, IncomingInvoice invoice) =>
            StandingOf(db, tenant, invoice).Select(x => (x.Date.Date, x.Amount)).ToList();

        public static List<InvoicePayment> StandingOf(AppDatabase db, Tenant tenant, OutgoingInvoice invoice)
        {
            var id = invoice.Id;
            var stored = id == Guid.Empty ? new List<InvoicePayment>() : Scope.OfTenant(db, tenant, db.InvoicePaymentSet).Where(x => x.OutgoingInvoice.Id == id && x.CancelledAt == null).ToList();
            return Merge(db, stored, x => x.OutgoingInvoice == invoice);
        }

        public static List<InvoicePayment> StandingOf(AppDatabase db, Tenant tenant, IncomingInvoice invoice)
        {
            var id = invoice.Id;
            var stored = id == Guid.Empty ? new List<InvoicePayment>() : Scope.OfTenant(db, tenant, db.InvoicePaymentSet).Where(x => x.IncomingInvoice.Id == id && x.CancelledAt == null).ToList();
            return Merge(db, stored, x => x.IncomingInvoice == invoice);
        }

        public static void Lower(AppDatabase db, List<InvoicePayment> standing, decimal amountPaid, Func<InvoicePayment> make, Tenant tenant, InvoicePaymentSource source, string currency)
        {
            var target = Math.Max(0m, amountPaid);
            var left = standing.Sum(p => p.Amount);
            if (left <= target) return;
            var reason = string.Format(App.Translations.MsgFinPaymentLowered, Currencies.Format(target, currency));
            foreach (var p in standing.OrderByDescending(p => p.Date).ThenByDescending(p => p.DateCreated).ToList())
            {
                if (left <= target) break;
                p.CancelledAt = DateTime.Now;
                p.CancelReason = reason;
                left -= p.Amount;
                if (left < target)
                {
                    Add(db, make(), tenant, p.Date, target - left, source);
                    left = target;
                }
            }
        }

        public List<(DateTime Day, decimal Amount)> Of(OutgoingInvoice invoice) => byInvoice.TryGetValue(invoice.Id, out var l) ? l : new List<(DateTime, decimal)>();
        public List<(DateTime Day, decimal Amount)> Of(IncomingInvoice invoice) => byInvoice.TryGetValue(invoice.Id, out var l) ? l : new List<(DateTime, decimal)>();

        private void Add(Guid? invoice, DateTime day, decimal amount)
        {
            if (!invoice.HasValue) return;
            if (!byInvoice.TryGetValue(invoice.Value, out var l)) byInvoice[invoice.Value] = l = new List<(DateTime, decimal)>();
            l.Add((day.Date, amount));
        }

        private static List<InvoicePayment> Merge(AppDatabase db, List<InvoicePayment> stored, Func<InvoicePayment, bool> mine)
        {
            var ids = new HashSet<Guid>(stored.Select(x => x.Id));
            return stored.Concat(Unsaved(db, ids).Where(mine).Where(x => !stored.Contains(x)))
                .Where(x => x.CancelledAt == null).ToList();
        }

        private static IEnumerable<InvoicePayment> Unsaved(AppDatabase db, HashSet<Guid> stored) =>
            Added.TryGetValue(db, out var list) ? list.Where(x => x.CancelledAt == null && (x.Id == Guid.Empty || !stored.Contains(x.Id))).ToList() : new List<InvoicePayment>();
    }

    internal sealed class Parts
    {
        public readonly List<(DateTime Day, decimal Share)> Paid = new List<(DateTime, decimal)>();
        public decimal Rest = 1m;
        public decimal Settled;

        public static Parts Of(decimal gross, decimal paidAmount, bool inFull, IEnumerable<(DateTime Day, decimal Amount)> payments, DateTime fallback)
        {
            var p = new Parts();
            if (gross <= 0m)
            {
                if (inFull || paidAmount > 0m) p.Paid.Add((fallback.Date, 1m));
                else p.Settled = 1m;
                p.Rest = 0m;
                return p;
            }
            var target = inFull ? gross : Math.Min(Math.Max(paidAmount, 0m), gross);
            var left = target;
            var days = new SortedDictionary<DateTime, decimal>();
            foreach (var g in (payments ?? Enumerable.Empty<(DateTime Day, decimal Amount)>()).Where(x => x.Amount > 0m).GroupBy(x => x.Day.Date).OrderBy(g => g.Key))
            {
                if (left <= 0m) break;
                var amount = Math.Min(left, g.Sum(x => x.Amount));
                days[g.Key] = amount;
                left -= amount;
            }
            if (left > 0m) days[fallback.Date] = (days.TryGetValue(fallback.Date, out var a) ? a : 0m) + left;
            foreach (var d in days) p.Paid.Add((d.Key, d.Value / gross));
            p.Rest = inFull ? 0m : (gross - target) / gross;
            return p;
        }
    }

    private static IEnumerable<Row> Split(Row line, Parts parts)
    {
        var pieces = parts.Paid.Select(p => (Day: (DateTime?)p.Day, p.Share, Paid: true)).ToList();
        if (parts.Settled > 0m) pieces.Add((null, parts.Settled, true));
        if (parts.Rest > 0m) pieces.Add((line.CashDate, parts.Rest, false));
        if (pieces.Count == 0) pieces.Add((line.CashDate, 1m, false));
        var last = pieces.Count - 1;
        decimal amount = 0m, amountBase = 0m, vat = 0m;
        for (var i = 0; i < pieces.Count; i++)
        {
            var (day, share, paid) = pieces[i];
            var r = line.Copy();
            r.Key = i == last ? line.Key : day == null ? $"{line.Key}:settled" : $"{line.Key}:paid:{day:yyyyMMdd}";
            if (i == last)
            {
                r.Amount = line.Amount - amount;
                r.AmountBase = line.AmountBase - amountBase;
                r.VatBase = line.VatBase - vat;
            }
            else
            {
                r.Amount = Fin.R2(line.Amount * share);
                r.AmountBase = Fin.R2(line.AmountBase * share);
                r.VatBase = Fin.R2(line.VatBase * share);
                amount += r.Amount;
                amountBase += r.AmountBase;
                vat += r.VatBase;
            }
            if (paid)
            {
                r.Paid = true;
                r.CashDate = day;
                r.ExpectedDate = day;
                r.LateDate = day;
            }
            else r.Paid = false;
            yield return r;
        }
    }

    public static string Upsert(AppDatabase db, Tenant tenant, FinanceScenario scenario, List<Row> rows, Func<FinanceEntry, bool> inPart)
    {
        var existing = (scenario == null
                ? Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => e.Scenario == null)
                : db.FinanceEntrySet.Where(e => e.Scenario == scenario))
            .ToList().Where(inPart).ToList();
        if (scenario == null)
            existing = WithUnsaved(db, tenant, existing, inPart);
        return Write(db, tenant, scenario, rows, existing);
    }

    public static string Upsert(AppDatabase db, Tenant tenant, List<Row> rows, string prefix)
    {
        Expression<Func<FinanceEntry, bool>> part = e => e.Scenario == null && e.SourceKey.StartsWith(prefix);
        var existing = Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(part).ToList();
        return Write(db, tenant, null, rows, WithUnsaved(db, tenant, existing, e => (e.SourceKey ?? "").StartsWith(prefix, StringComparison.Ordinal)));
    }

    private sealed class Written
    {
        public readonly Dictionary<string, FinanceEntry> Added = new Dictionary<string, FinanceEntry>();
        private readonly HashSet<object> deletedRows = new HashSet<object>(ReferenceEqualityComparer.Instance);
        private readonly HashSet<Guid> deletedIds = new HashSet<Guid>();
        public void Deleted(FinanceEntry e) { deletedRows.Add(e); if (e.Id != Guid.Empty) deletedIds.Add(e.Id); if (!string.IsNullOrEmpty(e.SourceKey) && Added.TryGetValue(e.SourceKey, out var a) && ReferenceEquals(a, e)) Added.Remove(e.SourceKey); }
        public bool IsDeleted(FinanceEntry e) => deletedRows.Contains(e) || (e.Id != Guid.Empty && deletedIds.Contains(e.Id));
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Written> WrittenBy = new System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Written>();

    internal static List<FinanceEntry> WithUnsaved(AppDatabase db, Tenant tenant, List<FinanceEntry> existing, Func<FinanceEntry, bool> inPart)
    {
        var written = WrittenBy.GetOrCreateValue(db);
        var ids = new HashSet<Guid>(existing.Where(e => e.Id != Guid.Empty).Select(e => e.Id));
        var mine = written.Added.Values.Where(e => (e.Tenant?.Id ?? Guid.Empty) == (tenant?.Id ?? Guid.Empty));
        return existing
            .Concat(mine.Where(inPart).Where(e => !existing.Contains(e) && (e.Id == Guid.Empty || !ids.Contains(e.Id))))
            .Where(e => !written.IsDeleted(e))
            .ToList();
    }

    private static string Write(AppDatabase db, Tenant tenant, FinanceScenario scenario, List<Row> rows, List<FinanceEntry> existing)
    {
        var written = scenario == null ? WrittenBy.GetOrCreateValue(db) : null;
        var byKey = new Dictionary<string, FinanceEntry>();
        var removed = 0;
        foreach (var e in existing)
        {
            if (string.IsNullOrEmpty(e.SourceKey) || byKey.ContainsKey(e.SourceKey))
            {
                Delete(e);
                continue;
            }
            byKey[e.SourceKey] = e;
        }
        var added = 0;
        var changed = false;
        var seen = new HashSet<string>();
        foreach (var row in rows)
        {
            if (!seen.Add(row.Key))
                continue;
            if (!byKey.TryGetValue(row.Key, out var entry))
            {
                entry = db.FinanceEntrySet.Add(new FinanceEntry { Tenant = tenant, TenantCode = tenant?.Code ?? "", Scenario = scenario, SourceKey = row.Key });
                if (written != null) written.Added[row.Key] = entry;
                added++;
            }
            var before = Signature(entry);
            var money = MoneyOf(entry);
            Fill(entry, row);
            changed |= before != Signature(entry);
            StampMoney(entry, money);
        }
        foreach (var gone in byKey.Values.Where(e => !seen.Contains(e.SourceKey)).ToList())
            Delete(gone);

        if (scenario == null && (added > 0 || removed > 0 || changed))
            FinanceCache.Changed(db, tenant);
        return $"+{added} ~{existing.Count - removed} -{removed}";

        void Delete(FinanceEntry e)
        {
            written?.Deleted(e);
            db.FinanceEntrySet.Delete(e);
            removed++;
        }
    }

    internal static (string Money, bool Paid, DateTime? Cash) MoneyOf(FinanceEntry e) =>
        ($"{e.AmountBase}|{e.VatBase}|{e.Month:yyyyMM}|{e.CashDate:yyyyMM}", e.Paid, e.CashDate?.Date);

    internal static void StampMoney(FinanceEntry e, (string Money, bool Paid, DateTime? Cash) before)
    {
        var now = MoneyOf(e);
        if (now.Money != before.Money || (now.Paid != before.Paid && now.Cash != before.Cash)) e.DateModified = DateTime.Now;
    }

    private static string Signature(FinanceEntry e) =>
        $"{e.Kind?.Code}|{e.Source?.Code}|{e.Month:yyyyMMdd}|{e.CashDate:yyyyMMdd}|{e.Paid}|{e.Amount}|{e.AmountBase}|{e.VatBase}|{e.Layer?.Code}|{e.CashGroup?.Code}|{e.ExpectedDate:yyyyMMdd}|{e.LateDate:yyyyMMdd}|{e.Company?.Id}|{e.Sale?.Id}|{e.Service?.Id}|{e.CostCategory?.Id}|{e.Currency?.Id}|{e.Name}|{e.AmountHigh}|{e.Purpose?.Id}";

    public static void Fill(FinanceEntry e, Row r)
    {
        e.Kind = r.Kind;
        e.Source = r.Source;
        e.Name = r.Name ?? "";
        e.Month = Fin.MonthOf(r.Month);
        e.CashDate = r.CashDate?.Date;
        e.Paid = r.Paid;
        e.Amount = Fin.R2(r.Amount);
        e.Currency = r.Currency;
        e.AmountBase = Fin.R2(r.AmountBase);
        e.VatBase = Fin.R2(r.VatBase);
        e.CostCategory = r.CostCategory;
        e.Company = r.Company;
        e.Sale = r.Sale;
        e.Service = r.Service;
        e.PlanItem = r.PlanItem;
        e.Purpose = r.Purpose;

        e.Layer = r.Layer ?? FinanceLayer.ACTUAL;
        e.CashGroup = r.CashGroup ?? FinanceCashGroup.OTHER;
        e.ExpectedDate = r.ExpectedDate?.Date;
        e.LateDate = r.LateDate?.Date;
        e.AmountHigh = r.AmountHigh.HasValue ? Fin.R2(r.AmountHigh.Value) : (decimal?)null;
        e.SalesOrder = r.SalesOrder;
        e.Subscription = r.Subscription;
        e.OutgoingInvoice = r.OutgoingInvoice;
        e.IncomingInvoice = r.IncomingInvoice;
    }

    public static Sale SaleOf(OutgoingInvoice invoice) =>
        invoice?.SaleInvoiceBridges?.Select(b => b.Sale).FirstOrDefault(s => s != null) ?? invoice?.SaleOrders?.Select(o => o.Sale).FirstOrDefault(s => s != null);

    private static Sale SaleOf(OutgoingInvoiceItem item, Sale fallback) =>
        item?.SalesOrderItems?.Select(l => l.Order?.Sale).FirstOrDefault(s => s != null) ?? item?.SalesSubscription?.Sale ?? fallback;

    private static (DateTime Expected, DateTime Late) ExpectedOf(DateTime due, Company company, IReadOnlyDictionary<Guid, FinancePosition.Delay> delays)
    {
        FinancePosition.Delay? known = company != null && delays != null && delays.TryGetValue(company.Id, out var d) ? d : (FinancePosition.Delay?)null;
        return (due, due.AddDays(known?.Late ?? FinancePosition.NoHistoryDays));
    }

    public static List<Row> Rows(AppDatabase db, OutgoingInvoice invoice, FinanceRates.Table rates, List<(DateTime Day, decimal Amount)> payments = null, IReadOnlyDictionary<Guid, FinancePosition.Delay> delays = null)
    {
        var lines = new List<Row>();
        var sale = SaleOf(invoice);
        var company = sale?.Customer?.Company;
        InvoiceDocument doc = null;
        try { doc = InvoiceDocument.ForInvoice(db, invoice); }
        catch (Exception ex) { App.Log.Warning($"[Finance] invoice {invoice.Number}: {ex.Message} - lines counted without VAT."); }
        var items = invoice.Items.OrderBy(i => i.Name).ToList();
        var day = doc?.TaxPointDate ?? Fin.RealOrNull(invoice.TaxPointDate) ?? Fin.RealOrNull(invoice.IssueDate) ?? invoice.DateCreated.Date;
        var due = doc?.DueDate ?? Fin.RealOrNull(invoice.DueDate) ?? day.AddDays(14);
        var code = doc?.Currency ?? invoice.Currency?.Code ?? sale?.Currency?.Code ?? rates.BaseCode;

        InvoiceAmounts.Amounts amounts = null;
        try { amounts = InvoiceAmounts.Of(db, invoice); }
        catch (Exception ex) { App.Log.Warning($"[Finance] invoice {invoice.Number}: {ex.Message} - its amounts from its lines."); }
        var nets = new List<decimal>();
        var vats = new List<decimal>();
        for (var i = 0; i < items.Count; i++)
        {
            var line = doc != null && i < doc.Lines.Count ? doc.Lines[i] : null;
            nets.Add(line?.Net ?? Fin.R2(Fin.Net(items[i].Quantity, items[i].UnitPrice, items[i].DiscountPercent)));
            vats.Add(line?.Vat ?? 0m);
        }
        if (amounts != null && items.Count > 0)
        {
            nets[nets.Count - 1] += amounts.Net - nets.Sum();
            vats[vats.Count - 1] += amounts.Gross - amounts.Net - vats.Sum();
        }
        var gross = amounts?.Gross ?? nets.Sum() + vats.Sum();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var net = nets[i];
            var vat = vats[i];
            var lineSale = SaleOf(item, sale);
            var lineCompany = lineSale?.Customer?.Company ?? company;
            var (expected, late) = ExpectedOf(due, lineCompany, delays);
            lines.Add(new Row
            {
                Kind = FinanceEntryKind.REVENUE,
                Source = FinanceSource.OUT_INVOICE,
                Key = $"out:{invoice.Id}:{item.Id}",
                Name = $"{invoice.Number} {item.Name}".Trim(),
                Month = day,
                CashDate = due,
                Amount = net,
                Currency = invoice.Currency ?? sale?.Currency,
                AmountBase = Fin.R2(rates.ToBase(net, code, day)),
                VatBase = Fin.R2(rates.ToBase(vat, code, day)),
                Company = lineCompany,
                Sale = lineSale,
                Service = item.Service,
                Layer = FinanceLayer.ACTUAL,
                CashGroup = FinanceCashGroup.ISSUED_INVOICES,
                ExpectedDate = expected,
                LateDate = late,
                OutgoingInvoice = invoice,
            });
        }
        var parts = Parts.Of(gross, invoice.AmountPaid, invoice.Status == OutgoingInvoiceStatus.PAID, payments, Fin.RealOrNull(invoice.PaidDate) ?? due);
        return lines.SelectMany(l => Split(l, parts)).ToList();
    }

    public static List<Row> Rows(AppDatabase db, CreditNote note, FinanceRates.Table rates, IReadOnlyDictionary<Guid, FinancePosition.Delay> delays = null)
    {
        var rows = new List<Row>();
        var original = note.Invoice;
        if (original == null || original.Status == OutgoingInvoiceStatus.CANCELLED || !Fin.Real(note.IssueDate))
            return rows;
        var sale = SaleOf(original);
        var credit = InvoiceAmounts.CreditOf(db, note);
        if (credit.Failed != null) App.Log.Warning($"[Finance] credit note {note.Number}: {credit.Failed} - its amount split by the lines' nets.");
        var day = Fin.RealOrNull(note.TaxPointDate) ?? note.IssueDate.Value.Date;
        var code = string.IsNullOrEmpty(credit.Currency) ? rates.BaseCode : credit.Currency;
        var paid = original.Status == OutgoingInvoiceStatus.PAID;
        var cash = paid ? day : Fin.RealOrNull(original.DueDate) ?? day;
        var (expected, late) = paid ? (cash, cash) : ExpectedOf(cash, sale?.Customer?.Company, delays);
        Row Make(string key, string name, decimal net, decimal vat, Service service) => new Row
        {
            Kind = FinanceEntryKind.REVENUE,
            Source = FinanceSource.CREDIT_NOTE,
            Key = key,
            Name = name,
            Month = day,
            CashDate = cash,
            Paid = paid,
            Amount = net,
            Currency = note.Currency ?? original.Currency ?? sale?.Currency,
            AmountBase = rates.ToBase(net, code, day),
            VatBase = rates.ToBase(vat, code, day),
            Company = sale?.Customer?.Company,
            Sale = sale,
            Service = service,
            Layer = FinanceLayer.ACTUAL,
            CashGroup = FinanceCashGroup.ISSUED_INVOICES,
            ExpectedDate = expected,
            LateDate = late,
            OutgoingInvoice = original,
        };
        foreach (var (item, net, vat) in credit.Lines)
            rows.Add(Make($"cn:{note.Id}:{item.Id}", $"{note.Number} {item.Name}".Trim(), net, vat, item.InvoiceItem?.Service));
        if (credit.Lines.Count == 0 && (credit.Gross != 0m || credit.Net != 0m))
            rows.Add(Make($"cn:{note.Id}:total", note.Number ?? "", credit.Net, credit.Gross - credit.Net, null));
        if (paid || rows.Count == 0)
            return rows;

        var share = CreditUnpaidShare(db, original);
        if (share >= 1m)
            return rows;
        var parts = new Parts { Rest = share, Settled = 1m - share };
        return rows.SelectMany(r => Split(r, parts)).ToList();
    }

    internal static decimal CreditUnpaidShare(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null || !InvoiceAmounts.IsOpen(invoice))
            return 1m;
        InvoiceAmounts.Amounts a;
        try { a = InvoiceAmounts.Of(db, invoice); }
        catch (Exception ex) { App.Log.Warning($"[Finance] invoice {invoice.Number}: {ex.Message} - its credit notes unpaid in full."); return 1m; }
        if (a.Credited >= 0m)
            return 1m;
        var rest = a.Gross <= 0m ? 0m : a.Gross - Math.Min(Math.Max(invoice.AmountPaid, 0m), a.Gross);
        var unpaid = Math.Min(0m, Math.Max(a.Credited, a.Remaining - rest));
        return unpaid / a.Credited;
    }

    public static List<Row> Rows(AppDatabase db, Tenant tenant, IncomingInvoice invoice, FinanceRates.Table rates, List<(DateTime Day, decimal Amount)> payments = null, Advances advances = null)
    {
        var rows = new List<Row>();
        if (advances != null && advances.Settled.ContainsKey(invoice.Id))
            return rows;
        var day = Fin.RealOrNull(invoice.TaxPointDate) ?? Fin.RealOrNull(invoice.IssueDate) ?? invoice.DateCreated.Date;
        var due = Fin.RealOrNull(invoice.DueDate) ?? day.AddDays(14);
        var code = invoice.Currency?.Code ?? rates.BaseCode;
        var company = PurchaseCases.SupplierOf(invoice);
        var amounts = InvoiceAmounts.Of(invoice);
        Row Make(string key, string name) => new Row
        {
            Kind = FinanceEntryKind.COST,
            Source = FinanceSource.IN_INVOICE,
            Key = key,
            Name = name,
            Month = day,
            CashDate = due,
            Currency = invoice.Currency,
            Company = company,
            Layer = FinanceLayer.ACTUAL,
            CashGroup = FinanceCashGroup.SUPPLIER_INVOICES,
            ExpectedDate = due,
            LateDate = due,
            IncomingInvoice = invoice,
        };
        var lines = invoice.Items.ToList();
        var nets = new List<decimal>();
        var vats = new List<decimal>();
        foreach (var line in lines)
        {
            var net = Fin.R2(PurchaseCases.Net(line));
            nets.Add(net);
            vats.Add(Fin.R2(net * (line.TaxType?.VATRate ?? 0m) / 100m));
            var r = Make($"in:{invoice.Id}:{line.Id}", $"{invoice.Number} {line.Name}".Trim());
            r.CostCategory = line.CostCategory;
            r.Sale = PurchaseCases.OwnCaseOf(db, invoice, line);
            r.Service = line.Service;
            r.Purpose = PurposeOf(db, tenant, line);
            rows.Add(r);
        }
        if (rows.Count > 0)
        {

            var vat = string.IsNullOrEmpty(invoice.FaktAppID) ? amounts.Gross - amounts.Net
                : invoice.TotalWithoutTax != 0m ? amounts.Gross - invoice.TotalWithoutTax : vats.Sum();
            nets[nets.Count - 1] += amounts.Gross - vat - nets.Sum();
            vats[vats.Count - 1] += vat - vats.Sum();
        }
        else if (invoice.TotalWithoutTax != 0m || amounts.Gross != 0m)
        {
            var r = Make($"in:{invoice.Id}", invoice.Number ?? "");
            r.CostCategory = CostClassifier.HeaderCategory(db, tenant, invoice);
            r.Sale = PurchaseCases.OwnCaseOf(db, invoice, null);
            rows.Add(r);
            nets.Add(amounts.Net);
            vats.Add(amounts.Gross - amounts.Net);
        }
        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Amount = nets[i];
            rows[i].AmountBase = Fin.R2(rates.ToBase(nets[i], code, day));
            rows[i].VatBase = Fin.R2(rates.ToBase(vats[i], code, day));
        }
        Parts parts;
        if (advances != null && advances.PaidBy.TryGetValue(invoice.Id, out var advance))

            parts = Parts.Of(amounts.Gross, 0m, true, null, Fin.RealOrNull(advance.PaidDate) ?? Fin.RealOrNull(advance.DueDate) ?? due);
        else
            parts = Parts.Of(amounts.Gross, invoice.AmountPaid, invoice.Status == IncomingInvoiceStatus.PAID, payments, Fin.RealOrNull(invoice.PaidDate) ?? due);

        var cased = new List<Row>();
        for (var i = 0; i < rows.Count; i++)
            cased.AddRange(i < lines.Count ? CaseRows(db, tenant, lines[i], rows[i]) : new List<Row> { rows[i] });
        return cased.SelectMany(r => Split(r, parts)).ToList();
    }

    private static List<Row> CaseRows(AppDatabase db, Tenant tenant, IncomingInvoiceItem line, Row row)
    {
        var cases = FinancePurposes.CasesOf(db, tenant, line);
        if (cases.Count == 0)
            return new List<Row> { row };
        var sum = cases.Sum(c => c.Part);

        var scale = sum > 1m ? 1m / sum : 1m;
        var whole = sum >= 1m;
        var result = new List<Row>();
        decimal amount = 0m, amountBase = 0m, vat = 0m;
        for (var i = 0; i < cases.Count; i++)
        {
            var r = row.Copy();
            r.Key = $"{row.Key}:case:{cases[i].Sale.Id}";
            r.Sale = cases[i].Sale;
            r.Purpose = null;
            if (whole && i == cases.Count - 1)
            {
                r.Amount = row.Amount - amount;
                r.AmountBase = row.AmountBase - amountBase;
                r.VatBase = row.VatBase - vat;
            }
            else
            {
                var part = cases[i].Part * scale;
                r.Amount = Fin.R2(row.Amount * part);
                r.AmountBase = Fin.R2(row.AmountBase * part);
                r.VatBase = Fin.R2(row.VatBase * part);
            }
            amount += r.Amount;
            amountBase += r.AmountBase;
            vat += r.VatBase;
            result.Add(r);
        }
        if (!whole)
        {
            var rest = row.Copy();
            rest.Amount = row.Amount - amount;
            rest.AmountBase = row.AmountBase - amountBase;
            rest.VatBase = row.VatBase - vat;
            result.Add(rest);
        }
        return result;
    }

    private static Purpose PurposeOf(AppDatabase db, Tenant tenant, IncomingInvoiceItem line)
    {
        var shares = FinancePurposes.Of(db, tenant, line);
        return shares.Count == 1 && shares[0].Part == 1m ? shares[0].Purpose : null;
    }

    public sealed class Advances
    {
        public readonly Dictionary<Guid, IncomingInvoice> Settled;
        public readonly Dictionary<Guid, IncomingInvoice> PaidBy = new Dictionary<Guid, IncomingInvoice>();

        public Advances(List<IncomingInvoice> invoices)
        {
            Settled = FinanceLedger.Settled(invoices);
            var byIds = invoices.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
            foreach (var kv in Settled)
                if (byIds.TryGetValue(kv.Key, out var a) && (a.Status == IncomingInvoiceStatus.PAID || Fin.Real(a.PaidDate))) PaidBy[kv.Value.Id] = a;
        }
    }

    private static readonly System.Text.RegularExpressions.Regex AdvanceNumber = new System.Text.RegularExpressions.Regex(@"^\s*ZF\d", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex NumberToken = new System.Text.RegularExpressions.Regex(@"[A-Za-z]*\d[A-Za-z0-9/-]*", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool PairsWithAdvance(IncomingInvoice invoice)
    {
        if (invoice == null) return false;
        if (IsAdvance(invoice.Number) || TaxDocument.IsMatch(invoice.Number ?? "")) return true;
        var text = (invoice.Note ?? "") + " " + string.Join(" ", (invoice.Items ?? Enumerable.Empty<IncomingInvoiceItem>()).Select(l => (l.Name ?? "") + " " + (l.Description ?? "")));
        return TaxDocument.IsMatch(text);
    }

    public static bool IsAdvance(string number) => AdvanceNumber.IsMatch(number ?? "");

    private static readonly System.Text.RegularExpressions.Regex TaxDocument = new System.Text.RegularExpressions.Regex(@"^\s*DD\d|přijat\w*\s+platb|prijat\w*\s+platb|daňov\w*\s+doklad|danov\w*\s+doklad", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static List<string> AdvanceRefs(string number, string text)
    {
        if (IsAdvance(number) || !(TaxDocument.IsMatch(number ?? "") || TaxDocument.IsMatch(text ?? ""))) return new List<string>();
        return NumberToken.Matches(text ?? "").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value.ToUpperInvariant()).Where(IsAdvance).Distinct().ToList();
    }

    private static string Ico(IncomingInvoice i) => new string((i.Supplier?.Company?.IdentificationNumber ?? "").Where(char.IsDigit).ToArray());

    public static Dictionary<Guid, IncomingInvoice> Settled(List<IncomingInvoice> invoices)
    {
        var result = new Dictionary<Guid, IncomingInvoice>();
        var advances = invoices.Where(i => IsAdvance(i.Number)).GroupBy(i => (i.Number ?? "").Trim().ToUpperInvariant()).ToDictionary(g => g.Key, g => g.ToList());
        if (advances.Count == 0) return result;
        foreach (var doc in invoices.Where(i => !IsAdvance(i.Number)))
        {
            var text = (doc.Note ?? "") + " " + string.Join(" ", doc.Items.Select(l => (l.Name ?? "") + " " + (l.Description ?? "")));
            foreach (var number in AdvanceRefs(doc.Number, text))
            {
                if (!advances.TryGetValue(number, out var list)) continue;
                var open = list.Where(a => !result.ContainsKey(a.Id)).ToList();
                var same = open.Where(a => (a.Supplier?.Company != null && a.Supplier.Company == doc.Supplier?.Company) || (Ico(a).Length >= 6 && Ico(a) == Ico(doc))).ToList();
                foreach (var a in same.Count > 0 ? same : list.Count == 1 && open.Count == 1 ? open : new List<IncomingInvoice>()) result[a.Id] = doc;
            }
        }

        var named = new HashSet<Guid>(result.Values.Select(d => d.Id));
        var open2 = advances.Values.SelectMany(l => l).Where(a => !result.ContainsKey(a.Id)).ToList();
        foreach (var doc in invoices.Where(i => !IsAdvance(i.Number) && !named.Contains(i.Id) && TaxDocument.IsMatch(i.Number ?? "") && i.TotalWithTax != 0m)
            .OrderBy(i => DayOf(i)))
        {
            var day = DayOf(doc);
            var a = open2.Where(x => !result.ContainsKey(x.Id) && Math.Abs(x.TotalWithTax - doc.TotalWithTax) < 0.5m && SameParty(x, doc)
                    && DayOf(x) <= day && DayOf(x) >= day.AddDays(-62))
                .OrderByDescending(DayOf).FirstOrDefault();
            if (a != null) result[a.Id] = doc;
        }
        return result;
    }

    private static DateTime DayOf(IncomingInvoice i) => Fin.RealOrNull(i.IssueDate) ?? Fin.RealOrNull(i.TaxPointDate) ?? i.DateCreated.Date;
    private static string Letters(string s) => new string((s ?? "").Where(char.IsLetter).ToArray()).ToLowerInvariant();
    private static bool SameParty(IncomingInvoice a, IncomingInvoice b) =>
        (a.Supplier?.Company != null && a.Supplier.Company == b.Supplier?.Company) || (Ico(a).Length >= 6 && Ico(a) == Ico(b))
        || (Letters(a.Supplier?.Company?.Name).Length >= 4 && Letters(a.Supplier?.Company?.Name) == Letters(b.Supplier?.Company?.Name));

    public static bool IsLabour(SalesOrderCost cost) =>
        cost != null && ((cost.CrmId ?? "").StartsWith(MakejLabour.KeyPrefix) || Fin.IsLabour(cost.CostCategory));

    public static List<Row> Rows(AppDatabase db, Tenant tenant, SalesOrderCost cost, FinanceRates.Table rates)
    {
        var rows = new List<Row>();
        if ((cost.CrmId ?? "").StartsWith("incoming:") || cost.IncomingInvoice != null)
            return rows;
        var sale = cost.Sale ?? cost.Order?.Sale;
        var day = Fin.RealOrNull(cost.Date) ?? cost.DateCreated.Date;
        var currency = cost.Order?.Currency ?? sale?.Currency;
        var code = currency?.Code ?? rates.BaseCode;
        var amount = Fin.R2(cost.Quantity * cost.UnitCost);
        var labour = IsLabour(cost);
        var makej = (cost.CrmId ?? "").StartsWith(MakejLabour.KeyPrefix);
        rows.Add(new Row
        {
            Kind = labour ? FinanceEntryKind.LABOUR : FinanceEntryKind.COST,
            Source = makej ? FinanceSource.MAKEJ : FinanceSource.ORDER_COST,
            Key = $"cost:{cost.Id}",
            Name = cost.Name ?? "",
            Month = day,
            CashDate = labour ? (DateTime?)null : day,
            Paid = !labour,
            Amount = amount,
            Currency = currency,
            AmountBase = rates.ToBase(amount, code, day),
            CostCategory = cost.CostCategory ?? (labour ? Fin.LabourCategory(db, tenant) : null),
            Company = sale?.Customer?.Company,
            Sale = sale,
            Layer = FinanceLayer.ACTUAL,
            CashGroup = FinanceCashGroup.OTHER,
            SalesOrder = cost.Order,
        });
        return rows;
    }

    public static bool EstimateOnly(FinanceItem item) =>
        item != null && item.EstimateOnly && item.Scenario == null && item.Method != FinanceMethod.HIRE
        && ((item.Kind ?? FinanceEntryKind.COST) == FinanceEntryKind.COST || item.Kind == FinanceEntryKind.REVENUE);

    public static IEnumerable<DateTime> Occurrences(FinanceItem item, DateTime from, DateTime to)
    {
        var start = Fin.MonthOf(Fin.RealOrNull(item.ValidFrom) ?? Clock.Today);
        var end = Fin.RealOrNull(item.ValidTo) is DateTime last ? Fin.MonthOf(last) : Fin.MonthOf(to);
        if (end > Fin.MonthOf(to)) end = Fin.MonthOf(to);
        if (item.Method == FinanceMethod.ONE_OFF)
        {
            if (start >= Fin.MonthOf(from) && start <= Fin.MonthOf(to)) yield return start;
            yield break;
        }
        var step = StepMonths(item.Frequency);
        for (var m = start; m <= end; m = m.AddMonths(step))
            if (m >= Fin.MonthOf(from))
                yield return m;
    }

    public static IEnumerable<(DateTime Month, bool Won, decimal Joining, decimal Customers)> NewCustomers(FinanceItem item, DateTime start, DateTime end)
    {
        var perMonth = item.CostPerLead > 0m ? item.Amount / item.CostPerLead * item.ConversionPercent / 100m : item.Amount;
        var lastWon = Fin.RealOrNull(item.ValidTo) is DateTime to && Fin.MonthOf(to) < end ? Fin.MonthOf(to) : end;
        var lag = (int)Math.Max(0, item.LagMonths);
        var customers = 0m;
        for (var m = start; m <= end; m = m.AddMonths(1))
        {
            var joining = m.AddMonths(-lag) >= start && m.AddMonths(-lag) <= lastWon ? perMonth : 0m;
            customers = customers * (1m - item.ChurnPercent / 100m) + joining;
            yield return (m, m <= lastWon, joining, customers);
        }
    }

    public static int StepMonths(BillingFrequency f) => f?.Code switch
    {
        nameof(BillingFrequency.QUARTERLY) => 3,
        nameof(BillingFrequency.SEMIYEARLY) => 6,
        nameof(BillingFrequency.YEARLY) => 12,
        _ => 1,
    };

    public static decimal PersonCost(FinanceItem item, Settings settings) =>
        item.NoContributions ? item.GrossSalary
        : item.GrossSalary * (1m + (item.ContributionPercent > 0m ? item.ContributionPercent : Fin.ContributionPercent(settings)) / 100m);

    public static DateTime CashDateOf(FinanceItem item, DateTime month, Settings settings)
    {
        if (item.Method == FinanceMethod.HIRE)
            return Fin.DayIn(month.AddMonths(1), item.PayDay > 0 ? (int)item.PayDay : Fin.SalaryPayDay(settings));
        return Fin.DayIn(month, item.PayDay > 0 ? (int)item.PayDay : 1).AddDays(item.PaymentLagDays);
    }

    public static List<Row> RecurringRows(AppDatabase db, FinanceItem item, Settings settings, FinanceRates.Table rates, DateTime from, DateTime to)
    {
        var rows = new List<Row>();
        var code = item.Currency?.Code ?? rates.BaseCode;
        var kind = item.Kind ?? FinanceEntryKind.COST;
        var first = Fin.MonthOf(Fin.RealOrNull(item.ValidFrom) ?? Clock.Today);
        foreach (var month in Occurrences(item, from, to))
        {
            var amount = item.Method == FinanceMethod.HIRE ? PersonCost(item, settings) : item.Amount;
            if (item.Method == FinanceMethod.HIRE && month == first) amount += item.OneOffCost;
            var cash = CashDateOf(item, month, settings);
            rows.Add(new Row
            {
                Kind = kind,
                Source = FinanceSource.RECURRING,
                Key = $"rec:{item.Id}:{month:yyyy-MM}",
                Name = item.Name ?? "",
                Month = month,
                CashDate = cash,
                Paid = false,
                Amount = amount,
                Currency = item.Currency,
                AmountBase = rates.ToBase(amount, code, month),
                VatBase = rates.ToBase(amount * item.VatPercent / 100m, code, month),
                CostCategory = item.CostCategory,
                Company = item.Company,
                Sale = item.Sale,
                PlanItem = item,
                Layer = FinanceLayer.ACTUAL,
                CashGroup = item.Method == FinanceMethod.HIRE ? FinanceCashGroup.SALARIES : FinanceCashGroup.RECURRING,
                ExpectedDate = cash,
                LateDate = cash,
            });
        }
        return rows;
    }
}
