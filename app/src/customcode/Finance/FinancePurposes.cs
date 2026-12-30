namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinancePurposes
{

    public sealed class Share
    {
        public Purpose Purpose;
        public decimal Part;
    }

    public sealed class CaseShare
    {
        public Sale Sale;
        public decimal Part;
    }

    public static List<Share> Of(AppDatabase db, Tenant tenant, IncomingInvoiceItem line)
    {
        var none = new List<Share>();
        if (!Counts(db, tenant, line))
            return none;

        var shares = SharesOf(db, line);
        if (shares.Count > 0)
        {

            var rest = 1m - Math.Min(1m, CasesOf(db, tenant, line).Sum(c => c.Part));
            if (rest <= 0m)
                return none;
            return shares
                .Where(s => s.Sale == null && s.Purpose != null && s.Share > 0m && Own(db, s.Purpose, tenant))
                .GroupBy(s => s.Purpose.Id)
                .Select(g => new Share { Purpose = g.First().Purpose, Part = g.Sum(s => s.Share) / 100m / rest })
                .OrderByDescending(s => s.Part).ThenBy(s => s.Purpose.Name)
                .ToList();
        }

        if (line.Purpose != null)
            return Own(db, line.Purpose, tenant) ? One(line.Purpose) : none;

        var fallback = line.CostCategory?.DefaultPurpose;
        return fallback != null && fallback.Active && Own(db, fallback, tenant) ? One(fallback) : none;
    }

    public static List<CaseShare> CasesOf(AppDatabase db, Tenant tenant, IncomingInvoiceItem line)
    {
        if (!Counts(db, tenant, line))
            return new List<CaseShare>();
        return SharesOf(db, line)
            .Where(s => s.Sale != null && s.Purpose == null && s.Share > 0m && Own(db, s.Sale, tenant))
            .GroupBy(s => s.Sale.Id)
            .Select(g => new CaseShare { Sale = g.First().Sale, Part = g.Sum(s => s.Share) / 100m })
            .OrderByDescending(c => c.Part).ThenBy(c => c.Sale.Id)
            .ToList();
    }

    internal static void Pending(AppDatabase db, IncomingInvoiceItem line, List<CostPurposeShare> shares)
    {
        if (db == null || line == null || line.Id == Guid.Empty)
            return;
        Unsaved.GetOrCreateValue(db)[line.Id] = shares ?? new List<CostPurposeShare>();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Dictionary<Guid, List<CostPurposeShare>>> Unsaved =
        new System.Runtime.CompilerServices.ConditionalWeakTable<AppDatabase, Dictionary<Guid, List<CostPurposeShare>>>();

    private static List<CostPurposeShare> SharesOf(AppDatabase db, IncomingInvoiceItem line) =>
        db != null && Unsaved.TryGetValue(db, out var lines) && lines.TryGetValue(line.Id, out var pending)
            ? pending.ToList()
            : (line.PurposeShares ?? Enumerable.Empty<CostPurposeShare>()).ToList();

    private static bool Counts(AppDatabase db, Tenant tenant, IncomingInvoiceItem line)
    {
        if (tenant == null || line?.Invoice == null)
            return false;
        if (!TenantContext.Same(line.Invoice.Tenant, tenant))
            return false;
        return PurchaseCases.CaseOf(line.Invoice, line) == null;
    }

    private static List<Share> One(Purpose purpose) => new List<Share> { new Share { Purpose = purpose, Part = 1m } };

    private static bool Own(AppDatabase db, ITenantOwned record, Tenant tenant) =>
        Scope.Belongs(db, record, tenant);
}
