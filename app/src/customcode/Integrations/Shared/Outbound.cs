namespace FlowERP;

using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

public static class Outbound
{

    public static bool TestMode
    {
        get
        {
            var v = Environment.GetEnvironmentVariable("FLOWERP_TEST_MODE");
            return string.Equals(v, "1", StringComparison.Ordinal) || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static bool Allowed(Uri uri) => !TestMode || (uri != null && uri.IsAbsoluteUri && uri.IsLoopback);

    public static bool HostAllowed(string host)
    {
        if (!TestMode) return true;
        var h = (host ?? "").Trim().ToLowerInvariant();
        return h == "localhost" || h == "127.0.0.1" || h == "::1" || h == "[::1]";
    }

    public static void Require(Uri uri, string what)
    {
        if (Allowed(uri)) return;
        var message = $"{what}: a test instance calls only this machine, not {uri?.Host}";
        App.Log.Warning("[Outbound] refused " + message);
        throw new HttpRequestException(string.Format(App.Translations.MsgIntTestModeLocalOnly, what, uri?.Host));
    }

    public static void Require(string url, string what) =>
        Require(Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var uri) ? uri : null, what);

    public static HttpMessageHandler Guard(string what, HttpMessageHandler inner = null) =>
        new GuardHandler(what, inner ?? new HttpClientHandler(), new HttpClientHandler { AllowAutoRedirect = false });

    private sealed class GuardHandler : HttpMessageHandler
    {
        private readonly string what;
        private readonly HttpMessageInvoker follow;
        private readonly HttpMessageInvoker noRedirect;

        public GuardHandler(string what, HttpMessageHandler inner, HttpMessageHandler withoutRedirects)
        {
            this.what = what;
            follow = new HttpMessageInvoker(inner, disposeHandler: true);
            noRedirect = new HttpMessageInvoker(withoutRedirects, disposeHandler: true);
        }

        private HttpMessageInvoker For(HttpRequestMessage request)
        {
            Require(request.RequestUri, what);
            return TestMode ? noRedirect : follow;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            For(request).SendAsync(request, cancellationToken);

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            For(request).Send(request, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing) { follow.Dispose(); noRedirect.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
