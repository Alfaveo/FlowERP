namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

public static class StepRunner
{

    public enum Kind { Completed, Waiting, Skipped, RetryLater, Failed, Unsure }

    public sealed class Result
    {
        public Kind Kind;
        public string Message;
        public ActivityOutcome Outcome;
        public bool Confirmed;
        public static Result Done(string message, ActivityOutcome outcome = null, bool confirmed = false) => new Result { Kind = Kind.Completed, Message = message, Outcome = outcome, Confirmed = confirmed };
        public static Result Wait(string message) => new Result { Kind = Kind.Waiting, Message = message };
        public static Result Skip(string message) => new Result { Kind = Kind.Skipped, Message = message };
        public static Result Retry(string message) => new Result { Kind = Kind.RetryLater, Message = message };
        public static Result Fail(string message) => new Result { Kind = Kind.Failed, Message = message };
        public static Result Unsure(string message) => new Result { Kind = Kind.Unsure, Message = message };
    }

    public static Result Run(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, bool confirmed)
    {
        var template = activity?.Template;
        if (!EngineQueue.IsStep(template))
            return Result.Skip("Not an engine step.");

        if (!ActivityEngine.OwnTemplate(db, activity))
            return Result.Fail(App.Translations.MsgActivityStepForeignTemplate);
        var error = ConfigurationError(template, Scope.TenantOf(db, activity), db);
        if (error != null)
            return Result.Fail(error);
        switch (template.StepOperation.Code)
        {
            case nameof(StepOperation.PROCESS_ACTION): return RunAction(db, ctx, activity, template, confirmed);
            case nameof(StepOperation.API_CALL): return RunApi(db, ctx, activity, template, confirmed);
            case nameof(StepOperation.AI_WRITE):
            case nameof(StepOperation.AI_ASSESSMENT): return RunAi(db, activity, template, confirmed);
            default: return Result.Fail($"Unknown step operation {template.StepOperation.Code}.");
        }
    }

    public static string ConfigurationError(DefaultActivity template, Tenant runsIn = null, AppDatabase db = null)
    {
        var op = template?.StepOperation?.Code ?? StepOperation.NONE.Code;
        if (op == StepOperation.PROCESS_ACTION.Code && (template.Action == null || template.Action.Code == ProcessAction.NONE.Code))
            return string.Format(App.Translations.MsgActivityStepNeedsAction, template.Name);
        if (op == StepOperation.API_CALL.Code)
        {
            var url = (template.ApiUrl ?? "").Trim();
            if (url.Length == 0) return string.Format(App.Translations.MsgActivityStepNeedsApiUrl, template.Name);
            if (!KnownApi(url)) return string.Format(App.Translations.MsgActivityStepApiUrlUnknown, template.Name, url);
            if (!OutboundUrls.Allowed(url, runsIn ?? template.Process?.Tenant, db)) return string.Format(App.Translations.MsgActivityStepApiHostNotAllowed, template.Name, url);
        }
        if ((op == StepOperation.AI_WRITE.Code || op == StepOperation.AI_ASSESSMENT.Code) && string.IsNullOrWhiteSpace(template.Prompt))
            return string.Format(App.Translations.MsgActivityStepNeedsPrompt, template.Name);
        return null;
    }

    public static bool KnownApi(string url)
    {
        url = (url ?? "").Trim();
        return url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || string.Equals(url, "crm://sale.push", StringComparison.OrdinalIgnoreCase) || string.Equals(url, "makej://sale.send", StringComparison.OrdinalIgnoreCase);
    }

    private static Result RunAction(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, DefaultActivity template, bool confirmed)
    {

        var sale = ProcessActions.IsPay(template.Action) ? null : SaleOf(db, activity);
        var purchase = sale == null ? PurchaseOf(db, activity) : null;
        if (sale == null && purchase == null)
            return Result.Fail("The step hangs on no business case or purchase.");
        var action = template.Action;
        var why = sale != null ? ProcessActions.WhyNot(db, sale, action) : ProcessActions.WhyNot(db, purchase, action);
        if (EngineQueue.WaitsForConfirmation(template) && !confirmed)
            return Result.Wait(ProcessActions.IsPay(action) && purchase != null && why == null ? PayWaiting(db, purchase)
                : $"{action.Name}: " + (ProcessActions.IsPay(action) ? "the step " + PurchaseCases.WaitsForPerson + " - " : "")
                + (why == null ? "ready - confirm the step to run it." : "cannot run now - " + why + "."));
        if (why != null)
            return Result.Skip($"{action.Name} not run: {why}.");

        if (EngineQueue.SendsOut(template))
            EngineQueue.MarkSending(db, activity, sale?.Customer?.Company?.Name ?? sale?.RunningNumber ?? "");
        var message = sale != null ? ProcessActions.Run(db, ctx, sale, action) : ProcessActions.Run(db, ctx, purchase, action);
        return Result.Done(message, ActivityOutcome.DONE, confirmed);
    }

    public static string PayWaiting(AppDatabase db, Purchase purchase) =>
        $"Confirm to pay {ProcessActions.ToPayText(db, purchase)}. The step {PurchaseCases.WaitsForPerson}.";

    private static readonly HttpClient Http = new HttpClient(Outbound.Guard("the API step", new HttpClientHandler { AllowAutoRedirect = false })) { Timeout = TimeSpan.FromSeconds(30) };

    private static Result RunApi(AppDatabase db, IBusinessContext<UserProfile> ctx, Activity activity, DefaultActivity template, bool confirmed)
    {
        var url = template.ApiUrl.Trim();
        var sale = SaleOf(db, activity);
        if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            var body = CaseEvidence.Json(db, activity);
            if (template.Confirm && !confirmed)
                return Result.Wait($"Will post the case ({body.Length} characters of JSON) to {url} - confirm the step to send it.");
            var content = new WrittenContent(body);
            try
            {

                OutboundUrls.RequireTestMode(url, "the API step");

                EngineQueue.MarkSending(db, activity, HostOf(url));
                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
                request.Headers.TryAddWithoutValidation("X-FlowERP-Event", template.TriggerEvent ?? "");
                request.Headers.TryAddWithoutValidation("X-FlowERP-Activity", activity.Id.ToString());
                using var response = Http.SendAsync(request).GetAwaiter().GetResult();

                string text;
                try { text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult(); }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is System.IO.IOException) { text = ""; }
                var status = (int)response.StatusCode;

                App.Log.Info($"[Engine] POST {url} -> {status}: {Snippet(text)}");
                var said = PartnerHttp.MessageOf(text);
                if (status >= 200 && status < 300)
                    return Result.Done($"POST {url} -> {status}.{(said.Length > 0 ? " " + said : "")}", ActivityOutcome.DONE, confirmed);

                if (status == 429 || status == 503 || status == 408)
                    return Result.Retry($"POST {url} -> {status}: {PartnerHttp.Plain(status, text)}");

                if (status >= 500)
                    return Result.Unsure($"POST {url} -> {status}: {PartnerHttp.Plain(status, text)}");
                return Result.Fail($"POST {url} -> {status}: {PartnerHttp.Plain(status, text)}");
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {

                var failure = $"POST {url}: {PartnerHttp.Failure(ex, "the API step")}";
                return content.Written ? Result.Unsure(failure) : Result.Retry(failure);
            }
        }
        if (sale == null)
            return Result.Fail($"{url} needs a business case.");
        if (template.Confirm && !confirmed)
            return Result.Wait($"Will run {url} for case {sale.RunningNumber} - confirm the step.");
        try
        {

            if (string.Equals(url, "crm://sale.push", StringComparison.OrdinalIgnoreCase))
            {
                EngineQueue.MarkSending(db, activity, "Closeveo");
                return Result.Done("Closeveo: " + CrmPush.Push(db, "sale", sale.Id), ActivityOutcome.DONE, confirmed);
            }
            if (string.Equals(url, "makej://sale.send", StringComparison.OrdinalIgnoreCase))
            {
                EngineQueue.MarkSending(db, activity, "Makej");
                return Result.Done("Makej: " + PartnerEvents.SendSale(db, ctx, sale), ActivityOutcome.DONE, confirmed);
            }
        }
        catch (BusinessException ex)
        {
            return Result.Fail(ex.Message);
        }
        catch (Exception ex)
        {
            return Result.Retry(PartnerHttp.Failure(ex.InnerException ?? ex, "the API step " + url));
        }
        return Result.Fail($"Unknown API url {url}.");
    }

    private sealed class WrittenContent : StringContent
    {
        public bool Written;

        public WrittenContent(string body) : base(body, Encoding.UTF8, "application/json") { }

        protected override Task SerializeToStreamAsync(System.IO.Stream stream, System.Net.TransportContext context)
        {
            Written = true;
            return base.SerializeToStreamAsync(stream, context);
        }

        protected override Task SerializeToStreamAsync(System.IO.Stream stream, System.Net.TransportContext context, System.Threading.CancellationToken cancellationToken)
        {
            Written = true;
            return base.SerializeToStreamAsync(stream, context, cancellationToken);
        }

        protected override void SerializeToStream(System.IO.Stream stream, System.Net.TransportContext context, System.Threading.CancellationToken cancellationToken)
        {
            Written = true;
            base.SerializeToStream(stream, context, cancellationToken);
        }
    }

    private static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host) ? uri.Host : url;

    private static Result RunAi(AppDatabase db, Activity activity, DefaultActivity template, bool confirmed)
    {

        if (confirmed && !string.IsNullOrWhiteSpace(activity.ActivitySummary))
            return Result.Done(activity.ActivitySummary, ActivityOutcome.DONE, true);
        using var aiScope = AiGateway.Scope(db, activity.Tenant);
        if (!AiGateway.IsConfigured)
            return Result.Skip("The AI gateway is not configured in Settings > Connections - the AI step was skipped.");
        var assessment = template.StepOperation.Code == StepOperation.AI_ASSESSMENT.Code;
        var language = LanguageOf(db, activity);
        var system = assessment
            ? $"You review a business case in the ERP of a small company for a person who decides. Answer ONLY a JSON object: {{\"ok\": true|false, \"findings\": [\"short finding\", ...], \"summary\": \"one or two sentences\"}}. ok is false when something needs the person's attention. Write the texts in {language}. Never invent data that is not in the case."
            : $"You write for the people of a small company, from the data of a business case in their ERP. Write in {language}, plainly and briefly, as markdown. Never invent data that is not in the case; say what is missing.";
        var user = template.Prompt.Trim() + "\n\n---\n" + CaseEvidence.Text(db, activity);
        string answer;
        try
        {
            answer = AiGateway.Chat(system, user, "process-" + (assessment ? "assessment" : "write"), template.AiModel, json: assessment);
        }
        catch (AiGatewayException ex)
        {
            return ex.Kind == AiGatewayErrorKind.RateLimit || ex.Kind == AiGatewayErrorKind.Timeout || ex.Kind == AiGatewayErrorKind.Network
                || ex.Kind == AiGatewayErrorKind.Server || ex.Kind == AiGatewayErrorKind.Empty || ex.Kind == AiGatewayErrorKind.Truncated
                ? Result.Retry(ex.Message) : Result.Fail(ex.Message);
        }
        if (!assessment)
            return template.Confirm ? Result.Wait(answer.Trim()) : Result.Done(answer.Trim(), ActivityOutcome.DONE);
        try
        {
            using var doc = JsonDocument.Parse(AiGateway.StripFence(answer));
            var root = doc.RootElement;
            var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            var findings = root.TryGetProperty("findings", out var f) && f.ValueKind == JsonValueKind.Array
                ? f.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList()
                : new List<string>();
            var summary = root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : "";
            var text = (summary ?? "").Trim() + (findings.Count > 0 ? "\n\n" + string.Join("\n", findings.Select(x => "- " + x.Trim())) : "");
            if (template.Confirm)
                return Result.Wait(text);
            return Result.Done(text.Trim(), ok ? ActivityOutcome.DONE : ActivityOutcome.DECLINED);
        }
        catch (JsonException)
        {
            return Result.Retry("The assessment was not the JSON asked for: " + Snippet(answer));
        }
    }

    private static string LanguageOf(AppDatabase db, Activity activity)
    {
        var tenant = SaleOf(db, activity)?.Tenant ?? PurchaseOf(db, activity)?.Tenant ?? activity.Tenant;
        var code = Languages.Code(tenant?.DefaultLanguage);
        return code switch { "cs" => "Czech", "de" => "German", "en" => "English", _ => code };
    }

    public static Sale SaleOf(AppDatabase db, Activity activity)
    {
        var sale = activity?.Sale ?? activity?.SalesOrder?.Sale ?? activity?.SalesOffer?.Sale ?? activity?.SalesSubscription?.Sale
            ?? activity?.OutgoingInvoice?.SaleInvoiceBridges?.Select(b => b.Sale).FirstOrDefault(s => s != null) ?? activity?.IncomingInvoice?.Sale;
        return sale != null && Scope.MayReference(db, sale, Scope.TenantOf(db, activity)) ? sale : null;
    }

    public static Purchase PurchaseOf(AppDatabase db, Activity activity)
    {
        var purchase = activity?.Purchase ?? activity?.IncomingInvoice?.Purchase;
        return purchase != null && Scope.MayReference(db, purchase, Scope.TenantOf(db, activity)) ? purchase : null;
    }

    private static string Snippet(string text)
    {
        text = (text ?? "").Replace("\r", "").Replace("\n", " ").Trim();
        return text.Length > 300 ? text.Substring(0, 300) + "…" : text;
    }
}

public static class CaseEvidence
{
    private static string Money(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static List<T> Own<T>(AppDatabase db, Activity activity, IEnumerable<T> records) where T : class
    {
        var company = Scope.TenantOf(db, activity);
        return (records ?? Enumerable.Empty<T>()).Where(r => r != null && Scope.MayReference(db, r, company)).Distinct().ToList();
    }

    public static string Text(AppDatabase db, Activity activity)
    {
        var sb = new StringBuilder();
        var sale = StepRunner.SaleOf(db, activity);
        var purchase = sale == null ? StepRunner.PurchaseOf(db, activity) : null;
        if (sale != null)
        {
            var company = sale.Customer?.Company;
            sb.AppendLine($"Business case {sale.RunningNumber} \"{sale.Name}\", customer {company?.Name} (ID {company?.IdentificationNumber}, VAT {company?.VATIdentificationNumber}), currency {sale.Currency?.Code}.");
            sb.AppendLine($"Process: {ProcessQuery.Of(db, sale)?.Name ?? "-"}; state: {ProcessQuery.Label(db, sale)}; created {sale.DateCreated:yyyy-MM-dd}.");
            sb.AppendLine("Lines:");
            foreach (var line in Own(db, activity, sale.Orders).Where(o => o.Status != SalesOrderStatus.CANCELLED && o.Status != SalesOrderStatus.DECLINED).SelectMany(o => o.Items))
                sb.AppendLine($"- {line.Name}: {Money(line.Quantity)} {line.UnitOfMeasure?.Symbol} x {Money(line.UnitPrice)}{(line.DiscountPercent != 0 ? $", discount {Money(line.DiscountPercent)} %" : "")} = {Money(CaseLines.Net(line))}"
                    + (line.Service != null ? $" [service {line.Service.Code} {line.Service.Name}]" : " [free text]")
                    + (line.OutgoingInvoiceItem != null ? $" (invoiced {Own(db, activity, new[] { line.OutgoingInvoiceItem.Invoice }).FirstOrDefault()?.Number})" : " (not invoiced)"));
            var invoices = Own(db, activity, sale.SaleInvoiceBridges.Select(b => b.OutgoingInvoice));
            if (invoices.Any())
            {
                sb.AppendLine("Invoices:");
                foreach (var i in invoices)
                    sb.AppendLine($"- {i.Number} {i.Status?.Code}: {Money(i.Items.Sum(x => x.Quantity * x.UnitPrice * (100m - x.DiscountPercent) / 100m))}, due {i.DueDate:yyyy-MM-dd}");
            }
            var costs = Own(db, activity, sale.Orders).SelectMany(o => o.Costs).ToList();
            if (costs.Any())
            {
                sb.AppendLine("Costs:");
                foreach (var c in costs)
                    sb.AppendLine($"- {c.Name}: {Money(c.Quantity)} x {Money(c.UnitCost)}");
            }
            Activities(db, sb, db.ActivitySet.Where(a => a.Sale == sale).ToList(), activity);
        }
        else if (purchase != null)
        {
            sb.AppendLine($"Purchase {purchase.RunningNumber} \"{purchase.Name}\", supplier {purchase.Supplier?.Company?.Name}, currency {purchase.Currency?.Code}, state {ProcessQuery.Label(db, purchase)}.");
            sb.AppendLine("Lines:");
            foreach (var line in Own(db, activity, purchase.Orders).Where(o => o.Status != PurchaseOrderStatus.CANCELLED).SelectMany(o => o.Items))
                sb.AppendLine($"- {line.Name}: {Money(line.Quantity)} {line.UnitOfMeasure?.Symbol} x {Money(line.UnitPrice)}");
            foreach (var i in Own(db, activity, purchase.Invoices))
                sb.AppendLine($"Supplier invoice {PurchaseCases.Label(i)} {i.Status?.Code}: {Money(PurchaseCases.Total(i))}, due {i.DueDate:yyyy-MM-dd}");
            Activities(db, sb, db.ActivitySet.Where(a => a.Purchase == purchase).ToList(), activity);
        }
        if (!string.IsNullOrWhiteSpace(activity.PreviousActivity?.ActivitySummary))
            sb.AppendLine("Output of the previous step:\n" + activity.PreviousActivity.ActivitySummary.Trim());
        return sb.ToString();
    }

    private static void Activities(AppDatabase db, StringBuilder sb, List<Activity> activities, Activity self)
    {
        var company = Scope.TenantOf(db, self);
        var recent = activities.Where(a => a.Id != self.Id && Scope.Belongs(db, a, company)).OrderByDescending(a => a.DateCreated).Take(10).ToList();
        if (!recent.Any())
            return;
        sb.AppendLine("Recent activities:");
        foreach (var a in recent)
            sb.AppendLine($"- {a.DateCreated:yyyy-MM-dd} {a.Name} ({a.Status?.Code}{(a.Outcome != null && a.Outcome.Code != "NONE" ? "/" + a.Outcome.Code : "")}){(string.IsNullOrWhiteSpace(a.ActivitySummary) ? "" : ": " + Short(a.ActivitySummary))}");
    }

    private static string Short(string text)
    {
        text = (text ?? "").Replace("\r", "").Replace("\n", " ").Trim();
        return text.Length > 200 ? text.Substring(0, 200) + "…" : text;
    }

    public static string Json(AppDatabase db, Activity activity)
    {
        var sale = StepRunner.SaleOf(db, activity);
        var purchase = sale == null ? StepRunner.PurchaseOf(db, activity) : null;
        object data;
        if (sale != null)
        {
            var company = sale.Customer?.Company;
            data = new
            {
                kind = "sale",
                id = sale.Id,
                number = sale.RunningNumber,
                name = sale.Name,
                state = sale.Status?.Code,
                phase = ProcessQuery.Label(db, sale),
                process = ProcessQuery.Of(db, sale)?.Code,
                tenant = sale.Tenant?.Code,
                currency = sale.Currency?.Code,
                customer = new { name = company?.Name, ico = company?.IdentificationNumber, vat = company?.VATIdentificationNumber, email = company?.Email },
                lines = Own(db, activity, sale.Orders).Where(o => o.Status != SalesOrderStatus.CANCELLED && o.Status != SalesOrderStatus.DECLINED).SelectMany(o => o.Items).Select(l => new
                {
                    name = l.Name,
                    service = l.Service?.Code,
                    quantity = l.Quantity,
                    unit = l.UnitOfMeasure?.Symbol,
                    unitPrice = l.UnitPrice,
                    discountPercent = l.DiscountPercent,
                    total = CaseLines.Net(l),
                    invoice = Own(db, activity, new[] { l.OutgoingInvoiceItem?.Invoice }).FirstOrDefault()?.Number,
                }).ToList(),
                invoices = Own(db, activity, sale.SaleInvoiceBridges.Select(b => b.OutgoingInvoice)).Select(i => new
                {
                    number = i.Number,
                    state = i.Status?.Code,
                    dueDate = i.DueDate,
                    faktAppId = i.FaktAppID,
                    total = i.Items.Sum(x => x.Quantity * x.UnitPrice * (100m - x.DiscountPercent) / 100m),
                }).ToList(),
            };
        }
        else
        {
            data = new
            {
                kind = "purchase",
                id = purchase?.Id,
                number = purchase?.RunningNumber,
                name = purchase?.Name,
                state = purchase?.Status?.Code,
                supplier = purchase?.Supplier?.Company?.Name,
                invoices = purchase == null ? null : Own(db, activity, purchase.Invoices).Select(i => new { number = PurchaseCases.Label(i), state = i.Status?.Code, total = PurchaseCases.Total(i), dueDate = i.DueDate }).ToList(),
            };
        }
        return JsonSerializer.Serialize(new { @event = activity.Template?.TriggerEvent, activity = activity.Name, data });
    }
}
