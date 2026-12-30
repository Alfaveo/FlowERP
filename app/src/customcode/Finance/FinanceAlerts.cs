namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinanceAlerts
{

    public static string Rates(AppDatabase db)
    {
        var results = new List<string>();
        try
        {
            if (!db.ExchangeRateSet.Any())
                results.Add(FinanceRates.Backfill(db, Clock.Today.AddYears(-2)));
            results.Add(FinanceRates.Daily(db));
            db.SaveChanges();
        }
        catch (Exception ex) { results.Add("rates: " + ex.Message); }
        return "[Finance] rates: " + string.Join(" | ", results);
    }

    public const string NightJob = "finance-daily";

    public static string NightRecompute(AppDatabase db, Tenant company) =>
        Fin.On(company) ? "[Finance] " + Recompute(db, company) : "[Finance] the finance module is off";

    public static string Recompute(AppDatabase db, Tenant tenant)
    {

        using var origin = Origins.As(Origin.RULE, Origins.FinanceRecompute);

        var bank = FinanceBank.Classify(db, tenant);
        FinanceCache.Save(db);
        var journal = FinanceLedger.Rebuild(db, tenant);

        FinanceCache.Save(db);
        var forecast = FinanceForecast.RecomputeRolling(db, tenant);
        var checks = Check(db, tenant);
        db.SaveChanges();
        return string.Format(App.Translations.MsgFinRecomputed, journal, forecast, bank, checks);
    }

    public static string AfterImport(AppDatabase db, Tenant tenant)
    {
        if (tenant == null || !Fin.On(tenant)) return null;
        try
        {
            var journal = FinanceLedger.Rebuild(db, tenant);
            FinanceCache.Save(db);
            var forecast = FinanceQuery.RollingPlan(db, tenant) == null ? "no rolling forecast yet" : FinanceForecast.RecomputeRolling(db, tenant);
            FinanceCache.Save(db);
            App.Log.Info($"[Finance] {tenant.Code} after an import: {journal}; {forecast}");
            return null;
        }
        catch (Exception ex)
        {
            App.Log.Error($"[Finance] {tenant.Code}: the journal after an import not rebuilt", ex);
            return $"Finance: the journal was not rebuilt after the import ({(ex.InnerException ?? ex).Message}); the night run or Recompute rebuilds it.";
        }
    }

    public static readonly bool BudgetTasks = false;

    public static string Check(AppDatabase db, Tenant tenant)
    {
        var plan = FinanceQuery.RollingPlan(db, tenant);
        if (plan == null) return App.Translations.MsgFinNoForecast;
        var links = ActivityEngine.Links.Of(plan);
        var settings = Fin.SettingsOf(db, tenant);
        var results = new List<string>();

        results.Add(string.Format(App.Translations.MsgFinWatchersOpen, FinanceWatchers.SyncAll(db, tenant, out _)));

        if (tenant != null)
        {
            foreach (var kind in new[] { ActivityEngine.CostClassify, ActivityEngine.OrderProcessed, ActivityEngine.SubscriptionEnding })
                ActivitySummaries.Sync(db, tenant, kind);
            ActivityEngine.RemindOverdue(db, tenant, Clock.Today, out _);
        }

        var stale = FinanceForecast.StaleOrders(db, tenant);
        var staleIds = new HashSet<Guid>(stale.Select(o => o.Id));
        var tasks = Scope.OfTenant(db, tenant, db.ActivitySet)
            .Where(a => a.Template.TriggerEvent == ActivityEngine.OrderNotInvoiced && a.SalesOrder != null)
            .Select(a => new { Order = a.SalesOrder, Open = a.Status == ActivityState.NEW }).ToList();
        foreach (var done in tasks.Where(a => a.Open && !staleIds.Contains(a.Order.Id)).Select(a => a.Order).Distinct().ToList())
            ActivityEngine.CloseOpen(db, ActivityEngine.OrderNotInvoiced, ActivityEngine.Links.Of(done), ActivityOutcome.DONE, "The order is no longer waiting for its invoice in the cash outlook.");
        var asked = new HashSet<Guid>(tasks.Select(a => a.Order.Id));
        var fresh = stale.Where(o => !asked.Contains(o.Id)).ToList();
        var template = fresh.Count == 0 && stale.Count < ActivitySummaries.Few ? null : ActivityTemplates.Ensure(db, ActivityEngine.OrderNotInvoiced);

        if (ActivitySummaries.Sync(db, tenant, ActivityEngine.OrderNotInvoiced) != null)
            template = null;
        if (template != null)
            foreach (var order in fresh)
                ActivityEngine.Create(db, template, ActivityEngine.Links.Of(order), Clock.Today.AddDays(template.DueInDays), out _);
        if (stale.Count > 0)
            results.Add(string.Format(App.Translations.MsgFinOrdersNotInvoiced, stale.Count));

        var budget = FinanceQuery.BudgetScenario(db, tenant);
        var over = new List<string>();
        if (budget != null)
        {
            var planned = FinanceQuery.BudgetCosts(db, budget);
            var actual = FinanceQuery.ActualCosts(db, tenant, budget.Plan.ValidFrom, Fin.ThisMonth);
            foreach (var g in actual.GroupBy(FinanceQuery.CategoryName))
            {
                var b = planned.Where(e => FinanceQuery.CategoryName(e) == g.Key).Sum(e => e.AmountBase);
                var a = g.Sum(e => e.AmountBase);
                if (b > 0m && a > b * 1.05m) over.Add($"{g.Key} {Fin.N0(a)} / {Fin.N0(b)}");
            }
        }
        var budgetLinks = budget == null ? links : ActivityEngine.Links.Of(budget.Plan);
        if (over.Count > 0)
        {

            if (BudgetTasks)
                ActivityEngine.Create(db, ActivityEngine.BudgetOver, budgetLinks, Clock.Today.AddDays(5), out _, "Over the budget so far this year: " + string.Join("; ", over) + ".");
            results.Add(string.Format(App.Translations.MsgFinOverBudget, over.Count));
        }
        else if (budget != null)
            ActivityEngine.CloseOpen(db, ActivityEngine.BudgetOver, budgetLinks, ActivityOutcome.DONE, "Every cost category is within its budget.");
        return string.Join(", ", results);
    }

    public const string MonthlyJob = "finance-monthly";

    public static string NightMonthly(AppDatabase db, Tenant company)
    {
        if (!Fin.On(company))
            return "[Finance] the finance module is off";
        FinanceForecast.Rolling(db, company);

        FinanceWatchers.SupersedeReplaced(db, company);
        FinanceWatchers.Sync(db, company, FinanceWatchers.CloseMonth, out _, true);
        return "[Finance] monthly: done";
    }

    public static string LoadPayments(AppDatabase db, Tenant tenant, int limit = 500)
    {

        if (tenant == null)
            return App.Translations.MsgFinPayNoTenant;

        using var origin = Origins.As(Origin.INTEGRATION, Origins.FaktApp);
        var target = OutgoingInvoiceDispatcher.TargetFor(db, tenant);
        if (!target.Enabled)
            return string.Format(App.Translations.MsgFinPayOff, tenant?.Code);
        InvoiceService service;
        try { service = OutgoingInvoiceDispatcher.ServiceFor(target); }
        catch (Exception ex)
        {
            var detail = FaktAppShortList.Detail(ex);
            App.Log.Warning($"[Finance] paid dates from FaktApp: FaktApp cannot be reached: {detail} - nothing loaded.");
            return string.Format(App.Translations.MsgFinPayUnreachable, detail);
        }

        var outgoing = Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Where(i => i.Status == OutgoingInvoiceStatus.ISSUED || i.Status == OutgoingInvoiceStatus.OVERDUE
            || i.Status == OutgoingInvoiceStatus.PARTIALLY_PAID || (i.Status == OutgoingInvoiceStatus.PAID && i.PaidDate == null)).ToList()
            .Where(i => FaktAppCallback.InFaktApp(i.FaktAppID)).Take(limit).ToList();

        var incoming = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => (i.Status != IncomingInvoiceStatus.PAID && i.Status != IncomingInvoiceStatus.CANCELLED)
            || (i.Status == IncomingInvoiceStatus.PAID && i.PaidDate == null)).ToList()
            .Where(i => FaktAppCallback.InFaktApp(i.FaktAppID)).Take(limit).ToList();
        int paidOut = 0, paidIn = 0;
        var reportsAtStart = FaktAppCallback.ReportsIn(db);
        var failed = new List<string>();
        foreach (var inv in outgoing)
        {

            var changing = false;
            try
            {
                var data = service.GetOutgoingAsync(inv.FaktAppID).GetAwaiter().GetResult()?.Data;
                if (data?.PaidDate == null) continue;

                if (data.DocumentState == Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingCancelled) continue;

                var invId = inv.Id;
                var (amount, status, date) = (inv.AmountPaid, inv.Status, inv.PaidDate);
                if (!db.OutgoingInvoiceSet.Any(i => i.Id == invId && i.AmountPaid == amount && i.Status == status && i.PaidDate == date)
                    && !db.OutgoingInvoiceSet.Any(i => i.Id == invId && i.Status == OutgoingInvoiceStatus.PAID))
                    continue;
                var before = (inv.PaidDate, inv.AmountPaid, inv.Status);
                var reports = FaktAppCallback.ReportsIn(db);
                changing = true;
                FaktAppCallback.ApplyPayment(db, inv, data.PaymentStatus, data.PaidDate, data.AmountPaid, tenant);
                var reported = FaktAppCallback.ReportsIn(db) != reports;
                if (before == (inv.PaidDate, inv.AmountPaid, inv.Status) && !reported) continue;
                if (before != (inv.PaidDate, inv.AmountPaid, inv.Status)) paidOut++;

                FinanceCache.Save(db);
            }
            catch (Exception ex) when (!changing) { failed.Add($"{inv.Number}: {FaktAppShortList.Detail(ex)}"); }
            catch (Exception ex) { throw Stopped(inv.Number, ex, paidOut + paidIn); }
        }
        foreach (var inv in incoming)
        {

            var changing = false;
            try
            {
                var data = service.GetIncomingAsync(inv.FaktAppID).GetAwaiter().GetResult()?.Data;
                if (data?.PaidDate == null) continue;

                var invId = inv.Id;
                var (amount, status, date) = (inv.AmountPaid, inv.Status, inv.PaidDate);
                if (!db.IncomingInvoiceSet.Any(i => i.Id == invId && i.AmountPaid == amount && i.Status == status && i.PaidDate == date))
                    continue;
                var before = (inv.PaidDate, inv.AmountPaid, inv.Status);

                var paid = data.PaymentStatus == Alfaveo.FaktApp.Client.Enum.InvoicePaymentStatus.Paid && data.DocumentState != Alfaveo.FaktApp.Client.Enum.DocumentState.IncomingDeclined
                    && FaktAppIncoming.Changes(inv, IncomingInvoiceStatus.PAID);

                var plan = paid ? PurchaseCases.PlanCostFor(db, inv, IncomingInvoiceStatus.PAID) : null;
                changing = true;
                FinanceLedger.RecordPayment(db, inv, data.PaidDate, FaktAppCallback.AmountOf(data.PaymentStatus, data.AmountPaid), InvoicePaymentSource.FAKTAPP);
                if (paid)
                    FaktAppIncoming.SetStatus(db, inv, IncomingInvoiceStatus.PAID, plan);

                FaktAppIncoming.RecordFaktAppChange(db, tenant, inv, before.Status, before.AmountPaid, before.PaidDate, inv.FaktAppID, data);
                if (before == (inv.PaidDate, inv.AmountPaid, inv.Status)) continue;
                paidIn++;
                FinanceCache.Save(db);
            }

            catch (Exception ex) when (!changing) { failed.Add($"{inv.Number}: {FaktAppShortList.Detail(ex)}"); }

            catch (Exception ex) { throw Stopped(inv.Number, ex, paidOut + paidIn); }
        }
        var text = $"paid dates from FaktApp: {outgoing.Count} issued invoice(s) not paid in full and {incoming.Count} supplier invoice(s) not paid in full read, {paidOut} + {paidIn} changed"
            + (failed.Count > 0 ? $"; {failed.Count} failed: " + string.Join("; ", failed.Take(10)) : "");
        App.Log.Info("[Finance] " + text);
        return string.Format(App.Translations.MsgFinPayDone, outgoing.Count, incoming.Count, paidOut, paidIn, FaktAppCallback.ReportsIn(db) - reportsAtStart)
            + (failed.Count > 0 ? "; " + string.Format(App.Translations.MsgFinPayFailed, failed.Count, string.Join("; ", failed.Take(10))) : "");
    }

    private static BusinessException Stopped(string number, Exception ex, int changedBefore)
    {
        var why = FaktAppShortList.Detail(ex);
        App.Log.Warning($"[Finance] paid dates from FaktApp: the change of {number} failed after it started ({why}) - the load stops, {changedBefore} changed before stay.");
        App.Log.Error($"[Finance] paid dates from FaktApp: the change of {number} failed", ex);
        return new BusinessException(string.Format(App.Translations.MsgFinPayStopped, number, why, changedBefore), ex);
    }
}
