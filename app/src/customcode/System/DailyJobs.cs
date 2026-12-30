namespace FlowERP;

using System;

public static class DailyJobs
{

    public static readonly string[] Jobs =
    {
        SaleOrderEvents.NightJob,
        ActivityEngine.NightJob,

        CaseLines.NightJob,

        FaktAppHandoff.NightJob,
        People.NightJob,
        FinanceAlerts.NightJob,
        CostClassifier.NightJob,

        CostClassificationProposal.NightJob,

        PurposeAssignmentProposal.NightJob,

        InvoicingAdvisor.NightJob,
        CostsAdvisor.NightJob,
        BusinessAdvisor.DataQualityNightJob,
        BusinessAdvisor.SalesNightJob,

        ActivitySummaries.NightJob,

        FinanceWatchers.NightJob,
    };

    public static void Run(AppDatabase db)
    {
        ExecuteAndLog(() => App.Log.Info(FinanceAlerts.Rates(db)), "FinanceRates");

        ExecuteAndLog(() => { if (EngineQueue.SurfaceUnsure(db) > 0) db.SaveChanges(); }, "EngineUnsureSteps");
        foreach (var job in Jobs)
            ExecuteAndLog(() => App.Log.Info(NightWork.EnqueuePerCompany(db, job)), job);
    }

    private static void ExecuteAndLog(Action action, string actionName)
    {
        try
        {
            App.Log.Debug($"Executing scheduled action: {actionName}");
            action();
            App.Log.Debug($"Finished scheduled action: {actionName}");
        }
        catch (Exception e)
        {
            App.Log.Error($"ERROR executing scheduled action: {actionName}", e);
        }
    }
}
