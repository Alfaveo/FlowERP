namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;

public static class FaktAppShortList
{
    public sealed class Head
    {
        public string Id = "";
        public string ExternalId = "";
        public string Number = "";

        public bool Skipped;
    }

    private static readonly HttpClient Http = new HttpClient(Outbound.Guard("FaktApp", new HttpClientHandler { AllowAutoRedirect = false })) { Timeout = TimeSpan.FromSeconds(60) };

    public static List<Head> Of(PartnerTargets.Target target, string segment, int limit) =>
        Page(target, segment, 0, limit, out _).Where(h => !h.Skipped).ToList();

    public static List<Head> All(PartnerTargets.Target target, string segment, int pageSize = 500, int maxPages = 100)
    {
        var all = new List<Head>();
        for (var page = 0; page < maxPages; page++)
        {
            var heads = Page(target, segment, page * pageSize, pageSize, out var hasMore);
            all.AddRange(heads);
            if (!hasMore || heads.Count == 0) return all;
        }
        throw new BusinessException($"FaktApp {segment}/list-short: more than {maxPages * pageSize} documents - not all read.");
    }

    public static List<Head> Page(PartnerTargets.Target target, string segment, int offset, int limit, out bool hasMore)
    {
        if (target == null || string.IsNullOrWhiteSpace(target.Url))
            throw new BusinessException("FaktApp has no url.");
        var url = target.Url.TrimEnd('/') + $"/api/v2/{segment}/list-short?Offset={offset}&Limit={limit}";
        OutboundUrls.Require(url, "FaktApp", target);
        OutboundUrls.RequireTestMode(url, "FaktApp");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("jv-api-key", target.Key ?? "");
        using var response = Http.SendAsync(request).GetAwaiter().GetResult();
        var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            App.Log.Warning($"[FaktApp] {segment}/list-short answered {status}: {Short(body)}");
            throw new BusinessException(string.Format(App.Translations.MsgIntFaktAppShortList, segment, $"{status} {PartnerHttp.Plain(status, body)}"));
        }
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        var root = doc.RootElement;
        if (Prop(root, "success") is JsonElement ok && ok.ValueKind == JsonValueKind.False)
        {
            App.Log.Warning($"[FaktApp] {segment}/list-short refused: {Short(body)}");
            throw new BusinessException(string.Format(App.Translations.MsgIntFaktAppShortList, segment, PartnerHttp.Plain((int)response.StatusCode, body)));
        }
        var heads = new List<Head>();
        if (Prop(root, "items") is JsonElement items && items.ValueKind == JsonValueKind.Array)
            foreach (var item in items.EnumerateArray())
            {

                var id = Str(item, "id");
                if (id.Length == 0)
                    continue;
                if (!ValidId(id))
                {
                    App.Log.Warning($"[FaktApp] {segment}/list-short: a row with an id that is no FaktApp id skipped: {Short(id)}");
                    heads.Add(new Head { Skipped = true, ExternalId = ExternalIdOf(Str(item, "externalId")) });
                    continue;
                }
                heads.Add(new Head { Id = id, ExternalId = Str(item, "externalId"), Number = NumberOf(Str(item, "invoiceNumber")) });
            }

        hasMore = Prop(root, "hasMore") is JsonElement more ? more.ValueKind == JsonValueKind.True : heads.Count >= limit;
        return heads;
    }

    public static string Detail(Exception ex)
    {
        var e = ex is AggregateException agg && agg.InnerException != null ? agg.InnerException : ex;
        if (e is Alfaveo.FaktApp.Client.Client.Http.FaktAppApiException api)
        {
            var status = (int)api.StatusCode;
            if (!string.IsNullOrWhiteSpace(api.ResponseBody))
                App.Log.Warning($"[FaktApp] {api.Message} {Short(api.ResponseBody)}");
            return $"{status} {PartnerHttp.Plain(status, api.ResponseBody)}".Trim();
        }
        return PartnerHttp.Failure(e, "FaktApp");
    }

    private static readonly System.Text.RegularExpressions.Regex IdForm = new System.Text.RegularExpressions.Regex(@"^[A-Za-z0-9-]{1,64}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static bool ValidId(string id) => id != null && IdForm.IsMatch(id);

    public static string ExternalIdOf(string externalId) =>
        Guid.TryParseExact((externalId ?? "").Trim(), "D", out var guid) ? guid.ToString() : "";

    public static bool LoggedValidId(string id, string segment)
    {
        if (ValidId(id))
            return true;
        App.Log.Warning($"[FaktApp] {segment}/list: a row with an id that is no FaktApp id skipped: {Short(id)}");
        return false;
    }

    public static string NumberOf(string number)
    {
        var s = PartnerHttp.PlainText(number);
        return s.Length > 60 ? s.Substring(0, 57) + "..." : s;
    }

    private static string Short(string s)
    {
        s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length > 300 ? s.Substring(0, 300) + "…" : s;
    }

    private static JsonElement? Prop(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var p in e.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                return p.Value;
        return null;
    }

    private static string Str(JsonElement e, string name)
    {
        var v = Prop(e, name);
        if (v == null) return "";
        return v.Value.ValueKind == JsonValueKind.String ? v.Value.GetString() ?? "" : v.Value.ValueKind == JsonValueKind.Null ? "" : v.Value.ToString();
    }
}
