namespace FlowERP;

public static class TodayRows
{
    private const char Separator = '|';

    public static FinanceView View(string group, string area) =>
        new FinanceView { Name = (group ?? "") + Separator + (area ?? "") };

    public static string Group(FinanceView view)
    {
        var name = view?.Name ?? "";
        var at = name.IndexOf(Separator);
        return at < 0 ? "" : name.Substring(0, at);
    }

    public static string Area(FinanceView view)
    {
        var name = view?.Name ?? "";
        var at = name.IndexOf(Separator);
        return at < 0 ? "" : name.Substring(at + 1);
    }
}
