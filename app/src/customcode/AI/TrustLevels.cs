namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

public enum CoreRule
{
    Irreversible,
    DocumentToCustomer,
    Prices,
    Money,
}

public static class TrustLevels
{
    public const string Suggest = "SUGGEST";
    public const string Execute = "EXECUTE";

    private static readonly Dictionary<string, CoreRule[]> Catalog = new Dictionary<string, CoreRule[]>(StringComparer.Ordinal)
    {
        ["COST_CLASSIFICATION"] = new CoreRule[0],
        ["INVOICE_DRAFT"] = new[] { CoreRule.DocumentToCustomer, CoreRule.Irreversible },
        ["MERGE_DRAFTS"] = new[] { CoreRule.DocumentToCustomer, CoreRule.Irreversible },
        ["OUTLOOK_EXPLANATION"] = new CoreRule[0],
        ["PRICE_CHANGE"] = new[] { CoreRule.Prices },
        ["PURPOSE_ASSIGNMENT"] = new CoreRule[0],
        ["PAYMENT_RECORD"] = new[] { CoreRule.Money },
    };

    public static bool IsKnown(string action) => action != null && Catalog.ContainsKey(action);

    public static bool Allows(string action, string level) =>
        IsKnown(action) && (level == Suggest || level == Execute && Catalog[action].Length == 0);

    private static List<string> ActsAlone(Tenant tenant) =>
        (tenant?.AiActsAlone ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public static string Effective(AppDatabase db, Tenant tenant, string action)
    {
        try
        {
            return tenant != null && Allows(action, Execute) && ActsAlone(tenant).Contains(action) ? Execute : Suggest;
        }
        catch (Exception e)
        {
            App.Log.Warning($"[Trust] the level of {action} in {tenant?.Code} is SUGGEST (fail closed): {e.Message}");
            return Suggest;
        }
    }

    public const string CostClassification = "COST_CLASSIFICATION";
    public const string PurposeAssignment = "PURPOSE_ASSIGNMENT";

    private static readonly ConditionalWeakTable<AppDatabase, Tenant> EntryCompany = new ConditionalWeakTable<AppDatabase, Tenant>();

    public static Tenant Working(AppDatabase db) =>
        db == null ? null : EntryCompany.TryGetValue(db, out var company) ? company : TenantContext.Current(db);

    public static IDisposable WorkingIn(AppDatabase db, Tenant company)
    {
        if (db == null)
            throw new ArgumentNullException(nameof(db));
        if (company == null)
            throw new ArgumentNullException(nameof(company), "An entry point without a person names its working company.");
        var had = EntryCompany.TryGetValue(db, out var previous);
        EntryCompany.AddOrUpdate(db, company);
        return new Entry(db, previous, had);
    }

    private sealed class Entry : IDisposable
    {
        private AppDatabase db;
        private readonly Tenant previous;
        private readonly bool had;

        public Entry(AppDatabase db, Tenant previous, bool had)
        {
            this.db = db;
            this.previous = previous;
            this.had = had;
        }

        public void Dispose()
        {
            if (db == null)
                return;
            if (had)
                EntryCompany.AddOrUpdate(db, previous);
            else
                EntryCompany.Remove(db);
            db = null;
        }
    }

    public static bool MayExecute(AppDatabase db, string action, ITenantOwned record)
    {
        try
        {
            var working = Working(db);
            return record != null && working != null && TenantContext.Same(working, record.Tenant) && Effective(db, working, action) == Execute;
        }
        catch (Exception e)
        {
            App.Log.Warning($"[Trust] {action} does not run without a person (fail closed): {e.Message}");
            return false;
        }
    }

    public static bool RunsAlone(AppDatabase db, string action, ITenantOwned record, bool reversible) => reversible && MayExecute(db, action, record);

    public static bool CanChange(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try
        {
            return db != null && CanChangeIn(db, ctx, TenantContext.Current(db, ctx));
        }
        catch (Exception e)
        {
            App.Log.Warning($"[Trust] a change of trust refused (fail closed): {e.Message}");
            return false;
        }
    }

    public static bool CanChangeIn(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        try
        {
            var user = TenantContext.UserOf(ctx);
            if (db == null || tenant == null || user == null || TenantContext.IsTechnical(user))
                return false;
            var membership = TenantContext.Membership(db, ctx, tenant);
            var role = membership?.Role?.Code;
            if (role == TenantRole.OWNER.Code)
                return true;
            return role == TenantRole.ADMIN.Code && Access.RolesGrant(db, membership, Permission.TrustChange);
        }
        catch (Exception e)
        {
            App.Log.Warning($"[Trust] a change of trust refused (fail closed): {e.Message}");
            return false;
        }
    }

    public static string Set(AppDatabase db, IBusinessContext<UserProfile> ctx, AiAction action, TrustLevel level)
    {
        if (!CanChange(db, ctx))
            throw new BusinessException(App.Translations.MsgTrustChangeNotAllowed);
        if (!Allows(action?.Code, level?.Code))
            throw new BusinessException(string.Format(App.Translations.MsgTrustCoreRule, action?.Name, level?.Name));
        var tenant = TenantContext.RequireCurrent(db, ctx);
        var before = Effective(db, tenant, action.Code);
        var codes = ActsAlone(tenant).Where(c => c != action.Code && (IsKnown(c) || Advisors.IsToken(c))).ToList();
        if (level.Code == Execute)
            codes.Add(action.Code);
        tenant.AiActsAlone = string.Join(",", codes.OrderBy(c => c, StringComparer.Ordinal));
        if (before != level.Code)
        {
            var person = TenantContext.UserOf(ctx);
            Journal.Append(db, tenant, Journal.TrustSet, new JournalEntry
            {
                User = person,
                Actor = person?.Name ?? "",
                Origin = Origin.PERSON,
                Area = Area.NONE,
                EntityType = nameof(Tenant),
                EntityId = tenant.Id.ToString(),
                RecordLabel = action.Name ?? action.Code ?? "",
                RecordCount = 1,
                Before = Journal.Values(("Level", before)),
                After = Journal.Values(("Level", level.Code)),
                Inputs = Journal.Values(("Action", action.Code)),
                Reason = App.Translations.MsgTrustJournalReason,
                Reversible = false,
            });
        }
        db.SaveChanges();
        App.Log.Info($"[Trust] {tenant.Code}: {action.Code} set to {level.Code}.");
        return string.Format(App.Translations.MsgTrustSet, action.Name, level.Name);
    }

    public static string LevelName(AppDatabase db, IBusinessContext<UserProfile> ctx, AiAction action)
    {
        var code = Effective(db, TenantContext.Current(db, ctx), action?.Code);
        return TrustLevel.AllEntries.ToList().FirstOrDefault(l => l.Code == code)?.Name ?? code;
    }
}
