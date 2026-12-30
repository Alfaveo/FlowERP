namespace FlowERP;

using System;
using System.Linq;

public static class PartnerTargets
{
    public sealed class Target
    {
        public bool Enabled;
        public string Url = "";
        public string Key = "";
        public string RemoteTenantCode = "";
        public string Source = "";
        public string TenantCode = "";

        public Tenant Tenant;

        public string OutboundHosts;
    }

    public static TenantIntegration Row(AppDatabase db, Tenant tenant, IntegrationPartner partner)
    {
        if (db == null || tenant == null || partner == null)
            return null;
        return db.TenantIntegrationSet.FirstOrDefault(i => i.Tenant == tenant && i.Partner == partner);
    }

    public static Target For(AppDatabase db, Tenant tenant, IntegrationPartner partner, Func<(bool Enabled, string Url, string Key)> fallback = null)
    {
        var row = Row(db, tenant, partner);
        if (row != null)
        {
            return new Target
            {
                Enabled = row.Enabled && !string.IsNullOrWhiteSpace(row.Url),
                Url = row.Url ?? "",
                Key = row.ApiKey ?? "",
                RemoteTenantCode = row.RemoteTenantCode ?? "",
                Source = $"TenantIntegration {tenant.Code}/{partner.Code}",
                TenantCode = tenant.Code,
                Tenant = tenant,
                OutboundHosts = TenantSettings.Of(db, tenant, warn: false)?.OutboundHosts ?? "",
            };
        }
        return new Target { Enabled = false, Source = "none", TenantCode = tenant?.Code ?? "", Tenant = tenant };
    }

    public static Tenant TenantOf(AppDatabase db, ITenantOwned record) => record?.Tenant;
}
