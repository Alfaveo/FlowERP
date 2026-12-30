namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class AiSuggestions
{

    public const string Kind = "AI_SUGGESTS";

    public const string InvoiceKind = "AI_SUGGESTS_INVOICE";

    public const string SalesKind = "AI_SUGGESTS_SALES";

    public const string FinanceKind = "AI_SUGGESTS_FINANCE";

    public const string Done = "DONE";
    public const string Rejected = "REJECTED";

    public const int MaxOpen = 100;

    public sealed class Step
    {
        public string RecordLabel;
        public string Before;
        public string After;
        public string Correction;
        public decimal? Amount;
    }

    public sealed class Candidate
    {
        public IncomingInvoiceItem Line;
        public Guid Record;
        public ActivityEngine.Links Links;
        public string Explain;
        public string After;
        public string What;
        public string Why;
        public Origin Origin;
        public decimal Amount;
        public string Currency;
    }

    private static Guid RecordOf(Candidate c) => c.Record != Guid.Empty ? c.Record : c.Line?.Id ?? Guid.Empty;

    private sealed class Action
    {
        public string JournalAction;
        public Func<AppDatabase, Tenant, Guid, string> Inputs;
        public Func<AppDatabase, Tenant, Guid, bool> Applies;
        public Func<AppDatabase, Tenant, Guid, string, Step> Execute;
        public string Kind = AiSuggestions.Kind;
        public Area Area = Area.COSTS;
        public string EntityType = nameof(IncomingInvoiceItem);
        public Permission[] Needs = { Permission.CostsView };
        public bool Reversible = true;
    }

    private static Action Invoicing(Func<AppDatabase, Tenant, Guid, string> inputs, Func<AppDatabase, Tenant, Guid, bool> applies,
        Func<AppDatabase, Tenant, Guid, string, Step> execute, string entityType) => new Action
    {
        JournalAction = Journal.InvoiceSuggestion, Inputs = inputs, Applies = applies, Execute = execute, Kind = InvoiceKind, Area = Area.INVOICING,
        EntityType = entityType, Needs = new[] { Permission.InvoiceDraftEdit }, Reversible = false,
    };

    private static Action Costs(Func<AppDatabase, Tenant, Guid, string> inputs, Func<AppDatabase, Tenant, Guid, bool> applies,
        Func<AppDatabase, Tenant, Guid, string, Step> execute, string entityType) => new Action
    {
        JournalAction = Journal.CostSuggestion, Inputs = inputs, Applies = applies, Execute = execute, EntityType = entityType, Reversible = false,
    };

    private static readonly Dictionary<string, Action> Actions = new Dictionary<string, Action>(StringComparer.Ordinal)
    {
        [TrustLevels.CostClassification] = new Action
        {
            JournalAction = Journal.CostProposal,
            Inputs = CostClassificationProposal.Inputs,
            Applies = CostClassificationProposal.Applies,
            Execute = CostClassificationProposal.Execute,
        },
        [TrustLevels.PurposeAssignment] = new Action
        {
            JournalAction = Journal.PurposeProposal,
            Inputs = PurposeAssignmentProposal.Inputs,
            Applies = PurposeAssignmentProposal.Applies,
            Execute = PurposeAssignmentProposal.Execute,
        },

        [InvoicingAdvisor.Draft] = Invoicing(InvoicingAdvisor.DraftInputs, InvoicingAdvisor.DraftApplies, InvoicingAdvisor.DraftExecute, nameof(SalesOrder)),
        [InvoicingAdvisor.Merge] = Invoicing(InvoicingAdvisor.MergeInputs, InvoicingAdvisor.MergeApplies, InvoicingAdvisor.MergeExecute, nameof(OutgoingInvoice)),

        [CostsAdvisor.Duplicate] = Costs(CostsAdvisor.DuplicateInputs, CostsAdvisor.DuplicateApplies, CostsAdvisor.Checked, nameof(IncomingInvoice)),
        [CostsAdvisor.PriceUp] = Costs(CostsAdvisor.PriceInputs, CostsAdvisor.PriceApplies, CostsAdvisor.Checked, nameof(IncomingInvoiceItem)),

        [BusinessAdvisor.DataUnclassified] = Costs(BusinessAdvisor.UnclassifiedInputs, BusinessAdvisor.UnclassifiedApplies, BusinessAdvisor.Checked, nameof(Tenant)),
        [BusinessAdvisor.DataFaktAppStale] = new Action
        {
            JournalAction = Journal.FinanceSuggestion,
            Inputs = BusinessAdvisor.FaktAppStaleInputs,
            Applies = BusinessAdvisor.FaktAppStaleApplies,
            Execute = BusinessAdvisor.Checked,
            Kind = FinanceKind,
            Area = Area.FINANCE,
            EntityType = nameof(Tenant),
            Needs = new[] { Permission.ReportsView },
            Reversible = false,
        },
        [BusinessAdvisor.OfferStale] = new Action
        {
            JournalAction = Journal.SalesSuggestion,
            Inputs = BusinessAdvisor.OfferStaleInputs,
            Applies = BusinessAdvisor.OfferStaleApplies,
            Execute = BusinessAdvisor.Checked,
            Kind = SalesKind,
            Area = Area.SALES,
            EntityType = nameof(SalesOffer),
            Needs = Array.Empty<Permission>(),
            Reversible = false,
        },
        [BusinessAdvisor.MarginLow] = new Action
        {
            JournalAction = Journal.FinanceSuggestion,
            Inputs = BusinessAdvisor.MarginLowInputs,
            Applies = BusinessAdvisor.MarginLowApplies,
            Execute = BusinessAdvisor.Checked,
            Kind = FinanceKind,
            Area = Area.FINANCE,
            EntityType = nameof(Sale),
            Needs = new[] { Permission.CostsView, Permission.ReportsView },
            Reversible = false,
        },
        [BusinessAdvisor.MrrDrop] = new Action
        {
            JournalAction = Journal.FinanceSuggestion,
            Inputs = BusinessAdvisor.MrrDropInputs,
            Applies = BusinessAdvisor.MrrDropApplies,
            Execute = BusinessAdvisor.Checked,
            Kind = FinanceKind,
            Area = Area.FINANCE,
            EntityType = nameof(Tenant),
            Needs = new[] { Permission.ReportsView },
            Reversible = false,
        },
        [BusinessAdvisor.ConcentrationHigh] = new Action
        {
            JournalAction = Journal.FinanceSuggestion,
            Inputs = BusinessAdvisor.ConcentrationInputs,
            Applies = BusinessAdvisor.ConcentrationApplies,
            Execute = BusinessAdvisor.Checked,
            Kind = FinanceKind,
            Area = Area.FINANCE,
            EntityType = nameof(Company),
            Needs = new[] { Permission.ReportsView },
            Reversible = false,
        },
    };

    private sealed record Parsed(string Action, Guid Record, string Fingerprint, string After);

    private static string Prefix(string action, Guid record) => $"{action}|{record}|";

    private static string Fingerprint(string inputs, string after) => Journal.Version(inputs ?? "", after ?? "");

    private static Parsed Parse(string key)
    {
        var parts = (key ?? "").Split('|', 4);
        return parts.Length == 4 && Actions.ContainsKey(parts[0]) && Guid.TryParse(parts[1], out var id) ? new Parsed(parts[0], id, parts[2], parts[3]) : null;
    }

    public static bool Known(string action) => Actions.ContainsKey(action ?? "");

    public static bool Is(Activity activity) => !string.IsNullOrEmpty(activity?.AiSuggestion);

    public static string Title(Activity activity)
    {
        var amount = activity.MoneyImpact == null || activity.MoneyImpact.Value == 0m ? "" : $" ({activity.MoneyImpact.Value:#,0.##} Kč)";
        var why = string.IsNullOrWhiteSpace(activity.Reason) ? "" : " · " + activity.Reason.Trim();
        return (activity.Name ?? "") + amount + why;
    }

    private static string ActionName(string code) =>
        code == null ? "" : AiAction.AllEntries.ToList().FirstOrDefault(x => x.Code == code)?.Name ?? code;

    public static object Pending(AppDatabase db, IBusinessContext<UserProfile> ctx, long count)
    {
        var take = (int)(count <= 0 ? 20 : Math.Min(count, FinanceTools.MaxRows));
        var tenant = Fin.Current(db, ctx);
        var tid = tenant?.Id ?? Guid.Empty;
        var open = ActivityInbox.Mine(db.ActivitySet, db, ctx)
            .Where(a => a.Tenant != null && a.Tenant.Id == tid && a.AiSuggestion != null && a.Status == ActivityState.NEW)
            .OrderBy(a => a.DateCreated).ToList();
        var today = Fin.Relative(App.Urls.Pages.Today.Generate());
        return new
        {
            Screen = "Today",
            Url = today,
            Count = open.Count,
            Suggestions = open.Take(take).Select(a => new
            {
                Title = Title(a),
                Action = ActionName(Parse(a.AiSuggestion)?.Action),
                State = a.Status?.Code ?? "",
                a.Reason,
                Created = a.DateCreated.ToString("yyyy-MM-dd HH:mm"),
                ValidUntil = a.DueDate?.ToString("yyyy-MM-dd") ?? "",
                Url = today,
            }).ToList(),
        };
    }

    public static string Sync(AppDatabase db, Tenant tenant, string action, IReadOnlyList<Candidate> candidates)
    {
        if (db == null || tenant == null || !Actions.TryGetValue(action ?? "", out var registered))
            throw new InvalidOperationException("AI suggestions need a company and a known action.");
        var tid = tenant.Id;
        var head = action + "|";
        var mine = Scope.OfTenant(db, tenant, db.ActivitySet)
            .Where(a => a.Tenant != null && a.Tenant.Id == tid && a.AiSuggestion != null && a.AiSuggestion.StartsWith(head)).ToList();
        var decided = new HashSet<string>(mine.Where(a => a.Status != ActivityState.NEW).Select(a => Parse(a.AiSuggestion)).Where(p => p != null)
            .Select(p => Prefix(action, p.Record) + p.Fingerprint));
        var open = mine.Where(a => a.Status == ActivityState.NEW).ToList();
        var wanted = new Dictionary<string, (Candidate Candidate, string Fingerprint)>(StringComparer.Ordinal);
        foreach (var c in candidates)
        {
            var record = RecordOf(c);
            var inputs = record == Guid.Empty ? null : registered.Inputs(db, tenant, record);
            if (inputs != null)
                wanted[Prefix(action, record)] = (c, Fingerprint(inputs, c.After));
        }
        int closed = 0, made = 0;
        foreach (var task in open)
        {
            var p = Parse(task.AiSuggestion);
            var key = p == null ? null : Prefix(action, p.Record);
            var keep = p != null && (wanted.TryGetValue(key, out var w) ? w.Fingerprint == p.Fingerprint : registered.Applies(db, tenant, p.Record));
            if (keep)
            {
                wanted.Remove(key);
                continue;
            }
            ActivityEngine.Close(db, task, ActivityOutcome.CANCELLED, App.Translations.MsgAiSuggestionStale);
            closed++;
        }
        var room = MaxOpen - (open.Count - closed);
        var asks = AdvisorWhy.MaxAsks;
        var template = ActivityTemplates.Shared(db, registered.Kind);
        foreach (var (key, (c, fingerprint)) in wanted)
        {
            if (room <= 0)
                break;
            if (decided.Contains(key + fingerprint))
                continue;

            var why = c.Why ?? "";
            var origin = c.Origin;
            if (!string.IsNullOrEmpty(c.Explain) && asks-- > 0)
            {
                using var usageScope = AiUsage.Scope(tenant);
                if (AdvisorWhy.Sentence(c.Explain) is string said)
                {
                    why = (why.Trim() + " " + said).Trim();
                    origin = Origin.AI;
                }
            }
            var task = ActivityEngine.Add(db, template, c.Links ?? new ActivityEngine.Links { IncomingInvoice = c.Line?.Invoice }, Clock.Today.AddDays(template.DueInDays),
                template.Description, origin == Origin.AI ? ActivitySource.AI : ActivitySource.SYSTEM);
            task.Name = c.What;
            task.Tenant = tenant;
            task.TenantCode = tenant.Code;
            task.Reason = why;
            task.ReasonOrigin = origin;
            task.Area = registered.Area;
            task.MoneyImpact = c.Currency == "CZK" ? Math.Round(c.Amount, 2) : null;
            task.AiSuggestion = key + fingerprint + "|" + c.After;
            made++;
            room--;
        }
        return $"{action}: {candidates.Count} candidate(s), {made} new suggestion(s), {closed} closed as stale.";
    }

    public static void RunAlone(AppDatabase db, Tenant tenant, string action, Candidate c, string actor)
    {
        var registered = Actions[action];
        var record = RecordOf(c);
        var inputs = registered.Inputs(db, tenant, record);
        var step = registered.Execute(db, tenant, record, c.After);
        Write(db, tenant, registered, record, step, inputs, c.Why, null, actor, c.Origin, Done, registered.Reversible);
    }

    public static void Do(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity)
    {
        var p = Parse(activity?.AiSuggestion) ?? throw new BusinessException(App.Translations.MsgAiSuggestionChanged);
        if (activity.Status != ActivityState.NEW)
            throw new BusinessException(App.Translations.MsgAiSuggestionChanged);
        var tenant = Scope.TenantOf(db, activity);
        var registered = Actions[p.Action];
        if (tenant == null || !registered.Needs.All(n => Access.CanIn(ctx, db, n, tenant)) || !Access.CanWriteIn(ctx, db, tenant))
            throw new BusinessException(App.Translations.MsgAiSuggestionChanged);
        var inputs = registered.Inputs(db, tenant, p.Record);
        if (inputs == null || !registered.Applies(db, tenant, p.Record) || Fingerprint(inputs, p.After) != p.Fingerprint)
            throw new BusinessException(App.Translations.MsgAiSuggestionChanged);
        var step = registered.Execute(db, tenant, p.Record, p.After);
        var person = TenantContext.UserOf(ctx);
        Write(db, tenant, registered, p.Record, step, inputs, activity.Reason, person, person?.Name, Origin.PERSON, Done, registered.Reversible);
        ActivityEngine.Close(db, activity, ActivityOutcome.DONE, App.Translations.MsgAiSuggestionDone);
    }

    public static void Dismissed(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, string reason)
    {
        var p = Parse(activity?.AiSuggestion);
        var tenant = p == null ? null : Scope.TenantOf(db, activity);
        if (tenant == null)
            return;
        var registered = Actions[p.Action];
        var person = TenantContext.UserOf(ctx);
        var step = new Step { RecordLabel = activity.Name, After = p.After, Amount = activity.MoneyImpact };
        Write(db, tenant, registered, p.Record, step, registered.Inputs(db, tenant, p.Record) ?? "", reason, person, person?.Name, Origin.PERSON, Rejected, false);
    }

    private static void Write(AppDatabase db, Tenant tenant, Action action, Guid record, Step step, string inputs, string reason, BusinessUser<UserProfile> person, string actor,
        Origin origin, string state, bool reversible)
    {
        Journal.Append(db, tenant, action.JournalAction, new JournalEntry
        {
            User = person,
            Actor = actor ?? "",
            Origin = origin ?? Origin.NONE,
            Area = action.Area,
            EntityType = action.EntityType,
            EntityId = record.ToString(),
            RecordLabel = step.RecordLabel ?? "",
            RecordCount = 1,
            Amount = step.Amount,
            ToState = state,
            Before = step.Before ?? "",
            After = step.After ?? "",
            Reason = reason ?? "",
            Inputs = inputs ?? "",
            Reversible = reversible,
            Correction = step.Correction ?? "",
        });
    }
}
