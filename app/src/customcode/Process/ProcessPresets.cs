namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class ProcessPresets
{
    public const string Service = "SERVICE", Goods = "GOODS", Project = "PROJECT", Subscription = "SUBSCRIPTION", PurchaseCode = "PURCHASE";

    private static string L(bool cs, string czech, string english) => cs ? czech : english;

    private static ProcessYaml.PhaseDto Phase(string status, string label, string action = "NONE", string actionLabel = "") =>
        new ProcessYaml.PhaseDto { Status = status, Label = label, Action = action, ActionLabel = actionLabel };

    public static List<ProcessYaml.ProcessDto> For(Tenant tenant)
    {
        var cs = Languages.IsCzech(tenant?.DefaultLanguage);
        var service = new ProcessYaml.ProcessDto
        {
            Code = Service,
            Name = "Service job",
            Kind = "SERVICE",
            Invoicing = "ON_COMPLETED",
            Features = ProcessFeatures.Format(new[] { ProcessFeatures.Lines, ProcessFeatures.Offers, ProcessFeatures.Costs, ProcessFeatures.AutoIssue }),
            Description = "A service company's job: customer, lines (hours, material, catalogue services, any quantity and price), confirm, Invoice. The invoice goes straight to FaktApp (without FaktApp FlowERP issues and sends it). An offer is optional; costs and supplier invoices count in the margin.",
            Phases =
            {
                Phase("NEW", "New", "CONFIRM", "Confirm"),
                Phase("ORDER_READY", "In progress", "CREATE_INVOICE", "Invoice"),
                Phase("INVOICED", "Invoiced"),
                Phase("PAID", "Paid", "CLOSE", "Close"),
                Phase("DONE", "Closed"),
            },
            Templates =
            {
                new ProcessYaml.TemplateDto
                {
                    Name = "Finish the work and invoice it", Trigger = "PHASE_ORDER_READY", Owner = "OWNER_OF_SALE", DueInDays = 14,
                    Description = "The job is confirmed. When it is done, complete its lines (hours, material) and press Done - the job is invoiced. Closes itself when you invoice the job with its button.",
                    Rules = { new ProcessYaml.RuleDto { Outcome = "DONE", Action = "CREATE_INVOICE" } },
                },
                new ProcessYaml.TemplateDto
                {
                    Name = "Check of the job before invoicing (AI)", Trigger = "PHASE_ORDER_READY", Owner = "OWNER_OF_SALE", Visibility = "SYSTEM", DueInDays = 0,
                    Step = "AI_ASSESSMENT", AutoComplete = true,
                    Prompt = "Check the job's lines before invoicing: lines at price or quantity 0, unusually high discounts, missing units, descriptions the customer will not understand. When all can be invoiced, ok = true.",
                    Rules = { new ProcessYaml.RuleDto { Outcome = "DECLINED", Next = "Fix the job before invoicing" } },
                },
                new ProcessYaml.TemplateDto
                {
                    Name = "Fix the job before invoicing", Trigger = "", Owner = "OWNER_OF_SALE", DueInDays = 2,
                    Description = "The check found what to fix before invoicing - see the previous step's output. Fix the lines and press Done.",
                },
            },
        };
        var goods = new ProcessYaml.ProcessDto
        {
            Code = Goods,
            Name = "Sale of goods",
            Kind = "GOODS",
            Invoicing = "ON_CONFIRMED",
            Features = ProcessFeatures.Format(new[] { ProcessFeatures.Enquiries, ProcessFeatures.Offers, ProcessFeatures.Orders, ProcessFeatures.DeliveryNotes }),
            Description = "Trade in goods: enquiry, offer, order, stock issue, delivery note, the invoice from the delivery note.",
            Phases =
            {
                Phase("NEW", "New"),
                Phase("ENQUIRY", "Enquiry"),
                Phase("OFFER_SENT", "Offer sent"),
                Phase("PREPARING_ORDER", "Waiting for stock"),
                Phase("ORDER_READY", "Order ready"),
                Phase("IN_TRANSIT", "In transit"),
                Phase("DELIVERED", "Delivered", "CLOSE", "Close"),
                Phase("INVOICED", "Invoiced"),
                Phase("PAID", "Paid", "CLOSE", "Close"),
                Phase("DONE", "Closed"),
            },
        };
        var project = new ProcessYaml.ProcessDto
        {
            Code = Project,
            Name = "Project (Makej)",
            Kind = "PROJECT",

            Invoicing = "ON_COMPLETED",
            Features = ProcessFeatures.Format(new[] { ProcessFeatures.Offers, ProcessFeatures.Orders, ProcessFeatures.Costs, ProcessFeatures.Makej }),
            Description = "Development delivered through Makej: the estimate from Makej as an offer, the customer's approval, the work in Makej, the actual hours invoiced on completion (on the monthly invoice when the service has monthly invoicing switched on).",
            Phases =
            {
                Phase("NEW", "New"),
                Phase("OFFER_SENT", "Estimate with the customer"),
                Phase("ORDER_READY", "Approved, in development"),
                Phase("INVOICED", "Invoiced"),
                Phase("PAID", "Paid", "CLOSE", "Close"),
                Phase("DONE", "Closed"),
            },
        };
        var subscription = new ProcessYaml.ProcessDto
        {
            Code = Subscription,
            Name = "Subscription (CRM)",
            Kind = "SUBSCRIPTION",
            Invoicing = "ON_CONFIRMED",
            Features = ProcessFeatures.Format(new[] { ProcessFeatures.Orders, ProcessFeatures.AutoIssue }),
            Description = "A deal won in Closeveo: licences and SLA as subscriptions (billed by the daily run), one-off services on confirmation. The invoices are issued by themselves.",
            Phases =
            {
                Phase("NEW", "New", "CONFIRM", "Confirm"),
                Phase("ORDER_READY", "Running"),
                Phase("INVOICED", "Invoiced"),
                Phase("PAID", "Paid", "CLOSE", "Close"),
                Phase("DONE", "Closed"),
            },
        };
        var purchase = new ProcessYaml.ProcessDto
        {
            Code = PurchaseCode,
            Name = "Purchase",
            Kind = "PURCHASE",
            Invoicing = "ON_COMPLETED",
            Features = ProcessFeatures.Format(new[] { ProcessFeatures.Lines, ProcessFeatures.Costs }),
            Description = "Buying a service or goods: the order to the supplier, its invoice, the payment. A supplier invoice on a business case goes into its costs.",
            Phases =
            {
                Phase("NEW", "New", "ORDER", "Order"),
                Phase("ORDER_READY", "Ordered", "RECORD_INVOICE", "Record the invoice"),
                Phase("INVOICED", "Invoiced", "PAY", "Pay"),
                Phase("PAID", "Paid", "CLOSE", "Close"),
                Phase("DONE", "Closed"),
            },
            Templates =
            {
                new ProcessYaml.TemplateDto
                {
                    Name = "Pay the supplier", Trigger = "PURCHASE_PHASE_INVOICED", Owner = "FINANCE", DueInDays = 7,
                    Description = "The supplier's invoice is recorded. Pay it and press Done - the payment confirmation opens with the invoices and the amount; only a person who may pay confirms it.",
                    Rules = { new ProcessYaml.RuleDto { Outcome = "DONE", Action = "PAY" } },
                },
            },
        };
        return new List<ProcessYaml.ProcessDto> { service, goods, project, subscription, purchase };
    }

    public static string Load(AppDatabase db, Tenant tenant)
    {
        if (tenant == null)
            throw new BusinessException(App.Translations.MsgProcessNoTenant);
        var created = 0;
        foreach (var dto in For(tenant))
            ProcessYaml.Upsert(db, tenant, dto, onlyMissing: true, kind => { if (kind == 0) created++; });
        db.SaveChanges();
        var defaults = new List<string>();
        if (tenant.DefaultProcess == null)
        {
            var modules = TenantModules.Parse(tenant.Modules);
            var code = modules.Contains(TenantModules.Goods) && !modules.Contains(TenantModules.Services) ? Goods : Service;
            tenant.DefaultProcess = ProcessQuery.ByCode(db, tenant, code);
            defaults.Add(string.Format(App.Translations.MsgProcessPresetsDefault, code));
        }
        if (tenant.DefaultPurchaseProcess == null)
        {
            tenant.DefaultPurchaseProcess = ProcessQuery.ByCode(db, tenant, PurchaseCode);
            defaults.Add(string.Format(App.Translations.MsgProcessPresetsPurchase, PurchaseCode));
        }
        db.SaveChanges();
        var text = string.Format(App.Translations.MsgProcessPresetsLoaded, tenant.Code, created, defaults.Count > 0 ? ", " + string.Join(", ", defaults) : "", ProcessLint.LintAndLog(db, tenant));
        App.Log.Info("[Process] " + text);
        return text;
    }

    public static string EnsureAll(AppDatabase db)
    {
        var done = new List<string>();
        foreach (var tenant in db.TenantSet.ToList().Where(t => t.Active))
        {
            if (db.ProcessSet.ToList().Any(p => p.Tenant != null && p.Tenant.Id == tenant.Id))
                continue;
            using (TenantContext.ForStamp(tenant))
                done.Add(Load(db, tenant));
        }
        return done.Count == 0 ? "processes: every tenant has its own" : "processes: " + string.Join(" | ", done);
    }
}
