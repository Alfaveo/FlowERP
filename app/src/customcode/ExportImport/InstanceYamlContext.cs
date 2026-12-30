namespace FlowERP;

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using static InstanceYamlIo;

public enum YK { Str, Text, Dec, Long, Bool, Date, Time, Code, Ref, User, Codes }

public sealed class YField
{
    public string Yaml, Prop, Ref;
    public YK Kind;
    public bool Required;
    public static YField S(string y, string p) => new YField { Yaml = y, Prop = p, Kind = YK.Str };
    public static YField T(string y, string p) => new YField { Yaml = y, Prop = p, Kind = YK.Text };
    public static YField D(string y, string p) => new YField { Yaml = y, Prop = p, Kind = YK.Dec };
    public static YField L(string y, string p) => new YField { Yaml = y, Prop = p, Kind = YK.Long };
    public static YField B(string y, string p) => new YField { Yaml = y, Prop = p, Kind = YK.Bool };
    public static YField Dt(string y, string p) => new YField { Yaml = y, Prop = p, Kind = YK.Date };
    public static YField Tm(string y, string p) => new YField { Yaml = y, Prop = p, Kind = YK.Time };
    public static YField C(string y, string p) => new YField { Yaml = y, Prop = p, Kind = YK.Code };
    public static YField R(string y, string p, string kind) => new YField { Yaml = y, Prop = p, Kind = YK.Ref, Ref = kind };
    public static YField U(string y, string p) => new YField { Yaml = y, Prop = p, Kind = YK.User };
    public static YField Cs(string y, string p) => new YField { Yaml = y, Prop = p, Kind = YK.Codes };
    public YField Req() { Required = true; return this; }

    public bool AnyPerson;
    public YField Platform() { AnyPerson = true; return this; }
}

public sealed class YChild
{
    public string Yaml;
    public YRecord Rec;
    public string ParentProp;
    public bool Single;
    public Func<YCtx, object, IEnumerable<object>> Of;
}

public sealed class YRecord
{
    public string Kind;
    public Type Type;
    public string KeyYaml;
    public Func<YCtx, object, string> KeyOf;
    public Func<YCtx, Dictionary<string, object>, string, string> KeyOfNode;
    public Func<YCtx, IEnumerable<object>> All;
    public string State;
    public bool Stamp;
    public bool Tenant;
    public bool Upsert;
    public bool KeyOnly;
    public List<YField> Fields = new List<YField>();
    public List<YChild> Children = new List<YChild>();
    public Func<object, IComparable> Order;
    public Action<YCtx, object, Dictionary<string, object>, object> OnCreated;
    public Action<YCtx, object, InstanceYamlWriter, int> OnExport;
    public Action<YCtx, Dictionary<string, object>, string> OnValidate;
    public Action<YCtx, Dictionary<string, object>, string> OnValidateNew;
    public Func<YCtx, Dictionary<string, object>, object> Find;
    public Func<YCtx, object, Dictionary<string, object>, object> FindUnder;
    public Func<YCtx, object, Dictionary<string, object>, bool> Write;
    public Func<YCtx, Dictionary<string, object>, object, bool> Skip;
    public Action<YCtx, Dictionary<string, object>, string> OnSkip;
    public YRecord F(params YField[] f) { Fields.AddRange(f); return this; }
    public YRecord C(string yaml, YRecord rec, string parentProp, Func<YCtx, object, IEnumerable<object>> of, bool single = false)
    { Children.Add(new YChild { Yaml = yaml, Rec = rec, ParentProp = parentProp, Of = of, Single = single }); return this; }
}

public sealed class YMember
{
    public Dictionary<string, object> Node;
    public string Path;
    public BusinessUser<UserProfile> User;
    public TenantMembership Stored;
    public TenantRole Role;
    public bool RoleGiven;
    public bool Active;
    public bool ActiveGiven;
}

public sealed class YSection
{
    public string Path;
    public YRecord Rec;
    public Func<YCtx, IEnumerable<object>> Select;
    public bool Business;
    public string Module;

}

public sealed class YCtx
{
    public AppDatabase Db;
    public IBusinessContext<UserProfile> Ctx;
    public Tenant Tenant;
    public InstanceYaml.Options Opt;
    public TenantYaml.Result R;
    public List<YSection> Sections;
    public Dictionary<string, YRecord> Kinds = new Dictionary<string, YRecord>();

    public Dictionary<Guid, string> KeyById = new Dictionary<Guid, string>();
    public HashSet<Guid> Selected = new HashSet<Guid>();

    public Dictionary<string, Dictionary<string, Dictionary<string, object>>> File = new Dictionary<string, Dictionary<string, Dictionary<string, object>>>();
    public Dictionary<string, Dictionary<string, object>> Made = new Dictionary<string, Dictionary<string, object>>();

    public Dictionary<Dictionary<string, object>, object> Chosen = new Dictionary<Dictionary<string, object>, object>();

    public bool NewTenant;

    public Dictionary<Dictionary<string, object>, YMember> Members = new Dictionary<Dictionary<string, object>, YMember>();

    public Dictionary<string, Dictionary<Guid, string>> FileIds = new Dictionary<string, Dictionary<Guid, string>>();
    private readonly Dictionary<string, Dictionary<string, object>> dbIndex = new Dictionary<string, Dictionary<string, object>>();
    public List<Action> Deferred = new List<Action>();
    public List<Action<YCtx, InstanceYamlWriter>> ExtraExport = new List<Action<YCtx, InstanceYamlWriter>>();
    public List<Action<YCtx, Dictionary<string, object>>> ExtraImport = new List<Action<YCtx, Dictionary<string, object>>>();

    public List<Action<YCtx, Dictionary<string, object>>> ExtraValidate = new List<Action<YCtx, Dictionary<string, object>>>();
    public List<Action<YCtx>> AfterImport = new List<Action<YCtx>>();
    public Dictionary<string, object> Cache = new Dictionary<string, object>();
    public int Pending;

    public bool ChangedUncounted;

    public const string KeyMark = "__key";

    private static readonly Dictionary<string, PropertyInfo> props = new Dictionary<string, PropertyInfo>();
    public static PropertyInfo Prop(Type t, string name)
    {
        var k = t.FullName + "." + name;
        lock (props)
        {
            if (!props.TryGetValue(k, out var p))
            {
                p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
                    ?? throw new InvalidOperationException($"InstanceYaml: {t.Name} has no property {name}");
                props[k] = p;
            }
            return p;
        }
    }
    public static object Get(object e, string prop) => Prop(e.GetType(), prop).GetValue(e);

    private static readonly Dictionary<string, bool> requiredRefs = new Dictionary<string, bool>();
    public static bool SchemaRequired(Type t, string prop)
    {
        var k = t.FullName + "." + prop;
        lock (requiredRefs)
        {
            if (requiredRefs.TryGetValue(k, out var r)) return r;
            var data = t.Assembly.GetType(t.FullName + "_DataEntity");
            r = data != null && data.GetProperties().Any(p => p.Name.StartsWith(prop + "_") && p.Name.EndsWith("_Id") && p.PropertyType == typeof(Guid));
            requiredRefs[k] = r;
            return r;
        }
    }
    public static void Set(object e, string prop, object value) => Prop(e.GetType(), prop).SetValue(e, value);

    public static IEnumerable<object> Entries(Type codebook) =>
        ((IEnumerable)(codebook.GetProperty("AllEntries", BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly)
            ?? codebook.GetProperty("AllEntries", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy)).GetValue(null)).Cast<object>();
    public static string CodeOf(object entry) => entry == null ? "" : (string)entry.GetType().GetProperty("Code").GetValue(entry);
    public static object EntryOf(Type codebook, string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var c = code.Trim();
        var all = Entries(codebook).ToList();
        var hit = all.FirstOrDefault(x => string.Equals(CodeOf(x), c, StringComparison.OrdinalIgnoreCase));

        if (hit == null && codebook == typeof(Country)) hit = all.FirstOrDefault(x => string.Equals(((Country)x).CountryCode, c, StringComparison.OrdinalIgnoreCase));
        return hit;
    }

    private List<BusinessUser<UserProfile>> users;

    public BusinessUser<UserProfile> UserOf(string who)
    {
        if (string.IsNullOrWhiteSpace(who)) return null;
        users ??= App.Security.Users.ToList();
        return users.FirstOrDefault(u => string.Equals(u.Email, who.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? users.FirstOrDefault(u => string.Equals(u.Login, who.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private readonly Dictionary<string, BusinessUser<UserProfile>> members = new Dictionary<string, BusinessUser<UserProfile>>(StringComparer.OrdinalIgnoreCase);

    public BusinessUser<UserProfile> MemberOf(string who)
    {
        if (string.IsNullOrWhiteSpace(who)) return null;
        var user = UserOf(who);
        if (user == null) return null;
        var key = who.Trim();
        if (members.TryGetValue(key, out var known)) return known;

        var inFile = ActiveInFile(key);
        var member = Scope.IsPerson(user) && (inFile ?? (Tenant != null && Scope.IsMember(Db, user, Tenant))) ? user : null;
        members[key] = member;
        return member;
    }

    private bool? ActiveInFile(string who)
    {
        var user = UserOf(who);
        var m = user == null ? null : Members.Values.FirstOrDefault(x => x.User != null && x.User.Id == user.Id);
        return m != null && m.ActiveGiven ? m.Active : (bool?)null;
    }

    public BusinessUser<UserProfile> PersonOf(YField f, string who) => f.AnyPerson ? UserOf(who) : MemberOf(who);

    public static string UserKey(BusinessUser<UserProfile> u) => UserKey(u?.User);

    public static string UserKey(BusinessUser u) =>
        u == null || u.Type == BusinessUserType.TechnicalUser ? "" : !string.IsNullOrWhiteSpace(u.Email) ? u.Email : u.Login ?? "";

    public string KeyOf(string kind, object e)
    {
        if (e == null) return "";
        var id = ((Jetveo.Runtime.Api.Data.IBusinessEntity)e).Id;
        if (KeyById.TryGetValue(id, out var k)) return k;
        var rec = Kinds[kind];
        return rec.KeyOf != null ? rec.KeyOf(this, e) ?? "" : "";
    }

    public Dictionary<string, object> DbIndex(string kind)
    {
        if (dbIndex.TryGetValue(kind, out var ix)) return ix;
        ix = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        dbIndex[kind] = ix;
        var rec = Kinds[kind];
        if (rec.All != null)
        {
            foreach (var e in rec.All(this)) AddToIndex(ix, KeyOf(kind, e), e);
        }
        else
        {

            foreach (var parent in Kinds.Values)
                foreach (var ch in parent.Children.Where(c => c.Rec == rec))
                    IndexChildren(ix, kind, parent.Kind, ch);
        }
        return ix;
    }

    private void IndexChildren(Dictionary<string, object> ix, string kind, string parentKind, YChild ch)
    {
        foreach (var pe in DbIndex(parentKind))
        {
            var list = Ordered(ch, pe.Value).ToList();
            for (var n = 0; n < list.Count; n++)
                AddToIndex(ix, ch.Rec.KeyYaml == null ? pe.Key + "#" + (n + 1) : KeyOf(kind, list[n]), list[n]);
        }
    }

    private static void AddToIndex(Dictionary<string, object> ix, string key, object e)
    {
        if (key.Length > 0 && !ix.ContainsKey(key)) ix[key] = e;
    }

    public IEnumerable<object> Ordered(YChild ch, object parent)
    {
        var items = ch.Of(this, parent).Where(x => x != null).ToList();

        if (ch.Rec.KeyYaml != null && ch.Rec.KeyOf != null && !ch.Single)
            return (ch.Rec.Order != null ? items.OrderBy(ch.Rec.Order) : items.OrderBy(x => 0))
                .ThenBy(x => KeyOf(ch.Rec.Kind, x), StringComparer.Ordinal).ThenBy(x => ((Jetveo.Runtime.Api.Data.IBusinessEntity)x).Id).ToList();
        return ch.Rec.Order != null ? items.OrderBy(ch.Rec.Order).ThenBy(x => ((Jetveo.Runtime.Api.Data.IBusinessEntity)x).Id).ToList() : items;
    }

    public object Resolve(string kind, string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        if (Made.TryGetValue(kind, out var m) && m.TryGetValue(key, out var made)) return made;
        return DbIndex(kind).TryGetValue(key, out var e) ? e : null;
    }

    public bool InFile(string kind, string key) => File.TryGetValue(kind, out var f) && f.ContainsKey(key);

    public void FileKey(string kind, string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        if (!File.TryGetValue(kind, out var ix)) File[kind] = ix = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        ix[key.Trim()] = new Dictionary<string, object>();
    }

    public void ForgetDbIndex() => dbIndex.Clear();

    public void Remember(string kind, string key, object e)
    {
        if (!Made.TryGetValue(kind, out var m)) Made[kind] = m = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        m[key] = e;
    }
}
