namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinanceTools
{
    public const int MaxRows = 50;

    private static string Day(DateTime d) => d.ToString("yyyy-MM-dd");
    private static string Url(string url) => Fin.Relative(url);
    private static object Refused(string screen, string url, string why) => new { Screen = screen, Url = Url(url), Refused = why };
    private const string NoReports = "No permission ReportsView in the current company (the screen is not shown either).";

    public static object Balances(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var url = App.Urls.Pages.FinanceOutlook.Generate();
        if (!FinanceQuery.CanSee(db, ctx) || Fin.Current(db, ctx) == null) return Refused("FinanceOutlook", url, NoReports);
        var accounts = CashBalances.NewestOf(db.CashBalanceSet, db, ctx).ToList().Select(b => new
        {
            Account = CashBalances.AccountText(db, ctx, b),
            Date = Day(b.Date),
            b.Amount,
            Currency = b.Currency?.Code ?? "",
        }).ToList();
        var p = FinanceOutlook.PositionOf(db, ctx);
        return new
        {
            Screen = "FinanceOutlook",
            Url = Url(url),
            BaseCurrency = Fin.BaseCode(db, Fin.Current(db, ctx)),
            Accounts = accounts,
            ExpectedCashToday = p?.Cash,
            HasBalance = p?.HasBalance ?? false,
            OpeningDate = p == null || !p.HasBalance ? null : Day(p.OpeningDate),
        };
    }

    public static object Outlook(AppDatabase db, IBusinessContext<UserProfile> ctx, DateTime? to)
    {
        var url = App.Urls.Pages.FinanceOutlook.Generate();
        var a = FinanceOutlook.AnswerOf(db, ctx);
        var p = FinanceOutlook.PositionOf(db, ctx);
        if (a == null || p == null) return Refused("FinanceOutlook", url, NoReports);
        var today = Clock.Today;
        var day = to.HasValue && to.Value.Date > today ? to.Value.Date : Fin.EndOf(Fin.ThisMonth.AddMonths(1));
        if (day > p.AheadTo) day = p.AheadTo.Date;
        var lowest = p.Expected.Lowest(today, day);
        var cautiousLowest = p.Cautious.Lowest(today, day);
        return new
        {
            Screen = "FinanceOutlook",
            Url = Url(url),
            Currency = Fin.BaseCode(db, Fin.Current(db, ctx)),
            Answer = new
            {
                a.Verdict,
                Text = FinanceOutlook.VerdictText(db, ctx),
                Reason = FinanceOutlook.ReasonText(db, ctx),
                Month = Day(a.Month),
                LooksTo = Day(a.HorizonTo),
                a.Minimum,
                Lowest = new { Day = Day(a.Lowest.Day), a.Lowest.Balance },
                CautiousLowest = new { Day = Day(a.CautiousLowest.Day), a.CautiousLowest.Balance },
                a.End,
                a.CautiousEnd,
                a.In,
                a.Out,
                a.Cash,
                a.HasBalance,
                a.BalanceAgeDays,
                a.Missing,
                Helps = a.Helps.Select(h => new { h.Kind, h.Label, h.Amount, Day = Day(h.Day), h.Count }).ToList(),
                a.OldOrdersAmount,
                a.OverdueIn,
                a.AtRiskOverdue,
                a.AtRiskOverdueCount,
            },
            At = new
            {
                Day = Day(day),
                OutlookEnds = Day(p.AheadTo),
                Expected = p.Expected.BalanceAt(day),
                Cautious = p.Cautious.BalanceAt(day),
                Minimum = p.MinimumOf(day),
                Lowest = new { Day = Day(lowest.Day), lowest.Balance },
                CautiousLowest = new { Day = Day(cautiousLowest.Day), cautiousLowest.Balance },
            },
            Columns = FinanceOutlook.Columns(db, ctx, null).Select(c => new
            {
                From = Day(c.From),
                To = Day(c.To),
                Opening = c.NoStart ? (decimal?)null : c.Opening,
                c.In,
                c.Out,
                End = c.NoEnd ? (decimal?)null : c.End,
                c.ToPay,
                c.RateDifference,

                c.Bank,
                c.Transfers,
                c.Unexplained,
                c.AgainstDocuments,
                Groups = c.Groups.Select(g => new { Group = FinanceDues.GroupName(g.Key), Amount = g.Value }).ToList(),
            }).ToList(),
        };
    }

    public static object ResultByMonth(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var url = App.Urls.Pages.MonthlyResult.Generate();
        if (!FinanceResultUi.HasData(db, ctx)) return Refused("MonthlyResult", url, NoReports);
        var m = FinanceResultUi.ModelOf(db, ctx);
        return new
        {
            Screen = "MonthlyResult",
            Url = Url(url),
            Currency = Fin.BaseCode(db, Fin.Current(db, ctx)),
            Months = m.Months.Select(x => new
            {
                Month = x.Month.ToString("yyyy-MM"),
                Part = x.Part.ToString(),
                x.Revenue,
                x.Costs,
                Wages = x.WagesTotal,
                x.Result,
                x.RevenueProbable,
            }).ToList(),
            m.Unclassified,
            m.UnclassifiedAmount,
        };
    }

    public static object Margins(AppDatabase db, IBusinessContext<UserProfile> ctx, string view, long months)
    {
        var url = App.Urls.Pages.MonthlyResult.Generate();
        if (!FinanceQuery.CanSee(db, ctx) || Fin.Current(db, ctx) == null) return Refused("MonthlyResult", url, NoReports);
        if (!Access.Can(ctx, db, Permission.CostsView)) return Refused("MonthlyResult", url, "No permission CostsView in the current company: costs and margins are not shown.");
        var r = FinanceMargin.Page(db, ctx, (view ?? "").Trim().ToLowerInvariant(), months);
        object Line(MarginLine l) => new { l.Label, l.Revenue, l.Direct, l.Margin, l.Percent, l.Result, Url = l.Url ?? "" };
        return new
        {
            Screen = "MonthlyResult",
            Url = Url(url),
            By = r.By.ToString(),
            From = Day(r.From),
            To = Day(r.To),
            r.Currency,
            Lines = r.Lines.Take(MaxRows).Select(Line).ToList(),
            MoreLines = Math.Max(0, r.Lines.Count - MaxRows),
            Total = Line(r.Total),

            Overhead = r.HasCompany ? r.Overhead : (decimal?)null,
            CompanyRevenue = r.HasCompany ? r.CompanyRevenue : (decimal?)null,
            CompanyCosts = r.HasCompany ? r.CompanyCosts : (decimal?)null,
            OperatingResult = r.HasCompany ? r.OperatingResult : (decimal?)null,
            r.Top3Share,
        };
    }

    public static object Dues(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var receivables = App.Urls.Pages.Finance_Receivables.Generate();
        if (!FinanceQuery.CanSee(db, ctx) || Fin.Current(db, ctx) == null) return Refused("Finance Receivables", receivables, NoReports);
        object Age(int i) { var a = FinanceDues.AgeOf(db, ctx, i); return new { a.Count, a.Amount, a.OldestDays, a.Currency }; }
        object Ahead(int i)
        {
            var m = FinanceDues.AheadOf(db, ctx, i);
            return new { From = Day(m.From), To = Day(m.To), m.Total, Groups = m.Groups.Select(g => new { Group = FinanceDues.GroupName(g.Group), g.Amount }).ToList() };
        }
        var overdue = FinanceQuery.Receivables(db, ctx, true);
        var unpaid = FinanceQuery.UnpaidReceived(db, ctx);
        return new
        {
            Currency = Fin.BaseCode(db, Fin.Current(db, ctx)),
            Receivables = new
            {
                Screen = "Finance Receivables",
                Url = Url(receivables),
                Overdue = Age(-1),
                ByAge = new { Days1To30 = Age(0), Days31To60 = Age(1), Days61To90 = Age(2), Over90 = Age(3) },
                Invoices = overdue.Take(MaxRows).Select(o => new
                {
                    o.Invoice.Number,
                    Customer = FinanceUi.CustomerName(o.Invoice),
                    Due = Day(o.Due),
                    DaysOverdue = (int)(Clock.Today - o.Due.Date).TotalDays,
                    Expected = ReceivablesAdvisor.ExpectedText(db, ctx, o.Invoice),
                    o.Remaining,
                    o.Currency,
                    o.InBase,
                    Url = Url(App.Urls.Pages.Outgoing_Invoice_detail.Generate(o.Invoice)),
                }).ToList(),
                MoreInvoices = Math.Max(0, overdue.Count - MaxRows),
            },
            Payables = new
            {
                Screen = "Finance Receivables",
                Url = Url(receivables),
                Invoices = unpaid.Take(MaxRows).Select(i =>
                {
                    var x = FinanceQuery.AmountsOf(db, i);
                    return new
                    {
                        i.Number,
                        Supplier = PurchaseCases.SupplierOf(i)?.Name ?? "",
                        Due = x.DueDate.HasValue ? Day(x.DueDate.Value) : null,
                        x.Overdue,
                        x.Remaining,
                        x.Currency,
                        Url = Url(App.Urls.Pages.Incoming_Invoice_detail.Generate(i)),
                    };
                }).ToList(),
                MoreInvoices = Math.Max(0, unpaid.Count - MaxRows),
                OverdueCount = unpaid.Count(i => FinanceQuery.AmountsOf(db, i).Overdue),
                GoingOut = new { RestOfThisMonth = Ahead(0), NextMonth = Ahead(1), MonthAfter = Ahead(2), All = Ahead(-1) },
            },
        };
    }

    public static object Journal(AppDatabase db, IBusinessContext<UserProfile> ctx, long days, long count)
    {
        var url = App.Urls.Pages.Journal.Generate();
        if (!JournalUi.MenuShows(db, ctx)) return Refused("Journal", url, "The journal is not shown to this person in the current company.");
        var since = Clock.Today.AddDays(-(days <= 0 ? 7 : Math.Min(days, 90)));
        var take = (int)(count <= 0 ? 20 : Math.Min(count, MaxRows));
        var rows = JournalUi.OfCompany(db.JournalEntrySet, db, ctx).Where(e => e.At >= since).OrderByDescending(e => e.At).Take(take).ToList();
        var undone = JournalUi.Undone(db, ctx);
        return new
        {
            Screen = "Journal",
            Url = Url(url),
            Since = Day(since),
            Entries = rows.Select(e => new
            {
                At = e.At.ToString("yyyy-MM-dd HH:mm"),
                Who = JournalUi.Who(e.Origin?.Code, e.Actor),
                What = JournalUi.What(e.Action, e.RecordCount, e.Inputs, JournalPage.StateName(e.EntityType, e.FromState), JournalPage.StateName(e.EntityType, e.ToState), undone.Contains(e.Id)),
                Why = JournalUi.Why(e.Action, e.Reason),
                Record = e.RecordLabel ?? "",
                Url = Url(App.Urls.Pages.Journal_Entry_detail.Generate(e.Id)),
            }).ToList(),
        };
    }
}
