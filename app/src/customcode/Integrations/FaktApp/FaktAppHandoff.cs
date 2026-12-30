namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

public static class FaktAppHandoff
{
    public sealed class PendingRetry
    {
        public Guid InvoiceId;
        public string Number;
        public int Attempts;
        public DateTime NextTry;
        public string LastError;
    }

    private static readonly TimeSpan[] Ladder =
    {
        TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(1),
    };

    private static readonly object Gate = new object();
    private static readonly Dictionary<Guid, PendingRetry> Retries = new Dictionary<Guid, PendingRetry>();

    private static readonly Dictionary<Guid, DateTime> Due = new Dictionary<Guid, DateTime>();

    public static IReadOnlyList<PendingRetry> Pending()
    {
        lock (Gate) return Retries.Values.Select(r => new PendingRetry { InvoiceId = r.InvoiceId, Number = r.Number, Attempts = r.Attempts, NextTry = r.NextTry, LastError = r.LastError }).ToList();
    }

    public const string ImportedMarker = "imported";

    public static bool Dispatch(AppDatabase db, OutgoingInvoice invoice) => Dispatch(db, invoice, out _);

    private static bool Dispatch(AppDatabase db, OutgoingInvoice invoice, out Exception failure)
    {
        failure = null;
        if (invoice == null || invoice.FaktAppID == ImportedMarker)
            return true;
        try
        {
            OutgoingInvoiceDispatcher.CreateOrUpdateInvoice(invoice, db);
            Forget(invoice.Id);

            try { ActivityEngine.NoteFaktApp(db, invoice); }
            catch (Exception ex) { App.Log.Warning($"[FaktApp] invoice {invoice.Number}: the Inbox note failed - {ex.Message}"); }
            return true;
        }

        catch (OutgoingInvoiceDispatcher.TakeoverFailed) { throw; }
        catch (Exception ex)
        {
            failure = ex;
            var message = ex is OutgoingInvoiceDispatcher.NotIssuedInFaktApp ? ex.Message : (ex.InnerException ?? ex).Message;
            App.Log.Error($"[FaktApp] invoice {invoice.Number} not handed over - it is retried, the rest of the event went on: {message}", ex);
            ScheduleRetry(invoice.Id, invoice.Number, message);
            return false;
        }
    }

    public static string Retry(AppDatabase db, Guid invoiceId)
    {
        var invoice = db.OutgoingInvoiceSet.FirstOrDefault(i => i.Id == invoiceId);
        if (invoice == null)
        {
            Forget(invoiceId);
            return $"invoice {invoiceId} no longer exists";
        }
        return Dispatch(db, invoice) ? $"invoice {invoice.Number} handed over" : $"invoice {invoice.Number} still not handed over";
    }

    private static IQueryable<OutgoingInvoice> Waiting(IQueryable<OutgoingInvoice> invoices) =>
        invoices.Where(i => i.Status == OutgoingInvoiceStatus.ISSUED && (i.FaktAppID == null || i.FaktAppID == "")).Where(Origins.NotImported);

    public const string NightJob = "faktapp-sweep";

    public static string Sweep(AppDatabase db, Tenant company)
    {
        var candidates = Scope.OfTenant(db, company, db.OutgoingInvoiceSet)
            .Where(i => i.Status == OutgoingInvoiceStatus.ISSUED && (i.FaktAppID == null || i.FaktAppID == ""))
            .Where(Origins.NotImported)
            .ToList()
            .Where(i => OutgoingInvoiceDispatcher.ShouldDispatch(db, i))
            .ToList();
        var ok = 0;
        foreach (var invoice in candidates)
        {
            if (Dispatch(db, invoice, out var failure))
            {
                ok++;
                db.SaveChanges();
                continue;
            }

            if (failure is OutgoingInvoiceDispatcher.NotIssuedInFaktApp stuck)
                FaktAppSplit.Notice(db, invoice, stuck.Confirmed
                    ? $"Invoice {invoice.Number} is issued in FlowERP, but FaktApp holds it only as its draft {stuck.FaktAppId} and did not issue it: {stuck.Message} The customer has not got it. FlowERP tries the issue again by itself (its retries and every night); if FaktApp keeps refusing, fix the reason in FaktApp or issue the draft there, then close this task."
                    : $"Invoice {invoice.Number} is issued in FlowERP; whether FaktApp issued and sent its document {stuck.FaktAppId} is not confirmed: {stuck.Message} Check the document in FaktApp; FlowERP tries again by itself (its retries and every night), then close this task.");

            else if (failure is OutgoingInvoiceDispatcher.OlderDraftInFaktApp older)
                FaktAppSplit.Notice(db, invoice, $"Invoice {invoice.Number} is issued in FlowERP, but FaktApp holds an older draft {older.FaktAppId} of it whose content differs: {older.Message} FlowERP hands the invoice over again by itself once that draft is gone; then close this task.");
        }

        string caught;
        try { caught = FaktAppSplit.CatchUp(db, company).Replace("\n", "; "); }
        catch (Exception ex) when (!(ex is FaktAppSplit.HalfApplied)) { caught = "the check of the drafts FaktApp holds failed: " + (ex.InnerException ?? ex).Message; App.Log.Error("[FaktApp] " + caught, ex); }
        return $"{ok} of {candidates.Count} invoice(s) handed over to FaktApp; {caught}";
    }

    public static string WaitingText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var tenant = TenantContext.Current(db, ctx);

        if (tenant == null || !OutgoingInvoiceDispatcher.TargetFor(db, tenant).Enabled)
            return "";
        var waiting = Waiting(Scope.Of(db, ctx, db.OutgoingInvoiceSet))
            .ToList()
            .Where(i => OutgoingInvoiceDispatcher.ShouldDispatch(db, i))
            .ToList();
        return waiting.Count == 0 ? "" : string.Format(App.Translations.SettingsFaktAppWaiting, waiting.Count, string.Join(", ", waiting.Take(5).Select(i => i.Number)));
    }

    private static void ScheduleRetry(Guid invoiceId, string number, string error)
    {
        lock (Gate)
        {
            if (!Retries.TryGetValue(invoiceId, out var r))
                Retries[invoiceId] = r = new PendingRetry { InvoiceId = invoiceId, Number = number };
            r.Attempts++;
            r.LastError = error;
            if (r.Attempts > Ladder.Length)
            {
                App.Log.Error($"[FaktApp] gave up retrying invoice {number} after {r.Attempts} attempts - the Daily Agent tries again: {error}");
                r.NextTry = DateTime.MaxValue;
                return;
            }
            var delay = Ladder[r.Attempts - 1];
            r.NextTry = DateTime.Now + delay;
            Due[invoiceId] = DateTime.UtcNow + delay;
            BackgroundLoop.Wake<FaktAppRetryLoop>(delay);
        }
    }

    internal static TimeSpan QueueDueRetries()
    {
        List<Guid> due;
        TimeSpan next;
        lock (Gate)
        {
            var now = DateTime.UtcNow;
            due = Due.Where(d => d.Value <= now).Select(d => d.Key).ToList();
            foreach (var id in due)
                Due.Remove(id);
            next = Due.Count == 0 ? Timeout.InfiniteTimeSpan : Due.Values.Min() - now;
        }
        foreach (var id in due)
            Fire(id);
        return next;
    }

    private static void Fire(Guid invoiceId)
    {
        try
        {
            App.Commands.RetryFaktAppDispatch.InvokeAsync(new RetryFaktAppDispatchModel { InvoiceId = invoiceId.ToString() }, App.Security.TechnicalUsers.Scheduler);
        }
        catch (Exception ex)
        {
            App.Log.Error($"[FaktApp] retry of invoice {invoiceId} could not be queued", ex);
        }
    }

    private static void Forget(Guid invoiceId)
    {
        lock (Gate)
        {
            Retries.Remove(invoiceId);
            Due.Remove(invoiceId);
        }
    }
}

public sealed class FaktAppRetryLoop : BackgroundLoop
{
    protected override string Name => "FaktApp";

    protected override TimeSpan Run() => FaktAppHandoff.QueueDueRetries();
}
