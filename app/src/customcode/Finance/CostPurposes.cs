namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class CostPurposes
{

    public record Part(Sale Sale, Purpose Purpose, decimal Share);

    public static void ApplyDefault(AppDatabase db, IncomingInvoiceItem item)
    {
        if (item == null || item.Purpose != null || item.Sale != null || item.PurposeShares.Any())
            return;
        var purpose = item.CostCategory?.DefaultPurpose;
        if (purpose == null || !purpose.Active || !OfLineTenant(db, item, purpose))
            return;
        item.Purpose = purpose;
    }

    public static Func<IncomingInvoiceItem, bool> FailFor;

    public static string Set(AppDatabase db, IncomingInvoiceItem line, Purpose purpose, IEnumerable<Part> parts)
    {
        var split = Checked(db, line, purpose, parts);

        var before = line.PurposeShares.ToList();
        foreach (var share in before)
            db.CostPurposeShareSet.Delete(share);
        line.Purpose = purpose;
        var tenant = line.Invoice.Tenant;
        var written = new List<CostPurposeShare>();
        foreach (var part in split)
            written.Add(db.CostPurposeShareSet.Add(new CostPurposeShare { Item = line, Sale = part.Sale, Purpose = part.Purpose, Share = part.Share, Tenant = tenant, TenantCode = tenant?.Code ?? "" }));

        if (before.Count > 0 || split.Count > 0)
        {
            FinancePurposes.Pending(db, line, written);
            FinanceLedger.OnInvoiceChanged(db, line.Invoice);
        }

        if (FailFor != null && FailFor(line))
            throw new InvalidOperationException("a failure the test instance forces");
        App.Log.Info($"[Costs] {line.Invoice.Number} \"{line.Name}\": purpose {purpose?.Name ?? "-"}, {split.Count} share(s).");
        return split.Count > 0 ? string.Format(App.Translations.MsgFinPurposeSplit, line.Name, SplitText(split))
            : purpose != null ? string.Format(App.Translations.MsgFinPurposeSet, line.Name, purpose.Name)
            : string.Format(App.Translations.MsgFinPurposeCleared, line.Name);
    }

    public static void Check(AppDatabase db, IncomingInvoiceItem line, Purpose purpose, IEnumerable<Part> parts) => Checked(db, line, purpose, parts);

    private static List<Part> Checked(AppDatabase db, IncomingInvoiceItem line, Purpose purpose, IEnumerable<Part> parts)
    {
        if (line == null)
            throw new BusinessException(App.Translations.MsgFinNoLine);
        if (!CostsUi.CanClassify(line.Invoice))
            throw new BusinessException(App.Translations.MsgFinPurposeCancelled);
        var split = (parts ?? Enumerable.Empty<Part>()).Where(p => p.Sale != null || p.Purpose != null || p.Share != 0m).ToList();
        if (purpose != null && split.Count > 0)
            throw new BusinessException(App.Translations.MsgFinPurposeOrSplit);

        if ((purpose != null || split.Count > 0) && line.Sale != null)
            throw new BusinessException(string.Format(App.Translations.MsgFinPurposeLineHasCase,
                PurchaseCases.IsOwnCase(db, line.Invoice, line.Sale) ? line.Sale.RunningNumber : "?"));
        if (purpose != null)
            CheckPurpose(db, line, purpose);
        if (split.Count > 0)
            CheckSplit(db, line, split);
        return split;
    }

    public static int SetLines(AppDatabase db, IEnumerable<IncomingInvoiceItem> lines, Purpose purpose)
    {
        if (purpose == null)
            return 0;
        var count = 0;
        foreach (var line in lines.Where(l => l.Sale == null && !l.PurposeShares.Any()))
        {
            CheckPurpose(db, line, purpose);
            line.Purpose = purpose;
            count++;
        }
        return count;
    }

    public static CostPurposeShare ShareAt(IncomingInvoiceItem line, int index) =>
        line?.PurposeShares.OrderByDescending(s => s.Share).ThenBy(s => s.Id).Skip(index).FirstOrDefault();

    public static string SplitText(IncomingInvoiceItem line) =>
        line == null ? "" : SplitText(line.PurposeShares.OrderByDescending(s => s.Share).Select(s => new Part(s.Sale, s.Purpose, s.Share)));

    private static string SplitText(IEnumerable<Part> parts) =>
        string.Join(", ", parts.Select(p => $"{(p.Sale != null ? p.Sale.RunningNumber : p.Purpose?.Name)} {p.Share:0.##} %"));

    private static void CheckPurpose(AppDatabase db, IncomingInvoiceItem line, Purpose purpose)
    {
        if (!OfLineTenant(db, line, purpose))
            throw new BusinessException(App.Translations.MsgFinPurposeForeign);

        if (!purpose.Active && line.Purpose?.Id != purpose.Id)
            throw new BusinessException(string.Format(App.Translations.MsgFinPurposeInactive, purpose.Name));
    }

    private static void CheckSplit(AppDatabase db, IncomingInvoiceItem line, List<Part> split)
    {
        var current = line.PurposeShares.Where(s => s.Purpose != null).Select(s => s.Purpose.Id).ToHashSet();
        foreach (var part in split)
        {
            if ((part.Sale == null) == (part.Purpose == null))
                throw new BusinessException(App.Translations.MsgFinShareOneTarget);

            if (part.Share <= 0m || part.Share > 100m || part.Share != Math.Round(part.Share, 2))
                throw new BusinessException(App.Translations.MsgFinShareRange);
            if (!OfLineTenant(db, line, part.Sale) || !OfLineTenant(db, line, part.Purpose))
                throw new BusinessException(App.Translations.MsgFinPurposeForeign);
            if (part.Purpose != null && !part.Purpose.Active && !current.Contains(part.Purpose.Id))
                throw new BusinessException(string.Format(App.Translations.MsgFinPurposeInactive, part.Purpose.Name));
        }
        if (split.GroupBy(p => p.Sale != null ? "s" + p.Sale.Id : "p" + p.Purpose.Id).Any(g => g.Count() > 1))
            throw new BusinessException(App.Translations.MsgFinShareTwice);
        var sum = split.Sum(p => p.Share);
        if (sum != 100m)
            throw new BusinessException(string.Format(App.Translations.MsgFinShareSum, sum.ToString("0.##")));
    }

    private static bool OfLineTenant(AppDatabase db, IncomingInvoiceItem line, ITenantOwned record)
    {
        if (record == null)
            return true;
        if (line?.Invoice == null)
            return false;
        var tenant = line.Invoice.Tenant;
        return tenant != null && Scope.Belongs(db, record, tenant);
    }

    public static bool Unused(AppDatabase db, Purpose purpose)
    {
        if (purpose == null)
            return false;
        var id = purpose.Id;
        return !db.IncomingInvoiceItemSet.Any(x => x.Purpose != null && x.Purpose.Id == id)
            && !db.OutgoingInvoiceItemSet.Any(x => x.Purpose != null && x.Purpose.Id == id)
            && !db.CostPurposeShareSet.Any(x => x.Purpose != null && x.Purpose.Id == id)
            && !db.SaleSet.Any(x => x.Purpose != null && x.Purpose.Id == id)
            && !db.FinanceEntrySet.Any(x => x.Purpose != null && x.Purpose.Id == id)
            && !db.FinanceItemSet.Any(x => x.Purpose != null && x.Purpose.Id == id)
            && !db.CostCategorySet.Any(x => x.DefaultPurpose != null && x.DefaultPurpose.Id == id)
            && !db.PurposeSet.Any(x => x.Parent != null && x.Parent.Id == id && x.Id != id);
    }

    public static bool ValidParent(AppDatabase db, Purpose purpose)
    {
        if (purpose == null)
            return false;
        var parent = purpose.Parent;
        if (parent != null && (parent.Id == purpose.Id || parent.Parent != null || parent.Kind?.Code != PurposeKind.INTERNAL_PRODUCT.Code))
            return false;
        var id = purpose.Id;
        var hasChildren = id != Guid.Empty && db.PurposeSet.Any(x => x.Parent != null && x.Parent.Id == id && x.Id != id);
        return !hasChildren || (parent == null && purpose.Kind?.Code == PurposeKind.INTERNAL_PRODUCT.Code);
    }

    public static bool CodeFree(AppDatabase db, IBusinessContext<UserProfile> ctx, Purpose purpose)
    {
        if (purpose == null)
            return false;
        if (!Scope.CanView(db, ctx, purpose))
            return true;

        var code = (purpose.Code ?? "").Trim().ToUpper();
        var tenant = purpose.Tenant ?? TenantContext.Current(db, ctx);
        if (code == "" || tenant == null)
            return true;
        var id = purpose.Id;
        var tenantId = tenant.Id;
        return !db.PurposeSet.Any(x => x.Id != id && x.Code != null && x.Code.Trim().ToUpper() == code && x.Tenant != null && x.Tenant.Id == tenantId);
    }
}
