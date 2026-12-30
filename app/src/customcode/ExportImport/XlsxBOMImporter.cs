namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

public static class XlsxBoMImporter
{
    private class InputModel
    {
        public string Name;
        public string Description;
        public decimal Qty;
    }

    private class OutputModel
    {
        public string Name;
        public string Weight;
        public string Description;
        public decimal Qty;
        public readonly List<InputModel> Inputs = new List<InputModel>();
    }

    public static void Import(AppDatabase db, IBusinessContext<UserProfile> ctx, IDocument document)
    {
        var tenant = TenantContext.RequireCurrent(db, ctx);
        var lines = XlsxImporter.ImportData<XlsxBOM>(document);

        var outputs = new Dictionary<string, OutputModel>();
        var standaloneParts = new List<InputModel>();

        foreach (var line in lines)
        {
            var output = line.Output;
            var input = line.Input;

            if (string.IsNullOrWhiteSpace(output))
            {
                if (!string.IsNullOrWhiteSpace(input))
                    standaloneParts.Add(new InputModel
                    {
                        Name = input,
                        Description = line.InputDescription,
                        Qty = line.InputQty,
                    });
                continue;
            }

            if (!outputs.TryGetValue(output, out var model))
            {
                model = new OutputModel
                {
                    Name = output,
                    Weight = line.OutputWeight,
                    Description = line.OutputDescription,
                    Qty = line.OutputQty,
                };
                outputs.Add(output, model);
            }
            else if (!string.IsNullOrEmpty(line.OutputWeight) && line.OutputWeight != model.Weight)
            {
                App.Log.Debug($"Output {output} weight differs across lines: '{model.Weight}' vs '{line.OutputWeight}', keeping first");
            }

            if (!string.IsNullOrWhiteSpace(input))
                model.Inputs.Add(new InputModel
                {
                    Name = input,
                    Description = line.InputDescription,
                    Qty = line.InputQty,
                });
        }

        foreach (var model in outputs.Values)
            HandleBom(db, ctx, tenant, model);

        foreach (var input in standaloneParts.GroupBy(p => p.Name).Select(g => g.First()))
        {
            GetOrCreateItem(db, ctx, tenant, input);
            db.SaveChanges();
        }
    }

    private static void HandleBom(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, OutputModel model)
    {
        if (!String.IsNullOrEmpty(model.Name))
        {
            var outputItem = GetOrCreateOutputItem(db, ctx, tenant, model);

            var existingBOMs = Scope.Of(db, ctx, db.BillOfMaterialsSet)
                .Where(b => b.Outputs.Select(o => o.Item).Contains(outputItem))
                .ToList();

            BillOfMaterials bom;
            if (existingBOMs.Count > 1)
            {
                App.Log.Debug("MORE THAN ONE BOM WITH THIS OUTPUT", model.Name);
                App.Log.Debug("Existing BOMs", string.Join(", ", existingBOMs.Select(b => b.Name)));
                return;
            }
            else if (existingBOMs.Count == 1)
            {
                bom = existingBOMs.First();
            }
            else
            {
                bom = db.BillOfMaterialsSet.Add(new BillOfMaterials { Name = model.Name, Tenant = tenant, TenantCode = tenant.Code });
            }

            if (!bom.Outputs.Any(o => o.Item == outputItem))
            {
                bom.Outputs.Add(new BillOfMaterialsOutput
                {
                    BillOfMaterials = bom,
                    Item = outputItem,
                    Quantity = model.Qty,
                });
            }
            db.SaveChanges();

            foreach (var input in model.Inputs)
            {
                var inputItem = GetOrCreateItem(db, ctx, tenant, input);

                if (!bom.Inputs.Any(bi => bi.Item == inputItem))
                {
                    bom.Inputs.Add(new BillOfMaterialsInput
                    {
                        BillOfMaterials = bom,
                        Item = inputItem,
                        Quantity = input.Qty,
                    });
                }
                db.SaveChanges();
            }
        }
        else
        {
            foreach (var input in model.Inputs)
            {
                GetOrCreateItem(db, ctx, tenant, input);
                db.SaveChanges();
            }
        }
    }

    private static Item GetOrCreateOutputItem(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, OutputModel model)
    {
        var existing = FindItem(db, ctx, tenant, model.Name);
        if (existing != null)
        {
            App.Log.Debug(existing.Name == model.Name
                ? $"Output Already Exists EXACT NAME, item.Name: {existing.Name}, outputName {model.Name}"
                : $"Output Already Exists CONTAINING NAME, item.Name: {existing.Name}, outputName {model.Name}");
            return existing;
        }

        App.Log.Debug($"Output do not exist, adding item {model.Name}");

        var weightMatch = !string.IsNullOrEmpty(model.Weight)
            ? Regex.Match(model.Weight, @"([\d.]+)\s*([a-zA-Z]+)")
            : null;

        var value = weightMatch?.Success == true
            ? decimal.Parse(weightMatch.Groups[1].Value, CultureInfo.InvariantCulture)
            : 0;

        var unit = weightMatch?.Success == true ? weightMatch.Groups[2].Value : null;

        var selectedUnit = db.UnitOfMeasureSet.ToList()
            .FirstOrDefault(u => StringExtensions.Matches(unit, u.Name)
                || StringExtensions.Matches(unit, u.Symbol)
            ) ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultWeightUnit);

        return db.ItemSet.Add(new Item
        {
            Name = model.Name,
            Weight = value,
            WeightUnit = selectedUnit,
            UnitOfMeasure = db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument),
            Description = model.Description ?? "",
            Tenant = tenant,
        });
    }

    private static Item GetOrCreateItem(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, InputModel input)
    {
        var existing = FindItem(db, ctx, tenant, input.Name);
        if (existing != null)
        {
            App.Log.Debug(existing.Name == input.Name
                ? $"Item Already Exists EXACT NAME, item.Name: {existing.Name}, name {input.Name}"
                : $"Item Already Exists CONTAINING NAME, item.Name: {existing.Name}, name {input.Name}");
            return existing;
        }

        App.Log.Debug($"Item do not exist, adding item {input.Name}");
        return db.ItemSet.Add(new Item
        {
            Name = input.Name,
            UnitOfMeasure = db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument),
            Description = input.Description ?? "",
            Tenant = tenant,
        });
    }

    private static Item FindItem(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var items = Scope.Of(db, ctx, db.ItemSet);
        return items.FirstOrDefault(i => i.Name == name)
            ?? items.FirstOrDefault(i => i.Name != null && i.Name.Contains(name))
            ?? Scope.Of(db, ctx, db.ItemSet.Local.AsQueryable()).FirstOrDefault(i => i.Name != null && (i.Name == name || i.Name.Contains(name)));
    }
}
