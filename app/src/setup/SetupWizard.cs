namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

public static class SetupWizard
{
    private static readonly HttpClient AresHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    public static Tenant CurrentTenant(AppDatabase db, IBusinessContext<UserProfile> ctx) => TenantContext.Current(db, ctx);

    public static bool CanManage(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant) =>
        tenant != null && TenancyUi.CanManage(db, ctx, tenant);

    public static bool CanOpen(AppDatabase db, IBusinessContext<UserProfile> ctx) => CanManage(db, ctx, CurrentTenant(db, ctx));

    public static bool IsPending(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        var t = CurrentTenant(db, ctx);
        return t != null && !t.SetupCompleted && CanManage(db, ctx, t);
    }

    public static string MenuBadge(AppDatabase db, IBusinessContext<UserProfile> ctx) => IsPending(db, ctx) ? "!" : "";

    public static int StepOf(Tenant tenant)
    {
        var s = tenant?.SetupStep ?? 1;
        return s < 1 ? 1 : s > 3 ? 3 : (int)s;
    }

    public static bool IsStep(Tenant tenant, int step) => tenant != null && StepOf(tenant) == step;

    public static string StepsHtml(Tenant tenant)
    {
        var current = StepOf(tenant);
        var labels = new[] { "1. Company details", "2. Business description", "3. Modules and launch" };
        var sb = new StringBuilder("<div class=\"sw-steps\">");
        for (int i = 0; i < labels.Length; i++)
        {
            var n = i + 1;
            var cls = n < current ? "sw-step sw-done" : n == current ? "sw-step sw-current" : "sw-step";
            var dot = n < current ? "✓" : n.ToString();
            sb.Append($"<div class=\"{cls}\"><div class=\"sw-dot\">{dot}</div><div class=\"sw-label\">{E(labels[i])}</div></div>");
            if (i < labels.Length - 1)
                sb.Append($"<div class=\"sw-line{(n < current ? " sw-line-done" : "")}\"></div>");
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    public static string AiSummaryHtml(Tenant tenant)
    {
        var text = (tenant?.SetupAiSummary ?? "").Trim();
        if (text.Length == 0)
            return "<p style=\"color:#6b5a5d;margin:0\">No recommendation yet. Return to step 2 or choose modules below.</p>";
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => $"<p style=\"margin:0 0 8px;line-height:1.55\">{E(l.Trim())}</p>");
        return $"<div class=\"sw-ai-box\"><div class=\"sw-ai-title\">AI recommendations for {E(tenant.Name)}</div>{string.Join("", lines)}</div>";
    }

    public static string ModulesStatusHtml(Tenant tenant)
    {
        var active = TenantModules.Parse(tenant?.Modules);
        var names = new (string Code, string Label)[]
        {
            (TenantModules.Goods, "Goods"),
            (TenantModules.Services, "Services and jobs"),
            (TenantModules.Purchase, "Purchasing"),
            (TenantModules.Finance, "Finance a cashflow"),
            (TenantModules.Warehouse, "Warehouse (restricted)"),
            (TenantModules.Production, "Production (restricted)"),
        };
        var pills = names.Select(m =>
        {
            var on = active.Contains(m.Code);
            var cls = on ? "sw-pill sw-pill-on" : "sw-pill";
            return $"<span class=\"{cls}\">{(on ? "✓ " : "")}{E(m.Label)}</span>";
        });
        return $"<div class=\"sw-pills\">{string.Join("", pills)}</div>";
    }

    public static CommandResult Run(AppDatabase db, IBusinessContext<UserProfile> ctx, Tenant tenant, string action)
    {
        if (!CanManage(db, ctx, tenant))
            throw new BusinessException("You do not have permission to configure this company.");

        var act = (action ?? "").Trim().ToLowerInvariant();
        if (act.StartsWith("toggle-", StringComparison.Ordinal))
        {
            var mod = act["toggle-".Length..];
            if (mod is TenantModules.Goods or TenantModules.Services or TenantModules.Purchase or TenantModules.Finance)
            {
                var set = TenantModules.Parse(tenant.Modules);
                if (!set.Add(mod)) set.Remove(mod);
                tenant.Modules = TenantModules.Format(set);
                db.SaveChanges();
                return new CommandResult(true, null);
            }
        }

        switch (act)
        {
            case "ares":
                LoadFromAres(db, tenant);
                db.SaveChanges();
                return new CommandResult(true, "Company details imported from ARES.");
            case "step1":
                tenant.SetupStep = 1;
                db.SaveChanges();
                return new CommandResult(true, null);
            case "step2":
                SyncTenantName(tenant);
                if (string.IsNullOrWhiteSpace(tenant.Name))
                    throw new BusinessException("Enter the company name.");
                tenant.SetupStep = 2;
                db.SaveChanges();
                return new CommandResult(true, null);
            case "step3":
                tenant.SetupStep = 3;
                db.SaveChanges();
                return new CommandResult(true, null);
            case "ai":
                GenerateAiProposal(db, tenant);
                tenant.SetupStep = 3;
                db.SaveChanges();
                return new CommandResult(true, "AI has suggested an initial configuration.");
            case "finish":
                SyncTenantName(tenant);
                if (string.IsNullOrWhiteSpace(tenant.Name))
                    throw new BusinessException("Enter the company name.");
                tenant.SetupCompleted = true;
                tenant.SetupStep = 3;
                db.SaveChanges();
                return new RedirectResult(App.Urls.Pages.Today.Generate(), RedirectResult.Target.SameTab);
            default:
                throw new BusinessException($"Unknown wizard action: {action}");
        }
    }

    private static void SyncTenantName(Tenant tenant)
    {
        if (tenant.Settings != null && !string.IsNullOrWhiteSpace(tenant.Settings.Name))
            tenant.Name = tenant.Settings.Name.Trim();
    }

    private static void LoadFromAres(AppDatabase db, Tenant tenant)
    {
        var settings = tenant.Settings ?? throw new BusinessException("Company settings were not found.");
        var ico = Regex.Replace(settings.IdentificationNumber ?? "", @"\s+", "");
        if (!Regex.IsMatch(ico, @"^[0-9]{8}$"))
            throw new BusinessException("Enter a valid eight-digit company ID.");

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://ares.gov.cz/ekonomicke-subjekty-v-be/rest/ekonomicke-subjekty/{ico}");
            req.Headers.Accept.ParseAdd("application/json");
            using var res = AresHttp.SendAsync(req).GetAwaiter().GetResult();
            if (!res.IsSuccessStatusCode)
                throw new BusinessException("No matching company in ARES.");
            var doc = JsonNode.Parse(res.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            if (doc == null) throw new BusinessException("Invalid response from ARES.");

            settings.IdentificationNumber = ico;
            var name = doc["obchodniJmeno"]?.ToString();
            if (!string.IsNullOrWhiteSpace(name))
            {
                settings.Name = name.Trim();
                tenant.Name = name.Trim();
            }
            var dic = doc["dic"]?.ToString();
            if (!string.IsNullOrWhiteSpace(dic))
            {
                settings.VATIdentificationNumber = dic.Trim();
                var inv = db.InvoicingSettingsSet.FirstOrDefault(x => x.Tenant == tenant && x.IsDefault);
                if (inv != null) inv.PayVat = true;
            }
            var sidlo = doc["sidlo"];
            if (sidlo != null)
            {
                var street = sidlo["nazevUlice"]?.ToString() ?? sidlo["nazevCastiObce"]?.ToString() ?? sidlo["nazevObce"]?.ToString() ?? "";
                var cd = sidlo["cisloDomovni"]?.ToString() ?? "";
                var co = sidlo["cisloOrientacni"]?.ToString() ?? "";
                var num = string.IsNullOrEmpty(co) ? cd : $"{cd}/{co}";
                var fullStreet = string.IsNullOrWhiteSpace(num) ? street : $"{street} {num}".Trim();
                if (!string.IsNullOrWhiteSpace(fullStreet)) settings.Street = fullStreet;
                var city = sidlo["nazevObce"]?.ToString();
                if (!string.IsNullOrWhiteSpace(city)) settings.City = city.Trim();
                var psc = sidlo["psc"]?.ToString();
                if (!string.IsNullOrWhiteSpace(psc)) settings.PostalCode = psc.Trim();
                var countryCode = string.IsNullOrWhiteSpace(sidlo["kodStatu"]?.ToString()) ? "CZ" : sidlo["kodStatu"].ToString().Trim().ToUpperInvariant();
                var matchedCountry = Country.AllEntries.FirstOrDefault(c => string.Equals(c.Code, countryCode, StringComparison.OrdinalIgnoreCase));
                if (matchedCountry != null) settings.Country = matchedCountry;
            }
        }
        catch (BusinessException) { throw; }
        catch (Exception ex)
        {
            App.Log.Warning($"[SetupWizard] ARES lookup failed for {ico}: {ex.Message}");
            throw new BusinessException("ARES is unavailable. Enter the details manually.");
        }
    }

    private static void GenerateAiProposal(AppDatabase db, Tenant tenant)
    {
        var notes = (tenant.SetupNotes ?? "").Trim();
        using (AiGateway.Scope(db, tenant))
        {
            if (AiGateway.IsConfigured)
            {
                try
                {
                    var system = """
                        You are a FlowERP implementation consultant.
                        Based on the company description, return only valid JSON with this structure and no Markdown.
                        {
                          "goods": true/false,
                          "services": true/false,
                          "purchase": true/false,
                          "finance": true/false,
                          "needsWarehouseOrProduction": true/false,
                          "summary": "In 3 to 5 lines of English, explain the recommended modules and first steps (bank account, catalog, first job)."
                        }
                        """;
                    var user = $"Company: {tenant.Name}\nCompany ID: {tenant.Settings?.IdentificationNumber}\nVAT ID: {tenant.Settings?.VATIdentificationNumber}\nBusiness description:\n{(notes.Length > 0 ? notes : "Jobs, sales and invoicing")}";
                    var raw = AiGateway.Chat(system, user, "setup-wizard", temperature: 0.2, maxTokens: 900, json: true);
                    if (ApplyAiJson(tenant, raw))
                        return;
                }
                catch (Exception ex)
                {
                    App.Log.Warning($"[SetupWizard] AI proposal fell back to heuristics: {ex.Message}");
                }
            }
        }

        ApplyHeuristicProposal(tenant, notes);
    }

    private static bool ApplyAiJson(Tenant tenant, string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var clean = raw.Trim();
        var start = clean.IndexOf('{');
        var end = clean.LastIndexOf('}');
        if (start < 0 || end <= start) return false;
        try
        {
            var node = JsonNode.Parse(clean[start..(end + 1)]);
            if (node == null) return false;
            var current = TenantModules.Parse(tenant.Modules);
            var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (node["goods"]?.GetValue<bool>() == true) enabled.Add(TenantModules.Goods);
            if (node["services"]?.GetValue<bool>() == true) enabled.Add(TenantModules.Services);
            if (node["purchase"]?.GetValue<bool>() == true) enabled.Add(TenantModules.Purchase);
            if (node["finance"]?.GetValue<bool>() == true) enabled.Add(TenantModules.Finance);

            if (current.Contains(TenantModules.Warehouse)) enabled.Add(TenantModules.Warehouse);
            if (current.Contains(TenantModules.Production)) enabled.Add(TenantModules.Production);
            if (enabled.Count == 0) enabled.Add(TenantModules.Services);
            tenant.Modules = TenantModules.Format(enabled);

            var summary = node["summary"]?.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(summary)) return false;
            if (node["needsWarehouseOrProduction"]?.GetValue<bool>() == true && !current.Contains(TenantModules.Warehouse))
                summary += "\nAsk an administrator to enable Warehouse and Production.";
            tenant.SetupAiSummary = summary;
            return true;
        }
        catch { return false; }
    }

    private static void ApplyHeuristicProposal(Tenant tenant, string notes)
    {
        var low = (notes ?? "").ToLowerInvariant();
        var goods = low.Contains("goods") || low.Contains("shop") || low.Contains("wholesale") || low.Contains("manufactur") || low.Length == 0;
        var services = low.Contains("service") || low.Contains("job") || low.Contains("project") || low.Contains("consult") || low.Length == 0;
        var purchase = low.Contains("purchas") || low.Contains("supplier") || low.Contains("material") || goods;
        var finance = true;
        var wantsWarehouse = low.Contains("warehouse") || low.Contains("manufactur") || low.Contains("bill of materials");

        var current = TenantModules.Parse(tenant.Modules);
        var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (goods) enabled.Add(TenantModules.Goods);
        if (services) enabled.Add(TenantModules.Services);
        if (purchase) enabled.Add(TenantModules.Purchase);
        if (finance) enabled.Add(TenantModules.Finance);
        if (current.Contains(TenantModules.Warehouse)) enabled.Add(TenantModules.Warehouse);
        if (current.Contains(TenantModules.Production)) enabled.Add(TenantModules.Production);
        tenant.Modules = TenantModules.Format(enabled);

        var lines = new List<string>
        {
            $"Suggested modules for {tenant.Name} based on your business description.",
            "• Adjust the selection below.",
            "• Next, add a bank account in Settings, check VAT registration and add price list items."
        };
        if (wantsWarehouse && !current.Contains(TenantModules.Warehouse))
            lines.Add("• Ask an administrator to enable Warehouse and Production.");
        tenant.SetupAiSummary = string.Join("\n", lines);
    }

    public static string GuidesHtml() => """
        <div class="sw-guides">
          <div class="sw-guides-title">Next steps</div>
          <div class="sw-guides-grid">
            <a class="sw-guide-card" href="https://flowerp.com/docs/prvotni-nastaveni-ai" target="_blank" rel="noopener">
              <b>Initial setup</b>
              <span>Configure bank accounts, number series, VAT and jobs.</span>
            </a>
            <a class="sw-guide-card" href="https://flowerp.com/docs/spravce/uzivatele-role-a-tokeny" target="_blank" rel="noopener">
              <b>Add users</b>
              <span>Invite colleagues and assign roles.</span>
            </a>
            <a class="sw-guide-card" href="https://flowerp.com/docs/spravce/integrace-a-api" target="_blank" rel="noopener">
              <b>Connect FaktApp, Closeveo and Makej</b>
              <span>Connect invoicing, CRM and project management with partner tokens.</span>
            </a>
            <a class="sw-guide-card" href="https://flowerp.com/docs/uzivatel/ai-poradce-a-mcp" target="_blank" rel="noopener">
              <b>AI and MCP (/app/mcp)</b>
              <span>Use an AI assistant or your own MCP agent.</span>
            </a>
          </div>
        </div>
        """;

    private static string E(string s) => WebUtility.HtmlEncode(s ?? "");
}
