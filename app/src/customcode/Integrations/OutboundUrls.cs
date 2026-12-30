namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class OutboundUrls
{
    public static bool Allowed(string url, Tenant tenant = null, AppDatabase db = null) => Allowed(url, Configured(tenant, db));

    public static bool Allowed(string url, PartnerTargets.Target target) =>
        Allowed(url, target?.OutboundHosts ?? Configured(target?.Tenant, null));

    private static bool Allowed(string url, string configured)
    {
        url = (url ?? "").Trim();
        if (url.Length == 0 || Internal(url))
            return true;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return false;
        var host = uri.Host.ToLowerInvariant();
        return HostsOf(configured).Any(pattern => Matches(host, pattern));
    }

    public static void Require(string url, string what, Tenant tenant = null, AppDatabase db = null) =>
        Require(url, what, Allowed(url, tenant, db));

    public static void Require(string url, string what, PartnerTargets.Target target) =>
        Require(url, what, Allowed(url, target));

    private static void Require(string url, string what, bool allowed)
    {
        if (allowed)
            return;
        var text = (url ?? "").Trim();
        var host = Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri.Host : text;
        var message = $"{what}: the host {host} is not allowed (Settings > Connections > Allowed outbound hosts)";
        App.Log.Warning("[Outbound] not allowed " + message);
        throw new OutboundRefusedException(string.Format(App.Translations.MsgIntHostNotAllowed, what, host));
    }

    public static void RequireTestMode(string url, string what)
    {
        try { Outbound.Require(url, what); }
        catch (System.Net.Http.HttpRequestException ex) { throw new OutboundRefusedException(ex.Message); }
    }

    private static bool Internal(string url) =>
        string.Equals(url, "crm://sale.push", StringComparison.OrdinalIgnoreCase) || string.Equals(url, "makej://sale.send", StringComparison.OrdinalIgnoreCase);

    private static string Configured(Tenant tenant, AppDatabase db) =>
        tenant?.Settings?.OutboundHosts
            ?? (db != null ? TenantSettings.Of(db, tenant, warn: false)?.OutboundHosts : null)
            ?? "";

    private static List<string> HostsOf(string configured)
    {
        var hosts = new List<string>();
        configured ??= "";
        foreach (var h in configured.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            hosts.Add(h.Trim().ToLowerInvariant());
        if (Outbound.TestMode)
        {
            var envHosts = Environment.GetEnvironmentVariable("FLOWERP_OUTBOUND_HOSTS") ?? "";
            foreach (var h in envHosts.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                hosts.Add(h.Trim().ToLowerInvariant());
        }
        return hosts;
    }

    private static bool Matches(string host, string pattern) =>
        pattern.StartsWith("*.", StringComparison.Ordinal)
            ? host.EndsWith(pattern.Substring(1), StringComparison.Ordinal) && host.Length > pattern.Length - 1
            : host == pattern;

    public static bool Unchanged(AppDatabase db, DefaultActivity template)
    {
        if (template == null)
            return true;
        var id = template.Id;
        var stored = db.DefaultActivitySet.Where(t => t.Id == id).Select(t => t.ApiUrl).FirstOrDefault() ?? "";
        return string.Equals((template.ApiUrl ?? "").Trim(), stored.Trim(), StringComparison.Ordinal);
    }

    public static bool Unchanged(AppDatabase db, TenantIntegration integration)
    {
        if (integration == null)
            return true;
        var id = integration.Id;
        var stored = db.TenantIntegrationSet.Where(i => i.Id == id).Select(i => i.Url).FirstOrDefault() ?? "";
        return string.Equals((integration.Url ?? "").Trim(), stored.Trim(), StringComparison.Ordinal);
    }
}

public sealed class OutboundRefusedException : System.Net.Http.HttpRequestException
{
    public OutboundRefusedException(string message) : base(message) { }
}
