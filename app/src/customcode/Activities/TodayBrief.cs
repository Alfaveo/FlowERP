namespace FlowERP;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

public static class TodayBrief
{

    public static readonly TimeSpan AskLimit = TimeSpan.FromSeconds(3);

    public const string Operation = "today-brief";

    public const string Money = "MONEY", Decide = "DECIDE", Happened = "HAPPENED";

    public const int DecideMax = 3;

    private const int CandidatesPerGroup = 60;

    public sealed class Point
    {
        public string Kind = "", Text = "", Url = "", LinkLabel = "";
    }

    private sealed class Brief
    {
        public readonly List<Point> Points = new List<Point>();
        public readonly Dictionary<string, object> Facts = new Dictionary<string, object>();
        public string Why = "";
    }

    private static readonly ConditionalWeakTable<AppDatabase, Brief> Requests = new ConditionalWeakTable<AppDatabase, Brief>();

    public static bool Shown(AppDatabase db, IBusinessContext<UserProfile> ctx) => Of(db, ctx).Points.Count > 0;

    public static bool Has(AppDatabase db, IBusinessContext<UserProfile> ctx, string kind) => PointOf(db, ctx, kind) != null;

    public static string Text(AppDatabase db, IBusinessContext<UserProfile> ctx, string kind) => PointOf(db, ctx, kind)?.Text ?? "";

    public static string Url(AppDatabase db, IBusinessContext<UserProfile> ctx, string kind) => PointOf(db, ctx, kind)?.Url ?? "";

    public static string LinkLabel(AppDatabase db, IBusinessContext<UserProfile> ctx, string kind) => PointOf(db, ctx, kind)?.LinkLabel ?? "";

    public static string Why(AppDatabase db, IBusinessContext<UserProfile> ctx) => Of(db, ctx).Why;

    private static Point PointOf(AppDatabase db, IBusinessContext<UserProfile> ctx, string kind) => Of(db, ctx).Points.FirstOrDefault(p => p.Kind == kind);

    private static Brief Of(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (Requests.TryGetValue(db, out var kept))
            return kept;
        Brief brief;
        try
        {
            brief = Build(db, ctx);
            AddWhy(db, ctx, brief);
        }
        catch (Exception ex)
        {
            App.Log.Warning($"[Today] the brief could not be built: {ex.Message}");
            brief = new Brief();
        }
        Requests.AddOrUpdate(db, brief);
        return brief;
    }

    private static Brief Build(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var brief = new Brief();
        var tenant = TenantContext.Current(db, ctx);
        var user = TenantContext.UserOf(ctx);
        if (tenant == null || user == null)
            return brief;
        foreach (var point in new[] { MoneyPoint(db, ctx, tenant), DecidePoint(db, ctx), HappenedPoint(db, ctx) })
            if (point != null)
                brief.Points.Add(point);
        if (brief.Points.Count == 0)
            return brief;
        brief.Facts["company"] = tenant.Name ?? "";
        brief.Facts["day"] = Clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        brief.Facts["points"] = brief.Points.Select(p => p.Text).ToArray();
        return brief;
    }

    private static Point MoneyPoint(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        if (!TodayList.ShowsNumbers(db, ctx))
            return null;
        var answer = FinanceOutlook.AnswerOf(db, ctx);
        if (answer == null)
            return null;
        var t = App.Translations;
        var question = FinanceOutlook.QuestionText(db, ctx);
        var verdict = FinanceOutlook.VerdictText(db, ctx);
        var outlook = "/app/finance-outlook";
        if (answer.Verdict == FinanceAnswer.UNKNOWN)
        {
            var reason = (FinanceOutlook.ReasonText(db, ctx) ?? "").Trim().TrimEnd('.');
            return new Point { Kind = Money, Text = string.Format(t.TodayBriefMoneyUnknown, question, verdict, reason), Url = outlook, LinkLabel = t.TodayBriefOpenOutlook };
        }
        var costs = Access.CanIn(ctx, db, Permission.CostsView, tenant);
        var step = FinanceCashAdvisor.Steps(db, ctx)
            .Where(s => costs || s.Kind != FinanceCashAdvisor.Postpone)
            .OrderByDescending(s => s.Amount)
            .FirstOrDefault();
        if (answer.Verdict != FinanceAnswer.TIGHT && answer.Verdict != FinanceAnswer.NO && step == null)
            return null;
        var text = string.Format(t.TodayBriefMoney, question, verdict);
        if (step == null)
            return new Point { Kind = Money, Text = text, Url = outlook, LinkLabel = t.TodayBriefOpenOutlook };
        text = text.TrimEnd() + " " + string.Format(t.TodayBriefMoneyHelps, step.Reason, FinanceOutlook.MoneyText(db, ctx, step.Amount)).TrimStart();
        return new Point { Kind = Money, Text = text, Url = string.IsNullOrEmpty(step.Href) ? outlook : step.Href, LinkLabel = string.IsNullOrEmpty(step.Href) ? t.TodayBriefOpenOutlook : step.Verb };
    }

    private static Point DecidePoint(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tasks = TodayList.Tasks(db.ActivitySet, db, ctx);
        var candidates = new List<Activity>();
        candidates.AddRange(TodayList.InGridOrder(TodayList.ByGroup(tasks, TodayList.GroupOverdue)).Take(CandidatesPerGroup).ToList());
        candidates.AddRange(TodayList.InGridOrder(TodayList.ByGroup(tasks, TodayList.GroupToday)).Take(CandidatesPerGroup).ToList());
        candidates.AddRange(tasks.Where(a => a.AiSuggestion != null && a.AiSuggestion != "").OrderBy(a => a.DueDate).Take(CandidatesPerGroup).ToList());
        var chosen = candidates
            .GroupBy(a => a.Id).Select(g => g.First())
            .Select(a => new { Task = a, Money = MoneyOf(db, a) })
            .OrderByDescending(x => x.Money ?? 0m)
            .ThenBy(x => x.Task.DueDate ?? DateTime.MaxValue)
            .ThenBy(x => x.Task.Id)
            .Take(DecideMax)
            .Select(x => x.Task)
            .ToList();
        if (chosen.Count == 0)
            return null;
        var t = App.Translations;
        var tenants = TodayList.ShowsTenants(db, ctx);
        var items = chosen.Select(a => ItemOf(db, a, tenants)).ToList();
        return new Point
        {
            Kind = Decide,
            Text = string.Format(t.TodayBriefDecide, string.Join("; ", items)),
            Url = "/app/activity-detail/" + chosen[0].Id,
            LinkLabel = t.TodayBriefOpenTask,
        };
    }

    private static decimal? MoneyOf(AppDatabase db, Activity a)
    {
        if (AiSuggestions.Is(a))
            return a.MoneyImpact;
        if (a.OutgoingInvoice != null) return InvoiceAmounts.Of(db, a.OutgoingInvoice).Gross;
        if (a.IncomingInvoice != null) return InvoiceAmounts.Of(a.IncomingInvoice).Gross;
        return null;
    }

    private static string ItemOf(AppDatabase db, Activity a, bool tenants)
    {
        var t = App.Translations;
        var ai = AiSuggestions.Is(a);
        var title = ai ? (a.Name ?? "") : ActivityInbox.TaskTitle(a);
        var parts = new List<string>();
        var amount = ai
            ? (a.MoneyImpact == null ? null : string.Format(CultureInfo.CurrentCulture, "{0:#,0.##} Kč", a.MoneyImpact.Value))
            : ActivityInbox.AmountOf(db, a);
        if (!string.IsNullOrEmpty(amount)) parts.Add(amount);
        var due = ActivityInbox.DueLabel(a);
        if (!string.IsNullOrEmpty(due)) parts.Add(due);
        if (tenants && a.Tenant != null && !string.IsNullOrEmpty(a.Tenant.Code)) parts.Add(a.Tenant.Code);
        var item = string.Format(t.TodayBriefItem, title, parts.Count == 0 ? "" : " (" + string.Join(", ", parts) + ")");
        return ai ? string.Format(t.TodayBriefAiItem, item) : item;
    }

    private static Point HappenedPoint(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var entries = JournalUi.Since(db.JournalEntrySet, db, ctx);
        var count = entries.Count();
        if (count == 0)
            return null;
        var t = App.Translations;
        var steps = string.Format(Form(count, t.TodayBriefStepsOne, t.TodayBriefStepsFew, t.TodayBriefStepsMany), count);
        var text = string.Format(t.TodayBriefHappened, steps, JournalUi.SinceDays);
        var undone = JournalUi.Undone(db, ctx);
        var exception = entries.Where(e => e.Action == Journal.InvoicePaymentReport).OrderByDescending(e => e.At).FirstOrDefault()
            ?? (undone.Count == 0 ? null : entries.Where(e => undone.Contains(e.Id)).OrderByDescending(e => e.At).FirstOrDefault());
        if (exception == null)
            return new Point { Kind = Happened, Text = text, Url = "/app/standalone/journal", LinkLabel = t.TodayBriefOpenJournal };
        var what = JournalUi.What(exception.Action, exception.RecordCount, exception.Inputs, JournalPage.StateName(exception.EntityType, exception.FromState), JournalPage.StateName(exception.EntityType, exception.ToState), undone.Contains(exception.Id));
        if (!string.IsNullOrWhiteSpace(exception.RecordLabel)) what += " (" + exception.RecordLabel.Trim() + ")";
        text += string.Format(t.TodayBriefException, what);
        return new Point { Kind = Happened, Text = text, Url = "/app/standalone/journal/entry/" + exception.Id, LinkLabel = t.TodayBriefOpenException };
    }

    private static string Form(int n, string one, string few, string many) => n == 1 ? one : n >= 2 && n <= 4 ? few : many;

    private const string SystemPrompt =
        "You write one sentence for the morning brief of a small company's owner in a business application. You get the "
        + "brief's points and the facts they come from as JSON. Say in one short sentence, in the language of the points, "
        + "why these points matter today or what to do first. Use only numbers, amounts, dates and names written in the "
        + "points; add no other number, no greeting and no link. Answer only with JSON: {\"sentence\": \"...\"}.";

    private static readonly ConcurrentDictionary<string, Lazy<string>> Words = new ConcurrentDictionary<string, Lazy<string>>();

    private static long asks;

    private static void AddWhy(AppDatabase db, IBusinessContext<UserProfile> ctx, Brief brief)
    {
        var user = TenantContext.UserOf(ctx);
        var tenant = TenantContext.Current(db, ctx);
        using var aiScope = AiGateway.Scope(db, tenant);
        if (brief.Points.Count == 0 || !MayAsk())
            return;

        if (user == null || tenant == null || !Advisors.IsOn(tenant, Advisors.Brief))
            return;
        var points = brief.Points.Select(p => p.Text).ToArray();
        var day = Clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var prefix = $"{user.Id}|{tenant.Id}|";
        var key = prefix + day + "|" + Fingerprint(points, brief.Facts);
        if (!Words.ContainsKey(key))
        {

            foreach (var old in Words.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) || !k.Contains("|" + day + "|")).ToList())
                Words.TryRemove(old, out _);
        }
        var facts = brief.Facts;
        brief.Why = Words.GetOrAdd(key, _ => new Lazy<string>(() => Ask(points, facts), LazyThreadSafetyMode.ExecutionAndPublication)).Value ?? "";
    }

    private static bool MayAsk()
    {
        try
        {
            if (!AiGateway.IsConfigured)
                return false;
            if (Outbound.TestMode)
                return Uri.TryCreate(AiGateway.BaseUrl, UriKind.Absolute, out var uri) && uri.IsLoopback;
            return true;
        }
        catch (Exception) { return false; }
    }

    private static readonly JsonSerializerOptions PromptJson = new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Fingerprint(string[] sentences, Dictionary<string, object> facts)
    {
        var text = JsonSerializer.Serialize(new { sentences, facts }, PromptJson);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static string Ask(string[] points, Dictionary<string, object> facts)
    {
        var n = Interlocked.Increment(ref asks);
        var prompt = JsonSerializer.Serialize(new { points, facts }, PromptJson);

        var cts = new CancellationTokenSource(AskLimit);
        try
        {
            var call = Task.Run(() => AiGateway.Chat(SystemPrompt, prompt, Operation, json: true, maxTokens: 400, ct: cts.Token));
            call.ContinueWith(c => { _ = c.Exception; cts.Dispose(); }, TaskScheduler.Default);
            if (!call.Wait(AskLimit))
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                App.Log.Info($"[Today] brief ask {n}: the gateway took more than {AskLimit.TotalSeconds:0} s, no sentence why");
                return null;
            }
            var why = Accept(call.Result, points, out var reason);
            App.Log.Info(why == null ? $"[Today] brief ask {n}: the answer was thrown away ({reason}), no sentence why" : $"[Today] brief ask {n}: the gateway's sentence why");
            return why;
        }
        catch (Exception ex)
        {
            var inner = ex is AggregateException ag && ag.InnerException != null ? ag.InnerException : ex;
            App.Log.Info($"[Today] brief ask {n}: the gateway failed ({inner.GetType().Name}: {inner.Message}), no sentence why");
            return null;
        }
    }

    public const int WhyMax = 300;

    public static string Accept(string answer, string[] points, out string reason)
    {
        reason = "";
        string sentence;
        try
        {
            using var doc = JsonDocument.Parse(AiGateway.StripFence(answer));
            if (!doc.RootElement.TryGetProperty("sentence", out var s) || s.ValueKind != JsonValueKind.String)
            {
                reason = "no sentence";
                return null;
            }
            sentence = (s.GetString() ?? "").Trim();
        }
        catch (JsonException)
        {
            reason = "not JSON";
            return null;
        }
        if (sentence.Length == 0 || sentence.Length > WhyMax || sentence.Contains('\n'))
        {
            reason = "an empty, overlong or broken sentence";
            return null;
        }
        if (SentenceEnd.Matches(sentence).Count > 1)
        {
            reason = "more than one sentence";
            return null;
        }
        var known = new HashSet<string>(points.SelectMany(Numbers));
        var unknown = Numbers(sentence).Where(x => !known.Contains(x)).ToList();
        if (unknown.Count > 0)
        {
            reason = $"the numbers [{string.Join(", ", unknown)}] are not in the points";
            return null;
        }
        if (LinkMarks.Any(m => sentence.Contains(m, StringComparison.OrdinalIgnoreCase)))
        {
            reason = "an e-mail address or a link";
            return null;
        }
        return sentence;
    }

    private static readonly Regex SentenceEnd = new Regex(@"[.!?](?=\s+\p{Lu}|\s*$)", RegexOptions.CultureInvariant);

    private static readonly string[] LinkMarks = { "@", "http", "www.", "://" };

    private static readonly Regex NumberPattern = new Regex(@"\d+(?:[   ]\d{3})*(?:[.,]\d+)?", RegexOptions.CultureInvariant);

    public static IEnumerable<string> Numbers(string text)
    {
        foreach (Match m in NumberPattern.Matches(text ?? ""))
        {
            var plain = new string(m.Value.Where(c => c != ' ' && c != ' ' && c != ' ').ToArray()).Replace(',', '.');
            yield return decimal.TryParse(plain, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)
                ? v.ToString("0.############", CultureInfo.InvariantCulture)
                : plain;
        }
    }
}
