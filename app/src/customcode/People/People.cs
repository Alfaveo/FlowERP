namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

public static class People
{
    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx) => Access.Can(ctx, db, Permission.HrView);

    public static bool CanView(AppDatabase db, IBusinessContext<UserProfile> ctx, ITenantOwned record) => CanView(db, ctx) && Scope.CanView(db, ctx, record);

    public static IQueryable<Person> List(IQueryable<Person> set, AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        CanView(db, ctx) ? Scope.Of(db, ctx, set) : set.Where(p => false);

    public static IQueryable<Tenant> RateTenants(IQueryable<Tenant> set, AppDatabase db, IBusinessContext<UserProfile> ctx, PersonRate rate = null)
    {
        var user = TenantContext.UserOf(ctx);
        var tenants = TenantContext.IsTechnical(user)
            ? new[] { TenantContext.Current(db, ctx) }.Where(t => t != null).ToList()
            : TenantContext.ActiveMemberships(db, user).Where(m => m.Tenant != null).Select(m => m.Tenant).ToList();
        var ids = tenants.Where(t => RatesIn(db, ctx, t)).Select(t => t.Id).ToList();
        var stored = rate == null || rate.Id == Guid.Empty ? null
            : db.PersonRateSet.Where(r => r.Id == rate.Id && r.ForTenant != null).Select(r => (Guid?)r.ForTenant.Id).FirstOrDefault();
        if (stored.HasValue)
            ids.Add(stored.Value);
        return set.Where(t => ids.Contains(t.Id));
    }

    public static bool MayRateFor(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant) =>
        tenant == null || RatesIn(db, ctx, tenant);

    private static bool RatesIn(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant)
    {
        if (TenantContext.IsTechnical(TenantContext.UserOf(ctx)) && !TenantContext.Same(tenant, TenantContext.Current(db, ctx)))
            return false;
        return Access.CanIn(ctx, db, Permission.HrView, tenant);
    }

    public static bool RateTenantAllowed(AppDatabase db, IBusinessContext<UserProfile> ctx, PersonRate rate) =>
        rate == null || (MayRateFor(db, ctx, StoredRateTenant(db, rate)) && MayRateFor(db, ctx, rate.ForTenant));

    public static bool MayAddRate(AppDatabase db, IBusinessContext<UserProfile> ctx, Person person, PersonRate rate) =>
        person != null && rate != null && CanView(db, ctx) && Scope.CanSave(db, ctx, Compositions.Stamped(db, ctx, rate)) && MayRateFor(db, ctx, rate.ForTenant);

    private static Tenant StoredRateTenant(AppDatabase db, PersonRate rate)
    {
        var id = rate.Id;
        return id == Guid.Empty ? null : db.PersonRateSet.Where(r => r.Id == id).Select(r => r.ForTenant).FirstOrDefault();
    }

    public static DateTime? NextBirthday(Person p, DateTime? today = null)
    {
        if (p?.BirthDate == null || p.BirthDate.Value.Year < 1900) return null;
        var day = (today ?? Clock.Today).Date;
        var b = p.BirthDate.Value;
        DateTime On(int year) => new DateTime(year, b.Month, Math.Min(b.Day, DateTime.DaysInMonth(year, b.Month)));
        var next = On(day.Year);
        return next < day ? On(day.Year + 1) : next;
    }

    public static int? DaysToBirthday(Person p) => DaysToBirthday(p, null);

    public static int? DaysToBirthday(Person p, DateTime? today) =>
        NextBirthday(p, today) is DateTime d ? (int)(d - (today ?? Clock.Today).Date).TotalDays : (int?)null;

    public static string BirthdayText(Person p)
    {
        var today = Clock.Today;
        var next = NextBirthday(p, today);
        if (next == null) return "";
        var days = (int)(next.Value - today).TotalDays;
        var age = next.Value.Year - p.BirthDate.Value.Year;
        return $"{next.Value:d. M.} – {(days == 0 ? "today" : days == 1 ? "tomorrow" : $"in {days} days")} ({age})";
    }

    public static string SummaryText(Person p) =>
        RateText(p) + (NextBirthday(p) != null ? " · narozeniny " + BirthdayText(p) : "");

    public static string RateText(Person p)
    {
        var today = DateTime.Today;
        var rates = (p?.Rates ?? new List<PersonRate>()).Where(r => r.ValidFrom.Date <= today && (r.ValidTo == null || r.ValidTo.Value.Date >= today))
            .OrderBy(r => r.ForTenant?.Code).ToList();
        string One(PersonRate r) => (r.Percent != 0m ? $"{r.Percent:#,0.##} %" : $"{r.Amount:#,0.##} {r.Currency?.Code}{(r.Monthly ? "/month" : "/h")}")
            + (r.ForTenant != null ? " " + r.ForTenant.Code : "");
        return string.Join(", ", rates.Select(One));
    }

    private static string Digits(string s) => new string((s ?? "").Where(char.IsDigit).ToArray());

    public static string LinkCompany(AppDatabase db, Person p)
    {
        if (p == null || p.Type != PersonType.CONTRACTOR) return null;
        var ico = Digits(p.IdentificationNumber);
        if (ico.Length == 0) return null;
        if (p.Company != null && Digits(p.Company.IdentificationNumber) == ico) return null;
        var companies = Scope.OfTenant(db, p.Tenant, db.CompanySet).ToList().Where(c => Digits(c.IdentificationNumber) == ico).ToList();
        var company = companies.FirstOrDefault(c => c.IsSupplier) ?? companies.FirstOrDefault();
        if (company == null) return $"{p.Name}: no company with IČO {ico} in FlowERP";
        p.Company = company;
        return $"{p.Name} -> {company.Name}";
    }

    public const string SalaryNote = "Z HR (FlowERP > Lidé)";

    public static int SyncSalaries(AppDatabase db, Person p, IBusinessContext<UserProfile> ctx, out int left)
    {
        var skipped = 0;
        bool Mine(Tenant company) => ctx == null || MayRateFor(db, ctx, company ?? p.Tenant);

        var mine = db.FinanceItemSet.Where(i => i.Person == p && i.Scenario == null && (i.Method == FinanceMethod.HIRE || i.Note.StartsWith(SalaryNote))).ToList();
        var wanted = p.Type == PersonType.EMPLOYEE ? (p.Rates ?? new List<PersonRate>()).Where(r => r.Monthly && r.Percent == 0m && r.Amount > 0m).OrderBy(r => r.ValidFrom).ToList() : new List<PersonRate>();
        var written = 0;
        var keep = new HashSet<Guid>();
        foreach (var rate in wanted)
        {
            var from = p.StartDate.HasValue && p.StartDate.Value > rate.ValidFrom ? p.StartDate.Value.Date : rate.ValidFrom.Date;
            DateTime? to = rate.ValidTo?.Date;
            if (p.EndDate.HasValue && (to == null || p.EndDate.Value.Date < to)) to = p.EndDate.Value.Date;
            if (to.HasValue && to < from) continue;
            var tenant = rate.ForTenant ?? p.Tenant;
            if (!Mine(tenant))
            {
                skipped++;
                continue;
            }
            var item = mine.FirstOrDefault(i => !keep.Contains(i.Id) && (i.Tenant?.Id ?? Guid.Empty) == (tenant?.Id ?? Guid.Empty) && Fin.MonthOf(i.ValidFrom) == Fin.MonthOf(from));
            if (item == null)
            {
                item = db.FinanceItemSet.Add(new FinanceItem
                {
                    Tenant = tenant,
                    Person = p,
                    Kind = FinanceEntryKind.COST,
                    Method = FinanceMethod.HIRE,
                    Frequency = BillingFrequency.MONTHLY,
                    Note = "",
                });
                mine.Add(item);
            }
            var name = $"Mzda – {p.Name}" + (wanted.Count > 1 ? $" (od {from:M/yyyy})" : "");
            if (item.Name != name || item.GrossSalary != rate.Amount || item.ValidFrom != from || item.ValidTo != to || item.Currency?.Id != rate.Currency?.Id || item.Method != FinanceMethod.HIRE
                || item.NoContributions != rate.NoContributions || item.EstimateOnly)
            {
                item.Name = name;
                item.GrossSalary = rate.Amount;
                item.NoContributions = rate.NoContributions;
                item.ValidFrom = from;
                item.ValidTo = to;
                item.Currency = rate.Currency;
                item.Method = FinanceMethod.HIRE;
                item.Kind = FinanceEntryKind.COST;
                item.EstimateOnly = false;
                item.Note = SalaryNote + " – changes with the person's rate.";
                written++;
            }
            keep.Add(item.Id);
        }
        foreach (var gone in mine.Where(i => !keep.Contains(i.Id)).ToList())
        {
            if (!Mine(gone.Tenant))
            {
                skipped++;
                continue;
            }
            foreach (var e in db.FinanceEntrySet.Where(x => x.PlanItem == gone).ToList()) e.PlanItem = null;
            db.FinanceItemSet.Delete(gone);
            written++;
        }
        left = skipped;
        return written;
    }

    public static string Sync(AppDatabase db, Tenant tenant, IBusinessContext<UserProfile> ctx) => Sync(db, tenant, ctx, out _);

    public static string Sync(AppDatabase db, Tenant tenant, IBusinessContext<UserProfile> ctx, out int salaries)
    {

        using var origin = Origins.As(Origin.RULE, Origins.PayrollSync);
        var people = Scope.OfTenant(db, tenant, db.PersonSet).ToList();
        var links = people.Select(p => LinkCompany(db, p)).Where(s => s != null).ToList();
        var missing = links.Count(s => s.Contains("no company with IČO"));
        salaries = 0;
        var left = 0;
        foreach (var p in people)
        {
            salaries += SyncSalaries(db, p, ctx, out var foreign);
            left += foreign;
        }
        return $"[People] {tenant?.Code}: {people.Count} person(s), {salaries} salary item(s) written in Finance"
            + (left > 0 ? $"; {left} salary rate(s) or item(s) of another company left as they are (no HR rights there)" : "")
            + (links.Count - missing > 0 ? $"; {links.Count - missing} contractor(s) linked to their company" : "")
            + (missing > 0 ? $"; {missing} contractor(s) with an IČO that no company in FlowERP has" : "");
    }

    public const string NightJob = "people";

    public static string NightSync(AppDatabase db, Tenant company) =>
        Scope.Stamped(company, db.PersonSet).Any() ? Sync(db, company, null) : $"[People] {company.Code}: no people";

    public static string SyncAll(AppDatabase db) =>
        string.Join(" | ", db.TenantSet.ToList().Where(t => Scope.Stamped(t, db.PersonSet).Any()).Select(t => Sync(db, t, null)));

    public const string BirthdayNotificationsJob = "birthday-notifications";

    public static string NightBirthdayNotifications(AppDatabase db, Tenant company) =>
        NotifyBirthdays(db, company, null);

    public static string NotifyBirthdays(AppDatabase db, Tenant company, DateTime? todayOverride)
    {
        if (company == null)
            return "[People] no company";
        var settings = TenantSettings.Of(db, company, warn: false);
        if (settings == null || !settings.BirthdayNotifications)
            return $"[People] {company.Code}: birthday notifications off";

        var today = (todayOverride ?? Clock.Today).Date;
        var active = Scope.OfTenant(db, company, db.PersonSet)
            .Where(p => p.Status == PersonStatus.ACTIVE)
            .ToList()
            .Where(p => !p.EndDate.HasValue || p.EndDate.Value.Date >= today)
            .ToList();

        var wishes = WishToday(db, company, settings, active, today);
        return NotifyTomorrow(db, company, settings, active, today) + wishes;
    }

    private static string WishToday(AppDatabase db, Tenant company, Settings settings, List<Person> active, DateTime today)
    {
        var todayIso = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        int sent = 0, already = 0;
        foreach (var celebrant in active.Where(p => NextBirthday(p, today) == today).OrderBy(p => p.Id))
        {
            var to = CleanEmail(celebrant.Email);
            if (to == null) continue;
            if (AlreadyNotified(db, company, celebrant, todayIso, WishKind).Contains(to))
            {
                already++;
                continue;
            }
            var (subject, html) = WishMail(company, settings, celebrant);
            Mailer.Deliver(Mailer.Compose(db, celebrant, subject, html, to, null, null), "birthday wish " + to);
            RecordBirthdaySent(db, company, celebrant, today, todayIso, new List<string> { to }, wish: true);
            db.SaveChanges();
            sent++;
        }
        return (sent > 0 ? $", {sent} wish(es) sent" : "") + (already > 0 ? $", {already} wish(es) already sent" : "");
    }

    private static string NotifyTomorrow(AppDatabase db, Tenant company, Settings settings, List<Person> active, DateTime today)
    {
        var tomorrow = today.AddDays(1);
        var birthdayIso = tomorrow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var celebrants = active
            .Where(p => NextBirthday(p, today) == tomorrow)
            .OrderBy(p => p.Name ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.Id)
            .ToList();
        if (celebrants.Count == 0)
            return $"[People] {company.Code}: no birthdays tomorrow";

        var totalSent = 0;
        var alreadyDone = 0;
        var noRecipients = 0;
        foreach (var celebrant in celebrants)
        {
            var ownEmail = CleanEmail(celebrant.Email);
            var recipients = active
                .Where(r => r.Id != celebrant.Id)
                .Select(r => CleanEmail(r.Email))
                .Where(e => e != null && !string.Equals(e, ownEmail, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (recipients.Count == 0)
            {
                noRecipients++;
                continue;
            }
            var already = AlreadyNotified(db, company, celebrant, birthdayIso, NoticeKind);
            var pending = recipients.Where(e => !already.Contains(e)).ToList();
            if (pending.Count == 0)
            {
                alreadyDone++;
                continue;
            }

            var (subject, html) = BirthdayMail(company, settings, celebrant, tomorrow);
            var sentNow = new List<string>();
            try
            {
                foreach (var to in pending)
                {
                    var mail = Mailer.Compose(db, celebrant, subject, html, to, null, null);
                    Mailer.Deliver(mail, "birthday " + to);
                    sentNow.Add(to);
                }
            }
            catch (Exception)
            {
                if (sentNow.Count > 0)
                {
                    RecordBirthdaySent(db, company, celebrant, tomorrow, birthdayIso, sentNow);
                    db.SaveChanges();
                }
                throw;
            }

            RecordBirthdaySent(db, company, celebrant, tomorrow, birthdayIso, sentNow);
            db.SaveChanges();
            totalSent += sentNow.Count;
        }

        return $"[People] {company.Code}: {celebrants.Count} birthday(s) tomorrow, {totalSent} mail(s) sent"
            + (alreadyDone > 0 ? $", {alreadyDone} already notified" : "")
            + (noRecipients > 0 ? $", {noRecipients} without recipients" : "");
    }

    private static string CleanEmail(string raw)
    {
        var s = (raw ?? "").Trim();
        var at = s.IndexOf('@');
        if (s.Length < 3 || at <= 0 || at >= s.Length - 1) return null;
        if (s.IndexOfAny(new[] { '\r', '\n', ' ', '\t', ',', ';' }) >= 0) return null;
        return s;
    }

    private static string SanitizeLine(string s) =>
        (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();

    private const string NoticeKind = "notice";
    private const string WishKind = "wish";

    private static HashSet<string> AlreadyNotified(AppDatabase db, Tenant company, Person celebrant, string birthdayIso, string kind)
    {
        var sent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var id = celebrant.Id.ToString();
        var entries = db.JournalEntrySet
            .Where(e => e.Tenant == company && e.Action == Journal.PeopleBirthday && e.EntityType == nameof(Person) && e.EntityId == id)
            .Select(e => e.Inputs)
            .ToList();
        foreach (var raw in entries)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (!doc.RootElement.TryGetProperty("birthday", out var day) || day.GetString() != birthdayIso) continue;
                var entryKind = doc.RootElement.TryGetProperty("kind", out var k) ? k.GetString() : NoticeKind;
                if (entryKind != kind) continue;
                if (!doc.RootElement.TryGetProperty("sent", out var list) || list.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in list.EnumerateArray())
                {
                    var addr = item.GetString();
                    if (!string.IsNullOrWhiteSpace(addr)) sent.Add(addr.Trim());
                }
            }
            catch (Exception) { }
        }
        return sent;
    }

    private static (string Subject, string Html) BirthdayMail(Tenant company, Settings settings, Person celebrant, DateTime birthday)
    {
        var cs = Languages.IsCzech(company?.DefaultLanguage);
        var name = SanitizeLine(celebrant?.Name);
        var companyName = SanitizeLine(!string.IsNullOrWhiteSpace(settings?.Name) ? settings.Name : company?.Name);
        var dateText = (birthday.ToString("MMMM d", CultureInfo.InvariantCulture));
        var subject = ($"{name}'s birthday is tomorrow");
        var greeting = ("Hi,");
        var bodyLine = ($"<strong>{MailText.Enc(name)}</strong> has a birthday tomorrow ({MailText.Enc(dateText)}).");
        var footer = companyName.Length > 0
            ? $"<p style=\"color:#6b7280;font-size:13px\">{MailText.Enc(companyName)}</p>"
            : "";
        var html = "<div style=\"font-family:Arial,sans-serif;font-size:14px;line-height:1.5;color:#111827\">"
            + $"<p>{greeting}</p>"
            + $"<p>{bodyLine}</p>"
            + footer
            + "</div>";
        return (subject, html);
    }

    private static (string Subject, string Html) WishMail(Tenant company, Settings settings, Person celebrant)
    {
        var cs = Languages.IsCzech(company?.DefaultLanguage);
        var name = SanitizeLine(celebrant?.Name);
        var companyName = SanitizeLine(!string.IsNullOrWhiteSpace(settings?.Name) ? settings.Name : company?.Name);
        var subject = ($"Happy birthday, {name}!");
        var body = ("<p>Hi,</p><p>happy birthday! We wish you good health, joy and success.</p>"
              + $"<p>{(companyName.Length > 0 ? "Your colleagues at " + MailText.Enc(companyName) : "Your colleagues")}</p>");
        return (subject, "<div style=\"font-family:Arial,sans-serif;font-size:14px;line-height:1.5;color:#111827\">" + body + "</div>");
    }

    private static void RecordBirthdaySent(AppDatabase db, Tenant company, Person celebrant, DateTime birthday, string birthdayIso, List<string> sentNow, bool wish = false)
    {
        var cs = Languages.IsCzech(company?.DefaultLanguage);
        var dateText = (birthday.ToString("MMMM d", CultureInfo.InvariantCulture));
        var label = !string.IsNullOrWhiteSpace(celebrant.Name) ? celebrant.Name : (celebrant.Email ?? celebrant.Id.ToString());
        Journal.Append(db, company, Journal.PeopleBirthday, new JournalEntry
        {
            Origin = Origin.RULE,
            Actor = JournalUi.ActorScheduler,
            Area = Area.NONE,
            EntityType = nameof(Person),
            EntityId = celebrant.Id.ToString(),
            RecordLabel = label,
            RecordCount = sentNow.Count,
            Inputs = JsonSerializer.Serialize(new { birthday = birthdayIso, kind = wish ? WishKind : NoticeKind, sent = sentNow }),
            Reason = wish
                ? (($"Sent the birthday wish ({dateText})."))
                : ($"Sent tomorrow's birthday notification ({dateText}) to {sentNow.Count} teammate(s)."),
            Reversible = false,
            Correction = App.Translations.MsgJournalCorrectionBirthday,
        });
    }
}
