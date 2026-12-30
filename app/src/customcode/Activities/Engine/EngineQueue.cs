namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;

public static class EngineQueue
{
    public static readonly TimeSpan[] Ladder = { TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1), TimeSpan.FromHours(6) };

    public static bool IsStep(DefaultActivity template) =>
        template?.StepOperation != null && template.StepOperation.Code != StepOperation.NONE.Code;

    public static bool IsStep(Activity activity) => IsStep(activity?.Template);

    public static bool IsWaiting(Activity activity) =>
        activity != null && IsStep(activity) && activity.Status == ActivityState.NEW && activity.RunAt == null
        && WaitsForConfirmation(activity.Template) && string.IsNullOrEmpty(activity.ErrorMessage) && !string.IsNullOrWhiteSpace(activity.ActivitySummary);

    public static bool WaitsForConfirmation(DefaultActivity template) =>
        template != null && (template.Confirm || IsPayStep(template));

    public static bool IsPayStep(DefaultActivity template) =>
        template?.StepOperation?.Code == StepOperation.PROCESS_ACTION.Code && ProcessActions.IsPay(template.Action);

    public static string OpenPayStep(AppDatabase db, Activity closed, Purchase purchase)
    {
        var why = ProcessActions.WhyNot(db, purchase, ProcessAction.PAY);
        if (why != null)
            return $"rule PAY: no payment step - {why}.";
        var template = ActivityTemplates.PayStep(db, ProcessQuery.Of(db, purchase));
        var step = ActivityEngine.Create(db, template, ActivityEngine.Links.Of(purchase), DateTime.Today.AddDays(template.DueInDays), out var isNew, null, ActivitySource.SYSTEM, closed);
        if (step != null && step.Tenant == null)
            step.Tenant = purchase.Tenant;

        return $"rule PAY: '{step?.Name}' {(isNew ? "" : "(open already) ")}waits for a person who may pay supplier invoices to confirm it - a rule never pays by itself.";
    }

    public static void SyncPaySteps(AppDatabase db, Purchase purchase)
    {
        if (purchase == null)
            return;
        Running.TryGetValue(db, out var running);
        var open = OpenPaySteps(db, purchase).Where(a => a != running?.Value).ToList();
        if (open.Count == 0)
            return;
        var why = ProcessActions.WhyNot(db, purchase, ProcessAction.PAY);
        if (why == null)
            return;
        foreach (var step in open)
            ActivityEngine.Close(db, step, ActivityOutcome.SUPERSEDED, $"Nothing left to pay: {why}.");
    }

    public static List<Activity> OpenPaySteps(AppDatabase db, Purchase purchase) =>
        purchase == null ? new List<Activity>()
        : db.ActivitySet.Where(a => a.Status == ActivityState.NEW && (a.Purchase == purchase || a.IncomingInvoice.Purchase == purchase)).ToList()
            .Where(a => a.Status == ActivityState.NEW && IsPayStep(a.Template)).ToList();

    private static readonly ConditionalWeakTable<AppDatabase, StrongBox<Activity>> Running = new ConditionalWeakTable<AppDatabase, StrongBox<Activity>>();

    public static void Enqueue(AppDatabase db, Activity activity)
    {
        activity.RunAt = DateTime.Now;
        activity.Attempts = 0;
        activity.ErrorMessage = "";
        Kick();
    }

    public static bool MayRetry(Activity activity) =>
        activity != null && IsStep(activity) && activity.Status == ActivityState.NEW
        && !(IsPayStep(activity.Template) && string.IsNullOrWhiteSpace(activity.ErrorMessage))
        && MarkedAt(activity) == null;

    public static IQueryable<Activity> FailedConnectionSteps(IQueryable<Activity> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = TenantContext.Current(db, ctx);
        if (tenant == null || !Access.Can(ctx, db, Permission.IntegrationsManage))
            return set.Where(a => false);
        var tenantId = tenant.Id;
        return set.Where(a => a.Tenant != null && a.Tenant.Id == tenantId && a.Status == ActivityState.NEW
                && a.Template != null && a.Template.StepOperation == StepOperation.API_CALL
                && a.ErrorMessage != null && a.ErrorMessage != ""
                && !(a.ErrorMessage.Length > 20 && a.ErrorMessage.Substring(4, 1) == "-" && a.ErrorMessage.Substring(7, 1) == "-"
                    && a.ErrorMessage.Substring(13, 1) == ":" && a.ErrorMessage.Substring(16, 1) == ":"))
            .OrderByDescending(a => a.DateCreated);
    }

    public static bool MayRetryConnection(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        var tenant = TenantContext.Current(db, ctx);
        var user = TenantContext.UserOf(ctx);
        return tenant != null && user != null && !TenantContext.IsTechnical(user)
            && activity != null && activity.Tenant != null && activity.Tenant.Id == tenant.Id
            && activity.Status == ActivityState.NEW
            && activity.Template?.StepOperation != null && activity.Template.StepOperation.Code == StepOperation.API_CALL.Code
            && !string.IsNullOrWhiteSpace(activity.ErrorMessage) && MarkedAt(activity) == null
            && Access.Can(ctx, db, Permission.IntegrationsManage);
    }

    public static string Retry(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        if (activity == null || !IsStep(activity))
            throw new BusinessException(App.Translations.MsgActivityNotEngineStep);
        if (activity.Status != ActivityState.NEW)
            throw new BusinessException(string.Format(App.Translations.MsgActivityStepNotOpen, activity.Status?.Name));

        if (!Access.CanWriteIn(ctx, db, activity.Tenant))
            throw new BusinessException(string.Format(App.Translations.MsgActivityStepNoWrite, activity.Name));
        if (!MayRetry(activity))
            throw new BusinessException(string.Format(App.Translations.MsgActivityPayStepNothingToRetry, activity.Name));
        activity.RunAt = DateTime.Now;
        activity.Attempts = 0;
        activity.ErrorMessage = "";
        Kick();
        return string.Format(App.Translations.MsgActivityStepQueuedAgain, activity.Name);
    }

    public static readonly TimeSpan UnsureAfter = TimeSpan.FromMinutes(20);

    private const string MarkFormat = "yyyy-MM-dd HH:mm:ss";
    private const string SettledTag = " ·";
    private static readonly Regex MarkPattern = new Regex(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})( ·)? ", RegexOptions.Compiled);

    public static bool SendsOut(DefaultActivity template)
    {
        var op = template?.StepOperation?.Code;
        return op == StepOperation.API_CALL.Code
            || (op == StepOperation.PROCESS_ACTION.Code && template.Action?.Code == ProcessAction.SEND_OFFER.Code);
    }

    public static void MarkSending(AppDatabase db, Activity activity, string recipient)
    {
        activity.RunAt = null;
        activity.ErrorMessage = DateTime.Now.ToString(MarkFormat, CultureInfo.InvariantCulture) + " "
            + string.Format(App.Translations.MsgActivityStepMaybeSent, recipient);
        db.SaveChanges();
    }

    public static DateTime? MarkedAt(Activity activity) =>
        activity == null || activity.Status != ActivityState.NEW ? null : MarkTime(activity);

    private static DateTime? MarkTime(Activity activity)
    {
        if (activity == null || activity.RunAt != null || !SendsOut(activity.Template))
            return null;
        var m = MarkPattern.Match(activity.ErrorMessage ?? "");
        return m.Success && DateTime.TryParseExact(m.Groups[1].Value, MarkFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at : (DateTime?)null;
    }

    public static bool SendsOffers(DefaultActivity template) =>
        template?.StepOperation?.Code == StepOperation.PROCESS_ACTION.Code && template.Action?.Code == ProcessAction.SEND_OFFER.Code;

    public static bool MayFinishOnDone(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity) =>
        !SendsOffers(activity?.Template) || MarkedAt(activity) == null
        || (CallOver(activity) && Access.CanIn(ctx, db, Permission.OfferSend, Scope.TenantOf(db, activity)));

    public static void RequireMayFinishOnDone(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        if (!SendsOffers(activity?.Template) || MarkedAt(activity) == null)
            return;
        if (!CallOver(activity))
            throw new BusinessException(string.Format(App.Translations.MsgActivityStepStillSending, activity.Name));
        var refusal = Access.WhyIn(ctx, db, Permission.OfferSend, Scope.TenantOf(db, activity));
        if (refusal != null)
            throw new BusinessException(refusal);
    }

    private static bool CallOver(Activity activity)
    {
        var at = MarkTime(activity);
        return at != null && (MarkPattern.Match(activity.ErrorMessage).Groups[2].Success || DateTime.Now - at.Value >= UnsureAfter);
    }

    public static bool KeepsMarkedOfferStep(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        if (activity == null || activity.Id == Guid.Empty || activity.Status != ActivityState.CLOSE || !SendsOffers(activity.Template) || MarkTime(activity) == null)
            return true;
        var id = activity.Id;
        if (!db.ActivitySet.Any(a => a.Id == id && a.Status == ActivityState.NEW))
            return true;
        var allowed = CallOver(activity) && Access.CanIn(ctx, db, Permission.OfferSend, Scope.TenantOf(db, activity));
        if (!allowed)
            App.Log.Warning($"[Engine] a save closes the marked step '{activity.Name}' while its call may still run or without OfferSend in its company: refused.");
        return allowed;
    }

    public static void FinishSentOffers(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        if (activity == null || activity.Status != ActivityState.CLOSE || !SendsOffers(activity.Template))
            return;
        var outcome = activity.Outcome?.Code;
        if (outcome != null && outcome != ActivityOutcome.NONE.Code && outcome != ActivityOutcome.DONE.Code)
            return;
        var at = MarkTime(activity);
        if (at == null)
            return;
        if (!CallOver(activity))
        {
            App.Log.Warning($"[Engine] the marked step '{activity.Name}' closed while its call may still run: its offers stay NEW");
            return;
        }
        var why = Access.WhyIn(ctx, db, Permission.OfferSend, Scope.TenantOf(db, activity));
        if (why != null)
        {
            App.Log.Warning($"[Engine] the marked step '{activity.Name}' closed without OfferSend in its company: its offers stay NEW - {why}");
            return;
        }
        var sale = StepRunner.SaleOf(db, activity);
        var open = sale == null ? new List<SalesOffer>() : sale.Offers.Where(o => o.Status == SalesOfferStatus.NEW).ToList();
        if (open.Count == 0)
            return;
        var ids = open.Select(o => o.Id).ToList();
        var since = at.Value;
        var mailed = db.CommunicationSet
            .Where(c => c.SalesOffer != null && ids.Contains(c.SalesOffer.Id) && c.CommunicationDirection == CommunicationDirection.OUTGOING
                && c.EmailDate >= since && c.EmailMessageID != "" && c.EmailFrom != "")
            .Select(c => c.SalesOffer.Id).Distinct().ToList();
        var proven = open.Where(o => mailed.Contains(o.Id)).ToList();
        var sent = proven.Where(o => o.CanChangeState(SalesOfferStatus.SENT)).ToList();
        foreach (var offer in proven.Except(sent))
            App.Log.Warning($"[Engine] Done of the marked step '{activity.Name}': offer {offer.Number} was mailed but cannot be SENT now, it stays NEW");
        foreach (var offer in sent)
            using (Mailer.Mailed(offer))
                offer.Status = SalesOfferStatus.SENT;
        if (sent.Count > 0)
            App.Log.Info($"[Engine] Done of the marked step '{activity.Name}': SENT without a mail, mailed since {since:yyyy-MM-dd HH:mm:ss} - {string.Join(", ", sent.Select(o => o.Number))}");
    }

    public static bool MaybeSent(Activity activity)
    {
        var at = MarkedAt(activity);
        return at != null && (MarkPattern.Match(activity.ErrorMessage).Groups[2].Success || DateTime.Now - at.Value >= UnsureAfter);
    }

    private static string Settled(Activity activity)
    {
        var text = activity.ErrorMessage ?? "";
        var m = MarkPattern.Match(text);
        if (!m.Success)
            return DateTime.Now.ToString(MarkFormat, CultureInfo.InvariantCulture) + SettledTag + " " + string.Format(App.Translations.MsgActivityStepMaybeSent, activity.Template?.Name ?? "");
        return m.Groups[2].Success ? text : m.Groups[1].Value + SettledTag + text.Substring(m.Groups[1].Length);
    }

    public static int SurfaceUnsure(AppDatabase db)
    {
        var companies = db.TenantSet.ToList().Append(null);
        var candidates = companies.SelectMany(tenant => Scope.Stamped(tenant, db.ActivitySet)
                .Where(a => a.Status == ActivityState.NEW && a.RunAt == null && a.Visibility != ActivityVisibility.BUSINESS
                    && a.ErrorMessage != null && a.ErrorMessage != "" && a.Template != null
                    && (a.Template.StepOperation == StepOperation.API_CALL || a.Template.StepOperation == StepOperation.PROCESS_ACTION))
                .ToList())
            .Distinct().ToList();
        var count = 0;
        foreach (var activity in candidates.Where(MaybeSent))
        {
            activity.Visibility = ActivityVisibility.BUSINESS;
            App.Log.Warning($"[Engine] step '{activity.Name}' may have reached its recipient, its outcome was never saved: a task for a person now - {activity.ErrorMessage}");
            count++;
        }
        return count;
    }

    private static readonly SortedSet<DateTime> Kicks = new SortedSet<DateTime>();

    public static void Kick(TimeSpan? delay = null)
    {
        var wait = delay ?? TimeSpan.FromSeconds(3);
        if (wait < TimeSpan.Zero)
            wait = TimeSpan.Zero;
        lock (Kicks)
            Kicks.Add(DateTime.UtcNow + wait);
        BackgroundLoop.Wake<EngineQueueLoop>(wait);
    }

    internal static TimeSpan Passed(DateTime at)
    {
        lock (Kicks)
        {
            Kicks.RemoveWhere(k => k <= at);
            if (Kicks.Count == 0)
                return Timeout.InfiniteTimeSpan;
            var wait = Kicks.Min - DateTime.UtcNow;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }
    }

    internal static void Fire()
    {
        try
        {
            App.Commands.RunEngineQueue.InvokeAsync(App.Security.TechnicalUsers.Scheduler);
        }
        catch (Exception ex)
        {
            App.Log.Error("[Engine] the queue could not be kicked - the scheduled run picks it up", ex);
        }
    }

    private static int running;

    public static string Drain(AppDatabase db, IBusinessContext<UserProfile> ctx, int max = 25)
    {
        var user = TenantContext.UserOf(ctx);
        if (user != null && !TenantContext.IsScheduler(user))
        {
            Kick(TimeSpan.Zero);
            return App.Translations.MsgActivityEngineKickedAsScheduler;
        }
        if (Interlocked.Exchange(ref running, 1) == 1)
            return App.Translations.MsgActivityEngineRunning;
        try
        {
            var now = DateTime.Now;
            var due = db.ActivitySet.Where(a => a.Status == ActivityState.NEW && a.RunAt != null && a.RunAt <= now)
                .OrderBy(a => a.RunAt).Take(max + 1).ToList();
            var ran = new List<string>();
            foreach (var activity in due.Take(max))
            {
                var result = Run(db, ctx, activity, confirmed: false);
                ran.Add($"{activity.Name}: {result}");
                db.SaveChanges();
            }
            if (due.Count > max)
                Kick(TimeSpan.FromSeconds(1));
            else
            {

                var next = db.ActivitySet.Where(a => a.Status == ActivityState.NEW && a.RunAt != null && a.RunAt > now).OrderBy(a => a.RunAt).Select(a => a.RunAt).FirstOrDefault();
                if (next != null)
                {

                    var wait = next.Value - DateTime.Now;
                    Kick(wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait);
                }
            }

            var duplicates = ActivityEngine.CloseDuplicates(db);
            if (duplicates > 0)
                db.SaveChanges();

            if (SurfaceUnsure(db) > 0)
                db.SaveChanges();
            var text = (ran.Count == 0 ? App.Translations.MsgActivityNoStepDue : string.Format(App.Translations.MsgActivityStepsRan, ran.Count, string.Join("; ", ran)))
                + (duplicates > 0 ? " " + string.Format(duplicates == 1 ? App.Translations.MsgActivityDuplicateClosed : App.Translations.MsgActivityDuplicatesClosed, duplicates) : "");
            if (ran.Count > 0 || duplicates > 0)
                App.Log.Info("[Engine] " + text);
            return text;
        }
        finally
        {
            Interlocked.Exchange(ref running, 0);
        }
    }

    public static string Confirm(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        if (activity == null || !IsStep(activity))
            throw new BusinessException(App.Translations.MsgActivityNotEngineStep);
        if (activity.Status != ActivityState.NEW)
            throw new BusinessException(string.Format(App.Translations.MsgActivityStepAlready, activity.Status?.Name));

        if (IsPayStep(activity.Template))
        {
            var why = WhyNotConfirmPay(db, ctx, activity);
            if (why != null)
                throw new BusinessException(why);
            var purchase = StepRunner.PurchaseOf(db, activity);

            if (purchase != null && ProcessActions.WhyNot(db, purchase, ProcessAction.PAY) == null)
            {
                var fresh = StepRunner.PayWaiting(db, purchase);
                if (!string.Equals((activity.ActivitySummary ?? "").Trim(), fresh.Trim(), StringComparison.Ordinal))
                {
                    activity.ActivitySummary = fresh;
                    return string.Format(App.Translations.MsgActivityPayStepChanged, fresh);
                }
            }
        }
        else
        {
            if (ctx != null)
                Access.Require(ctx, db, Permission.ApiStepConfirm);

            if (!IsWaiting(activity) && !MaybeSent(activity))
                throw new BusinessException(string.Format(App.Translations.MsgActivityStepNothingToConfirm, activity.Name));

            var action = ActionPermission(activity.Template);
            if (ctx != null && action != null)
                Access.Require(ctx, db, action.Value);
        }
        return Run(db, ctx, activity, confirmed: true);
    }

    public static Permission? ActionPermission(DefaultActivity template)
    {
        var op = template?.StepOperation?.Code;
        if (op == StepOperation.PROCESS_ACTION.Code && template.Action?.Code == ProcessAction.SEND_OFFER.Code)
            return Permission.OfferSend;
        if (op == StepOperation.API_CALL.Code && string.Equals((template.ApiUrl ?? "").Trim(), "makej://sale.send", StringComparison.OrdinalIgnoreCase))
            return Permission.OrderConfirm;
        return null;
    }

    public static string WhyNotConfirmPay(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        var purchase = StepRunner.PurchaseOf(db, activity);
        return purchase == null ? null : ProcessActions.WhyNotPay(db, ctx, purchase);
    }

    public static string Run(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, bool confirmed)
    {
        StepRunner.Result result;
        var running = Running.GetOrCreateValue(db);
        var before = running.Value;
        running.Value = activity;

        Mailer.Handed = false;
        bool MailWent() => Mailer.Handed && SendsOut(activity.Template);
        try
        {
            result = StepRunner.Run(db, ctx, activity, confirmed);
        }
        catch (BusinessException ex)
        {
            result = MailWent() ? StepRunner.Result.Unsure(ex.Message) : StepRunner.Result.Fail(ex.Message);
        }
        catch (Exception ex)
        {
            App.Log.Error($"[Engine] step '{activity.Name}' threw", ex);
            var message = (ex.InnerException ?? ex).Message;
            result = MailWent() ? StepRunner.Result.Unsure(message) : StepRunner.Result.Retry(message);
        }
        finally
        {
            running.Value = before;
        }
        Apply(db, activity, result);
        if (result.Kind == StepRunner.Kind.Completed)
            JournalStep(db, ctx, activity, result, confirmed);
        return result.Kind + (string.IsNullOrWhiteSpace(result.Message) ? "" : " - " + Short(result.Message));
    }

    private static void JournalStep(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, StepRunner.Result result, bool confirmed)
    {
        try
        {
            var template = activity?.Template;
            var tenant = activity?.Tenant;
            if (db == null || template == null || tenant == null)
            {
                App.Log.Info($"[Journal] the engine step {activity?.Name} has no template or tenant: not in the journal.");
                return;
            }
            var op = template.StepOperation?.Code ?? "";
            var ai = op == StepOperation.AI_WRITE.Code || op == StepOperation.AI_ASSESSMENT.Code;
            var person = confirmed ? TenantContext.UserOf(ctx) : null;

            var sale = ProcessActions.IsPay(template.Action) ? null : StepRunner.SaleOf(db, activity);
            var purchase = sale == null ? StepRunner.PurchaseOf(db, activity) : null;
            Journal.Append(db, tenant, Journal.EngineStep, new JournalEntry
            {
                User = person,
                Actor = person?.Name ?? template.Name ?? "",
                Origin = person != null ? Origin.PERSON : ai ? Origin.AI : Origin.RULE,
                Area = Area.NONE,
                EntityType = sale != null ? nameof(Sale) : purchase != null ? nameof(Purchase) : nameof(Activity),
                EntityId = (sale?.Id ?? purchase?.Id ?? activity.Id).ToString(),
                RecordLabel = activity.Name ?? "",
                RecordCount = 1,
                Reason = Short(result.Message),
                Inputs = Journal.Values((nameof(DefaultActivity.StepOperation), op), (nameof(DefaultActivity.Action), template.Action?.Code),
                    (nameof(DefaultActivity.ApiUrl), template.ApiUrl ?? ""), ("Outcome", (result.Outcome ?? ActivityOutcome.DONE).Code)),
                Reversible = false,
                Correction = ai ? App.Translations.MsgJournalCorrectionAiText
                    : op == StepOperation.API_CALL.Code ? App.Translations.MsgJournalCorrectionApi
                    : App.Translations.MsgJournalCorrectionAction,
                ConfigVersion = Journal.Version(template.Id.ToString(), op, template.Action?.Code, template.ApiUrl, template.Prompt, template.AiModel),
            });
        }
        catch (Exception ex)
        {
            App.Log.Warning($"[Journal] the engine step {activity?.Name} is not in the journal, the engine goes on - {ex.Message}");
        }
    }

    private static void Apply(AppDatabase db, Activity activity, StepRunner.Result result)
    {
        var template = activity.Template;
        switch (result.Kind)
        {
            case StepRunner.Kind.Completed:
                activity.RunAt = null;
                activity.ErrorMessage = "";
                activity.ActivitySummary = result.Message ?? "";
                var op = template?.StepOperation?.Code;
                var system = op == StepOperation.PROCESS_ACTION.Code || op == StepOperation.API_CALL.Code;
                if (system || template?.AutoComplete == true || result.Confirmed)
                    ActivityEngine.Close(db, activity, result.Outcome ?? ActivityOutcome.DONE, Short(result.Message));
                else
                    activity.Visibility = ActivityVisibility.BUSINESS;
                break;
            case StepRunner.Kind.Waiting:
                activity.RunAt = null;
                activity.ErrorMessage = "";
                activity.ActivitySummary = result.Message ?? "";
                activity.Visibility = ActivityVisibility.BUSINESS;
                break;
            case StepRunner.Kind.Skipped:
                activity.RunAt = null;
                activity.ActivitySummary = result.Message ?? "";
                ActivityEngine.Close(db, activity, ActivityOutcome.DISMISSED, Short(result.Message));
                break;
            case StepRunner.Kind.RetryLater:
                activity.Attempts = activity.Attempts + 1;
                activity.ErrorMessage = result.Message ?? "";
                if (activity.Attempts > Ladder.Length)
                {
                    activity.RunAt = null;
                    activity.ErrorMessage = $"Gave up after {activity.Attempts} attempts: {result.Message}";
                    activity.Visibility = ActivityVisibility.BUSINESS;
                    App.Log.Error($"[Engine] gave up '{activity.Name}': {result.Message}");
                }
                else
                    activity.RunAt = DateTime.Now + Ladder[(int)activity.Attempts - 1];
                break;
            case StepRunner.Kind.Unsure:

                activity.RunAt = null;
                activity.ErrorMessage = Settled(activity);
                activity.Visibility = ActivityVisibility.BUSINESS;
                App.Log.Warning($"[Engine] step '{activity.Name}' may have reached its recipient, a person decides: {result.Message}");
                break;
            default:
                activity.RunAt = null;
                activity.ErrorMessage = result.Message ?? "";
                activity.Visibility = ActivityVisibility.BUSINESS;
                App.Log.Warning($"[Engine] step '{activity.Name}' failed: {result.Message}");
                break;
        }
    }

    private static string Short(string text)
    {
        text = (text ?? "").Replace("\r", "").Replace("\n", " ").Trim();
        return text.Length > 300 ? text.Substring(0, 300) + "…" : text;
    }

    public static IQueryable<Activity> Steps(IQueryable<Activity> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        !TenancyUi.IsDeveloper(ctx)
            ? set.Where(a => false)
            : Scope.Of(db, ctx, set).Where(a => a.Template != null && a.Template.StepOperation != StepOperation.NONE)
                .OrderByDescending(a => a.DateCreated);
}

public sealed class EngineQueueLoop : BackgroundLoop
{
    protected override string Name => "Engine";

    protected override TimeSpan Run()
    {
        var at = DateTime.UtcNow;
        EngineQueue.Fire();
        return EngineQueue.Passed(at);
    }
}
