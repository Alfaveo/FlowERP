namespace FlowERP;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public static class FinanceCashAdvisor
{
    public const string Invoice = "INVOICE", Collect = "COLLECT", Postpone = "POSTPONE";

    public static readonly TimeSpan AskLimit = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan FailedKept = TimeSpan.FromMinutes(2);

    public const string Operation = "outlook-advisor";

    public sealed class Step
    {
        public string Kind = "", Verb = "", Label = "", Effect = "", Href = "";
        public decimal Amount;
        public DateTime Day;

        public string Reason => Verb + ": " + Label + (Effect.Length > 0 ? " (" + Effect + ")" : "");
    }

    private sealed class Advice
    {
        public bool Applies;
        public FinanceAnswer Answer;
        public readonly List<Step> Steps = new List<Step>();
        public string Changes = "";
        public string Why;
    }

    public static List<Step> Steps(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var advice = AdviceOf(db, ctx);
        return advice.Applies ? advice.Steps.ToList() : new List<Step>();
    }

    public static bool Shows(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        var advice = AdviceOf(db, ctx);
        return advice.Applies && (advice.Steps.Count > 0 || advice.Changes.Length > 0);
    }

    public const string Stylesheet = FinanceOutlook.Stylesheet
        + ".helps .why{margin:0 0 6px;font-size:13.5px;max-width:80ch}"
        + ".helps .chg{margin:0 0 6px;font-size:12.5px;color:var(--jv-surface-primary-secondaryText)}";

    public static string Html(AppDatabase db, IBusinessContext<UserProfile> ctx, string scenario)
    {
        if (!Shows(db, ctx, scenario)) return "";
        var advice = AdviceOf(db, ctx);
        var why = WhyOf(db, ctx, advice);
        var sb = new StringBuilder($"<div class=\"helps adv\"><h4>{Fin.H(App.Translations.MsgOutAdvTitle)}</h4>");
        if (!string.IsNullOrEmpty(why)) sb.Append($"<p class=\"why\">{Fin.H(why)}</p>");
        if (advice.Changes.Length > 0) sb.Append($"<p class=\"chg\">{Fin.H(advice.Changes)}</p>");
        sb.Append("<ol>");
        foreach (var s in advice.Steps)
        {
            var money = FinanceOutlook.MoneyText(db, ctx, s.Amount);
            sb.Append($"<li class=\"{Fin.H(s.Kind)}\"><span class=\"vb\">{Fin.H(s.Verb)}</span><a href=\"{Fin.H(s.Href)}\" aria-label=\"{Fin.H($"{s.Verb}: {s.Label}, {money}")}\">{Fin.H(s.Label)}</a>")
              .Append($"<span class=\"am\">{Fin.H(money)}</span><span class=\"ef\">{Fin.H(s.Effect)}</span></li>");
        }
        return sb.Append("</ol></div>").ToString();
    }

    private static Advice AdviceOf(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "advisor:" + Fin.Current(db, ctx)?.Id, () =>
        {
            try
            {

                return Advisors.IsOn(Fin.Current(db, ctx), Advisors.Cash) ? Build(db, ctx) : new Advice();
            }
            catch (Exception ex)
            {
                App.Log.Warning($"[Outlook] the cash advisor could not be built: {ex.Message}");
                return new Advice();
            }
        });

    private static readonly string[] InvoiceGroups = { "ORDERS", "INVOICE_DRAFTS", FinanceOutlook.Subscriptions };
    private static readonly string[] PostponeGroups = { "SUPPLIER_INVOICES", "ONE_OFF", "RUNNING_COSTS", "RECURRING" };

    private static readonly string[] PersonGroups = { "SALARIES", "CONTRACTORS" };

    private sealed class Row
    {
        public Guid Id;
        public DateTime? CashDate;
        public Guid? Order, Draft, Subscription, Incoming, Item;
        public bool Hire;
        public string Category, OrderNumber, DraftNumber, SubscriptionName, Key;
    }

    private static Advice Build(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var advice = new Advice();
        var a = FinanceOutlook.AnswerOf(db, ctx);
        var p = FinanceOutlook.PositionOf(db, ctx);
        var tenant = Fin.Current(db, ctx);
        if (a == null || p == null || tenant == null || a.Verdict == FinanceAnswer.UNKNOWN) return advice;
        var stamp = FinanceChanges.Stamp(db, ctx);

        var worse = stamp != null && Clock.IsThisMonth(stamp.Value.At) && Math.Round(a.End) < Math.Round(stamp.Value.End);
        if (a.Verdict != FinanceAnswer.TIGHT && a.Verdict != FinanceAnswer.NO && !worse) return advice;
        advice.Applies = true;
        advice.Answer = a;

        var flows = p.Expected.Between(a.From, a.HorizonTo).Where(f => f.Entry.HasValue).ToList();
        var ids = flows.Select(f => f.Entry.Value).Distinct().ToList();
        var rows = Scope.OfTenant(db, tenant, db.FinanceEntrySet).Where(e => ids.Contains(e.Id))
            .Select(e => new Row
            {
                Id = e.Id,
                CashDate = e.CashDate,
                Order = e.SalesOrder == null ? (Guid?)null : e.SalesOrder.Id,
                OrderNumber = e.SalesOrder == null ? null : e.SalesOrder.Number,
                Draft = e.OutgoingInvoice == null ? (Guid?)null : e.OutgoingInvoice.Id,
                DraftNumber = e.OutgoingInvoice == null ? null : e.OutgoingInvoice.Number,
                Subscription = e.Subscription == null ? (Guid?)null : e.Subscription.Id,
                SubscriptionName = e.Subscription == null ? null : e.Subscription.Name,
                Incoming = e.IncomingInvoice == null ? (Guid?)null : e.IncomingInvoice.Id,
                Item = e.PlanItem == null ? (Guid?)null : e.PlanItem.Id,
                Hire = e.PlanItem != null && e.PlanItem.Method == FinanceMethod.HIRE,
                Category = e.CostCategory == null ? null : e.CostCategory.Name,
                Key = e.SourceKey,
            }).ToList().ToDictionary(r => r.Id);

        AddInvoice(db, tenant, a, flows, rows, advice.Steps);
        AddCollect(db, tenant, a, p, advice.Steps);
        AddPostpone(a, flows, rows, advice.Steps);
        advice.Changes = stamp != null ? ChangedText(db, ctx, stamp.Value.At, flows, rows) : PlanText(db, ctx, tenant, a, flows);
        return advice;
    }

    private static void AddInvoice(AppDatabase db, Tenant tenant, FinanceAnswer a, List<FinancePosition.Flow> flows, Dictionary<Guid, Row> rows, List<Step> steps)
    {
        var agreed = AgreedLines(db, rows.Values);
        var best = flows.Where(f => f.Amount > 0m && InvoiceGroups.Contains(f.CashGroup) && rows.ContainsKey(f.Entry.Value))
            .Select(f => (Flow: f, Row: rows[f.Entry.Value]))
            .Where(x => !(x.Flow.CashGroup == "ORDERS" && LineOf(x.Row.Key) is Guid line && agreed.Contains(line)))
            .Where(x => x.Flow.CashGroup == "ORDERS" ? x.Row.Order.HasValue : x.Flow.CashGroup == "INVOICE_DRAFTS" ? x.Row.Draft.HasValue : x.Row.Subscription.HasValue)
            .GroupBy(x => (x.Flow.CashGroup, Key: x.Row.Order ?? x.Row.Draft ?? x.Row.Subscription.Value))
            .Select(g => new { g.Key.CashGroup, g.Key.Key, First = g.First(), Amount = g.Sum(x => x.Flow.Amount), Day = g.Min(x => x.Flow.Date) })
            .OrderByDescending(x => x.Amount).ThenBy(x => x.Day).FirstOrDefault();
        if (best == null) return;
        var t = App.Translations;
        var company = CompanyName(db, tenant, best.First.Flow.Company);
        string verb, label, href;
        switch (best.CashGroup)
        {
            case "ORDERS":
                verb = t.MsgOutAdvInvoiceOrder;
                label = Join(best.First.Row.OrderNumber, company);
                href = App.Urls.Pages.Sales_Order_detail.Generate(best.Key);
                break;
            case "INVOICE_DRAFTS":
                verb = t.MsgOutHelpDraft;
                label = Join(best.First.Row.DraftNumber, company);
                href = App.Urls.Pages.Outgoing_Invoice_detail.Generate(best.Key);
                break;
            default:
                verb = t.MsgOutAdvInvoiceEarlier;
                label = Join(best.First.Row.SubscriptionName, company);
                href = App.Urls.Pages.Sales_Subscription_detail.Generate(best.Key);
                break;
        }
        steps.Add(new Step
        {
            Kind = Invoice, Verb = verb, Label = label.Length > 0 ? label : best.First.Flow.Label, Amount = best.Amount, Day = best.Day,
            Href = Fin.Relative(href), Effect = string.Format(t.MsgOutAdvInvoiceEffect, Fin.Day(best.Day)),
        });
    }

    private static HashSet<Guid> AgreedLines(AppDatabase db, IEnumerable<Row> rows)
    {
        var lines = rows.Select(r => LineOf(r.Key)).Where(l => l.HasValue).Select(l => l.Value).Distinct().ToList();
        if (lines.Count == 0) return new HashSet<Guid>();
        var today = Clock.Today;
        return db.SalesOrderItemSet.Where(l => lines.Contains(l.Id) && l.NextBilling != null && l.NextBilling > today)
            .Select(l => l.Id).ToList().ToHashSet();
    }

    private static Guid? LineOf(string key)
    {
        var parts = (key ?? "").Split(':');
        return parts.Length >= 2 && parts[0] == "ord" && Guid.TryParse(parts[1], out var id) ? id : (Guid?)null;
    }

    private static void AddCollect(AppDatabase db, Tenant tenant, FinanceAnswer a, FinancePosition p, List<Step> steps)
    {
        var best = p.Owed.Where(r => r.Company.HasValue && r.Due < a.From && r.Amount > 0m)
            .GroupBy(r => r.Company.Value)
            .Select(g => new { Company = g.Key, Amount = g.Sum(r => r.Amount), Count = g.Select(r => r.Invoice).Distinct().Count(), Day = g.Min(r => r.Day) })
            .OrderByDescending(x => x.Amount).FirstOrDefault();
        if (best == null) return;
        var t = App.Translations;
        steps.Add(new Step
        {
            Kind = Collect, Verb = t.MsgOutHelpRemind, Amount = best.Amount, Day = best.Day,
            Label = Join(CompanyName(db, tenant, best.Company), string.Format(t.MsgOutHelpOverdue, best.Count)),
            Href = Fin.Relative(App.Urls.Pages.Company_detail.Generate(best.Company)), Effect = t.MsgOutHelpRemindEffect,
        });
    }

    private static void AddPostpone(FinanceAnswer a, List<FinancePosition.Flow> flows, Dictionary<Guid, Row> rows, List<Step> steps)
    {
        var best = flows.Where(f => f.Amount < 0m && PostponeGroups.Contains(f.CashGroup) && rows.ContainsKey(f.Entry.Value))
            .Select(f => (Flow: f, Row: rows[f.Entry.Value]))
            .Where(x => !x.Row.Hire
                && (x.Flow.CashGroup == "SUPPLIER_INVOICES"
                    ? x.Row.Incoming.HasValue && x.Row.CashDate.HasValue && x.Row.CashDate.Value.Date >= a.From
                    : x.Row.Item.HasValue))
            .GroupBy(x => x.Row.Id)
            .Select(g => new { g.First().Flow, g.First().Row, Amount = -g.Sum(x => x.Flow.Amount), Day = g.Min(x => x.Flow.Date) })
            .OrderByDescending(x => x.Amount).ThenBy(x => x.Day).FirstOrDefault();
        if (best == null) return;
        var supplier = best.Flow.CashGroup == "SUPPLIER_INVOICES";
        steps.Add(new Step
        {
            Kind = Postpone, Verb = App.Translations.MsgOutHelpPostpone, Amount = best.Amount, Day = best.Day,
            Label = best.Flow.CashGroup == "RECURRING" ? best.Row.Category ?? App.Translations.MsgFinNotClassified : best.Flow.Label,
            Href = Fin.Relative(supplier ? App.Urls.Pages.Incoming_Invoice_detail.Generate(best.Row.Incoming.Value) : App.Urls.Pages.Finance_Item_detail.Generate(best.Row.Item.Value)),
            Effect = string.Format(App.Translations.MsgOutHelpPostponeEffect, Fin.Day(best.Day)),
        });
    }

    private static string ChangedText(AppDatabase db, IBusinessContext<UserProfile> ctx, DateTime at, List<FinancePosition.Flow> flows, Dictionary<Guid, Row> rows)
    {
        var changed = new HashSet<Guid>(FinanceChanges.ChangedIds(db, ctx));
        var items = flows.Where(f => changed.Contains(f.Entry.Value) && !PersonGroups.Contains(f.CashGroup) && rows.ContainsKey(f.Entry.Value)
                && !rows[f.Entry.Value].Hire)
            .GroupBy(f => f.Entry.Value)
            .Select(g => new { Amount = g.Sum(f => f.Amount), First = g.First(), Row = rows[g.Key] })
            .Where(x => Math.Round(x.Amount) != 0m)
            .OrderByDescending(x => Math.Abs(x.Amount)).Take(3)
            .Select(x => (x.First.CashGroup == "RECURRING" ? x.Row.Category ?? App.Translations.MsgFinNotClassified : x.First.Label) + " " + Signed(db, ctx, x.Amount))
            .ToList();
        if (items.Count == 0) return "";
        var when = Fin.Date(at) + " " + at.ToString("H:mm", CultureInfo.InvariantCulture);
        return string.Format(App.Translations.MsgOutAdvChangedSince, when, string.Join("; ", items));
    }

    private static string PlanText(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, FinanceAnswer a, List<FinancePosition.Flow> flows)
    {
        var budget = FinanceQuery.BudgetScenario(db, tenant);
        if (budget == null) return "";
        var plan = FinanceQuery.Cached(db, "advisor:plan:" + tenant.Id + ":" + budget.Id, () => FinancePosition.Of(db, tenant, budget, a.HorizonTo));
        if (plan == null) return "";
        var now = p(flows);
        var then = p(plan.Expected.Between(a.From, a.HorizonTo).Where(f => f.Entry.HasValue));
        var items = now.Keys.Union(then.Keys)
            .Select(g => (Group: g, Diff: (now.TryGetValue(g, out var n) ? n : 0m) - (then.TryGetValue(g, out var b) ? b : 0m)))
            .Where(x => Math.Round(x.Diff) != 0m)
            .OrderByDescending(x => Math.Abs(x.Diff)).Take(3)
            .Select(x => FinanceDues.GroupName(x.Group) + " " + Signed(db, ctx, x.Diff))
            .ToList();
        return items.Count == 0 ? "" : string.Format(App.Translations.MsgOutAdvChangedPlan, string.Join("; ", items));

        static Dictionary<string, decimal> p(IEnumerable<FinancePosition.Flow> list) =>
            list.GroupBy(f => f.CashGroup ?? "").ToDictionary(g => g.Key, g => g.Sum(f => f.Amount));
    }

    private static string Signed(AppDatabase db, IBusinessContext<UserProfile> ctx, decimal v) =>
        (Math.Round(v) > 0m ? "+" : "") + FinanceOutlook.MoneyText(db, ctx, v);

    private static string Join(string a, string b) => ((a ?? "").Trim() + " " + (b ?? "").Trim()).Trim();

    private static string CompanyName(AppDatabase db, Tenant tenant, Guid? id) =>
        id.HasValue ? Scope.OfTenant(db, tenant, db.CompanySet).Where(c => c.Id == id.Value).Select(c => c.Name).FirstOrDefault() ?? "" : "";

    private const string SystemPrompt =
        "You explain to a small company's owner, in a business application, why the given steps help the company's cash "
        + "next month. You get the outlook's answer, what changed and the steps as JSON. Write one or two short sentences, "
        + "in the language of the facts. Use only numbers, amounts, dates and names written in the facts; add no number, "
        + "no link, no e-mail address and no greeting. Answer only with JSON: {\"sentences\": [\"...\"]}.";

    private sealed class Asked
    {
        public DateTime At;
        public Lazy<string> Why;
    }

    private static readonly ConcurrentDictionary<string, Asked> Whys = new ConcurrentDictionary<string, Asked>();

    private static long asks;

    private static string WhyOf(AppDatabase db, IBusinessContext<UserProfile> ctx, Advice advice)
    {
        if (advice.Why != null) return advice.Why;
        advice.Why = "";
        var tenant = Fin.Current(db, ctx);
        using var aiScope = AiGateway.Scope(db, tenant);
        if (tenant == null || advice.Answer == null || advice.Steps.Count == 0 || !MayAsk()) return advice.Why;
        var facts = new Dictionary<string, object>
        {
            ["question"] = FinanceOutlook.QuestionText(db, ctx),
            ["answer"] = FinanceOutlook.VerdictText(db, ctx),
            ["reason"] = FinanceOutlook.ReasonText(db, ctx),
            ["changes"] = advice.Changes,
            ["steps"] = advice.Steps.Select(s => s.Reason + ", " + FinanceOutlook.MoneyText(db, ctx, s.Amount)).ToArray(),
        };
        var day = Clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var prefix = tenant.Id + "|";
        var key = prefix + day + "|" + TodayBrief.Fingerprint(new string[0], facts);
        if (Whys.TryGetValue(key, out var old) && old.Why.IsValueCreated && old.Why.Value == null && DateTime.UtcNow - old.At > FailedKept)
            Whys.TryRemove(key, out _);
        if (!Whys.ContainsKey(key))
            foreach (var k in Whys.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) || !k.Contains("|" + day + "|")).ToList())
                Whys.TryRemove(k, out _);
        var asked = Whys.GetOrAdd(key, _ => new Asked { At = DateTime.UtcNow, Why = new Lazy<string>(() => Ask(facts), LazyThreadSafetyMode.ExecutionAndPublication) });
        advice.Why = asked.Why.Value ?? "";
        return advice.Why;
    }

    private static bool MayAsk()
    {
        try
        {
            if (!AiGateway.IsConfigured) return false;
            if (Outbound.TestMode) return Uri.TryCreate(AiGateway.BaseUrl, UriKind.Absolute, out var uri) && uri.IsLoopback;
            return true;
        }
        catch (Exception) { return false; }
    }

    private static readonly JsonSerializerOptions PromptJson = new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Ask(Dictionary<string, object> facts)
    {
        var n = Interlocked.Increment(ref asks);
        var prompt = JsonSerializer.Serialize(facts, PromptJson);
        var cts = new CancellationTokenSource(AskLimit);
        try
        {
            var call = Task.Run(() => AiGateway.Chat(SystemPrompt, prompt, Operation, json: true, maxTokens: 1000, ct: cts.Token));
            call.ContinueWith(c => { _ = c.Exception; cts.Dispose(); }, TaskScheduler.Default);
            if (!call.Wait(AskLimit))
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                App.Log.Info($"[Outlook] advisor ask {n}: the gateway took more than {AskLimit.TotalSeconds:0} s, no sentence");
                return null;
            }
            var why = Accept(call.Result, prompt, out var reason);
            App.Log.Info(why == null ? $"[Outlook] advisor ask {n}: the answer was thrown away ({reason})" : $"[Outlook] advisor ask {n}: the gateway's sentence");
            return why;
        }
        catch (Exception ex)
        {
            var inner = ex is AggregateException ag && ag.InnerException != null ? ag.InnerException : ex;
            App.Log.Info($"[Outlook] advisor ask {n}: the gateway failed ({inner.GetType().Name}: {inner.Message}), no sentence");
            return null;
        }
    }

    private static readonly string[] LinkMarks = { "@", "http", "www.", "://" };

    public static string Accept(string answer, string factsText, out string why)
    {
        why = "";
        List<string> sentences;
        try
        {
            using var doc = JsonDocument.Parse(AiGateway.StripFence(answer));
            if (!doc.RootElement.TryGetProperty("sentences", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                why = "no sentences";
                return null;
            }
            sentences = list.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? (e.GetString() ?? "").Trim() : "").ToList();
        }
        catch (JsonException)
        {
            why = "not JSON";
            return null;
        }
        if (sentences.Count < 1 || sentences.Count > 2 || sentences.Any(s => s.Length == 0 || s.Length > 400 || s.Contains('\n')))
        {
            why = $"{sentences.Count} sentences, or an empty, overlong or broken one";
            return null;
        }
        var text = string.Join(" ", sentences);
        if (LinkMarks.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase)))
        {
            why = "an e-mail address or a link";
            return null;
        }
        var known = new HashSet<string>(TodayBrief.Numbers(factsText));
        var unknown = TodayBrief.Numbers(text).Where(x => !known.Contains(x)).ToList();
        if (unknown.Count > 0)
        {
            why = $"numbers the facts do not have [{string.Join(", ", unknown)}]";
            return null;
        }
        return text;
    }
}
