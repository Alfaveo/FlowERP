namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

public static class NumberSeriesService
{

    public static void Assign(AppDatabase db, Sale sale)
    {
        var tenant = TenantOf(db, sale);
        var series = Find(db, tenant, DocumentType.SALE);
        if (series != null)
        {
            (sale.Number, sale.RunningNumber, _) = Take(db, tenant, series, DocumentType.SALE, "", sale.Id);
            sale.Prefix = series.Prefix;
            return;
        }

        var key = tenant?.Id ?? Guid.Empty;
        var given = CasesGiven.GetOrCreateValue(db);
        var highest = Scope.OfTenant(db, tenant, db.SaleSet).Where(s => s.Id != sale.Id).Select(s => (long?)s.Number).Max() ?? 0L;
        given[key] = sale.Number = Math.Max(highest, given.TryGetValue(key, out var g) ? g : 0) + 1;
        var lastPrefix = Scope.OfTenant(db, tenant, db.SaleSet).Where(s => s.Id != sale.Id).OrderByDescending(s => s.Number).Select(s => s.Prefix).FirstOrDefault();
        sale.Prefix = !string.IsNullOrEmpty(lastPrefix) ? lastPrefix : tenant?.Code ?? "S";
        sale.RunningNumber = $"{sale.Prefix}-{sale.Number:D3}";
    }

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<Guid, long>> CasesGiven = new ConditionalWeakTable<AppDatabase, Dictionary<Guid, long>>();

    public static void Assign(AppDatabase db, SalesEnquiry x) =>
        x.Number = Next(db, TenantOf(db, x), DocumentType.ENQUIRY, () => OfCase(x.Sale, "EQ", x.Sale.Enquiries.Where(d => d.Id != x.Id).Select(d => d.Number)), x.Sale?.RunningNumber, x.Id);

    public static void Assign(AppDatabase db, SalesOffer x) =>
        x.Number = Next(db, TenantOf(db, x), DocumentType.OFFER, () => OfCase(x.Sale, "OF", x.Sale.Offers.Where(d => d.Id != x.Id).Select(d => d.Number)), x.Sale?.RunningNumber, x.Id);

    public static void Assign(AppDatabase db, SalesOrder x) =>
        x.Number = Next(db, TenantOf(db, x), DocumentType.ORDER, () => OfCase(x.Sale, "OD", x.Sale.Orders.Where(o => o.OriginOrder == null && o.Id != x.Id).Select(o => o.Number)), x.Sale?.RunningNumber, x.Id);

    public static void AssignSplit(AppDatabase db, SalesOrder x)
    {
        var parts = db.SalesOrderSet.Where(o => o.OriginOrder == x.OriginOrder).OrderBy(o => o.Id).ToList();
        x.Number = $"{x.OriginOrder.Number}-{parts.IndexOf(x) + 1}";
    }

    public static void Assign(AppDatabase db, SalesDeliveryNote x) =>
        x.Number = Next(db, TenantOf(db, x), DocumentType.DELIVERY_NOTE, () => OfCase(x.Sale, "DN", x.Sale.DeliveryNotes.Where(d => d.Id != x.Id).Select(d => d.Number)), x.Sale?.RunningNumber, x.Id);

    public static void Assign(AppDatabase db, OutgoingInvoice x) => Assign(db, x, out _);

    public static void Assign(AppDatabase db, OutgoingInvoice x, out Taken taken)
    {
        var sale = x.SaleInvoiceBridges.First().Sale;
        x.Number = Next(db, TenantOf(db, x), DocumentType.INVOICE, () => OfCase(sale, "IN", PlaceInCase(sale, x)), out taken, sale?.RunningNumber, x.Id);

        InvoiceStoredFields.NumberedByCode(x, x.Number);
    }

    public static void AssignAndSave(AppDatabase db, OutgoingInvoice x)
    {
        if (x == null)
            return;
        if (!Unnumbered(db, x))
            return;
        Assign(db, x);
        db.SaveChanges();
    }

    private static bool Unnumbered(AppDatabase db, OutgoingInvoice x)
    {
        var id = x.Id;
        var stored = db.OutgoingInvoiceSet.Where(i => i.Id == id).Select(i => new { i.Status, i.Number }).ToList().FirstOrDefault();
        if (stored == null || x.Status != OutgoingInvoiceStatus.DRAFT || stored.Status != OutgoingInvoiceStatus.DRAFT)
        {
            App.Log.Info($"[NumberSeries] invoice {stored?.Number ?? x.Number}: no longer a draft - its number stays (its Created event ran after its issue)");
            return false;
        }
        if (!string.IsNullOrWhiteSpace(stored.Number))
        {
            App.Log.Info($"[NumberSeries] invoice {stored.Number}: numbered already - its number stays (a number is given once)");
            x.Number = stored.Number;
            return false;
        }
        return true;
    }

    private static int PlaceInCase(Sale sale, OutgoingInvoice x)
    {
        var stem = $"{sale.Prefix}-{sale.Number}-IN-";
        var others = sale.SaleInvoiceBridges.Select(b => b.OutgoingInvoice).Where(i => i != null && i.Id != x.Id).Distinct().ToList();
        var older = others.Where(i => i.DateCreated < x.DateCreated || (i.DateCreated == x.DateCreated && i.Id.CompareTo(x.Id) < 0))
            .OrderBy(i => i.DateCreated).ThenBy(i => i.Id).ToList();
        var running = 0;
        foreach (var i in older)
        {
            var p = PlaceOf(stem, i.Number);
            running = p > 0 ? Math.Max(running, p) : running + 1;
        }
        var place = running + 1;
        return others.Any(i => PlaceOf(stem, i.Number) == place) ? HighestPlace(stem, others.Select(i => i.Number)) + 1 : place;
    }

    public static bool MayDelete(OutgoingInvoice x) =>
        x == null || string.IsNullOrWhiteSpace(x.Number)
        || !x.SaleInvoiceBridges.Select(b => b.Sale).Where(s => s != null).Any(s => PlaceOf($"{s.Prefix}-{s.Number}-IN-", x.Number) > 0);

    public static void Assign(AppDatabase db, Purchase x) =>
        (x.Number, x.Prefix, x.RunningNumber) = TakeFixed(db, TenantOf(db, x), DocumentType.PURCHASE, x.Id);

    public static void Assign(PurchaseEnquiry x) => x.Number = OfPurchase(x.Purchase, "EQ", x.Purchase.Enquiries.Where(d => d.Id != x.Id).Select(d => d.Number));

    public static void Assign(PurchaseOffer x) => x.Number = OfPurchase(x.Purchase, "OF", x.Purchase.Offers.Where(d => d.Id != x.Id).Select(d => d.Number));

    public static void Assign(PurchaseOrder x) => x.Number = OfPurchase(x.Purchase, "OD", x.Purchase.Orders.Where(d => d.Id != x.Id).Select(d => d.Number));

    public static void Assign(PurchaseDeliveryNote x) => x.Number = OfPurchase(x.Purchase, "DN", x.Purchase.DeliveryNotes.Where(d => d.Id != x.Id).Select(d => d.Number));

    public static void Assign(IncomingInvoice x)
    {
        if (x.Purchase != null)
            x.Number = OfPurchase(x.Purchase, "IN", x.Purchase.Invoices.Where(d => d.Id != x.Id).Select(d => d.Number));
    }

    public static void Assign(AppDatabase db, Production x) =>
        (x.Number, x.Prefix, x.RunningNumber) = TakeFixed(db, TenantOf(db, x) ?? TenantContext.Current(db), DocumentType.PRODUCTION, x.Id);

    public static void Assign(AppDatabase db, StockReceipt x) =>
        x.Number = TakeFixed(db, x.Supplier?.Company?.Tenant ?? x.Purchase?.Tenant ?? x.ProductionRequest?.Tenant ?? TenantContext.Current(db), DocumentType.STOCK_RECEIPT, x.Id).Number;

    public static void Assign(AppDatabase db, StockTransfer x) =>
        x.Number = TakeFixed(db, TenantOf(db, x) ?? x.SourceWarehouse?.Tenant ?? x.DestinationWarehouse?.Tenant ?? TenantContext.Current(db), DocumentType.STOCK_TRANSFER, x.Id).Number;

    public static void Assign(AppDatabase db, StockIssue x) =>
        x.Number = TakeFixed(db, x.Order?.Tenant ?? x.ProductionOrder?.Tenant ?? x.Customer?.Company?.Tenant ?? TenantContext.Current(db), DocumentType.STOCK_ISSUE, x.Id).Number;

    private static Tenant TenantOf(AppDatabase db, ITenantOwned record) => record?.Tenant;

    private static string OfCase(Sale sale, string kind, int place) => $"{sale.Prefix}-{sale.Number}-{kind}-{place}";

    private static string OfCase(Sale sale, string kind, IEnumerable<string> others) => NextIn($"{sale.Prefix}-{sale.Number}-{kind}-", others);

    private static string OfPurchase(Purchase purchase, string kind, IEnumerable<string> others) => NextIn($"{purchase.Prefix}-{purchase.Number}-{kind}-", others);

    private static string NextIn(string stem, IEnumerable<string> others) => stem + (HighestPlace(stem, others) + 1);

    private static int HighestPlace(string stem, IEnumerable<string> numbers) => numbers.Select(n => PlaceOf(stem, n)).DefaultIfEmpty(0).Max();

    private static int PlaceOf(string stem, string number) =>
        number != null && number.StartsWith(stem, StringComparison.Ordinal)
            && int.TryParse(number.Substring(stem.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var place) ? place : 0;

    public static DocumentType TypeOf(string code)
    {
        var c = (code ?? "").Trim().ToUpperInvariant();
        return c.Length == 0 ? null : DocumentType.AllEntries.ToList().FirstOrDefault(t => t.Code == c);
    }

    public static NumberSeries Find(AppDatabase db, Tenant tenant, DocumentType type) =>
        tenant == null || type == null ? null : db.NumberSeriesSet.FirstOrDefault(s => s.Tenant == tenant && s.DocumentType == type);

    public static bool IsOnlyOfItsType(AppDatabase db, NumberSeries series)
    {
        if (series?.Tenant == null || series.DocumentType == null)
            return true;
        var id = series.Id;
        var tenantId = series.Tenant.Id;
        var type = series.DocumentType;
        return !db.NumberSeriesSet.Any(x => x.Id != id && x.Tenant.Id == tenantId && x.DocumentType == type);
    }

    public static string Next(AppDatabase db, Tenant tenant, DocumentType type, Func<string> legacy, string saleNumber = "", Guid? numbered = null) =>
        Next(db, tenant, type, legacy, out _, saleNumber, numbered);

    public static string Next(AppDatabase db, Tenant tenant, DocumentType type, Func<string> legacy, out Taken taken, string saleNumber = "", Guid? numbered = null)
    {
        taken = null;
        var series = Find(db, tenant, type);
        if (series == null)
            return legacy();
        var (seq, number, year) = Take(db, tenant, series, type, saleNumber, numbered);
        taken = new Taken { Series = series, Year = year, Seq = seq, Number = number };
        return number;
    }

    private static (long Seq, string Number, int Year) Take(AppDatabase db, Tenant tenant, NumberSeries series, DocumentType type, string saleNumber, Guid? numbered)
    {
        var when = DateTime.Today;
        var seq = series.YearReset && series.LastYear != when.Year ? 0L : series.Counter;
        if (seq == 0 && !series.YearReset && Fixed.ContainsKey(type.Code))
            seq = NumbersOf(db, tenant, type, numbered ?? Guid.Empty).Count();
        string number;
        do number = Format(series.Pattern, series.Prefix, seq = checked(seq + 1), when, saleNumber, tenant.Code);
        while (NumbersOf(db, tenant, type, numbered ?? Guid.Empty).Any(n => n == number));
        series.Counter = seq;
        series.LastYear = when.Year;
        App.Log.Debug($"[NumberSeries] {tenant.Code} {type.Code} -> {number}");
        return (seq, number, when.Year);
    }

    private static readonly Dictionary<string, string> Fixed = new Dictionary<string, string>
    {
        [nameof(DocumentType.PURCHASE)] = "P",
        [nameof(DocumentType.PRODUCTION)] = "P",
        [nameof(DocumentType.STOCK_RECEIPT)] = "SR",
        [nameof(DocumentType.STOCK_TRANSFER)] = "ST",
        [nameof(DocumentType.STOCK_ISSUE)] = "SI",
    };

    private static (long Seq, string Prefix, string Number) TakeFixed(AppDatabase db, Tenant tenant, DocumentType type, Guid numbered)
    {
        var prefix = Fixed[type.Code];
        if (tenant == null)
        {
            var counted = NumbersOf(db, null, type, numbered).Count() + 1;
            App.Log.Warning($"[NumberSeries] no tenant to number a {type.Code} document {numbered} in (mark one tenant default): counted {counted}");
            return (counted, prefix, $"{prefix}-{counted:D3}");
        }
        var series = Find(db, tenant, type) ?? Created(db, tenant, type);
        var (seq, number, _) = Take(db, tenant, series, type, "", numbered);
        return (seq, series.Prefix ?? "", number);
    }

    public static void EnsureFixed(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            return;
        var types = new[] { DocumentType.PURCHASE, DocumentType.PRODUCTION, DocumentType.STOCK_RECEIPT, DocumentType.STOCK_TRANSFER, DocumentType.STOCK_ISSUE };
        foreach (var type in types.Where(t => Find(db, tenant, t) == null))
            Created(db, tenant, type);
    }

    private static readonly ConditionalWeakTable<AppDatabase, Dictionary<(Guid, string), NumberSeries>> Unsaved = new ConditionalWeakTable<AppDatabase, Dictionary<(Guid, string), NumberSeries>>();

    private static NumberSeries Created(AppDatabase db, Tenant tenant, DocumentType type)
    {
        var made = Unsaved.GetOrCreateValue(db);
        if (made.TryGetValue((tenant.Id, type.Code), out var series))
            return series;
        series = made[(tenant.Id, type.Code)] = db.NumberSeriesSet.Add(new NumberSeries
        {
            Tenant = tenant, DocumentType = type, Name = "", Prefix = Fixed[type.Code], Pattern = "{prefix}-{seq:3}",
            Counter = 0, YearReset = false, LastYear = DateTime.Today.Year,
        });
        App.Log.Info($"[NumberSeries] {tenant.Code} {type.Code}: series {series.Prefix} created");
        return series;
    }

    private static IQueryable<string> NumbersOf(AppDatabase db, Tenant tenant, DocumentType type, Guid numbered)
    {
        if (tenant == null && type?.Code == nameof(DocumentType.PURCHASE))
            return Scope.Stamped(null, db.PurchaseSet).Where(x => x.Id != numbered).Select(x => x.RunningNumber);
        switch (type?.Code)
        {
            case nameof(DocumentType.SALE): return Scope.OfTenant(db, tenant, db.SaleSet).Where(x => x.Id != numbered).Select(x => x.RunningNumber);
            case nameof(DocumentType.ENQUIRY): return Scope.OfTenant(db, tenant, db.SalesEnquirySet).Where(x => x.Id != numbered).Select(x => x.Number);
            case nameof(DocumentType.OFFER): return Scope.OfTenant(db, tenant, db.SalesOfferSet).Where(x => x.Id != numbered).Select(x => x.Number);
            case nameof(DocumentType.ORDER): return Scope.OfTenant(db, tenant, db.SalesOrderSet).Where(x => x.Id != numbered).Select(x => x.Number);
            case nameof(DocumentType.DELIVERY_NOTE): return Scope.OfTenant(db, tenant, db.SalesDeliveryNoteSet).Where(x => x.Id != numbered).Select(x => x.Number);
            case nameof(DocumentType.INVOICE): return Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet).Where(x => x.Id != numbered).Select(x => x.Number);
            case nameof(DocumentType.CREDIT_NOTE): return Scope.OfTenant(db, tenant, db.CreditNoteSet).Where(x => x.Id != numbered).Select(x => x.Number);
            case nameof(DocumentType.PURCHASE): return Scope.OfTenant(db, tenant, db.PurchaseSet).Where(x => x.Id != numbered).Select(x => x.RunningNumber);
            case nameof(DocumentType.PRODUCTION): return Scope.OfTenant(db, tenant, db.ProductionSet).Where(x => x.Id != numbered).Select(x => x.RunningNumber);
            case nameof(DocumentType.STOCK_RECEIPT): return tenant == null ? db.StockReceiptSet.Where(x => false).Select(x => x.Number) : db.StockReceiptSet.Where(x => x.Id != numbered && x.Supplier != null && x.Supplier.Company.Tenant == tenant).Select(x => x.Number);
            case nameof(DocumentType.STOCK_TRANSFER): return Scope.OfTenant(db, tenant, db.StockTransferSet).Where(x => x.Id != numbered).Select(x => x.Number);
            case nameof(DocumentType.STOCK_ISSUE): return tenant == null ? db.StockIssueSet.Where(x => false).Select(x => x.Number) : db.StockIssueSet.Where(x => x.Id != numbered && x.Order != null && x.Order.Tenant == tenant).Select(x => x.Number);
            default: return Enumerable.Empty<string>().AsQueryable();
        }
    }

    public static void RaiseTo(AppDatabase db, Tenant tenant, DocumentType type, IEnumerable<(string Number, DateTime When)> numbers)
    {
        var series = Find(db, tenant, type);
        if (series == null) return;
        foreach (var (number, when) in numbers)
            if (TryParse(series, number, tenant.Code, out var year, out var seq))
                RaiseTo(series, year ?? when.Year, seq);
    }

    public static void RaiseTo(NumberSeries series, int year, long seq)
    {
        if (seq > 1_000_000_000L || (series.YearReset && year > DateTime.Today.Year))
            return;
        if (series.YearReset)
        {
            if (year < series.LastYear) return;
            if (year > series.LastYear) { series.LastYear = year; series.Counter = 0; }
        }
        if (seq > series.Counter) series.Counter = seq;
    }

    private static readonly Regex Token = new Regex(@"\{(prefix|yyyy|yy|mm|seq(?::(\d+))?|sale|tenant)\}", RegexOptions.IgnoreCase);

    public static string Format(string pattern, string prefix, long seq, DateTime when, string saleNumber = "", string tenantCode = "")
    {
        var p = string.IsNullOrWhiteSpace(pattern) ? "{prefix}{yy}{seq:5}" : pattern;
        return Token.Replace(p, m =>
        {
            switch (m.Groups[1].Value.ToLowerInvariant())
            {
                case "prefix": return prefix ?? "";
                case "yyyy": return when.Year.ToString("0000");
                case "yy": return (when.Year % 100).ToString("00");
                case "mm": return when.Month.ToString("00");
                case "sale": return saleNumber ?? "";
                case "tenant": return tenantCode ?? "";
                default:
                    var width = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
                    return width > 0 ? seq.ToString(new string('0', width)) : seq.ToString();
            }
        });
    }

    public static bool TryParse(NumberSeries series, string number, string tenantCode, out int? year, out long seq)
    {
        year = null; seq = 0;
        var p = string.IsNullOrWhiteSpace(series?.Pattern) ? "{prefix}{yy}{seq:5}" : series.Pattern;
        if (series == null || string.IsNullOrWhiteSpace(number) || Regex.IsMatch(p, @"\{sale\}\{seq(:\d+)?\}|\{seq(:\d+)?\}\{sale\}", RegexOptions.IgnoreCase))
            return false;
        var rx = new StringBuilder("^");
        var at = 0;
        foreach (Match m in Token.Matches(p))
        {
            rx.Append(Regex.Escape(p.Substring(at, m.Index - at)));
            switch (m.Groups[1].Value.ToLowerInvariant())
            {
                case "prefix": rx.Append(Regex.Escape(series.Prefix ?? "")); break;
                case "yyyy": rx.Append("(?<yyyy>[0-9]{4})"); break;
                case "yy": rx.Append("(?<yy>[0-9]{2})"); break;
                case "mm": rx.Append("(?<mm>[0-9]{2})"); break;
                case "sale": rx.Append("(?<sale>.*?)"); break;
                case "tenant": rx.Append(Regex.Escape(tenantCode ?? "")); break;
                default: rx.Append("(?<seq>[0-9]+)"); break;
            }
            at = m.Index + m.Length;
        }
        var hit = Regex.Match(number.Trim(), rx.Append(Regex.Escape(p.Substring(at))).Append("$").ToString(), RegexOptions.IgnoreCase);
        if (!hit.Success || !hit.Groups["seq"].Success || !long.TryParse(hit.Groups["seq"].Value, out seq)) return false;
        if (hit.Groups["yyyy"].Success) year = int.Parse(hit.Groups["yyyy"].Value);
        else if (hit.Groups["yy"].Success) year = 2000 + int.Parse(hit.Groups["yy"].Value);
        return true;
    }

    public sealed class Taken
    {
        public NumberSeries Series;
        public int Year;
        public long Seq;
        public string Number;
    }

    public static void GiveBack(Taken taken)
    {
        var series = taken?.Series;
        if (series == null || taken.Seq <= 0 || series.Counter != taken.Seq || series.LastYear != taken.Year)
            return;
        series.Counter = taken.Seq - 1;
        App.Log.Info($"[NumberSeries] {taken.Number} given back to the series {series.Prefix} (its document was not made)");
    }

    public static bool NumbersWithoutSeries(AppDatabase db, Tenant tenant) =>
        Find(db, tenant, DocumentType.SALE) == null && Scope.OfTenant(db, tenant, db.SaleSet).Any();

    public static int EnsureDefaults(AppDatabase db, Tenant tenant, string prefix)
    {
        var created = 0;
        var letters = new[] {
            (DocumentType.SALE, "S"), (DocumentType.ENQUIRY, "EQ"), (DocumentType.OFFER, "OF"), (DocumentType.ORDER, "OD"),
            (DocumentType.DELIVERY_NOTE, "DN"), (DocumentType.INVOICE, "IN"), (DocumentType.CREDIT_NOTE, "CN"),
        };
        foreach (var (type, pair) in letters.Where(l => Find(db, tenant, l.Item1) == null))
        {
            var sale = type.Code == DocumentType.SALE.Code;
            db.NumberSeriesSet.Add(new NumberSeries
            {
                Tenant = tenant, DocumentType = type, Prefix = (prefix ?? "") + pair,
                Pattern = sale ? "{prefix}-{seq:3}" : "{prefix}-{yy}-{seq:5}",
                Counter = 0, YearReset = !sale, LastYear = DateTime.Today.Year,
            });
            created++;
        }
        return created;
    }
}
