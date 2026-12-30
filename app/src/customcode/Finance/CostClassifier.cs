namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

public static class CostClassifier
{
    public const int AiTimeoutSeconds = 40;

    public static bool IsDone(IncomingInvoiceItem line) =>
        line.CostCategory != null && line.Classification != null && line.Classification != CostClassification.NONE && line.Classification != CostClassification.AI;

    public static bool IsClassified(IncomingInvoice invoice) => invoice != null && invoice.Items.All(IsDone);

    private static bool ChosenInRow(IncomingInvoiceItem line) =>
        line.CostCategory != null && (line.Classification == null || line.Classification == CostClassification.NONE);

    public static string Classify(AppDatabase db, IncomingInvoice invoice, bool ai)
    {
        if (invoice == null)
            return "";
        var open = invoice.Items.Where(l => l.Classification == null || l.Classification == CostClassification.NONE).ToList();
        int byAccount = 0, bySupplier = 0, byAi = 0;
        string aiProblem = null;
        if (open.Count > 0)
        {
            var categories = Categories(db, invoice.Tenant);
            var history = History(db, invoice);
            foreach (var line in open)
            {

                if (ChosenInRow(line)) { }
                else if (ByAccount(db, line, categories))
                    byAccount++;
                else if (ByRule(db, line))
                    bySupplier++;
            }

            var rest = open.Where(l => (l.Classification == null || l.Classification == CostClassification.NONE) && l.CostCategory == null
                && SuggestedInNote(l.ClassificationNote).Code == null).ToList();
            if (ai && rest.Count > 0)
            {
                try { byAi = Suggest(db, invoice, rest, categories, history); }
                catch (Exception ex)
                {
                    aiProblem = ex.Message;
                    App.Log.Warning($"[Costs] AI suggestion of {invoice.Number} failed: {ex.Message}");
                }
            }
        }
        SyncActivity(db, invoice);
        var left = invoice.Items.Count(l => !IsDone(l));
        return $"{byAccount} line(s) by the account, {bySupplier} by the supplier, {byAi} suggested by AI, {left} to confirm"
            + (aiProblem != null ? $" (AI: {aiProblem})" : "");
    }

    public static string SuggestAgain(AppDatabase db, IncomingInvoice invoice)
    {
        if (invoice == null)
            throw new BusinessException(App.Translations.MsgFinNoSupplierInvoice);
        using var aiScope = AiGateway.Scope(db, invoice.Tenant);
        if (!AiGateway.IsConfigured)
            throw new BusinessException(App.Translations.MsgFinAiNotConfigured);
        var lines = invoice.Items.Where(l => !IsDone(l)).ToList();
        if (lines.Count == 0)
            return App.Translations.MsgFinAllClassified;
        var count = Suggest(db, invoice, lines, Categories(db, invoice.Tenant), History(db, invoice));
        SyncActivity(db, invoice);
        return string.Format(App.Translations.MsgFinAiSuggested, count, lines.Count);
    }

    public static string SetLine(AppDatabase db, IncomingInvoiceItem line, CostCategory category, Sale sale)
    {
        if (line == null)
            throw new BusinessException(App.Translations.MsgFinNoLine);
        if (category == null)
            throw new BusinessException(App.Translations.MsgFinChooseCategory);
        line.CostCategory = category;
        line.Sale = sale;
        line.Classification = CostClassification.PERSON;
        line.ClassificationNote = "";
        Learn(db, line);

        var costs = PurchaseCases.Rebook(db, line.Invoice);
        SyncActivity(db, line.Invoice);
        var more = Propagate(db, new[] { line });

        var own = PurchaseCases.IsOwnCase(db, line.Invoice, sale) ? sale : null;
        return $"{line.Name}: {category.Name}{(own != null ? ", " + own.RunningNumber : "")}.{costs}" + (more > 0 ? " " + string.Format(App.Translations.MsgFinMoreFollow, more) : "");
    }

    public static string Confirm(AppDatabase db, IncomingInvoice invoice)
    {
        if (invoice == null)
            throw new BusinessException(App.Translations.MsgFinNoSupplierInvoice);
        var fromNote = invoice.Items.Where(l => l.CostCategory == null).Select(l => (Line: l, Suggestion: AiSuggestionInNote(db, l))).ToList();
        var missing = fromNote.Where(x => x.Suggestion == null).Select(x => x.Line.Name).ToList();
        if (missing.Count > 0)
            throw new BusinessException(string.Format(App.Translations.MsgFinSetCategoryOf, string.Join(", ", missing)));
        foreach (var (line, suggestion) in fromNote)
            line.CostCategory = suggestion.Category;
        foreach (var line in invoice.Items.Where(l => l.Classification != CostClassification.PERSON))
        {
            TakeSuggestedCase(db, line);
            line.Classification = CostClassification.PERSON;
            Learn(db, line);
        }
        var costs = PurchaseCases.Rebook(db, invoice);
        SyncActivity(db, invoice);
        var more = Propagate(db, invoice.Items.ToList());
        return string.Format(App.Translations.MsgFinConfirmed, invoice.Number, invoice.Items.Count) + costs + (more > 0 ? " " + string.Format(App.Translations.MsgFinMoreFollow, more) : "");
    }

    public static List<IncomingInvoiceItem> OpenLines(AppDatabase db, Supplier supplier) =>
        OpenLines(db, supplier, supplier?.Company?.Tenant);

    private static Supplier SupplierOf(IncomingInvoice invoice) => invoice?.Supplier ?? invoice?.Purchase?.Supplier;

    private static List<IncomingInvoiceItem> OpenLines(AppDatabase db, Supplier supplier, Tenant tenant)
    {
        if (supplier == null)
            return new List<IncomingInvoiceItem>();
        var invoices = InvoicesOf(db, tenant).Where(i => (i.Supplier == supplier || (i.Supplier == null && i.Purchase != null && i.Purchase.Supplier == supplier))
            && i.Status != IncomingInvoiceStatus.CANCELLED).Select(i => i.Id);
        return db.IncomingInvoiceItemSet.Where(l => invoices.Contains(l.Invoice.Id)).ToList().Where(l => !IsDone(l)).ToList();
    }

    private static IQueryable<IncomingInvoice> InvoicesOf(AppDatabase db, Tenant tenant) =>
        Scope.OfTenant(db, tenant, db.IncomingInvoiceSet);

    public static IQueryable<Supplier> SuppliersToClassify(IQueryable<Supplier> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!Access.Can(ctx, db, Permission.CostsView))
            return set.Where(s => false);
        var open = Scope.IncomingInvoiceItems(db, ctx, db.IncomingInvoiceItemSet)
            .Where(l => l.Invoice.Status != IncomingInvoiceStatus.CANCELLED
                && (l.CostCategory == null || l.Classification == null || l.Classification == CostClassification.NONE || l.Classification == CostClassification.AI))
            .Select(l => l.Invoice.Supplier != null ? (Guid?)l.Invoice.Supplier.Id : (l.Invoice.Purchase != null && l.Invoice.Purchase.Supplier != null ? (Guid?)l.Invoice.Purchase.Supplier.Id : null))
            .Where(id => id != null)
            .Select(id => id.Value)
            .Distinct().ToList();
        return Scope.Suppliers(db, ctx, set).Where(s => open.Contains(s.Id));
    }

    public static bool HasToClassify(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        SuppliersToClassify(db.SupplierSet, db, ctx).Any() || WithoutSupplierNotice(db, ctx) != "";

    public static string WithoutSupplierNotice(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!Access.Can(ctx, db, Permission.CostsView))
            return "";
        var orphan = Scope.IncomingInvoiceItems(db, ctx, db.IncomingInvoiceItemSet)
            .Where(l => l.Invoice.Supplier == null && (l.Invoice.Purchase == null || l.Invoice.Purchase.Supplier == null)
                && l.Invoice.Status != IncomingInvoiceStatus.CANCELLED
                && (l.CostCategory == null || l.Classification == null || l.Classification == CostClassification.NONE || l.Classification == CostClassification.AI))
            .Select(l => l.Invoice.Id)
            .ToList();
        if (orphan.Count == 0)
            return "";
        var invoices = orphan.Distinct().Count();
        var linesText = string.Format(orphan.Count == 1 ? App.Translations.MsgFinLinesOne : orphan.Count >= 2 && orphan.Count <= 4 ? App.Translations.MsgFinLinesFew : App.Translations.MsgFinLinesMany, orphan.Count);
        var invoicesText = string.Format(invoices == 1 ? App.Translations.MsgFinInvoicesOne : App.Translations.MsgFinInvoicesMany, invoices);
        return string.Format(App.Translations.MsgFinOpenWithoutSupplier, linesText, invoicesText);
    }

    public static CostCategory Suggested(AppDatabase db, Supplier supplier)
    {
        if (supplier == null) return null;
        var single = SingleCategory(db, supplier);
        if (single != null) return single;
        return OpenLines(db, supplier).Where(l => l.CostCategory != null && !l.CostCategory.Archived).GroupBy(l => l.CostCategory.Id)
            .OrderByDescending(g => g.Count()).Select(g => g.First().CostCategory).FirstOrDefault();
    }

    public static CostCategory HeaderCategory(AppDatabase db, Tenant tenant, IncomingInvoice invoice)
    {
        if (invoice == null) return null;
        var supplier = invoice.Supplier ?? invoice.Purchase?.Supplier;
        if (supplier == null) return null;
        var single = SingleCategory(db, supplier);
        if (single != null) return single;
        var invoices = InvoicesOf(db, tenant ?? supplier.Company?.Tenant)
            .Where(i => i.Supplier == supplier || (i.Supplier == null && i.Purchase != null && i.Purchase.Supplier == supplier))
            .Select(i => i.Id);
        return db.IncomingInvoiceItemSet
            .Where(l => invoices.Contains(l.Invoice.Id) && l.CostCategory != null && l.Classification == CostClassification.PERSON)
            .Select(l => l.CostCategory).ToList()
            .Where(c => !c.Archived)
            .GroupBy(c => c.Id)
            .OrderByDescending(g => g.Count())
            .Select(g => g.First())
            .FirstOrDefault();
    }

    private static CostCategory SingleCategory(AppDatabase db, Supplier supplier)
    {
        if (supplier == null) return null;
        var invoices = InvoicesOf(db, supplier.Company?.Tenant)
            .Where(i => i.Supplier == supplier || (i.Supplier == null && i.Purchase != null && i.Purchase.Supplier == supplier))
            .Select(i => i.Id);
        var confirmed = db.IncomingInvoiceItemSet.Where(l => invoices.Contains(l.Invoice.Id) && l.CostCategory != null && l.Classification == CostClassification.PERSON)
            .Select(l => l.CostCategory).ToList().Where(c => !c.Archived).GroupBy(c => c.Id).ToList();
        return confirmed.Count == 1 ? confirmed[0].First() : null;
    }

    public static IQueryable<IncomingInvoiceItem> OpenLinesOf(AppDatabase db, IBusinessContext<UserProfile> ctx, Supplier supplier)
    {
        if (supplier == null || !Scope.Belongs(db, ctx, supplier))
            return db.IncomingInvoiceItemSet.Where(l => false);

        return Scope.IncomingInvoiceItems(db, ctx, db.IncomingInvoiceItemSet)
            .Where(l => (l.Invoice.Supplier == supplier || (l.Invoice.Supplier == null && l.Invoice.Purchase != null && l.Invoice.Purchase.Supplier == supplier))
                && l.Invoice.Status != IncomingInvoiceStatus.CANCELLED
                && (l.CostCategory == null || l.Classification == null || l.Classification == CostClassification.NONE || l.Classification == CostClassification.AI))
            .OrderBy(l => l.Invoice.IssueDate).ThenBy(l => l.Name);
    }

    public enum SuggestionFrom { Ai, Row, Rule, Account }

    public record Suggestion(CostCategory Category, SuggestionFrom From, string Reason);

    public static Suggestion SuggestionOf(AppDatabase db, IncomingInvoiceItem line)
    {
        if (line == null || IsDone(line))
            return null;
        if (line.CostCategory != null)
            return line.Classification == CostClassification.AI
                ? new Suggestion(line.CostCategory, SuggestionFrom.Ai, SuggestedInNote(line.ClassificationNote).Reason)
                : new Suggestion(line.CostCategory, SuggestionFrom.Row, App.Translations.MsgFinSuggestionRow);
        return AccountSuggestion(db, line) ?? AiSuggestionInNote(db, line) ?? RuleSuggestion(db, line);
    }

    private static Suggestion AccountSuggestion(AppDatabase db, IncomingInvoiceItem line)
    {
        var category = MappedCategory(db, line);
        return category == null ? null : new Suggestion(category, SuggestionFrom.Account, string.Format(App.Translations.MsgFinSuggestionAccount, line.Account.Code));
    }

    private static CostCategory MappedCategory(AppDatabase db, IncomingInvoiceItem line)
    {
        if (line?.Invoice?.Tenant == null || line.Account == null)
            return null;
        var accountId = line.Account.Id;
        var mapped = Scope.OfTenant(db, line.Invoice.Tenant, db.CostCategorySet).Where(c => !c.Archived && c.Accounts.Any(a => a.Id == accountId)).Take(2).ToList();
        return mapped.Count == 1 ? mapped[0] : null;
    }

    public static string MappedCategoryCode(AppDatabase db, IncomingInvoiceItem line)
    {
        var mapped = MappedCategory(db, line);
        if (mapped == null)
            return null;
        var other = AiSuggestionInNote(db, line) ?? RuleSuggestion(db, line);
        return other?.Category != null && other.Category.Id == mapped.Id ? null : mapped.Code;
    }

    private const string CategoryMarker = " Category ";

    public static string AiSuggestionNote(string why, CostCategory suggested, Sale sale)
    {
        var text = (why ?? "").Trim();
        foreach (var marker in new[] { CategoryMarker, CaseMarker })
        {
            var at = text.IndexOf(marker, StringComparison.Ordinal);
            if (at >= 0)
                text = text.Substring(0, at).TrimEnd();
        }
        if (text.Length > 300)
            text = text.Substring(0, 300);
        return text + (suggested != null ? $"{CategoryMarker}{suggested.Code}." : "") + (sale != null ? $"{CaseMarker}{sale.RunningNumber}." : "");
    }

    private static (string Code, string Reason) SuggestedInNote(string note)
    {
        var text = (note ?? "").TrimEnd();
        var caseAt = text.LastIndexOf(CaseMarker, StringComparison.Ordinal);
        var head = caseAt >= 0 ? text.Substring(0, caseAt) : text;
        var at = head.LastIndexOf(CategoryMarker, StringComparison.Ordinal);
        if (at < 0 || !head.EndsWith("."))
            return (null, text);
        var code = head.Substring(at + CategoryMarker.Length, head.Length - at - CategoryMarker.Length - 1).Trim();
        return code.Length == 0 ? (null, text) : (code, head.Substring(0, at) + (caseAt >= 0 ? text.Substring(caseAt) : ""));
    }

    private static Suggestion AiSuggestionInNote(AppDatabase db, IncomingInvoiceItem line)
    {
        if (line?.Invoice == null || line.CostCategory != null || (line.Classification != null && line.Classification != CostClassification.NONE))
            return null;
        var (code, reason) = SuggestedInNote(line.ClassificationNote);
        if (code == null)
            return null;
        var category = Scope.OfTenant(db, line.Invoice.Tenant, db.CostCategorySet).Where(c => !c.Archived && c.Code == code).ToList()
            .FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.Ordinal));
        return category == null ? null : new Suggestion(category, SuggestionFrom.Ai, reason);
    }

    public static string SuggestedCodeInNote(IncomingInvoiceItem line) =>
        line == null || line.CostCategory != null || (line.Classification != null && line.Classification != CostClassification.NONE)
            ? null : SuggestedInNote(line.ClassificationNote).Code;

    public static bool HasAiSuggestion(IncomingInvoiceItem line) =>
        line != null && (line.Classification == CostClassification.AI || SuggestedCodeInNote(line) != null);

    private static Suggestion RuleSuggestion(AppDatabase db, IncomingInvoiceItem line)
    {
        var supplier = SupplierOf(line?.Invoice);
        if (supplier == null)
            return null;
        var text = CostRules.Norm(line.Name);
        var rule = CostRules.OwnRule(db, CostRules.Find(db, supplier, text), line);
        if (rule != null)
            return rule.Active && rule.Category != null && !rule.Category.Archived
                ? new Suggestion(rule.Category, SuggestionFrom.Rule, string.Format(App.Translations.MsgFinSuggestionRule, rule.ConfirmedCount))
                : null;

        var count = CostRules.Recount(db, supplier, text, line.Invoice.Tenant);
        return count.Category != null && !count.Category.Archived
            ? new Suggestion(count.Category, SuggestionFrom.Rule, string.Format(App.Translations.MsgFinSuggestionRule, count.Confirmed))
            : null;
    }

    public static string SuggestionText(AppDatabase db, IncomingInvoiceItem line)
    {
        var s = SuggestionOf(db, line);
        if (s == null)
            return App.Translations.MsgFinSuggestionNone;
        var reason = Short(s.Reason, 200);
        return s.From == SuggestionFrom.Ai
            ? $"{s.Category.Name} (AI{(reason.Length > 0 ? ": " + reason : "")})"
            : $"{s.Category.Name} ({reason})";
    }

    private sealed class ConfirmPlan
    {
        public readonly List<(IncomingInvoiceItem Line, Suggestion Suggestion)> Confirm = new List<(IncomingInvoiceItem Line, Suggestion Suggestion)>();
        public int NoSuggestion, Done, Cancelled;
    }

    private static ConfirmPlan Plan(AppDatabase db, IEnumerable<IncomingInvoiceItem> lines)
    {
        var plan = new ConfirmPlan();
        foreach (var line in (lines ?? Enumerable.Empty<IncomingInvoiceItem>()).Where(l => l != null).GroupBy(l => l.Id).Select(g => g.First()))
        {
            if (!CostsUi.CanClassify(line.Invoice)) { plan.Cancelled++; continue; }
            if (IsDone(line)) { plan.Done++; continue; }
            var suggestion = SuggestionOf(db, line);
            if (suggestion == null) { plan.NoSuggestion++; continue; }
            plan.Confirm.Add((line, suggestion));
        }
        return plan;
    }

    private static string ByCategory(ConfirmPlan plan) =>
        string.Join(", ", plan.Confirm.GroupBy(x => x.Suggestion.Category.Id).Select(g => $"{g.First().Suggestion.Category.Name} {g.Count()}"));

    private static string LeftOut(ConfirmPlan plan) =>
        plan.NoSuggestion + plan.Done + plan.Cancelled > 0 ? " " + string.Format(App.Translations.MsgFinSuggestionsLeftOut, plan.NoSuggestion, plan.Done, plan.Cancelled) : "";

    private static object Acceptance(AppDatabase db, ConfirmPlan plan)
    {
        int rule = 0, ruleChanged = 0, own = 0, ai = 0, account = 0;
        foreach (var (line, suggestion) in plan.Confirm)
        {
            if (suggestion.From == SuggestionFrom.Ai) { ai++; continue; }
            if (suggestion.From == SuggestionFrom.Account) { account++; continue; }
            if (suggestion.From != SuggestionFrom.Row) { rule++; continue; }
            var byRule = RuleSuggestion(db, line);
            if (byRule == null) own++;
            else if (byRule.Category.Id == suggestion.Category.Id) rule++;
            else ruleChanged++;
        }
        return new { rule, ruleChanged, own, ai, account, noSuggestion = plan.NoSuggestion };
    }

    public static string ConfirmPreview(AppDatabase db, IEnumerable<IncomingInvoiceItem> lines)
    {
        var plan = Plan(db, lines);
        if (plan.Confirm.Count == 0)
            return App.Translations.MsgFinSuggestionsNothing + LeftOut(plan);
        var chosen = plan.Confirm.Select(x => x.Line).ToList();
        var invoices = chosen.Select(l => l.Invoice.Id).Distinct().Count();
        var sums = string.Join(" + ", chosen.GroupBy(l => l.Invoice.Currency?.Code ?? "").Select(g => $"{g.Sum(l => InvoiceAmounts.LineNet(l.Quantity, l.UnitPrice, l.DiscountPercent)):#,0} {g.Key}".Trim()));
        int Of(SuggestionFrom from) => plan.Confirm.Count(x => x.Suggestion.From == from);
        return string.Format(App.Translations.MsgFinSuggestionsPreview, plan.Confirm.Count, invoices, sums, ByCategory(plan))

            + " " + string.Format(App.Translations.MsgFinSuggestionsOrigin, Of(SuggestionFrom.Rule) + Of(SuggestionFrom.Account), Of(SuggestionFrom.Ai), Of(SuggestionFrom.Row))
            + LeftOut(plan);
    }

    public static string ConfirmSuggestions(AppDatabase db, IBusinessContext<UserProfile> ctx, IEnumerable<IncomingInvoiceItem> lines)
    {
        var plan = Plan(db, lines);
        if (plan.Confirm.Count == 0)
            return App.Translations.MsgFinSuggestionsNothing + LeftOut(plan);
        var acceptance = Acceptance(db, plan);
        foreach (var (line, suggestion) in plan.Confirm)
        {
            line.CostCategory = suggestion.Category;
            if (suggestion.From == SuggestionFrom.Ai)
                TakeSuggestedCase(db, line);
            line.Classification = CostClassification.PERSON;
            line.ClassificationNote = suggestion.From == SuggestionFrom.Ai
                ? Short(string.Format(App.Translations.MsgFinConfirmedAi, line.ClassificationNote ?? ""), 400)
                : App.Translations.MsgFinConfirmedSuggestion;
            Learn(db, line);
        }
        var chosen = plan.Confirm.Select(x => x.Line).ToList();
        var invoices = chosen.Select(l => l.Invoice).GroupBy(i => i.Id).Select(g => g.First()).ToList();
        foreach (var invoice in invoices)
            PurchaseCases.Rebook(db, invoice);
        SyncActivities(db, invoices);
        var more = Propagate(db, chosen);

        var tenant = chosen.Select(l => l.Invoice.Tenant).FirstOrDefault(t => t != null);
        var person = TenantContext.UserOf(ctx);
        if (tenant != null)
            Journal.Append(db, tenant, Journal.CostConfirm, new JournalEntry
            {
                User = person,
                Actor = person?.Name ?? "",
                Origin = Origin.PERSON,
                Area = Area.COSTS,
                EntityType = nameof(IncomingInvoiceItem),
                RecordLabel = Short(ByCategory(plan), 200),
                RecordCount = chosen.Count,
                Inputs = JsonSerializer.Serialize(acceptance),
                Reversible = false,
            });
        App.Log.Info($"[Costs] {chosen.Count} suggestion(s) of {invoices.Count} invoice(s) confirmed: {ByCategory(plan)}.");
        return string.Format(App.Translations.MsgFinSuggestionsConfirmed, chosen.Count, invoices.Count, ByCategory(plan)) + LeftOut(plan)
            + (more > 0 ? " " + string.Format(App.Translations.MsgFinMoreFollow, more) : "");
    }

    public static string OpenSummary(AppDatabase db, Supplier supplier)
    {
        var lines = OpenLines(db, supplier);
        if (lines.Count == 0) return "";
        var invoices = lines.Select(l => l.Invoice).GroupBy(i => i.Id).Select(g => g.First()).ToList();
        var dates = invoices.Select(i => i.IssueDate ?? i.DateCreated).OrderBy(d => d).ToList();
        var sums = lines.GroupBy(l => l.Invoice.Currency?.Code ?? "").Select(g => $"{g.Sum(l => InvoiceAmounts.LineNet(l.Quantity, l.UnitPrice, l.DiscountPercent)):#,0} {Fin.CurrencyText(g.Key)}".Trim());
        var ai = lines.Count(l => l.Classification == CostClassification.AI || SuggestedInNote(l.ClassificationNote).Code != null);
        var kinds = lines.Select(l => SubscriptionReview.Norm(l.Name)).Distinct().Count();
        var firstMonth = $"{dates.First():M/yyyy}";
        var lastMonth = $"{dates.Last():M/yyyy}";
        var period = firstMonth == lastMonth ? firstMonth : $"{firstMonth}–{lastMonth}";
        var linesText = string.Format(lines.Count == 1 ? App.Translations.MsgFinLinesOne : lines.Count >= 2 && lines.Count <= 4 ? App.Translations.MsgFinLinesFew : App.Translations.MsgFinLinesMany, lines.Count);
        var invoicesText = string.Format(invoices.Count == 1 ? App.Translations.MsgFinInvoicesOne : App.Translations.MsgFinInvoicesMany, invoices.Count);
        return string.Format(App.Translations.MsgFinOpenSummaryPeriod, linesText, invoicesText, period, string.Join(" + ", sums))
            + (ai > 0 ? "; " + string.Format(App.Translations.MsgFinOpenSummaryAi, ai) : "") + (kinds > 3 ? "; " + string.Format(App.Translations.MsgFinOpenSummaryKinds, kinds) : "");
    }

    public static string ClassifySupplier(AppDatabase db, Supplier supplier, CostCategory category)
    {
        if (supplier == null)
            throw new BusinessException(App.Translations.MsgFinNoSupplier);
        if (category == null)
            throw new BusinessException(App.Translations.MsgFinChooseCategory);
        var lines = OpenLines(db, supplier);
        foreach (var line in lines)
        {
            line.CostCategory = category;
            line.Classification = CostClassification.PERSON;
            line.ClassificationNote = "Classified for this supplier.";
            Learn(db, line);
        }
        var invoices = lines.Select(l => l.Invoice).GroupBy(i => i.Id).Select(g => g.First()).ToList();
        foreach (var invoice in invoices)
            PurchaseCases.Rebook(db, invoice);
        SyncActivities(db, invoices);
        App.Log.Info($"[Costs] {supplier.Company?.Name}: {lines.Count} line(s) of {invoices.Count} invoice(s) -> {category.Name}.");
        return string.Format(App.Translations.MsgFinSupplierClassified, supplier.Company?.Name, lines.Count, invoices.Count, category.Name);
    }

    private static int Propagate(AppDatabase db, IEnumerable<IncomingInvoiceItem> decided)
    {
        var now = decided.Where(l => l.CostCategory != null && SupplierOf(l.Invoice) != null).ToList();
        if (now.Count == 0) return 0;
        var changed = 0;

        foreach (var group in now.GroupBy(l => new { Supplier = SupplierOf(l.Invoice).Id, Tenant = l.Invoice.Tenant?.Id }))
        {
            var supplier = SupplierOf(group.First().Invoice);
            var tenant = group.First().Invoice.Tenant;
            var mine = new HashSet<Guid>(group.Select(l => l.Id));
            var touched = new List<IncomingInvoice>();
            foreach (var line in OpenLines(db, supplier, tenant).Where(l => !mine.Contains(l.Id) && !ChosenInRow(l)))
            {

                if (!ByRule(db, line)) continue;
                changed++;
                if (!touched.Contains(line.Invoice)) touched.Add(line.Invoice);
            }
            SyncActivities(db, touched);
        }
        return changed;
    }

    public static string SuggestAll(AppDatabase db, Tenant tenant, int max = 25)
    {
        using var aiScope = AiGateway.Scope(db, tenant);
        if (!AiGateway.IsConfigured)
            throw new BusinessException(App.Translations.MsgFinAiNotConfigured);

        var marker = CategoryMarker;
        var waiting = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet)
            .Where(i => i.Status != IncomingInvoiceStatus.CANCELLED && i.Items.Any(l => (l.Classification == null || l.Classification == CostClassification.NONE)
                && (l.CostCategory != null || l.ClassificationNote == null || !l.ClassificationNote.Contains(marker))))
            .OrderByDescending(i => i.IssueDate).ToList();
        var done = 0;
        foreach (var invoice in waiting.Take(max))
        {
            Classify(db, invoice, ai: true);
            done++;
        }
        var left = waiting.Count - done;
        return left > 0 ? string.Format(App.Translations.MsgFinSuggestedAllMore, done, left) : string.Format(App.Translations.MsgFinSuggestedAll, done);
    }

    public const string NightJob = "costs-ai";

    public static string NightSweepAi(AppDatabase db, Tenant company) => SweepAi(db, company, 20);

    public static string SweepAi(AppDatabase db, Tenant company, int max)
    {
        using var aiScope = AiGateway.Scope(db, company);
        if (!AiGateway.IsConfigured)
            return "Costs: AI gateway not configured - no suggestions.";
        var since = Clock.Today.AddDays(-90);

        var marker = CategoryMarker;
        var invoices = Scope.OfTenant(db, company, db.IncomingInvoiceSet)
            .Where(i => i.DateCreated >= since && i.Items.Any(l => (l.Classification == null || l.Classification == CostClassification.NONE)
                && (l.CostCategory != null || l.ClassificationNote == null || !l.ClassificationNote.Contains(marker))))
            .OrderByDescending(i => i.DateCreated).Take(max).ToList();
        var done = 0;
        foreach (var invoice in invoices)
        {
            Classify(db, invoice, ai: true);
            done++;
        }
        return $"Costs: {done} supplier invoice(s) classified again.";
    }

    private static List<CostCategory> Categories(AppDatabase db, Tenant tenant) =>
        Scope.OfTenant(db, tenant, db.CostCategorySet).Where(c => !c.Archived).ToList();

    private static CostCategory AccountCategory(IncomingInvoiceItem line, List<CostCategory> categories)
    {
        if (line?.Account == null)
            return null;
        var mapped = categories.Where(c => c.Accounts.Any(a => a.Id == line.Account.Id)).ToList();
        return mapped.Count == 1 ? mapped[0] : null;
    }

    private static bool ByAccount(AppDatabase db, IncomingInvoiceItem line, List<CostCategory> categories)
    {

        if (!TrustLevels.RunsAlone(db, TrustLevels.CostClassification, line.Invoice, true))
            return false;
        var category = AccountCategory(line, categories);
        if (category == null || CostRules.IsUndone(db, line))
            return false;

        var before = new { CostCategory = line.CostCategory?.Code, Classification = line.Classification?.Code, ClassificationNote = line.ClassificationNote ?? "", Purpose = line.Purpose?.Id };
        line.CostCategory = category;
        line.Classification = CostClassification.ACCOUNT;
        line.ClassificationNote = $"FaktApp account {line.Account.Code} -> {category.Name}.";

        if (TrustLevels.RunsAlone(db, TrustLevels.PurposeAssignment, line.Invoice, true)) CostPurposes.ApplyDefault(db, line);
        var tenant = line.Invoice?.Tenant;
        if (tenant == null)
        {

            App.Log.Warning($"[Costs] {line.Invoice?.Number} \"{line.Name}\" classified by the account without a tenant: no journal entry.");
            return true;
        }

        Journal.Append(db, tenant, Journal.CostClassify, new JournalEntry
        {
            Actor = "CostClassifier",
            Origin = Origin.RULE,
            Area = Area.COSTS,
            EntityType = nameof(IncomingInvoiceItem),
            EntityId = line.Id.ToString(),
            RecordLabel = Short($"{line.Invoice.Number}: {line.Name}", 200),
            RecordCount = 1,
            Before = JsonSerializer.Serialize(before),
            After = JsonSerializer.Serialize(new { CostCategory = category.Code, Classification = CostClassification.ACCOUNT.Code }),
            Reason = line.ClassificationNote,
            Inputs = JsonSerializer.Serialize(new { line = line.Id, account = line.Account.Code }),
            Reversible = true,
        });
        return true;
    }

    private static List<IncomingInvoiceItem> History(AppDatabase db, IncomingInvoice invoice)
    {
        var supplier = invoice.Supplier;
        if (supplier == null)
            return new List<IncomingInvoiceItem>();
        var invoices = InvoicesOf(db, invoice.Tenant).Where(i => i.Supplier == supplier && i.Id != invoice.Id).Select(i => i.Id);
        return db.IncomingInvoiceItemSet
            .Where(l => invoices.Contains(l.Invoice.Id) && l.CostCategory != null && l.Classification == CostClassification.PERSON)
            .OrderByDescending(l => l.Invoice.DateCreated).Take(200).ToList();
    }

    private static bool ByRule(AppDatabase db, IncomingInvoiceItem line)
    {

        if (!TrustLevels.RunsAlone(db, TrustLevels.CostClassification, line.Invoice, true))
            return false;
        var decision = CostRules.Classifying(db, line);
        if (decision == null)
            return false;

        var before = new { CostCategory = line.CostCategory?.Code, Classification = line.Classification?.Code, ClassificationNote = line.ClassificationNote ?? "", Purpose = line.Purpose?.Id };
        line.CostCategory = decision.Category;
        line.Classification = CostClassification.SUPPLIER;
        line.ClassificationNote = string.Format(App.Translations.MsgFinRuleClassified, decision.Confirmed, decision.Category.Name);

        if (TrustLevels.RunsAlone(db, TrustLevels.PurposeAssignment, line.Invoice, true)) CostPurposes.ApplyDefault(db, line);
        var tenant = line.Invoice?.Tenant;
        if (tenant == null)
        {

            App.Log.Warning($"[Costs] {line.Invoice?.Number} \"{line.Name}\" classified by the rule without a tenant: no journal entry.");
            return true;
        }
        Journal.Append(db, tenant, Journal.CostClassify, new JournalEntry
        {
            Actor = "CostRules",
            Origin = Origin.RULE,
            Area = Area.COSTS,
            EntityType = nameof(IncomingInvoiceItem),
            EntityId = line.Id.ToString(),
            RecordLabel = Short($"{line.Invoice.Number}: {line.Name}", 200),
            RecordCount = 1,
            Before = JsonSerializer.Serialize(before),
            After = JsonSerializer.Serialize(new { CostCategory = decision.Category.Code, Classification = CostClassification.SUPPLIER.Code }),
            Reason = line.ClassificationNote,
            Inputs = JsonSerializer.Serialize(new { rule = decision.Rule?.Id, text = CostRules.Norm(line.Name), confirmed = decision.Confirmed }),
            Reversible = true,
        });
        return true;
    }

    public static string Undo(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry)
    {
        if (entry == null || entry.Action != Journal.CostClassify || !entry.Reversible || entry.Tenant == null || entry.EntityType != nameof(IncomingInvoiceItem))
            throw new BusinessException(App.Translations.MsgFinUndoNotReversible);
        if (!Journal.CanRead(db, ctx, entry) || !Access.CanIn(ctx, db, Permission.CostsView, entry.Tenant) || !Access.CanWriteIn(ctx, db, entry.Tenant))
            throw new BusinessException(App.Translations.MsgFinUndoNotReversible);
        if (Journal.IsUndone(db, entry))
            throw new BusinessException(App.Translations.MsgFinUndoAlready);
        var line = Guid.TryParse(entry.EntityId, out var id) ? db.IncomingInvoiceItemSet.FirstOrDefault(l => l.Id == id) : null;
        if (line?.Invoice?.Tenant == null || line.Invoice.Tenant.Id != entry.Tenant.Id || !Scope.Belongs(db, ctx, line))
            throw new BusinessException(App.Translations.MsgFinUndoNoLine);
        var after = Codes(entry.After);

        var byAccount = after.Classification == CostClassification.ACCOUNT.Code;
        var given = byAccount ? CostClassification.ACCOUNT : CostClassification.SUPPLIER;
        if (line.Classification != given || (line.CostCategory?.Code ?? "") != (after.Category ?? ""))
            throw new BusinessException(string.Format(App.Translations.MsgFinUndoChanged, line.Name));
        var before = Codes(entry.Before);
        var category = string.IsNullOrEmpty(before.Category) ? null : Categories(db, entry.Tenant).FirstOrDefault(c => c.Code == before.Category);
        var ruleDefault = line.CostCategory?.DefaultPurpose;
        line.CostCategory = category;
        line.Classification = category != null && before.Classification == CostClassification.AI.Code ? CostClassification.AI : CostClassification.NONE;
        line.ClassificationNote = before.Note ?? "";
        if (before.HasPurpose && before.Purpose == null && line.Purpose != null && ruleDefault != null && line.Purpose.Id == ruleDefault.Id)
            line.Purpose = null;

        if (byAccount)
            CostRules.MarkUndone(db, line);
        else
            CostRules.Invalidate(db, line);
        var person = TenantContext.UserOf(ctx);
        Journal.Append(db, entry.Tenant, Journal.CostUndo, new JournalEntry
        {
            User = person,
            Actor = person?.Name ?? "",
            Origin = Origin.PERSON,
            Area = Area.COSTS,
            EntityType = nameof(IncomingInvoiceItem),
            EntityId = line.Id.ToString(),
            RecordLabel = entry.RecordLabel,
            RecordCount = 1,
            Before = entry.After,
            After = JsonSerializer.Serialize(new { CostCategory = category?.Code, Classification = line.Classification.Code, ClassificationNote = line.ClassificationNote ?? "", Purpose = line.Purpose?.Id }),
            Reason = App.Translations.MsgFinUndoReason,
            Reversible = false,
            Undoes = entry,
        });
        SyncActivity(db, line.Invoice);
        App.Log.Info($"[Costs] {line.Invoice.Number} \"{line.Name}\": the automatic classification {(byAccount ? "by the account" : "by the rule")} undone by {person?.Name}"
            + (byAccount ? "." : $"; the rule of \"{CostRules.Norm(line.Name)}\" invalidated."));
        return string.Format(App.Translations.MsgFinUndone, line.Name);
    }

    private sealed record Snapshot(string Category, string Classification, string Note, bool HasPurpose, Guid? Purpose);

    private static Snapshot Codes(string json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json)) return new Snapshot(null, null, null, false, null);
            using var doc = JsonDocument.Parse(json);
            string Str(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var hasPurpose = doc.RootElement.TryGetProperty("Purpose", out var p);
            Guid? purpose = hasPurpose && p.ValueKind == JsonValueKind.String && Guid.TryParse(p.GetString(), out var g) ? g : (Guid?)null;
            return new Snapshot(Str("CostCategory"), Str("Classification"), Str("ClassificationNote"), hasPurpose, purpose);
        }
        catch (Exception) { return new Snapshot(null, null, null, false, null); }
    }

    private static void Learn(AppDatabase db, IncomingInvoiceItem line)
    {
        CostPurposes.ApplyDefault(db, line);
        CostRules.Record(db, line);
        var account = line.Account;
        var category = line.CostCategory;
        if (account == null || category == null || category.Accounts.Any(a => a.Id == account.Id))
            return;
        if (Categories(db, line.Invoice?.Tenant).Any(c => c.Accounts.Any(a => a.Id == account.Id)))
            return;
        category.Accounts.Add(account);
        App.Log.Info($"[Costs] FaktApp account {account.Code} mapped to {category.Name} (confirmed on {line.Invoice?.Number}).");
    }

    private static int Suggest(AppDatabase db, IncomingInvoice invoice, List<IncomingInvoiceItem> lines, List<CostCategory> categories, List<IncomingInvoiceItem> history)
    {
        using var aiScope = AiGateway.Scope(db, invoice.Tenant);
        if (!AiGateway.IsConfigured || lines.Count == 0)
            return 0;
        if (categories.Count == 0)
        {
            foreach (var l in lines)
                l.ClassificationNote = "No cost categories yet - create them (Settings > Cost categories).";
            return 0;
        }

        var classifies = TrustLevels.RunsAlone(db, TrustLevels.CostClassification, invoice, true);
        var cases = OpenCases(db, invoice.Tenant);
        var prompt = Prompt(invoice, lines, categories, history, cases);
        using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(AiTimeoutSeconds));
        var answer = AiGateway.FromText(prompt, "cost-classification", ct: cts.Token);
        using var doc = JsonDocument.Parse(AiGateway.StripFence(answer));
        if (!doc.RootElement.TryGetProperty("lines", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new AiGatewayException("The AI answer has no \"lines\".", AiGatewayErrorKind.Parse);
        var count = 0;
        foreach (var a in arr.EnumerateArray())
        {
            var index = a.TryGetProperty("line", out var li) && li.ValueKind == JsonValueKind.Number ? li.GetInt32() - 1 : -1;
            if (index < 0 || index >= lines.Count)
                continue;
            var line = lines[index];
            var code = Str(a, "category");
            var category = categories.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase))
                ?? categories.FirstOrDefault(c => string.Equals(c.Name, code, StringComparison.OrdinalIgnoreCase));
            if (category == null)
                continue;
            var caseNumber = Str(a, "businessCase");
            var sale = caseNumber.Length > 0 ? cases.FirstOrDefault(s => string.Equals(s.RunningNumber, caseNumber, StringComparison.OrdinalIgnoreCase)) : null;
            if (classifies)
            {
                var before = new { CostCategory = line.CostCategory?.Code, Classification = line.Classification?.Code, ClassificationNote = line.ClassificationNote ?? "", Purpose = line.Purpose?.Id, Sale = line.Sale?.RunningNumber };
                var changed = line.CostCategory?.Id != category.Id || line.Classification != CostClassification.AI;
                line.CostCategory = category;
                line.Classification = CostClassification.AI;

                if (sale != null && line.Sale == null && TrustLevels.RunsAlone(db, TrustLevels.PurposeAssignment, invoice, true))
                    line.Sale = sale;
                line.ClassificationNote = AiSuggestionNote(Str(a, "why"), null, sale);
                if (changed) JournalAi(db, invoice, line, before, category);
            }
            else
                line.ClassificationNote = AiSuggestionNote(Str(a, "why"), category, sale);
            count++;
        }
        App.Log.Info($"[Costs] AI suggested {count} of {lines.Count} line(s) of {invoice.Number}.");
        return count;
    }

    private static void JournalAi(AppDatabase db, IncomingInvoice invoice, IncomingInvoiceItem line, object before, CostCategory category)
    {
        var tenant = invoice.Tenant;
        if (tenant == null)
        {

            App.Log.Warning($"[Costs] {invoice.Number} \"{line.Name}\" classified by the AI without a tenant: no journal entry.");
            return;
        }
        Journal.Append(db, tenant, Journal.CostClassify, new JournalEntry
        {
            Actor = Origins.AiCostClassification,
            Origin = Origin.AI,
            Area = Area.COSTS,
            EntityType = nameof(IncomingInvoiceItem),
            EntityId = line.Id.ToString(),
            RecordLabel = Short($"{invoice.Number}: {line.Name}", 200),
            RecordCount = 1,
            Before = JsonSerializer.Serialize(before),
            After = JsonSerializer.Serialize(new { CostCategory = category.Code, Classification = CostClassification.AI.Code, Sale = line.Sale?.RunningNumber }),
            Reason = line.ClassificationNote,
            Inputs = JsonSerializer.Serialize(new { line = line.Id, AiModel = AiGateway.Model ?? "" }),
            Reversible = false,
            Correction = App.Translations.MsgProposalCostCorrection,
        });
    }

    private const string CaseMarker = " Business case ";

    private static void TakeSuggestedCase(AppDatabase db, IncomingInvoiceItem line)
    {
        if (line?.Invoice == null || line.Sale != null)
            return;
        if (line.Classification != CostClassification.AI)
        {
            var code = SuggestedInNote(line.ClassificationNote).Code;
            if (code == null || line.CostCategory == null || !string.Equals(line.CostCategory.Code, code, StringComparison.Ordinal))
                return;
        }
        var note = (line.ClassificationNote ?? "").TrimEnd();
        var at = note.LastIndexOf(CaseMarker, StringComparison.Ordinal);
        if (at < 0 || !note.EndsWith("."))
            return;
        var number = note.Substring(at + CaseMarker.Length, note.Length - at - CaseMarker.Length - 1).Trim();
        if (number.Length == 0)
            return;
        var sale = OpenCases(db, line.Invoice.Tenant).FirstOrDefault(s => string.Equals(s.RunningNumber, number, StringComparison.OrdinalIgnoreCase));
        if (sale != null)
            line.Sale = sale;
    }

    private static List<Sale> OpenCases(AppDatabase db, Tenant tenant)
    {
        var closed = new[] { SaleStatus.CANCELED.Code, SaleStatus.OFFER_DECLINED.Code, SaleStatus.ORDER_DECLINED.Code };
        return Scope.OfTenant(db, tenant, db.SaleSet).OrderByDescending(s => s.DateCreated).Take(400).ToList()
            .Where(s => s.Status == null || !closed.Contains(s.Status.Code)).Take(150).ToList();
    }

    private static string Prompt(IncomingInvoice invoice, List<IncomingInvoiceItem> lines, List<CostCategory> categories, List<IncomingInvoiceItem> history, List<Sale> cases)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You classify the lines of a SUPPLIER invoice (a cost of our company) into our cost categories and, when a line clearly belongs to one, into a business case (a customer project).");
        sb.AppendLine("Answer ONLY JSON: {\"lines\":[{\"line\":1,\"category\":\"<category code>\",\"businessCase\":\"<case number or empty>\",\"why\":\"<one short sentence>\"}]}");
        sb.AppendLine("Use only the category codes and case numbers listed below. Leave businessCase empty unless the line text names the project, the customer or the case. Answer every line.");
        sb.AppendLine();
        sb.AppendLine("COST CATEGORIES (code | name | description | FaktApp accounts):");
        foreach (var c in categories)
            sb.AppendLine($"{c.Code} | {c.Name} | {Short(c.Description, 160)} | {string.Join(",", c.Accounts.Select(a => a.Code))}");
        sb.AppendLine();
        sb.AppendLine("BUSINESS CASES (number | name | customer):");
        foreach (var s in cases)
            sb.AppendLine($"{s.RunningNumber} | {Short(s.Name, 80)} | {s.Customer?.Company?.Name}");
        if (history.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("THIS SUPPLIER'S CONFIRMED LINES (text -> category, case):");
            foreach (var h in history.Take(30))
                sb.AppendLine($"{Short(h.Name, 100)} -> {h.CostCategory?.Code}{(h.Sale != null ? ", " + h.Sale.RunningNumber : "")}");
        }
        sb.AppendLine();
        sb.AppendLine($"INVOICE {invoice.Number} from {PurchaseCases.SupplierOf(invoice)?.Name} (reg. no. {PurchaseCases.SupplierOf(invoice)?.IdentificationNumber}), issued {invoice.IssueDate:yyyy-MM-dd}, total {invoice.TotalWithoutTax} {invoice.Currency?.Code} excl. VAT.");
        if (!string.IsNullOrWhiteSpace(invoice.Note))
            sb.AppendLine("Text of the invoice: " + Short(invoice.Note, 300));
        sb.AppendLine("LINES (line | text | quantity x unit price | FaktApp account):");
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            sb.AppendLine($"{i + 1} | {Short(l.Name, 200)}{(string.IsNullOrWhiteSpace(l.Description) ? "" : " - " + Short(l.Description, 200))} | {l.Quantity} x {l.UnitPrice} | {l.Account?.Code}");
        }
        return sb.ToString();
    }

    private static string Short(string s, int max)
    {
        var t = (s ?? "").Replace("\r", "").Replace('\n', ' ').Trim();
        return t.Length > max ? t.Substring(0, max) + "..." : t;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    public static void SyncActivity(AppDatabase db, IncomingInvoice invoice) => SyncActivities(db, new[] { invoice });

    public static void SyncActivities(AppDatabase db, IEnumerable<IncomingInvoice> invoices)
    {
        var list = (invoices ?? Enumerable.Empty<IncomingInvoice>()).Where(i => i != null).Distinct().ToList();
        foreach (var invoice in list)
            if (IsClassified(invoice) || invoice.Status == IncomingInvoiceStatus.CANCELLED)
                ActivityEngine.CloseOpen(db, ActivityEngine.CostClassify, ActivityEngine.Links.Of(db, invoice),
                    invoice.Status == IncomingInvoiceStatus.CANCELLED ? ActivityOutcome.CANCELLED : ActivityOutcome.DONE,
                    invoice.Status == IncomingInvoiceStatus.CANCELLED ? "The supplier invoice was cancelled." : "Every line of the invoice is classified.");
        foreach (var tenant in list.Select(i => i.Tenant).Distinct().ToList())
            ActivitySummaries.Sync(db, tenant, ActivityEngine.CostClassify);
    }
}
