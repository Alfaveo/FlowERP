namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinanceDues
{

    public static readonly (int From, int To)[] Ages = { (1, 30), (31, 60), (61, 90), (91, int.MaxValue) };

    public sealed class Age
    {
        public int Count, OldestDays;
        public decimal Amount;
        public string Currency = "";
    }

    public static int DaysOverdue(OutgoingInvoice invoice) =>
        invoice == null || !Fin.Real(invoice.DueDate) ? 0 : (int)(Clock.Today - invoice.DueDate.Date).TotalDays;

    public static List<OutgoingInvoice> Overdue(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "dues:overdue:" + Fin.Current(db, ctx)?.Id, () =>
            FinanceQuery.OpenIssued(db, ctx).Where(i => FinanceQuery.AmountsOf(db, i).Overdue).OrderBy(i => i.DueDate).ThenBy(i => i.Number).ToList());

    public static IQueryable<OutgoingInvoice> Overdue(IQueryable<OutgoingInvoice> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = Fin.Current(db, ctx);
        var ids = Overdue(db, ctx).Select(i => i.Id).ToList();
        return tenant == null || ids.Count == 0 ? set.Where(i => false) : Scope.OfTenant(db, tenant, set).Where(i => ids.Contains(i.Id));
    }

    public static Age AgeOf(AppDatabase db, IBusinessContext<UserProfile> ctx, int index) =>
        FinanceQuery.Cached(db, $"dues:age:{Fin.Current(db, ctx)?.Id}:{index}", () =>
        {
            var tenant = Fin.Current(db, ctx);
            var age = new Age();
            if (tenant == null) return age;
            var list = Overdue(db, ctx);
            if (index >= 0 && index < Ages.Length)
            {
                var (from, to) = Ages[index];
                list = list.Where(i => DaysOverdue(i) >= from && DaysOverdue(i) <= to).ToList();
            }
            var rates = FinanceRates.Of(db, tenant);
            age.Currency = rates.BaseCode;
            age.Count = list.Count;
            age.OldestDays = list.Count == 0 ? 0 : list.Max(DaysOverdue);
            age.Amount = list.Sum(i => InvoiceAmounts.RemainingInBase(db, i, (amount, code, day) => rates.ToBase(amount, string.IsNullOrEmpty(code) ? rates.BaseCode : code, day)));
            return age;
        });

    public static bool HasOverdue(AppDatabase db, IBusinessContext<UserProfile> ctx) => Overdue(db, ctx).Count > 0;

    public static decimal AgeAmount(AppDatabase db, IBusinessContext<UserProfile> ctx, int index) => Math.Round(AgeOf(db, ctx, index).Amount);

    public static string AgeText(AppDatabase db, IBusinessContext<UserProfile> ctx, int index)
    {
        var a = AgeOf(db, ctx, index);
        return Fin.Money(a.Amount, a.Currency);
    }

    public static string AgeCaption(AppDatabase db, IBusinessContext<UserProfile> ctx, int index)
    {
        var a = AgeOf(db, ctx, index);
        var count = string.Format(App.Translations.MsgDuesInvoices, a.Count);
        return index < 0 && a.Count > 0 ? count + ", " + string.Format(App.Translations.MsgDuesOldest, a.OldestDays) : count;
    }

    public sealed class Behaviour
    {
        public int Paid, Late;

        public int MedianDays;
    }

    public static int Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        if (sorted.Count == 0) return 0;
        var mid = sorted.Count / 2;
        var median = sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        return (int)Math.Round(median, MidpointRounding.AwayFromZero);
    }

    public static IReadOnlyDictionary<Guid, Behaviour> Behaviours(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "dues:behaviour:" + Fin.Current(db, ctx)?.Id, () =>
        {
            var result = new Dictionary<Guid, Behaviour>();
            if (!FinanceQuery.CanSee(db, ctx)) return result;
            var tenant = Fin.Current(db, ctx);
            if (tenant == null) return result;
            var since = Clock.Today.AddYears(-1);
            var paid = Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Where(i => i.Status == OutgoingInvoiceStatus.PAID && i.PaidDate != null && i.PaidDate >= since)
                .Select(i => new
                {
                    i.PaidDate,
                    i.DueDate,
                    Linked = i.SaleInvoiceBridges.Any(b => b.Sale != null),
                    ByLink = i.SaleInvoiceBridges.Where(b => b.Sale != null).Select(b => (Guid?)b.Sale.Customer.Company.Id).FirstOrDefault(),
                    ByOrder = i.SaleOrders.Where(o => o.Sale != null).Select(o => (Guid?)o.Sale.Customer.Company.Id).FirstOrDefault(),
                }).ToList();

            foreach (var g in paid.Where(i => Fin.Real(i.DueDate)).Select(i => (Company: i.Linked ? i.ByLink : i.ByOrder, Days: (i.PaidDate.Value.Date - i.DueDate.Date).TotalDays))
                .Where(x => x.Company.HasValue).GroupBy(x => x.Company.Value))
                result[g.Key] = new Behaviour { Paid = g.Count(), Late = g.Count(x => x.Days > 0), MedianDays = Median(g.Select(x => x.Days)) };
            return result;
        });

    public static string BehaviourText(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice)
    {
        var company = FinanceUi.CustomerOf(invoice);
        var tenant = Fin.Current(db, ctx);
        if (company == null || tenant == null || !FinanceQuery.CanSee(db, ctx)) return "";
        if (!Behaviours(db, ctx).TryGetValue(company.Id, out var b) || b.Paid == 0) return App.Translations.MsgDuesNoHistory;
        return b.MedianDays > 0
            ? string.Format(App.Translations.MsgDuesBehaviour, b.MedianDays, b.Late, b.Paid)
            : string.Format(App.Translations.MsgDuesBehaviourOnTime, b.Late, b.Paid);
    }

    public static string VariableSymbol(OutgoingInvoice invoice) => PaymentQr.VariableSymbolOf(invoice?.Number);

    public static string AccountText(AppDatabase db, OutgoingInvoice invoice)
    {
        var account = invoice == null ? null : BankAccounts.ForInvoice(db, invoice);
        if (account == null) return "";
        var iban = account.IbanOrCzech ?? "";
        if (account.Display.Length == 0) return iban.Length == 0 ? "" : "IBAN " + iban;
        return iban.Length == 0 ? account.Display : account.Display + ", IBAN " + iban;
    }

    public sealed class Ahead
    {
        public DateTime From, To;
        public decimal Total;

        public List<(string Group, decimal Amount)> Groups = new List<(string, decimal)>();
    }

    private static List<FinancePosition.Flow> OutFlows(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "dues:out:" + Fin.Current(db, ctx)?.Id, () =>
        {
            var p = FinanceOutlook.PositionOf(db, ctx);
            if (p == null) return new List<FinancePosition.Flow>();
            var today = Clock.Today;
            return p.Expected.Between(today.AddDays(1), Fin.EndOf(Fin.ThisMonth.AddMonths(2))).Where(f => f.Amount < 0m && f.Date > today).ToList();
        });

    public static Ahead AheadOf(AppDatabase db, IBusinessContext<UserProfile> ctx, int index) =>
        FinanceQuery.Cached(db, $"dues:month:{Fin.Current(db, ctx)?.Id}:{index}", () =>
        {
            var today = Clock.Today;
            var m = new Ahead
            {
                From = index <= 0 ? today.AddDays(1) : Fin.ThisMonth.AddMonths(index),
                To = Fin.EndOf(Fin.ThisMonth.AddMonths(index < 0 ? 2 : index)),
            };
            var flows = OutFlows(db, ctx).Where(f => f.Date >= m.From && f.Date <= m.To).ToList();
            m.Total = -flows.Sum(f => f.Amount);
            m.Groups = flows.GroupBy(f => f.CashGroup ?? "").Select(g => (g.Key, -g.Sum(f => f.Amount))).OrderByDescending(x => x.Item2).ThenBy(x => x.Key).ToList();
            return m;
        });

    public static string GroupName(string code) =>
        code == FinanceOutlook.PlannedRevenueGroup ? App.Translations.MsgOutGroupPlannedRevenue
        : code == FinancePosition.PaidPart ? App.Translations.MsgOutGroupPaidPart
        : code == FinanceOutlook.BankOtherGroup ? App.Translations.MsgOutGroupBankOther
        : code == FinanceOutlook.TransfersGroup ? App.Translations.MsgOutRowTransfers
        : FinanceCashGroup.AllEntries.ToList().FirstOrDefault(x => x.Code == code)?.Name ?? code ?? "";
}
