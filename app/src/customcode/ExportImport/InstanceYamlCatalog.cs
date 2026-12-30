namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static InstanceYamlIo;
using static Yaml;
using static YField;

public static class InstanceYamlCatalog
{
    public static void Register(YCtx c, List<YSection> sections)
    {
        YRecord BomLine(string kind, Type type) => InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = kind,
            Type = type,
            KeyYaml = "item",
            Upsert = true,
            KeyOf = (x, e) => x.KeyOf("bom", YCtx.Get(e, "BillOfMaterials")) + "/" + ((Item)YCtx.Get(e, "Item"))?.Code,
            KeyOfNode = (x, n, parent) => parent + "/" + Str(n, "item"),
        }.F(R("item", "Item", "item").Req(), D("quantity", "Quantity")));

        var bom = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "bom",
            Type = typeof(BillOfMaterials),
            KeyYaml = "name",
            Tenant = true,
            Upsert = true,
            Stamp = true,
            KeyOf = (x, e) => ((BillOfMaterials)e).Name,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.BillOfMaterialsSet),
        }.F(S("name", "Name").Req(), D("productionDurationDays", "ProductionDurationDays"), D("productionDurationHours", "ProductionDurationHours"), C("reviewStatus", "ReviewStatus"))
         .C("inputs", BomLine("bomInput", typeof(BillOfMaterialsInput)), "BillOfMaterials", (x, e) => ((BillOfMaterials)e).Inputs)
         .C("outputs", BomLine("bomOutput", typeof(BillOfMaterialsOutput)), "BillOfMaterials", (x, e) => ((BillOfMaterials)e).Outputs));

        sections.Add(new YSection
        {
            Path = "billsOfMaterials",
            Module = TenantModules.Production,
            Rec = bom,
            Select = x => bom.All(x),
        });
    }
}
