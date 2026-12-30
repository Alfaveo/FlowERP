namespace FlowERP;

using System.Collections.Generic;
using System.Linq;
using lib = Alfaveo.FlowErp.Client;

public static class V1ServiceHandler
{
    public static List<lib.Models.Catalogue.ServiceUpsertResult> UpsertHandler(AppDatabase db, string requestBody)
    {
        var request = V1RequestMapper.ReadRequestBody<lib.Models.Catalogue.ServiceUpsert>(requestBody);
        var resolved = ResolveServices(db, request);

        var results = new List<(Service Service, bool Created, string ExternalId)>();
        foreach (var (item, existing, unit) in resolved)
        {
            var service = existing;
            var created = service == null;
            if (created)
            {
                service = db.ServiceSet.Add(new Service
                {
                    Tenant = TenantContext.Current(db),
                    CrmId = item.ExternalId.Trim(),
                    Code = item.Code ?? "",
                    ReviewStatus = ReviewStatus.IS_KNOWN,
                });
            }

            if (created || request.UpdateExisting)
            {
                CopyServiceData(db, item, unit, service, created);
            }

            results.Add((service, created, service.CrmId));
        }

        db.SaveChanges();

        return results.Select(r => new lib.Models.Catalogue.ServiceUpsertResult { ExternalId = r.ExternalId, Id = r.Service.Id, Created = r.Created }).ToList();
    }

    private static List<(lib.Models.Catalogue.ServiceUpsertItem Item, Service Existing, UnitOfMeasure Unit)> ResolveServices(
        AppDatabase db,
        lib.Models.Catalogue.ServiceUpsert request)
    {
        var payloadProblems = new List<string>();
        var units = db.UnitOfMeasureSet.ToList();
        var resolved = new List<(lib.Models.Catalogue.ServiceUpsertItem Item, Service Existing, UnitOfMeasure Unit)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var number = 0;

        foreach (var item in request.Services ?? new List<lib.Models.Catalogue.ServiceUpsertItem>())
        {
            number++;
            var externalId = (item?.ExternalId ?? "").Trim();
            if (externalId.Length == 0)
            {
                payloadProblems.Add($"services[{number}] carries no externalId");
                continue;
            }

            if (!seen.Add(externalId))
            {
                payloadProblems.Add($"externalId '{externalId}' is listed twice");
                continue;
            }

            var existing = FindWritableService(db, externalId);
            if (existing == null && string.IsNullOrWhiteSpace(item.Name))
            {
                payloadProblems.Add($"new service '{externalId}' needs a name");
            }

            var unit = FindUnit(units, item.UnitOfMeasure);
            if (unit == null && (existing == null || request.UpdateExisting))
            {
                payloadProblems.Add($"'{externalId}': unknown unit of measure '{item.UnitOfMeasure}'");
            }

            resolved.Add((item, existing, unit));
        }

        V1RequestMapper.RefuseProblems(payloadProblems, "The service payload could not be resolved");
        return resolved;
    }

    private static Service FindWritableService(AppDatabase db, string externalId)
    {
        var matches = Scope.Writable(db, db.ServiceSet).Where(s => s.CrmId == externalId).ToList();
        return matches.FirstOrDefault(s => s.Tenant != null) ?? matches.FirstOrDefault();
    }

    private static UnitOfMeasure FindUnit(List<UnitOfMeasure> units, string text)
    {
        var unitText = (text ?? "").Trim();
        return units.FirstOrDefault(u => String.Equals(u.Name, unitText, StringComparison.OrdinalIgnoreCase))
            ?? units.FirstOrDefault(u => String.Equals(u.Symbol, unitText, StringComparison.OrdinalIgnoreCase));
    }

    private static void CopyServiceData(AppDatabase db, lib.Models.Catalogue.ServiceUpsertItem item, UnitOfMeasure unit, Service service, bool created)
    {
        service.Name = item.Name ?? service.Name ?? "";
        service.Description = item.Description ?? "";

        if (item.Delivery != null)
            service.Delivery = DeliveryKind.AllEntries.ToList().FirstOrDefault(k => k.Code == item.Delivery.Trim().ToUpperInvariant()) ?? DeliveryKind.NONE;
        service.Type = ServiceType.AllEntries.ToList().FirstOrDefault(t => t.Code == item.Type.ToString()) ?? ServiceType.SERVICE;
        service.BillingFrequency = BillingFrequency.AllEntries.ToList().FirstOrDefault(f => f.Code == item.BillingFrequency.ToString()) ?? BillingFrequency.UNKNOWN;

        service.TaxType = item.TaxType.HasValue
            ? TaxType.AllEntries.ToList().FirstOrDefault(t => t.Code == item.TaxType.Value.ToString()) ?? VatRules.DomesticStandard(db)
            : (created || service.TaxType == null || service.TaxType.Code == TaxType.UNKNOWN.Code ? VatRules.DomesticStandard(db) : service.TaxType);
        if (unit != null)
        {
            service.UnitOfMeasure = unit;
        }
    }
}
