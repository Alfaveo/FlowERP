namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using static InstanceYamlIo;
using static Yaml;
using static YField;

public static class InstanceYamlPeople
{
    public static void Register(YCtx c, List<YSection> sections)
    {
        var rate = InstanceYamlSections.Kind(c, new YRecord
        {

            Kind = "personRate",
            Type = typeof(PersonRate),
            KeyYaml = "validFrom",
            Upsert = true,
            Tenant = true,
            Stamp = true,

            Skip = (x, n, stored) => !RateTenant(x, Str(n, "tenant").Trim(), out _) || !SameRateCompany(x, n, stored),

            OnSkip = (x, n, path) => x.R.Warnings.Add(string.Format(RateTenant(x, Str(n, "tenant").Trim(), out _)
                ? App.Translations.MsgExpRateStoredOtherCompany : App.Translations.MsgExpRateTenantMissing, path, NodeCompany(x, n))),

            KeyOf = (x, e) => x.KeyOf("person", ((PersonRate)e).Person) + "/" + (((PersonRate)e).ForTenant?.Code ?? OwnCode(x)) + "/" + Day(((PersonRate)e).ValidFrom) + "/" + (((PersonRate)e).Monthly ? "m" : "h"),
            KeyOfNode = (x, n, parent) => parent + "/" + NodeCompany(x, n) + "/" + Str(n, "validFrom")
                + "/" + (BoolOf(Str(n, "monthly"), false) ? "m" : "h"),
            Order = e => ((PersonRate)e).ValidFrom,
            OnCreated = (x, e, n, p) =>
            {
                var r = (PersonRate)e;
                r.ForTenant = RateTenant(x, Str(n, "tenant").Trim(), out var named) && named != null ? named : x.Tenant;

                var cur = Str(n, "currency").Trim().ToUpperInvariant();
                if (cur == "PERCENT" || cur == "%")
                {

                    if (r.Percent == 0m) r.Percent = r.Amount;
                    r.Currency = null;
                }
                else r.Currency = Currencies.ByCode(x.Db, cur);
            },
            OnExport = (x, e, w, level) =>
            {
                var r = (PersonRate)e;
                w.Line(level, "currency", r.Percent != 0m ? "PERCENT" : r.Currency?.Code ?? "");
                w.Line(level, "tenant", r.ForTenant?.Code ?? "");
            },
            OnValidate = (x, n, path) =>
            {

                var cur = Str(n, "currency").Trim().ToUpperInvariant();
                if (cur.Length > 0 && cur != "PERCENT" && cur != "%" && Currencies.ByCode(x.Db, cur) == null)
                    x.R.Warnings.Add(string.Format(App.Translations.MsgExpRateCurrencyMissing, path, cur));
            },
        }.F(Dt("validFrom", "ValidFrom").Req(), Dt("validTo", "ValidTo"), D("amount", "Amount"), D("percent", "Percent"), B("monthly", "Monthly"),
            B("noContributions", "NoContributions")));

        var contract = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "personContract",
            Type = typeof(PersonContract),
            KeyYaml = "name",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => x.KeyOf("person", ((PersonContract)e).Person) + "/" + ((PersonContract)e).Name,
            KeyOfNode = (x, n, parent) => parent + "/" + Str(n, "name"),
            OnCreated = (x, e, n, p) => Attach((PersonContract)e, n, x),
            OnExport = (x, e, w, level) =>
            {
                var doc = Latest((PersonContract)e);
                if (doc == null) return;
                w.Line(level, "fileName", doc.Value.Name);
                w.Line(level, "contentType", doc.Value.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? "application/pdf" : "application/octet-stream");
                w.Line(level, "content", Convert.ToBase64String(doc.Value.Content));
            },
        }.F(S("name", "Name").Req(), Dt("signed", "Signed"), Dt("validFrom", "ValidFrom"), Dt("validTo", "ValidTo")));

        var meeting = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "hrMeeting",
            Type = typeof(HrMeeting),
            KeyYaml = "date",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => x.KeyOf("person", ((HrMeeting)e).Person) + "/" + Day(((HrMeeting)e).Date) + "/" + ((HrMeeting)e).Name,
            KeyOfNode = (x, n, parent) => parent + "/" + Str(n, "date") + "/" + Str(n, "name"),
            Order = e => ((HrMeeting)e).Date ?? DateTime.MinValue,
        }.F(Dt("date", "Date").Req(), S("name", "Name"), T("managerFeedback", "ManagerFeedback"), T("selfFeedback", "SelfFeedback")));

        var person = InstanceYamlSections.Kind(c, new YRecord
        {
            Kind = "person",
            Type = typeof(Person),
            KeyYaml = "key",
            Upsert = true,
            Tenant = true,
            Stamp = true,
            KeyOf = (x, e) => ((Person)e).Key,
            All = x => InstanceYamlSections.OfTenant(x, x.Db.PersonSet),
        }.F(S("key", "Key").Req(), S("name", "Name").Req(), S("email", "Email"), S("privateEmail", "PrivateEmail"), C("type", "Type"), C("status", "Status"),
            Dt("startDate", "StartDate"), Dt("endDate", "EndDate"), Dt("birthDate", "BirthDate"), S("phone", "Phone"), T("address", "Address"),
            S("identificationNumber", "IdentificationNumber"), S("vatIdentificationNumber", "VatIdentificationNumber"), B("paysVat", "PaysVat"),
            D("weeklyHours", "WeeklyHours"), T("note", "Note"))
         .C("rates", rate, "Person", (x, e) => ((Person)e).Rates.OrderBy(r => r.ValidFrom).Cast<object>())
         .C("contracts", contract, "Person", (x, e) => ((Person)e).Contracts.OrderBy(k => k.Name).Cast<object>())
         .C("hrMeetings", meeting, "Person", (x, e) => ((Person)e).HrMeetings.OrderBy(m => m.Date).Cast<object>()));

        sections.Add(new YSection { Path = "people", Rec = person, Select = x => x.Ctx == null || People.CanView(x.Db, x.Ctx) ? person.All(x) : Enumerable.Empty<object>() });

        c.ExtraValidate.Add((x, root) =>
        {
            if (Seq(root, "people").Any() && !MayImportPeople(x))
                x.R.Errors.Add(App.Translations.MsgExpPeopleHrView);
        });

        c.AfterImport.Add(x =>
        {
            if (x.Opt.DryRun || x.Tenant == null || !x.Made.ContainsKey("person")) return;

            x.Db.SaveChangesWithoutEventPropagation();

            x.R.Warnings.Add(People.Sync(x.Db, x.Tenant, x.Ctx, out var salaries));
            if (salaries > 0) x.ChangedUncounted = true;
        });
    }

    private static bool MayImportPeople(YCtx x) =>
        x.Ctx == null || (x.Tenant == null && TenancyUi.IsDeveloper(x.Ctx)) || People.CanView(x.Db, x.Ctx);

    private static string OwnCode(YCtx x) => (x.Tenant?.Code ?? x.R.TenantCode ?? "").Trim().ToUpperInvariant();

    private static string NodeCompany(YCtx x, Dictionary<string, object> n)
    {
        var code = Str(n, "tenant").Trim();
        return code.Length > 0 ? code.ToUpperInvariant() : OwnCode(x);
    }

    private static bool SameRateCompany(YCtx x, Dictionary<string, object> n, object stored)
    {
        if (!(stored is PersonRate r)) return true;
        var company = (r.ForTenant?.Code ?? r.Person?.Tenant?.Code ?? OwnCode(x)).Trim().ToUpperInvariant();
        return company == NodeCompany(x, n);
    }

    private static bool RateTenant(YCtx x, string code, out Tenant tenant)
    {
        tenant = null;
        if (code.Length == 0) return true;
        if (string.Equals(code, OwnCode(x), StringComparison.OrdinalIgnoreCase)) { tenant = x.Tenant; return true; }
        var key = "rateTenant/" + code.ToUpperInvariant();
        if (!x.Cache.TryGetValue(key, out var known))
            x.Cache[key] = known = OtherRateTenant(x, code);
        tenant = known as Tenant;
        return tenant != null;
    }

    private static Tenant OtherRateTenant(YCtx x, string code)
    {
        var named = TenantContext.ByCode(x.Db, code);
        if (named == null) return null;

        if (x.Ctx == null || TenantContext.IsTechnical(TenantContext.UserOf(x.Ctx))) return null;
        if (!Access.CanIn(x.Ctx, x.Db, Permission.HrView, named)) return null;
        return named;
    }

    private static void Attach(PersonContract contract, Dictionary<string, object> n, YCtx x)
    {
        var content = Str(n, "content").Trim();
        if (content.Length == 0) return;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(content); }
        catch (FormatException) { x.R.Warnings.Add(string.Format(App.Translations.MsgExpContractNotBase64, contract.Name)); return; }
        var name = Str(n, "fileName").Trim();
        if (name.Length == 0) name = contract.Name ?? "contract";
        var last = Latest(contract);
        if (last != null && last.Value.Content.SequenceEqual(bytes)) return;
        contract.Document.AddRevision(name, bytes);
    }

    private static (string Name, byte[] Content)? Latest(PersonContract contract)
    {
        try
        {
            var rev = contract.Document?.GetLatestRevision();
            return rev?.Content == null || rev.Content.Length == 0 ? null : ((string Name, byte[] Content)?)(rev.FileName ?? contract.Name ?? "contract", rev.Content);
        }
        catch (Exception) { return null; }
    }
}
