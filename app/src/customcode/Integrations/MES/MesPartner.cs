namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

public static class MesPartner
{
    public const string PathUpsert = "api/production-order-upsert";
    public const string PathAtp = "api/atp-quote";

    public static PartnerTargets.Target Target(AppDatabase db, Tenant tenant) =>
        PartnerTargets.For(db, tenant, IntegrationPartner.MES);

    public static JsonElement Call(PartnerTargets.Target target, string path, object payload)
    {
        if (target == null || !target.Enabled)
            throw new BusinessException(App.Translations.MsgIntMesNone);
        PartnerHttp.Reply reply;
        try
        {
            reply = PartnerHttp.Post(target.Url, path, JsonSerializer.Serialize(payload, payload.GetType()), target.Key, target: target);
        }
        catch (Exception ex)
        {
            App.Log.Warning($"[MES] {path} not reachable: {ex.Message}");
            throw new BusinessException(string.Format(App.Translations.MsgIntMesUnreachable, PartnerHttp.Failure(ex, "MES " + path)));
        }

        JsonElement root;
        try { root = JsonDocument.Parse(reply.Text).RootElement.Clone(); }
        catch (JsonException)
        {
            App.Log.Warning($"[MES] {path} answered {reply.Status} without JSON: {PartnerHttp.Short(reply.Text)}");
            throw new BusinessException(string.Format(App.Translations.MsgIntMesAnswered, reply.Status, PartnerHttp.Plain(reply.Status, reply.Text)));
        }
        if (reply.Status >= 400 || (root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.False))
        {
            App.Log.Warning($"[MES] {path} refused ({reply.Status}): {PartnerHttp.Short(reply.Text)}");

            throw new BusinessException(reply.Status >= 300
                ? string.Format(App.Translations.MsgIntMesAnswered, reply.Status, PartnerHttp.Plain(reply.Status, reply.Text))
                : string.Format(App.Translations.MsgIntMesRefused, PartnerHttp.Plain(reply.Status, reply.Text)));
        }
        return root.TryGetProperty("result", out var result) ? result : root;
    }

    public static readonly PartnerQueue Queue = new PartnerQueue("MES", "the MES", null, () => BackgroundLoop.Wake<MesPartnerLoop>(TimeSpan.FromMilliseconds(500)));

    public static void Enqueue(PartnerTargets.Target target, string path, object payload, string key)
    {
        if (target == null || !target.Enabled)
        {
            App.Log.Debug($"[MES] off - not sent: {key}");
            return;
        }
        Queue.Enqueue(path, JsonSerializer.Serialize(payload, payload.GetType()), key, target.Url, target.Key, $" ({target.Source})");
    }

    public static object StatusHandler(AppDatabase db, string body) => MesProduction.ApplyStatus(db, Read(body));

    public static object OperationCompletedHandler(AppDatabase db, string body) => MesProduction.ApplyOperationCompleted(db, Read(body));

    public static object DoneHandler(AppDatabase db, string body) => MesProduction.ApplyDone(db, Read(body));

    private static JsonElement Read(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) throw new BusinessException("The request body is empty.");
        try { return JsonDocument.Parse(body).RootElement.Clone(); }
        catch (JsonException ex) { throw new BusinessException("The request body is not JSON: " + ex.Message); }
    }

    public static string Str(JsonElement o, string name)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText();
    }

    public static decimal Dec(JsonElement o, string name, decimal fallback = 0)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDecimal();
        if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d)) return d;
        return fallback;
    }

    public static DateTime? Date(JsonElement o, string name)
    {
        var s = Str(o, name);
        return !string.IsNullOrWhiteSpace(s) && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateTime?)null;
    }

    public static Dictionary<string, decimal> Lines(JsonElement o, string name)
    {
        var result = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return result;
        foreach (var line in arr.EnumerateArray())
        {
            var code = Str(line, "itemCode");
            if (string.IsNullOrWhiteSpace(code)) continue;
            result[code.Trim()] = (result.TryGetValue(code.Trim(), out var q) ? q : 0) + Dec(line, "quantity");
        }
        return result;
    }
}

public sealed class MesPartnerLoop : PartnerQueueLoop
{
    protected override PartnerQueue Queue => MesPartner.Queue;
}
