namespace FlowERP;

using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

public static class PartnerHttp
{
    public sealed class Reply
    {
        public int Status;
        public string Reason = "";
        public string Text = "";

        public bool Success => Status >= 200 && Status <= 299;

        public bool Refused => Field(Text, "success", "Success") is JsonElement v && v.ValueKind == JsonValueKind.False;

        public string Message => MessageOf(Text);
    }

    public static string MessageOf(string body) =>
        Field(body, "message", "Message") is JsonElement v && v.ValueKind == JsonValueKind.String ? PlainText(v.GetString()) : "";

    private static readonly Regex Tag = new Regex(@"<[^<>]*>", RegexOptions.Compiled);
    private static readonly Regex Address = new Regex(@"(?i)\b(?:(?:https?|ftp|file|mailto|javascript|vbscript|data):\S+|www\.\S+)", RegexOptions.Compiled);
    private static readonly Regex NotPlain = new Regex(@"[^\p{L}\p{N}\s.,:;'""/%+=?()\-]", RegexOptions.Compiled);
    private static readonly Regex Spaces = new Regex(@"\s+", RegexOptions.Compiled);

    public static string PlainText(string text)
    {
        var s = text ?? "";
        for (var i = 0; i < 5; i++)
        {
            var decoded = WebUtility.HtmlDecode(s);
            if (decoded == s) break;
            s = decoded;
        }
        s = s.Normalize(NormalizationForm.FormKC);
        s = Tag.Replace(s, " ");
        s = Address.Replace(s, "(link removed)");
        s = NotPlain.Replace(s, " ");
        s = Spaces.Replace(s, " ").Trim();
        return s.Length > 300 ? s.Substring(0, 297) + "..." : s;
    }

    public static string Plain(int status, string body)
    {
        var message = MessageOf(body);
        if (message.Length > 0)
            return message;
        if (status < 200 || status > 299)
            return App.Translations.MsgIntNoMessage;
        return IsJsonObject(body) ? RefusedWithoutMessage : App.Translations.MsgIntFailUnreadable;
    }

    private static bool IsJsonObject(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body ?? "");
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    public static string RefusedWithoutMessage => App.Translations.MsgIntRefusedNoMessage;

    public static string Failure(Exception ex, string what)
    {
        var e = ex is AggregateException agg && agg.InnerException != null ? agg.InnerException : ex;
        if (e == null)
            return "";
        var category = Category(e);
        if (category == null)
            return e.Message;
        App.Log.Warning($"[Outbound] {what}: {category} - {e.GetType().Name}: {Short(OneLine(e.Message))}{(e.InnerException != null ? " / " + Short(OneLine(e.InnerException.Message)) : "")}");
        return category;
    }

    private static string Category(Exception e)
    {
        if (e is OutboundRefusedException)
            return null;
        if (e is OperationCanceledException || e is TimeoutException)
            return App.Translations.MsgIntFailTimeout;
        if (e is HttpRequestException || e is System.IO.IOException || e is System.Net.Sockets.SocketException)
            return App.Translations.MsgIntFailConnection;
        if (e is JsonException)
            return App.Translations.MsgIntFailUnreadable;

        if ((e.GetType().Namespace ?? "").StartsWith("Alfaveo.", StringComparison.Ordinal))
        {
            for (var inner = e.InnerException; inner != null; inner = inner.InnerException)
                if (Category(inner) is string c)
                    return c;
            return App.Translations.MsgIntFailCall;
        }
        return null;
    }

    private static readonly Regex HostForm = new Regex(@"^[A-Za-z0-9.-]{1,253}$", RegexOptions.Compiled);

    public static string HostName(string host) => host != null && HostForm.IsMatch(host) ? host : "";

    private static string OneLine(string s) => (s ?? "").Replace("\r", " ").Replace("\n", " ");

    private static readonly ConcurrentDictionary<int, HttpClient> Clients = new ConcurrentDictionary<int, HttpClient>();

    public static Reply Post(string baseUrl, string path, string json, string apiKey, int timeoutSeconds = 20, PartnerTargets.Target target = null)
    {
        var uri = new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), path);
        OutboundUrls.RequireTestMode(uri.AbsoluteUri, "the partner");
        if (!OutboundUrls.Allowed(uri.AbsoluteUri, target))
            throw new InvalidOperationException(string.Format(App.Translations.MsgIntHostNotAllowed, "the partner", uri.Host));
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (!string.IsNullOrEmpty(apiKey))
            request.Headers.Add("jv-api-key", apiKey);
        var client = Clients.GetOrAdd(timeoutSeconds, s => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(s) });
        using var response = client.SendAsync(request).GetAwaiter().GetResult();
        var status = (int)response.StatusCode;
        if (status >= 300 && status <= 399)
        {

            var to = response.Headers.Location is Uri at && at.IsAbsoluteUri ? HostName(at.IdnHost) : HostName(uri.Host);
            throw new InvalidOperationException(to.Length > 0
                ? string.Format(App.Translations.MsgIntRedirectNotFollowed, uri.Host, status, to)
                : string.Format(App.Translations.MsgIntRedirectNotFollowedNoHost, uri.Host, status));
        }
        return new Reply
        {
            Status = status,
            Reason = response.ReasonPhrase ?? "",
            Text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult() ?? "",
        };
    }

    public static void Deliver(string baseUrl, string path, string json, string apiKey)
    {
        var reply = Post(baseUrl, path, json, apiKey);
        if (!reply.Success || reply.Refused)
            App.Log.Warning($"[Partner] {path} answered {reply.Status}{(reply.Refused ? " (refused)" : "")}: {Short(reply.Text)}");
        if (!reply.Success)
            throw new InvalidOperationException($"{reply.Status} {Plain(reply.Status, reply.Text)}");
        if (reply.Refused)
        {
            var message = reply.Message;
            throw new InvalidOperationException(message.Length > 0 ? string.Format(App.Translations.MsgIntPartnerRefused, message) : RefusedWithoutMessage);
        }
    }

    public static string Short(string s) => (s ?? "").Length > 300 ? s.Substring(0, 300) : s ?? "";

    private static JsonElement? Field(string json, params string[] names)
    {
        try
        {
            using var doc = JsonDocument.Parse(json ?? "");
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            foreach (var name in names)
                if (doc.RootElement.TryGetProperty(name, out var value))
                    return value.Clone();
        }
        catch (JsonException) { }
        return null;
    }
}
