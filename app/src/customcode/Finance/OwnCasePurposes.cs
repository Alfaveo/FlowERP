namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class OwnCasePurposes
{

    public record Result(int Cases, int Created, int Reused, int Skipped);

    public static string Digits(string ico) => new string((ico ?? "").Where(char.IsDigit).ToArray());

    public static string OwnIco(AppDatabase db, Tenant tenant) =>
        tenant == null ? "" : Digits(TenantSettings.Of(db, tenant, warn: false)?.IdentificationNumber);

    public static List<Sale> Candidates(AppDatabase db, Tenant tenant)
    {
        var own = OwnIco(db, tenant);
        if (tenant == null || own.Length == 0)
            return new List<Sale>();
        var ids = Scope.OfTenant(db, tenant, db.SaleSet)
            .Where(s => s.Purpose == null && s.Customer != null && s.Customer.Company != null && s.Customer.Company.IdentificationNumber != null && s.Customer.Company.IdentificationNumber != "")
            .Select(s => new { s.Id, Ico = s.Customer.Company.IdentificationNumber })
            .ToList()
            .Where(s => Digits(s.Ico) == own)
            .Select(s => s.Id)
            .ToList();
        return db.SaleSet.Where(s => ids.Contains(s.Id)).ToList()
            .OrderBy(s => s.RunningNumber ?? "", StringComparer.Ordinal).ThenBy(s => s.Id).ToList();
    }

    public static Result Convert(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            throw new BusinessException(App.Translations.MsgTenancyChooseTenant);
        if (OwnIco(db, tenant).Length == 0)
            throw new BusinessException(App.Translations.MsgFinOwnCasesNoIco);

        int cases = 0, created = 0, reused = 0, skipped = 0;
        foreach (var sale in Candidates(db, tenant))
        {
            var code = (sale.RunningNumber ?? "").Trim();
            if (code.Length == 0)
                code = sale.Id.ToString();

            var lower = code.ToLower();
            var purpose = Scope.OfTenant(db, tenant, db.PurposeSet).Where(p => p.Code != null && p.Code.ToLower() == lower)
                .OrderByDescending(p => p.Active).ThenBy(p => p.Id).FirstOrDefault();
            if (purpose != null && !purpose.Active)
            {
                App.Log.Warning($"[Purposes] {tenant.Code} {code}: the purpose of its code is inactive, the case is left as it is.");
                skipped++;
                continue;
            }
            if (purpose == null)
            {
                purpose = db.PurposeSet.Add(new Purpose
                {
                    Name = TitleOf(sale), Code = code, Active = true, Kind = PurposeKind.INTERNAL_PRODUCT,
                    Tenant = tenant, TenantCode = tenant.Code ?? "",
                });
                created++;
            }
            else
                reused++;

            sale.Purpose = purpose;
            db.SaveChanges();
            cases++;
            App.Log.Info($"[Purposes] {tenant.Code} {code}: the case of the own company serves the purpose \"{purpose.Name}\".");
        }
        App.Log.Info($"[Purposes] {tenant.Code}: {cases} own case(s) converted, {created} purpose(s) created, {reused} reused, {skipped} skipped.");
        return new Result(cases, created, reused, skipped);
    }

    public static string Text(Result r) =>
        string.Format(App.Translations.MsgFinOwnCasesConverted, r.Cases, r.Created, r.Reused)
        + (r.Skipped > 0 ? " " + string.Format(App.Translations.MsgFinOwnCasesSkipped, r.Skipped) : "");

    private static string TitleOf(Sale sale)
    {
        var name = (sale.Name ?? "").Trim();
        var customer = sale.Customer?.Company?.Name?.Trim();
        if (!string.IsNullOrEmpty(customer) && name.EndsWith(" - " + customer, StringComparison.Ordinal) && name.Length > customer.Length + 3)
            name = name.Substring(0, name.Length - customer.Length - 3).Trim();
        return name.Length > 0 ? name : sale.RunningNumber ?? "";
    }
}
