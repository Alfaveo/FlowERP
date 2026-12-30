namespace FlowERP;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

public static class SubscriptionReview
{
    public sealed class Pattern
    {
        public Company Company;
        public Sale Sale;
        public string Name;
        public string Key;
        public decimal Amount;
        public Currency Currency;
        public DateTime First;
        public DateTime Last;
        public int Count;
        public int Step;
        public SalesSubscription Match;
        public string Text => $"{Name} – {Amount:#,0} {Currency?.Code}{StepText(Step)}, {First:M/yyyy}–{Last:M/yyyy} ({Count}×)";
        public DateTime Ended => Last.AddMonths(Math.Max(1, Step)).AddDays(-1);
    }

    private static string StepText(int step) => step switch { 1 => "/month", 3 => "/quarter", 6 => "/half-year", 12 => "/year", _ => $" every {step} months" };

    private static readonly ConcurrentDictionary<Guid, (DateTime At, List<Pattern> Patterns)> cache = new ConcurrentDictionary<Guid, (DateTime, List<Pattern>)>();

    public static void Forget(Tenant tenant) { if (tenant != null) cache.TryRemove(tenant.Id, out _); }

    public static List<Pattern> Patterns(AppDatabase db, Tenant tenant)
    {
        if (tenant != null && cache.TryGetValue(tenant.Id, out var hit) && (DateTime.Now - hit.At).TotalSeconds < 60)
            return hit.Patterns;
        var invoices = Scope.OfTenant(db, tenant, db.OutgoingInvoiceSet)
            .Where(i => i.Status != OutgoingInvoiceStatus.DRAFT && i.Status != OutgoingInvoiceStatus.CANCELLED).ToList();
        var groups = new Dictionary<string, List<(DateTime Month, OutgoingInvoiceItem Line, Sale Sale)>>();
        var companyOf = new Dictionary<string, Company>();
        foreach (var invoice in invoices)
        {
            var sale = FinanceLedger.SaleOf(invoice);
            var company = sale?.Customer?.Company;
            var day = Fin.RealOrNull(invoice.TaxPointDate) ?? Fin.RealOrNull(invoice.IssueDate);
            if (company == null || day == null) continue;
            var month = new DateTime(day.Value.Year, day.Value.Month, 1);
            foreach (var line in invoice.Items)
            {
                if (line.SalesSubscription != null) continue;
                var net = Math.Round(line.Quantity * line.UnitPrice * (100m - line.DiscountPercent) / 100m, 0);
                var key = Norm(line.Name);
                if (net <= 0m || key.Length < 3) continue;
                var id = $"{company.Id}|{key}|{net}|{invoice.Currency?.Code}";
                if (!groups.TryGetValue(id, out var list)) groups[id] = list = new List<(DateTime, OutgoingInvoiceItem, Sale)>();
                list.Add((month, line, sale));
                companyOf[id] = company;
            }
        }
        var patterns = new List<Pattern>();
        foreach (var (id, list) in groups)
        {
            var months = list.Select(x => x.Month).Distinct().OrderBy(m => m).ToList();
            if (months.Count < 3) continue;
            var gaps = months.Zip(months.Skip(1), (a, b) => (b.Year - a.Year) * 12 + b.Month - a.Month).OrderBy(g => g).ToList();
            var step = gaps[gaps.Count / 2];
            step = step <= 1 ? 1 : step <= 4 ? 3 : step <= 8 ? 6 : 12;
            var last = list.OrderBy(x => x.Month).Last();
            patterns.Add(new Pattern
            {
                Company = companyOf[id],
                Sale = last.Sale,
                Name = Trim(last.Line.Name),
                Key = Norm(last.Line.Name),
                Amount = Math.Round(last.Line.Quantity * last.Line.UnitPrice * (100m - last.Line.DiscountPercent) / 100m, 0),
                Currency = last.Line.Invoice?.Currency,
                First = months.First(),
                Last = months.Last(),
                Count = months.Count,
                Step = step,
            });
        }

        var subscriptions = Scope.OfTenant(db, tenant, db.SalesSubscriptionSet).ToList();
        foreach (var p in patterns)
        {
            var mine = subscriptions.Where(s => CompanyOf(s)?.Id == p.Company.Id).ToList();
            p.Match = mine.FirstOrDefault(s => Norm(s.Name) == p.Key || Norm(s.InvoiceText) == p.Key)
                ?? mine.Where(s => PeriodNet(s) > 0m && Math.Abs(PeriodNet(s) - p.Amount) <= p.Amount * 0.10m)
                       .OrderBy(s => Math.Abs(PeriodNet(s) - p.Amount)).FirstOrDefault();
        }
        if (tenant != null) cache[tenant.Id] = (DateTime.Now, patterns);
        return patterns;
    }

    public static Company CompanyOf(SalesSubscription s) => s?.Customer?.Company ?? s?.Sale?.Customer?.Company;

    private static decimal PeriodNet(SalesSubscription s) => Math.Round(s.Quantity * s.UnitPrice * (100m - s.DiscountPercent) / 100m, 0);

    public static IQueryable<SalesSubscription> Subscriptions(IQueryable<SalesSubscription> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return set.Where(s => false);
        return Scope.Of(db, ctx, set);
    }

    public static DateTime? SuggestedStart(AppDatabase db, SalesSubscription s)
    {
        if (s == null) return null;
        var first = Patterns(db, s.Tenant).Where(p => p.Match?.Id == s.Id).Select(p => (DateTime?)p.First).Min();
        return first.HasValue && (!s.ValidFrom.HasValue || first.Value < s.ValidFrom.Value.Date) ? first : null;
    }

    public static string Proposal(AppDatabase db, SalesSubscription s)
    {
        if (s == null) return "";
        var matched = Patterns(db, s.Tenant).Where(p => p.Match?.Id == s.Id).OrderBy(p => p.First).ToList();
        var start = SuggestedStart(db, s);
        if (start.HasValue)
            return $"billed since {start.Value:M/yyyy} ({matched.First().Count} times), set the start to {start.Value:yyyy-MM}-01";
        var invoiced = s.InvoiceItems.Any(i => i.Invoice != null && i.Invoice.Status != OutgoingInvoiceStatus.DRAFT && i.Invoice.Status != OutgoingInvoiceStatus.CANCELLED);
        if (!invoiced && matched.Count == 0 && s.ValidFrom.HasValue && s.ValidFrom.Value < DateTime.Today.AddMonths(-2))
            return "never billed, review required";
        return matched.Count > 0 ? $"matches billing since {matched.First().First:M/yyyy}" : "";
    }

    public static bool HasProposal(AppDatabase db, SalesSubscription s) => SuggestedStart(db, s).HasValue || Proposal(db, s).StartsWith("never billed");

    public static string FixStart(AppDatabase db, SalesSubscription s, DateTime? start)
    {
        if (s == null) throw new BusinessException("No subscription.");
        if (!start.HasValue) throw new BusinessException("Choose the start.");
        if (s.ValidTo.HasValue && start.Value.Date > s.ValidTo.Value.Date) throw new BusinessException("The start is after the subscription's end.");
        var was = s.ValidFrom;
        s.ValidFrom = start.Value.Date;
        if (s.Sale != null) s.Sale.DateModified = DateTime.Now;
        Forget(s.Tenant);
        var message = $"Subscription '{s.Name}' starts {start.Value:d. M. yyyy} (was {was:d. M. yyyy}); the next invoice is unchanged ({s.NextBilling:d. M. yyyy}).";
        App.Log.Info("[Subscriptions] " + message);
        return message;
    }

    public static string SetNextBilling(AppDatabase db, SalesSubscription s, DateTime? day)
    {
        if (s == null) throw new BusinessException("No subscription.");
        if (!day.HasValue) throw new BusinessException("Choose the day of the next invoice.");
        var next = day.Value.Date;
        if (next < DateTime.Today) throw new BusinessException("The next invoice cannot be in the past: the daily run would never bill it.");
        if (s.ValidTo.HasValue && next > s.ValidTo.Value.Date) throw new BusinessException("The next invoice is after the subscription's end.");
        if (s.LastDayOfMonth && next.Day != DateTime.DaysInMonth(next.Year, next.Month))
            throw new BusinessException("The subscription bills at the month's end: choose the month's last day.");
        var was = s.NextBilling;
        s.NextBilling = next;
        if (s.Sale != null) s.Sale.DateModified = DateTime.Now;
        Forget(s.Tenant);
        var message = $"Subscription '{s.Name}' bills next on {next:d. M. yyyy} (was {was:d. M. yyyy}).";
        App.Log.Info("[Subscriptions] " + message);
        return message;
    }

    public static List<Pattern> Missing(AppDatabase db, Company company) =>
        company == null ? new List<Pattern>() : Patterns(db, company.Tenant).Where(p => p.Match == null && p.Company.Id == company.Id).OrderBy(p => p.First).ToList();

    public static IQueryable<Company> CompaniesMissing(IQueryable<Company> set, AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return set.Where(c => false);
        var tenant = TenantContext.Current(db, ctx);
        var ids = Patterns(db, tenant).Where(p => p.Match == null).Select(p => p.Company.Id).Distinct().ToList();
        return Scope.Of(db, ctx, set).Where(c => ids.Contains(c.Id));
    }

    public static string MissingText(AppDatabase db, Company company)
    {
        var recent = Fin.ThisMonth.AddMonths(-2);
        return string.Join("\n", Missing(db, company).Select(p => p.Text + (p.Last >= recent ? " – still billed (add a subscription to the case)" : " – ended")));
    }

    public static BillingFrequency FrequencyOf(int step) => step switch
    {
        3 => BillingFrequency.QUARTERLY,
        6 => BillingFrequency.SEMIYEARLY,
        12 => BillingFrequency.YEARLY,
        _ => BillingFrequency.MONTHLY,
    };

    public static Pattern FirstEnded(AppDatabase db, Company company) =>
        Missing(db, company).FirstOrDefault(p => p.Ended < DateTime.Today);

    public static string CreateEnded(AppDatabase db, Company company, Sale sale, string name, decimal amount, BillingFrequency frequency, DateTime? from, DateTime? to, Service service)
    {
        if (company == null) throw new BusinessException("No customer.");
        if (!from.HasValue || !to.HasValue) throw new BusinessException("Fill in from and to.");
        if (to.Value.Date >= DateTime.Today) throw new BusinessException("Only an ENDED subscription is added here - a running one is added on the business case (it invoices).");
        if (from.Value.Date > to.Value.Date) throw new BusinessException("From is after to.");
        sale ??= Scope.OfTenant(db, company.Tenant, db.SaleSet).Where(s => s.Customer != null && s.Customer.Company == company).OrderByDescending(s => s.DateCreated).FirstOrDefault();
        if (sale == null) throw new BusinessException($"{company.Name} has no business case - create one first.");
        var customer = sale.Customer ?? company.Customer;
        if (customer == null) throw new BusinessException($"{company.Name} is not a customer.");
        var subscription = db.SalesSubscriptionSet.Add(new SalesSubscription
        {
            Tenant = sale.Tenant ?? company.Tenant,
            Sale = sale,
            Customer = customer,
            Service = service,
            Name = string.IsNullOrWhiteSpace(name) ? service?.Name ?? "Subscription" : name.Trim(),
            Description = "Added from billing history during subscription review.",
            Quantity = 1m,
            UnitPrice = amount,
            DiscountPercent = 0m,
            BillingFrequency = frequency ?? BillingFrequency.MONTHLY,
            ValidFrom = from.Value.Date,
            BillingStart = from.Value.Date,
            ValidTo = to.Value.Date,
            LastBilling = to.Value.Date,
            NextBilling = null,

            TaxType = service?.TaxType ?? TaxType.STANDARD_RATE_21,
            UnitOfMeasure = service?.UnitOfMeasure ?? db.UnitOfMeasureSet.FirstOrDefault(u => u.Symbol == "ks") ?? db.UnitOfMeasureSet.FirstOrDefault(),
        });
        sale.DateModified = DateTime.Now;
        Forget(company.Tenant);
        var message = $"Ended subscription '{subscription.Name}' {from:M/yyyy}–{to:M/yyyy} ({amount:#,0}) added to {sale.RunningNumber} of {company.Name}; it does not invoice.";
        App.Log.Info("[Subscriptions] " + message);
        return message;
    }

    public const string ChipActive = "active";
    public const string ChipFuture = "future";
    public const string ChipEnded = "ended";
    public const string ChipAll = "all";

    private static string ChipCode(string chip) => string.IsNullOrEmpty(chip) ? ChipActive : chip;

    public static bool Is(string chosen, string chip) => ChipCode(chosen) == ChipCode(chip);

    public static IQueryable<SalesSubscription> ByChip(IQueryable<SalesSubscription> set, string chip)
    {
        var today = Clock.Today.Date;
        var tomorrow = today.AddDays(1);
        switch (ChipCode(chip))
        {
            case ChipEnded: return set.Where(s => s.ValidTo != null && s.ValidTo < today);
            case ChipFuture: return set.Where(s => (s.ValidTo == null || s.ValidTo >= today) && s.ValidFrom != null && s.ValidFrom >= tomorrow);
            case ChipAll: return set;
            default: return set.Where(s => (s.ValidTo == null || s.ValidTo >= today) && (s.ValidFrom == null || s.ValidFrom < tomorrow));
        }
    }

    public static IQueryable<SalesSubscription> List(AppDatabase db, IBusinessContext<UserProfile> ctx, string chip) =>
        ByChip(Subscriptions(db.SalesSubscriptionSet, db, ctx), chip).ToList()
            .OrderBy(s => HasProposal(db, s) ? 0 : 1).ThenBy(s => Title(s), StringComparer.CurrentCultureIgnoreCase).AsQueryable();

    public static int Count(AppDatabase db, IBusinessContext<UserProfile> ctx, string chip) =>
        ByChip(Subscriptions(db.SalesSubscriptionSet, db, ctx), chip).Count();

    public static string ListTitle(AppDatabase db, IBusinessContext<UserProfile> ctx, string chip) =>
        string.Format(App.Translations.SubscriptionListTitle, Count(db, ctx, chip));

    public static string Chip(AppDatabase db, IBusinessContext<UserProfile> ctx, string chosen, string chip, bool asChosen)
    {
        if (Is(chosen, chip) != asChosen) return "";
        var label = ChipCode(chip) switch
        {
            ChipFuture => App.Translations.SubscriptionListChipFuture,
            ChipEnded => App.Translations.SubscriptionListChipEnded,
            ChipAll => App.Translations.SubscriptionListChipAll,
            _ => App.Translations.SubscriptionListChipActive,
        };
        return string.Format(label, Count(db, ctx, chip));
    }

    public static bool IsEnded(SalesSubscription s) => s != null && s.ValidTo.HasValue && s.ValidTo.Value < Clock.Today.Date;

    public static bool IsFuture(SalesSubscription s) => s != null && !IsEnded(s) && s.ValidFrom.HasValue && s.ValidFrom.Value >= Clock.Today.Date.AddDays(1);

    public static bool IsLive(SalesSubscription s) => s != null && !IsEnded(s) && !IsFuture(s);

    public static int StateRank(SalesSubscription s) => IsLive(s) ? 0 : IsFuture(s) ? 1 : 2;

    public static string StateText(AppDatabase db, SalesSubscription s)
    {
        if (s == null) return "";
        var cs = ProcessUi.Czech(db, s.Sale);
        if (IsEnded(s)) return (("Ended ")) + Day(s.ValidTo);
        if (IsFuture(s)) return (("Starts ")) + Day(s.ValidFrom);
        return ("Active");
    }

    public static string PeriodText(AppDatabase db, SalesSubscription s)
    {
        if (s == null) return "";
        var cs = ProcessUi.Czech(db, s.Sale);
        if (s.ValidFrom.HasValue && s.ValidTo.HasValue) return Day(s.ValidFrom) + " – " + Day(s.ValidTo);
        if (s.ValidFrom.HasValue) return (("from ")) + Day(s.ValidFrom);
        if (s.ValidTo.HasValue) return (("to ")) + Day(s.ValidTo);
        return "";
    }

    public static string Title(SalesSubscription s)
    {
        if (s == null) return "";
        var service = (s.Service?.Name ?? "").Trim();
        var name = WithoutGenericTail((s.Name ?? "").Trim());
        if (service.Length == 0) return name;
        if (name.Length == 0 || IsGeneric(name) || Plain(service).Contains(Plain(name))) return service;
        if (Plain(name).Contains(Plain(service))) return name;
        return service + " – " + name;
    }

    public static string CurrencyOf(SalesSubscription s) => Currencies.CodeOf(s?.Sale?.Currency);

    public static string Money(decimal amount, string code) => $"{amount.ToString("#,0.##", CzechCulture)} {code ?? ""}".Trim();

    public static string AmountText(AppDatabase db, SalesSubscription s) =>
        s == null ? "" : Money(CaseLines.PeriodNet(s), CurrencyOf(s)) + " / " + CaseLines.Frequency(Fin.FrequencyOf(s), ProcessUi.Czech(db, s.Sale));

    public static decimal Monthly(SalesSubscription s)
    {
        if (s == null) return 0m;
        var f = Fin.FrequencyOf(s);
        var per = Fin.PerMonth(f);
        return CaseLines.PeriodNet(s) * (per != 1m ? per : 1m / FinanceLedger.StepMonths(f));
    }

    public static decimal MonthlyIn(SalesSubscription s, string code) => CurrencyOf(s) == code ? Monthly(s) : 0m;

    private sealed class ServiceSummary
    {
        public int Count;
        public decimal Czk;
        public decimal Eur;
    }

    private static Dictionary<Guid, ServiceSummary> ServiceSummaries(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!FinanceQuery.CanSee(db, ctx)) return new Dictionary<Guid, ServiceSummary>();
        var tenant = TenantContext.Current(db, ctx);
        return FinanceQuery.Cached(db, "service-sub-summaries:" + tenant?.Id, () =>
        {
            var map = new Dictionary<Guid, ServiceSummary>();
            foreach (var s in ByChip(Subscriptions(db.SalesSubscriptionSet, db, ctx), ChipActive).ToList())
            {
                if (s.Service == null) continue;
                var sid = s.Service.Id;
                if (!map.TryGetValue(sid, out var sum)) map[sid] = sum = new ServiceSummary();
                sum.Count++;
                sum.Czk += MonthlyIn(s, "CZK");
                sum.Eur += MonthlyIn(s, "EUR");
            }
            return map;
        });
    }

    public static long ServiceActiveCount(AppDatabase db, IBusinessContext<UserProfile> ctx, Service service) =>
        service != null && ServiceSummaries(db, ctx).TryGetValue(service.Id, out var sum) ? sum.Count : 0L;

    public static string ServiceActiveCountText(AppDatabase db, IBusinessContext<UserProfile> ctx, Service service)
    {
        var n = ServiceActiveCount(db, ctx, service);
        return n > 0 ? n.ToString(CultureInfo.InvariantCulture) : "";
    }

    public static decimal ServiceMonthlyIn(AppDatabase db, IBusinessContext<UserProfile> ctx, Service service, string code)
    {
        if (service == null || !ServiceSummaries(db, ctx).TryGetValue(service.Id, out var sum)) return 0m;
        return code == "EUR" ? sum.Eur : code == "CZK" ? sum.Czk : 0m;
    }

    public static string ServiceMonthlyInText(AppDatabase db, IBusinessContext<UserProfile> ctx, Service service, string code)
    {
        var v = ServiceMonthlyIn(db, ctx, service, code);
        return v > 0m ? Money(Math.Round(v, 2), code) : "";
    }

    public static string Subtitle(AppDatabase db, SalesSubscription s) =>
        s == null ? "" : string.Join(" · ", new[] { CompanyOf(s)?.Name, s.Sale?.RunningNumber, StateText(db, s), AmountText(db, s) }.Where(x => !string.IsNullOrWhiteSpace(x)));

    public static string DayOrDash(DateTime? day) => day.HasValue ? Day(day) : "–";

    public static string LastInvoiceText(AppDatabase db, SalesSubscription s)
    {
        if (s == null) return "";
        var cs = ProcessUi.Czech(db, s.Sale);
        var last = (s.InvoiceItems ?? Enumerable.Empty<OutgoingInvoiceItem>()).Where(i => i.Invoice != null && i.Invoice.Status != OutgoingInvoiceStatus.CANCELLED)
            .OrderByDescending(i => i.Invoice.DateCreated).FirstOrDefault();
        if (last == null) return ("None yet");
        var number = string.IsNullOrWhiteSpace(last.Invoice.Number) ? (("draft")) : last.Invoice.Number;
        return number + " · " + last.Invoice.Status?.Name;
    }

    private static readonly CultureInfo CzechCulture = CultureInfo.GetCultureInfo("cs-CZ");

    private static string Day(DateTime? d) => d.HasValue ? d.Value.ToString("d. M. yyyy", CultureInfo.InvariantCulture) : "";

    private static readonly string[] GenericNames =
    {
        "pausal", "mesicni pausal", "ctvrtletni pausal", "pololetni pausal", "rocni pausal",
        "predplatne", "mesicni predplatne", "ctvrtletni predplatne", "pololetni predplatne", "rocni predplatne",
        "poplatek", "mesicni poplatek", "ctvrtletni poplatek", "pololetni poplatek", "rocni poplatek",
        "subscription", "monthly subscription", "quarterly subscription", "yearly subscription", "annual subscription",
        "fee", "monthly fee", "quarterly fee", "yearly fee", "annual fee",
    };

    private static bool IsGeneric(string s) => GenericNames.Contains(Plain(s));

    private static string WithoutGenericTail(string name)
    {
        foreach (var separator in new[] { " – ", " - ", ": " })
        {
            var at = name.LastIndexOf(separator, StringComparison.Ordinal);
            if (at > 0 && IsGeneric(name.Substring(at + separator.Length))) return name.Substring(0, at).Trim();
        }
        return name;
    }

    private static string Plain(string s)
    {
        var chars = (s ?? "").Normalize(NormalizationForm.FormD).Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            .Select(ch => char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ').ToArray();
        return string.Join(" ", new string(chars).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
    }

    private static readonly string[] Months =
    {
        "leden", "ledna", "unor", "unora", "brezen", "brezna", "duben", "dubna", "kveten", "kvetna", "cerven", "cervna", "cervenec", "cervence",
        "srpen", "srpna", "zari", "rijen", "rijna", "listopad", "listopadu", "prosinec", "prosince",
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december",
        "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep", "sept", "oct", "nov", "dec",
        "januar", "februar", "marz", "mai", "juni", "juli", "oktober", "dezember", "q",
    };

    public static string Norm(string s)
    {
        var plain = new string((s ?? "").Normalize(NormalizationForm.FormD).Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        var words = plain.Split(new[] { ' ', '/', '-', '.', ',', '(', ')', ':', '–', '_' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(char.IsLetter).ToArray()))
            .Where(w => w.Length > 0 && !Months.Contains(w));
        return string.Join(" ", words);
    }

    private static string Trim(string s) { var t = (s ?? "").Replace('\n', ' ').Trim(); return t.Length > 80 ? t.Substring(0, 80) + "…" : t; }
}
