namespace FlowERP;

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using static InstanceYamlIo;
using static Yaml;

public static class InstanceYaml
{
    public const int FormatVersion = 2;
    public const int MaxBytes = 64 * 1024 * 1024;

    public sealed class Options
    {
        public bool Partners = true;
        public bool Business = true;
        public bool Shared;
        public DateTime? From, To;
        public bool DryRun;
        public bool Merge;
        public bool DetachFaktApp;
        public bool SettingsOnly;
        public bool SetupOnly;
        public Origin CreatedVia;
        public string CreatedViaActor;
    }

    private static readonly HashSet<string> SetupSections = new HashSet<string> { "roles", "members" };

    public static Func<string, bool> FailFor;

    public static string Export(AppDatabase db, Tenant tenant, Options opt, IBusinessContext<UserProfile> ctx = null)
    {
        if (tenant == null) throw new BusinessException("No tenant.");
        var c = NewCtx(db, ctx, tenant, opt ?? new Options(), new TenantYaml.Result());
        var w = new InstanceYamlWriter();
        var scope = new List<string> { "settings" };
        if (c.Opt.Partners) scope.Add("partners");
        if (c.Opt.Business) scope.Add("business" + (c.Opt.From != null || c.Opt.To != null ? $" {Day(c.Opt.From)}..{Day(c.Opt.To)}" : ""));
        if (c.Opt.Shared) scope.Add("shared");
        w.Comment($"FlowERP instance data - export {tenant.Code} {DateTime.Now:yyyy-MM-dd HH:mm} ({string.Join(", ", scope)}). Integration keys are masked.");

        var v1 = TenantYaml.Export(db, tenant, instance: true).Replace("\r", "").Split('\n').ToList();
        if (v1.Count > 0 && v1[0].StartsWith("#")) v1.RemoveAt(0);
        var fv = v1.FindIndex(l => l.StartsWith("formatVersion:"));
        if (fv >= 0) v1[fv] = "formatVersion: " + FormatVersion.ToString(CultureInfo.InvariantCulture);
        w.Raw(string.Join("\n", v1).TrimEnd('\n') + "\n");
        w.Open(0, "scope");
        w.Line(1, "partners", Bool(c.Opt.Partners));
        w.Line(1, "business", Bool(c.Opt.Business));
        w.Line(1, "shared", Bool(c.Opt.Shared));
        w.Line(1, "from", Day(c.Opt.From));
        w.Line(1, "to", Day(c.Opt.To));
        foreach (var extra in c.ExtraExport) extra(c, w);

        var lists = new List<(YSection s, List<object> items)>();
        foreach (var s in c.Sections)
        {
            if (c.Opt.SetupOnly && !SetupSections.Contains(s.Path)) continue;
            if (s.Business && !c.Opt.Business) continue;
            if (s.Rec.Kind == "company" || s.Rec.Kind == "priceList" || s.Rec.Kind == "itemPriceList" || s.Rec.Kind == "supplierPriceList") { if (!c.Opt.Partners) continue; }

            var items = !ModuleAllows(c, s) ? new List<object>()
                : s.Select(c).Where(x => x != null).GroupBy(x => ((Jetveo.Runtime.Api.Data.IBusinessEntity)x).Id).Select(g => g.First()).ToList();
            foreach (var e in items) AssignKeys(c, s.Rec, e, null);
            items = items.OrderBy(e => c.KeyOf(s.Rec.Kind, e), StringComparer.Ordinal).ToList();
            lists.Add((s, items));
        }

        string openGroup = null;
        foreach (var (s, items) in lists)
        {
            var dot = s.Path.IndexOf('.');
            var level = 0;
            var key = s.Path;
            if (dot > 0)
            {
                var group = s.Path.Substring(0, dot);
                if (openGroup != group) { w.Open(0, group); openGroup = group; }
                level = 1; key = s.Path.Substring(dot + 1);
            }
            else openGroup = null;
            if (items.Count == 0) { w.Empty(level, key); continue; }
            w.Open(level, key);
            foreach (var e in items) WriteRecord(c, s.Rec, e, level + 2, w);
        }
        return w.ToString();
    }

    private static void AssignKeys(YCtx c, YRecord rec, object e, string parentKey)
    {
        var id = ((Jetveo.Runtime.Api.Data.IBusinessEntity)e).Id;
        c.Selected.Add(id);
        if (!c.KeyById.ContainsKey(id) && rec.KeyOf != null) c.KeyById[id] = rec.KeyOf(c, e) ?? "";
        var myKey = c.KeyById.TryGetValue(id, out var k) ? k : parentKey;
        foreach (var ch in rec.Children)
        {
            var n = 0;
            foreach (var child in c.Ordered(ch, e))
            {
                n++;
                var cid = ((Jetveo.Runtime.Api.Data.IBusinessEntity)child).Id;
                if (ch.Rec.KeyYaml == null) c.KeyById[cid] = myKey + "#" + n;
                AssignKeys(c, ch.Rec, child, myKey);
            }
        }
    }

    private static void WriteRecord(YCtx c, YRecord rec, object e, int level, InstanceYamlWriter w, bool single = false)
    {
        var first = !single;

        var ownKey = rec.KeyYaml != null && rec.KeyOfNode == null;
        if (ownKey) w.Field(level, rec.KeyYaml, c.KeyOf(rec.Kind, e), ref first);
        w.Field(level, "id", ((Jetveo.Runtime.Api.Data.IBusinessEntity)e).Id.ToString(), ref first);
        foreach (var f in rec.Fields.Where(f => !(ownKey && f.Yaml == rec.KeyYaml)))
        {
            var v = YCtx.Get(e, f.Prop);
            if (f.Kind == YK.Text)
            {
                if (!string.IsNullOrEmpty(v as string)) w.Text(level, f.Yaml, (string)v, ref first);
                continue;
            }
            if (f.Kind == YK.Codes)
            {
                var codes = ((IEnumerable)v)?.Cast<object>().Select(YCtx.CodeOf).Where(x => x.Length > 0).OrderBy(x => x, StringComparer.Ordinal).ToList() ?? new List<string>();
                if (codes.Count == 0) continue;
                w.OpenField(level, f.Yaml, ref first);
                foreach (var code in codes) w.Scalar(level + 1, code);
                continue;
            }

            var text = f.Kind switch
            {
                YK.Str => v as string ?? "",
                YK.Dec => v == null ? "" : Num(Convert.ToDecimal(v ?? 0m, CultureInfo.InvariantCulture)),
                YK.Long => Num(Convert.ToInt64(v ?? 0L, CultureInfo.InvariantCulture)),
                YK.Bool => Bool(v is bool b && b),
                YK.Date => Day(v as DateTime?),
                YK.Time => Time(v as DateTime?),
                YK.Code => YCtx.CodeOf(v),
                YK.User => v is BusinessUser<UserProfile> pu ? YCtx.UserKey(pu) : YCtx.UserKey(v as BusinessUser),
                YK.Ref => v == null ? "" : RefKey(c, rec, e, f, v),
                _ => "",
            };
            if (text.Length > 0) w.Field(level, f.Yaml, text, ref first);
        }
        if (rec.Stamp && e is TimeStamp ts)
        {
            w.Field(level, "created", Time(ts.DateCreated), ref first);
            var cb = YCtx.UserKey(ts.CreatedBy); if (cb.Length > 0) w.Field(level, "createdBy", cb, ref first);
            w.Field(level, "modified", Time(ts.DateModified), ref first);
            var mb = YCtx.UserKey(ts.ModifiedBy); if (mb.Length > 0) w.Field(level, "modifiedBy", mb, ref first);
        }

        if (e is Originated o)
        {
            var via = YCtx.CodeOf(o.Origin); if (via.Length > 0) w.Field(level, "createdVia", via, ref first);
            if (!string.IsNullOrEmpty(o.OriginActor)) w.Field(level, "createdViaActor", o.OriginActor, ref first);
        }
        rec.OnExport?.Invoke(c, e, w, level);
        foreach (var ch in rec.Children)
        {
            var kids = c.Ordered(ch, e).ToList();
            if (kids.Count == 0) continue;
            w.Open(level, ch.Yaml);
            if (ch.Single) WriteRecord(c, ch.Rec, kids[0], level + 1, w, single: true);
            else foreach (var k in kids) WriteRecord(c, ch.Rec, k, level + 2, w);
        }
    }

    private static string RefKey(YCtx c, YRecord rec, object e, YField f, object target)
    {
        var key = c.KeyOf(f.Ref, target);
        if (key.Length == 0) c.R.Warnings.Add($"{rec.Kind} {c.KeyOf(rec.Kind, e)}: {f.Yaml} points at a record outside the export - left out");
        return key;
    }

    public static TenantYaml.Result Import(AppDatabase db, string yaml, IBusinessContext<UserProfile> ctx, Options opt)
    {
        opt ??= new Options();
        var r = new TenantYaml.Result { DryRun = opt.DryRun };
        if ((yaml ?? "").Length > MaxBytes) { r.Refused = true; r.Errors.Add(string.Format(App.Translations.MsgExpFileTooLarge, MaxBytes / 1024 / 1024)); return r; }
        var root = TenantYaml.ParseRoot(yaml, r);
        if (root == null) return r;

        var settings = TenantYaml.Import(db, yaml, ctx, dryRun: true, instance: true);
        r.Warnings.AddRange(settings.Warnings);
        r.TenantCode = settings.TenantCode;
        if (settings.Refused) { r.Refused = true; r.Errors.AddRange(settings.Errors); return r; }

        var code = r.TenantCode;
        var c = NewCtx(db, ctx, TenantContext.ByCode(db, code), opt, r);
        c.NewTenant = c.Tenant == null;
        var present = PresentSections(c, root);

        foreach (var s in present.Where(s => !ModuleAllows(c, s)).ToList())
        {
            c.R.Warnings.Add(string.Format(App.Translations.MsgExpSectionModuleOff, s.Path, s.Module));
            present.Remove(s);
        }

        AuthorizeBusinessData(c, present);
        if (RefusedForeignData(c, present) || RefusedMembers(c, root, present) || RefusedOwnerChange(c, root, present) || RefusedRights(c, root, present)) return r;

        if (RefusedInvalid(c, root, present)) return r;
        if (!opt.SettingsOnly && opt.DryRun) foreach (var extra in c.ExtraImport) extra(c, root);

        if (opt.DryRun)
        {
            foreach (var s in present)
                foreach (var node in Section(root, s.Path)) Plan(c, s.Rec, node, null, null);
            r.Ok = true;
            return r;
        }

        using var origin = Origins.As(opt.CreatedVia ?? Origin.IMPORT, opt.CreatedViaActor ?? Origins.InstanceImport);
        return Write(c, yaml, code, root, present, settings);
    }

    public static bool ModuleAllows(YCtx c, YSection s) =>
        s.Module == null || (TenantModules.Has(c.Tenant, s.Module) && (c.Ctx == null || TenantModules.Enabled(c.Db, c.Ctx, s.Module)));

    private static List<YSection> PresentSections(YCtx c, Dictionary<string, object> root)
    {

        var known = new HashSet<string>(c.Sections.Select(s => s.Path.Split('.')[0])) { "financeSettings" };

        c.R.Warnings.RemoveAll(w => known.Any(k => w == string.Format(App.Translations.MsgTenancyYamlUnknownSection, k)));
        var present = c.Sections.Where(s => Section(root, s.Path).Any()).ToList();
        if (c.Opt.SettingsOnly)
        {
            foreach (var s in present) c.R.Warnings.Add(string.Format(App.Translations.MsgExpSectionIgnored, s.Path));
            present.Clear();
        }
        return present;
    }

    private static void AuthorizeBusinessData(YCtx c, List<YSection> present)
    {
        if (!present.Any(s => s.Business)) return;
        var (db, ctx, tenant) = (c.Db, c.Ctx, c.Tenant);

        if (ctx != null && !(tenant == null && TenancyUi.IsDeveloper(ctx)) && !Access.Can(ctx, db, Permission.DataImport))
            c.R.Errors.Add(App.Translations.MsgExpBusinessDataPermission);
        if (tenant != null && !c.Opt.Merge && HasBusinessData(db, tenant))
            c.R.Errors.Add(string.Format(App.Translations.MsgExpBusinessDataExists, tenant.Code));
    }

    private static bool RefusedForeignData(YCtx c, List<YSection> present)
    {
        var foreignData = c.Ctx != null && c.Tenant != null && !TenancyUi.IsCurrent(c.Db, c.Ctx, c.Tenant)
            ? present.Where(s => !SetupSections.Contains(s.Path)).ToList() : new List<YSection>();
        if (foreignData.Count == 0) return false;
        foreach (var s in foreignData)
            c.R.Errors.Add($"{s.Path}: " + App.Translations.ImportOtherTenantSetupOnly);
        return Refuse(c.R);
    }

    private static bool RefusedMembers(YCtx c, Dictionary<string, object> root, List<YSection> present)
    {
        if (!present.Any(s => s.Path == "members")) return false;
        var byPerson = new Dictionary<Guid, YMember>();
        var index = -1;
        foreach (var n in Section(root, "members"))
        {
            index++;
            var m = Member(c, n, index);
            c.Members[n] = m;

            if (c.Tenant != null) c.Chosen[n] = m.Stored;
            if (m.User == null) continue;
            if (byPerson.TryGetValue(m.User.Id, out var first)) c.R.Errors.Add(string.Format(App.Translations.ImportMemberTwiceRefused, m.Path, first.Path));
            else byPerson[m.User.Id] = m;
        }
        return c.R.Errors.Count > 0 && Refuse(c.R);
    }

    private static YMember Member(YCtx c, Dictionary<string, object> n, int index)
    {
        var who = Str(n, "user").Trim();
        var user = c.UserOf(who);
        var tenant = c.Tenant;
        var stored = user == null || tenant == null ? null
            : Mine(c, c.Db.TenantMembershipSet.Where(m => m.Tenant == tenant && m.User == user).FirstOrDefault(), null, null) as TenantMembership;
        var role = Has(n, "role") ? YCtx.EntryOf(YCtx.Prop(typeof(TenantMembership), "Role").PropertyType, Str(n, "role").Trim()) as TenantRole : null;
        var activeGiven = Has(n, "active");
        return new YMember
        {
            Node = n,

            Path = $"members[{index}] (member {who})",
            User = user,
            Stored = stored,
            Role = role ?? stored?.Role,
            RoleGiven = role != null,
            Active = activeGiven ? BoolOf(Str(n, "active").Trim(), false) : stored?.Active ?? false,
            ActiveGiven = activeGiven,
        };
    }

    public static bool WriteMember(YCtx c, TenantMembership e, Dictionary<string, object> node)
    {
        if (!c.Members.TryGetValue(node, out var m))
            throw new InvalidOperationException("InstanceYaml: a member node without its YMember (RefusedMembers did not run)");
        if (e.User != null && m.User != null && e.User.Id != m.User.Id)
            throw new InvalidOperationException($"InstanceYaml: {m.Path} reached the membership of another person: the import stops");
        var ownerRole = TenantRole.OWNER;
        var role = m.RoleGiven ? m.Role : e.Role;
        var active = m.ActiveGiven ? m.Active : e.Active;
        var id = e.Id;
        var demotes = !(active && role?.Code == ownerRole.Code) && e.User != null
            && c.Db.TenantMembershipSet.Any(x => x.Id == id && x.Active && x.Role == ownerRole);
        if (demotes) c.Db.SaveChangesWithoutEventPropagation();
        var changed = false;
        if (m.User != null && e.User?.Id != m.User.Id) { e.User = m.User; changed = true; }
        if (m.RoleGiven && e.Role?.Code != m.Role.Code) { e.Role = m.Role; changed = true; }
        if (m.ActiveGiven && e.Active != m.Active) { e.Active = m.Active; changed = true; }
        if (demotes && !TenancyAdmin.KeepsAnOwner(c.Db, e, false))
            throw new BusinessException($"{m.Path}: " + App.Translations.ImportLastOwnerRefused);
        return changed;
    }

    private static bool HasActiveOwner(AppDatabase db, Tenant tenant)
    {
        if (tenant == null) return false;
        var ownerRole = TenantRole.OWNER;
        var tenantId = tenant.Id;
        return db.TenantMembershipSet.Any(x => x.Tenant.Id == tenantId && x.Active && x.Role == ownerRole);
    }

    private static bool RefusedOwnerChange(YCtx c, Dictionary<string, object> root, List<YSection> present)
    {
        if (c.Ctx == null || !present.Any(s => s.Path == "members") || TenancyUi.CanGrantOwner(c.Db, c.Ctx, c.Tenant)) return false;
        foreach (var n in Section(root, "members"))
            if (ChangesOwner(c.Members[n]))
                c.R.Errors.Add($"{c.Members[n].Path}: " + App.Translations.MembershipOwnerOnly);
        return c.R.Errors.Count > 0 && Refuse(c.R);
    }

    private static bool ChangesOwner(YMember m)
    {
        var owner = TenantRole.OWNER.Code;
        var storedOwner = m.Stored != null && m.Stored.Role?.Code == owner;
        return (m.Role?.Code == owner) != storedOwner || (storedOwner && m.Stored.Active != m.Active);
    }

    private static bool RefusedRights(YCtx c, Dictionary<string, object> root, List<YSection> present)
    {
        if (c.Ctx == null) return false;
        var members = present.Any(s => s.Path == "members") ? Section(root, "members").ToList() : new List<Dictionary<string, object>>();
        if (members.Count == 0) return false;
        var (db, ctx, tenant) = (c.Db, c.Ctx, c.Tenant);
        var tenantId = tenant?.Id;

        var owners = new Dictionary<Guid, bool>();
        var ownerCode = TenantRole.OWNER.Code;
        if (tenantId != null)
        {
            foreach (var m in db.TenantMembershipSet.Where(x => x.Tenant.Id == tenantId).ToList())
                if (m.User != null) owners[m.User.Id] = m.Active && m.Role?.Code == ownerCode;
        }
        else if (TenantContext.UserOf(ctx) is BusinessUser<UserProfile> importer)
            owners[importer.Id] = true;
        var hadOwner = owners.Values.Any(v => v);
        var canGiveAreas = tenant == null ? TenancyUi.IsDeveloper(ctx) : TenancyAdmin.CanAdministerRolesOf(db, ctx, tenant);
        foreach (var n in members)
        {
            var member = c.Members[n];
            if (member.User == null) continue;
            owners[member.User.Id] = member.Active && member.Role?.Code == ownerCode;
            var stored = member.Stored;
            var storedId = stored?.Id;
            var carried = storedId == null ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
                : db.TenantMembershipRoleSet.Where(x => x.Membership.Id == storedId && x.Area != null)
                    .Select(x => new { Code = x.Area.Code, x.ReadOnly }).ToList()
                    .GroupBy(x => x.Code ?? "", StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Any(x => !x.ReadOnly) ? false : true, StringComparer.OrdinalIgnoreCase);
            foreach (var link in Seq(n, "roles"))
            {
                var code = Str(link, "area").Trim();
                if (code.Length == 0) continue;
                var ro = link.ContainsKey("readOnly") && string.Equals(Str(link, "readOnly").Trim(), "true", StringComparison.OrdinalIgnoreCase);
                if (carried.TryGetValue(code, out var storedRo) && storedRo == ro) continue;
                if (!canGiveAreas)
                    c.R.Errors.Add(string.Format(App.Translations.ImportGiveRoleRefused, member.Path, code));
            }
        }

        if ((hadOwner || tenantId == null) && !owners.Values.Any(v => v))
            c.R.Errors.Add(tenantId == null ? App.Translations.ImportNewTenantOwnerRefused : App.Translations.ImportLastOwnerRefused);
        return c.R.Errors.Count > 0 && Refuse(c.R);
    }

    private static bool RefusedInvalid(YCtx c, Dictionary<string, object> root, List<YSection> present)
    {
        foreach (var u in Seq(root, "units")) c.FileKey("unit", Str(u, "symbol"));
        foreach (var u in Seq(root, "currencies")) c.FileKey("currency", Str(u, "code"));
        foreach (var u in Seq(Map(root, "catalog"), "services")) c.FileKey("service", Str(u, "code"));
        foreach (var u in Seq(Map(root, "catalog"), "items")) c.FileKey("item", Str(u, "code"));
        foreach (var u in Seq(root, "priceLists")) c.FileKey("servicePriceList", Str(u, "name"));
        foreach (var u in Seq(root, "warehouses")) c.FileKey("warehouse", Str(u, "name"));
        foreach (var s in present)
        {
            var n = 0;
            foreach (var node in Section(root, s.Path)) IndexRecord(c, s.Rec, node, null, s.Path + "[" + (n++) + "]");
        }
        foreach (var s in present)
        {
            var n = 0;
            foreach (var node in Section(root, s.Path)) ValidateRecord(c, s.Rec, node, s.Path + "[" + (n++) + "]");
        }
        if (!c.Opt.SettingsOnly) foreach (var validate in c.ExtraValidate) validate(c, root);
        InstanceYamlControls.Agree(c, root, present, target: false);
        return c.R.Errors.Count > 0 && Refuse(c.R);
    }

    private static bool Refuse(TenantYaml.Result r)
    {
        r.Refused = true;
        App.Log.Warning("InstanceYaml: " + r.Message());
        return true;
    }

    private static TenantYaml.Result Write(YCtx c, string yaml, string code, Dictionary<string, object> root, List<YSection> present, TenantYaml.Result settings)
    {
        var (db, r) = (c.Db, c.R);
        var written = TenantYaml.Import(db, yaml, c.Ctx, dryRun: false, instance: true);
        foreach (var kv in written.Sections) r.Sections[kv.Key] = kv.Value;

        r.Warnings.AddRange(written.Warnings.Except(settings.Warnings));
        if (!written.Ok) { r.Refused = written.Refused; r.Errors.AddRange(written.Errors); return r; }
        c.Tenant = written.Tenant ?? TenantContext.ByCode(db, code);
        c.ForgetDbIndex();
        r.Tenant = c.Tenant;

        if (c.NewTenant)
            foreach (var kv in c.Members)
            {
                var (tenant, user) = (c.Tenant, kv.Value.User);
                c.Chosen[kv.Key] = user == null || tenant == null ? null : db.TenantMembershipSet.Where(x => x.Tenant == tenant && x.User == user).FirstOrDefault();
            }
        if (!c.Opt.SettingsOnly) foreach (var extra in c.ExtraImport) extra(c, root);
        foreach (var s in present) WriteSection(c, root, s);
        foreach (var d in c.Deferred) d();
        db.SaveChangesWithoutEventPropagation();
        foreach (var hook in c.AfterImport) hook(c);
        db.SaveChangesWithoutEventPropagation();

        c.ForgetDbIndex();
        var agree = InstanceYamlControls.Agree(c, root, present, target: true);

        if (!c.Opt.SettingsOnly && c.Tenant != null && (r.Created + r.Updated > 0 || c.ChangedUncounted) && present.Any(s => !SetupSections.Contains(s.Path)))
        {
            var finance = FinanceAlerts.AfterImport(db, c.Tenant);
            if (finance != null) r.Warnings.Add(finance);
        }
        TenantContext.Reset(db);

        if (c.NewTenant && c.Ctx != null && !HasActiveOwner(db, c.Tenant))
        {
            r.Errors.Add(string.Format(App.Translations.ImportNewTenantWithoutOwner, c.Tenant?.Code));
            App.Log.Error($"InstanceYaml: the new company {c.Tenant?.Code} was written without an active owner");
            return r;
        }
        r.Ok = agree;

        App.Log.Info("InstanceYaml: " + r.Message());
        return r;
    }

    private static void WriteSection(YCtx c, Dictionary<string, object> root, YSection s)
    {
        foreach (var node in Section(root, s.Path))
        {
            if (FailFor != null && FailFor(s.Path + " " + Str(node, YCtx.KeyMark))) throw new InvalidOperationException("a failure the test instance forces");
            ImportRecord(c, s.Rec, node, null, null);
            if (c.Pending >= 400) { c.Db.SaveChangesWithoutEventPropagation(); c.Pending = 0; }
        }
        c.Db.SaveChangesWithoutEventPropagation(); c.Pending = 0;
    }

    public static bool HasBusinessData(AppDatabase db, Tenant tenant) =>
        Scope.OfTenant(db, tenant, db.SaleSet).Any() || Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Any() || Scope.OfTenant(db, tenant, db.PurchaseSet).Any();

    private static YCtx NewCtx(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, Options opt, TenantYaml.Result r)
    {
        var c = new YCtx { Db = db, Ctx = ctx, Tenant = tenant, Opt = opt, R = r };
        c.Sections = InstanceYamlSections.Build(c);
        return c;
    }

    public static IEnumerable<Dictionary<string, object>> Section(Dictionary<string, object> root, string path)
    {
        var dot = path.IndexOf('.');
        return dot < 0 ? Seq(root, path) : Seq(Map(root, path.Substring(0, dot)), path.Substring(dot + 1));
    }

    private static string NodeKey(YCtx c, YRecord rec, Dictionary<string, object> node, string parentKey, int n) =>
        rec.KeyYaml == null ? parentKey + "#" + n
        : rec.KeyOfNode != null ? rec.KeyOfNode(c, node, parentKey) ?? ""
        : AutoKey(node, Str(node, rec.KeyYaml).Trim());

    public const string Auto = "auto";

    public static bool IsAuto(string value) => string.Equals((value ?? "").Trim(), Auto, StringComparison.OrdinalIgnoreCase);

    public static string AutoKey(Dictionary<string, object> node, string key)
    {
        if (!IsAuto(key)) return key;
        var id = GuidOf(Str(node, "id"));
        return id == null ? "" : "draft-" + id.Value.ToString("N").Substring(0, 8);
    }

    private static void IndexRecord(YCtx c, YRecord rec, Dictionary<string, object> node, string parentKey, string path, int n = 0)
    {
        var key = NodeKey(c, rec, node, parentKey, n);
        if (key.Length == 0) { c.R.Errors.Add(string.Format(App.Translations.MsgExpNoKey, path, rec.KeyYaml ?? "key")); return; }
        if (!c.File.TryGetValue(rec.Kind, out var ix)) c.File[rec.Kind] = ix = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        if (ix.ContainsKey(key)) c.R.Errors.Add(string.Format(App.Translations.MsgExpTwice, path, rec.Kind, key));
        else ix[key] = node;

        var id = rec.KeyOnly ? null : GuidOf(Str(node, "id"));
        if (id != null)
        {
            if (!c.FileIds.TryGetValue(rec.Kind, out var ids)) c.FileIds[rec.Kind] = ids = new Dictionary<Guid, string>();
            if (ids.TryGetValue(id.Value, out var firstPath)) c.R.Errors.Add(string.Format(App.Translations.ImportSameRecordTwice, path, firstPath));
            else ids[id.Value] = path;
        }
        node[YCtx.KeyMark] = key;
        foreach (var ch in rec.Children) foreach (var cn in ChildNodes(node, ch, path)) IndexRecord(c, ch.Rec, cn.Node, key, cn.Path, cn.N);
    }

    private static void ValidateRecord(YCtx c, YRecord rec, Dictionary<string, object> node, string path, Func<object> parent = null, YChild via = null)
    {
        var key = Str(node, YCtx.KeyMark);
        var where = $"{path} ({rec.Kind} {key})";
        var id = Str(node, "id");
        if (id.Length > 0 && GuidOf(id) == null) c.R.Errors.Add(string.Format(App.Translations.MsgExpNotGuid, where, id));

        object existing = null;
        var looked = false;
        object Current()
        {
            if (!looked) { existing = Select(c, rec, node, key, parent?.Invoke(), via); looked = true; }
            return existing;
        }
        bool IsNew() => rec.KeyYaml == null || Current() == null;
        foreach (var f in rec.Fields)
        {
            if (!Has(node, f.Yaml))
            {
                if ((f.Required || (f.Kind == YK.Ref && YCtx.SchemaRequired(rec.Type, f.Prop))) && IsNew()) c.R.Errors.Add(string.Format(App.Translations.MsgExpRequired, where, f.Yaml));
                continue;
            }
            var v = Str(node, f.Yaml).Trim();
            switch (f.Kind)
            {
                case YK.Dec: if (v.Length > 0 && !TryDec(v, out _)) c.R.Errors.Add(string.Format(App.Translations.MsgExpNotNumber, where, f.Yaml, v)); break;
                case YK.Long: if (v.Length > 0 && !TryLong(v, out _)) c.R.Errors.Add(string.Format(App.Translations.MsgExpNotWholeNumber, where, f.Yaml, v)); break;
                case YK.Bool: if (v.Length > 0 && !IsBool(v)) c.R.Errors.Add(string.Format(App.Translations.MsgExpNotBool, where, f.Yaml, v)); break;
                case YK.Date: if (v.Length > 0 && !TryDate(v, out _)) c.R.Errors.Add(string.Format(App.Translations.MsgExpNotDate, where, f.Yaml, v)); break;
                case YK.Time: if (v.Length > 0 && !TryTime(v, out _)) c.R.Errors.Add(string.Format(App.Translations.MsgExpNotTimeFormat, where, f.Yaml, v)); break;
                case YK.Code:
                    {
                        var t = YCtx.Prop(rec.Type, f.Prop).PropertyType;
                        if (v.Length > 0 && YCtx.EntryOf(t, v) == null) c.R.Errors.Add(string.Format(App.Translations.MsgExpNotCode, where, f.Yaml, v, t.Name));
                        else if (v.Length == 0 && f.Required) c.R.Errors.Add(string.Format(App.Translations.MsgExpRequired, where, f.Yaml));
                        break;
                    }
                case YK.Codes:
                    {
                        var t = YCtx.Prop(rec.Type, f.Prop).PropertyType.GetGenericArguments().FirstOrDefault();
                        foreach (var code in Scalars(node, f.Yaml))
                            if (t != null && YCtx.EntryOf(t, code) == null) c.R.Errors.Add(string.Format(App.Translations.MsgExpNotCode, where, f.Yaml, code, t.Name));
                        break;
                    }
                case YK.User:

                    if (v.Length == 0 || c.PersonOf(f, v) != null) break;
                    c.R.Warnings.Add(f.AnyPerson ? string.Format(App.Translations.MsgExpNoUserLeftEmpty, where, v, f.Yaml)
                        : string.Format(App.Translations.MsgExpNotMemberLeftEmpty, where, f.Yaml, v));
                    break;
                case YK.Ref:
                    if (v.Length == 0) { if ((f.Required || YCtx.SchemaRequired(rec.Type, f.Prop)) && IsNew()) c.R.Errors.Add(string.Format(App.Translations.MsgExpRequired, where, f.Yaml)); break; }

                    if (c.InFile(f.Ref, v)) break;
                    var target = c.Resolve(f.Ref, v);
                    if (target == null || !Scope.MayReference(c.Db, target, c.Tenant))
                        c.R.Errors.Add(string.Format(App.Translations.MsgExpNoSuchRef, where, f.Yaml, v, f.Ref));
                    break;
                default: if (f.Required && v.Length == 0) c.R.Errors.Add(string.Format(App.Translations.MsgExpRequired, where, f.Yaml)); break;
            }
        }
        foreach (var t in new[] { "created", "modified" }) { var v = Str(node, t); if (v.Length > 0 && !TryTime(v, out _)) c.R.Errors.Add(string.Format(App.Translations.MsgExpNotTime, where, t, v)); }
        { var createdVia = Str(node, "createdVia"); if (createdVia.Length > 0 && typeof(Originated).IsAssignableFrom(rec.Type) && Origins.ByCode(createdVia) == null) c.R.Errors.Add(string.Format(App.Translations.MsgExpNotCode, where, "createdVia", createdVia, nameof(Origin))); }
        rec.OnValidate?.Invoke(c, node, where);

        if (rec.Skip != null && rec.Skip(c, node, rec.KeyYaml == null ? null : Current())) rec.OnSkip?.Invoke(c, node, where);
        if (rec.OnValidateNew != null && IsNew()) rec.OnValidateNew(c, node, where);
        foreach (var ch in rec.Children) foreach (var cn in ChildNodes(node, ch, path)) ValidateRecord(c, ch.Rec, cn.Node, cn.Path, () => Current() ?? NewRecord, ch);
    }

    private static readonly object NewRecord = new object();

    private static object Select(YCtx c, YRecord rec, Dictionary<string, object> node, string key, object parent, YChild via)
    {
        if (via != null && via.Single)
            return parent is Jetveo.Runtime.Api.Data.IBusinessEntity ? c.Ordered(via, parent).FirstOrDefault() : null;
        return rec.KeyYaml != null || parent == null ? Existing(c, rec, node, key, parent, via) : null;
    }

    private static object Chosen(YCtx c, YRecord rec, Dictionary<string, object> node, string key)
    {
        if (c.Chosen.TryGetValue(node, out var chosen)) return chosen;
        chosen = Existing(c, rec, node, key);
        c.Chosen[node] = chosen;
        return chosen;
    }

    private static object Existing(YCtx c, YRecord rec, Dictionary<string, object> node, string key, object parent = null, YChild via = null)
    {

        if (parent == null && via == null && c.Chosen.TryGetValue(node, out var chosen)) return chosen;
        var id = rec.KeyOnly ? null : GuidOf(Str(node, "id"));
        if (id != null)
        {
            var byId = Mine(c, FindById(c.Db, rec.Type, id.Value), parent, via);
            if (byId != null) return byId;
        }
        if (rec.FindUnder != null && parent is Jetveo.Runtime.Api.Data.IBusinessEntity && Mine(c, rec.FindUnder(c, parent, node), parent, via) is object under) return under;

        if (rec.KeyYaml != null && rec.FindUnder == null && c.DbIndex(rec.Kind).TryGetValue(key, out var e) && Mine(c, e, parent, via) is object byKey) return byKey;
        var found = Mine(c, rec.Find?.Invoke(c, node), parent, via);
        if (found != null) return found;

        return Mine(c, FindById(c.Db, rec.Type, NameGuid((c.Tenant?.Code ?? "") + "|" + rec.Kind + "|" + key + "|" + (id?.ToString() ?? ""))), parent, via);
    }

    private static object Mine(YCtx c, object e, object parent, YChild via)
    {
        if (e == null || !MayChange(c, e)) return null;
        if (via != null && !(parent is Jetveo.Runtime.Api.Data.IBusinessEntity p && YCtx.Get(e, via.ParentProp) is Jetveo.Runtime.Api.Data.IBusinessEntity of && of.Id == p.Id))
            return null;
        return e;
    }

    public static bool MayChange(YCtx c, object e)
    {
        if (e == null) return false;
        var tenantProp = e.GetType().GetProperty("Tenant", BindingFlags.Instance | BindingFlags.Public);
        if (tenantProp == null || tenantProp.PropertyType != typeof(Tenant)) return true;
        var owner = (Tenant)tenantProp.GetValue(e);
        if (owner != null) return c.Tenant != null && owner.Id == c.Tenant.Id;
        if (e is ITenantOwned) return false;
        return c.Ctx == null || TenancyUi.IsDeveloper(c.Ctx);
    }

    private static void Plan(YCtx c, YRecord rec, Dictionary<string, object> node, object parent, YChild via)
    {
        var key = Str(node, YCtx.KeyMark);
        var existing = Select(c, rec, node, key, parent, via);
        if (rec.Skip != null && rec.Skip(c, node, existing)) return;
        c.R.Count(SectionName(rec), existing == null ? 0 : (rec.Upsert ? 1 : 2));
        if (existing != null && !rec.Upsert) return;
        foreach (var ch in rec.Children) foreach (var cn in ChildNodes(node, ch, "")) Plan(c, ch.Rec, cn.Node, existing ?? NewRecord, ch);
    }

    private static string SectionName(YRecord rec) => rec.Kind == "company" ? "companies" : rec.Kind;

    private static void ImportRecord(YCtx c, YRecord rec, Dictionary<string, object> node, object parent, YChild via)
    {
        var key = Str(node, YCtx.KeyMark);
        var existing = Select(c, rec, node, key, parent, via);

        if (rec.Skip != null && rec.Skip(c, node, existing)) return;
        if (existing != null)
        {
            c.Remember(rec.Kind, key, existing);
            if (!rec.Upsert) { c.R.Count(SectionName(rec), 2); return; }
            var changed = false;
            if (rec.Write != null) changed |= rec.Write(c, existing, node);
            else
                foreach (var f in rec.Fields)
                    if (f.Prop != rec.State) changed |= ApplyField(c, rec, existing, f, node);
            changed |= ApplyState(rec, existing, node);
            c.R.Count(SectionName(rec), changed ? 1 : 2);
            c.Pending++;
            foreach (var ch in rec.Children) foreach (var cn in ChildNodes(node, ch, "")) ImportRecord(c, ch.Rec, cn.Node, existing, ch);
            return;
        }

        var fileId = rec.KeyOnly ? null : GuidOf(Str(node, "id"));
        var id = fileId;
        if (id == null || FindById(c.Db, rec.Type, id.Value) != null)
            id = NameGuid((c.Tenant?.Code ?? "") + "|" + rec.Kind + "|" + key + "|" + (id?.ToString() ?? ""));

        var stamp = c.Tenant != null && (rec.Tenant || typeof(ITenantOwned).IsAssignableFrom(rec.Type));
        object entity;
        using (stamp ? TenantContext.ForStamp(c.Tenant) : null)
        {
            entity = CreateEntity(c, rec, id.Value, e =>
            {
                if (via != null && parent != null) YCtx.Set(e, via.ParentProp, parent);
                if (stamp)
                {
                    YCtx.Set(e, "Tenant", c.Tenant);
                    YCtx.Set(e, "TenantCode", c.Tenant.Code ?? "");
                }
                if (rec.Write != null) rec.Write(c, e, node);
                else foreach (var f in rec.Fields) if (f.Prop != rec.State) ApplyField(c, rec, e, f, node, deferOk: false);
            });
        }

        if (rec.Write != null) rec.Write(c, entity, node);
        else foreach (var f in rec.Fields) if (f.Prop != rec.State && f.Kind != YK.Codes) ApplyField(c, rec, entity, f, node);
        if (via != null && parent != null) YCtx.Set(entity, via.ParentProp, parent);
        if (stamp)
        {
            YCtx.Set(entity, "Tenant", c.Tenant);
            YCtx.Set(entity, "TenantCode", c.Tenant.Code ?? "");
        }
        ApplyState(rec, entity, node);
        if (rec.Stamp && entity is TimeStamp ts)
        {

            InstanceYamlSnapshot.Stamp(ts,
                TryTime(Str(node, "created"), out var cr) ? cr : (DateTime?)null, c.MemberOf(Str(node, "createdBy")),
                TryTime(Str(node, "modified"), out var md) ? md : (DateTime?)null, c.MemberOf(Str(node, "modifiedBy")));
        }

        if (entity is Originated made && (c.Ctx == null || TenancyUi.IsDeveloper(c.Ctx)) && Origins.ByCode(Str(node, "createdVia")) is Origin fileOrigin)
            Origins.Set(made, fileOrigin, Str(node, "createdViaActor"));
        rec.OnCreated?.Invoke(c, entity, node, parent);
        c.Remember(rec.Kind, key, entity);
        c.R.Count(SectionName(rec), 0);
        c.Pending++;
        foreach (var ch in rec.Children) foreach (var cn in ChildNodes(node, ch, "")) ImportRecord(c, ch.Rec, cn.Node, entity, ch);
    }

    public static IEnumerable<(Dictionary<string, object> Node, string Path, int N)> ChildNodes(Dictionary<string, object> node, YChild ch, string path)
    {
        if (ch.Single)
        {
            var m = Map(node, ch.Yaml);
            if (m.Count > 0) yield return (m, path + "." + ch.Yaml, 1);
            yield break;
        }
        var k = 0;
        foreach (var cn in Seq(node, ch.Yaml)) { yield return (cn, path + "." + ch.Yaml + "[" + k + "]", k + 1); k++; }
    }

    private static bool ApplyState(YRecord rec, object e, Dictionary<string, object> node)
    {
        if (rec.State == null || !Has(node, "status")) return false;
        var entry = YCtx.EntryOf(YCtx.Prop(rec.Type, rec.State).PropertyType, Str(node, "status"));
        if (entry == null || YCtx.CodeOf(YCtx.Get(e, rec.State)) == YCtx.CodeOf(entry)) return false;
        InstanceYamlSnapshot.SetState(e, entry);
        return true;
    }

    private static bool ApplyField(YCtx c, YRecord rec, object e, YField f, Dictionary<string, object> node, bool deferOk = true)
    {
        if (!Has(node, f.Yaml)) return false;
        var raw = Str(node, f.Yaml);
        var v = raw.Trim();
        var p = YCtx.Prop(e.GetType(), f.Prop);
        object value;
        switch (f.Kind)
        {
            case YK.Str: value = v; break;
            case YK.Text: value = raw.TrimEnd('\n'); break;
            case YK.Dec: value = TryDec(v, out var d) ? d : Nullable.GetUnderlyingType(p.PropertyType) != null ? (decimal?)null : 0m; break;
            case YK.Long: value = TryLong(v, out var l) ? l : 0L; break;
            case YK.Bool: value = BoolOf(v, false); break;
            case YK.Date: value = TryDate(v, out var dt) ? dt : (DateTime?)null; if (value == null && p.PropertyType == typeof(DateTime)) return false; break;
            case YK.Time: value = TryTime(v, out var tm) ? tm : (DateTime?)null; if (value == null && p.PropertyType == typeof(DateTime)) return false; break;
            case YK.Code: value = YCtx.EntryOf(p.PropertyType, v); if (value == null) return false; break;
            case YK.User: value = c.PersonOf(f, v); break;
            case YK.Ref:
                value = v.Length == 0 ? null : c.Resolve(f.Ref, v);
                if (value == null && v.Length > 0 && c.InFile(f.Ref, v))
                {

                    if (deferOk) DeferRef(c, e, f, v);
                    return false;
                }
                break;
            case YK.Codes: return ApplyCodes(e, p, f, node);
            default: return false;
        }
        var current = p.GetValue(e);
        if (Equals(current, value) || (value is string s && (current as string ?? "") == s)) return false;
        if (value == null && p.PropertyType.IsValueType && Nullable.GetUnderlyingType(p.PropertyType) == null) return false;
        if (value is DateTime dv && Nullable.GetUnderlyingType(p.PropertyType) == typeof(DateTime)) value = (DateTime?)dv;
        p.SetValue(e, value);
        return true;
    }

    private static void DeferRef(YCtx c, object e, YField f, string key)
    {
        var kind = f.Ref;
        c.Deferred.Add(() => { var t = c.Resolve(kind, key); if (t != null) YCtx.Set(e, f.Prop, t); });
    }

    private static bool ApplyCodes(object e, PropertyInfo p, YField f, Dictionary<string, object> node)
    {
        var coll = p.GetValue(e);
        var t = p.PropertyType.GetGenericArguments().First();
        var want = Scalars(node, f.Yaml).Select(x => YCtx.EntryOf(t, x)).Where(x => x != null).ToList();
        var have = ((IEnumerable)coll).Cast<object>().ToList();
        if (have.Select(YCtx.CodeOf).OrderBy(x => x).SequenceEqual(want.Select(YCtx.CodeOf).OrderBy(x => x))) return false;
        var clear = coll.GetType().GetMethod("Clear"); var add = coll.GetType().GetMethod("Add");
        clear.Invoke(coll, null);
        foreach (var x in want) add.Invoke(coll, new[] { x });
        return true;
    }

    private static readonly MethodInfo CreateTypedMethod = typeof(InstanceYaml).GetMethod(nameof(CreateTyped), BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly MethodInfo FindTypedMethod = typeof(InstanceYaml).GetMethod(nameof(FindTyped), BindingFlags.NonPublic | BindingFlags.Static);

    private static object CreateEntity(YCtx c, YRecord rec, Guid id, Action<object> fill) =>
        CreateTypedMethod.MakeGenericMethod(rec.Type).Invoke(null, new object[] { c.Db, id, fill });

    public static object FindById(AppDatabase db, Type type, Guid id) =>
        FindTypedMethod.MakeGenericMethod(type).Invoke(null, new object[] { db, id });

    private static T CreateTyped<T>(AppDatabase db, Guid id, Action<object> fill) where T : class, Jetveo.Runtime.Api.Data.IBusinessEntity, new() =>
        InstanceYamlSnapshot.Create(SetOf<T>(db), id, e => fill(e));

    private static T FindTyped<T>(AppDatabase db, Guid id) where T : class, Jetveo.Runtime.Api.Data.IBusinessEntity, new()
    {
        var x = System.Linq.Expressions.Expression.Parameter(typeof(T), "x");
        var byId = System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(
            System.Linq.Expressions.Expression.Equal(System.Linq.Expressions.Expression.Property(x, "Id"), System.Linq.Expressions.Expression.Constant(id)), x);
        return SetOf<T>(db).FirstOrDefault(byId);
    }

    public static Jetveo.Runtime.Api.Data.IEntityTable<T> SetOf<T>(AppDatabase db) where T : class, Jetveo.Runtime.Api.Data.IBusinessEntity, new() =>
        (Jetveo.Runtime.Api.Data.IEntityTable<T>)(typeof(AppDatabase).GetProperty(typeof(T).Name + "Set")?.GetValue(db)
            ?? throw new InvalidOperationException("AppDatabase has no " + typeof(T).Name + "Set"));
}
