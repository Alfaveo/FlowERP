namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class SubscriptionsBehind
{

    public static IQueryable<SalesSubscription> Of(AppDatabase db, Tenant tenant, DateTime today)
    {
        var day = today.Date;
        return Scope.OfTenant(db, tenant, db.SalesSubscriptionSet)
            .Where(s => s.NextBilling != null && s.NextBilling.Value.Date < day
                && (s.LastBilling == null || s.LastBilling.Value.Date < s.NextBilling.Value.Date)
                && s.ValidFrom != null && s.ValidFrom.Value.Date <= day
                && (s.ValidTo == null || s.ValidTo.Value.Date >= day)
                && s.Sale.Status != SaleStatus.CANCELED
                && s.Payment != SubscriptionPayment.CARD
                && s.Sale.Subscriptions.Any(sc => sc.Service.Type == ServiceType.SUBSCRIPTION));
    }

    public static int Report(AppDatabase db, DateTime today, Tenant only = null, bool strict = false)
    {
        var day = today.Date;
        var found = 0;
        var created = 0;
        var failed = false;
        DefaultActivity template;
        List<Tenant> tenants;
        HashSet<Guid> open;
        try
        {
            template = ActivityTemplates.Ensure(db, ActivityEngine.InvoicingWaits);
            tenants = only != null ? new List<Tenant> { only }
                : db.TenantSet.Where(t => t.Active).ToList();

            open = template == null ? new HashSet<Guid>()
                : new HashSet<Guid>(ActivityEngine.AllOpen(db, template).Where(a => a.SalesSubscription != null).Select(a => a.SalesSubscription.Id));
        }
        catch (Exception ex)
        {
            App.Log.Error("[Subscriptions] the check of the subscriptions behind the daily run failed", ex);
            App.Log.Info("[Subscriptions] behind the daily run: 0 subscription(s), 0 task(s) created; the check failed (the log above).");
            if (strict)
                throw;
            return 0;
        }
        foreach (var tenant in tenants)
        {

            try
            {
                var behind = Of(db, tenant, day).ToList();
                if (behind.Count == 0)
                    continue;
                found += behind.Count;
                App.Log.Warning($"[Subscriptions] tenant {tenant?.Code}: {behind.Count} subscription(s) behind the daily run, the oldest not billed since {behind.Min(s => s.NextBilling.Value):yyyy-MM-dd}.");
                if (template == null)
                {
                    App.Log.Warning($"[Subscriptions] no Inbox task (template {ActivityEngine.InvoicingWaits} archived) for {behind.Count} subscription(s): {string.Join(", ", behind.Select(s => s.Id))}");
                    continue;
                }
                foreach (var subscription in behind)
                {
                    var id = subscription.Id;
                    if (open.Contains(id))
                        continue;
                    try
                    {
                        if (Open(db, template, subscription, day))
                        {
                            created++;
                            open.Add(id);
                        }
                    }
                    catch (Exception ex)
                    {
                        App.Log.Error($"[Subscriptions] the task of the subscription {id} behind the daily run failed", ex);
                        if (strict)
                            throw;
                    }
                }
            }
            catch (Exception ex)
            {
                failed = true;
                App.Log.Error($"[Subscriptions] the check of the subscriptions behind the daily run failed in tenant {tenant?.Code}; the other tenants go on", ex);
                if (strict)
                    throw;
            }
        }
        App.Log.Info($"[Subscriptions] behind the daily run: {found} subscription(s), {created} task(s) created{(failed ? "; the check failed (the log above)" : "")}.");
        return created;
    }

    private static bool Open(AppDatabase db, DefaultActivity template, SalesSubscription subscription, DateTime day)
    {
        var links = ActivityEngine.Links.Of(subscription);
        var tenant = subscription.Tenant ?? subscription.Sale?.Tenant;
        var caseTenant = subscription.Sale?.Tenant;
        var companyTenant = links.Company?.Tenant;
        if (tenant == null || caseTenant?.Id != tenant.Id || companyTenant?.Id != tenant.Id)
        {
            App.Log.Warning($"[Subscriptions] the subscription {subscription.Id} behind the daily run gets no task: its tenant {tenant?.Code ?? "(none)"}, its case's {caseTenant?.Code ?? "(none)"}, its company's {companyTenant?.Code ?? "(none)"}.");
            return false;
        }
        var note = $"\"{subscription.Name}\": " + string.Format(App.Translations.MsgCaseSubscriptionBehindTaskLine,
            MissingPeriods(subscription, day), subscription.NextBilling.Value.ToString("d. M. yyyy"),
            Currencies.Format(CaseLines.PeriodNet(subscription)), subscription.Sale?.Currency?.Code ?? "", day.ToString("d. M. yyyy"));
        var activity = ActivityEngine.Add(db, template, links, day.AddDays(template.DueInDays), note + "\n\n" + template.Description);
        activity.Tenant = tenant;
        App.Log.Warning($"[Subscriptions] tenant {tenant?.Code}: the subscription {subscription.Id} is not billed since {subscription.NextBilling:yyyy-MM-dd} (Inbox task).");
        return true;
    }

    public static int MissingPeriods(SalesSubscription subscription, DateTime today)
    {
        var periods = 0;
        try
        {
            for (var d = subscription.NextBilling.Value.Date;
                 d < today.Date && (!subscription.ValidTo.HasValue || d <= subscription.ValidTo.Value.Date) && periods < 1000;
                 d = ServiceManagementService.CalculateNextDate(d, subscription))
                periods++;
        }
        catch (Exception ex)
        {
            App.Log.Warning($"[Subscriptions] the periods of {subscription.Name} behind cannot be counted: {ex.Message}");
        }
        return Math.Max(1, periods);
    }
}
