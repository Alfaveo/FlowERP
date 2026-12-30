namespace FlowERP;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jetveo.Runtime.Api.Localization;

public static class ReceivablesAdvisor
{
    public sealed class Estimate
    {

        public int Paid;

        public int UsualDays;
        public bool Known => Paid > 0;
    }

    public sealed class Risk
    {
        public OutgoingInvoice Invoice;
        public Company Company;
        public decimal Remaining, InBase;
        public string Currency = "";
        public int DaysOverdue;
        public Estimate Estimate;
        public string Reason = "";
    }

    public static Estimate EstimateOf(AppDatabase db, IBusinessContext<UserProfile> ctx, Company company) =>
        company != null && FinanceDues.Behaviours(db, ctx).TryGetValue(company.Id, out var b) && b.Paid > 0
            && FinancePosition.CustomerDelays(db, Fin.Current(db, ctx)).TryGetValue(company.Id, out var d)
            ? new Estimate { Paid = b.Paid, UsualDays = d.Average }
            : new Estimate();

    private static int DaysAfter(DateTime due) => (int)(Clock.Today - due.Date).TotalDays;

    private static bool LaterThanUsual(DateTime due, Estimate e) => DaysAfter(due) > (e.Known ? e.UsualDays : FinancePosition.NoHistoryDays);

    public static bool IsOn(AppDatabase db, IBusinessContext<UserProfile> ctx) => Advisors.IsOn(Fin.Current(db, ctx), Advisors.Receivables);

    public static List<Risk> Risky(AppDatabase db, IBusinessContext<UserProfile> ctx) =>
        FinanceQuery.Cached(db, "advisor:risky:" + Fin.Current(db, ctx)?.Id, () => !IsOn(db, ctx) ? new List<Risk>() :
            FinanceQuery.Receivables(db, ctx, true)
                .Select(r => (r, Company: FinanceUi.CustomerOf(r.Invoice)))
                .Select(x => (x.r, x.Company, Estimate: EstimateOf(db, ctx, x.Company)))
                .Where(x => LaterThanUsual(x.r.Due, x.Estimate))
                .Select(x => new Risk
                {
                    Invoice = x.r.Invoice, Company = x.Company, Remaining = x.r.Remaining, InBase = x.r.InBase, Currency = x.r.Currency,
                    DaysOverdue = DaysAfter(x.r.Due), Estimate = x.Estimate, Reason = RiskText(DaysAfter(x.r.Due), x.Estimate) + (x.Estimate.Known ? " (" + Basis(x.Estimate) + ")" : ""),
                })
                .OrderByDescending(r => r.InBase).ThenBy(r => r.Invoice.Number).ToList());

    private static Risk RiskOf(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice) =>
        invoice == null ? null : Risky(db, ctx).FirstOrDefault(r => r.Invoice.Id == invoice.Id);

    public static string ExpectedText(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice)
    {
        if (invoice == null || !FinanceQuery.CanSee(db, ctx) || !IsOn(db, ctx)) return "";
        var e = EstimateOf(db, ctx, FinanceUi.CustomerOf(invoice));
        var due = FinanceQuery.DueDayOf(invoice);
        var day = Fin.Date(FinancePosition.ExpectedDay(due, 0)) + ", ";
        return day + (FinanceQuery.IsOverdue(db, invoice) && DaysAfter(due) > 0 ? RiskText(DaysAfter(due), e) : App.Translations.MsgAdvBasisDue);
    }

    public static bool IsRisky(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice) => RiskOf(db, ctx, invoice) != null;

    public static string Basis(Estimate e) =>
        !e.Known ? App.Translations.MsgAdvBasisNone
        : e.Paid == 1 ? App.Translations.MsgAdvBasisOne : string.Format(App.Translations.MsgAdvBasisMany, e.Paid);

    private static string RiskText(int days, Estimate e)
    {
        var text = !e.Known ? string.Format(App.Translations.MsgAdvRiskNoHistory, days)
            : e.UsualDays > 0 ? string.Format(App.Translations.MsgAdvRisk, days, e.UsualDays)
            : string.Format(App.Translations.MsgAdvRiskOnTime, days);
        return days > FinancePosition.RiskOverdueDays ? string.Format(App.Translations.MsgAdvRiskWord, text) : text;
    }

    public static string WhyText(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice) =>
        RiskOf(db, ctx, invoice)?.Reason ?? FinanceDues.BehaviourText(db, ctx, invoice);

    public static string WhoText(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice)
    {
        if (invoice == null || !FinanceQuery.CanSee(db, ctx)) return "";
        var company = FinanceUi.CustomerOf(invoice);
        var contact = company?.Contacts
            .Where(c => c.Status == null || c.Status.Code == ContactPersonStatus.ACTIVE.Code)
            .OrderBy(c => c.Roles.Any(x => x.Code == ContactRole.BILLING.Code || x.Code == ContactRole.ACCOUNTANT.Code) ? 0
                : c.ReceivesCommunicationFor.Any(x => x.Code == BusinessDocumentType.INVOICE.Code) ? 1 : 2)
            .ThenBy(c => string.IsNullOrWhiteSpace(c.Phone) ? 1 : 0)
            .ThenBy(c => c.Name)
            .FirstOrDefault();
        var parts = contact != null
            ? new[] { contact.Name, contact.Phone, contact.Email }
            : new[] { company?.Name, company?.Phone, company?.Email };
        var text = string.Join(", ", parts.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
        var reachable = contact != null ? !string.IsNullOrWhiteSpace(contact.Phone) || !string.IsNullOrWhiteSpace(contact.Email)
            : !string.IsNullOrWhiteSpace(company?.Phone) || !string.IsNullOrWhiteSpace(company?.Email);
        return reachable ? text : string.Format(App.Translations.MsgAdvNoContact, text);
    }

    public static string ReminderText(AppDatabase db, IBusinessContext<UserProfile> ctx, OutgoingInvoice invoice)
    {
        if (invoice == null || !FinanceQuery.CanSee(db, ctx)) return "";
        var tenant = Fin.Current(db, ctx);
        var amounts = FinanceQuery.AmountsOf(db, invoice);
        var days = FinanceDues.DaysOverdue(invoice);
        var language = OrderDocuments.LanguageOf(FinanceUi.CustomerOf(invoice), tenant);
        using var aiScope = AiGateway.Scope(db, tenant);
        using (LocalizationContext.Acquire(language))
        {
            var account = FinanceDues.AccountText(db, invoice);
            var amount = language == FrameworkLanguage.cs ? Fin.Money2(amounts.Remaining, amounts.Currency) : InvoiceDocument.Num(amounts.Remaining) + " " + amounts.Currency;
            var facts = string.Format(App.Translations.MsgDuesReminder, invoice.Number ?? "", Fin.Date(FinanceQuery.DueDayOf(invoice)), days,
                amount, FinanceDues.VariableSymbol(invoice), account.Length == 0 ? App.Translations.MsgDuesNoAccount : account);
            var firm = days > 30;
            var opening = firm ? App.Translations.MsgAdvOpeningFirm : App.Translations.MsgAdvOpening;
            return (IsOn(db, ctx) ? Polished(language, firm, opening) : opening) + " " + facts + " " + App.Translations.MsgAdvClosing;
        }
    }

    public const string Operation = "receivables-reminder";
    private static readonly TimeSpan AskLimit = TimeSpan.FromSeconds(3);
    private static readonly ConcurrentDictionary<string, Lazy<string>> Openings = new ConcurrentDictionary<string, Lazy<string>>();

    private static string Polished(FrameworkLanguage language, bool firm, string template)
    {
        if (!MayAsk()) return template;
        var key = $"{Clock.Today:yyyyMMdd}|{language}|{firm}";
        foreach (var old in Openings.Keys.Where(k => !k.StartsWith(key.Substring(0, 8), StringComparison.Ordinal)).ToList()) Openings.TryRemove(old, out _);
        return Openings.GetOrAdd(key, _ => new Lazy<string>(() => Ask(template), LazyThreadSafetyMode.ExecutionAndPublication)).Value ?? template;
    }

    private static bool MayAsk()
    {
        try
        {
            if (!AiGateway.IsConfigured) return false;
            return !Outbound.TestMode || (Uri.TryCreate(AiGateway.BaseUrl, UriKind.Absolute, out var uri) && uri.IsLoopback);
        }
        catch (Exception) { return false; }
    }

    private static string Ask(string template)
    {
        var cts = new CancellationTokenSource(AskLimit);
        try
        {
            var call = Task.Run(() => AiGateway.Chat(
                "You polish one sentence of a polite payment reminder. Keep its language and meaning, make it natural and courteous. Answer with the sentence only.",
                template, Operation, temperature: 0.3, maxTokens: 200, ct: cts.Token));
            call.ContinueWith(c => { _ = c.Exception; cts.Dispose(); }, TaskScheduler.Default);
            if (!call.Wait(AskLimit)) { try { cts.Cancel(); } catch (ObjectDisposedException) { } return null; }
            var s = (call.Result ?? "").Trim().Trim('"');
            var ok = s.Length > 0 && s.Length <= 240 && !s.Contains('\n') && !s.Any(char.IsDigit) && !s.Contains('@') && !s.Contains("http", StringComparison.OrdinalIgnoreCase);
            if (!ok) App.Log.Info("[Receivables] the gateway's opening sentence was thrown away, the template stays");
            return ok ? s : null;
        }
        catch (Exception ex)
        {
            App.Log.Info($"[Receivables] the gateway failed ({ex.GetBaseException().GetType().Name}), the template stays");
            return null;
        }
    }
}
