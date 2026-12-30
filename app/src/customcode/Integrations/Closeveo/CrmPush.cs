namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Text.Json;
using lib = Alfaveo.FlowErp.Client;

public static class CrmPush
{
    private const string Path = "api/v1/erp/push";

    public static Func<(string Url, string Key)> Config = () => (null, null);

    public static PartnerTargets.Target TargetFor(AppDatabase db, Tenant tenant) =>
        PartnerTargets.For(db, tenant, IntegrationPartner.CLOSEVEO);

    public static string Push(AppDatabase db, string kind, Guid id)
    {
        var tenant = TenantOfRecord(db, kind, id);
        var target = TargetFor(db, tenant);
        var url = target.Url;
        var key = target.Key;
        if (!target.Enabled || string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key))
        {
            throw new BusinessException(string.Format(App.Translations.MsgIntCrmNotConfigured, tenant?.Code));
        }

        var changes = V1ChangesHandler.Read(db, Scope(kind, id), tenant);
        var crmTenant = string.IsNullOrWhiteSpace(target.RemoteTenantCode) ? tenant.Code : target.RemoteTenantCode.Trim();
        var body = JsonSerializer.Serialize(new { system = "FlowERP", tenant = crmTenant, kind, erpId = id.ToString(), changes });
        PartnerHttp.Reply reply;
        try
        {
            reply = PartnerHttp.Post(url, Path, body, key, timeoutSeconds: 60, target: target);
        }
        catch (Exception ex)
        {
            App.Log.Warning($"[Closeveo] push {kind} {id} failed: {ex.Message}");
            throw new BusinessException(string.Format(App.Translations.MsgIntCrmNoAnswer, PartnerHttp.Failure(ex, "Closeveo push")));
        }

        var message = reply.Message;
        if (!reply.Success || reply.Refused)
        {
            App.Log.Warning($"[Closeveo] push {kind} {id} refused ({reply.Status}): {PartnerHttp.Short(reply.Text)}");
            throw new BusinessException(string.Format(App.Translations.MsgIntCrmRefused, reply.Status, PartnerHttp.Plain(reply.Status, reply.Text)));
        }
        App.Log.Info($"[Closeveo] push {kind} {id}: {message}");
        return string.IsNullOrWhiteSpace(message) ? App.Translations.MsgIntCrmSent : message;
    }

    public static Tenant TenantOfRecord(AppDatabase db, string kind, Guid id)
    {
        ITenantOwned record = null;
        switch (kind)
        {
            case "company": record = db.CompanySet.FirstOrDefault(c => c.Id == id); break;
            case "pricelist": record = db.CustomerServicePriceListSet.FirstOrDefault(l => l.Id == id); break;
            case "sale": record = db.SaleSet.FirstOrDefault(x => x.Id == id); break;
        }
        if (record == null)
            throw new BusinessException($"Send to Closeveo: no {kind} {id}.");
        return record.Tenant
            ?? throw new BusinessException(string.Format(App.Translations.MsgIntCrmNoTenant, kind));
    }

    public static lib.Models.Sync.ChangeRequest Scope(string kind, Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new BusinessException(App.Translations.MsgIntCrmNotSaved);
        }

        switch (kind)
        {
            case "company": return new lib.Models.Sync.ChangeRequest { CompanyIds = new List<Guid> { id } };
            case "pricelist": return new lib.Models.Sync.ChangeRequest { PriceListIds = new List<Guid> { id } };
            case "sale": return new lib.Models.Sync.ChangeRequest { SaleIds = new List<Guid> { id } };
            default: throw new BusinessException($"Send to Closeveo knows company, pricelist and sale, not '{kind}'.");
        }
    }
}
