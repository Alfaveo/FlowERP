namespace FlowERP;

using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Threading;
using Jetveo.Runtime.Api.Data;

public static class AiUsage
{
    private sealed class Bucket
    {
        public long Calls, TokensIn, TokensOut, PricedCalls, UnpricedCalls;
        public decimal CostUsd;
        public readonly object Gate = new object();
    }

    private static readonly AsyncLocal<string> CurrentCompany = new AsyncLocal<string>();
    private static readonly ConcurrentDictionary<(string Month, string Company, string Operation), Bucket> Buckets =
        new ConcurrentDictionary<(string, string, string), Bucket>();

    public static string CompanyCode => CurrentCompany.Value ?? "";

    public static IDisposable Scope(Tenant tenant)
    {
        var usage = Scope(tenant?.Code);
        var gateway = AiGateway.Scope(tenant?.Settings);
        return new CombinedGuard(usage, gateway);
    }

    private sealed class CombinedGuard : IDisposable
    {
        private readonly IDisposable a, b;
        public CombinedGuard(IDisposable a, IDisposable b) { this.a = a; this.b = b; }
        public void Dispose() { b.Dispose(); a.Dispose(); }
    }

    public static IDisposable Scope(string companyCode)
    {
        var previous = CurrentCompany.Value;
        var clean = Clean(companyCode);
        if (clean.Length > 0) CurrentCompany.Value = clean;
        return new Guard(previous);
    }

    private sealed class Guard : IDisposable
    {
        private readonly string previous;
        public Guard(string previous) => this.previous = previous;
        public void Dispose() => CurrentCompany.Value = previous;
    }

    private static string Clean(string code) =>
        new string((code ?? "").Trim().ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());

    private static string MonthKey() => Clock.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static void Record(string operation, long? tokensIn, long? tokensOut, decimal? costUsd)
    {
        try
        {
            var month = MonthKey();
            var company = Clean(CurrentCompany.Value);
            var op = string.IsNullOrWhiteSpace(operation) ? "other" : operation.Trim();
            var bucket = Buckets.GetOrAdd((month, company, op), _ => new Bucket());
            lock (bucket.Gate)
            {
                bucket.Calls++;
                bucket.TokensIn += tokensIn ?? 0;
                bucket.TokensOut += tokensOut ?? 0;
                if (costUsd.HasValue)
                {
                    bucket.PricedCalls++;
                    bucket.CostUsd += costUsd.Value;
                }
                else
                    bucket.UnpricedCalls++;
            }
        }
        catch (Exception) { }
    }

    public static string SummaryText(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!TrustLevels.CanChange(db, ctx)) return "";
        var tenant = TenantContext.Current(db, ctx);
        if (tenant == null) return "";
        var month = MonthKey();
        var code = Clean(tenant.Code);
        long calls = 0, tokensIn = 0, tokensOut = 0, priced = 0, unpriced = 0;
        decimal cost = 0m;
        var byOp = new System.Collections.Generic.List<(string Op, long Calls)>();
        foreach (var kv in Buckets)
        {
            if (kv.Key.Month != month || kv.Key.Company != code) continue;
            lock (kv.Value.Gate)
            {
                calls += kv.Value.Calls;
                tokensIn += kv.Value.TokensIn;
                tokensOut += kv.Value.TokensOut;
                priced += kv.Value.PricedCalls;
                unpriced += kv.Value.UnpricedCalls;
                cost += kv.Value.CostUsd;
                if (kv.Value.Calls > 0) byOp.Add((kv.Key.Operation, kv.Value.Calls));
            }
        }
        if (calls == 0)
            return string.Format(App.Translations.MsgAiUsageNone, Fin.MonthYear(Fin.ThisMonth), code);
        var costText = priced == 0
            ? App.Translations.MsgAiUsageUnpriced
            : unpriced == 0
                ? string.Format(CultureInfo.InvariantCulture, "{0:0.####} USD", cost)
                : string.Format(App.Translations.MsgAiUsagePartial, cost.ToString("0.####", CultureInfo.InvariantCulture), unpriced);
        var ops = string.Join(", ", byOp.OrderByDescending(x => x.Calls).ThenBy(x => x.Op).Take(5).Select(x => $"{x.Op} {x.Calls}×"));
        return string.Format(App.Translations.MsgAiUsageSummary, Fin.MonthYear(Fin.ThisMonth), calls, (tokensIn + tokensOut).ToString("#,0"), costText, ops, code);
    }
}
