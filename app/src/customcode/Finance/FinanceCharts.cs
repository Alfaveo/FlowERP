namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinanceCharts
{
    private static readonly string[] Palette = { "#8b2252", "#c9975b", "#16a34a", "#0891b2", "#7c3aed", "#dc2626", "#db2777", "#9ca3af" };

    public static List<decimal> NonZero(List<decimal> values) => values != null && values.Any(v => v != 0m) ? values : null;

    public static List<decimal> NonEmpty(List<decimal> values) => values != null && values.Count > 0 ? values : null;

    public static List<T> Points<T>(List<decimal> values, Func<int, decimal, T> point) =>
        values?.Select((v, i) => point(i, v)).ToList();

    public static List<string> MonthLabels(FinanceView view) => FinanceQuery.MonthsOf(view).Select(Fin.MonthHead).ToList();

    public static List<string> CashLabels() => Fin.Months(Fin.ThisMonth, Fin.ThisMonth.AddMonths(11)).Select(Fin.MonthHead).ToList();

    public static List<decimal> MinimumCash(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = Fin.Current(db, ctx);
        if (tenant == null) return null;
        var position = FinancePosition.Of(db, tenant, FinanceQuery.Realistic(db, tenant));
        var values = Fin.Months(Fin.ThisMonth, Fin.ThisMonth.AddMonths(11)).Select(position.MinimumOf).ToList();
        return values.Any(v => v > 0m) ? values : null;
    }

    public static List<(string Label, decimal Value, string Colour)> Slices(List<(string Label, decimal Value)> parts) =>
        parts.Select((p, i) => (p.Label, p.Value, p.Label == App.Translations.MsgFinOther ? Palette[Palette.Length - 1] : Palette[i % (Palette.Length - 1)])).ToList();
}
