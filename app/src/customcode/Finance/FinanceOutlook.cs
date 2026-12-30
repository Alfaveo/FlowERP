namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public static class FinanceOutlook
{

    public static FinanceAnswer AnswerOf(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return null;
        var tenant = Fin.Current(db, ctx);

        return tenant == null ? null : FinanceQuery.Cached(db, "outlook:answer:" + tenant.Id, () => FinancePosition.AnswerOf(db, tenant, null));
    }

    public static FinanceAnswer AnswerOf(AppDatabase db, IBusinessContext<UserProfile> ctx) => AnswerOf(db, ctx, null);

    private static FinanceScenario ScenarioOf(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) =>
        FinanceQuery.Realistic(db, Fin.Current(db, ctx));

    private static string CurrencyOf(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = Fin.Current(db, ctx);
        return FinanceQuery.Cached(db, "outlook:currency:" + tenant?.Id, () => Fin.BaseCode(db, tenant));
    }

    public static bool Shown(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) => AnswerOf(db, ctx, scenario) != null;

    public static bool MissingBalance(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        return a != null && (a.Missing.Contains(FinanceAnswer.MissingBalance) || a.Missing.Contains(FinanceAnswer.MissingStale));
    }

    public static string MissingBalanceText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        if (a == null) return "";
        if (a.Missing.Contains(FinanceAnswer.MissingStale))
            return string.Format(App.Translations.MsgOutMissingStale, Date(a.OpeningDate), FinanceAnswer.StaleDays);

        var noAccount = CashBalances.NoAccountText(db, ctx);
        return noAccount.Length > 0 ? noAccount : App.Translations.MsgOutMissingBalance;
    }

    public static bool MissingForecast(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        return a != null && a.Missing.Contains(FinanceAnswer.MissingForecast);
    }

    public static bool HasMissing(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) => AnswerOf(db, ctx, scenario)?.Missing.Count > 0;

    public static bool HasHelps(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) => AnswerOf(db, ctx, scenario)?.Helps.Count > 0;

    private static string MonthWord(string list, DateTime month)
    {
        var words = (list ?? "").Split('|');
        return words.Length == 12 ? words[month.Month - 1].Trim() : Fin.MonthYear(month);
    }

    public static string MonthIn(DateTime month) => MonthWord(App.Translations.MsgOutMonthsIn, month);

    public static string MonthOf(DateTime month) => MonthWord(App.Translations.MsgOutMonthsOf, month);

    private static string Day(DateTime d) => Fin.Day(d);
    private static string Date(DateTime d) => Fin.Date(d);
    private static string N(decimal v) => Fin.N0(Math.Round(v));
    private static string Money(decimal v, string cur) => Fin.Money(Math.Round(v), cur);

    public static string Verb(string verdict) => verdict switch
    {
        FinanceAnswer.YES => App.Translations.MsgOutYes,
        FinanceAnswer.TIGHT => App.Translations.MsgOutTight,
        FinanceAnswer.NO => App.Translations.MsgOutNo,
        _ => App.Translations.MsgOutUnknown,
    };

    private static string Mark(string verdict) => verdict switch { FinanceAnswer.YES => "✓", FinanceAnswer.TIGHT => "!", FinanceAnswer.NO => "×", _ => "?" };

    public static string Reason(FinanceAnswer a, string cur) => a.Verdict switch
    {
        FinanceAnswer.YES => string.Format(App.Translations.MsgOutReasonYes, Money(a.CautiousLowest.Balance, cur), Day(a.CautiousLowest.Day), Money(a.CautiousLowest.Minimum, cur)),
        FinanceAnswer.TIGHT => string.Format(App.Translations.MsgOutReasonTight, Day(a.Careful.Day), Money(a.Careful.Balance, cur), Money(a.Careful.Minimum, cur)),
        FinanceAnswer.NO => string.Format(App.Translations.MsgOutReasonNo, Day(a.Realistic.Day), Money(a.Realistic.Balance, cur), Money(a.Realistic.Missing, cur),
            Money(a.Realistic.Minimum, cur), MonthIn(a.Realistic.Day)),
        _ => a.Missing.Contains(FinanceAnswer.MissingBalance) ? App.Translations.MsgOutReasonNoBalance
            : a.Missing.Contains(FinanceAnswer.MissingStale) ? App.Translations.MsgOutReasonStale
            : App.Translations.MsgOutReasonNoForecast,
    };

    public const string Stylesheet =
        ".ans{display:flex;gap:16px;align-items:flex-start;border-radius:12px;padding:16px 20px;border:1px solid;font-size:14px;line-height:1.45}"
        + ".ans .q{font-size:13px;font-weight:600;letter-spacing:.01em;margin:0 0 2px}"
        + ".ans .w{font-size:28px;font-weight:700;line-height:1.1;letter-spacing:-.02em;margin:0 0 4px}"
        + ".ans .r{margin:0;max-width:72ch}"
        + ".ans-body{flex:1;min-width:0}"
        + ".ans .dot{flex:0 0 auto;width:44px;height:44px;border-radius:50%;display:flex;align-items:center;justify-content:center;font-size:22px;font-weight:700;color:var(--jv-component-layout-surface-background);margin-top:2px}"
        + ".YES{background:var(--jv-color-success-lightest);border-color:color-mix(in srgb,var(--jv-color-success-darkest) 30%,transparent);color:var(--jv-color-success-tintText)}.YES .w{color:var(--jv-color-success-darkest)}.YES .dot{background:var(--jv-color-success-darkest)}"
        + ".TIGHT{background:var(--jv-color-warning-lightest);border-color:color-mix(in srgb,var(--jv-color-warning-darkest) 30%,transparent);color:var(--jv-color-warning-tintText)}.TIGHT .w{color:var(--jv-color-warning-darkest)}.TIGHT .dot{background:var(--jv-color-warning-darkest)}"
        + ".NO{background:var(--jv-color-danger-lightest);border-color:color-mix(in srgb,var(--jv-color-danger-darkest) 30%,transparent);color:var(--jv-color-danger-tintText)}.NO .w{color:var(--jv-color-danger-darkest)}.NO .dot{background:var(--jv-color-danger-darkest)}"
        + ".UNKNOWN{background:var(--jv-color-secondary-lightest);border-color:var(--jv-component-card-borderColor);color:var(--jv-surface-primary-primaryText)}.UNKNOWN .w{color:var(--jv-surface-primary-secondaryText)}.UNKNOWN .dot{background:var(--jv-surface-primary-secondaryText)}"
        + ".nums{display:grid;grid-template-columns:repeat(auto-fit,minmax(210px,1fr));gap:12px;margin-top:12px}"
        + ".card{display:block;background:var(--jv-component-layout-surface-background);border:1px solid var(--jv-component-card-borderColor);border-radius:12px;padding:12px 16px;color:var(--jv-surface-primary-primaryText);text-decoration:none}"
        + "a.card:hover{border-color:color-mix(in srgb,var(--jv-color-primary-main) 40%,var(--jv-component-card-borderColor));box-shadow:var(--jv-boxShadow-sm)}"
        + ".card .l{font-size:12.5px;font-weight:600;color:var(--jv-surface-primary-secondaryText);margin:0}"
        + ".card .v{font-size:24px;font-weight:700;letter-spacing:-.02em;margin:2px 0 0;font-variant-numeric:tabular-nums}"
        + ".card .c{font-size:12.5px;color:var(--jv-surface-primary-secondaryText);margin:2px 0 0}.card .c.d{color:var(--jv-surface-primary-primaryText);font-weight:600}.card .neg{color:var(--jv-color-danger-darkest)}"
        + ".card .u{text-decoration:underline dotted;text-decoration-thickness:1.5px;text-underline-offset:5px}a.card:hover .u{text-decoration-style:solid}"
        + ".card .c.neg{color:var(--jv-color-danger-darkest)}"
        + ".helps{border:1px solid var(--jv-component-card-borderColor);border-radius:12px;background:var(--jv-component-layout-surface-background);color:var(--jv-surface-primary-primaryText);padding:10px 16px}"
        + ".helps h4{font-size:13px;font-weight:600;margin:2px 0 6px;color:var(--jv-surface-primary-primaryText)}"
        + ".helps ol{margin:0;padding:0;list-style:none}.helps li{display:flex;flex-wrap:wrap;gap:4px 12px;align-items:baseline;padding:6px 0;border-top:1px solid var(--jv-component-datagrid-row-borderColor);font-size:13.5px}"
        + ".helps li:first-child{border-top:0}.helps .vb{font-weight:600}.helps a{color:var(--jv-color-primary-dark);text-decoration:underline dotted;text-decoration-thickness:1px;text-underline-offset:3px}.helps a:hover{text-decoration-style:solid}"
        + ".helps .am{margin-left:auto;font-weight:600;font-variant-numeric:tabular-nums;white-space:nowrap}.helps .ef{flex-basis:100%;font-size:12.5px;color:var(--jv-surface-primary-secondaryText)}"

        + "@media (max-width:640px){.ans{padding:12px 14px;gap:12px}.ans .w{font-size:24px}.ans .dot{width:36px;height:36px;font-size:18px}"
        + ".nums{gap:8px}.card{padding:10px 14px}.card .v{font-size:20px}}";

    public static string ItemsHref(DateTime month) => GridHref(month, "", Fin.MonthOf(month) == Fin.ThisMonth ? "rest" : "");

    public static AppDatabase Following<T>(AppDatabase db, IQueryable<T> set) => db;

    public static string AnswerHtml(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        if (a == null) return "";
        return $"<div class=\"ans {Fin.H(a.Verdict)}\" role=\"status\"><div class=\"dot\" aria-hidden=\"true\">{Mark(a.Verdict)}</div><div class=\"ans-body\">"
            + $"<p class=\"q\">{Fin.H(QuestionText(db, ctx, scenario))}</p><p class=\"w\">{Fin.H(VerdictText(db, ctx, scenario))}</p>"
            + $"<p class=\"r\">{Fin.H(ReasonText(db, ctx, scenario))}</p>{NumbersHtml(a, CurrencyOf(db, ctx))}</div></div>";
    }

    public static string QuestionText(AppDatabase db, IBusinessContext<UserProfile> ctx) => QuestionText(db, ctx, null);
    public static string VerdictText(AppDatabase db, IBusinessContext<UserProfile> ctx) => VerdictText(db, ctx, null);
    public static string ReasonText(AppDatabase db, IBusinessContext<UserProfile> ctx) => ReasonText(db, ctx, null);

    public static string QuestionText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        return a == null ? "" : string.Format(App.Translations.MsgOutQuestion, FinancePosition.HorizonDays);
    }

    public static string RunwayText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        var p = PositionOf(db, ctx, scenario);
        if (a == null || p == null || (a.Verdict != FinanceAnswer.YES && a.Verdict != FinanceAnswer.TIGHT)) return "";
        return FinanceUi.BelowMinimum(p) is { } below
            ? string.Format(App.Translations.MsgOutRunwayBelow, MonthIn(below.Day) + " " + below.Day.Year, Money(below.Minimum, CurrencyOf(db, ctx)))
            : string.Format(App.Translations.MsgOutRunwayOk, MonthOf(p.AheadTo) + " " + p.AheadTo.Year);
    }

    public static bool HasRunway(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) => RunwayText(db, ctx, scenario).Length > 0;

    public static string VerdictText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        return a == null ? "" : Verb(a.Verdict);
    }

    public static string ReasonText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        return a == null ? "" : Reason(a, CurrencyOf(db, ctx));
    }

    public static string HelpsHtml(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        if (a == null || a.Helps.Count == 0) return "";
        var cur = CurrencyOf(db, ctx);
        var tenant = Fin.Current(db, ctx);
        var sb = new StringBuilder($"<div class=\"helps\"><h4>{Fin.H(App.Translations.MsgOutHelps)}</h4><ol>");
        foreach (var h in a.Helps)
        {
            string verb, doc, href, effect;
            switch (h.Kind)
            {
                case FinanceAnswer.HelpDraft:
                {
                    var invoice = Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Where(i => i.Id == h.Id).Select(i => new { i.Number }).FirstOrDefault();
                    if (invoice == null) continue;
                    verb = App.Translations.MsgOutHelpDraft;
                    doc = ((invoice.Number ?? "") + " " + CompanyName(db, tenant, h.Company)).Trim();
                    href = Fin.Relative(App.Urls.Pages.Outgoing_Invoice_detail.Generate(h.Id));
                    effect = App.Translations.MsgOutHelpDraftEffect;
                    break;
                }
                case FinanceAnswer.HelpRemind:
                    verb = App.Translations.MsgOutHelpRemind;
                    doc = (CompanyName(db, tenant, h.Company) + " " + string.Format(App.Translations.MsgOutHelpOverdue, h.Count)).Trim();
                    href = Fin.Relative(App.Urls.Pages.Company_detail.Generate(h.Id));
                    effect = App.Translations.MsgOutHelpRemindEffect;
                    break;
                default:
                    verb = App.Translations.MsgOutHelpPostpone;
                    doc = h.Label;
                    href = Fin.Relative(App.Urls.Pages.Finance_Item_detail.Generate(h.Id));
                    effect = string.Format(App.Translations.MsgOutHelpPostponeEffect, Day(h.Day));
                    break;
            }
            sb.Append($"<li><span class=\"vb\">{Fin.H(verb)}</span><a href=\"{Fin.H(href)}\" aria-label=\"{Fin.H($"{verb}: {doc}, {Money(h.Amount, cur)}")}\">{Fin.H(doc)}</a>")
              .Append($"<span class=\"am\">{Fin.H(Money(h.Amount, cur))}</span><span class=\"ef\">{Fin.H(effect)}</span></li>");
        }
        return sb.Append("</ol></div>").ToString();
    }

    private static string CompanyName(AppDatabase db, Tenant tenant, Guid? id) =>
        id.HasValue ? Scope.OfTenant(db, tenant, db.CompanySet).Where(c => c.Id == id.Value).Select(c => c.Name).FirstOrDefault() ?? "" : "";

    private static string NumbersHtml(FinanceAnswer a, string cur)
    {
        var sb = new StringBuilder("<div class=\"nums\">");

        void Card(string key, string href, string opens, string label, string value, bool negative, params (string Text, string Cls)[] captions)
        {
            var lines = captions.Where(c => c.Text.Length > 0).ToList();
            sb.Append(href == null ? $"<div class=\"card {key}\">"
                    : $"<a class=\"card {key}\" href=\"{Fin.H(href)}\" aria-label=\"{Fin.H($"{label}: {value}, {string.Join(", ", lines.Select(c => c.Text))}. {opens}")}\">")
              .Append($"<p class=\"l\">{Fin.H(label)}</p><p class=\"v{(negative ? " neg" : "")}\"><span class=\"u\">{Fin.H(value)}</span></p>")
              .Append(string.Concat(lines.Select(c => $"<p class=\"c {c.Cls}\">{Fin.H(c.Text)}</p>")))
              .Append(href == null ? "</div>" : "</a>");
        }

        if (a.HasBalance)
            Card("k-today", Fin.Relative(App.Urls.Pages.Finance.Generate()), App.Translations.MsgOutCashTodayOpens, App.Translations.MsgOutCashToday, Money(a.Cash, cur), false,
                (a.Accounts > 1 ? string.Format(App.Translations.MsgOutCashSinceAccounts, Date(a.OpeningDate), a.Accounts) : string.Format(App.Translations.MsgOutCashSince, Date(a.OpeningDate)), ""),
                (a.Written is DateTime written && written.Date < a.OpeningDate.Date ? string.Format(App.Translations.MsgOutCashWritten, Date(written)) : "", ""),
                (a.BalanceAgeDays > FinanceAnswer.OldBalanceDays ? string.Format(App.Translations.MsgOutCashOld, a.BalanceAgeDays) : "", "neg"));
        else
            Card("k-today", null, "", App.Translations.MsgOutCashToday, "–", false, (App.Translations.MsgOutCashNone, ""));

        var monthOf = MonthOf(a.Month);

        var flows = App.Translations.MsgOutRealistically + "; " + string.Format(App.Translations.MsgOutFlowsAhead, monthOf,
            Money(a.In, cur) + (a.OverdueIn > 0m ? " " + string.Format(App.Translations.MsgOutOverdueOf, Money(a.OverdueIn, cur)) : ""), Money(a.Out, cur));
        Card("k-end", ItemsHref(a.Month), string.Format(App.Translations.MsgOutOpensItems, monthOf), string.Format(App.Translations.MsgOutEndOf, monthOf),
            Money(a.End, cur), a.End < a.EndMinimum, (flows, ""));

        var (big, small) = (a.Decisive, a.Other);
        var (bigName, smallName) = a.CautiousDecides ? (App.Translations.MsgOutCautiously, App.Translations.MsgOutRealistically) : (App.Translations.MsgOutRealistically, App.Translations.MsgOutCautiously);
        var differ = big.Balance != small.Balance || big.Day != small.Day;
        string When(DateTime d) => d == a.From ? App.Translations.MsgOutToday : Day(d);
        var lowMonth = Fin.MonthOf(big.Day);
        Card("k-low", ItemsHref(lowMonth), string.Format(App.Translations.MsgOutOpensItems, MonthOf(lowMonth)), string.Format(App.Translations.MsgOutLowestIn, FinancePosition.HorizonDays),
            Money(big.Balance, cur), big.Missing > 0m,
            ((differ ? bigName + " · " : "") + When(big.Day), "d"),
            (differ ? $"{smallName} {Money(small.Balance, cur)} · {When(small.Day)}" : "", small.Missing > 0m ? "o neg" : "o"),
            (string.Format(App.Translations.MsgOutMinimum, Money(big.Minimum, cur)), ""));
        return sb.Append("</div>").ToString();
    }

    public const string Subscriptions = "SUBSCRIPTIONS", Pipeline = "PIPELINE";

    public static FinancePosition PositionOf(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) =>
        FinanceQuery.Cached(db, "outlook:position:" + Fin.Current(db, ctx)?.Id, () =>
        {
            if (!FinanceQuery.CanSee(db, ctx)) return null;
            var tenant = Fin.Current(db, ctx);
            return tenant == null ? null : FinancePosition.Of(db, tenant, ScenarioOf(db, ctx, scenario), Fin.EndOf(Fin.ThisMonth.AddMonths(4)));
        });

    public static FinancePosition PositionOf(AppDatabase db, IBusinessContext<UserProfile> ctx) => PositionOf(db, ctx, null);

    public static DateTime? MonthParam(string month)
    {
        var raw = (month ?? "").Trim();
        var colon = raw.IndexOf(':');
        if (colon > 0) raw = raw.Substring(0, colon);
        return DateTime.TryParseExact(raw, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var m)
            && m >= Fin.ThisMonth.AddMonths(-24) && m <= Fin.ThisMonth.AddMonths(4) ? m : (DateTime?)null;
    }

    public static string MonthSlice(string month)
    {
        var raw = (month ?? "").Trim().ToLowerInvariant();
        if (raw.EndsWith(":past", StringComparison.Ordinal)) return "past";
        if (raw.EndsWith(":rest", StringComparison.Ordinal)) return "rest";
        return "";
    }

    public const string PlannedRevenueGroup = "PLANNED_REVENUE";

    private static string DisplayGroupOf(FinancePosition.Flow f) => FinancePosition.IsPlannedIncome(f) ? PlannedRevenueGroup : f.CashGroup;

    public const string BankOtherGroup = "BANK_OTHER", TransfersGroup = "TRANSFERS";

    private static string GroupOfClass(string cls) => cls switch
    {
        FinanceBank.Revenue => "ISSUED_INVOICES",
        FinanceBank.Contractor => "CONTRACTORS",
        FinanceBank.Salary => "SALARIES",
        FinanceBank.Vat => "VAT",
        FinanceBank.Owner => "OTHER",
        FinanceBank.Internal or FinanceBank.Fx or FinanceBank.Own => TransfersGroup,
        _ => BankOtherGroup,
    };

    private static string GroupCode(string group)
    {
        var known = FinanceCashGroup.AllEntries.ToList().Select(x => x.Code).ToList();
        known.Add(PlannedRevenueGroup);
        known.Add(BankOtherGroup);
        known.Add(TransfersGroup);
        return string.Join(",", (group ?? "").Split(',').Select(g => g.Trim().ToUpperInvariant()).Where(g => known.Contains(g)).Distinct());
    }

    public static string ItemsUrl(DateTime month, params string[] groups) =>
        "/app/finance-outlook?Month=" + Fin.MonthOf(month).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)
        + (groups == null || groups.Length == 0 ? "" : "&Group=" + Uri.EscapeDataString(string.Join(",", groups)));

    public static FinancePosition.ToInvoice ToInvoiceOf(AppDatabase db, IBusinessContext<UserProfile> ctx, DateTime month)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return null;
        var tenant = Fin.Current(db, ctx);
        return tenant == null ? null : FinanceQuery.Cached(db, $"outlook:toinvoice:{tenant.Id}:{Fin.MonthOf(month):yyyyMM}", () => FinancePosition.ToInvoiceOf(db, tenant, month));
    }

    public static string MoneyText(AppDatabase db, IBusinessContext<UserProfile> ctx, decimal v) => Money(v, CurrencyOf(db, ctx));

    private static (DateTime From, DateTime To) ItemDays(string month)
    {
        if (MonthParam(month) is DateTime m)
        {
            var end = Fin.EndOf(m);
            var slice = MonthSlice(month);
            if (slice == "past") return (m, Clock.Today < end ? Clock.Today : end);
            if (slice == "rest")
            {
                var start = Clock.Today.AddDays(1);
                return (start > m ? start : m, end);
            }
            return (m, end);
        }
        return (Fin.ThisMonth, Fin.EndOf(Fin.ThisMonth.AddMonths(1)));
    }

    private static List<Guid> EntryIds(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, string month, string group, bool all = false)
    {
        var p = PositionOf(db, ctx, scenario);
        if (p == null) return new List<Guid>();
        var (from, to) = ItemDays(month);

        if (BankColumn(db, ctx, scenario, month) is Column past) from = past.CurrentPast ? p.OpeningDate.Date.AddDays(1) : to.AddDays(1);
        var g = GroupCode(group);
        var set = g.Split(',');
        var invMonth = MonthParam(month);
        var source = (g == "INVOICE_DRAFTS,ORDERS,SUBSCRIPTIONS" || g == "INVOICE_DRAFTS,ORDERS") && invMonth.HasValue
            ? p.Expected.InMonth(invMonth.Value)
            : from > to ? Enumerable.Empty<FinancePosition.Flow>() : p.Expected.Between(from, to);
        var filteredFlows = source
            .Where(f => f.Entry.HasValue && (g.Length == 0 ? all || DisplayGroupOf(f) != Subscriptions : set.Contains(DisplayGroupOf(f))))
            .ToList();
        var ids = filteredFlows.Where(f => Math.Abs(f.Amount) >= 0.5m).Select(f => f.Entry.Value).ToList();
        var tenant = Fin.Current(db, ctx);

        var zeroIds = filteredFlows.Where(f => Math.Abs(f.Amount) < 0.5m).Select(f => f.Entry.Value).Distinct().ToList();
        if (zeroIds.Count > 0 && tenant != null)
            ids.AddRange(Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => zeroIds.Contains(e.Id) && (e.ManualAmount != null || (e.PlanItem != null && e.PlanItem.Intention))).Select(e => e.Id).ToList());

        if (!Filtered(month, group))
        {
            var priorOverdue = new HashSet<Guid>(LongOverdue(db, ctx, scenario).Select(r => r.Entry));
            ids.RemoveAll(priorOverdue.Contains);
        }
        var shown = ScenarioOf(db, ctx, scenario);
        if (shown != null && from <= to)
        {
            var scenarioId = shown.Id;
            var revenue = FinanceEntryKind.REVENUE;
            var uncertain = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
                .Where(e => e.Scenario != null && e.Scenario.Id == scenarioId && e.Uncertain && e.Kind == revenue)
                .Where(FinanceManual.InMonths(from, to))
                .Select(e => new { e.Id, Group = e.CashGroup.Code }).ToList();
            ids.AddRange(uncertain.Where(u => g.Length == 0 ? all || u.Group != Subscriptions : set.Contains(u.Group)).Select(u => u.Id));
        }
        return ids.Distinct().ToList();
    }

    private static IQueryable<FinanceEntry> ProbableRows(AppDatabase db, Tenant tenant, string month, FinanceScenario scenario)
    {
        if (scenario == null) return db.FinanceEntrySet.Where(e => false);
        var scenarioId = scenario.Id;
        var (from, to) = MonthParam(month) is DateTime m ? (m, Fin.EndOf(m)) : (Fin.ThisMonth, Fin.EndOf(Fin.ThisMonth.AddMonths(4)));
        var last = to.AddDays(1);
        return Scope.OfTenant(db, tenant, db.FinanceEntrySet)
            .Where(e => e.Scenario != null && e.Scenario.Id == scenarioId && e.CashGroup.Code == Pipeline && e.CashDate >= from && e.CashDate < last);
    }

    public static IQueryable<FinanceEntry> GridRows(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, string month, string group)
    {
        var none = db.FinanceEntrySet.Where(e => false);
        if (!FinanceQuery.CanSee(db, ctx)) return none;
        var tenant = Fin.Current(db, ctx);
        if (tenant == null) return none;

        if (FinanceChanges.IsChanged(group)) return FinanceChanges.Rows(db, ctx);
        if (IsLongOverdue(group))
        {
            var longIds = LongOverdue(db, ctx, scenario).Select(r => r.Entry).ToList();
            return Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => longIds.Contains(e.Id));
        }
        var g = GroupCode(group);
        if (g == Pipeline) return ProbableRows(db, tenant, month, ScenarioOf(db, ctx, scenario));
        var ids = EntryIds(db, ctx, scenario, month, g);

        return Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => ids.Contains(e.Id));
    }

    public static IQueryable<FinanceEntry> NumberRows(AppDatabase db, IBusinessContext<UserProfile> ctx, string month, string group)
    {
        var tenant = !FinanceQuery.CanSee(db, ctx) || !MonthParam(month).HasValue ? null : Fin.Current(db, ctx);
        if (tenant == null) return db.FinanceEntrySet.Where(e => false);
        var ids = EntryIds(db, ctx, null, month, group, true);
        return Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => ids.Contains(e.Id));
    }

    public static string Lefts(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "outlook:lefts:" + Fin.Current(db, ctx)?.Id, () =>
        {
            var p = PositionOf(db, ctx);
            if (p == null) return "";
            var today = Clock.Today;
            var months = Enumerable.Range(0, 5).Select(i => Fin.ThisMonth.AddMonths(i)).ToList();
            var room = months.Select(m => p.Cautious.Lowest(m < today ? today : m, Fin.EndOf(m)).Balance - p.MinimumOf(m)).ToList();
            var parts = new List<string>();
            for (var i = 0; i < months.Count; i++)
                parts.Add(months[i].ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) + "="
                    + Math.Round(Math.Max(0m, room.Skip(i).Min())).ToString(System.Globalization.CultureInfo.InvariantCulture));
            return string.Join(";", parts);
        });

    public static string LeftText(string lefts, DateTime month)
    {
        var m = Fin.MonthOf(month);
        if (m < Fin.ThisMonth) m = Fin.ThisMonth;
        var key = m.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) + "=";
        var part = (lefts ?? "").Split(';').FirstOrDefault(x => x.StartsWith(key, StringComparison.Ordinal));
        return part != null && decimal.TryParse(part.Substring(key.Length), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? Fin.N0(v) : "";
    }

    public static string GridTitle(AppDatabase db, IBusinessContext<UserProfile> ctx, string month, string group)
    {
        if (IsLongOverdue(group)) return App.Translations.MsgOutItemsPriorOverdue;
        if (FinanceChanges.IsChanged(group)) return FinanceChanges.Title(db, ctx);
        var g = GroupCode(group);
        var m = MonthParam(month);
        var slice = MonthSlice(month);
        var sliceSuffix = slice == "past" ? " (" + App.Translations.MsgOutColCurrentPast + ")"
            : slice == "rest" ? " (" + App.Translations.MsgOutColCurrentRest + ")" : "";
        var name = g.Length == 0 ? "" : string.Join(", ", g.Split(',').Select(FinanceDues.GroupName));

        if ((g == "INVOICE_DRAFTS,ORDERS,SUBSCRIPTIONS" || g == "INVOICE_DRAFTS,ORDERS") && m.HasValue && ToInvoiceOf(db, ctx, m.Value) is FinancePosition.ToInvoice ti)
            return string.Format(App.Translations.MsgOutItemsGroup, name) + " · " + MonthName(m.Value) + " " + m.Value.Year + sliceSuffix
                + "; " + string.Format(App.Translations.MsgOutToInvoice, Money(ti.Amount, CurrencyOf(db, ctx)), ti.Count, Money(ti.Issued, CurrencyOf(db, ctx)));
        if (g.Length > 0) return string.Format(App.Translations.MsgOutItemsGroup, name) + (m.HasValue ? " · " + MonthName(m.Value) + " " + m.Value.Year + sliceSuffix : "");
        if (m.HasValue) return string.Format(App.Translations.MsgOutItemsMonth, MonthOf(m.Value)) + sliceSuffix;
        return string.Format(App.Translations.MsgOutItemsTwo, MonthOf(Fin.ThisMonth), MonthOf(Fin.ThisMonth.AddMonths(1)));
    }

    public static bool Filtered(string month, string group) => MonthParam(month).HasValue || GroupCode(group).Length > 0 || IsLongOverdue(group) || FinanceChanges.IsChanged(group);

    public static string ItemStates(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) =>
        FinanceQuery.Cached(db, "outlook:itemstates:" + Fin.Current(db, ctx)?.Id, () =>
            string.Concat((PositionOf(db, ctx, scenario)?.Expected.Between(DateTime.MinValue, DateTime.MaxValue) ?? Enumerable.Empty<FinancePosition.Flow>())
                .Where(f => f.Entry.HasValue && (f.Assumption || f.Settled)).Select(f => (f.Assumption ? ";A" : ";P") + f.Entry.Value.ToString("N"))));

    private static bool Is(string states, string state, Guid id) => (states ?? "").Contains(state + id.ToString("N"), StringComparison.Ordinal);

    public static string ExpectedText(Guid id, string states, bool income, bool journal, bool paid, DateTime? manualMonth, DateTime? expectedDate, DateTime? cashDate)
    {
        if (manualMonth != null) return Fin.MonthYear(manualMonth.Value);
        var day = cashDate ?? expectedDate;
        if (!Fin.Real(day)) return "";
        if (paid || Is(states, ";P", id)) return Fin.Date(day.Value.Date);
        return Fin.Date(journal && income && Fin.Real(expectedDate)
            ? FinancePosition.ExpectedDay(day.Value, (int)(expectedDate.Value.Date - day.Value.Date).TotalDays)
            : FinancePosition.PayDay(day.Value));
    }

    public static string DueText(bool journal, bool paid, DateTime? cashDate, bool invoice)
    {
        if (!journal || paid || !invoice || !Fin.Real(cashDate)) return "";
        var due = cashDate.Value.Date;
        return due < Clock.Today ? string.Format(App.Translations.MsgFinDueOverdue, Fin.Date(due)) : Fin.Date(due);
    }

    public static string CertaintyText(Guid id, string states, string group, string layer)
    {
        if (Is(states, ";A", id)) return App.Translations.MsgOutAssumption;
        if (Is(states, ";P", id)) return App.Translations.MsgOutPaidByBank;
        group = group ?? "";
        layer = layer ?? "";
        if (group == Pipeline) return App.Translations.MsgOutProbableWord;
        if (CertainIncome.Contains(group)) return App.Translations.MsgOutCertain;
        if (ExpectedIncome.Contains(group)) return App.Translations.MsgOutExpected;
        return layer == FinanceLayer.PROBABLE.Code ? App.Translations.MsgOutProbableWord
            : layer == FinanceLayer.EXPECTED.Code ? App.Translations.MsgOutExpected : App.Translations.MsgOutCertain;
    }

    public const string LongOverdueGroup = "LONG_OVERDUE";

    public static bool IsLongOverdue(string group) => (group ?? "").Trim().ToUpperInvariant() == LongOverdueGroup;

    public static List<(Guid Entry, decimal Amount)> LongOverdue(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) =>
        FinanceQuery.Cached(db, "outlook:longoverdue:" + Fin.Current(db, ctx)?.Id, () =>
        {
            var p = PositionOf(db, ctx, scenario);
            var tenant = Fin.Current(db, ctx);
            if (p == null || tenant == null) return new List<(Guid Entry, decimal Amount)>();
            var before = Fin.ThisMonth;
            var old = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
                .Where(e => e.Scenario == null && !e.Paid && e.PlanItem == null && e.CashDate != null && e.CashDate < before)
                .Select(e => e.Id).ToList();
            var counted = p.Expected.Between(DateTime.MinValue, DateTime.MaxValue).Where(f => f.Entry.HasValue)
                .GroupBy(f => f.Entry.Value).ToDictionary(g => g.Key, g => g.Sum(f => f.Amount));
            return old.Where(id => counted.TryGetValue(id, out var amt) && Math.Abs(amt) >= 0.5m)
                .Select(id => (Entry: id, Amount: counted[id])).ToList();
        });

    public static bool HasLongOverdue(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) => LongOverdue(db, ctx, scenario).Count > 0;

    public static string LongOverdueText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var rows = LongOverdue(db, ctx, scenario);
        var cur = CurrencyOf(db, ctx);
        var income = rows.Where(r => r.Amount >= 0m).ToList();
        var costs = rows.Where(r => r.Amount < 0m).ToList();
        return string.Format(App.Translations.MsgOutPriorOverdue, Money(income.Sum(r => r.Amount), cur), income.Count, Money(-costs.Sum(r => r.Amount), cur), costs.Count);
    }

    public static (int Count, decimal Sum) Probable(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) =>
        FinanceQuery.Cached(db, "outlook:probable:" + Fin.Current(db, ctx)?.Id, () =>
        {
            if (!FinanceQuery.CanSee(db, ctx)) return (0, 0m);
            var tenant = Fin.Current(db, ctx);
            if (tenant == null) return (0, 0m);
            var rows = ProbableRows(db, tenant, null, ScenarioOf(db, ctx, scenario)).Select(e => new { Kind = e.Kind.Code, e.AmountBase, e.VatBase }).ToList();
            var revenue = FinanceEntryKind.REVENUE.Code;
            return (rows.Count, Math.Round(rows.Sum(r => (r.Kind == revenue ? 1m : -1m) * (r.AmountBase + r.VatBase))));
        });

    public static bool HasProbable(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) => Probable(db, ctx, scenario).Sum != 0m;

    public static string ProbableText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var (count, sum) = Probable(db, ctx, scenario);
        return string.Format(App.Translations.MsgOutProbable, Money(sum, CurrencyOf(db, ctx)), count);
    }

    public static (int Count, decimal Sum) Owed(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, bool overdue)
    {
        var list = FinanceQuery.Receivables(db, ctx, overdue);
        return (list.Count, FinanceQuery.InBase(list));
    }

    public static bool HasOwed(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, bool overdue) => Owed(db, ctx, scenario, overdue).Count > 0;

    public static string OwedText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, bool overdue)
    {
        var (count, sum) = Owed(db, ctx, scenario, overdue);
        return LinkLabel(string.Format(overdue ? App.Translations.MsgOutOwedOverdue : App.Translations.MsgOutOwedSoon, Money(sum, CurrencyOf(db, ctx)), count));
    }

    public static string LinkLabel(string text) => "\u2009" + (text ?? "");

    public static string ShowLabel => LinkLabel(App.Translations.MsgOutProbableShow);

    public static string LongOverdueShowLabel => LinkLabel(App.Translations.MsgOutLongOverdueShow);

    public static string ChartTitle(AppDatabase db, IBusinessContext<UserProfile> ctx) => string.Format(App.Translations.MsgOutChartTitle, Fin.CurrencyText(CurrencyOf(db, ctx)));

    public static bool HasDebtors(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) => HasOwed(db, ctx, scenario, true) || HasOwed(db, ctx, scenario, false);

    public static string MonthName(DateTime month) => Fin.MonthName(month);

    public sealed class Column
    {
        public DateTime From, To;
        public bool Detailed, Previous, CurrentPast, Current, Question, Week;

        public bool NoStart, NoEnd;
        public decimal Opening, End, In, Out, ToPay;

        public decimal RateDifference;
        public (DateTime Day, decimal Balance)? Lowest;

        public int SubscriptionPayments, Subscribers;
        public readonly Dictionary<string, decimal> Groups = new Dictionary<string, decimal>();

        public bool Bank;
        public DateTime BankTo;

        public decimal Transfers;

        public decimal Unexplained;

        public decimal AgainstDocuments;
    }

    public static bool IsCautious(string mode) => (mode ?? "").Trim().ToLowerInvariant() == "cautious";

    public static string TableDescription(string mode) =>
        IsCautious(mode) ? App.Translations.MsgOutModeCautiousDesc : App.Translations.MsgOutModeRealisticDesc;

    private static Column BankColumnOf(AppDatabase db, Tenant tenant, FinancePosition p, Column docs, decimal opening, decimal end)
    {
        var after = docs.To.AddDays(1);
        var from = docs.From;
        var movements = Scope.OfTenant(db, tenant, db.BankMovementSet).Where(m => m.Date >= from && m.Date < after)
            .Select(m => new { m.Date, m.Class, m.AmountBase, Document = m.OutgoingInvoice != null || m.IncomingInvoice != null }).ToList();
        if (movements.Count == 0) return null;
        var c = new Column { From = docs.From, To = docs.To, Detailed = true, Previous = docs.Previous, CurrentPast = docs.CurrentPast, Bank = true,
            Opening = opening, End = end, BankTo = docs.To < p.OpeningDate.Date ? docs.To : movements.Max(m => m.Date).Date };
        void Count(string group, decimal amount)
        {
            if (group == TransfersGroup) c.Transfers += amount;
            else if (group == "ISSUED_INVOICES") c.In += amount;
            else c.Out -= amount;
            Fin.Add(c.Groups, group, amount);
        }
        foreach (var m in movements) Count(GroupOfClass(m.Class), m.AmountBase);

        if (docs.CurrentPast)
            foreach (var f in p.Expected.Between(p.OpeningDate.Date.AddDays(1), docs.To).Where(f => f.CashGroup != FinancePosition.ExchangeDifference))
            {
                if (FinancePosition.IsIncome(f)) c.In += f.Amount; else c.Out -= f.Amount;
                Fin.Add(c.Groups, DisplayGroupOf(f), f.Amount);
            }
        c.RateDifference = docs.RateDifference;
        c.Unexplained = c.End - c.Opening - c.In + c.Out - c.Transfers - c.RateDifference;

        decimal VatOf(Column of) => of.Groups.TryGetValue("VAT", out var v) ? v : 0m;
        c.AgainstDocuments = c.In - c.Out - VatOf(c) - (docs.In - docs.Out - VatOf(docs))
            + movements.Where(m => m.Document && GroupOfClass(m.Class) == TransfersGroup).Sum(m => m.AmountBase);
        return c;
    }

    private static Column BankColumn(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, string month) =>
        MonthParam(month) is not DateTime m ? null
        : Columns(db, ctx, scenario).FirstOrDefault(c => c.Bank && c.From == m && (c.Previous || MonthSlice(month) == "past"));

    public static bool ShowsBank(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, string month) => BankColumn(db, ctx, scenario, month) != null;

    public static bool ShowsEntries(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, string month, string group) =>
        !ShowsBank(db, ctx, scenario, month) || EntryIds(db, ctx, scenario, month, group).Count > 0;

    public static IQueryable<BankMovement> BankRows(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, string month, string group)
    {
        var tenant = Fin.Current(db, ctx);
        var c = !FinanceQuery.CanSee(db, ctx) || tenant == null ? null : BankColumn(db, ctx, scenario, month);
        if (c == null) return db.BankMovementSet.Where(m => false);
        var after = c.To.AddDays(1);
        var from = c.From;
        var rows = Scope.OfTenant(db, tenant, db.BankMovementSet).Where(m => m.Date >= from && m.Date < after);
        var set = GroupCode(group).Split(',').Where(g => g.Length > 0).ToList();
        if (set.Count == 0) return rows;
        var classes = FinanceBank.Classes.Where(x => set.Contains(GroupOfClass(x))).ToList();
        var rest = set.Contains(BankOtherGroup);
        return rows.Where(m => classes.Contains(m.Class) || (rest && (m.Class == null || m.Class == "")));
    }

    public static List<Column> Columns(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) =>
        Columns(db, ctx, scenario, null);

    public static List<Column> Columns(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, string mode) =>
        FinanceQuery.Cached(db, "outlook:columns:" + Fin.Current(db, ctx)?.Id + ":" + (IsCautious(mode) ? "c" : "r"), () =>
        {
            var p = PositionOf(db, ctx, scenario);
            var result = new List<Column>();
            if (p == null) return result;
            var line = IsCautious(mode) ? p.Cautious : p.Expected;
            var today = Clock.Today;
            var thisMonth = Fin.ThisMonth;
            var endOfMonth = Fin.EndOf(thisMonth);
            var tenant = Fin.Current(db, ctx);
            var settings = Fin.SettingsOf(db, tenant);
            var closed = settings?.FinanceClosedThrough;
            var previousOpen = closed == null || Fin.MonthOf(closed.Value) < thisMonth.AddMonths(-1);

            var bank = tenant != null ? FinanceBalance.Cached(db, tenant, Fin.Months(thisMonth.AddMonths(-2), thisMonth).ToList()) : null;
            decimal? Real(DateTime month) => bank != null && bank.HasBalance && bank.Real.TryGetValue(month, out var v) ? v : (decimal?)null;
            Column Past(Column docs, decimal? opening, decimal? end) => opening.HasValue && end.HasValue ? BankColumnOf(db, tenant, p, docs, opening.Value, end.Value) ?? docs : docs;
            Column Make(DateTime month, bool detailed) => ColumnOf(p, line, month, Fin.EndOf(month), detailed);
            if (previousOpen)
            {
                var prevMonth = thisMonth.AddMonths(-1);
                var prev = Make(prevMonth, true);
                prev.Previous = true;
                result.Add(Past(prev, Real(prevMonth.AddMonths(-1)), Real(prevMonth)));
            }
            var currentPast = ColumnOf(p, line, thisMonth, today, true);
            currentPast.CurrentPast = true;
            currentPast.Lowest = null;
            currentPast.ToPay = 0m;

            currentPast = Past(currentPast, Real(thisMonth.AddMonths(-1)), p.HasBalance ? line.BalanceAt(today) : (decimal?)null);
            if (result.Count > 0) Join(result[0], currentPast);
            result.Add(currentPast);
            var currentRest = today < endOfMonth
                ? ColumnOf(p, line, today.AddDays(1), endOfMonth, true)
                : new Column { From = endOfMonth, To = endOfMonth, Detailed = true, Opening = line.BalanceAt(today), End = line.BalanceAt(today), NoStart = !p.HasBalance, NoEnd = !p.HasBalance };
            currentRest.Current = true;
            currentRest.Lowest = line.Lowest(today, endOfMonth);
            result.Add(currentRest);
            var next = Make(thisMonth.AddMonths(1), true); next.Question = true; result.Add(next);
            for (var i = 2; i <= 4; i++) result.Add(Make(thisMonth.AddMonths(i), true));
            return result;
        });

    private static void Join(Column before, Column after)
    {
        if (before.Bank == after.Bank) return;
        var docs = before.Bank ? after : before;
        if (before.Bank) docs.Opening = before.End; else docs.End = after.Opening;
        docs.Unexplained = docs.End - docs.Opening - docs.In + docs.Out - docs.RateDifference;
    }

    private static Column ColumnOf(FinancePosition p, FinancePosition.Line line, DateTime from, DateTime to, bool detailed)
    {
        var today = Clock.Today;
        var c = new Column { From = from, To = to, Detailed = detailed, Opening = line.BalanceAt(from.AddDays(-1)), End = line.BalanceAt(to),
            NoStart = !p.HasBalance && from <= today, NoEnd = !p.HasBalance && to < today };
        var flows = line.Between(from, to).ToList();
        foreach (var f in flows)
        {
            if (f.CashGroup == FinancePosition.ExchangeDifference) { c.RateDifference += f.Amount; continue; }
            var income = FinancePosition.IsIncome(f);
            if (income) c.In += f.Amount; else c.Out -= f.Amount;
            Fin.Add(c.Groups, DisplayGroupOf(f), f.Amount);
            if (!income && f.Date > today) c.ToPay -= f.Amount;
        }
        c.SubscriptionPayments = flows.Count(f => f.CashGroup == Subscriptions);
        c.Subscribers = flows.Where(f => f.CashGroup == Subscriptions && f.Company.HasValue).Select(f => f.Company.Value).Distinct().Count();
        if (to >= today) c.Lowest = line.Lowest(from < today ? today : from, to);
        return c;
    }

    public static bool Weeks(string view) => (view ?? "").Trim().ToLowerInvariant() == "weeks";

    public static string TableTitle(string view) => Weeks(view) ? App.Translations.MsgOutMoneyByWeek : App.Translations.MsgOutMoneyByMonth;

    public static string WeeksLowestText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var weeks = WeekColumns(db, ctx, scenario).Where(c => c.Lowest.HasValue).ToList();
        if (weeks.Count == 0) return "";
        var low = weeks.Select(c => c.Lowest.Value).OrderBy(l => l.Balance).ThenBy(l => l.Day).First();
        return string.Format(App.Translations.MsgOutWeeksLowest, Date(weeks.Last().To), Money(low.Balance, CurrencyOf(db, ctx)), Date(low.Day));
    }

    private static List<DateTime> ChartMonths() => Enumerable.Range(0, 5).Select(i => Fin.ThisMonth.AddMonths(i)).ToList();

    public static List<string> ChartLabels() => ChartMonths().Select(m => MonthName(m) + (m.Year != Clock.Today.Year ? " " + m.Year : "")).ToList();

    public static List<decimal> ChartEnds(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, bool cautious)
    {
        var p = PositionOf(db, ctx, scenario);
        if (p == null) return new List<decimal>();
        var line = cautious ? p.Cautious : p.Expected;
        return ChartMonths().Select(m => Math.Round(line.BalanceAt(Fin.EndOf(m)))).ToList();
    }

    public static List<decimal> ChartMinimum(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var p = PositionOf(db, ctx, scenario);
        return p == null ? new List<decimal>() : ChartMonths().Select(m => Math.Round(p.MinimumOf(m))).ToList();
    }

    public static DateTime? OpenPreviousMonth(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return null;
        var tenant = Fin.Current(db, ctx);
        if (tenant == null) return null;
        var previous = Fin.ThisMonth.AddMonths(-1);
        var closed = Fin.SettingsOf(db, tenant)?.FinanceClosedThrough;
        return closed == null || Fin.MonthOf(closed.Value) < previous ? previous : (DateTime?)null;
    }

    public static bool CanCloseMonth(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.CanSee(db, ctx) && Access.Can(ctx, db, Permission.TenantManage) && Fin.Current(db, ctx) != null;

    public static string CloseMonthText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (OpenPreviousMonth(db, ctx) is not DateTime m || PositionOf(db, ctx) is not FinancePosition p) return "";
        var open = p.Expected.Between(DateTime.MinValue, DateTime.MaxValue).Where(f => f.Assumption && f.Entry.HasValue).ToList();
        var ids = open.Select(f => f.Entry.Value).ToList();
        var next = m.AddMonths(1);
        var old = Scope.OfTenant(db, Fin.Current(db, ctx), db.FinanceEntrySet).Where(e => ids.Contains(e.Id) && e.CashDate < next)
            .Select(e => new { e.Id, e.Name, e.CashDate }).ToList().OrderBy(e => e.CashDate).ToList();
        if (old.Count == 0) return "";
        var cur = CurrencyOf(db, ctx);
        return App.Translations.MsgOutCloseMonthItems + " " + string.Join("; ", old.Select(e =>
            FinanceForecast.RowName(e.Name) + " " + Date(e.CashDate.Value) + " " + Money(Math.Abs(open.Where(f => f.Entry == e.Id).Sum(f => f.Amount)), cur))) + ".";
    }

    public static string CloseMonthLabel(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        OpenPreviousMonth(db, ctx) is DateTime m ? string.Format(App.Translations.MsgOutCloseMonth, MonthWord(App.Translations.MsgOutMonthsLower, m)) : "";

    public static RedirectResult CloseMonth(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        Access.Require(ctx, db, Permission.TenantManage);
        var tenant = Fin.Current(db, ctx) ?? throw new BusinessException(App.Translations.MsgOutNoCompany);
        var settings = Fin.SettingsOf(db, tenant) ?? throw new BusinessException(App.Translations.MsgOutNoCompany);
        var previous = Fin.ThisMonth.AddMonths(-1);
        if (settings.FinanceClosedThrough == null || Fin.MonthOf(settings.FinanceClosedThrough.Value) < previous)
        {
            settings.FinanceClosedThrough = previous;
            db.SaveChanges();

            FinanceWatchers.Sync(db, tenant, FinanceWatchers.CloseMonth);
            db.SaveChanges();
        }
        return new RedirectResult(OutlookUrl, RedirectResult.Target.SameTab);
    }

    public const string OutlookUrl = "/app/finance-outlook";

    public static bool Stale(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return false;
        var tenant = Fin.Current(db, ctx);
        var at = tenant == null ? null : ScenarioOf(db, ctx, scenario)?.ComputedAt;
        return at != null && (DateTime.Now - at.Value).TotalHours > 24;
    }

    public static string StaleText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var at = ScenarioOf(db, ctx, scenario)?.ComputedAt;
        return at == null ? "" : string.Format(App.Translations.MsgOutStale, Fin.Date(at.Value) + " " + at.Value.ToString("H:mm", System.Globalization.CultureInfo.InvariantCulture));
    }

    public static bool CanAddItem(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.CanSee(db, ctx) && Access.CanWrite(ctx, db) && Fin.Current(db, ctx) != null;

    public static List<Column> WeekColumns(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) =>
        WeekColumns(db, ctx, scenario, null);

    public static List<Column> WeekColumns(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, string mode) =>
        FinanceQuery.Cached(db, "outlook:weeks:" + Fin.Current(db, ctx)?.Id + ":" + (IsCautious(mode) ? "c" : "r"), () =>
        {
            var p = PositionOf(db, ctx, scenario);
            if (p == null) return new List<Column>();
            var line = IsCautious(mode) ? p.Cautious : p.Expected;
            return line.Weekly(13).Select(b => { var c = ColumnOf(p, line, b.From, b.To, true); c.Week = true; return c; }).ToList();
        });

    private static readonly string[] CertainIncome = { "ISSUED_INVOICES" };
    private static readonly string[] ExpectedIncome = { "INVOICE_DRAFTS", "ORDERS", Subscriptions, PlannedRevenueGroup };
    private static readonly string[] Costs = { "SUPPLIER_INVOICES", "CONTRACTORS", "SALARIES", "RECURRING", "RUNNING_COSTS", "ONE_OFF", BankOtherGroup, FinancePosition.PaidPart, "VAT", "OTHER" };

    public const string TableStylesheet =
        ".fin{border-collapse:collapse;font-size:13px;width:100%;font-variant-numeric:tabular-nums;background:var(--jv-component-layout-surface-background);color:var(--jv-surface-primary-primaryText)}"
        + ".fin th,.fin td{padding:4px 10px;border-bottom:1px solid var(--jv-component-datagrid-row-borderColor);text-align:right;white-space:nowrap}"
        + ".fin th{color:var(--jv-surface-primary-secondaryText);font-weight:600;background:var(--jv-component-datagrid-header-background);font-size:12px;vertical-align:bottom}.fin th small{display:block;font-weight:400}"
        + ".fin td.l,.fin th.l{text-align:left;white-space:normal}.fin tr.sum td{font-weight:700;border-top:1px solid color-mix(in srgb,var(--jv-surface-primary-secondaryText) 40%,transparent)}"
        + ".fin tr.sec td{color:var(--jv-surface-primary-secondaryText);font-size:11.5px;font-weight:600;text-transform:uppercase;letter-spacing:.04em;padding-top:10px;background:var(--jv-component-layout-surface-background)}"
        + ".fin tr.sub td{color:var(--jv-surface-primary-secondaryText)}.fin td.i{padding-left:22px}.fin .neg{color:var(--jv-color-danger-darkest)}"
        + ".fin td.dim{color:color-mix(in srgb,var(--jv-surface-primary-secondaryText) 65%,var(--jv-component-layout-surface-background))}"
        + ".fin a{color:inherit;text-decoration:underline dotted;text-decoration-thickness:1px;text-underline-offset:3px}"
        + ".fin a:hover,.fin a:focus-visible{text-decoration-style:solid}"
        + ".fin .q{background:color-mix(in srgb,var(--jv-color-primary-lightest) 60%,var(--jv-component-layout-surface-background))}.fin th.q{background:var(--jv-color-primary-lightest);color:var(--jv-color-primary-darkest)}"
        + ".fin .rg{display:block;font-size:11px;color:var(--jv-surface-primary-secondaryText);font-weight:400}"
        + ".fin .cnt{color:var(--jv-surface-primary-secondaryText);font-weight:400}"
        + ".finwrap{overflow-x:auto;max-width:100%;border:1px solid var(--jv-component-card-borderColor);border-radius:12px;background:var(--jv-component-layout-surface-background);scroll-padding-inline-start:190px}"

        + ".fin th.cur{scroll-initial-target:nearest;scroll-snap-align:start}"
        + ".finwrap .fin td:first-child,.finwrap .fin th:first-child{position:sticky;left:0;z-index:1;background:var(--jv-component-layout-surface-background);min-width:118px;max-width:190px;box-shadow:1px 0 0 var(--jv-component-datagrid-row-borderColor)}"
        + ".finwrap .fin th:first-child{background:var(--jv-component-datagrid-header-background)}"
        + "@media (max-width:640px){.fin{font-size:12px}.fin th,.fin td{padding:4px 5px}.fin th small{font-size:10.5px}.fin td.i{padding-left:10px}"
        + ".finwrap .fin td:first-child,.finwrap .fin th:first-child{min-width:96px;max-width:96px}.finwrap{scroll-padding-inline-start:96px}}";

    public static string GridHref(DateTime month, string group, string slice = "") => Fin.Relative(App.Urls.Pages.FinanceCashItems.GenerateModal(new FinanceCashItemsModel
    {
        Month = month.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(slice) ? "" : ":" + slice),
        Group = string.IsNullOrEmpty(group) ? null : group,
    }));

    public static string TableHtml(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario, string view = null, string mode = null)
    {
        var cols = Weeks(view) ? WeekColumns(db, ctx, scenario, mode) : Columns(db, ctx, scenario, mode);
        if (cols.Count == 0) return "";
        var cur = CurrencyOf(db, ctx);
        var today = Clock.Today;
        string GroupName(string code) => FinanceDues.GroupName(code);
        string Q(Column c) => c.Question ? "q" : "";
        var sb = new StringBuilder("<div class=\"finwrap\"><table class=\"fin\"><thead><tr><th class=\"l\"></th>");
        foreach (var c in cols)
        {
            if (c.Week) { sb.Append($"<th>{Fin.H(Day(c.From) + "–" + Day(c.To))}</th>"); continue; }
            var head = MonthName(c.From) + (c.From.Year != today.Year ? " " + c.From.Year : "");
            var sub = c.Previous ? App.Translations.MsgOutColPrevious
                : c.CurrentPast ? App.Translations.MsgOutColCurrentPast
                : c.Current ? App.Translations.MsgOutColCurrentRest
                : "";
            if (c.Bank) sub = string.Format(App.Translations.MsgOutColBankTo, sub, Day(c.BankTo));
            sb.Append($"<th class=\"{Q(c)}{(c.Current ? " cur" : "")}\">{Fin.H(head)}<small>{Fin.H(sub)}</small></th>");
        }
        sb.Append("</tr></thead><tbody>");
        void Row(string label, Func<Column, string> cell, string cls = "", string labelCls = "l")
        {
            sb.Append($"<tr class=\"{cls}\"><td class=\"{labelCls}\">{Fin.H(label)}</td>");
            foreach (var c in cols) sb.Append(cell(c));
            sb.Append("</tr>");
        }
        void Section(string label) =>
            sb.Append($"<tr class=\"sec\"><td class=\"l\">{Fin.H(label)}</td>").Append(string.Concat(cols.Select(c => $"<td class=\"{Q(c)}\"></td>"))).Append("</tr>");
        string Plain(decimal v, Column c, bool colour = true) => $"<td class=\"{(colour && v < 0m ? "neg " : "")}{Q(c)}\">{(v == 0m ? "–" : Fin.H(N(v)))}</td>";
        string Linked(decimal v, Column c, string group, string extra = "")
        {
            if (v == 0m && extra.Length == 0) return $"<td class=\"dim {Q(c)}\">–</td>";

            if (c.Week) return Plain(v, c);
            var slice = c.CurrentPast ? "past" : c.Current ? "rest" : "";
            var name = $"{GroupName(group)}, {MonthName(c.From)} {c.From.Year}: {N(v)} {Fin.CurrencyText(cur)}";
            return $"<td class=\"{(v < 0m ? "neg " : "")}{Q(c)}\"><a href=\"{Fin.H(GridHref(c.From, group, slice))}\" aria-label=\"{Fin.H(name)}\">{Fin.H(N(v))}</a>{extra}</td>";
        }
        bool Any(string g) => cols.Any(c => c.Detailed && c.Groups.TryGetValue(g, out var v) && v != 0m);
        string G(Column c, string g)
        {
            if (!c.Detailed) return $"<td class=\"dim {Q(c)}\"></td>";
            var v = Fin.Get(c.Groups, g);

            if ((g == "VAT" && !c.Bank) || g == FinancePosition.PaidPart) return v == 0m ? $"<td class=\"dim {Q(c)}\">–</td>" : Plain(v, c);
            var extra = g == Subscriptions && c.Subscribers > 0 ? $" <span class=\"rg\">{Fin.H(string.Format(App.Translations.MsgOutCustomers, c.SubscriptionPayments, c.Subscribers))}</span>" : "";
            return Linked(v, c, g, v == 0m ? "" : extra);
        }
        Row(App.Translations.MsgOutRowOpening, c => c.NoStart ? $"<td class=\"dim {Q(c)}\">–</td>" : $"<td class=\"{Q(c)}\">{Fin.H(N(c.Opening))}</td>", "sub");
        if (CertainIncome.Any(Any)) { Section(App.Translations.MsgOutSecCertain); foreach (var g in CertainIncome.Where(Any)) Row(GroupName(g), c => G(c, g), "", "l i"); }
        if (ExpectedIncome.Any(Any)) { Section(App.Translations.MsgOutSecExpected); foreach (var g in ExpectedIncome.Where(Any)) Row(GroupName(g), c => G(c, g), "", "l i"); }
        Row(App.Translations.MsgOutRowIn, c => Plain(c.In, c, false), "sum");
        Section(App.Translations.MsgOutSecCosts);
        foreach (var g in Costs.Where(Any)) Row(GroupName(g), c => G(c, g), "", "l i");
        Row(App.Translations.MsgOutRowOut, c => Plain(-c.Out, c), "sum");
        string Whole(decimal v, Column c) => Math.Round(v) == 0m ? $"<td class=\"dim {Q(c)}\">–</td>" : Plain(v, c);
        if (cols.Any(c => Math.Round(c.Transfers) != 0m)) Row(App.Translations.MsgOutRowTransfers, c => Math.Round(c.Transfers) == 0m ? Whole(0m, c) : Linked(c.Transfers, c, TransfersGroup));
        if (cols.Any(c => Math.Round(c.Unexplained) != 0m)) Row(App.Translations.MsgOutRowUnexplained, c => Whole(c.Unexplained, c));

        if (cols.Any(c => Math.Round(c.RateDifference) != 0m))
        {
            sb.Append($"<tr><td class=\"l\">{Fin.H(App.Translations.MsgOutRowRateDifference)} <span class=\"rg\">{Fin.H(App.Translations.MsgOutRowRateDifferenceNote)}</span></td>");
            foreach (var c in cols) sb.Append(Math.Round(c.RateDifference) == 0m ? $"<td class=\"dim {Q(c)}\">–</td>" : Plain(c.RateDifference, c));
            sb.Append("</tr>");
        }
        Row(App.Translations.MsgOutRowEnd, c => c.NoEnd ? $"<td class=\"dim {Q(c)}\">–</td>" : $"<td class=\"{(c.End < 0m ? "neg " : "")}{Q(c)}\"><b>{Fin.H(N(c.End))}</b></td>", "sum");
        Row(App.Translations.MsgOutLowest, c => c.Lowest is (DateTime, decimal) low
            ? $"<td class=\"{(low.Balance < 0m ? "neg " : "")}{Q(c)}\">{Fin.H(N(low.Balance))} <span class=\"rg\">{Fin.H(Day(low.Day))}</span></td>"
            : $"<td class=\"dim {Q(c)}\">–</td>");
        if (cols.Any(c => c.Bank))
            Row(App.Translations.MsgOutRowAgainstDocuments, c => c.Bank ? Whole(c.AgainstDocuments, c) : $"<td class=\"{Q(c)}\"></td>", "sub");
        if (cols.Any(c => c.Current && c.ToPay > 0m))
            Row(App.Translations.MsgOutRowToPay, c => c.Current ? Plain(-c.ToPay, c) : $"<td class=\"{Q(c)}\"></td>", "sub");
        return sb.Append("</tbody></table></div>").ToString();
    }

    public static bool HasAtRiskOverdue(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) => (AnswerOf(db, ctx, scenario)?.AtRiskOverdueCount ?? 0) > 0;

    public static string AtRiskOverdueText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        return a == null || a.AtRiskOverdueCount == 0 ? "" : string.Format(App.Translations.MsgOutAtRiskOverdue, Money(a.AtRiskOverdue, CurrencyOf(db, ctx)), a.AtRiskOverdueCount);
    }

    public static bool HasOldOrders(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario) => AnswerOf(db, ctx, scenario)?.OldOrders.Count > 0;

    public static string OldOrdersText(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        return a == null ? "" : string.Format(App.Translations.MsgOutOldOrders, a.OldOrders.Count, Money(a.OldOrdersAmount, CurrencyOf(db, ctx)), Fin.Date(FinanceForecast.OrderBoundary));
    }

    public static IQueryable<SalesOrder> OldOrders(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var a = AnswerOf(db, ctx, scenario);
        var tenant = Fin.Current(db, ctx);
        if (a == null || tenant == null) return db.SalesOrderSet.Where(o => false);
        var ids = a.OldOrders;
        return Scope.OfTenant(db, tenant, db.SalesOrderSet).Where(o => ids.Contains(o.Id));
    }
}
