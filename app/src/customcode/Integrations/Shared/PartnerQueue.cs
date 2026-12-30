namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

public sealed class PartnerQueue
{
    public sealed class Pending
    {
        public string Key;
        public string Path;
        public string Json;
        public int Attempts;
        public DateTime Created;
        public DateTime NextTry;
        public string LastError;

        public string Url;
        public string ApiKey;
    }

    private static readonly TimeSpan[] Ladder =
    {
        TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10),
        TimeSpan.FromMinutes(30), TimeSpan.FromHours(1),
    };

    public readonly string Tag;
    private readonly string partner;
    private readonly Func<(bool Enabled, string Url, string Key)> instanceTarget;
    private readonly Action wake;
    private readonly object gate = new object();
    private readonly List<Pending> queue = new List<Pending>();
    private int flushing;

    public PartnerQueue(string tag, string partner, Func<(bool Enabled, string Url, string Key)> instanceTarget, Action wake)
    {
        Tag = tag;
        this.partner = partner;
        this.instanceTarget = instanceTarget;
        this.wake = wake;
    }

    public void Enqueue(string path, string json, string key, string url, string apiKey, string note = "")
    {
        lock (gate)
        {
            queue.RemoveAll(p => p.Key == key);
            queue.Add(new Pending { Key = key, Path = path, Json = json, Created = DateTime.Now, NextTry = DateTime.Now, Url = url, ApiKey = apiKey });
        }
        App.Log.Info($"[{Tag}] queued {key} -> {path}{note}");
        wake();
    }

    public bool HasPending
    {
        get { lock (gate) return queue.Count > 0; }
    }

    public void Flush()
    {
        if (Interlocked.Exchange(ref flushing, 1) == 1)
            return;
        try
        {
            for (var next = Due(); next != null; next = Due())
                Attempt(next);
        }
        finally
        {
            Interlocked.Exchange(ref flushing, 0);
        }
    }

    private Pending Due()
    {
        lock (gate) return queue.Where(p => p.NextTry <= DateTime.Now).OrderBy(p => p.Created).FirstOrDefault();
    }

    private void Attempt(Pending next)
    {
        try
        {
            Send(next);
            lock (gate) queue.Remove(next);
            App.Log.Info($"[{Tag}] delivered {next.Key} (attempt {next.Attempts + 1})");
        }
        catch (Exception ex)
        {
            lock (gate) Failed(next, ex.Message);
        }
    }

    private void Failed(Pending next, string error)
    {
        next.Attempts++;
        next.LastError = error;
        if (next.Attempts > Ladder.Length)
        {
            queue.Remove(next);
            App.Log.Error($"[{Tag}] gave up on {next.Key} after {next.Attempts} attempts: {error}");
            return;
        }
        next.NextTry = DateTime.Now + Ladder[next.Attempts - 1];
        App.Log.Warning($"[{Tag}] {next.Key} failed (attempt {next.Attempts}), next try {next.NextTry:HH:mm:ss}: {error}");
    }

    private void Send(Pending pending)
    {
        var (enabled, url, key) = !string.IsNullOrWhiteSpace(pending.Url)
            ? (true, pending.Url, pending.ApiKey ?? "")
            : instanceTarget?.Invoke() ?? (false, "", "");
        if (!enabled)
            throw new InvalidOperationException(partner + " is switched off");
        PartnerHttp.Deliver(url, pending.Path, pending.Json, key);
    }
}

public abstract class PartnerQueueLoop : BackgroundLoop
{
    protected abstract PartnerQueue Queue { get; }

    protected override string Name => Queue.Tag;

    protected override TimeSpan Run()
    {
        Queue.Flush();
        return Queue.HasPending ? TimeSpan.FromSeconds(5) : Timeout.InfiniteTimeSpan;
    }
}
