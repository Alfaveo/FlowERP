namespace FlowERP;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public static class NightWork
{
    public sealed class Job
    {
        public readonly string Title;
        public readonly Func<AppDatabase, Tenant, string> Handler;

        public Job(string title, Func<AppDatabase, Tenant, string> handler)
        {
            Title = title;
            Handler = handler;
        }
    }

    public static readonly IReadOnlyDictionary<string, Job> Jobs = new Dictionary<string, Job>(StringComparer.Ordinal)
    {
        [SaleOrderEvents.NightJob] = new Job("the expired offers", SaleOrderEvents.NightExpire),
        [ActivityEngine.NightJob] = new Job("the Daily Agent's tasks", ActivityEngine.NightDaily),
        [CaseLines.NightJob] = new Job("the daily check of the invoice lines", CaseLines.NightCheck),
        [FaktAppHandoff.NightJob] = new Job("the FaktApp sweep", FaktAppHandoff.Sweep),
        [People.NightJob] = new Job("the people and their salaries", People.NightSync),
        [FinanceAlerts.NightJob] = new Job("the finance recompute", FinanceAlerts.NightRecompute),
        [CostClassifier.NightJob] = new Job("the AI's cost suggestions", CostClassifier.NightSweepAi),
        [CostClassificationProposal.NightJob] = new Job("the cost suggestions", CostClassificationProposal.NightPropose),
        [PurposeAssignmentProposal.NightJob] = new Job("the purpose suggestions", PurposeAssignmentProposal.NightPropose),
        [InvoicingAdvisor.NightJob] = new Job("the invoicing advisor", InvoicingAdvisor.NightPropose),
        [CostsAdvisor.NightJob] = new Job("the costs advisor", CostsAdvisor.NightPropose),
        [BusinessAdvisor.DataQualityNightJob] = new Job("the data quality advisor", BusinessAdvisor.NightDataQuality),
        [BusinessAdvisor.SalesNightJob] = new Job("the sales advisor", BusinessAdvisor.NightSales),
        [ActivitySummaries.NightJob] = new Job("the summaries", ActivitySummaries.Reconcile),
        [FinanceWatchers.NightJob] = new Job("the finance watchers", FinanceWatchers.NightSync),

        [FinanceAlerts.MonthlyJob] = new Job("the month's close in Finance", FinanceAlerts.NightMonthly),

        [People.BirthdayNotificationsJob] = new Job("the birthday notifications", People.NightBirthdayNotifications),
    };

    public const string Failed = "NIGHT_JOB_FAILED";

    public static string KeyOf(string job) => Failed + ":" + job;

    private static readonly ConcurrentDictionary<(Guid, string), DateTime> LastSuccess = new ConcurrentDictionary<(Guid, string), DateTime>();

    public static List<Tenant> Companies(AppDatabase db) =>
        db.TenantSet.Where(t => t.Active).OrderBy(t => t.Code).ToList();

    public static string EnqueuePerCompany(AppDatabase db, string job)
    {
        if (job == null || !Jobs.ContainsKey(job))
            throw new ArgumentException($"NightWork: no night job '{job}' is registered (NightWork.Jobs).", nameof(job));
        var companies = Companies(db);
        foreach (var company in companies)
            App.Commands.NightCompanyJob.InvokeAsync(new NightCompanyJobModel { TenantId = company.Id.ToString(), Job = job, Failure = "" }, App.Security.TechnicalUsers.Scheduler);
        return $"NightWork {job}: queued for {companies.Count} company(ies): {string.Join(", ", companies.Select(c => c.Code))}";
    }

    public static void Run(AppDatabase db, IBusinessContext<UserProfile> ctx, string tenantId, string job, string failure)
    {
        if (!TenancyUi.IsScheduler(ctx))
        {
            App.Log.Warning($"NightWork refused: {job} in {tenantId} not run by the Scheduler.");
            return;
        }
        if (job == null || !Jobs.TryGetValue(job, out var registered))
        {
            App.Log.Warning($"NightWork refused: no night job '{job}' is registered.");
            return;
        }
        if (!Guid.TryParse(tenantId ?? "", out var id) || id == Guid.Empty)
        {
            App.Log.Warning($"NightWork refused: {job} without a company ('{tenantId}').");
            return;
        }
        var company = db.TenantSet.FirstOrDefault(t => t.Id == id);
        if (company == null || !company.Active)
        {
            App.Log.Warning($"NightWork refused: {job} for {(company == null ? "an unknown company " + id : "the inactive company " + company.Code)}.");
            return;
        }
        if (!string.IsNullOrWhiteSpace(failure))
        {
            RecordFailure(db, company, job, registered, failure);
            return;
        }
        string line;
        var prevCulture = CultureInfo.CurrentCulture;
        var prevUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var lang = Languages.Code(company.DefaultLanguage, "en");
            var culture = CultureInfo.GetCultureInfo(lang == "cs" ? "cs-CZ" : "en-US");
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            using (TrustLevels.WorkingIn(db, company))
            using (AiUsage.Scope(company))
                line = registered.Handler(db, company);
            CloseFailure(db, company, job, registered);

            db.SaveChanges();
        }
        catch (Exception e)
        {
            App.Log.Error($"NightWork {job} {company.Code}: FAILED {e.Message}", e);
            try
            {
                App.Commands.NightCompanyJob.InvokeAsync(new NightCompanyJobModel { TenantId = company.Id.ToString(), Job = job, Failure = FailureMark(DateTime.UtcNow, e) }, App.Security.TechnicalUsers.Scheduler);
            }
            catch (Exception queue)
            {
                App.Log.Error($"NightWork {job} {company.Code}: the failure could not be queued for its task", queue);
            }

            throw new InvalidOperationException($"NightWork {job} {company.Code} failed: {e.Message}", e);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
            CultureInfo.CurrentUICulture = prevUiCulture;
        }
        LastSuccess[(company.Id, job)] = DateTime.UtcNow;
        App.Log.Info($"NightWork {job} {company.Code}: {line}");
    }

    private static string FailureMark(DateTime utc, Exception e)
    {
        var shown = e is BusinessException ? Short(e.Message) : "";
        return utc.ToString("o", CultureInfo.InvariantCulture) + (shown.Length > 0 ? "|" + shown : "");
    }

    private static DateTime? FailureTime(string failure)
    {
        var at = (failure ?? "").Split('|')[0].Trim();
        return DateTime.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t.ToUniversalTime() : (DateTime?)null;
    }

    private static string FailureShown(string failure)
    {
        var i = (failure ?? "").IndexOf('|');
        return i < 0 ? "" : Short(failure.Substring(i + 1));
    }

    private static List<Activity> OpenFailures(AppDatabase db, Tenant company, string job)
    {
        var key = KeyOf(job);
        var id = company.Id;
        return Scope.OfTenant(db, company, db.ActivitySet)
            .Where(a => a.Status == ActivityState.NEW && a.SummaryKey == key && a.Tenant != null && a.Tenant.Id == id && a.Source == ActivitySource.SYSTEM)
            .ToList();
    }

    private static void RecordFailure(AppDatabase db, Tenant company, string job, Job registered, string failure)
    {
        var at = FailureTime(failure);
        if (at != null && LastSuccess.TryGetValue((company.Id, job), out var success) && success > at.Value)
        {
            App.Log.Info($"NightWork {job} {company.Code}: failure skipped, the job succeeded after it ({success:o}).");
            return;
        }
        var when = (at ?? DateTime.UtcNow).ToLocalTime();
        var shown = FailureShown(failure);
        var reason = $"The night job '{registered.Title}' failed in this company on {when:yyyy-MM-dd HH:mm}; nothing of it was saved. Details are in the server log. The next night runs it again."
            + (shown.Length > 0 ? " " + shown : "");
        var task = OpenFailures(db, company, job).FirstOrDefault();
        if (task == null)
        {
            var template = ActivityTemplates.Shared(db, Failed);
            task = ActivityEngine.Add(db, template, new ActivityEngine.Links(), Clock.Today.AddDays(template.DueInDays), template.Description, ActivitySource.SYSTEM);
            task.Name = "A night job failed: " + registered.Title;
            task.Tenant = company;
            task.TenantCode = company.Code;
            task.SummaryKey = KeyOf(job);

            task.Team = string.Empty;
            task.Area = Area.NONE;
        }
        else
        {

            task.Template = ActivityTemplates.Shared(db, Failed);
            task.RunAt = null;
            task.Attempts = 0;
        }

        task.SnoozedUntil = null;
        task.Visibility = ActivityVisibility.BUSINESS;

        BusinessUser<UserProfile> owner;
        try { owner = task.Owner; }
        catch (Exception) { owner = null; task.Owner = null; }
        if (owner != null && !Access.UserCanIn(db, owner, Permission.TenantManage, company))
            task.Owner = null;
        task.Reason = reason;
        task.ReasonOrigin = Origin.RULE;
        db.SaveChanges();
        App.Log.Info($"NightWork {job} {company.Code}: failure recorded");
    }

    private static void CloseFailure(AppDatabase db, Tenant company, string job, Job registered)
    {
        foreach (var task in OpenFailures(db, company, job))
        {

            ActivitySummaries.ClosingByWriter(db, task);
            ActivityEngine.Close(db, task, ActivityOutcome.DONE, $"The night job '{registered.Title}' ran again.");
        }
    }

    private static string Short(string text)
    {
        var t = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return t.Length > 300 ? t.Substring(0, 300) + "..." : t;
    }
}
