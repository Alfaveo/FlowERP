namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

public static class CustomerOrderImport
{
    public sealed class OrderLine
    {
        public string Position = "";
        public string Text = "";
        public decimal Quantity;
        public string Unit = "";
        public decimal UnitPrice;
        public decimal Total;
        public DateTime? Delivery;
    }

    public sealed class Order
    {
        public string Number = "";
        public DateTime Date;
        public string SupplierNumber = "";
        public string Currency = "";
        public int DueDays;
        public string InvoiceEmail = "";
        public string Orderer = "";
        public string OrdererEmail = "";
        public string CustomerName = "";
        public string Ico = "";
        public string Dic = "";
        public string Vat = "";
        public string Street = "";
        public string City = "";
        public string PostalCode = "";
        public string CountryIso = "";
        public decimal Total;
        public List<OrderLine> Lines = new List<OrderLine>();
    }

    private const string PromptTemplate = @"
Task: the attached PDF is a PURCHASE ORDER that a customer (the BUYER) sent to us, the supplier.
We are {{US}} - never return our own name or numbers as the customer.
Extract the order into JSON exactly in this shape:
{
  ""orderNumber"": ""the buyer's purchase order number"",
  ""orderDate"": ""YYYY-MM-DD"",
  ""supplierNumber"": ""the buyer's supplier ID for our company; empty when there is none"",
  ""currency"": ""ISO code, e.g. CZK"",
  ""paymentDays"": 14,
  ""invoiceEmail"": ""the e-mail the invoices must go to, empty when not given"",
  ""orderer"": { ""name"": """", ""email"": """" },
  ""customer"": { ""name"": ""the buyer's company name from its billing / invoice address"", ""ico"": ""company registration number (IČO), digits only"", ""dic"": ""tax id (DIČ) as printed"", ""vatId"": ""VAT id with the country prefix (IČ DPH / IČ pre DPH / DIČ CZ...)"", ""street"": """", ""city"": """", ""postalCode"": """", ""country"": ""ISO 3166 alpha-2"" },
  ""lines"": [ { ""position"": ""00010"", ""text"": ""the line's text"", ""quantity"": 1, ""unit"": ""ks"", ""unitPrice"": 0, ""total"": 0, ""deliveryDate"": ""YYYY-MM-DD"" } ],
  ""total"": 0
}
Rules:
- One entry in ""lines"" for every numbered position of the order, in the order of the document.
- Amounts as JSON numbers without thousands separators (24.100,00 -> 24100.00); ""total"" = the order total without VAT.
- ""deliveryDate"" = the delivery / performance date of that line; empty when the line has none.
- Copy texts exactly; do not invent values - leave a value empty when the document does not have it.
- Return ONLY the JSON object. No markdown, no explanation.
";

    public static string Run(AppDatabase db, IBusinessContext<UserProfile> ctx, IDocument file, Service service, bool lines, bool dryRun)
        => Run(db, ctx, file, service, lines, dryRun, out _);

    public static string Run(AppDatabase db, IBusinessContext<UserProfile> ctx, IDocument file, Service service, bool lines, bool dryRun, out Sale sale)
    {
        if (file == null || !file.HasAnyRevision())
            throw new BusinessException("Upload the PDF of the customer's order.");

        RequireConfirm(db, ctx);
        return Import(db, ctx, Read(db, ctx, file.GetLatestRevision().Content), service, lines, dryRun, out sale);
    }

    public static Order Read(AppDatabase db, IBusinessContext<UserProfile> ctx, byte[] pdf)
    {
        var tenant = TenantContext.RequireCurrent(db, ctx);
        using var aiScope = AiGateway.Scope(db, tenant);
        if (!AiGateway.IsConfigured)
            throw new BusinessException("The AI gateway is not configured in Settings > Connections - the order cannot be read.");
        var answer = AiGateway.StripFence(AiGateway.FromDocument(pdf, "application/pdf", Prompt(db, tenant), "customer-order-import", temperature: 0.1, maxTokens: 12000));
        App.Log.Info($"[CustomerOrderImport] {pdf.Length} bytes read by the AI gateway, answer {answer.Length} chars.");
        return Parse(answer);
    }

    private static string Prompt(AppDatabase db, Tenant tenant)
    {
        var s = TenantSettings.Of(db, tenant);
        var us = string.Join(", ", new[] { s?.Name, string.IsNullOrWhiteSpace(s?.IdentificationNumber) ? null : "IČO " + s.IdentificationNumber,
            string.IsNullOrWhiteSpace(s?.VATIdentificationNumber) ? null : "VAT " + s.VATIdentificationNumber }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return PromptTemplate.Replace("{{US}}", us.Length > 0 ? us : (tenant?.Name ?? "the supplier"));
    }

    public static Order Parse(string json)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(json).RootElement; }
        catch (JsonException) { throw new BusinessException("The AI answer could not be read as an order."); }
        if (root.ValueKind != JsonValueKind.Object)
            throw new BusinessException("The AI answer is not an order.");
        var customer = Obj(root, "customer");
        var orderer = Obj(root, "orderer");
        var o = new Order
        {
            Number = Str(root, "orderNumber"),
            Date = Day(Str(root, "orderDate")) ?? DateTime.Today,
            SupplierNumber = Str(root, "supplierNumber"),
            Currency = Str(root, "currency").ToUpperInvariant(),
            DueDays = (int)(Num(root, "paymentDays") ?? 0m),
            InvoiceEmail = Str(root, "invoiceEmail"),
            Orderer = Str(orderer, "name"),
            OrdererEmail = Str(orderer, "email"),
            CustomerName = Str(customer, "name"),
            Ico = new string(Str(customer, "ico").Where(char.IsDigit).ToArray()),
            Dic = Str(customer, "dic").Replace(" ", ""),
            Vat = Str(customer, "vatId").Replace(" ", "").ToUpperInvariant(),
            Street = Str(customer, "street"),
            City = Str(customer, "city"),
            PostalCode = Str(customer, "postalCode"),
            CountryIso = Str(customer, "country").ToUpperInvariant(),
            Total = Num(root, "total") ?? 0m,
        };
        if (root.TryGetProperty("lines", out var ls) && ls.ValueKind == JsonValueKind.Array)
            foreach (var l in ls.EnumerateArray())
                o.Lines.Add(new OrderLine
                {
                    Position = Str(l, "position"),
                    Text = Str(l, "text"),
                    Quantity = Num(l, "quantity") ?? 0m,
                    Unit = Str(l, "unit"),
                    UnitPrice = Num(l, "unitPrice") ?? 0m,
                    Total = Num(l, "total") ?? 0m,
                    Delivery = Day(Str(l, "deliveryDate")),
                });

        if (o.Vat.Length == 0 && o.Dic.Length > 2 && char.IsLetter(o.Dic[0]) && char.IsLetter(o.Dic[1])) { o.Vat = o.Dic.ToUpperInvariant(); o.Dic = ""; }
        if (o.CountryIso.Length != 2 && o.Vat.Length > 2) o.CountryIso = o.Vat.Substring(0, 2);
        return o;
    }

    public static string WhyNot(Order o)
    {
        if (string.IsNullOrWhiteSpace(o.Number)) return "The order has no order number.";
        if (o.Ico.Length == 0) return "The order has no IČO of the customer.";
        if (o.Currency.Length != 3) return $"The order has no currency ({o.Currency}).";
        if (Country(o.CountryIso) == null) return $"Unknown country of the customer ({o.CountryIso}).";
        if (o.Lines.Count == 0) return "The order has no lines.";
        foreach (var l in o.Lines)
        {
            if (l.Quantity <= 0m) return $"Line {l.Position}: no quantity.";
            if (Round(l.Quantity * l.UnitPrice) != Round(l.Total)) return $"Line {l.Position}: {Num(l.Quantity)} x {Num(l.UnitPrice)} is not {Num(l.Total)}.";
            if (l.Delivery == null) return $"Line {l.Position}: no delivery date.";
        }
        var sum = Round(o.Lines.Sum(l => l.Total));
        if (o.Total != 0m && sum != Round(o.Total)) return $"The lines add up to {Num(sum)}, the order says {Num(o.Total)}.";
        return null;
    }

    public static bool IsMonthlySeries(Order o) =>
        o.Lines.Count > 1
        && o.Lines.Select(l => $"{l.Text}|{l.UnitPrice}|{l.Quantity}|{l.Unit}").Distinct().Count() == 1
        && o.Lines.Zip(o.Lines.Skip(1), (a, b) => (b.Delivery.Value - a.Delivery.Value).TotalDays).All(d => d >= 25 && d <= 35);

    public static List<DateTime> InvoiceDays(Order o)
    {

        var first = o.Lines.First().Delivery.Value.Date;
        var days = new List<DateTime>();
        for (var k = 0; k < o.Lines.Count; k++)
        {
            var m = new DateTime(first.Year, first.Month, 1).AddMonths(k);
            days.Add(new DateTime(m.Year, m.Month, Math.Min(first.Day, DateTime.DaysInMonth(m.Year, m.Month))));
        }
        return days;
    }

    public static DateTime LastDay(Order o, List<DateTime> days)
    {
        var lastDelivery = o.Lines.Last().Delivery.Value.Date;
        return days.Count > 0 && days.Last() > lastDelivery ? days.Last() : lastDelivery;
    }

    public static string Import(AppDatabase db, IBusinessContext<UserProfile> ctx, Order o, Service service, bool lines, bool dryRun)
        => Import(db, ctx, o, service, lines, dryRun, out _);

    public static string Import(AppDatabase db, IBusinessContext<UserProfile> ctx, Order o, Service service, bool lines, bool dryRun, out Sale created)
    {
        created = null;
        var why = WhyNot(o);
        if (why != null)
            throw new BusinessException("The order was read, but: " + why + " Nothing was written.");

        RequireConfirm(db, ctx);
        var tenant = TenantContext.RequireCurrent(db, ctx);
        var subscription = !lines && IsMonthlySeries(o);
        var plans = Services(db, ctx, o, service, subscription);
        var days = subscription ? InvoiceDays(o) : new List<DateTime>();

        var far = subscription ? o.Lines.Select((l, i) => (l, d: days[i])).FirstOrDefault(x => Math.Abs((x.d - x.l.Delivery.Value.Date).TotalDays) > 7) : default;
        if (subscription && far.l != null)
            throw new BusinessException($"Line {far.l.Position} is delivered on {Day(far.l.Delivery)}, a monthly subscription would invoice it on {Day(far.d)} - tick \"Lines\" to invoice every line on its day.");
        if (subscription && days[0] < DateTime.Today)
            throw new BusinessException($"The first invoice day {Day(days[0])} is past - a subscription bills only on its day. Tick \"Lines\" (missed days are invoiced by the next run) or import before it.");

        var held = Scope.Of(db, ctx, db.SalesOrderSet).Where(x => x.CustomerOrderNumber == o.Number).ToList().FirstOrDefault();
        if (held != null)
            throw new BusinessException($"Order {o.Number} is in business case {held.Sale?.RunningNumber} already - delete that case (Delete on the case list, nothing invoiced) and import again.");
        var companies = Scope.Of(db, ctx, db.CompanySet).Where(c => c.IdentificationNumber == o.Ico).ToList();
        if (companies.Count > 1)
            throw new BusinessException($"IČO {o.Ico} is on {companies.Count} companies of the tenant - merge them first.");
        var company = companies.FirstOrDefault();
        var process = subscription ? Scope.Of(db, ctx, db.ProcessSet).Where(p => !p.Archived && p.Kind == ProcessKind.SUBSCRIPTION).OrderBy(p => p.Code).FirstOrDefault() : null;

        var yaml = Yaml(db, o, tenant, company, plans, subscription, process);

        var result = InstanceYaml.Import(db, yaml, ctx, new InstanceYaml.Options { Merge = true, DryRun = dryRun, CreatedVia = Origin.AI, CreatedViaActor = Origins.AiOrderFromPdf });
        if (!result.Ok)
            throw new BusinessException("The order was read, the import refused it: " + string.Join("; ", result.Errors) + " Nothing was written.");
        var what = subscription
            ? $"a monthly subscription {Num(o.Lines[0].UnitPrice * o.Lines[0].Quantity)} {o.Currency} from {Day(days[0])} to {Day(LastDay(o, days))} ({days.Count} invoices on day {days[0].Day})"
            : $"{o.Lines.Count} line(s) invoiced on their delivery days ({Day(o.Lines.First().Delivery)} .. {Day(o.Lines.Last().Delivery)})";
        var who = $"{o.CustomerName} (IČO {o.Ico}{(company == null ? ", a new company" : "")})";
        var refs = $"order {o.Number}" + (o.SupplierNumber.Length > 0 ? $", supplier number {o.SupplierNumber}" : ", NO supplier number in the order");
        var services = "service " + string.Join(", ", plans.Values.Select(p => p.IsNew ? $"NEW {p.Code} \"{p.Name}\" ({(p.Subscription ? "subscription" : "one-off")})" : $"{p.Code} \"{p.Name}\""));
        if (dryRun)
            return $"Checked, nothing written: {who}, {what}, {Num(o.Lines.Sum(l => l.Total))} {o.Currency}; {services}; {refs}. {result.Message()}";
        var saleId = Guid.Parse(UuidOf($"sale:{tenant.Code}:{o.Ico}:{o.Number}"));
        var sale = Scope.Of(db, ctx, db.SaleSet).FirstOrDefault(s => s.Id == saleId);
        var orderId = Guid.Parse(UuidOf($"order:{tenant.Code}:{o.Ico}:{o.Number}"));
        var order = Scope.Of(db, ctx, db.SalesOrderSet).FirstOrDefault(x => x.Id == orderId);
        if (sale == null || order == null)
        {
            App.Log.Error($"[CustomerOrderImport] order {o.Number}: the import reported success but wrote no case or order.");
            throw new BusinessException(string.Format(App.Translations.MsgOrderImportNoOrder, o.Number));
        }

        try
        {
            Confirm(order);
            Journal.Append(db, tenant, Journal.OrderImport, Entry(ctx, tenant, o, sale, order));
            db.SaveChanges();
        }
        catch (Exception ex)
        {
            App.Log.Error($"[CustomerOrderImport] order {o.Number}: business case {sale.RunningNumber} was written with its order NEW, the confirmation failed", ex);
            throw new BusinessException(string.Format(App.Translations.MsgOrderImportNotConfirmed, sale.RunningNumber,
                ex is BusinessException ? ex.Message : App.Translations.MsgOrderImportConfirmFailed));
        }
        App.Log.Info($"[CustomerOrderImport] order {o.Number} -> business case {sale.RunningNumber}: {what}; {services}.");
        created = sale;
        return $"Business case {sale.RunningNumber} created for {who}: {what}; {services}; {refs} on every invoice.";
    }

    private static void RequireConfirm(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        if (Access.Can(ctx, db, Permission.OrderConfirm))
            return;
        App.Log.Warning("[CustomerOrderImport] refused: the person may not confirm orders (OrderConfirm).");
        throw new BusinessException(App.Translations.MsgOrderImportNeedsConfirm);
    }

    private static void Confirm(SalesOrder order)
    {
        GoodsSales.RequireForOrder(order, false);
        if (!order.CanChangeState(SalesOrderStatus.CONFIRMED))
            throw new BusinessException(string.Format(App.Translations.MsgProcessOrderCannotConfirm, order.Number));
        order.Status = SalesOrderStatus.CONFIRMED;
    }

    private static JournalEntry Entry(IBusinessContext<UserProfile> ctx, Tenant tenant, Order o, Sale sale, SalesOrder order)
    {
        var total = Round(o.Lines.Sum(l => l.Total));
        var model = AiGateway.Model ?? "";
        var version = Journal.Version(nameof(CustomerOrderImport), PromptTemplate, model);
        return new JournalEntry
        {
            User = TenantContext.UserOf(ctx),
            Actor = Origins.AiOrderFromPdf,
            Origin = Origin.AI,
            Area = Area.ORDERS,
            EntityType = nameof(Sale),
            EntityId = sale.Id.ToString(),
            RecordLabel = sale.RunningNumber ?? "",
            RecordCount = 1,
            Amount = total,
            Reason = string.Format(App.Translations.MsgJournalOrderImportReason, o.Number, o.CustomerName, sale.RunningNumber),
            After = Journal.Values(
                (nameof(Sale), new { id = sale.Id.ToString(), name = sale.RunningNumber ?? "" }),
                (nameof(SalesOrder), new { id = order.Id.ToString(), name = order.Number ?? "" }),
                (nameof(Sale.Customer), new { id = sale.Customer?.Id.ToString() ?? "", name = sale.Customer?.Company?.Name ?? o.CustomerName }),
                ("Total", total)),

            Inputs = Journal.Values(("Tenant", tenant.Code ?? ""), ("IdentificationNumber", o.Ico), ("CustomerOrderNumber", o.Number),
                ("CaseNumber", sale.RunningNumber ?? ""), ("AiModel", model), ("ConfigVersion", version)),
            ConfigVersion = version,
            Reversible = false,
            Correction = App.Translations.MsgJournalCorrectionOrderImport,
        };
    }

    public sealed class ServicePlan
    {
        public string Code = "";
        public string Name = "";
        public bool Subscription;
        public Service Existing;
        public string Unit = "";
        public bool IsNew => Existing == null;
    }

    public static Dictionary<string, ServicePlan> Services(AppDatabase db, IBusinessContext<UserProfile> ctx, Order o, Service chosen, bool subscription)
    {
        bool Fits(Service s) => s != null && !string.IsNullOrWhiteSpace(s.Code)
            && (subscription ? CaseLines.IsSubscriptionService(s) : s.Type != null && s.Type.Code == ServiceType.SERVICE.Code);
        var plans = new Dictionary<string, ServicePlan>();
        if (chosen != null)
        {
            if (!Fits(chosen))
                throw new BusinessException(subscription
                    ? $"The order is a monthly series, \"{chosen.Name}\" is not a service of the type Subscription. Leave the service empty (FlowERP finds or creates one by the order's text), pick a subscription service, or tick \"Lines\"."
                    : $"Line by line invoicing needs a service of the type Service, \"{chosen.Name}\" is not. Leave the service empty (FlowERP finds or creates one by the order's text) or pick a one-off service.");
            foreach (var t in o.Lines.Select(l => Norm(l.Text)).Distinct())
                plans[t] = new ServicePlan { Code = chosen.Code, Name = chosen.Name, Subscription = subscription, Existing = chosen };
            return plans;
        }
        var tenantServices = ServiceArchive.Offered(Scope.Of(db, ctx, db.ServiceSet)).Where(s => s.Code != null && s.Code != "").ToList();
        var taken = new HashSet<string>(Scope.Of(db, ctx, db.ServiceSet).Select(s => s.Code).ToList().Where(c => c != null).Select(c => c.ToUpperInvariant()));
        foreach (var l in o.Lines)
        {
            var key = Norm(l.Text);
            if (plans.ContainsKey(key)) continue;

            var found = tenantServices.Where(s => Norm(s.Name) == key && Fits(s)).OrderBy(s => s.Tenant == null ? 1 : 0).ThenBy(s => s.Code).FirstOrDefault();
            if (found != null) { plans[key] = new ServicePlan { Code = found.Code, Name = found.Name, Subscription = subscription, Existing = found }; continue; }
            var code = CodeOf(l.Text);
            if (taken.Contains(code)) { var n = 2; while (taken.Contains($"{code}-{n}")) n++; code = $"{code}-{n}"; }
            taken.Add(code);
            plans[key] = new ServicePlan { Code = code, Name = l.Text.Trim(), Subscription = subscription, Unit = Unit(db, l, null) };
        }
        return plans;
    }

    private static string Norm(string text) => string.Join(" ", (text ?? "").ToLowerInvariant().Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries));

    private static string CodeOf(string text)
    {
        var plain = new string((text ?? "").Normalize(NormalizationForm.FormD).Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray());
        var code = new StringBuilder();
        foreach (var ch in plain.ToUpperInvariant())
            code.Append(ch >= 'A' && ch <= 'Z' || ch >= '0' && ch <= '9' ? ch : '-');
        var s = string.Join("-", code.ToString().Split(new[] { '-' }, StringSplitOptions.RemoveEmptyEntries));
        if (s.Length > 40) s = s.Substring(0, 40).TrimEnd('-');
        return s.Length > 0 ? s : "PO-SERVICE";
    }

    public static string Yaml(AppDatabase db, Order o, Tenant tenant, Company company, Dictionary<string, ServicePlan> plans, bool subscription, Process process) =>
        new OrderYaml(db, o, tenant?.Code ?? "", plans, subscription).Write(company, process);

    private sealed class OrderYaml
    {
        private readonly StringBuilder y = new StringBuilder();
        private readonly AppDatabase db;
        private readonly Order o;
        private readonly string T;
        private readonly string key;
        private readonly Dictionary<string, ServicePlan> plans;
        private readonly bool subscription;
        private readonly OrderLine first;
        private readonly OrderLine last;
        private readonly ServicePlan service;
        private readonly string range;

        private readonly string subscriptionEnd;

        public OrderYaml(AppDatabase db, Order o, string tenantCode, Dictionary<string, ServicePlan> plans, bool subscription)
        {
            this.db = db;
            this.o = o;
            this.plans = plans;
            this.subscription = subscription;
            T = tenantCode;
            key = "ico-" + o.Ico;
            first = o.Lines.First();
            last = o.Lines.Last();
            service = PlanOf(first);
            range = $"pol. {first.Position}–{last.Position}, {first.Delivery:dd.MM.yyyy} – {last.Delivery:dd.MM.yyyy}";
            subscriptionEnd = subscription ? Day(LastDay(o, InvoiceDays(o))) : "";
        }

        private ServicePlan PlanOf(OrderLine l) => plans[Norm(l.Text)];

        private void L(int indent, string text) => y.Append(' ', indent).Append(text).Append('\n');

        private void KV(int indent, string k, object v, bool item = false)
        {
            if (v == null || (v is string s && s.Length == 0)) return;
            y.Append(' ', indent).Append(item ? "- " : "").Append(k).Append(": ").Append(Q(v)).Append('\n');
        }

        public string Write(Company company, Process process)
        {
            L(0, $"# Customer order {o.Number} of {Day(o.Date)} ({o.CustomerName}) -> FlowERP {T}, Import a customer order (PDF), {DateTime.Now:yyyy-MM-dd HH:mm}.");
            L(0, "formatVersion: 2");
            L(0, "tenant:"); KV(2, "code", T);
            L(0, "scope:"); L(2, "partners: true"); L(2, "business: true"); L(2, "shared: false"); L(2, "from: \"\""); L(2, "to: \"\"");
            NewServices();
            CompanyPart(company);
            SalePart(process);
            return y.ToString();
        }

        private void NewServices()
        {
            var created = plans.Values.Where(p => p.IsNew).GroupBy(p => p.Code).Select(g => g.First()).ToList();
            if (created.Count == 0) return;
            L(0, "catalog:"); L(2, "services:");
            foreach (var p in created)
            {
                KV(4, "code", p.Code, true);
                KV(6, "name", p.Name);
                KV(6, "type", p.Subscription ? "SUBSCRIPTION" : "SERVICE");
                KV(6, "billingFrequency", p.Subscription ? "MONTHLY" : "UNKNOWN");
                KV(6, "taxType", "STANDARD_RATE_21");
                KV(6, "unit", p.Unit);
            }
        }

        private void CompanyPart(Company company)
        {
            L(0, "companies:");
            KV(2, "key", key, true);
            KV(4, "name", o.CustomerName);
            KV(4, "identificationNumber", o.Ico);
            KV(4, "vatIdentificationNumber", o.Vat);
            if (Country(o.CountryIso) == "SLOVAKIA") KV(4, "vatIdentificationNumberSk", o.Dic);
            KV(4, "isCustomer", true);
            KV(4, "billingStreet", o.Street);
            KV(4, "billingCity", o.City);
            KV(4, "billingPostalCode", o.PostalCode);
            KV(4, "billingCountry", Country(o.CountryIso));
            InvoiceContact(company);
            L(4, "customer:");
            KV(6, "currency", o.Currency);
            KV(6, "supplierNumber", o.SupplierNumber);

            var prices = o.Lines.GroupBy(l => PlanOf(l).Code).Where(g => g.Select(l => l.UnitPrice).Distinct().Count() == 1).ToList();
            if (prices.Count > 0)
            {
                L(6, "servicePrices:");
                foreach (var g in prices) { KV(8, "service", g.Key, true); KV(10, "price", g.First().UnitPrice); }
            }
            if (o.DueDays > 0) { L(4, "invoicing:"); KV(6, "dueDays", o.DueDays); KV(6, "currency", o.Currency); }
        }

        private void InvoiceContact(Company company)
        {
            var email = o.InvoiceEmail.Trim();
            var hasContact = company != null && email.Length > 0 && db.ContactSet.Any(c => c.Company == company && c.Email == email);
            if (email.Length == 0 || hasContact) return;
            L(4, "contacts:");
            KV(6, "name", "Fakturace", true);
            KV(8, "email", email);
            KV(8, "status", "ACTIVE");
            L(8, "receivesCommunicationFor:");
            L(10, "- INVOICE");
        }

        private void SalePart(Process process)
        {
            L(0, "sales:");
            KV(2, "number", "auto", true);
            KV(4, "id", UuidOf($"sale:{T}:{o.Ico}:{o.Number}"));
            KV(4, "name", $"{o.CustomerName} - order {o.Number}");
            KV(4, "status", "ORDER_READY");
            KV(4, "customer", key);
            KV(4, "currency", o.Currency);
            KV(4, "process", process?.Code);
            KV(4, "created", $"{Day(o.Date)}T00:00:00");
            OrderPart();
        }

        private void OrderPart()
        {
            L(4, "orders:");
            KV(6, "number", "auto", true);
            KV(8, "id", UuidOf($"order:{T}:{o.Ico}:{o.Number}"));
            KV(8, "status", "NEW");
            KV(8, "customerOrderNumber", o.Number);
            KV(8, "invoiceOnCompletion", false);
            KV(8, "requiredDate", Day(last.Delivery));
            KV(8, "invoicingMode", "PER_DELIVERY");
            KV(8, "currency", o.Currency);
            KV(8, "created", $"{Day(o.Date)}T00:00:00");
            L(8, "items:");
            if (subscription) SubscriptionItem();
            else foreach (var l in o.Lines) LineItem(l);
        }

        private void SubscriptionItem()
        {
            KV(10, "id", UuidOf($"orderLine:{T}:{o.Ico}:{o.Number}:subscription"), true);
            KV(12, "name", first.Text);
            KV(12, "description", $"Order {o.Number}, {range}, monthly");
            KV(12, "quantity", first.Quantity);
            KV(12, "unitPrice", first.UnitPrice);
            KV(12, "discountPercent", 0);
            KV(12, "service", service.Code);
            KV(12, "unit", Unit(db, first, service));
            KV(12, "reviewStatus", "IS_KNOWN");
            KV(12, "billingFrequency", "MONTHLY");
            KV(12, "validFrom", Day(first.Delivery));
            KV(12, "validTo", subscriptionEnd);
            KV(12, "billingStart", Day(first.Delivery));
        }

        private void LineItem(OrderLine l)
        {
            KV(10, "id", UuidOf($"orderLine:{T}:{o.Ico}:{o.Number}:{l.Position}"), true);
            KV(12, "name", $"{l.Text} (pol. {l.Position})");
            KV(12, "description", $"Order {o.Number}, line {l.Position}, delivery {l.Delivery:dd.MM.yyyy}");
            KV(12, "quantity", l.Quantity);
            KV(12, "unitPrice", l.UnitPrice);
            KV(12, "discountPercent", 0);
            KV(12, "service", PlanOf(l).Code);
            KV(12, "unit", Unit(db, l, PlanOf(l)));
            KV(12, "reviewStatus", "IS_KNOWN");
            KV(12, "nextBilling", Day(l.Delivery));
        }
    }

    private static string Unit(AppDatabase db, OrderLine l, ServicePlan plan)
    {
        var symbol = (l.Unit ?? "").Trim().ToLowerInvariant();
        symbol = symbol == "kus" ? "ks" : symbol == "hod" ? "h" : symbol;
        if (symbol.Length > 0 && db.UnitOfMeasureSet.Any(u => u.Symbol == symbol)) return symbol;
        return plan?.Existing?.UnitOfMeasure?.Symbol ?? (string.IsNullOrEmpty(plan?.Unit) ? "ks" : plan.Unit);
    }

    private static string Country(string iso) =>
        global::FlowERP.Country.AllEntries.FirstOrDefault(c => string.Equals(c.CountryCode, iso, StringComparison.OrdinalIgnoreCase))?.Code;

    public static string UuidOf(string s)
    {
        using var sha = SHA1.Create();
        var h = sha.ComputeHash(Encoding.UTF8.GetBytes("order-import:" + s));
        h[6] = (byte)((h[6] & 0x0f) | 0x50);
        h[8] = (byte)((h[8] & 0x3f) | 0x80);
        var x = string.Concat(h.Take(16).Select(b => b.ToString("x2")));
        return $"{x.Substring(0, 8)}-{x.Substring(8, 4)}-{x.Substring(12, 4)}-{x.Substring(16, 4)}-{x.Substring(20)}";
    }

    private static readonly JsonSerializerOptions Quote = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Q(object v)
    {
        if (v is bool b) return b ? "true" : "false";
        if (v is decimal d) return Num(d);
        if (v is int i) return i.ToString(CultureInfo.InvariantCulture);
        var s = Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
        var plain = s.Length > 0 && !char.IsWhiteSpace(s[0]) && !char.IsWhiteSpace(s[s.Length - 1]) && s.IndexOfAny(":#[]{},&*!|>'\"%@`\n".ToCharArray()) < 0
            && !s.StartsWith("-") && !s.All(char.IsDigit) && !new[] { "true", "false", "null", "yes", "no" }.Contains(s.ToLowerInvariant());
        return plain ? s : JsonSerializer.Serialize(s, Quote);
    }

    private static string Num(decimal d) => d.ToString("0.##########", CultureInfo.InvariantCulture);
    private static decimal Round(decimal d) => Rounding.R2(d);
    private static string Day(DateTime? d) => d.HasValue ? d.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
    private static DateTime? Day(string s) =>
        DateTime.TryParseExact((s ?? "").Trim(), new[] { "yyyy-MM-dd", "d.M.yyyy", "dd.MM.yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Date : (DateTime?)null;
    private static JsonElement Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;
    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "")?.Trim() ?? "" : "";
    private static decimal? Num(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString().Replace(" ", "").Replace(" ", "");
            if (s.Contains(',') && s.Contains('.')) s = s.Replace(".", "").Replace(',', '.');
            else if (s.Contains(',')) s = s.Replace(',', '.');
            if (decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var p)) return p;
        }
        return null;
    }
}
