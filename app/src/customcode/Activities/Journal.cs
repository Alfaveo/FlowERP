namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

public static class Journal
{

    public const string CostClassify = "cost.classify";

    public const string CostConfirm = "cost.confirm";

    public const string CostUndo = "cost.undo";

    public const string CostProposal = "cost.proposal";

    public const string CostProposalUndo = "cost.proposal-undo";

    public const string PurposeProposal = "purpose.proposal";

    public const string PurposeUndo = "purpose.undo";

    public const string PurposeSet = "purpose.set";

    public const string InvoiceSuggestion = "invoice.suggestion";

    public const string CostSuggestion = "cost.suggestion";

    public const string SalesSuggestion = "sales.suggestion";

    public const string FinanceSuggestion = "finance.suggestion";

    public const string InvoiceDraft = "invoice.draft";

    public const string InvoiceFaktApp = "invoice.faktapp";

    public const string InvoicePaymentReport = "invoice.payment-report";

    public const string InvoiceFaktAppPayment = "invoice.faktapp-payment";

    public const string CostInvoiceFaktApp = "cost-invoice.faktapp";

    public const string InvoiceDaily = "invoice.daily";

    public const string TrustSet = "trust.set";

    public const string TrustUndo = "trust.undo";

    public const string PartnerEvent = "partner.event";

    public const string EngineStep = "engine.step";

    public const string OrderImport = "order.import";

    public const string PeopleBirthday = "people.birthday";

    public const string State = "state";

    public const string NoReadPermission = "-";

    public const string EveryMember = "*";

    public const string ByTaskKind = "kind";

    private static readonly IReadOnlyDictionary<string, string> ReadPermissions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [CostClassify] = nameof(Permission.CostsView),
        [CostConfirm] = nameof(Permission.CostsView),
        [CostUndo] = nameof(Permission.CostsView),

        [CostProposal] = nameof(Permission.CostsView),
        [CostProposalUndo] = nameof(Permission.CostsView),

        [PurposeProposal] = nameof(Permission.CostsView),
        [PurposeUndo] = nameof(Permission.CostsView),
        [PurposeSet] = nameof(Permission.CostsView),
        [InvoiceDraft] = nameof(Permission.InvoiceIssue),
        [InvoiceSuggestion] = nameof(Permission.InvoiceDraftEdit),
        [CostSuggestion] = nameof(Permission.CostsView),
        [SalesSuggestion] = EveryMember,
        [FinanceSuggestion] = nameof(Permission.ReportsView),
        [InvoiceFaktApp] = nameof(Permission.InvoiceIssue),
        [InvoicePaymentReport] = nameof(Permission.InvoiceIssue),
        [InvoiceFaktAppPayment] = nameof(Permission.InvoiceIssue),

        [CostInvoiceFaktApp] = nameof(Permission.CostsView),
        [InvoiceDaily] = nameof(Permission.InvoiceIssue),

        [TrustSet] = nameof(Permission.TrustChange),
        [TrustUndo] = nameof(Permission.TrustChange),

        [PartnerEvent] = nameof(Permission.IntegrationsManage),

        [EngineStep] = EveryMember,

        [OrderImport] = EveryMember,

        [PeopleBirthday] = nameof(Permission.HrView),
        [State + ":" + nameof(OutgoingInvoice)] = nameof(Permission.InvoiceIssue),
        [State + ":" + nameof(Sale)] = EveryMember,
        [State + ":" + nameof(SalesEnquiry)] = EveryMember,
        [State + ":" + nameof(SalesOffer)] = EveryMember,
        [State + ":" + nameof(SalesOrder)] = EveryMember,
        [State + ":" + nameof(SalesDeliveryNote)] = EveryMember,
        [State + ":" + nameof(Purchase)] = EveryMember,
        [State + ":" + nameof(PurchaseOrder)] = EveryMember,
        [State + ":" + nameof(PurchaseDeliveryNote)] = EveryMember,
        [State + ":" + nameof(CustomerItemPriceList)] = EveryMember,
        [State + ":" + nameof(Contact)] = EveryMember,
        [State + ":" + nameof(Activity)] = ByTaskKind,
    };

    private static string KeyOf(string action, string entityType) => action == State ? State + ":" + (entityType ?? "") : action ?? "";

    public static bool ReadPermissionOf(string action, string entityType, out string readPermission)
    {
        readPermission = null;
        if (!ReadPermissions.TryGetValue(KeyOf(action, entityType), out var permission))
            return false;
        if (entityType == nameof(IncomingInvoiceItem) && permission != nameof(Permission.CostsView))
            return false;
        readPermission = permission;
        return true;
    }

    public static string TrustActionOf(string action) =>
        action == CostClassify || action == CostProposal ? TrustLevels.CostClassification
        : action == PurposeProposal ? TrustLevels.PurposeAssignment
        : null;

    public static JournalEntry Append(AppDatabase db, Tenant tenant, string action, JournalEntry entry)
    {
        if (action == State)
        {
            App.Log.Error("[Journal] a state change through Append is not written: AppendState takes the record's type from the record.");
            throw new InvalidOperationException("A journal state change is written by Journal.AppendState, not Append.");
        }
        return Write(db, tenant, action, entry);
    }

    public static JournalEntry AppendState<T>(AppDatabase db, Tenant tenant, T record, string fromState, string toState, JournalEntry entry) where T : class, IEntity
    {
        if (record == null || entry == null)
            throw new ArgumentNullException(record == null ? nameof(record) : nameof(entry));
        if (typeof(T).IsInterface || typeof(T).IsAbstract)
            throw new InvalidOperationException($"A journal state change needs the record's own type, not {typeof(T).Name}.");
        entry.EntityType = typeof(T).Name;
        entry.EntityId = record.Id.ToString();
        entry.FromState = fromState ?? "";
        entry.ToState = toState ?? "";
        return Write(db, tenant, State, entry, record);
    }

    private static JournalEntry Write(AppDatabase db, Tenant tenant, string action, JournalEntry entry, IEntity record = null)
    {
        if (db == null || entry == null)
            throw new ArgumentNullException(db == null ? nameof(db) : nameof(entry));
        if (tenant == null)
        {
            App.Log.Error($"[Journal] an entry of {action} without a tenant is not written (fail closed).");
            throw new InvalidOperationException($"A journal entry of {action} without a tenant is not written.");
        }

        if (!ReadPermissionOf(action, entry.EntityType, out var readPermission))
        {
            App.Log.Error($"[Journal] the action {KeyOf(action, entry.EntityType)} of {entry.EntityType} has no read permission (no row of the table, or a line of a supplier invoice without CostsView): the entry is not written (fail closed).");
            throw new InvalidOperationException($"The journal action {KeyOf(action, entry.EntityType)} has no read permission: the entry is not written.");
        }

        if (readPermission == ByTaskKind)
        {
            if (!(record is Activity task))
            {
                App.Log.Error($"[Journal] the action {KeyOf(action, entry.EntityType)} reads by a task's kind, but the record is no task: the entry is not written (fail closed).");
                throw new InvalidOperationException($"The journal action {KeyOf(action, entry.EntityType)} reads by a task's kind and needs the task: the entry is not written.");
            }
            readPermission = ActivityKinds.JournalReadPermission(task);
        }
        entry.Tenant = tenant;
        entry.TenantCode = tenant.Code ?? "";
        entry.Action = action;
        entry.ReadPermission = readPermission;

        entry.Correction = JournalCorrections.KeyOf(entry.Correction);

        if (entry.At == default(DateTime))
            entry.At = DateTime.Now;

        if (string.IsNullOrEmpty(entry.TrustLevelCode))
        {
            var trustAction = TrustActionOf(action);
            entry.TrustLevelCode = trustAction != null && entry.Origin?.Code != nameof(Origin.PERSON) ? TrustLevels.Effective(db, tenant, trustAction) : "";
        }

        var added = db.JournalEntrySet.Add(entry);
        Track(added);
        return added;
    }

    public static JournalEntry AppendOnce(AppDatabase db, Tenant tenant, string action, JournalEntry entry)
    {
        if (db == null || entry == null)
            throw new ArgumentNullException(db == null ? nameof(db) : nameof(entry));
        if (tenant != null)
        {
            var latest = LatestInputs(db, tenant, action, entry.EntityType ?? "", entry.EntityId ?? "");
            if (latest != null && latest == (entry.Inputs ?? ""))
                return null;
        }
        return Append(db, tenant, action, entry);
    }

    private sealed class Written
    {
        public long Order;
    }

    private static readonly ConditionalWeakTable<JournalEntry, Written> Order = new ConditionalWeakTable<JournalEntry, Written>();
    private static long writtenSoFar;

    private static void Track(JournalEntry added)
    {
        if (added != null)
            Order.AddOrUpdate(added, new Written { Order = System.Threading.Interlocked.Increment(ref writtenSoFar) });
    }

    private static string LatestInputs(AppDatabase db, Tenant tenant, string action, string type, string id)
    {
        var saved = db.JournalEntrySet.Where(e => e.Tenant == tenant && e.Action == action && e.EntityType == type && e.EntityId == id)
            .OrderByDescending(e => e.At).Select(e => new { e.At, e.Inputs }).FirstOrDefault();

        var tracked = db.JournalEntrySet.Local.Where(e => e != null && e.Action == action && (e.EntityType ?? "") == type && (e.EntityId ?? "") == id
                && (e.Tenant == tenant || (e.Tenant != null && e.Tenant.Id == tenant.Id)))
            .OrderByDescending(e => e.At).ThenByDescending(e => Order.TryGetValue(e, out var w) ? w.Order : 0L)
            .FirstOrDefault();
        if (tracked != null && (saved == null || tracked.At >= saved.At))
            return tracked.Inputs ?? "";
        return saved?.Inputs;
    }

    public static void Drop(AppDatabase db, JournalEntry entry)
    {
        if (db != null && entry != null)
            db.JournalEntrySet.Delete(entry);
    }

    public static bool CanRead(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry) =>
        entry != null && entry.Tenant != null && JournalAccess.Readable(db, ctx, entry.Tenant).Contains(entry.ReadPermission ?? "");

    public static bool IsUndone(AppDatabase db, JournalEntry entry) =>
        db != null && entry != null && db.JournalEntrySet.Any(e => e.Undoes != null && e.Undoes.Id == entry.Id);

    public static string Values(params (string Key, object Value)[] pairs)
    {
        var map = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs ?? new (string, object)[0])
            map[key] = value is DateTime d ? d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : value;
        return System.Text.Json.JsonSerializer.Serialize(map);
    }

    public static string Version(params string[] parts)
    {
        var text = string.Join("|", (parts ?? new string[0]).Select(p => p ?? ""));
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).Substring(0, 12).ToLowerInvariant();
    }

    public static string ValueOf(string json, string key)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json) || key == null) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty(key, out var v)
                && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        }
        catch (Exception) { return null; }
    }

    private sealed class Undoer
    {
        public Undoer(Func<AppDatabase, IBusinessContext<UserProfile>, Tenant, bool> may, Func<AppDatabase, IBusinessContext<UserProfile>, JournalEntry, string> run)
        {
            May = may;
            Run = run;
        }

        public readonly Func<AppDatabase, IBusinessContext<UserProfile>, Tenant, bool> May;

        public readonly Func<AppDatabase, IBusinessContext<UserProfile>, JournalEntry, string> Run;
    }

    private static readonly IReadOnlyDictionary<string, Undoer> Undoers = new Dictionary<string, Undoer>(StringComparer.Ordinal)
    {
        [CostClassify] = new Undoer((db, ctx, tenant) => Access.CanIn(ctx, db, Permission.CostsView, tenant), CostClassifier.Undo),

        [CostProposal] = new Undoer((db, ctx, tenant) => Access.CanIn(ctx, db, Permission.CostsView, tenant), CostClassificationProposal.Undo),

        [PurposeProposal] = new Undoer((db, ctx, tenant) => Access.CanIn(ctx, db, Permission.CostsView, tenant), PurposeAssignmentProposal.Undo),
    };

    public static bool MayUndo(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry)
    {
        try { return UndoText(db, ctx, entry) == ""; }
        catch (Exception e)
        {
            App.Log.Warning($"[Journal] Undo refused (fail closed): {e.Message}");
            return false;
        }
    }

    public static string UndoText(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry)
    {
        if (db == null || entry == null || entry.Tenant == null || !CanRead(db, ctx, entry))
            return App.Translations.MsgFinUndoNotReversible;
        if (JournalAccess.Undone(db, ctx).Contains(entry.Id))
            return App.Translations.MsgJournalUndoAlready;
        if (!entry.Reversible || entry.Undoes != null || !Undoers.TryGetValue(entry.Action ?? "", out var undoer))
            return string.IsNullOrWhiteSpace(entry.Correction) ? App.Translations.MsgFinUndoNotReversible : JournalCorrections.TextOf(entry.Correction);
        if (entry.Tenant.Id != TenantContext.CurrentId(db, ctx))
            return string.Format(App.Translations.MsgJournalUndoOtherCompany, entry.TenantCode ?? "");
        if (!Access.CanWriteIn(ctx, db, entry.Tenant) || !undoer.May(db, ctx, entry.Tenant))
            return App.Translations.MsgJournalUndoNotAllowed;
        return "";
    }

    public static string Undo(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry)
    {
        var why = UndoText(db, ctx, entry);
        if (why != "")
            throw new BusinessException(why);
        if (IsUndone(db, entry))
            throw new BusinessException(App.Translations.MsgJournalUndoAlready);
        var what = Undoers[entry.Action].Run(db, ctx, entry);
        return string.Format(App.Translations.MsgJournalUndone, what);
    }

    public static Dictionary<Guid, DateTime> UndoneLines(AppDatabase db, Tenant tenant) => LinesUndoneBy(db, tenant, CostUndo);

    public static Dictionary<Guid, DateTime> RuleUndoneLines(AppDatabase db, Tenant tenant) =>
        LinesUndoneBy(db, tenant, CostUndo, before => ValueOf(before, "Classification") != CostClassification.ACCOUNT.Code);

    public static Dictionary<Guid, DateTime> PurposeUndoneLines(AppDatabase db, Tenant tenant) => LinesUndoneBy(db, tenant, PurposeUndo);

    public static Dictionary<Guid, DateTime> PurposeSetLines(AppDatabase db, Tenant tenant) => LinesUndoneBy(db, tenant, PurposeSet);

    private static Dictionary<Guid, DateTime> LinesUndoneBy(AppDatabase db, Tenant tenant, string action, Func<string, bool> keep = null)
    {
        var undone = new Dictionary<Guid, DateTime>();
        if (db == null || tenant == null)
            return undone;
        var rows = db.JournalEntrySet.Where(e => e.Tenant == tenant && e.Action == action && e.EntityType == nameof(IncomingInvoiceItem))
            .Select(e => new { e.EntityId, e.At, e.Before }).ToList();
        foreach (var row in rows)
            if ((keep == null || keep(row.Before)) && Guid.TryParse(row.EntityId, out var id) && (!undone.TryGetValue(id, out var known) || known < row.At))
                undone[id] = row.At;
        return undone;
    }
}

public static class JournalAccess
{
    private static readonly string[] None = new string[0];
    private static readonly Permission[] All = (Permission[])Enum.GetValues(typeof(Permission));

    private sealed class Cache
    {
        public readonly Dictionary<(Guid User, Guid Tenant), string[]> Readable = new Dictionary<(Guid User, Guid Tenant), string[]>();
        public readonly Dictionary<Guid, bool> ReadsAny = new Dictionary<Guid, bool>();
        public readonly Dictionary<Guid, List<Guid>> Undone = new Dictionary<Guid, List<Guid>>();
    }

    private static readonly ConditionalWeakTable<AppDatabase, Cache> Caches = new ConditionalWeakTable<AppDatabase, Cache>();

    public static IReadOnlyList<string> Readable(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        if (db == null || tenant == null)
            return None;
        TenantContext.Bind(db, ctx);
        var user = TenantContext.UserOf(ctx);
        if (user == null || TenantContext.IsTechnical(user))
            return None;
        var cache = Caches.GetValue(db, _ => new Cache());
        var key = (user.Id, tenant.Id);
        if (cache.Readable.TryGetValue(key, out var known))
            return known;
        var membership = TenantContext.Membership(db, ctx, tenant);
        var readable = !Reads(membership)
            ? None

            : new[] { Journal.EveryMember }.Concat(All.Where(p => p == Permission.TrustChange ? TrustLevels.CanChangeIn(db, ctx, tenant) : Access.CanIn(ctx, db, p, tenant)).Select(p => p.ToString())).ToArray();
        cache.Readable[key] = readable;
        return readable;
    }

    private static bool Reads(TenantMembership membership)
    {
        var role = membership?.Role?.Code;
        return role != null && role != TenantRole.EXTERNAL.Code;
    }

    public static bool ReadsAny(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (db == null)
            return false;
        TenantContext.Bind(db, ctx);
        var user = TenantContext.UserOf(ctx);
        if (user == null || TenantContext.IsTechnical(user))
            return false;
        var cache = Caches.GetValue(db, _ => new Cache());
        if (cache.ReadsAny.TryGetValue(user.Id, out var known))
            return known;
        var reads = TenantContext.ActiveMemberships(db, user).Any(Reads);
        cache.ReadsAny[user.Id] = reads;
        return reads;
    }

    public static IQueryable<JournalEntry> Of(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<JournalEntry> set) =>
        In(db, ctx, set, new[] { TenantContext.Current(db, ctx) });

    public static IQueryable<JournalEntry> OfMember(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<JournalEntry> set) =>
        In(db, ctx, set, TenantContext.Mine(db, ctx));

    public static List<Guid> Undone(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (db == null)
            return new List<Guid>();
        TenantContext.Bind(db, ctx);
        var user = TenantContext.UserOf(ctx);
        if (user == null || TenantContext.IsTechnical(user))
            return new List<Guid>();
        var cache = Caches.GetValue(db, _ => new Cache());
        if (cache.Undone.TryGetValue(user.Id, out var known))
            return known;
        var undone = OfMember(db, ctx, db.JournalEntrySet).Where(e => e.Undoes != null)
            .Select(e => e.Undoes.Id).Distinct().ToList();
        cache.Undone[user.Id] = undone;
        return undone;
    }

    private sealed class Captured
    {
        public Tenant Tenant;
        public List<string> Permissions;
    }

    private static IQueryable<JournalEntry> In(AppDatabase db, IBusinessContext<UserProfile> ctx, IQueryable<JournalEntry> set, IEnumerable<Tenant> tenants)
    {
        var x = Expression.Parameter(typeof(JournalEntry), "x");
        var tenantOf = Expression.Property(x, typeof(JournalEntry).GetProperty(nameof(ITenantOwned.Tenant)));
        var permissionOf = Expression.Property(x, typeof(JournalEntry).GetProperty(nameof(JournalEntry.ReadPermission)));
        var contains = typeof(List<string>).GetMethod(nameof(List<string>.Contains), new[] { typeof(string) });
        Expression body = null;
        foreach (var tenant in (tenants ?? Enumerable.Empty<Tenant>()).Where(t => t != null))
        {
            var readable = Readable(db, ctx, tenant);
            if (readable.Count == 0)
                continue;
            var captured = Expression.Constant(new Captured { Tenant = tenant, Permissions = readable.ToList() });
            var one = Expression.AndAlso(
                Expression.Equal(tenantOf, Expression.Field(captured, nameof(Captured.Tenant))),
                Expression.Call(Expression.Field(captured, nameof(Captured.Permissions)), contains, permissionOf));
            body = body == null ? one : Expression.OrElse(body, one);
        }
        if (body == null)
            return set.Where(e => false);
        return set.Where(Expression.Lambda<Func<JournalEntry, bool>>(body, x));
    }
}
