namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

public static class FinanceManual
{

    public static (decimal Net, decimal Vat) Split(decimal amountBase, decimal vatBase, decimal? manual)
    {
        if (!(manual is decimal m)) return (amountBase, vatBase);
        var gross = amountBase + vatBase;
        if (gross == 0m) return (m, 0m);
        var net = Fin.R2(m * amountBase / gross);
        return (net, m - net);
    }

    public static DateTime MonthOf(DateTime month, DateTime? manualMonth) => manualMonth.HasValue ? Fin.MonthOf(manualMonth.Value) : month;

    public static DateTime? DayOf(DateTime? day, DateTime? manualMonth) =>
        day.HasValue && manualMonth.HasValue ? Fin.DayIn(Fin.MonthOf(manualMonth.Value), day.Value.Day) : day;

    public static Expression<Func<FinanceEntry, bool>> InMonths(DateTime from, DateTime to)
    {
        var first = Fin.MonthOf(from);
        var last = Fin.MonthOf(to);
        var after = last.AddMonths(1);
        return e => (e.ManualMonth == null && e.Month >= first && e.Month <= last) || (e.ManualMonth != null && e.ManualMonth >= first && e.ManualMonth < after);
    }

    public static DateTime LastMonth => Fin.ThisMonth.AddMonths(4);

    public static decimal NetOf(FinanceEntry e) => Split(e.AmountBase, e.VatBase, e.ManualAmount).Net;

    public static bool IsChanged(FinanceEntry e) =>
        e != null && (e.ManualAmount.HasValue || e.ManualMonth.HasValue || e.Uncertain || !string.IsNullOrEmpty(e.Note));

    public static bool CanEdit(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceEntry row) => Editable(db, ctx, row) && Scope.CanSave(db, ctx, row);

    public static bool Editable(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceEntry row) =>
        row != null && !row.Paid && row.Layer?.Code != FinanceLayer.PROBABLE.Code && (IsPlannedJournal(row) || FinancePosition.IsBaseOutlook(row.Scenario))
        && FinanceOutlook.CanAddItem(db, ctx);

    private static bool IsPlannedJournal(FinanceEntry row) => row.Scenario == null && row.Source?.Code == FinanceSource.RECURRING.Code;

    private sealed class Stored
    {
        public string Name, SourceKey;
        public DateTime Month;
        public DateTime? CashDate, ExpectedDate, LateDate, ManualMonth, ManualAt;
        public bool Paid, Uncertain;
        public decimal Amount, AmountBase, VatBase;
        public decimal? AmountHigh, ManualAmount;
        public string Note;
        public Guid? Scenario, Kind, Source, Currency, CostCategory, Company, Sale, Service, PlanItem, Layer, CashGroup,
            OutgoingInvoice, IncomingInvoice, Subscription, SalesOrder, Purpose, ManualBy;
    }

    public static bool SavesOnlyManual(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceEntry e)
    {
        if (e == null) return true;
        var id = e.Id;
        if (id == Guid.Empty) return false;
        var s = db.FinanceEntrySet.Where(x => x.Id == id).Select(x => new Stored
        {
            Name = x.Name, SourceKey = x.SourceKey, Month = x.Month, CashDate = x.CashDate,
            ExpectedDate = x.ExpectedDate, LateDate = x.LateDate, ManualMonth = x.ManualMonth, ManualAt = x.ManualAt,
            Paid = x.Paid, Uncertain = x.Uncertain, Amount = x.Amount, AmountBase = x.AmountBase, VatBase = x.VatBase,
            AmountHigh = x.AmountHigh, ManualAmount = x.ManualAmount, Note = x.Note,
            Scenario = x.Scenario == null ? (Guid?)null : x.Scenario.Id,
            Kind = x.Kind == null ? (Guid?)null : x.Kind.Id,
            Source = x.Source == null ? (Guid?)null : x.Source.Id,
            Currency = x.Currency == null ? (Guid?)null : x.Currency.Id,
            CostCategory = x.CostCategory == null ? (Guid?)null : x.CostCategory.Id,
            Company = x.Company == null ? (Guid?)null : x.Company.Id,
            Sale = x.Sale == null ? (Guid?)null : x.Sale.Id,
            Service = x.Service == null ? (Guid?)null : x.Service.Id,
            PlanItem = x.PlanItem == null ? (Guid?)null : x.PlanItem.Id,
            Layer = x.Layer == null ? (Guid?)null : x.Layer.Id,
            CashGroup = x.CashGroup == null ? (Guid?)null : x.CashGroup.Id,
            OutgoingInvoice = x.OutgoingInvoice == null ? (Guid?)null : x.OutgoingInvoice.Id,
            IncomingInvoice = x.IncomingInvoice == null ? (Guid?)null : x.IncomingInvoice.Id,
            Subscription = x.Subscription == null ? (Guid?)null : x.Subscription.Id,
            SalesOrder = x.SalesOrder == null ? (Guid?)null : x.SalesOrder.Id,
            Purpose = x.Purpose == null ? (Guid?)null : x.Purpose.Id,
            ManualBy = x.ManualBy == null ? (Guid?)null : x.ManualBy.Id,
        }).Take(1).ToList().FirstOrDefault();
        if (s == null) return false;
        var others = (s.Name ?? "") == (e.Name ?? "") && (s.SourceKey ?? "") == (e.SourceKey ?? "")
            && s.Month == e.Month && s.CashDate == e.CashDate && s.ExpectedDate == e.ExpectedDate && s.LateDate == e.LateDate
            && s.Paid == e.Paid && s.Amount == e.Amount && s.AmountBase == e.AmountBase && s.VatBase == e.VatBase && s.AmountHigh == e.AmountHigh
            && s.Scenario == e.Scenario?.Id && s.Kind == e.Kind?.Id && s.Source == e.Source?.Id
            && s.Currency == e.Currency?.Id && s.CostCategory == e.CostCategory?.Id && s.Company == e.Company?.Id && s.Sale == e.Sale?.Id
            && s.Service == e.Service?.Id && s.PlanItem == e.PlanItem?.Id && s.Layer == e.Layer?.Id && s.CashGroup == e.CashGroup?.Id
            && s.OutgoingInvoice == e.OutgoingInvoice?.Id && s.IncomingInvoice == e.IncomingInvoice?.Id && s.Subscription == e.Subscription?.Id
            && s.SalesOrder == e.SalesOrder?.Id && s.Purpose == e.Purpose?.Id;

        var sameStamp = s.ManualBy == e.ManualBy?.Id
            && (s.ManualAt == null ? e.ManualAt == null : e.ManualAt != null && Math.Abs((s.ManualAt.Value - e.ManualAt.Value).TotalSeconds) < 1);
        if (!others || !sameStamp)
        {
            App.Log.Warning($"[Finance] finance entry {id}: a save changes more than its amount, month, uncertainty and note: refused.");
            return false;
        }
        var amountChanged = s.ManualAmount != e.ManualAmount;
        var monthChanged = s.ManualMonth?.Date != e.ManualMonth?.Date;
        var uncertainChanged = s.Uncertain != e.Uncertain;
        var noteChanged = (s.Note ?? "") != (e.Note ?? "");
        if (!amountChanged && !monthChanged && !uncertainChanged && !noteChanged) return true;

        if (!Editable(db, ctx, e)) return false;
        if (amountChanged && e.ManualAmount is decimal m && m < 0m) return false;
        if ((monthChanged || uncertainChanged) && e.Scenario == null) return false;

        var income = IsIncome(e);
        if (monthChanged && e.ManualMonth.HasValue && (!income || Fin.MonthOf(e.ManualMonth.Value) < Fin.ThisMonth || Fin.MonthOf(e.ManualMonth.Value) > LastMonth)) return false;
        if (uncertainChanged && e.Uncertain && !income) return false;
        return true;
    }

    private static bool IsIncome(FinanceEntry e) => e?.Kind != null && e.Kind.Code == FinanceEntryKind.REVENUE.Code;

    public static void Stamp(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceEntry entry)
    {
        if (entry == null || entry.Id == Guid.Empty) return;
        var id = entry.Id;
        var e = db.FinanceEntrySet.Where(x => x.Id == id).FirstOrDefault();
        if (e == null) return;

        if (!IsPlannedJournal(e) && !FinancePosition.IsBaseOutlook(e.Scenario)) { FinanceCache.Invalidate(e.Tenant); return; }
        var changed = IsChanged(e);
        e.ManualBy = changed ? ctx?.User : null;
        e.ManualAt = changed ? DateTime.Now : (DateTime?)null;

        Spread(db, e);
        FinanceCache.Changed(db, e.Tenant);
        FinanceCache.Save(db);
    }

    public static RedirectResult Revert(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceEntry e, string month, string group)
    {
        if (!CanEdit(db, ctx, e)) throw new BusinessException(App.Translations.MsgOutRevertRefused);
        e.ManualAmount = null;
        e.ManualMonth = null;
        e.Uncertain = false;
        e.Note = "";
        e.ManualBy = null;
        e.ManualAt = null;
        Spread(db, e);
        FinanceCache.Changed(db, e.Tenant);
        FinanceCache.Save(db);
        return Back(month, group);
    }

    public static bool Follows(FinanceScenario scenario) =>
        scenario != null && !FinancePosition.IsBaseOutlook(scenario)
        && (FinancePosition.RollingVariant(scenario) != FinancePosition.Variant.None || FinancePosition.CountsAsBase(scenario));

    private static FinanceScenario BaseOf(FinanceScenario follower) => follower?.Plan == null ? null : FinanceForecast.Realistic(follower.Plan);

    private static void Carry(FinanceEntry to, decimal? amount, DateTime? month, bool uncertain, BusinessUser<UserProfile> by, DateTime? at)
    {
        to.ManualAmount = amount;
        to.ManualMonth = month;
        to.Uncertain = uncertain;
        to.ManualBy = by;
        to.ManualAt = at;
    }

    public static void Spread(AppDatabase db, FinanceEntry row)
    {
        if (row?.Scenario?.Plan == null || !FinancePosition.IsBaseOutlook(row.Scenario) || string.IsNullOrEmpty(row.SourceKey)) return;
        var plan = row.Scenario.Plan;
        var baseId = row.Scenario.Id;
        var key = row.SourceKey;

        var tenant = row.Tenant;
        var recurring = FinanceSource.RECURRING;
        foreach (var own in db.FinanceEntrySet.Where(e => e.Scenario == null && e.Tenant == tenant && e.Source == recurring && e.SourceKey == key).ToList())
        {
            Carry(own, row.ManualAmount, null, false, row.ManualBy, row.ManualAt);
            own.Note = row.Note;
        }
        var followers = db.FinanceScenarioSet.Where(s => s.Plan == plan && s.Id != baseId).ToList().Where(Follows).Select(s => s.Id).ToList();
        if (followers.Count == 0) return;
        foreach (var other in db.FinanceEntrySet.Where(e => e.Scenario != null && followers.Contains(e.Scenario.Id) && e.SourceKey == key).ToList())
            Carry(other, row.ManualAmount, row.ManualMonth, row.Uncertain, row.ManualBy, row.ManualAt);
    }

    public static void CopyFromBase(AppDatabase db, FinanceScenario scenario)
    {
        if (!Follows(scenario)) return;
        var baseScenario = BaseOf(scenario);
        if (baseScenario == null) return;
        var baseId = baseScenario.Id;
        var changes = db.FinanceEntrySet.Where(e => e.Scenario != null && e.Scenario.Id == baseId && (e.ManualAmount != null || e.ManualMonth != null || e.Uncertain))

            .ToList()
            .Where(c => !string.IsNullOrEmpty(c.SourceKey)).GroupBy(c => c.SourceKey).ToDictionary(g => g.Key, g => g.First());
        var keys = changes.Keys.ToList();
        var id = scenario.Id;
        var written = false;
        foreach (var e in db.FinanceEntrySet.Where(e => e.Scenario != null && e.Scenario.Id == id && (keys.Contains(e.SourceKey) || e.ManualAmount != null || e.ManualMonth != null || e.Uncertain)).ToList())
        {
            var c = e.SourceKey != null && changes.TryGetValue(e.SourceKey, out var x) ? x : null;
            var (amount, month, uncertain, by, at) = c == null ? ((decimal?)null, (DateTime?)null, false, (BusinessUser<UserProfile>)null, (DateTime?)null) : (c.ManualAmount, c.ManualMonth, c.Uncertain, c.ManualBy, c.ManualAt);
            if (e.ManualAmount == amount && e.ManualMonth == month && e.Uncertain == uncertain && e.ManualBy?.Id == by?.Id && e.ManualAt == at) continue;
            Carry(e, amount, month, uncertain, by, at);
            written = true;
        }
        if (written) db.SaveChanges();
    }

    public static RedirectResult Refresh(AppDatabase db, IBusinessContext<UserProfile> ctx, string month, string group)
    {
        if (!FinanceOutlook.CanAddItem(db, ctx)) throw new BusinessException(App.Translations.MsgOutRevertRefused);
        return Back(month, group);
    }

    private static RedirectResult Back(string month, string group)
    {
        var m = FinanceOutlook.MonthParam(month);
        var g = (group ?? "").Trim();
        var url = FinanceOutlook.OutlookUrl;
        if (m.HasValue || g.Length > 0)
            url += "?" + string.Join("&", new[]
            {
                m.HasValue ? "Month=" + m.Value.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) : null,
                g.Length > 0 ? "Group=" + Uri.EscapeDataString(g) : null,
            }.Where(x => x != null));

        return new RedirectResult(url, RedirectResult.Target.SameTab);
    }
}
