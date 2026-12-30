namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinanceItems
{

    public static bool Splittable(FinanceItem item) =>
        item != null && item.Scenario == null && !item.Generated && !item.Intention && !IsHrSalary(item)
        && (item.Method == FinanceMethod.MONTHLY || item.Method == FinanceMethod.HIRE);

    public static bool IsHrSalary(FinanceItem item) =>
        item != null && item.Person != null && (item.Method == FinanceMethod.HIRE || (item.Note ?? "").StartsWith(People.SalaryNote, StringComparison.Ordinal));

    public static bool HasPast(FinanceItem item) =>
        item != null && item.Scenario == null && !FinanceLedger.EstimateOnly(item) && Fin.Real(item.ValidFrom) && Fin.MonthOf(item.ValidFrom) < Fin.ThisMonth;

    public static bool OffersSplit(FinanceItem item) => HasPast(item) && Splittable(item);
    public static bool PointsToPeople(FinanceItem item) => HasPast(item) && IsHrSalary(item);
    public static bool PointsToNewItem(FinanceItem item) => HasPast(item) && !Splittable(item) && !IsHrSalary(item);

    public static bool Locked(AppDatabase db, FinanceItem item)
    {
        if (item == null || item.Id == Guid.Empty) return false;
        var id = item.Id;
        return db.FinanceItemSet.Any(i => i.Id == id && i.Generated);
    }

    public static bool CanEditMeta(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceItem item) =>
        item != null && FinanceQuery.CanSee(db, ctx) && Scope.CanSave(db, ctx, item) && !item.Generated && !Locked(db, item);

    public static bool CanEditAmount(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceItem item) =>
        CanEditMeta(db, ctx, item) && !HasPast(item) && item.Method != FinanceMethod.HIRE;

    public static bool CanEditValidTo(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceItem item) =>
        CanEditMeta(db, ctx, item) && (!HasPast(item) || !Fin.Real(item.ValidTo) || item.ValidTo.Value.Date >= Fin.EndOf(Fin.ThisMonth.AddMonths(-1)));

    public static List<FinanceItem> Planned(AppDatabase db, IBusinessContext<UserProfile> ctx, bool ended) =>
        FinanceQuery.RecurringItems(db.FinanceItemSet, db, ctx).OrderBy(i => i.Kind.Code).ThenBy(i => i.Name).ToList().Where(i => ended || !Ended(i)).ToList();

    public static bool Ended(FinanceItem item) =>
        (Fin.Real(item.ValidTo) && item.ValidTo.Value.Date < Clock.Today) || (item.Method == FinanceMethod.ONE_OFF && Fin.MonthOf(item.ValidFrom) < Fin.ThisMonth);

    private static decimal Signed(FinanceItem item, decimal amount) => item.Kind == FinanceEntryKind.REVENUE ? amount : -amount;

    public static string AmountText(AppDatabase db, FinanceItem item)
    {
        var amount = Signed(item, AmountOf(item));
        var code = item.Currency?.Code;
        return string.IsNullOrEmpty(code) || code == RatesOf(db, item.Tenant).BaseCode ? Fin.N0(amount) : Fin.Money(amount, code);
    }

    public static decimal AYear(AppDatabase db, FinanceItem item)
    {
        if (Ended(item)) return 0m;
        var amount = item.Method == FinanceMethod.HIRE ? FinanceLedger.PersonCost(item, Fin.SettingsOf(db, item.Tenant)) : item.Amount;
        if (item.Method != FinanceMethod.ONE_OFF) amount = amount * 12m / FinanceLedger.StepMonths(item.Frequency);
        return Signed(item, RatesOf(db, item.Tenant).ToBase(amount, item.Currency?.Code));
    }

    public static string FrequencyText(FinanceItem item) =>
        item.Method == FinanceMethod.ONE_OFF ? App.Translations.MsgItemOneOff : item.Frequency?.Name ?? "";

    private static FinanceRates.Table RatesOf(AppDatabase db, Tenant tenant) =>
        FinanceQuery.Cached(db, "items:rates:" + tenant?.Id, () => FinanceRates.Of(db, tenant));

    private sealed class Stored
    {
        public DateTime ValidFrom;
        public DateTime? ValidTo;
        public decimal Amount, GrossSalary, ContributionPercent, OneOffCost, VatPercent;
        public bool NoContributions, EstimateOnly;
        public string Method, Kind;
        public Guid? Scenario, Currency, KindId, MethodId, Frequency;
    }

    private static Stored StoredOf(AppDatabase db, FinanceItem item)
    {
        if (item == null || item.Id == Guid.Empty) return null;
        var id = item.Id;
        return FinanceQuery.Cached(db, "item:stored:" + id, () => db.FinanceItemSet.Where(i => i.Id == id).Select(i => new Stored
        {
            ValidFrom = i.ValidFrom, ValidTo = i.ValidTo, Amount = i.Amount, GrossSalary = i.GrossSalary, ContributionPercent = i.ContributionPercent,
            OneOffCost = i.OneOffCost, VatPercent = i.VatPercent, NoContributions = i.NoContributions, EstimateOnly = i.EstimateOnly,
            Method = i.Method == null ? null : i.Method.Code,
            Kind = i.Kind == null ? null : i.Kind.Code,
            Scenario = i.Scenario == null ? (Guid?)null : i.Scenario.Id,
            Currency = i.Currency == null ? (Guid?)null : i.Currency.Id,
            KindId = i.Kind == null ? (Guid?)null : i.Kind.Id,
            MethodId = i.Method == null ? (Guid?)null : i.Method.Id,
            Frequency = i.Frequency == null ? (Guid?)null : i.Frequency.Id,
        }).Take(1).ToList().FirstOrDefault());
    }

    public static readonly string[] Guarded =
        { "Amount", "GrossSalary", "ContributionPercent", "NoContributions", "OneOffCost", "VatPercent", "Currency", "Kind", "Method", "Frequency", "ValidFrom", "ValidTo", "EstimateOnly", "Scenario" };

    public static bool KeepsPast(AppDatabase db, FinanceItem item)
    {
        var changed = Guarded.Where(f => !Keeps(db, item, f)).ToList();
        if (changed.Count > 0) App.Log.Warning($"[Finance] finance item {item?.Id}: a save changes the money of its past months ({string.Join(", ", changed)}, N-141): refused.");
        return changed.Count == 0;
    }

    public static bool Keeps(AppDatabase db, FinanceItem item, string field)
    {
        var s = StoredOf(db, item);
        if (s == null || s.Scenario != null) return true;

        bool Ignored(bool estimateOnly, string method, string kind) =>
            estimateOnly && method != FinanceMethod.HIRE.Code && (kind == null || kind == FinanceEntryKind.COST.Code || kind == FinanceEntryKind.REVENUE.Code);
        if (Ignored(s.EstimateOnly, s.Method, s.Kind) && Ignored(item.EstimateOnly, item.Method?.Code, item.Kind?.Code)) return true;
        var past = Fin.Real(s.ValidFrom) && Fin.MonthOf(s.ValidFrom) < Fin.ThisMonth;
        if (!past)
            return field != "ValidFrom" || !Fin.Real(item.ValidFrom) || Fin.MonthOf(item.ValidFrom) >= Fin.ThisMonth || Fin.MonthOf(item.ValidFrom) == Fin.MonthOf(s.ValidFrom);
        var lastPast = Fin.EndOf(Fin.ThisMonth.AddMonths(-1));
        bool EndsAfterPast(DateTime? d) => !Fin.Real(d) || d.Value.Date >= lastPast;
        DateTime? Day(DateTime? d) => Fin.Real(d) ? d.Value.Date : (DateTime?)null;
        return field switch
        {
            "Amount" => item.Amount == s.Amount,
            "GrossSalary" => item.GrossSalary == s.GrossSalary,
            "ContributionPercent" => item.ContributionPercent == s.ContributionPercent,
            "NoContributions" => item.NoContributions == s.NoContributions,
            "OneOffCost" => item.OneOffCost == s.OneOffCost,
            "VatPercent" => item.VatPercent == s.VatPercent,
            "Currency" => item.Currency?.Id == s.Currency,
            "Kind" => item.Kind?.Id == s.KindId,
            "Method" => item.Method?.Id == s.MethodId,
            "Frequency" => item.Frequency?.Id == s.Frequency,
            "EstimateOnly" => item.EstimateOnly == s.EstimateOnly,
            "Scenario" => item.Scenario?.Id == s.Scenario,
            "ValidFrom" => Fin.Real(item.ValidFrom) && Fin.MonthOf(item.ValidFrom) == Fin.MonthOf(s.ValidFrom),
            "ValidTo" => Day(s.ValidTo) == Day(item.ValidTo) || (EndsAfterPast(s.ValidTo) && EndsAfterPast(item.ValidTo)),
            _ => true,
        };
    }

    public static decimal AmountOf(FinanceItem item) => item == null ? 0m : item.Method == FinanceMethod.HIRE ? item.GrossSalary : item.Amount;

    public static string SplitText(FinanceItem item) =>
        item == null ? "" : string.Format(App.Translations.MsgItemSplitText, item.Name ?? "", Fin.N0(AmountOf(item)), Fin.MonthYear(Fin.MonthOf(item.ValidFrom)));

    public static bool CanSplit(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        Access.Can(ctx, db, Permission.ReportsView) && Access.CanWrite(ctx, db) && FinanceOutlook.CanAddItem(db, ctx);

    public static RedirectResult SplitFrom(AppDatabase db, IBusinessContext<UserProfile> ctx, FinanceItem item, decimal? amount, DateTime? from)
    {
        if (!CanSplit(db, ctx)) throw new BusinessException(App.Translations.MsgItemSplitRefused);
        var tenant = Fin.Current(db, ctx) ?? throw new BusinessException(App.Translations.MsgOutNoCompany);
        if (item == null || !Scope.Belongs(db, ctx, item) || item.Tenant?.Id != tenant.Id) throw new BusinessException(App.Translations.MsgItemSplitRefused);
        if (IsHrSalary(item)) throw new BusinessException(App.Translations.MsgItemSplitHr);
        if (!Splittable(item)) throw new BusinessException(App.Translations.MsgItemSplitKind);
        if (!(amount is decimal a) || a <= 0m) throw new BusinessException(App.Translations.MsgOutItemAmount);
        var month = Fin.Real(from) ? Fin.MonthOf(from.Value) : Fin.ThisMonth;
        if (month < Fin.ThisMonth) throw new BusinessException(App.Translations.MsgItemSplitMonth);

        var start = FinanceLedger.Occurrences(item, month, month.AddMonths(12)).Select(m => (DateTime?)m).FirstOrDefault();
        if (start == null) throw new BusinessException(App.Translations.MsgItemSplitEnded);
        var first = Fin.MonthOf(item.ValidFrom);
        var hire = item.Method == FinanceMethod.HIRE;
        FinanceItem next = item;
        if (start.Value > first)
        {

            var copy = Copy(item);
            copy.ValidFrom = start.Value;
            copy.ValidTo = item.ValidTo;
            copy.Previous = item;
            copy.OneOffCost = 0m;
            if (hire) copy.GrossSalary = a; else copy.Amount = a;
            item.ValidTo = Fin.EndOf(start.Value.AddMonths(-1));
            next = db.FinanceItemSet.Add(copy);
        }
        else if (hire) item.GrossSalary = a;
        else item.Amount = a;
        db.SaveChanges();

        if (start.Value == Fin.ThisMonth)
        {
            var settings = Fin.SettingsOf(db, tenant);
            var rates = FinanceRates.Of(db, tenant);
            var supplier = FinanceForecast.InForecastThisMonth(next) ? FinanceForecast.SupplierOfItem(next) : null;
            if (supplier != null)
                FinanceLedger.ItemsOfSupplierMonth(db, tenant, supplier, Fin.ThisMonth, rates);
            foreach (var i in new[] { item, next }.Distinct())
                if (supplier == null || !FinanceForecast.InForecastThisMonth(i))
                    FinanceLedger.Upsert(db, tenant, FinanceLedger.RecurringRows(db, i, settings, rates, Fin.ThisMonth, Fin.ThisMonth), $"rec:{i.Id}:{Fin.ThisMonth:yyyy-MM}");
            db.SaveChanges();
        }
        FinanceCache.Invalidate(tenant);
        return new RedirectResult(FinanceOutlook.OutlookUrl + "?Month=" + start.Value.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), RedirectResult.Target.SameTab);
    }

    private static FinanceItem Copy(FinanceItem i) => new FinanceItem
    {
        Tenant = i.Tenant,
        TenantCode = i.TenantCode,
        Name = i.Name,
        Generated = false,
        Amount = i.Amount,
        ValidFrom = i.ValidFrom,
        ValidTo = i.ValidTo,
        PayDay = i.PayDay,
        PaymentLagDays = i.PaymentLagDays,
        VatPercent = i.VatPercent,
        Percent = i.Percent,
        GrossSalary = i.GrossSalary,
        ContributionPercent = i.ContributionPercent,
        BillableHours = i.BillableHours,
        HourlyRate = i.HourlyRate,
        UtilizationPercent = i.UtilizationPercent,
        RampUpMonths = i.RampUpMonths,
        OneOffCost = i.OneOffCost,
        CostPerLead = i.CostPerLead,
        ConversionPercent = i.ConversionPercent,
        CustomerMonthly = i.CustomerMonthly,
        CustomerOneOff = i.CustomerOneOff,
        LagMonths = i.LagMonths,
        ChurnPercent = i.ChurnPercent,
        Note = i.Note,
        NoContributions = i.NoContributions,
        EstimateOnly = i.EstimateOnly,
        Intention = false,
        Scenario = null,
        Kind = i.Kind,
        Method = i.Method,
        CostCategory = i.CostCategory,
        Company = i.Company,
        Sale = i.Sale,
        Currency = i.Currency,
        Frequency = i.Frequency,
        Person = i.Person,
        Purpose = i.Purpose,
    };
}
