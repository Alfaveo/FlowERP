namespace FlowERP;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jetveo.Runtime.Api.Data;

internal static class AdvisorComment
{
    internal static readonly TimeSpan AskLimit = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan FailedKept = TimeSpan.FromMinutes(2);

    private sealed class Asked
    {
        public DateTime At;
        public Lazy<string> Why;
    }

    private static readonly ConcurrentDictionary<string, Asked> Whys = new ConcurrentDictionary<string, Asked>(StringComparer.Ordinal);

    private static readonly JsonSerializerOptions PromptJson = new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static bool MayAsk()
    {
        try
        {
            if (!AiGateway.IsConfigured) return false;
            return !Outbound.TestMode || (Uri.TryCreate(AiGateway.BaseUrl, UriKind.Absolute, out var uri) && uri.IsLoopback);
        }
        catch (Exception) { return false; }
    }

    internal static string CachedWhy(Tenant tenant, string operation, string period, string systemPrompt, Dictionary<string, object> facts)
    {
        var day = Clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var prefix = tenant.Id + "|" + operation + "|" + period + "|";
        var key = prefix + day + "|" + TodayBrief.Fingerprint(new string[0], facts);
        if (Whys.TryGetValue(key, out var old) && old.Why.IsValueCreated && old.Why.Value == null && DateTime.UtcNow - old.At > FailedKept)
            Whys.TryRemove(key, out _);
        if (!Whys.ContainsKey(key))
            foreach (var k in Whys.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) || !k.Contains("|" + day + "|")).ToList())
                Whys.TryRemove(k, out _);
        var asked = Whys.GetOrAdd(key, _ => new Asked { At = DateTime.UtcNow, Why = new Lazy<string>(() => Ask(tenant, operation, systemPrompt, facts), LazyThreadSafetyMode.ExecutionAndPublication) });
        return asked.Why.Value ?? "";
    }

    private static string Ask(Tenant tenant, string operation, string systemPrompt, Dictionary<string, object> facts)
    {
        var prompt = JsonSerializer.Serialize(facts, PromptJson);
        var cts = new CancellationTokenSource(AskLimit);
        try
        {
            var call = Task.Run(() =>
            {
                using var usageScope = AiUsage.Scope(tenant);
                return AiGateway.Chat(systemPrompt, prompt, operation, json: true, maxTokens: 600, ct: cts.Token);
            });
            call.ContinueWith(t => { _ = t.Exception; cts.Dispose(); }, TaskScheduler.Default);
            if (!call.Wait(AskLimit))
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                return null;
            }
            return FinanceCashAdvisor.Accept(call.Result, prompt, out _);
        }
        catch (Exception ex)
        {
            App.Log.Info($"[{operation}] advisor gateway failed ({ex.GetBaseException().GetType().Name}), core summary stays");
            return null;
        }
    }
}
