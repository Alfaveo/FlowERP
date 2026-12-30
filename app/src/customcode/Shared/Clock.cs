namespace FlowERP;

using System;
using System.Collections.Concurrent;
using System.Globalization;

public static class Clock
{

    public static DateTime Today => Fixed() ?? DateTime.Today;

    public static bool IsToday(DateTime instant) => Fixed().HasValue || instant.Date == DateTime.Today;

    public static bool IsThisMonth(DateTime instant) =>
        Fixed().HasValue || (instant.Year == DateTime.Today.Year && instant.Month == DateTime.Today.Month);

    private static DateTime? Fixed()
    {
        if (!Outbound.TestMode) return null;
        var day = (Environment.GetEnvironmentVariable("FLOWERP_TEST_TODAY") ?? "").Trim();
        if (day.Length == 0) return null;
        if (DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return DateTime.SpecifyKind(d.Date, DateTimeKind.Local);

        if (Warned.TryAdd(day, true))
            App.Log.Warning($"[Clock] FLOWERP_TEST_TODAY is '{day}', not a day (yyyy-MM-dd): the application counts from the computer's day");
        return null;
    }

    private static readonly ConcurrentDictionary<string, bool> Warned = new ConcurrentDictionary<string, bool>();
}
