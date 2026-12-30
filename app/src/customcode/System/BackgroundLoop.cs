namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

public abstract class BackgroundLoop : IHostedService
{

    private static readonly TimeSpan LongestWait = TimeSpan.FromDays(1);

    private static readonly Dictionary<Type, BackgroundLoop> Started = new Dictionary<Type, BackgroundLoop>();
    private static readonly Dictionary<Type, DateTime> EarlyWakes = new Dictionary<Type, DateTime>();

    private readonly object gate = new object();
    private readonly SemaphoreSlim signal = new SemaphoreSlim(0, 1);
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private DateTime due = DateTime.MaxValue;
    private Task loop = Task.CompletedTask;

    protected abstract string Name { get; }

    protected abstract TimeSpan Run();

    public static void Wake<T>(TimeSpan delay = default) where T : BackgroundLoop
    {
        BackgroundLoop started;
        lock (Started)
        {
            if (!Started.TryGetValue(typeof(T), out started))
            {
                var at = DueAt(delay);
                if (!EarlyWakes.TryGetValue(typeof(T), out var early) || at < early)
                    EarlyWakes[typeof(T)] = at;
                return;
            }
        }
        started.WakeAt(DueAt(delay));
    }

    private static DateTime DueAt(TimeSpan delay) => DateTime.UtcNow + (delay < TimeSpan.Zero ? TimeSpan.Zero : delay);

    private void WakeAt(DateTime at)
    {
        lock (gate)
        {
            if (at < due)
                due = at;
        }
        try { signal.Release(); }
        catch (SemaphoreFullException) {   }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (Started)
        {
            Started[GetType()] = this;
            if (EarlyWakes.Remove(GetType(), out var early))
                due = early;
        }
        loop = Task.Run(() => Loop(stop.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        stop.Cancel();
        try { await loop.WaitAsync(cancellationToken); }
        catch (OperationCanceledException) {   }
    }

    private async Task Loop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {

            bool idle;
            TimeSpan wait;
            lock (gate)
            {
                idle = due == DateTime.MaxValue;
                wait = idle ? LongestWait : due - DateTime.UtcNow;
            }
            if (idle || wait > TimeSpan.Zero)
            {

                try { await signal.WaitAsync(wait > LongestWait ? LongestWait : wait, token); }
                catch (OperationCanceledException) { return; }
                continue;
            }
            lock (gate)
                due = DateTime.MaxValue;
            TimeSpan next;
            try { next = Run(); }
            catch (Exception ex)
            {
                App.Log.Error($"[{Name}] a pass of the background loop failed - the next one in 30 s", ex);
                next = TimeSpan.FromSeconds(30);
            }

            if (next != Timeout.InfiniteTimeSpan)
                WakeAt(DueAt(next));
        }
    }
}
