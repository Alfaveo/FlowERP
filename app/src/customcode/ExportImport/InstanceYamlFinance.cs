namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static InstanceYamlIo;
using static Yaml;
using static YField;

public static class InstanceYamlFinance
{
    private static YField[] ItemFields() => new[]
    {
        S("name", "Name").Req(), C("kind", "Kind"), C("method", "Method"), R("costCategory", "CostCategory", "costCategory"), R("company", "Company", "company"),
        R("sale", "Sale", "sale"), D("amount", "Amount"), R("currency", "Currency", "currency"), Dt("from", "ValidFrom"), Dt("to", "ValidTo"), C("frequency", "Frequency"),
        L("payDay", "PayDay"), L("paymentLagDays", "PaymentLagDays"), D("vatPercent", "VatPercent"), D("percent", "Percent"), D("grossSalary", "GrossSalary"),
        D("contributionPercent", "ContributionPercent"), D("billableHours", "BillableHours"), D("hourlyRate", "HourlyRate"), D("utilizationPercent", "UtilizationPercent"),
        L("rampUpMonths", "RampUpMonths"), D("oneOffCost", "OneOffCost"), D("costPerLead", "CostPerLead"), D("conversionPercent", "ConversionPercent"),
        D("customerMonthly", "CustomerMonthly"), D("customerOneOff", "CustomerOneOff"), L("lagMonths", "LagMonths"), D("churnPercent", "ChurnPercent"), S("note", "Note"),
        B("noContributions", "NoContributions"), B("estimateOnly", "EstimateOnly"),

        B("generated", "Generated"),
    };

    public static void Register(YCtx c, List<YSection> sections)
    {

        var category = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "costCategory",
            Type = typeof(CostCategory),
            KeyYaml = "code",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => ((CostCategory)e).Code,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.CostCategorySet),
        }.F(S("code", "Code").Req(), S("name", "Name"), T("description", "Description"), B("archived", "Archived"), B("variable", "Variable")));
        sections.Add(new YSection { Path = "finance.costCategories", Rec = category, Select = category.All });

        var recurring = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "financeItem",
            Type = typeof(FinanceItem),
            KeyYaml = "name",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => ((FinanceItem)e).Name,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.FinanceItemSet).Cast<FinanceItem>().Where(i => i.Scenario == null).Cast<object>(),
        }.F(ItemFields()));
        sections.Add(new YSection { Path = "finance.recurringItems", Rec = recurring, Select = recurring.All });

        var balance = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "cashBalance",
            Type = typeof(CashBalance),
            KeyYaml = "date",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => Day(((CashBalance)e).Date) + "/" + (((CashBalance)e).Account ?? "").Trim(),
            KeyOfNode = (x, n, parent) => (TryDate(Str(n, "date").Trim(), out var d) ? Day(d) : Str(n, "date").Trim()) + "/" + Str(n, "account").Trim(),
            All = x => InstanceYamlSections.OfTenant(x, x.Db.CashBalanceSet),
        }.F(Dt("date", "Date").Req(), S("account", "Account"), D("amount", "Amount"), R("currency", "Currency", "currency"), S("note", "Note")));
        sections.Add(new YSection { Path = "finance.cashBalances", Rec = balance, Select = balance.All });

        var planItem = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "financePlanItem",
            Type = typeof(FinanceItem),
            KeyYaml = "name",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => x.KeyOf("financeScenario", ((FinanceItem)e).Scenario) + "/" + ((FinanceItem)e).Name,
            KeyOfNode = (x, n, parent) => parent + "/" + Str(n, "name"),
        }.F(ItemFields()));
        var scenario = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "financeScenario",
            Type = typeof(FinanceScenario),
            KeyYaml = "name",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => x.KeyOf("financePlan", ((FinanceScenario)e).Plan) + "/" + ((FinanceScenario)e).Name,
            KeyOfNode = (x, n, parent) => parent + "/" + Str(n, "name"),
            Order = e => ((FinanceScenario)e).Type == FinanceScenarioType.WHAT_IF ? 1 : 0,
            OnCreated = (x, e, n, p) => ((FinanceScenario)e).Summary ??= "",
        }.F(S("name", "Name").Req(), C("type", "Type"), D("newSalesPercent", "NewSalesPercent"), D("pipelineWinPercent", "PipelineWinPercent"),
            D("churnPercent", "ChurnPercent"), L("paymentDelayDays", "PaymentDelayDays"), D("costPercent", "CostPercent"), B("frozen", "Frozen"))
         .C("items", planItem, "Scenario", (x, e) => x.Db.FinanceItemSet.Where(i => i.Scenario == (FinanceScenario)e).ToList()));
        var plan = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "financePlan",
            Type = typeof(FinancePlan),
            KeyYaml = "name",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => ((FinancePlan)e).Name,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.FinancePlanSet),
        }.F(S("name", "Name").Req(), C("status", "Status"), Dt("from", "ValidFrom"), L("months", "Months"), T("note", "Note"))
         .C("scenarios", scenario, "Plan", (x, e) => ((FinancePlan)e).Scenarios.Cast<object>()));
        sections.Add(new YSection { Path = "finance.plans", Rec = plan, Select = plan.All });

        c.AfterImport.Add(x =>
        {
            if (!x.Made.TryGetValue("financeScenario", out var made)) return;
            var imported = made.Values.Cast<FinanceScenario>().ToList();
            foreach (var s in imported.Where(s => s.Type == FinanceScenarioType.WHAT_IF && s.Base == null && s.Plan != null))
                s.Base = imported.Where(r => r.Plan == s.Plan && r.Type == FinanceScenarioType.REALISTIC).OrderBy(r => r.DateCreated).FirstOrDefault()
                    ?? FinanceForecast.Realistic(s.Plan);
        });

        var movement = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "bankMovement",
            Type = typeof(BankMovement),
            KeyYaml = "key",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => ((BankMovement)e).Key,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.BankMovementSet),
            Order = e => ((BankMovement)e).Date,
            OnValidate = (x, n, path) =>
            {

                var account = FinanceBank.Norm(Str(n, "account"));
                if (account.Length == 0 || x.Tenant == null) return;
                if (!x.Cache.TryGetValue("bank:own", out var own)) x.Cache["bank:own"] = own = FinanceBank.OwnAccounts(x.Db, x.Tenant);
                if (!((HashSet<string>)own).Contains(account) && x.Cache.TryAdd("bank:warned:" + account, true))
                    x.R.Warnings.Add(string.Format(App.Translations.MsgExpBankNotOwn, path, account, x.Tenant.Code));
            },
        }.F(S("key", "Key").Req(), Dt("date", "Date").Req(), S("account", "Account"), D("amount", "Amount"), R("currency", "Currency", "currency"),
            S("counterpartyAccount", "CounterpartyAccount"), S("counterpartyName", "CounterpartyName"), S("message", "Message"), S("bankType", "BankType"),
            S("classManual", "ClassManual"), S("externalId", "ExternalId")));
        sections.Add(new YSection { Path = "finance.bankMovements", Rec = movement, Select = movement.All });
        c.AfterImport.Add(x =>
        {
            if (x.Opt.DryRun || x.Tenant == null || !x.Made.ContainsKey("bankMovement")) return;
            x.Db.SaveChangesWithoutEventPropagation();

            var merged = FinanceBank.MergeReceived(x.Db, x.Tenant);
            if (merged > 0) { x.Db.SaveChangesWithoutEventPropagation(); x.R.Warnings.Add(string.Format(App.Translations.MsgExpBankMerged, merged)); x.ChangedUncounted = true; }
            x.R.Warnings.Add(FinanceBank.Classify(x.Db, x.Tenant));
        });

        c.ExtraExport.Add((x, w) =>
        {
            if (x.Tenant == null) return;
            var s = TenantSettings.Of(x.Db, x.Tenant);
            if (s == null) return;
            w.Open(0, "financeSettings");
            w.Line(1, "contributionPercent", Num(s.FinanceContributionPercent));
            w.Line(1, "minimumCash", Num(s.FinanceMinimumCash));
            w.Line(1, "warningWeeks", Num(s.FinanceWarningWeeks));
            w.Line(1, "salaryPayDay", Num(s.FinanceSalaryPayDay));
            w.Line(1, "labourFromMakej", Bool(s.FinanceLabourFromMakej));
            w.Line(1, "group", s.FinanceGroup ?? "");
            w.Line(1, "fxAccounts", s.FinanceFxAccounts ?? "");
            w.Line(1, "ownerAccounts", s.FinanceOwnerAccounts ?? "");
            var plain = false;
            w.Text(1, "productWords", s.FinanceProductWords ?? "", ref plain);
            w.Line(1, "vatPeriod", s.FinanceVatPeriod?.Code ?? "");
            w.Line(1, "ordersCutoffDay", Num(s.FinanceOrdersCutoffDay));
            w.Line(1, "closedThrough", Day(s.FinanceClosedThrough));
        });
        c.ExtraImport.Add((x, root) =>
        {
            var m = Map(root, "financeSettings");
            if (m == null || m.Count == 0 || x.Tenant == null || x.Opt.DryRun) return;
            var s = TenantSettings.Of(x.Db, x.Tenant);
            if (s == null) { x.R.Warnings.Add(App.Translations.MsgExpFinanceSettingsMissing); return; }

            string Values() => $"{s.FinanceContributionPercent}|{s.FinanceMinimumCash}|{s.FinanceWarningWeeks}|{s.FinanceSalaryPayDay}|{s.FinanceLabourFromMakej}|{s.FinanceGroup}|{s.FinanceFxAccounts}|{s.FinanceOwnerAccounts}|{s.FinanceProductWords}|{s.FinanceVatPeriod?.Code}|{s.FinanceOrdersCutoffDay}|{s.FinanceClosedThrough:yyyyMMdd}";
            var before = Values();
            if (TryDec(Str(m, "contributionPercent"), out var cp)) s.FinanceContributionPercent = cp;
            if (TryDec(Str(m, "minimumCash"), out var mc)) s.FinanceMinimumCash = mc;
            if (TryLong(Str(m, "warningWeeks"), out var ww)) s.FinanceWarningWeeks = ww;
            if (TryLong(Str(m, "salaryPayDay"), out var pd)) s.FinanceSalaryPayDay = pd;
            if (IsBool(Str(m, "labourFromMakej"))) s.FinanceLabourFromMakej = BoolOf(Str(m, "labourFromMakej"), false);
            if (m.ContainsKey("group")) s.FinanceGroup = Str(m, "group").Trim();
            if (m.ContainsKey("fxAccounts")) s.FinanceFxAccounts = Str(m, "fxAccounts").Trim();
            if (m.ContainsKey("ownerAccounts")) s.FinanceOwnerAccounts = Str(m, "ownerAccounts").Trim();
            if (m.ContainsKey("productWords")) s.FinanceProductWords = FinanceProducts.Clean(Str(m, "productWords"));

            switch (Str(m, "vatPeriod").Trim().ToUpperInvariant())
            {
                case "MONTHLY": s.FinanceVatPeriod = FinanceVatPeriod.MONTHLY; break;
                case "QUARTERLY": s.FinanceVatPeriod = FinanceVatPeriod.QUARTERLY; break;
            }

            if (TryLong(Str(m, "ordersCutoffDay"), out var cutoff)) s.FinanceOrdersCutoffDay = cutoff;
            if (m.ContainsKey("closedThrough")) s.FinanceClosedThrough = TryDate(Str(m, "closedThrough").Trim(), out var closed) ? closed : (DateTime?)null;
            if (Values() != before) x.ChangedUncounted = true;
        });

        c.ExtraValidate.Add((x, root) =>
        {
            var m = Map(root, "financeSettings");
            if (m == null || m.Count == 0) return;
            const string where = "financeSettings";
            var closedText = Str(m, "closedThrough").Trim();
            if (closedText.Length > 0 && !TryDate(closedText, out _))
                x.R.Errors.Add(string.Format(App.Translations.MsgExpNotDate, where, "closedThrough", closedText));
            if (FinanceProducts.Invalid(Str(m, "productWords")) is { Length: > 0 } line)
                x.R.Errors.Add($"{where}.productWords: " + string.Format(App.Translations.MsgFinProductWordsLine, line));
            var dayText = Str(m, "ordersCutoffDay").Trim();
            if (dayText.Length > 0)
            {
                if (!TryLong(dayText, out var day))
                    x.R.Errors.Add(string.Format(App.Translations.MsgExpNotWholeNumber, where, "ordersCutoffDay", dayText));
                else if (!Fin.OrdersCutoffDayValid(day))
                    x.R.Errors.Add(string.Format(App.Translations.MsgExpOutOfRange, where, "ordersCutoffDay", dayText, 1, 31));
            }
        });
    }
}
