namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public static class AiGateway
{

    public const string AppTag = "FlowERP";
    public const string UserAgent = "FlowERP/1.3";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }

    public sealed class Config
    {
        public bool Enabled;
        public string BaseUrl = "";
        public string ApiKey = "";
        public string Model = "";
    }

    private static readonly AsyncLocal<Config> CurrentConfig = new AsyncLocal<Config>();

    public static Config FromSettings(Settings s)
    {
        if (s != null && s.AiEnabled)
        {
            var url = CleanUrl(s.AiGatewayUrl);
            var key = !string.IsNullOrWhiteSpace(s.AiGatewayApiKey) ? s.AiGatewayApiKey.Trim() : (Environment.GetEnvironmentVariable("JV_AI_GATEWAY_KEY") ?? "").Trim();
            var model = (s.AiGatewayModel ?? "").Trim();
            return new Config { Enabled = true, BaseUrl = url, ApiKey = key, Model = model };
        }
        var testUrl = Environment.GetEnvironmentVariable("FLOWERP_TEST_AI_URL");
        if (!string.IsNullOrWhiteSpace(testUrl))
        {
            return new Config
            {
                Enabled = true,
                BaseUrl = CleanUrl(testUrl),
                ApiKey = (Environment.GetEnvironmentVariable("FLOWERP_TEST_AI_KEY") ?? "test-key").Trim(),
                Model = (Environment.GetEnvironmentVariable("FLOWERP_TEST_AI_MODEL") ?? "test-model").Trim(),
            };
        }
        return new Config { Enabled = false };
    }

    private static string CleanUrl(string raw)
    {
        var url = (raw ?? "").Trim().TrimEnd('/');
        return url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? url.Substring(0, url.Length - 3) : url;
    }

    public static IDisposable Scope(Settings settings)
    {
        var previous = CurrentConfig.Value;
        CurrentConfig.Value = FromSettings(settings);
        return new ScopeGuard(previous);
    }

    public static IDisposable Scope(AppDatabase db, Tenant tenant) => Scope(TenantSettings.Of(db, tenant, warn: false));
    public static IDisposable Scope(AppDatabase db, IBusinessContext<UserProfile> ctx) => Scope(TenantSettings.Of(db, ctx));

    private sealed class ScopeGuard : IDisposable
    {
        private readonly Config previous;
        public ScopeGuard(Config previous) => this.previous = previous;
        public void Dispose() => CurrentConfig.Value = previous;
    }

    private static Config Effective() => CurrentConfig.Value ?? FromSettings(null);

    public static string BaseUrl => Effective().BaseUrl;

    public static string Model => string.IsNullOrWhiteSpace(Effective().Model) ? null : Effective().Model;

    private static string Key => string.IsNullOrWhiteSpace(Effective().ApiKey) ? null : Effective().ApiKey;

    private static bool ConfigReady(Config c) =>
        c != null && c.Enabled && c.BaseUrl.Length > 0 && !string.IsNullOrWhiteSpace(c.ApiKey) && !string.IsNullOrWhiteSpace(c.Model) && AddressAllowed(c.BaseUrl);

    public static bool IsConfigured => ConfigReady(Effective());

    public static bool IsConfiguredFor(Settings settings) => ConfigReady(FromSettings(settings));
    public static bool IsConfiguredFor(AppDatabase db, Tenant tenant) => ConfigReady(FromSettings(TenantSettings.Of(db, tenant, warn: false)));
    public static bool IsConfiguredFor(AppDatabase db, IBusinessContext<UserProfile> ctx) => ConfigReady(FromSettings(TenantSettings.Of(db, ctx)));

    private static string AddressProblem(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme == Uri.UriSchemeHttps) return null;
            if (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback && TestModeOn()) return null;
        }
        return $"AI gateway URL must start with https:// (Settings > Connections; plain http only to localhost on a test instance): {Shown(url)}";
    }

    private static string Shown(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.Scheme + "://" + uri.Host + (uri.IsDefaultPort ? "" : ":" + uri.Port)
            : "not an absolute address";

    private static bool TestModeOn()
    {
        try { return Outbound.TestMode; } catch (Exception) { return false; }
    }

    private static string warnedAddress;

    private static bool AddressAllowed(string url = null)
    {
        url ??= BaseUrl;
        var problem = AddressProblem(url);
        if (problem == null) return true;
        if (warnedAddress != url)
        {
            warnedAddress = url;
            try { App.Log.Warning("[AI] " + problem); } catch (Exception) { }
        }
        return false;
    }

    private static void RequireConfigured()
    {
        var c = Effective();
        if (!c.Enabled)
            throw new AiGatewayException("AI gateway is off in Settings > Connections - no AI call can be made.", AiGatewayErrorKind.Config);
        if (c.BaseUrl.Length == 0)
            throw new AiGatewayException("AI gateway URL is empty (Settings > Connections, e.g. https://ai.example.invalid).", AiGatewayErrorKind.Config);
        var problem = AddressProblem(c.BaseUrl);
        if (problem != null)
            throw new AiGatewayException(problem, AiGatewayErrorKind.Config);
        if (string.IsNullOrWhiteSpace(c.ApiKey))
            throw new AiGatewayException("AI gateway API key is empty (Settings > Connections).", AiGatewayErrorKind.Config);
        if (string.IsNullOrWhiteSpace(c.Model))
            throw new AiGatewayException("AI gateway model is empty (Settings > Connections).", AiGatewayErrorKind.Config);
    }

    public static string FromDocument(byte[] document, string mimeType, string prompt, string operation,
        double temperature = 0.2, int maxTokens = 20000, bool json = true, CancellationToken ct = default)
    {
        RequireConfigured();
        var model = Model;
        var content = new List<object>
        {
            new Dictionary<string, object>
            {
                ["type"] = "file",
                ["file"] = new Dictionary<string, object>
                {
                    ["file_data"] = "data:" + (string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType)
                        + ";base64," + Convert.ToBase64String(document ?? Array.Empty<byte>()),
                },
            },
            new Dictionary<string, object> { ["type"] = "text", ["text"] = prompt ?? "" },
        };
        var payload = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = new List<object> { new Dictionary<string, object> { ["role"] = "user", ["content"] = content } },
            ["max_tokens"] = maxTokens,
            ["temperature"] = temperature,
            ["stream"] = false,
            ["drop_params"] = true,
        };
        if (json)
            payload["response_format"] = new Dictionary<string, object> { ["type"] = "json_object" };
        return Send(payload, model, operation, ct);
    }

    public static string Chat(string system, string user, string operation, string model = null,
        double temperature = 0.2, int maxTokens = 8000, bool json = false, CancellationToken ct = default)
    {
        RequireConfigured();
        model = string.IsNullOrWhiteSpace(model) ? Model : model.Trim();
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(system))
            messages.Add(new Dictionary<string, object> { ["role"] = "system", ["content"] = system });
        messages.Add(new Dictionary<string, object> { ["role"] = "user", ["content"] = user ?? "" });
        var payload = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = messages,
            ["max_tokens"] = maxTokens,
            ["temperature"] = temperature,
            ["stream"] = false,
            ["drop_params"] = true,
        };
        if (json)
            payload["response_format"] = new Dictionary<string, object> { ["type"] = "json_object" };
        return Send(payload, model, operation, ct);
    }

    public static string FromText(string prompt, string operation, double temperature = 0.1, int maxTokens = 8000, bool json = true, CancellationToken ct = default)
    {
        RequireConfigured();
        var model = Model;
        var payload = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = new List<object> { new Dictionary<string, object> { ["role"] = "user", ["content"] = prompt ?? "" } },
            ["max_tokens"] = maxTokens,
            ["temperature"] = temperature,
            ["stream"] = false,
            ["drop_params"] = true,
        };
        if (json)
            payload["response_format"] = new Dictionary<string, object> { ["type"] = "json_object" };
        return Send(payload, model, operation, ct);
    }

    private static readonly JsonSerializerOptions PayloadJson = new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string Send(Dictionary<string, object> payload, string model, string operation, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/v1/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        request.Headers.TryAddWithoutValidation("x-litellm-tags", string.Join(",", Tags(model, operation)));
        request.Content = new StringContent(JsonSerializer.Serialize(payload, PayloadJson), Encoding.UTF8, "application/json");

        var started = DateTime.UtcNow;
        HttpResponseMessage response;
        string body;
        try
        {
            response = Http.SendAsync(request, ct).GetAwaiter().GetResult();
            body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new AiGatewayException($"AI gateway timed out (model={model}, op={operation}).", AiGatewayErrorKind.Timeout, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiGatewayException($"AI gateway not reachable at {Shown(BaseUrl)} (network/DNS/TLS): {ex.Message}", AiGatewayErrorKind.Network, ex);
        }
        var ms = (long)(DateTime.UtcNow - started).TotalMilliseconds;

        if (!response.IsSuccessStatusCode)
        {
            var kind = response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden ? AiGatewayErrorKind.Auth
                : (int)response.StatusCode == 429 ? AiGatewayErrorKind.RateLimit
                : (int)response.StatusCode >= 500 ? AiGatewayErrorKind.Server
                : AiGatewayErrorKind.Http;
            throw new AiGatewayException($"AI gateway error {(int)response.StatusCode} (model={model}, op={operation}): {Snippet(body)}", kind) { StatusCode = response.StatusCode };
        }

        string text = null, finish = null;
        long? tokensIn = null, tokensOut = null;
        decimal? costUsd = null;
        if (response.Headers.TryGetValues("x-litellm-response-cost", out var costHeaders))
            foreach (var h in costHeaders)
                if (decimal.TryParse(h, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed >= 0m)
                { costUsd = parsed; break; }
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                if (choice.TryGetProperty("finish_reason", out var f) && f.ValueKind == JsonValueKind.String) finish = f.GetString();
                if (choice.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String) text = c.GetString();
            }
            if (root.TryGetProperty("usage", out var usage))
            {
                if (usage.TryGetProperty("prompt_tokens", out var pt) && pt.ValueKind == JsonValueKind.Number) tokensIn = pt.GetInt64();
                if (usage.TryGetProperty("completion_tokens", out var ctk) && ctk.ValueKind == JsonValueKind.Number) tokensOut = ctk.GetInt64();
                if (!costUsd.HasValue && usage.TryGetProperty("cost", out var uc) && uc.ValueKind == JsonValueKind.Number && uc.GetDecimal() >= 0m) costUsd = uc.GetDecimal();
            }
        }
        catch (JsonException ex)
        {
            throw new AiGatewayException($"AI gateway answer is not JSON (model={model}): {Snippet(body)}", AiGatewayErrorKind.Parse, ex);
        }

        AiUsage.Record(operation, tokensIn, tokensOut, costUsd);
        App.Log.Debug($"[AI] gateway model={model} op={operation} finish={finish ?? "n/a"} in={tokensIn?.ToString() ?? "n/a"} out={tokensOut?.ToString() ?? "n/a"} cost={costUsd?.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) ?? "unpriced"} chars={text?.Length ?? 0} httpMs={ms}");

        if (text == null)
            throw new AiGatewayException($"AI gateway returned no answer (model={model}, op={operation}).", AiGatewayErrorKind.Empty);
        if (string.Equals(finish, "length", StringComparison.OrdinalIgnoreCase))
            throw new AiGatewayException($"The answer was cut off at max_tokens (model={model}, op={operation}) - a cut-off answer is not used.", AiGatewayErrorKind.Truncated);
        if (string.Equals(finish, "content_filter", StringComparison.OrdinalIgnoreCase) || (string.IsNullOrWhiteSpace(text) && finish != "stop"))
            throw new AiGatewayException($"The model refused or returned nothing (finish_reason={finish ?? "n/a"}, model={model}, op={operation}).", AiGatewayErrorKind.Refused);
        return text;
    }

    public static string[] Tags(string model, string operation)
    {
        var tags = new List<string> { AppTag };
        var slash = (model ?? "").IndexOf('/');
        if (slash > 0) tags.Add("provider:" + model.Substring(0, slash));
        var company = AiUsage.CompanyCode;
        if (!string.IsNullOrWhiteSpace(company)) tags.Add("tenant:" + company);
        if (!string.IsNullOrWhiteSpace(operation)) tags.Add("op:" + new string(operation.Where(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.').ToArray()));
        return tags.ToArray();
    }

    public static string StripFence(string text)
    {
        var t = (text ?? "").Trim();
        if (!t.StartsWith("```")) return t;
        var firstLine = t.IndexOf('\n');
        var last = t.LastIndexOf("```", StringComparison.Ordinal);
        return firstLine > 0 && last > firstLine ? t.Substring(firstLine + 1, last - firstLine - 1).Trim() : t.Trim('`').Trim();
    }

    private static string Snippet(string text, int max = 1000) =>
        string.IsNullOrEmpty(text) ? "" : text.Length <= max ? text : text.Substring(0, max) + "...(truncated)";
}

public enum AiGatewayErrorKind { Config, Auth, RateLimit, Timeout, Network, Server, Http, Parse, Empty, Truncated, Refused }

public sealed class AiGatewayException : Exception
{
    public AiGatewayException(string message, AiGatewayErrorKind kind, Exception inner = null) : base(message, inner) { Kind = kind; }
    public AiGatewayErrorKind Kind { get; }
    public HttpStatusCode? StatusCode { get; init; }
}
