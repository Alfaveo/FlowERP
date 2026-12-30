namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinancePlanHelper
{
    public static CommandResult SuggestRegularSuppliers(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        Access.Require(ctx, db, Permission.ReportsView);
        if (!Access.CanWrite(ctx, db)) throw new BusinessException(App.Translations.CashBalanceNoWrite);
        var tenant = Fin.Current(db, ctx) ?? throw new BusinessException(App.Translations.MsgOutNoCompany);
        var from5 = Fin.ThisMonth.AddMonths(-5);
        var to = Fin.ThisMonth.AddMonths(-1);
        var ended = Fin.EndedContractors(db, tenant, Fin.ThisMonth);

        var covered = new HashSet<Guid>(
            Scope.OfTenant(db, tenant, db.FinanceItemSet)
                .Where(i => i.Scenario == null && (i.Kind == null || i.Kind == FinanceEntryKind.COST))
                .ToList()
                .Where(i => !Fin.Real(i.ValidTo) || Fin.MonthOf(i.ValidTo.Value) >= Fin.ThisMonth)
                .Select(i => (i.Company ?? i.Person?.Company)?.Id)
                .Where(id => id.HasValue)
                .Select(id => id.Value));

        var supplierCosts = Scope.OfTenant(db, tenant, db.FinanceEntrySet)
            .Where(e => e.Scenario == null && e.Kind == FinanceEntryKind.COST && e.Source == FinanceSource.IN_INVOICE
                && e.Company != null && e.Month >= from5 && e.Month <= to)
            .ToList()
            .Where(e => !FinanceLedger.IsAdvance(e.Name))
            .ToList();

        var baseCurrency = Fin.BaseCurrency(db, tenant);
        var addedNames = new List<string>();

        foreach (var g in supplierCosts.GroupBy(e => e.Company.Id).OrderByDescending(g => g.Sum(e => e.AmountBase)))
        {
            if (covered.Contains(g.Key) || ended.Contains(g.Key)) continue;
            var rows = g.ToList();
            var months = rows.GroupBy(e => Fin.MonthOf(e.Month)).Select(m => m.Sum(x => x.AmountBase)).Where(v => v > 0m).OrderBy(v => v).ToList();
            if (months.Count < 3) continue;

            var median = months.Count % 2 == 1
                ? months[months.Count / 2]
                : (months[months.Count / 2 - 1] + months[months.Count / 2]) / 2m;
            var netSum = rows.Sum(e => e.AmountBase);
            var vatPct = netSum > 0m ? Math.Round(rows.Sum(e => e.VatBase) / netSum * 100m, 0) : 0m;
            var company = rows[0].Company;
            var mainCat = rows.Where(e => e.CostCategory != null)
                .GroupBy(e => e.CostCategory.Id)
                .OrderByDescending(c => c.Sum(x => x.AmountBase))
                .Select(c => c.First().CostCategory)
                .FirstOrDefault();

            var item = new FinanceItem
            {
                Tenant = tenant,
                TenantCode = tenant.Code ?? "",
                Name = company.Name ?? "Supplier",
                Kind = FinanceEntryKind.COST,
                Method = FinanceMethod.MONTHLY,
                Frequency = BillingFrequency.MONTHLY,
                Amount = Fin.R2(median),
                VatPercent = vatPct,
                Currency = baseCurrency,
                Company = company,
                CostCategory = mainCat,
                ValidFrom = Fin.ThisMonth,
                PayDay = 25,
                EstimateOnly = true,
                Note = "Suggested from recurring supplier invoices in at least three of the past five months.",
            };
            if (!Scope.CanSave(db, ctx, item)) continue;
            db.FinanceItemSet.Add(item);
            addedNames.Add(company.Name ?? "");
        }

        if (addedNames.Count == 0)
            return new CommandResult(true, App.Translations.MsgFinSuggestSuppliersNone);

        db.SaveChanges();
        FinanceCache.Invalidate(tenant);
        if (FinanceQuery.RollingPlan(db, tenant) is FinancePlan plan)
        {
            FinanceForecast.ComputePlan(db, plan);
            db.SaveChanges();
            FinanceCache.Invalidate(tenant);
        }
        return new CommandResult(true, string.Format(App.Translations.MsgFinSuggestSuppliersAdded, addedNames.Count, string.Join(", ", addedNames.Take(8))));
    }
}
