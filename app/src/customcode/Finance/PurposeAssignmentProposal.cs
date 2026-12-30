namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

public static class PurposeAssignmentProposal
{
    private const string PurposeMember = "Purpose";
    private const string SplitMember = "Split";
    private const string KindCase = "case";
    private const string KindPurpose = "purpose";

    private static IncomingInvoiceItem Line(AppDatabase db, Tenant tenant, Guid id)
    {
        if (db == null || tenant == null)
            return null;
        var line = db.IncomingInvoiceItemSet.FirstOrDefault(l => l.Id == id);
        return line?.Invoice?.Tenant != null && line.Invoice.Tenant.Id == tenant.Id ? line : null;
    }

    private static decimal Net(IncomingInvoiceItem line) => InvoiceAmounts.LineNet(line.Quantity, line.UnitPrice, line.DiscountPercent);

    private static string Label(IncomingInvoiceItem line) => $"{line.Invoice.Number}: {line.Name}";

    public static string Inputs(AppDatabase db, Tenant tenant, Guid record)
    {
        var line = Line(db, tenant, record);
        if (line == null)
            return null;
        return Journal.Values(
            ("Invoice", line.Invoice.Id.ToString()), ("Supplier", PurchaseCases.SupplierOf(line.Invoice)?.Id.ToString()), ("Name", line.Name ?? ""),
            ("Description", line.Description ?? ""), ("CostCategory", line.CostCategory?.Code), ("Case", PurchaseCases.CaseOf(line.Invoice, line)?.Id.ToString()),
            ("Amount", Net(line)), ("Currency", line.Invoice.Currency?.Code));
    }

    public static bool Applies(AppDatabase db, Tenant tenant, Guid record)
    {
        var line = Line(db, tenant, record);
        return line != null && line.Purpose == null && line.Sale == null && !line.PurposeShares.Any() && PurchaseCases.CaseOf(line.Invoice, line) == null
            && line.Invoice.Status != IncomingInvoiceStatus.CANCELLED;
    }

    private static string ShareText(string kind, Guid id, decimal share) => $"{kind}:{id}={share.ToString("0.#####", CultureInfo.InvariantCulture)}";

    private static string SplitText(IEnumerable<(string Kind, Guid Id, decimal Share)> parts) =>
        string.Join(";", parts.OrderBy(p => p.Kind, StringComparer.Ordinal).ThenBy(p => p.Id.ToString(), StringComparer.Ordinal).Select(p => ShareText(p.Kind, p.Id, p.Share)));

    private static string Held(IncomingInvoiceItem line) => Journal.Values(
        (PurposeMember, line.Purpose?.Id.ToString()),
        (SplitMember, SplitText(line.PurposeShares.Select(s => s.Sale != null ? (KindCase, s.Sale.Id, s.Share) : (KindPurpose, s.Purpose?.Id ?? Guid.Empty, s.Share)))));

    private static string Written(Target target) => Journal.Values(
        (PurposeMember, target.Purpose?.Id.ToString()),
        (SplitMember, SplitText(target.Parts.Select(p => p.Sale != null ? (KindCase, p.Sale.Id, p.Share) : (KindPurpose, p.Purpose.Id, p.Share)))));

    private sealed class Target
    {
        public Purpose Purpose;
        public List<CostPurposes.Part> Parts = new List<CostPurposes.Part>();
        public string Error;
    }

    private static Target TargetOf(AppDatabase db, Tenant tenant, string after)
    {
        Purpose chosen = null;
        var parts = new List<CostPurposes.Part>();
        string purposeText, splitText;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(after) ? "null" : after);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty(PurposeMember, out var p) || !root.TryGetProperty(SplitMember, out var s)
                || (p.ValueKind != System.Text.Json.JsonValueKind.String && p.ValueKind != System.Text.Json.JsonValueKind.Null)
                || (s.ValueKind != System.Text.Json.JsonValueKind.String && s.ValueKind != System.Text.Json.JsonValueKind.Null))
                return new Target { Error = App.Translations.MsgProposalPurposeUnreadable };
            purposeText = p.ValueKind == System.Text.Json.JsonValueKind.String ? p.GetString() : null;
            splitText = s.ValueKind == System.Text.Json.JsonValueKind.String ? s.GetString() : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return new Target { Error = App.Translations.MsgProposalPurposeUnreadable };
        }
        if (!string.IsNullOrWhiteSpace(purposeText))
        {
            if (!Guid.TryParse(purposeText.Trim(), out var id))
                return new Target { Error = App.Translations.MsgProposalPurposeUnreadable };
            chosen = PurposeOf(db, tenant, id);
            if (chosen == null)
                return new Target { Error = App.Translations.MsgFinPurposeForeign };
        }
        foreach (var part in (splitText ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.IndexOf(':');
            var equals = part.LastIndexOf('=');
            if (colon <= 0 || equals <= colon + 1
                || !Guid.TryParse(part.Substring(colon + 1, equals - colon - 1).Trim(), out var id)
                || !decimal.TryParse(part.Substring(equals + 1).Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var share))
                return new Target { Error = App.Translations.MsgProposalPurposeUnreadable };
            var kind = part.Substring(0, colon).Trim();
            if (kind == KindCase)
            {
                var sale = SaleOf(db, tenant, id);
                if (sale == null)
                    return new Target { Error = App.Translations.MsgFinPurposeForeign };
                parts.Add(new CostPurposes.Part(sale, null, share));
            }
            else if (kind == KindPurpose)
            {
                var purpose = PurposeOf(db, tenant, id);
                if (purpose == null)
                    return new Target { Error = App.Translations.MsgFinPurposeForeign };
                parts.Add(new CostPurposes.Part(null, purpose, share));
            }
            else
                return new Target { Error = App.Translations.MsgProposalPurposeUnreadable };
        }
        return new Target { Purpose = chosen, Parts = parts };
    }

    private static Purpose PurposeOf(AppDatabase db, Tenant tenant, Guid id) =>
        db.PurposeSet.Where(p => p.Id == id).ToList().FirstOrDefault(p => p.Tenant != null && p.Tenant.Id == tenant.Id);

    private static Sale SaleOf(AppDatabase db, Tenant tenant, Guid id) =>
        db.SaleSet.Where(s => s.Id == id).ToList().FirstOrDefault(s => s.Tenant != null && s.Tenant.Id == tenant.Id);

    private static string Text(Target target) =>
        target.Parts.Count > 0 ? string.Join(", ", target.Parts.Select(p => $"{(p.Sale != null ? p.Sale.RunningNumber : p.Purpose.Name)} {p.Share:0.##} %"))
        : target.Purpose?.Name ?? App.Translations.MsgProposalPurposeNone;

    private static string Text(IncomingInvoiceItem line) =>
        line.PurposeShares.Any() ? CostPurposes.SplitText(line) : line.Purpose?.Name ?? App.Translations.MsgProposalPurposeNone;

    public static AiSuggestions.Step Execute(AppDatabase db, Tenant tenant, Guid record, string after)
    {
        var line = Line(db, tenant, record) ?? throw new BusinessException(App.Translations.MsgProposalRecordGone);
        var target = TargetOf(db, tenant, after);
        if (target.Error != null)
            throw new BusinessException(target.Error);
        var before = Held(line);
        CostPurposes.Set(db, line, target.Purpose, target.Parts);
        return new AiSuggestions.Step
        {
            RecordLabel = Label(line),
            Before = before,

            After = Written(target),
            Correction = App.Translations.MsgProposalPurposeCorrection,
            Amount = Net(line),
        };
    }

    private static bool Holds(IncomingInvoiceItem line, string values)
    {
        var now = Held(line);
        return Journal.ValueOf(now, PurposeMember) == Journal.ValueOf(values, PurposeMember)
            && (Journal.ValueOf(now, SplitMember) ?? "") == (Journal.ValueOf(values, SplitMember) ?? "");
    }

    public static string Undo(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry)
    {
        if (db == null || entry == null || entry.Action != Journal.PurposeProposal || !entry.Reversible || entry.Undoes != null || entry.Tenant == null
            || entry.EntityType != nameof(IncomingInvoiceItem) || entry.ToState != AiSuggestions.Done)
            throw new BusinessException(App.Translations.MsgFinUndoNotReversible);
        if (!Journal.CanRead(db, ctx, entry) || !Access.CanIn(ctx, db, Permission.CostsView, entry.Tenant) || !Access.CanWriteIn(ctx, db, entry.Tenant)
            || !TenantContext.Same(entry.Tenant, TenantContext.Current(db, ctx)))
            throw new BusinessException(App.Translations.MsgFinUndoNotReversible);
        if (Journal.IsUndone(db, entry))
            throw new BusinessException(App.Translations.MsgJournalUndoAlready);
        var line = Guid.TryParse(entry.EntityId, out var id) ? Line(db, entry.Tenant, id) : null;
        if (line == null)
            throw new BusinessException(App.Translations.MsgFinUndoNoLine);

        if (!Holds(line, entry.After))
            throw new BusinessException(string.Format(App.Translations.MsgProposalPurposeUndoChanged, Label(line)));
        var target = TargetOf(db, entry.Tenant, entry.Before);
        if (target.Error != null)
            throw new BusinessException(target.Error);
        var restored = Text(target);

        CostPurposes.Set(db, line, target.Purpose, target.Parts);
        var person = TenantContext.UserOf(ctx);
        Journal.Append(db, entry.Tenant, Journal.PurposeUndo, new JournalEntry
        {
            User = person,
            Actor = person?.Name ?? "",
            Origin = Origin.PERSON,
            Area = Area.COSTS,
            EntityType = nameof(IncomingInvoiceItem),
            EntityId = line.Id.ToString(),
            RecordLabel = entry.RecordLabel ?? Label(line),
            RecordCount = 1,
            Amount = entry.Amount,
            Before = entry.After,
            After = entry.Before,
            Reason = App.Translations.MsgProposalPurposeUndoReason,
            Reversible = false,
            Undoes = entry,
        });
        App.Log.Info($"[Proposals] {entry.TenantCode} {Label(line)}: the purpose proposal undone by {person?.Name}, back to {restored}.");
        return string.Format(App.Translations.MsgProposalPurposeUndone, Label(line), restored);
    }

    public static string SetByPerson(AppDatabase db, BusinessUser<UserProfile> person, IncomingInvoiceItem line, Purpose purpose, IEnumerable<CostPurposes.Part> parts)
    {
        if (line == null)
            throw new BusinessException(App.Translations.MsgFinNoLine);

        if (line.Invoice?.Tenant == null)
            throw new BusinessException(App.Translations.MsgTenancyNoTenant);
        var before = Held(line);
        var said = CostPurposes.Set(db, line, purpose, parts);

        var split = (parts ?? Enumerable.Empty<CostPurposes.Part>()).Where(p => p.Sale != null || p.Purpose != null || p.Share != 0m).ToList();
        var after = Written(new Target { Purpose = purpose, Parts = split });
        if (Journal.ValueOf(before, PurposeMember) == Journal.ValueOf(after, PurposeMember)
            && (Journal.ValueOf(before, SplitMember) ?? "") == (Journal.ValueOf(after, SplitMember) ?? ""))
            return said;
        Journal.Append(db, line.Invoice.Tenant, Journal.PurposeSet, new JournalEntry
        {
            User = person,
            Actor = person?.Name ?? "",
            Origin = Origin.PERSON,
            Area = Area.COSTS,
            EntityType = nameof(IncomingInvoiceItem),
            EntityId = line.Id.ToString(),
            RecordLabel = Label(line),
            RecordCount = 1,
            Amount = Net(line),
            Before = before,
            After = after,
            Reason = said,
            Reversible = false,
        });
        return said;
    }

    public const string Producer = "PurposeAssignmentProposal";

    public static string ProposeIn(AppDatabase db, Tenant tenant, int max = 100)
    {
        if (db == null || tenant == null)
            throw new InvalidOperationException("The purpose suggestions need a company.");
        var tid = tenant.Id;
        var cancelled = IncomingInvoiceStatus.CANCELLED;

        var history = db.IncomingInvoiceItemSet
            .Where(l => l.Invoice.Tenant != null && l.Invoice.Tenant.Id == tid && l.Purpose != null && l.Invoice.Status != cancelled).ToList()
            .Where(l => l.Purpose.Tenant != null && l.Purpose.Tenant.Id == tid)
            .Select(l => (Supplier: PurchaseCases.SupplierOf(l.Invoice)?.Id, l.Purpose))
            .Where(x => x.Supplier != null)
            .GroupBy(x => x.Supplier.Value)
            .ToDictionary(g => g.Key, g => g.GroupBy(x => x.Purpose.Id).Select(p => (Purpose: p.First().Purpose, Count: p.Count())).OrderByDescending(p => p.Count).ThenBy(p => p.Purpose.Name).ToList());
        var undone = Journal.PurposeUndoneLines(db, tenant);
        var decided = Journal.PurposeSetLines(db, tenant);
        var open = history.Count == 0 ? new List<IncomingInvoiceItem>() : db.IncomingInvoiceItemSet
            .Where(l => l.Invoice.Tenant != null && l.Invoice.Tenant.Id == tid && l.Purpose == null && l.Sale == null && !l.PurposeShares.Any() && l.Invoice.Status != cancelled)
            .OrderByDescending(l => l.Invoice.IssueDate).Take(max * 4).ToList()
            .Where(l => !undone.ContainsKey(l.Id) && !decided.ContainsKey(l.Id) && PurchaseCases.CaseOf(l.Invoice, l) == null).ToList();
        var lines = new List<AiSuggestions.Candidate>();
        foreach (var line in open)
        {
            var supplier = PurchaseCases.SupplierOf(line.Invoice);
            if (supplier == null || !history.TryGetValue(supplier.Id, out var purposes))
                continue;
            var total = purposes.Sum(p => p.Count);
            var best = purposes[0];

            if (total < 2 || best.Count * 2 <= total || !best.Purpose.Active)
                continue;
            lines.Add(new AiSuggestions.Candidate
            {
                Line = line,
                After = Journal.Values((PurposeMember, best.Purpose.Id.ToString()), (SplitMember, "")),
                What = string.Format(App.Translations.MsgAiSuggestsPurpose, line.Invoice.Number, line.Name, best.Purpose.Name),
                Why = string.Format(App.Translations.MsgProposalPurposeBySupplier, supplier.Name, best.Count, total, best.Purpose.Name),
                Origin = Origin.RULE,
                Amount = Net(line),
                Currency = line.Invoice.Currency?.Code,
            });
            if (lines.Count >= max)
                break;
        }
        var alone = lines.Where(c => TrustLevels.RunsAlone(db, TrustLevels.PurposeAssignment, c.Line.Invoice, true)).ToList();
        foreach (var c in alone)
        {
            AiSuggestions.RunAlone(db, tenant, TrustLevels.PurposeAssignment, c, Producer);
            db.SaveChanges();
        }
        var said = AiSuggestions.Sync(db, tenant, TrustLevels.PurposeAssignment, lines.Except(alone).ToList());
        return $"{alone.Count} line(s) done alone; {said}";
    }

    public const string NightJob = "purpose-proposals";

    public static string NightPropose(AppDatabase db, Tenant company) => ProposeIn(db, company);
}
