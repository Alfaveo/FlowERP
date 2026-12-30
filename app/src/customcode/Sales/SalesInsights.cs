namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using Jetveo.Runtime.Api.Data;

public sealed class SalesInsights
{
    public sealed class Decision
    {
        public Guid Id;
        public string Number, Customer, Status;
        public DateTime At;
        public int? Days;
    }
    public sealed class Campaign
    {
        public Guid Id;
        public string Name;
        public int Count, Sent;
        public decimal? Current, Prior, Open;
        public decimal? Change => Current - Prior;
    }

    private SalesOverview.Report report;
    public string Verdict = "", Drivers = "", Mix = "", OfferSummary = "", Cycle = "", CampaignSummary = "";
    public decimal? ChangePercent, TopShare, WinRate, MedianDays;
    public int Now, Before, MissingHistory, Timed, Assigned;
    public readonly Dictionary<Guid, Decision> Results = new();
    public readonly Dictionary<Guid, Campaign> Campaigns = new();
    private readonly List<Guid> absent = new();
    public int Absent => absent.Count;
    public int Won => Results.Values.Count(d => d.Status == SalesOfferStatus.CONFIRMED.Code);
    public int Lost => Results.Values.Count(d => d.Status == SalesOfferStatus.DECLINED.Code);
    public int Expired => Results.Count - Won - Lost;
    public bool HasOutcomes => Results.Count + MissingHistory > 0;
    public string AbsentLabel => string.Format(App.Translations.SovAbsent, Absent);
    public string OutcomeLabel => Results.Count == 0 ? App.Translations.SovUndatedOffers : string.Format(App.Translations.SovWin, Percent(WinRate), Won, Results.Count);
    public string Duration(Guid id) => Results[id].Days?.ToString() ?? "–";
    public string Outcome(Guid id) => SalesOfferStatus.AllEntries.First(s => s.Code == Results[id].Status).Name;
    private static string Percent(decimal? value) => value.HasValue ? value.Value.ToString("0.#") + " %" : "–";

    internal static SalesInsights Build(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, SalesOverview.Report r)
    {
        var facts = new SalesInsights { report = r };
        facts.Compare();
        facts.Decisions(db, ctx, tenant);
        facts.ByCampaign(db, ctx);
        return facts;
    }

    private void Compare()
    {
        var r = report;
        var current = r.Orders.Values.Where(a => a.Date >= r.Start).ToList();
        Now = current.Count;
        Before = r.Orders.Count - Now;
        var buyers = current.Select(a => a.Customer).ToHashSet();
        absent.AddRange(r.Customers.Values.Where(c => !buyers.Contains(c.Id))
            .OrderByDescending(c => r.Compare ? c.Before : null).ThenBy(c => c.Name).Select(c => c.Id));
        if (r.Orders.Count == 0) return;
        if (!r.Compare)
        {
            Verdict = string.Format(App.Translations.SovCounts, r.Days, Now, Before);
            return;
        }
        if (r.Prior > 0m) ChangePercent = Math.Round(100m * r.Change.Value / r.Prior.Value, 1);
        var move = r.Change == 0m ? App.Translations.SovFlat :
            string.Format(r.Change < 0m ? App.Translations.SovDown : App.Translations.SovUp, r.Money(Math.Abs(r.Change.Value)))
            + (ChangePercent.HasValue ? " (" + Percent(Math.Abs(ChangePercent.Value)) + ")" : "");
        Verdict = string.Format(App.Translations.SovVerdict, r.Days, move, Before, Now);
        var growth = r.Customers.Values.Where(c => c.Change > 0).OrderByDescending(c => c.Change).ThenBy(c => c.Name).FirstOrDefault();
        var drivers = new[] { r.Decline, growth }.Where(c => c != null).Select(c => c.Name + " " + r.Delta(c.Change));
        Drivers = string.Join(" · ", drivers);
        if (r.Current > 0 && current.All(a => a.Base >= 0))
        {
            var top = r.Customers.Values.OrderByDescending(c => c.Now).ThenBy(c => c.Name).First();
            TopShare = Math.Round(100m * top.Now.Value / r.Current.Value, 1);
            Mix = string.Format(App.Translations.SovMix, buyers.Count, top.Name, Percent(TopShare));
        }
    }

    private void Decisions(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        var end = report.Today;
        var start = end.AddDays(-90);
        var changes = JournalAccess.Of(db, ctx, db.JournalEntrySet)
            .Where(e => e.EntityType == nameof(SalesOffer) && e.Action == Journal.State);
        var outcomes = changes.Where(e => e.ToState == SalesOfferStatus.CONFIRMED.Code
            || e.ToState == SalesOfferStatus.DECLINED.Code || e.ToState == SalesOfferStatus.EXPIRED.Code);
        var entries = outcomes.Where(e => e.At >= start && e.At < end)
            .Select(e => new { e.EntityId, e.At, e.FromState, e.ToState }).ToList();
        var last = entries.Where(e => Guid.TryParse(e.EntityId, out _)).GroupBy(e => Guid.Parse(e.EntityId))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.At).First());
        var ids = last.Keys.ToList();
        var own = Scope.Of(db, ctx, db.SalesOfferSet).Where(o => o.Sale != null && o.Sale.Tenant == tenant);

        var final = own.Where(o => o.Status == SalesOfferStatus.CONFIRMED || o.Status == SalesOfferStatus.DECLINED
            || o.Status == SalesOfferStatus.EXPIRED).Select(o => new { o.Id, o.Status }).ToList();
        var dated = outcomes.Select(e => new { e.EntityId, e.ToState }).Distinct().ToList()
            .Select(e => (e.EntityId, e.ToState)).ToHashSet();
        MissingHistory = final.Count(o => !dated.Contains((o.Id.ToString(), o.Status.Code)));
        if (ids.Count == 0 && MissingHistory == 0) return;
        var keys = last.Values.Select(e => e.EntityId).ToList();
        var history = changes.Where(e => keys.Contains(e.EntityId) && e.At < end)
            .Select(e => new { e.EntityId, e.At, e.ToState }).ToList().ToLookup(e => e.EntityId);
        foreach (var o in own.Where(o => ids.Contains(o.Id)).Select(o => new { o.Id, o.Number, Customer = o.Sale.Customer.Company.Name }).ToList())
        {

            var decision = last[o.Id];
            var prior = history[decision.EntityId].Where(e => e.At < decision.At).OrderByDescending(e => e.At).FirstOrDefault();
            var timed = decision.FromState == SalesOfferStatus.SENT.Code && prior?.ToState == SalesOfferStatus.SENT.Code
                && decision.ToState != SalesOfferStatus.EXPIRED.Code;
            Results[o.Id] = new Decision { Id = o.Id, Number = o.Number, Customer = o.Customer, Status = decision.ToState,
                At = decision.At, Days = timed ? (decision.At.Date - prior.At.Date).Days : null };
        }
        if (Results.Count > 0) WinRate = Math.Round(100m * Won / Results.Count, 1);
        var times = Results.Values.Where(d => d.Days.HasValue).Select(d => d.Days.Value).OrderBy(d => d).ToList();
        Timed = times.Count;
        if (Timed > 0) MedianDays = (times[(Timed - 1) / 2] + times[Timed / 2]) / 2m;
        OfferSummary = string.Format(App.Translations.SovResults, SalesOverview.Day(start), SalesOverview.Day(end.AddDays(-1)),
            Won, Lost, Expired, Percent(WinRate));
        if (Timed > 0) Cycle = string.Format(App.Translations.SovCycle, MedianDays.Value.ToString("0.#"), Timed);
        if (MissingHistory > 0) Cycle = (Cycle + " " + string.Format(App.Translations.SovSkipped, MissingHistory)).Trim();
    }

    public static IQueryable<Purpose> CampaignOptions(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        var scoped = Scope.Of(db, ctx, db.PurposeSet);
        if (!PurposesUi.CanSee(db, ctx) || !SalesOverview.CanSee(db, ctx) || sale == null
            || sale.Purpose != null && sale.Purpose.Kind != PurposeKind.CAMPAIGN) return scoped.Where(p => false);
        var selected = sale.Purpose?.Id ?? Guid.Empty;
        return scoped.Where(p => p.Kind == PurposeKind.CAMPAIGN && (p.Active || p.Id == selected)).OrderBy(p => p.Name);
    }

    private void ByCampaign(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (!PurposesUi.CanSee(db, ctx)) return;
        var r = report;
        var ids = r.Orders.Values.Concat(r.Offers.Values).Where(a => a.Purpose.HasValue).Select(a => a.Purpose.Value).Distinct().ToList();
        if (ids.Count == 0) return;

        var orders = r.Orders.Values.ToLookup(a => a.Purpose);
        var offers = r.Offers.Values.ToLookup(a => a.Purpose);
        foreach (var p in Scope.Of(db, ctx, db.PurposeSet).Where(p => p.Kind == PurposeKind.CAMPAIGN && ids.Contains(p.Id)).ToList())
        {
            var now = orders[p.Id].Where(a => a.Date >= r.Start).ToList();
            Assigned += now.Count;
            Campaigns[p.Id] = new Campaign { Id = p.Id, Name = p.Name, Count = now.Count, Current = SalesOverview.Sum(now),
                Prior = SalesOverview.Sum(orders[p.Id].Where(a => a.Date < r.Start)), Sent = offers[p.Id].Count(), Open = SalesOverview.Sum(offers[p.Id]) };
        }
        CampaignSummary = string.Format(App.Translations.SovAssigned, Assigned, Now, r.Days);
    }

    public IQueryable<SalesOffer> Closed(AppDatabase db, IBusinessContext<UserProfile> ctx, string view)
    {
        var ids = Results.Keys.ToList();
        if (view != "decisions" || ids.Count == 0) return Array.Empty<SalesOffer>().AsQueryable();
        return Scope.Of(db, ctx, db.SalesOfferSet).Where(o => ids.Contains(o.Id)).ToList()
            .OrderByDescending(o => Results[o.Id].At).AsQueryable();
    }
    public IQueryable<Purpose> Groups(AppDatabase db, IBusinessContext<UserProfile> ctx, string view)
    {
        if (view != "campaigns" || Campaigns.Count == 0) return Array.Empty<Purpose>().AsQueryable();
        var ids = Campaigns.Keys.ToList();
        return Scope.Of(db, ctx, db.PurposeSet).Where(p => ids.Contains(p.Id)).OrderBy(p => p.Name).ToList().AsQueryable();
    }
    public bool InCampaign(Guid? purpose, string filter) => Guid.TryParse(filter, out var id) && Campaigns.ContainsKey(id) && purpose == id;
    public string CampaignTitle(string filter) => Guid.TryParse(filter, out var id) && Campaigns.TryGetValue(id, out var c)
        ? c.Name : App.Translations.SovCampaignMissing;
    public bool IsAbsent(Guid id) => absent.Contains(id);

    public bool CanExplain(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (report == null || !report.Advice || !report.Compare || !SalesOverview.CanSee(db, ctx)) return false;
        using var scope = AiGateway.Scope(db, ctx);
        return AdvisorComment.MayAsk();
    }

    public string Explanation(AppDatabase db, IBusinessContext<UserProfile> ctx, string view)
    {
        if (view != "advice" || !CanExplain(db, ctx)) return "";
        var tenant = TenantContext.Current(db, ctx);
        using var scope = AiGateway.Scope(db, tenant);
        var facts = new Dictionary<string, object> {
            ["language"] = Languages.Code(tenant.DefaultLanguage, "cs"),
            ["daysPerPeriod"] = report.Days, ["currency"] = report.Currency,
            ["ordersNow"] = Now, ["ordersBefore"] = Before, ["netNow"] = report.Current, ["netBefore"] = report.Prior,
            ["changePercent"] = ChangePercent, ["buyersWithoutRepeat"] = Absent,
            ["topBuyerPercent"] = TopShare, ["openOffers"] = report.Offers.Count,
            ["accepted90Days"] = Won, ["decided90Days"] = Results.Count
        };
        const string prompt = "Suggest one concrete sales check from the aggregate facts, in the requested language. "
            + "Compare one-off order count and value, not revenue. Do not infer causes, churn or future sales. "
            + "Use no numbers, links, addresses or names. Return JSON {\"sentences\":[\"...\"]}.";
        var text = AdvisorComment.CachedWhy(tenant, "sales-overview", report.Days.ToString(), prompt, facts);
        return string.IsNullOrWhiteSpace(text) || text.Any(char.IsDigit) ? App.Translations.SovNoAi : text;
    }

    public object Summary(string url) => new {
        Verdict, Drivers, CurrentOrderCount = Now, PreviousOrderCount = Before, ChangePercent, TopCustomerPercent = TopShare,
        CustomersWithoutRepeat = Absent, WithoutRepeatUrl = url + "&View=absent",
        OfferDecisions = new { From = report.Today.AddDays(-90), Through = report.Today.AddDays(-1), Won, Lost, Expired,
            Total = Results.Count, WinRate, MedianReplyDays = MedianDays, RepliesWithSendDate = Timed,
            MissingHistoryAllTime = MissingHistory, Url = url + "&View=decisions" },
        CampaignAssignments = Campaigns.Count == 0 ? null : new { Assigned, Total = Now, Basis = "Sale.Purpose, not acquisition attribution",
            Rows = Campaigns.Values.OrderBy(c => c.Name).Take(30).Select(c => new { c.Name, c.Count, c.Current, c.Prior, c.Change,
                c.Sent, OpenOfferNet = c.Open, Url = url + "&View=campaign&Campaign=" + c.Id }) }
    };
}
