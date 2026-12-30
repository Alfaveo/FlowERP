namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jetveo.Runtime.Api.Data;

public static class Advisors
{
    public const string Invoicing = "ADVISOR:INVOICING";
    public const string Costs = "ADVISOR:COSTS";
    public const string Receivables = "ADVISOR:RECEIVABLES";
    public const string Cash = "ADVISOR:CASH";
    public const string Brief = "ADVISOR:BRIEF";
    public const string ConfigAi = "ADVISOR:CONFIG";
    public const string DataQuality = "ADVISOR:DATA";
    public const string Sales = "ADVISOR:SALES";
    public const string Monthly = "ADVISOR:MONTHLY";
    public const string Purchase = "ADVISOR:PURCHASE";
    public const string Warehouse = "ADVISOR:WAREHOUSE";
    public const string Production = "ADVISOR:PRODUCTION";
    private const string Off = ":OFF";
    private const string DaysKey = Invoicing + ":DAYS=";
    private const string PercentKey = Costs + ":PCT=";

    public const int DefaultDays = 14;
    public const int DefaultPercent = 15;
    public const int MaxDays = 365;
    public const int MaxPercent = 500;

    private static readonly string[] All = { Invoicing, Costs, Receivables, Cash, Brief, ConfigAi, DataQuality, Sales, Monthly, Purchase, Warehouse, Production };

    public static bool IsToken(string code) => code != null && code.StartsWith("ADVISOR:", StringComparison.Ordinal);

    private static bool IsAdvisor(string advisor) => advisor != null && All.Contains(advisor, StringComparer.Ordinal);

    private static List<string> Tokens(Tenant tenant) =>
        (tenant?.AiActsAlone ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public static bool IsOn(Tenant tenant, string advisor) => tenant != null && IsAdvisor(advisor) && !Tokens(tenant).Contains(advisor + Off);

    private static int Number(Tenant tenant, string key, int fallback, int max)
    {
        var token = Tokens(tenant).FirstOrDefault(t => t.StartsWith(key, StringComparison.Ordinal));
        return token != null && int.TryParse(token.Substring(key.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= max ? n : fallback;
    }

    public static int InvoiceDays(Tenant tenant) => Number(tenant, DaysKey, DefaultDays, MaxDays);

    public static int RisePercent(Tenant tenant) => Number(tenant, PercentKey, DefaultPercent, MaxPercent);

    public static string Name(string advisor) => advisor switch
    {
        Invoicing => App.Translations.AdvisorInvoicingName,
        Costs => App.Translations.AdvisorCostsName,
        Receivables => App.Translations.AdvisorReceivablesName,
        Cash => App.Translations.AdvisorCashName,
        Brief => App.Translations.AdvisorBriefName,
        ConfigAi => App.Translations.AdvisorConfigName,
        DataQuality => App.Translations.AdvisorDataName,
        Sales => App.Translations.AdvisorSalesName,
        Monthly => App.Translations.AdvisorMonthlyName,
        Purchase => App.Translations.AdvisorPurchaseName,
        Warehouse => App.Translations.AdvisorWarehouseName,
        Production => App.Translations.AdvisorProductionName,
        _ => advisor ?? "",
    };

    private static Tenant Here(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try { return TenantContext.Current(db, ctx); }
        catch (Exception) { return null; }
    }

    public static string StateText(AppDatabase db, IBusinessContext<UserProfile> ctx, string advisor)
    {
        var tenant = Here(db, ctx);
        if (!IsOn(tenant, advisor)) return App.Translations.AdvisorStateOff;
        var limit = advisor == Invoicing ? string.Format(App.Translations.AdvisorLimitDays, InvoiceDays(tenant))
            : advisor == Costs ? string.Format(App.Translations.AdvisorLimitPercent, RisePercent(tenant)) : null;
        return limit == null ? App.Translations.AdvisorStateOn : App.Translations.AdvisorStateOn + ", " + limit;
    }

    public static bool IsOnHere(AppDatabase db, IBusinessContext<UserProfile> ctx, string advisor) => IsOn(Here(db, ctx), advisor);

    public static int InvoiceDaysHere(AppDatabase db, IBusinessContext<UserProfile> ctx) => InvoiceDays(Here(db, ctx));
    public static int RisePercentHere(AppDatabase db, IBusinessContext<UserProfile> ctx) => RisePercent(Here(db, ctx));

    public static string Set(AppDatabase db, IBusinessContext<UserProfile> ctx, string advisor, bool on)
    {
        if (!TrustLevels.CanChange(db, ctx))
            throw new BusinessException(App.Translations.MsgTrustChangeNotAllowed);
        if (!IsAdvisor(advisor))
            throw new BusinessException(App.Translations.MsgAdvisorUnknown);
        var tenant = TenantContext.RequireCurrent(db, ctx);
        var before = IsOn(tenant, advisor);
        if (before != on)
        {
            var codes = Tokens(tenant).Where(c => c != advisor + Off).ToList();
            if (!on)
                codes.Add(advisor + Off);
            Write(db, ctx, tenant, codes, Name(advisor), ("Advisor", before ? "ON" : "OFF"), ("Advisor", on ? "ON" : "OFF"), advisor);
        }
        return string.Format(App.Translations.MsgAdvisorSet, Name(advisor), on ? App.Translations.AdvisorStateOn : App.Translations.AdvisorStateOff);
    }

    public static string SetLimits(AppDatabase db, IBusinessContext<UserProfile> ctx, long? days, long? percent)
    {
        if (!TrustLevels.CanChange(db, ctx))
            throw new BusinessException(App.Translations.MsgTrustChangeNotAllowed);
        if (days == null || days < 1 || days > MaxDays || percent == null || percent < 1 || percent > MaxPercent)
            throw new BusinessException(string.Format(App.Translations.MsgAdvisorLimitsInvalid, MaxDays, MaxPercent));
        var tenant = TenantContext.RequireCurrent(db, ctx);
        var (oldDays, oldPercent) = (InvoiceDays(tenant), RisePercent(tenant));
        if (oldDays != days || oldPercent != percent)
        {
            var codes = Tokens(tenant).Where(c => !c.StartsWith(DaysKey, StringComparison.Ordinal) && !c.StartsWith(PercentKey, StringComparison.Ordinal)).ToList();
            codes.Add(DaysKey + days.Value.ToString(CultureInfo.InvariantCulture));
            codes.Add(PercentKey + percent.Value.ToString(CultureInfo.InvariantCulture));
            Write(db, ctx, tenant, codes, App.Translations.AdvisorLimitsName, ("Limits", $"{oldDays}d {oldPercent}%"), ("Limits", $"{days}d {percent}%"), "ADVISOR:LIMITS");
        }
        return string.Format(App.Translations.MsgAdvisorLimitsSet, days, percent);
    }

    private static void Write(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, List<string> codes, string label, (string, object) before, (string, object) after, string action)
    {
        tenant.AiActsAlone = string.Join(",", codes.OrderBy(c => c, StringComparer.Ordinal));
        var person = TenantContext.UserOf(ctx);
        Journal.Append(db, tenant, Journal.TrustSet, new JournalEntry
        {
            User = person,
            Actor = person?.Name ?? "",
            Origin = Origin.PERSON,
            Area = Area.NONE,
            EntityType = nameof(Tenant),
            EntityId = tenant.Id.ToString(),
            RecordLabel = label,
            RecordCount = 1,
            Before = Journal.Values(before),
            After = Journal.Values(after),
            Inputs = Journal.Values(("Action", action)),
            Reason = App.Translations.MsgTrustJournalReason,
            Reversible = false,
        });
        db.SaveChanges();
        App.Log.Info($"[Advisors] {tenant.Code}: {tenant.AiActsAlone}.");
    }
}

public static class AdvisorWhy
{
    public const string Operation = "advisor-why";
    public const int MaxAsks = 10;
    private static readonly TimeSpan AskLimit = TimeSpan.FromSeconds(3);
    private static DateTime quietUntil = DateTime.MinValue;

    private static bool MayAsk()
    {
        try
        {
            if (DateTime.UtcNow < quietUntil || !AiGateway.IsConfigured) return false;
            return !Outbound.TestMode || (Uri.TryCreate(AiGateway.BaseUrl, UriKind.Absolute, out var uri) && uri.IsLoopback);
        }
        catch (Exception) { return false; }
    }

    public static string Sentence(string facts)
    {
        if (string.IsNullOrWhiteSpace(facts) || !MayAsk()) return null;
        var cts = new CancellationTokenSource(AskLimit);
        try
        {
            var call = Task.Run(() => AiGateway.Chat(
                "You advise the owner of a small company. From the facts, write one short sentence on why this matters and what to look at. "
                + "Use no numbers, names, e-mail addresses or links. Answer in the language of the facts, with the sentence only.",
                facts, Operation, temperature: 0.3, maxTokens: 200, ct: cts.Token));
            call.ContinueWith(c => { _ = c.Exception; cts.Dispose(); }, TaskScheduler.Default);
            if (!call.Wait(AskLimit))
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                quietUntil = DateTime.UtcNow.AddMinutes(10);
                return null;
            }
            var s = (call.Result ?? "").Trim().Trim('"');
            var ok = s.Length > 0 && s.Length <= 240 && !s.Contains('\n') && !s.Any(char.IsDigit) && !s.Contains('@') && !s.Contains("http", StringComparison.OrdinalIgnoreCase);
            if (!ok) App.Log.Info("[Advisors] the gateway's sentence was thrown away, the rule's stays");
            return ok ? s : null;
        }
        catch (Exception ex)
        {
            quietUntil = DateTime.UtcNow.AddMinutes(10);
            App.Log.Info($"[Advisors] the gateway failed ({ex.GetBaseException().GetType().Name}), the rule's sentence stays");
            return null;
        }
    }
}
