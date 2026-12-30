namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static Yaml;

public static class TenantReadiness
{
    public sealed class Item
    {
        public string Code = "";
        public string Text = "";
        public bool Ok;
    }

    private static readonly string[] AiSteps = { "AI_WRITE", "AI_ASSESSMENT" };

    public static List<Item> Check(AppDatabase db, Tenant tenant, Dictionary<string, object> root = null)
    {
        var items = new List<Item>();
        var fileProcesses = root == null ? new List<ProcessYaml.ProcessDto>() : ProcessYaml.Parse(root).Where(p => !p.Archived).ToList();
        var dbProcesses = tenant == null ? new List<Process>() : ProcessQuery.Live(db, tenant);

        var features = new HashSet<string>(fileProcesses.SelectMany(p => ProcessFeatures.Parse(p.Features))
            .Concat(dbProcesses.SelectMany(p => ProcessFeatures.Parse(p.Features))), StringComparer.OrdinalIgnoreCase);
        var types = new List<DocumentType> { DocumentType.SALE, DocumentType.INVOICE, DocumentType.CREDIT_NOTE };
        if (features.Contains(ProcessFeatures.Offers)) types.Add(DocumentType.OFFER);
        if (features.Contains(ProcessFeatures.Orders)) types.Add(DocumentType.ORDER);
        if (features.Contains(ProcessFeatures.Enquiries)) types.Add(DocumentType.ENQUIRY);
        if (features.Contains(ProcessFeatures.DeliveryNotes)) types.Add(DocumentType.DELIVERY_NOTE);
        var fileSeries = Seq(root, "numberSeries").Select(s => Str(s, "docType").Trim().ToUpperInvariant()).ToList();
        var ensured = root != null;
        foreach (var type in types)
            items.Add(new Item
            {
                Code = "series." + type.Code,
                Text = string.Format(App.Translations.TenantReadinessSeries, type.Code),
                Ok = ensured || fileSeries.Contains(type.Code) || (tenant != null && NumberSeriesService.Find(db, tenant, type) != null),
            });

        items.Add(new Item
        {
            Code = "process",
            Text = App.Translations.TenantReadinessProcess,
            Ok = fileProcesses.Any(p => p.Kind != ProcessKind.PURCHASE.Code) || (tenant != null && ProcessQuery.DefaultFor(db, tenant) != null),
        });

        var t = Map(root, "tenant");
        var fileCurrencies = Seq(root, "currencies").Select(c => Str(c, "code").Trim().ToUpperInvariant()).ToList();
        var code = Str(t, "currency").Trim().ToUpperInvariant();
        if (code.Length == 0) code = Currencies.DefaultOf(db, tenant)?.Code ?? "";
        items.Add(new Item
        {
            Code = "currency",
            Text = string.Format(App.Translations.TenantReadinessCurrency, code),
            Ok = code.Length > 0 && (fileCurrencies.Contains(code) || Currencies.ByCode(db, code) != null),
        });
        var fileDefault = Seq(root, "priceLists").Any(p => BoolOf(p, "default", false) && string.Equals(Str(p, "currency").Trim(), code, StringComparison.OrdinalIgnoreCase));
        items.Add(new Item
        {
            Code = "priceList",
            Text = string.Format(App.Translations.TenantReadinessPriceList, code),
            Ok = code.Length > 0 && (fileDefault || Scope.Stamped(tenant, db.CustomerServicePriceListSet).ToList()
                .Any(l => l.IsDefault && l.Currency != null && l.Currency.Code == code)),
        });

        var processIds = new HashSet<Guid>(dbProcesses.Select(p => p.Id));
        var usesAi = fileProcesses.Any(p => p.Templates.Any(x => !x.Archived && AiSteps.Contains(x.Step)))
            || (processIds.Count > 0 && db.DefaultActivitySet.ToList().Any(x => x.Process != null && processIds.Contains(x.Process.Id) && !x.Archived
                && x.StepOperation != null && AiSteps.Contains(x.StepOperation.Code)));
        if (usesAi)
            items.Add(new Item { Code = "ai", Text = App.Translations.TenantReadinessAi, Ok = AiGateway.IsConfiguredFor(db, tenant) });
        return items;
    }
}
