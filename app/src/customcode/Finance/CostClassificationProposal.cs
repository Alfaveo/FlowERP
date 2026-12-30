namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class CostClassificationProposal
{
    private const string Category = "CostCategory";
    private const string CategoryId = "CostCategoryId";
    private const string Classification = "Classification";
    private const string Note = "ClassificationNote";
    private const string PurposeOf = "Purpose";
    private const string MappedAccount = "MappedAccount";

    private static IncomingInvoiceItem Line(AppDatabase db, Tenant tenant, Guid id)
    {
        if (db == null || tenant == null)
            return null;
        var line = db.IncomingInvoiceItemSet.FirstOrDefault(l => l.Id == id);
        return line?.Invoice?.Tenant != null && line.Invoice.Tenant.Id == tenant.Id ? line : null;
    }

    private static decimal Net(IncomingInvoiceItem line) => InvoiceAmounts.LineNet(line.Quantity, line.UnitPrice, line.DiscountPercent);

    public static string Inputs(AppDatabase db, Tenant tenant, Guid record)
    {
        var line = Line(db, tenant, record);
        if (line == null)
            return null;

        return Journal.Values(
            ("Invoice", line.Invoice.Id.ToString()), ("Supplier", PurchaseCases.SupplierOf(line.Invoice)?.Id.ToString()), ("Name", line.Name ?? ""),
            ("Description", line.Description ?? ""), ("Account", line.Account?.Code), ("Amount", Net(line)), ("Currency", line.Invoice.Currency?.Code),
            ("Suggested", CostClassifier.SuggestedCodeInNote(line)), ("AccountCategory", CostClassifier.MappedCategoryCode(db, line)));
    }

    public static bool Applies(AppDatabase db, Tenant tenant, Guid record)
    {
        var line = Line(db, tenant, record);
        return line != null && CostsUi.CanClassify(line.Invoice) && !CostClassifier.IsDone(line)
            && (line.Classification == null || line.Classification == CostClassification.NONE);
    }

    private static string Classified(IncomingInvoiceItem line, FaktAppAccount mapped = null)
    {
        var values = new List<(string, object)>
        {
            (Category, line.CostCategory?.Code), (CategoryId, line.CostCategory?.Id.ToString()),
            (Classification, line.Classification?.Code ?? CostClassification.NONE.Code),
            (Note, line.ClassificationNote ?? ""), (PurposeOf, line.Purpose?.Id.ToString()),
        };
        if (mapped != null)
            values.Add((MappedAccount, mapped.Id.ToString()));
        return Journal.Values(values.ToArray());
    }

    private static CostCategory CategoryOf(AppDatabase db, Tenant tenant, string after)
    {
        var code = Journal.ValueOf(after, Category);
        return string.IsNullOrEmpty(code) ? null : Scope.OfTenant(db, tenant, db.CostCategorySet).Where(c => !c.Archived && c.Code == code).ToList().FirstOrDefault(c => c.Tenant != null && c.Tenant.Id == tenant.Id);
    }

    public static AiSuggestions.Step Execute(AppDatabase db, Tenant tenant, Guid record, string after)
    {
        var line = Line(db, tenant, record) ?? throw new BusinessException(App.Translations.MsgProposalRecordGone);
        if (!CostsUi.CanClassify(line.Invoice))
            throw new BusinessException(App.Translations.MsgProposalCostCancelled);
        if (CostClassifier.IsDone(line))
            throw new BusinessException(App.Translations.MsgProposalCostDone);
        var category = CategoryOf(db, tenant, after) ?? throw new BusinessException(App.Translations.MsgProposalCostNoCategory);
        var before = Classified(line);

        var account = line.Account;
        var had = account != null && category.Accounts.Any(a => a.Id == account.Id);
        CostClassifier.SetLine(db, line, category, line.Sale);
        var mapped = account != null && !had && category.Accounts.Any(a => a.Id == account.Id) ? account : null;
        return new AiSuggestions.Step
        {
            RecordLabel = $"{line.Invoice.Number}: {line.Name}",
            Before = before,
            After = Classified(line, mapped),
            Correction = App.Translations.MsgProposalCostCorrection,
            Amount = Net(line),
        };
    }

    private sealed record Snapshot(string Category, string CategoryId, string Classification, string Note, string Purpose, string MappedAccount);

    private static Snapshot SnapshotOf(string json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            string Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
            foreach (var name in new[] { Category, CategoryId, Classification, Note, PurposeOf })
                if (!root.TryGetProperty(name, out _)) return null;
            var snapshot = new Snapshot(Str(Category), Str(CategoryId), Str(Classification), Str(Note) ?? "", Str(PurposeOf), Str(MappedAccount));

            return (snapshot.Category == null) == (snapshot.CategoryId == null) ? snapshot : null;
        }
        catch (Exception) { return null; }
    }

    private static bool Holds(IncomingInvoiceItem line, Snapshot s) =>
        string.Equals(line.CostCategory?.Id.ToString(), s.CategoryId, StringComparison.OrdinalIgnoreCase)
        && (line.Classification?.Code ?? CostClassification.NONE.Code) == (s.Classification ?? CostClassification.NONE.Code)
        && (line.ClassificationNote ?? "") == (s.Note ?? "")
        && string.Equals(line.Purpose?.Id.ToString(), s.Purpose, StringComparison.OrdinalIgnoreCase);

    public static string Undo(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry)
    {
        if (db == null || entry == null || entry.Action != Journal.CostProposal || !entry.Reversible || entry.Undoes != null || entry.Tenant == null
            || entry.EntityType != nameof(IncomingInvoiceItem) || entry.ToState != AiSuggestions.Done)
            throw new BusinessException(App.Translations.MsgFinUndoNotReversible);
        if (!Journal.CanRead(db, ctx, entry) || !Access.CanIn(ctx, db, Permission.CostsView, entry.Tenant) || !Access.CanWriteIn(ctx, db, entry.Tenant))
            throw new BusinessException(App.Translations.MsgFinUndoNotReversible);
        if (Journal.IsUndone(db, entry))
            throw new BusinessException(App.Translations.MsgFinUndoAlready);
        var tenant = entry.Tenant;
        var line = Guid.TryParse(entry.EntityId, out var id) ? db.IncomingInvoiceItemSet.FirstOrDefault(l => l.Id == id) : null;
        if (line?.Invoice?.Tenant == null || line.Invoice.Tenant.Id != tenant.Id || !Scope.Belongs(db, ctx, line))
            throw new BusinessException(App.Translations.MsgFinUndoNoLine);
        var before = SnapshotOf(entry.Before);
        var after = SnapshotOf(entry.After);
        if (before == null || after == null)
            throw new BusinessException(App.Translations.MsgFinUndoNotReversible);
        if (!Holds(line, after))
            throw new BusinessException(string.Format(App.Translations.MsgProposalCostUndoChanged, line.Name));

        CostCategory category = null;
        if (before.CategoryId != null)
            category = (Guid.TryParse(before.CategoryId, out var cid) ? Scope.OfTenant(db, tenant, db.CostCategorySet).FirstOrDefault(c => c.Id == cid) : null)
                ?? throw new BusinessException(string.Format(App.Translations.MsgProposalCostUndoGone, line.Name));
        var classification = new[] { CostClassification.NONE, CostClassification.AI, CostClassification.ACCOUNT, CostClassification.SUPPLIER, CostClassification.PERSON }
            .FirstOrDefault(c => c.Code == (before.Classification ?? CostClassification.NONE.Code))
            ?? throw new BusinessException(string.Format(App.Translations.MsgProposalCostUndoGone, line.Name));
        Purpose purpose = null;
        if (before.Purpose != null)
            purpose = (Guid.TryParse(before.Purpose, out var pid) ? Scope.OfTenant(db, tenant, db.PurposeSet).FirstOrDefault(p => p.Id == pid) : null)
                ?? throw new BusinessException(string.Format(App.Translations.MsgProposalCostUndoGone, line.Name));
        var approved = line.CostCategory;
        var mapped = after.MappedAccount == null || approved == null ? null
            : approved.Accounts.FirstOrDefault(a => string.Equals(a.Id.ToString(), after.MappedAccount, StringComparison.OrdinalIgnoreCase));

        var kept = false;
        if (mapped != null)
        {
            Guid accountId = mapped.Id, categoryId = approved.Id, tid = tenant.Id, lineId = line.Id;
            kept = db.IncomingInvoiceItemSet
                .Where(l => l.Id != lineId && l.Invoice.Tenant != null && l.Invoice.Tenant.Id == tid && l.Account != null && l.Account.Id == accountId
                    && l.CostCategory != null && l.CostCategory.Id == categoryId)
                .ToList().Any(l => l.Classification == CostClassification.PERSON || l.Classification == CostClassification.ACCOUNT);
        }
        var held = Classified(line);

        line.CostCategory = category;
        line.Classification = classification;
        line.ClassificationNote = before.Note ?? "";

        CostRules.Record(db, line);
        line.Purpose = purpose;
        if (mapped != null && !kept)
            approved.Accounts.Remove(mapped);
        var person = TenantContext.UserOf(ctx);
        Journal.Append(db, tenant, Journal.CostProposalUndo, new JournalEntry
        {
            User = person,
            Actor = person?.Name ?? "",
            Origin = Origin.PERSON,
            Area = Area.COSTS,
            EntityType = nameof(IncomingInvoiceItem),
            EntityId = line.Id.ToString(),
            RecordLabel = entry.RecordLabel,
            RecordCount = 1,
            Amount = entry.Amount,
            Before = held,
            After = Classified(line),
            Reason = App.Translations.MsgProposalCostUndoReason + (kept ? " " + string.Format(App.Translations.MsgProposalCostUndoAccountKept, mapped.Code, approved.Name) : ""),
            Reversible = false,
            Undoes = entry,
        });
        CostClassifier.SyncActivity(db, line.Invoice);
        App.Log.Info($"[Costs] {line.Invoice.Number} \"{line.Name}\": the classification of a proposal undone by {person?.Name}{(mapped == null ? "" : kept ? $", the account {mapped.Code} stays mapped to {approved.Name} (other lines hold it)" : $", the account {mapped.Code} no longer mapped to {approved.Name}")}.");
        return string.Format(App.Translations.MsgProposalCostUndone, line.Name);
    }

    public const string NightJob = "cost-proposals";

    public const int MaxCandidates = 500;

    public sealed class Candidate
    {
        public IncomingInvoiceItem Line;
        public CostCategory Category;
        public bool ByAi;
        public string Reason;
    }

    public static List<Candidate> CandidatesIn(AppDatabase db, Tenant company, int max = MaxCandidates)
    {
        if (db == null || company == null)
            throw new InvalidOperationException("The cost suggestions need a company.");
        var tid = company.Id;
        var cancelled = IncomingInvoiceStatus.CANCELLED;
        var open = db.IncomingInvoiceItemSet
            .Where(l => l.Invoice.Tenant != null && l.Invoice.Tenant.Id == tid && l.Invoice.Status != cancelled)
            .Where(l => l.Classification == null || l.Classification == CostClassification.NONE)
            .OrderByDescending(l => l.Invoice.IssueDate).ThenByDescending(l => l.Invoice.DateCreated).Take(max).ToList();
        var found = new List<Candidate>();
        foreach (var line in open)
        {
            if (!CostsUi.CanClassify(line.Invoice) || CostClassifier.IsDone(line))
                continue;
            var suggestion = CostClassifier.SuggestionOf(db, line);
            if (suggestion?.Category == null || suggestion.From == CostClassifier.SuggestionFrom.Row)
                continue;
            var category = suggestion.Category;

            if (category.Archived || category.Tenant == null || category.Tenant.Id != tid)
                continue;
            var ai = suggestion.From == CostClassifier.SuggestionFrom.Ai;
            var why = (suggestion.Reason ?? "").Trim();
            if (why.Length > 300)
                why = why.Substring(0, 300);
            found.Add(new Candidate
            {
                Line = line,
                Category = category,
                ByAi = ai,
                Reason = ai
                    ? string.Format(App.Translations.MsgProposalCostByAi, category.Name, why)
                    : suggestion.From == CostClassifier.SuggestionFrom.Account
                        ? string.Format(App.Translations.MsgProposalCostByAccount, line.Account?.Code ?? "", category.Name)
                        : string.Format(App.Translations.MsgProposalCostByRule, PurchaseCases.SupplierOf(line.Invoice)?.Name ?? "", category.Name, why),
            });
        }
        return found;
    }

    public static string ProposeIn(AppDatabase db, Tenant company)
    {
        var candidates = CandidatesIn(db, company).Select(c => new AiSuggestions.Candidate
        {
            Line = c.Line,
            After = Journal.Values((Category, c.Category.Code)),
            What = string.Format(App.Translations.MsgAiSuggestsCost, c.Line.Invoice.Number, c.Line.Name, c.Category.Name),
            Why = c.Reason,
            Origin = c.ByAi ? Origin.AI : Origin.RULE,
            Amount = Net(c.Line),
            Currency = c.Line.Invoice.Currency?.Code,
        }).ToList();
        return AiSuggestions.Sync(db, company, TrustLevels.CostClassification, candidates);
    }

    public static string NightPropose(AppDatabase db, Tenant company) => ProposeIn(db, company);
}
