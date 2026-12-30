namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

public static class PurchaseCases
{

    public static IncomingInvoice Create(AppDatabase db, Supplier supplier, Sale sale, string supplierNumber, DateTime? issueDate, DateTime? dueDate, Currency currency, string note)
    {
        if (supplier == null)
            throw new BusinessException("A supplier invoice needs its supplier.");
        var issued = (issueDate ?? DateTime.Today).Date;
        var invoice = db.IncomingInvoiceSet.Add(new IncomingInvoice
        {
            Supplier = supplier,
            Sale = sale,
            Tenant = sale?.Tenant ?? supplier.Company?.Tenant,
            SupplierNumber = (supplierNumber ?? "").Trim(),
            IssueDate = issued,
            TaxPointDate = issued,
            DueDate = (dueDate ?? issued.AddDays(supplier.StandardDueDays > 0 ? supplier.StandardDueDays : 14)).Date,
            Currency = currency ?? supplier.Currency ?? sale?.Currency,
            Note = note ?? "",
            Status = IncomingInvoiceStatus.NEW,
            FaktAppID = "",
        });
        App.Log.Info($"[Purchase] supplier invoice {invoice.SupplierNumber} of {supplier.Company?.Name} recorded{(sale != null ? " on case " + sale.RunningNumber : "")}.");
        return invoice;
    }

    public static IncomingInvoiceItem AddLine(AppDatabase db, IncomingInvoice invoice, Service service, Item item, string name, decimal quantity, decimal unitPrice, TaxType taxType = null, UnitOfMeasure unit = null)
    {
        if (invoice == null)
            throw new BusinessException("No supplier invoice.");
        if (invoice.Status != IncomingInvoiceStatus.NEW)
            throw new BusinessException("Lines are changed only on a NEW supplier invoice.");
        if (service == null && item == null && string.IsNullOrWhiteSpace(name))
            throw new BusinessException("A line needs a service, an item or a name.");
        if (quantity <= 0m)
            throw new BusinessException("The quantity must be more than 0.");

        var lineUnit = unit ?? item?.UnitOfMeasure ?? service?.UnitOfMeasure ?? CaseLines.DefaultUnit(db)
            ?? throw new BusinessException("Choose the unit of the line: no unit is set as the default one.");
        var line = db.IncomingInvoiceItemSet.Add(new IncomingInvoiceItem
        {
            Invoice = invoice,
            Service = service,
            Item = item,
            Name = !string.IsNullOrWhiteSpace(name) ? name.Trim() : item?.Name ?? service.Name,
            Description = "",
            Quantity = quantity,
            UnitPrice = unitPrice,
            TaxType = taxType ?? service?.TaxType ?? item?.TaxType ?? VatRules.DomesticStandard(db, invoice),
            UnitOfMeasure = lineUnit,
            ReviewStatus = ReviewStatus.IS_KNOWN,
            FaktAppID = "",
        });
        invoice.Items.Add(line);
        SyncTotals(invoice);
        return line;
    }

    public static void SyncTotals(IncomingInvoice invoice)
    {
        if (invoice == null || !string.IsNullOrEmpty(invoice.FaktAppID))
            return;
        var lines = invoice.Items.ToList();
        invoice.TotalWithoutTax = Rounding.R2(lines.Sum(Net));
        invoice.TotalWithTax = WithTax(lines);
    }

    private static decimal WithTax(List<IncomingInvoiceItem> lines) => InvoiceAmounts.GrossOf(lines);

    public static IncomingInvoice InvoiceFromOrder(AppDatabase db, PurchaseOrder order)
    {
        var purchase = order.Purchase;
        var supplier = purchase?.Supplier ?? throw new BusinessException("The purchase has no supplier.");

        var company = purchase.Tenant;
        var sale = purchase.Sale != null && Scope.MayReference(db, purchase.Sale, company) ? purchase.Sale : null;
        var invoice = Create(db, supplier, sale, "", DateTime.Today, null, order.Currency ?? purchase.Currency, "");
        invoice.Tenant = company ?? invoice.Tenant;

        invoice.TenantCode = invoice.Tenant?.Code ?? "";
        invoice.Purchase = purchase;
        invoice.Order = order;
        Scope.SetByProcess(invoice, "Purchase");
        Scope.SetByProcess(invoice, "Order");
        foreach (var item in order.Items)
        {
            var line = AddLine(db, invoice, item.Service, item.Item, item.Name, item.Quantity <= 0m ? 1m : item.Quantity, item.UnitPrice, null, item.UnitOfMeasure);
            line.OrderItem = item;
            Scope.SetByProcess(line, "OrderItem");
            line.DiscountPercent = item.DiscountPercent;
        }
        SyncTotals(invoice);
        return invoice;
    }

    public static decimal Net(IncomingInvoiceItem line) => InvoiceAmounts.LineNet(line.Quantity, line.UnitPrice, line.DiscountPercent);

    public static decimal Total(IncomingInvoice invoice) => invoice == null ? 0m : invoice.Items.Sum(Net);

    public static string TotalText(IncomingInvoice invoice) =>
        invoice == null ? "" : Currencies.Format(Total(invoice), invoice.Currency?.Code);

    public static string DetailTitle(IncomingInvoice invoice)
    {
        if (invoice == null)
            return App.Translations.PurchaseIncomingInvoiceTitle;
        var num = !string.IsNullOrWhiteSpace(invoice.SupplierNumber) ? invoice.SupplierNumber : invoice.Number;
        var supplier = SupplierOf(invoice)?.Name;
        if (string.IsNullOrWhiteSpace(num) && string.IsNullOrWhiteSpace(supplier))
            return App.Translations.PurchaseIncomingInvoiceTitle;
        return string.Join(" · ", new[] { num, supplier }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    public static string CostNote(AppDatabase db, IncomingInvoice invoice)
    {
        if (invoice == null)
            return "";
        var t = App.Translations;

        var lines = invoice.Items.ToList();
        var cases = lines.Select(l => OwnCaseOf(db, invoice, l)).Where(x => x != null).GroupBy(x => x.Id).Select(g => g.First().RunningNumber).ToList();

        var whole = lines.Count == 0 ? OwnCaseOf(db, invoice, null) : null;
        if (whole != null)
            cases.Add(whole.RunningNumber);
        var without = lines.Count(l => OwnCaseOf(db, invoice, l) == null);
        var booked = invoice.Status != null && (invoice.Status.Code == IncomingInvoiceStatus.APPROVED.Code || invoice.Status.Code == IncomingInvoiceStatus.PAID.Code);
        if (cases.Count == 0)
        {
            var purposes = new List<Purpose>();
            foreach (var l in lines)
            {
                if (l.PurposeShares != null && l.PurposeShares.Any())
                    purposes.AddRange(l.PurposeShares.Where(s => s.Purpose != null).Select(s => s.Purpose));
                else if (l.Purpose != null)
                    purposes.Add(l.Purpose);
                else if (l.CostCategory?.DefaultPurpose != null)
                    purposes.Add(l.CostCategory.DefaultPurpose);
            }
            var distinct = purposes.GroupBy(p => p.Id).Select(g => g.First()).ToList();
            if (distinct.Count > 0)
            {
                if (distinct.All(p => p.Kind?.Code == PurposeKind.OVERHEAD.Code))
                    return t.MsgPurchaseCostNoteOverhead;
                var names = string.Join(", ", distinct.Select(p => p.Name).Where(n => !string.IsNullOrWhiteSpace(n)));
                if (names.Length > 0)
                    return string.Format(t.MsgPurchaseCostNotePurpose, names);
            }
            return t.MsgPurchaseCostNoteNoCase;
        }
        var when = booked ? ""
            : " " + (lines.Count > 0 ? t.MsgPurchaseCostNoteOnceApproved
                : FaktAppCallback.InFaktApp(invoice.FaktAppID) ? t.MsgPurchaseCostNoteOnceFaktAppApproves : t.MsgPurchaseCostNoteOnceLinesApproved);
        return string.Format(cases.Count == 1 ? t.MsgPurchaseCostNoteOne : t.MsgPurchaseCostNoteMany, string.Join(", ", cases)) + when
            + (without > 0 ? "; " + string.Format(t.MsgPurchaseCostNoteLinesWithoutCase, without) : "") + ".";
    }

    public static string SetStatus(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoice invoice, IncomingInvoiceStatus status) =>
        SetStatus(db, ctx, invoice, status, null);

    public static string SetStatus(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoice invoice, IncomingInvoiceStatus status, CostPlan plans)
    {
        if (invoice == null || status == null)
            throw new BusinessException("No supplier invoice or state.");
        var from = invoice.Status?.Code ?? IncomingInvoiceStatus.NEW.Code;
        var to = status.Code;
        if (from == to)
            return string.Format(App.Translations.MsgPurchaseStatusAlready, OurNumber(invoice), status.Name);
        var refused = WhyNotTo(invoice, status);
        if (refused != null)
            throw new BusinessException(refused);
        if (to == "PAID")
        {
            var why = WhyNotPaid(db, ctx, invoice);
            if (why != null)
            {
                App.Log.Warning($"[Purchase] supplier invoice {Label(invoice)} not marked paid: {why}");
                throw new BusinessException(why);
            }
        }
        if (to == "CANCELLED")
        {
            var why = WhyNotCancelAwaited(db, ctx, invoice);
            if (why != null)
            {
                App.Log.Warning($"[Purchase] supplier invoice {Label(invoice)} not cancelled: {why}");
                throw new BusinessException(why);
            }
        }
        var number = OurNumber(invoice);

        var plan = plans ?? PlanCostFor(db, invoice, status);
        if (to == "PAID")
        {
            SyncTotals(invoice);
            RecordPaidInFull(db, invoice);
        }
        var note = ApplyStatus(db, invoice, status, plan);

        return string.Format(App.Translations.MsgPurchaseStatusSet, number, status.Name, note);
    }

    private static string OurNumber(IncomingInvoice invoice) =>
        !string.IsNullOrWhiteSpace(invoice.Number) ? invoice.Number : Label(invoice);

    public static string WhyNotCancelAwaited(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoice invoice)
    {
        var purchase = invoice?.Purchase;
        var code = invoice?.Status?.Code ?? IncomingInvoiceStatus.NEW.Code;
        if (TenantContext.UserOf(ctx) == null)
        {
            var executing = TenantContext.ExecutingContext(db);
            var person = TenantContext.UserOf(executing);
            if (person != null && !TenantContext.IsTechnical(person))
                ctx = executing;
        }
        var user = TenantContext.UserOf(ctx);
        if (purchase == null || (code != IncomingInvoiceStatus.NEW.Code && code != IncomingInvoiceStatus.APPROVED.Code))
            return null;
        var step = EngineQueue.OpenPaySteps(db, purchase).FirstOrDefault();
        if (step == null)
            return null;
        if (user == null || TenantContext.IsTechnical(user))
            return string.Format(App.Translations.MsgPurchaseCancelAwaitedNoPerson, Label(invoice), step.Name);

        var why = WhyNotPaid(db, ctx, invoice);
        return why == null ? null : string.Format(App.Translations.MsgPurchaseCancelAwaitedByPayStep, Label(invoice), step.Name, why);
    }

    private static string WhyNotTo(IncomingInvoice invoice, IncomingInvoiceStatus status)
    {
        var from = invoice.Status?.Code ?? IncomingInvoiceStatus.NEW.Code;
        var to = status.Code;
        if (from == to)
            return null;
        var allowed = (from, to) switch
        {
            ("NEW", "APPROVED") => true,
            ("NEW", "PAID") => true,
            ("APPROVED", "PAID") => true,
            ("NEW", "CANCELLED") => true,
            ("APPROVED", "CANCELLED") => true,
            ("CANCELLED", "NEW") => true,
            ("APPROVED", "NEW") => true,
            _ => false,
        };
        if (!allowed)
            return $"A supplier invoice does not go from {invoice.Status?.Name} to {status.Name}.";
        if ((to == "APPROVED" || to == "PAID") && !invoice.Items.Any())
            return "The supplier invoice has no lines.";
        return null;
    }

    public static string WhyNotMarkPaid(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoice invoice) =>
        invoice == null ? App.Translations.MsgPurchaseNoInvoice : WhyNotTo(invoice, IncomingInvoiceStatus.PAID) ?? WhyNotPaid(db, ctx, invoice);

    public const string WaitsForPerson = "waits for a person who may pay supplier invoices: the engine never pays a supplier invoice without a person";

    public static string WhyNotPaid(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoice invoice)
    {
        if (invoice == null)
            return App.Translations.MsgPurchaseNoInvoice;
        if (FaktAppCallback.InFaktApp(invoice.FaktAppID))
            return string.Format(App.Translations.MsgPurchaseInvoiceInFaktApp, Label(invoice));
        var user = TenantContext.UserOf(ctx);
        if (user == null || TenantContext.IsTechnical(user))
            return string.Format(App.Translations.MsgPurchaseInvoiceWaitsForPerson, Label(invoice));

        if (!Scope.Belongs(db, invoice, TenantContext.Current(db, ctx)))
            return string.Format(App.Translations.MsgPurchaseInvoiceOtherTenant, Label(invoice));
        return Access.Why(ctx, db, Permission.InvoiceIssue);
    }

    public static bool KeepsStateAndPayment(AppDatabase db, IncomingInvoice invoice)
    {
        if (invoice == null)
            return true;
        var id = invoice.Id;
        var stored = id == Guid.Empty ? null : db.IncomingInvoiceSet.Where(i => i.Id == id)
            .Select(i => new { i.FaktAppID, i.PaidDate, i.AmountPaid }).Take(1).ToList().FirstOrDefault();
        var status = invoice.Status ?? IncomingInvoiceStatus.NEW;
        if (stored == null)
            return status == IncomingInvoiceStatus.NEW && string.IsNullOrEmpty(invoice.FaktAppID) && invoice.PaidDate == null && invoice.AmountPaid == 0m;
        return (stored.FaktAppID ?? "") == (invoice.FaktAppID ?? "")
            && stored.PaidDate?.Date == invoice.PaidDate?.Date && stored.AmountPaid == invoice.AmountPaid
            && db.IncomingInvoiceSet.Any(i => i.Id == id && i.Status == status);
    }

    private static void RecordPaidInFull(AppDatabase db, IncomingInvoice invoice)
    {
        var total = TotalToPay(invoice);
        var paid = invoice.AmountPaid;
        var day = (paid != 0m && total > paid) || !Fin.Real(invoice.PaidDate) ? Clock.Today : invoice.PaidDate;
        FinanceLedger.RecordPayment(db, invoice, day, paid == 0m ? total : Math.Max(total, paid), InvoicePaymentSource.MANUAL);
    }

    public static decimal AmountToPay(IncomingInvoice invoice)
    {
        var total = TotalToPay(invoice);
        return invoice.AmountPaid == 0m ? total : Math.Max(0m, total - invoice.AmountPaid);
    }

    private static decimal TotalToPay(IncomingInvoice invoice) => InvoiceAmounts.Of(invoice).Gross;

    public static string ApplyStatus(AppDatabase db, IncomingInvoice invoice, IncomingInvoiceStatus status, CostPlan plan = null)
    {
        var to = status.Code;
        plan ??= PlanCostFor(db, invoice, status);
        var dropping = to == IncomingInvoiceStatus.CANCELLED.Code || to == IncomingInvoiceStatus.NEW.Code ? CostsOf(db, invoice) : null;
        invoice.Status = status;
        invoice.DateModified = DateTime.Now;
        SyncTotals(invoice);
        var note = "";
        if (plan != null)
            note = BookCost(db, invoice, plan);
        else if (dropping != null)
            note = DropCost(db, dropping);
        if (invoice.Purchase != null)
        {
            FollowPurchase(invoice.Purchase);

            EngineQueue.SyncPaySteps(db, invoice.Purchase);
        }
        return note;
    }

    public static Sale CaseOf(IncomingInvoice invoice, IncomingInvoiceItem line) => line?.Sale ?? invoice.Sale ?? invoice.Purchase?.Sale;

    public static IQueryable<IncomingInvoice> OfCase(IQueryable<IncomingInvoice> set, Sale sale) =>
        set.Where(i => i.Items.Any(l => l.Sale == sale || (l.Sale == null && (i.Sale == sale || (i.Sale == null && i.Purchase.Sale == sale))))
            || (!i.Items.Any() && (i.Sale == sale || (i.Sale == null && i.Purchase.Sale == sale))));

    public static decimal NetOfCase(IncomingInvoice invoice, Sale sale) =>
        invoice == null || sale == null || invoice.Status?.Code == IncomingInvoiceStatus.CANCELLED.Code ? 0m
            : !invoice.Items.Any() ? (CaseOf(invoice, null)?.Id == sale.Id ? invoice.TotalWithoutTax : 0m)
            : invoice.Items.Where(l => CaseOf(invoice, l)?.Id == sale.Id).Sum(Net);

    public static Sale OwnCaseOf(AppDatabase db, IncomingInvoice invoice, IncomingInvoiceItem line)
    {
        var sale = CaseOf(invoice, line);
        return sale != null && Scope.MayReference(db, sale, invoice.Tenant) ? sale : null;
    }

    public static bool IsOwnCase(AppDatabase db, IncomingInvoice invoice, Sale sale) =>
        sale != null && invoice != null && Scope.MayReference(db, sale, invoice.Tenant);

    public static Company SupplierOf(IncomingInvoice invoice) => invoice?.Supplier?.Company ?? invoice?.Purchase?.Supplier?.Company;

    public static string CostKey(IncomingInvoice invoice, IncomingInvoiceItem line) => $"incoming:{invoice.Id}:{line.Id}";

    public sealed class CostPlan
    {
        public sealed class Entry
        {
            public Sale Sale;
            public SalesOrder Order;
            public string Key, Name;
            public decimal Quantity, UnitCost;
        }

        public readonly List<Entry> Entries = new List<Entry>();
        public readonly List<string> Skipped = new List<string>();
    }

    public static CostPlan PlanCostFor(AppDatabase db, IncomingInvoice invoice, IncomingInvoiceStatus status, ISet<Guid> removed = null) =>
        status != null && (status.Code == IncomingInvoiceStatus.APPROVED.Code || status.Code == IncomingInvoiceStatus.PAID.Code) ? PlanCost(db, invoice, null, removed) : null;

    public static CostPlan PlanCost(AppDatabase db, IncomingInvoice invoice, ISet<string> replaced = null, ISet<Guid> removed = null)
    {
        var plan = new CostPlan();
        var supplier = SupplierOf(invoice)?.Name;
        var rates = new Dictionary<string, FinanceRates.Table>(StringComparer.OrdinalIgnoreCase);
        var lines = Live(invoice, removed);
        if (lines.Count == 0)
        {
            PlanWhole(db, invoice, plan, supplier, replaced, rates);
            return plan;
        }
        foreach (var line in lines)
        {
            var sale = OwnCaseOf(db, invoice, line);
            if (sale == null)
            {
                var named = CaseOf(invoice, line);
                if (named != null)
                    App.Log.Warning($"[Purchase] supplier invoice {Label(invoice)} of {invoice.Tenant?.Code}: line {line.Id} names the case {named.RunningNumber} of another company, no cost booked.");
                continue;
            }
            var key = CostKey(invoice, line);
            if ((replaced == null || !replaced.Contains(key)) && CostRows(db, invoice).Any(c => c.CrmId == key))
                continue;

            var rawUnitCost = UnitCostOf(line);

            if (line.Quantity < 0m || line.UnitPrice < 0m || rawUnitCost < 0m)
            {
                plan.Skipped.Add(string.IsNullOrWhiteSpace(line.Name) ? "(a line)" : line.Name);
                continue;
            }
            var unitCost = ConvertToCaseCurrency(db, invoice, sale, rawUnitCost, rates);
            plan.Entries.Add(new CostPlan.Entry { Sale = sale, Order = CaseLines.ExistingCostOrder(db, sale), Key = key, Name = LineCostName(invoice, line, supplier), Quantity = line.Quantity, UnitCost = unitCost });
        }
        return plan;
    }

    private static decimal ConvertToCaseCurrency(AppDatabase db, IncomingInvoice invoice, Sale sale, decimal amount, Dictionary<string, FinanceRates.Table> cache)
    {
        if (amount == 0m || invoice == null || sale == null)
            return amount;
        var fromCode = (invoice.Currency?.Code ?? "").Trim().ToUpperInvariant();
        var toCode = (sale.Currency?.Code ?? "").Trim().ToUpperInvariant();
        if (fromCode.Length == 0 || toCode.Length == 0 || fromCode == toCode)
            return amount;
        var day = Fin.RealOrNull(invoice.TaxPointDate) ?? Fin.RealOrNull(invoice.IssueDate) ?? Clock.Today;
        if (!cache.TryGetValue(toCode, out var table))
            cache[toCode] = table = new FinanceRates.Table(db, toCode);
        var fromRate = table.Czk(fromCode, day);
        var toRate = table.Czk(toCode, day);
        if (fromRate == null || toRate == null || toRate.Value == 0m)
        {
            App.Log.Warning($"[Purchase] supplier invoice {Label(invoice)} ({fromCode}) -> case {sale.RunningNumber} ({toCode}): missing exchange rate for {day:yyyy-MM-dd}, keeping unconverted {amount}.");
            return amount;
        }
        return Math.Round(amount * fromRate.Value / toRate.Value, 4);
    }

    private static string LineCostName(IncomingInvoice invoice, IncomingInvoiceItem line, string supplier)
    {
        var name = string.IsNullOrWhiteSpace(line.Name) ? $"Supplier invoice {Label(invoice)}" : $"{line.Name.Trim()} (supplier invoice {Label(invoice)})";

        return (supplier != null ? $"{name}, {supplier}" : name).Trim();
    }

    private static string WholeCostName(IncomingInvoice invoice, string supplier)
    {
        var name = $"Supplier invoice {Label(invoice)}";
        return (supplier != null ? $"{name}, {supplier}" : name).Trim();
    }

    private static decimal UnitCostOf(IncomingInvoiceItem line) => Math.Round(line.UnitPrice * (100m - line.DiscountPercent) / 100m, 4);

    public static string WholeKey(IncomingInvoice invoice) => "incoming:" + invoice.Id;

    private static void PlanWhole(AppDatabase db, IncomingInvoice invoice, CostPlan plan, string supplier, ISet<string> replaced, Dictionary<string, FinanceRates.Table> rates)
    {
        var sale = OwnCaseOf(db, invoice, null);
        if (sale == null)
        {
            var named = CaseOf(invoice, null);
            if (named != null)
                App.Log.Warning($"[Purchase] supplier invoice {Label(invoice)} of {invoice.Tenant?.Code} names the case {named.RunningNumber} of another company, no cost booked.");
            return;
        }
        var key = WholeKey(invoice);
        if ((replaced == null || !replaced.Contains(key)) && CostRows(db, invoice).Any(c => c.CrmId == key))
            return;
        var name = $"Supplier invoice {Label(invoice)}";
        var rawNet = Math.Round(invoice.TotalWithoutTax, 4);
        if (rawNet == 0m)
            return;
        if (rawNet < 0m)
        {
            plan.Skipped.Add(name);
            return;
        }
        var net = ConvertToCaseCurrency(db, invoice, sale, rawNet, rates);
        plan.Entries.Add(new CostPlan.Entry { Sale = sale, Order = CaseLines.ExistingCostOrder(db, sale), Key = key, Name = WholeCostName(invoice, supplier), Quantity = 1m, UnitCost = net });
    }

    private static string BookCost(AppDatabase db, IncomingInvoice invoice, CostPlan plan)
    {
        var booked = new List<string>();
        foreach (var e in plan.Entries)
        {
            OrderMargin.AddCost(db, e.Order ?? CaseLines.CostOrder(db, e.Sale), e.Name, e.Quantity, e.UnitCost, invoice.IssueDate, invoice.Note, e.Key, invoice);
            if (!booked.Contains(e.Sale.RunningNumber))
                booked.Add(e.Sale.RunningNumber);
        }
        return (booked.Count > 0 ? " " + string.Format(App.Translations.MsgPurchaseCostBooked, string.Join(", ", booked)) : "")
            + (plan.Skipped.Count > 0 ? " " + string.Format(App.Translations.MsgPurchaseCostNotBooked, string.Join(", ", plan.Skipped)) : "");
    }

    private static List<IncomingInvoiceItem> Live(IncomingInvoice invoice, ISet<Guid> removed) =>
        invoice.Items.Where(l => removed == null || !removed.Contains(l.Id)).ToList();

    private static List<SalesOrderCost> CostsOf(AppDatabase db, IncomingInvoice invoice)
    {
        var whole = WholeKey(invoice);
        var prefix = whole + ":";
        return CostRows(db, invoice).Where(c => c.CrmId == whole || c.CrmId.StartsWith(prefix)).ToList();
    }

    private static IQueryable<SalesOrderCost> CostRows(AppDatabase db, IncomingInvoice invoice) =>
        Scope.Stamped(invoice.Tenant, db.SalesOrderCostSet);

    private static string DropCost(AppDatabase db, List<SalesOrderCost> costs)
    {
        foreach (var c in costs)
            db.SalesOrderCostSet.Delete(c);
        return costs.Count > 0 ? " " + App.Translations.MsgPurchaseCostTakenOff : "";
    }

    public static string Rebook(AppDatabase db, IncomingInvoice invoice, ISet<Guid> removed = null)
    {
        if (invoice == null || invoice.Status == null)
            return "";
        var code = invoice.Status.Code;
        if (code != IncomingInvoiceStatus.APPROVED.Code && code != IncomingInvoiceStatus.PAID.Code)
            return "";
        var lines = Live(invoice, removed);
        var supplier = SupplierOf(invoice)?.Name;
        var rates = new Dictionary<string, FinanceRates.Table>(StringComparer.OrdinalIgnoreCase);
        var gone = new List<SalesOrderCost>();
        var refresh = new List<(SalesOrderCost Cost, string Name, decimal Quantity, decimal UnitCost)>();
        foreach (var cost in CostsOf(db, invoice))
        {
            var line = lines.FirstOrDefault(l => CostKey(invoice, l) == cost.CrmId);

            var sale = line == null ? null : OwnCaseOf(db, invoice, line);
            var rawLineCost = line == null ? 0m : UnitCostOf(line);
            if (line != null && sale != null && cost.Order?.Sale != null && cost.Order.Sale.Id == sale.Id
                && line.Quantity >= 0m && line.UnitPrice >= 0m && rawLineCost >= 0m)
            {
                refresh.Add((cost, LineCostName(invoice, line, supplier), line.Quantity, ConvertToCaseCurrency(db, invoice, sale, rawLineCost, rates)));
                continue;
            }

            if (line == null && lines.Count == 0 && cost.CrmId == WholeKey(invoice))
            {
                var whole = OwnCaseOf(db, invoice, null);
                var rawNet = Math.Round(invoice.TotalWithoutTax, 4);
                if (whole != null && cost.Order?.Sale != null && cost.Order.Sale.Id == whole.Id && rawNet > 0m)
                {
                    refresh.Add((cost, WholeCostName(invoice, supplier), 1m, ConvertToCaseCurrency(db, invoice, whole, rawNet, rates)));
                    continue;
                }
            }
            gone.Add(cost);
        }
        var plan = PlanCost(db, invoice, new HashSet<string>(gone.Select(c => c.CrmId ?? ""), StringComparer.Ordinal), removed);
        foreach (var cost in gone)
            db.SalesOrderCostSet.Delete(cost);

        var date = invoice.IssueDate?.Date;
        var note = invoice.Note ?? "";
        var changed = 0;
        foreach (var (cost, name, quantity, unitCost) in refresh)
        {
            var day = date ?? cost.Date;
            if (cost.Quantity == quantity && cost.UnitCost == unitCost && cost.Name == name && cost.Date == day && (cost.Note ?? "") == note)
                continue;
            cost.Name = name;
            cost.Quantity = quantity;
            cost.UnitCost = unitCost;
            cost.Date = day;
            cost.Note = note;
            changed++;
        }
        var booked = BookCost(db, invoice, plan);
        return (gone.Count > 0 ? " " + string.Format(App.Translations.MsgPurchaseCostsTakenOff, gone.Count) : "")
            + (changed > 0 ? " " + string.Format(App.Translations.MsgPurchaseCostsUpdated, changed) : "") + booked;
    }

    public static void FollowPurchase(Purchase purchase)
    {
        var invoices = purchase.Invoices.Where(i => i.Status == null || i.Status.Code != IncomingInvoiceStatus.CANCELLED.Code).ToList();
        if (invoices.Count == 0)
            return;
        if (invoices.All(i => i.Status != null && i.Status.Code == IncomingInvoiceStatus.PAID.Code))
            ProcessActions.MovePurchase(purchase, SaleStatus.PAID);
        else
            ProcessActions.MovePurchase(purchase, SaleStatus.INVOICED);
    }

    public static string Label(IncomingInvoice invoice) =>
        !string.IsNullOrWhiteSpace(invoice.SupplierNumber) ? invoice.SupplierNumber : !string.IsNullOrWhiteSpace(invoice.Number) ? invoice.Number : "(no number)";

    public static IQueryable<IncomingInvoice> List(IQueryable<IncomingInvoice> set, AppDatabase db, IBusinessContext<UserProfile> ctx) => Scope.Of(db, ctx, set);

    public static bool CanEditIncomingLine(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoiceItem line) =>
        line?.Invoice != null && line.Invoice.Status == IncomingInvoiceStatus.NEW && string.IsNullOrEmpty(line.Invoice.FaktAppID)
        && Scope.CanChangeLine(db, ctx, line.Invoice);

    public static bool CanClassifyIncomingLine(AppDatabase db, IBusinessContext<UserProfile> ctx, IncomingInvoiceItem line) =>
        line?.Invoice != null && Access.Can(ctx, db, Permission.CostsView) && CostsUi.CanClassify(line.Invoice)
        && Scope.CanChangeLine(db, ctx, line.Invoice);

    public static bool CanEditPurchaseOrderLines(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid orderId)
    {
        var order = db.PurchaseOrderSet.FirstOrDefault(o => o.Id == orderId);
        return order != null && order.Status == PurchaseOrderStatus.NEW && Scope.CanChangeLine(db, ctx, order);
    }

    public static bool CanEditPurchaseOfferLines(AppDatabase db, IBusinessContext<UserProfile> ctx, Guid offerId)
    {
        var offer = db.PurchaseOfferSet.FirstOrDefault(o => o.Id == offerId);
        return offer != null && Scope.CanChangeLine(db, ctx, offer);
    }

    public const string TabAll = "all";
    public const string TabToClassify = "toclassify";
    public const string TabUnpaid = "unpaid";
    public const string TabOverdue = "overdue";

    private sealed class ListCounts { public int All, ToClassify, Unpaid, Overdue; }

    private static readonly ConditionalWeakTable<AppDatabase, ListCounts> IncomingCounts = new ConditionalWeakTable<AppDatabase, ListCounts>();

    private static IQueryable<IncomingInvoice> ToClassifyQuery(IQueryable<IncomingInvoice> scoped) =>
        scoped.Where(i => i.Status != IncomingInvoiceStatus.CANCELLED
            && i.Items.Any(l => l.CostCategory == null || l.Classification == null || l.Classification == CostClassification.NONE || l.Classification == CostClassification.AI));

    private static IQueryable<IncomingInvoice> UnpaidQuery(IQueryable<IncomingInvoice> scoped) =>
        scoped.Where(i => i.Status != IncomingInvoiceStatus.PAID && i.Status != IncomingInvoiceStatus.CANCELLED);

    private static IQueryable<IncomingInvoice> OverdueQuery(IQueryable<IncomingInvoice> scoped)
    {
        var today = Clock.Today;
        return scoped.Where(i => i.Status != IncomingInvoiceStatus.PAID && i.Status != IncomingInvoiceStatus.CANCELLED && i.DueDate < today);
    }

    private static ListCounts CountsOf(AppDatabase db, IBusinessContext<UserProfile> ctx) => IncomingCounts.GetValue(db, _ =>
    {
        var all = List(db.IncomingInvoiceSet, db, ctx);
        var canCosts = Access.Can(ctx, db, Permission.CostsView);
        return new ListCounts
        {
            All = all.Count(),
            ToClassify = canCosts ? ToClassifyQuery(all).Count() : 0,
            Unpaid = UnpaidQuery(all).Count(),
            Overdue = OverdueQuery(all).Count(),
        };
    });

    public static string ListTab(AppDatabase db, IBusinessContext<UserProfile> ctx, string tab)
    {
        if (tab == TabToClassify && Access.Can(ctx, db, Permission.CostsView)) return TabToClassify;
        if (tab == TabUnpaid || tab == TabOverdue || tab == TabAll) return tab;
        return TabAll;
    }

    public static bool IsTab(AppDatabase db, IBusinessContext<UserProfile> ctx, string tab, string which) => ListTab(db, ctx, tab) == which;

    public static IQueryable<IncomingInvoice> ByTab(IQueryable<IncomingInvoice> set, AppDatabase db, IBusinessContext<UserProfile> ctx, string tab)
    {
        var scoped = List(set, db, ctx);
        var active = ListTab(db, ctx, tab);
        if (active == TabToClassify)
            return Access.Can(ctx, db, Permission.CostsView) ? ToClassifyQuery(scoped).OrderByDescending(i => i.DateCreated) : set.Where(i => false);
        if (active == TabUnpaid)
            return UnpaidQuery(scoped).OrderBy(i => i.DueDate);
        if (active == TabOverdue)
            return OverdueQuery(scoped).OrderBy(i => i.DueDate);
        return scoped.OrderByDescending(i => i.DateCreated);
    }

    public static int TabCount(AppDatabase db, IBusinessContext<UserProfile> ctx, string which)
    {
        var n = CountsOf(db, ctx);
        return which == TabToClassify ? n.ToClassify : which == TabUnpaid ? n.Unpaid : which == TabOverdue ? n.Overdue : n.All;
    }

    public static string TabLabel(AppDatabase db, IBusinessContext<UserProfile> ctx, string which)
    {
        var n = CountsOf(db, ctx);
        return which == TabToClassify ? string.Format(App.Translations.PurchaseTabToClassify, n.ToClassify)
            : which == TabUnpaid ? string.Format(App.Translations.PurchaseTabUnpaid, n.Unpaid)
            : which == TabOverdue ? string.Format(App.Translations.PurchaseTabOverdue, n.Overdue)
            : string.Format(App.Translations.PurchaseTabAll, n.All);
    }

    public static string ListTitle(AppDatabase db, IBusinessContext<UserProfile> ctx, string tab) =>
        string.Format(App.Translations.PurchaseListTitle, TabCount(db, ctx, ListTab(db, ctx, tab)));

    public static string EmptyText(AppDatabase db, IBusinessContext<UserProfile> ctx, string tab)
    {
        var active = ListTab(db, ctx, tab);
        return active == TabToClassify ? App.Translations.PurchaseNoToClassify
            : active == TabUnpaid ? App.Translations.PurchaseNoUnpaid
            : active == TabOverdue ? App.Translations.PurchaseNoOverdue
            : App.Translations.PurchaseNoInvoices;
    }

    public static string SupplierCaseCell(string supplier, string lineCases, string headCase)
    {
        var cases = (lineCases ?? "").Split('|').Append(headCase ?? "")
            .Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var parts = new[] { supplier ?? "", string.Join(", ", cases) }.Where(p => p.Length > 0);
        return string.Join(" · ", parts);
    }
}
