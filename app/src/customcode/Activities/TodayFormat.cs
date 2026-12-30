namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class TodayFormat
{

    public static string Money(decimal value, string currency) => Fin.Money2(value, currency);

    public static string Money(IEnumerable<(string Code, decimal Amount)> sums) => string.Join(", ", (sums ?? Enumerable.Empty<(string Code, decimal Amount)>()).Select(s => Fin.Money2(s.Amount, s.Code)));

    public static string MoneyWhole(decimal value, string currency) => Fin.Money(Math.Round(value), currency);

    public static string Day(DateTime d) => Fin.Day(d);

    public static string Date(DateTime d) => Fin.Date(d);

    public static string DateShort(DateTime d) => d.Year == Clock.Today.Year ? Day(d) : Date(d);

    public static string Moment(DateTime d) => (d.Year == Clock.Today.Year ? Fin.Day(d) : Fin.Date(d)) + "\u00A0" + d.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string Month(DateTime month, string names) => (names ?? "").Split('|') is var words && words.Length == 12 ? words[month.Month - 1].Trim() : Fin.MonthYear(month);
}
