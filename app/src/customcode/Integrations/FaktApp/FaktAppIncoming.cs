namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FaktAppIncoming
{
    public static bool IsIncoming(Alfaveo.FaktApp.Client.Documents.Invoice dto)
    {
        var state = dto?.Data?.DocumentState;
        return state == Alfaveo.FaktApp.Client.Enum.DocumentState.IncomingNew
            || state == Alfaveo.FaktApp.Client.Enum.DocumentState.IncomingApproved
            || state == Alfaveo.FaktApp.Client.Enum.DocumentState.IncomingDeclined;
    }

    public static string Apply(AppDatabase db, Alfaveo.FaktApp.Client.Documents.Invoice dto, Tenant tenantOfList, bool ai = true)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.Id))
            return "ignored: a supplier invoice without its FaktApp id";

        if (tenantOfList == null)
            return "ignored: a supplier invoice without the tenant it is of (" + dto.Id + ")";

        using var origin = Origins.As(Origin.INTEGRATION, Origins.FaktApp);

        using var stamp = TenantContext.ForStamp(tenantOfList);
        var data = dto.Data;
        var number = (data?.DocumentNumber ?? "").Trim();

        var invoice = Scope.OfTenant(db, tenantOfList, db.IncomingInvoiceSet).FirstOrDefault(i => i.FaktAppID == dto.Id);

        var imported = invoice == null ? ImportedOf(db, tenantOfList, dto) : null;
        if (imported != null)
        {
            invoice = imported;
            invoice.FaktAppID = dto.Id;
        }
        var isNew = invoice == null;
        var tenant = invoice?.Tenant ?? tenantOfList;
        var currency = CurrencyOf(db, data, tenant);

        if (isNew)
        {
            var supplier = SupplierOf(db, tenant, dto.Partner, currency);
            invoice = db.IncomingInvoiceSet.Add(new IncomingInvoice
            {
                Tenant = tenant,
                TenantCode = tenant?.Code ?? "",
                Supplier = supplier,
                Number = number.Length > 0 ? number : "FA-" + dto.Id.Substring(0, Math.Min(8, dto.Id.Length)),
                IsMined = true,
                FaktAppID = dto.Id,
                Status = IncomingInvoiceStatus.NEW,
                Currency = currency,
                Note = "",
                SupplierNumber = "",
                VariableSymbol = "",
            });
        }
        else if (invoice.Supplier == null || (imported != null && !Scope.Belongs(db, invoice.Supplier.Company, tenant)))
            invoice.Supplier = SupplierOf(db, tenant, dto.Partner, currency);

        if (number.Length > 0)
        {
            invoice.Number = number;
            invoice.SupplierNumber = number;
        }
        invoice.VariableSymbol = (data?.VariableSymbol ?? "").Trim();
        var issued = ((DateTime?)data?.IssueDate ?? invoice.IssueDate ?? DateTime.Today).Date;
        invoice.IssueDate = issued;
        invoice.TaxPointDate = ((DateTime?)data?.TaxableDate ?? issued).Date;
        invoice.DueDate = ((DateTime?)data?.DueDate ?? issued).Date;
        invoice.Currency = currency ?? invoice.Currency;
        invoice.TotalWithoutTax = data?.TotalAmountWithoutTax ?? 0m;
        invoice.TotalWithTax = data?.TotalAmountWithTax ?? 0m;

        var (statusBefore, held, dateBefore) = (isNew ? null : invoice.Status, invoice.AmountPaid, invoice.PaidDate);
        FinanceLedger.RecordPayment(db, invoice, data?.PaidDate, FaktAppCallback.AmountOf(data?.PaymentStatus, data?.AmountPaid), InvoicePaymentSource.FAKTAPP);

        var removed = new HashSet<Guid>();
        var text = Lines(db, tenant, invoice, dto, removed, imported != null);
        if (text.Count > 0)
            invoice.Note = string.Join("; ", text);
        Pdf(invoice, dto);
        var status = StatusOf(dto);
        var changes = status != null && Changes(invoice, status);

        var booked = invoice.Status == IncomingInvoiceStatus.APPROVED || invoice.Status == IncomingInvoiceStatus.PAID;

        var classified = CostClassifier.Classify(db, invoice, ai);

        var rebook = booked && (!changes || status == IncomingInvoiceStatus.PAID);
        var costs = rebook ? PurchaseCases.Rebook(db, invoice, removed) : "";
        if (changes)
        {
            SetStatus(db, invoice, status, rebook ? new PurchaseCases.CostPlan() : PurchaseCases.PlanCostFor(db, invoice, status, removed));

            CostClassifier.SyncActivity(db, invoice);
        }

        RecordFaktAppChange(db, tenant, invoice, statusBefore, held, dateBefore, dto.Id, data);
        var result = $"supplier invoice {invoice.Number} of {invoice.Supplier?.Company?.Name ?? "?"} ({tenant?.Code}): {(isNew ? "recorded" : "updated")}, {invoice.Items.Count} line(s), status {invoice.Status?.Code}; {classified}{costs}";
        App.Log.Info("[FaktApp] " + result);
        return result;
    }

    public static void RecordFaktAppChange(AppDatabase db, Tenant tenant, IncomingInvoice invoice, IncomingInvoiceStatus statusBefore, decimal held, DateTime? dateBefore,
        string faktAppId, Alfaveo.FaktApp.Client.Documents.InvoiceData data)
    {
        if (db == null || invoice == null) return;
        var status = statusBefore != null && statusBefore.Code != invoice.Status?.Code;
        var amount = invoice.AmountPaid != held;
        var dateNow = Fin.RealOrNull(invoice.PaidDate)?.Date;
        var dateWas = Fin.RealOrNull(dateBefore)?.Date;
        var date = dateNow != dateWas;
        if (!status && !amount && !date) return;
        var company = invoice.Tenant ?? tenant;
        if (company == null)
        {
            App.Log.Warning($"[FaktApp] supplier invoice {invoice.Number} has no company: FaktApp's change of it has no journal entry.");
            return;
        }
        var code = invoice.Currency?.Code;
        var returned = statusBefore == IncomingInvoiceStatus.PAID && invoice.Status != IncomingInvoiceStatus.PAID;
        var lowered = invoice.AmountPaid < held || returned;
        var reason = lowered
            ? $"FaktApp lowered the paid amount of the supplier invoice from {Currencies.Format(held, code)} to {Currencies.Format(invoice.AmountPaid, code)}"
                + (returned ? $"; the invoice paid before is {invoice.Status?.Code} now." : ".")
            : $"FaktApp reports the supplier invoice paid {Currencies.Format(invoice.AmountPaid, code)} (before {Currencies.Format(held, code)}), status {statusBefore?.Code ?? "new"} -> {invoice.Status?.Code}.";
        App.Log.Info($"[FaktApp] supplier invoice {invoice.Number} ({company.Code}): {reason}");
        var was = new List<(string, object)>();
        var now = new List<(string, object)>();
        if (status) { was.Add(("Status", statusBefore.Code)); now.Add(("Status", invoice.Status?.Code)); }
        if (amount) { was.Add(("AmountPaid", held)); now.Add(("AmountPaid", invoice.AmountPaid)); }
        if (date) { was.Add(("PaidDate", dateWas)); now.Add(("PaidDate", dateNow)); }
        Journal.AppendOnce(db, company, Journal.CostInvoiceFaktApp, new JournalEntry
        {
            Origin = Origin.INTEGRATION,
            Actor = JournalUi.ActorFaktApp,
            Area = Area.COSTS,
            EntityType = nameof(IncomingInvoice),
            EntityId = invoice.Id.ToString(),
            RecordLabel = invoice.Number ?? "",
            Amount = invoice.AmountPaid,
            Before = Journal.Values(was.ToArray()),
            After = Journal.Values(now.ToArray()),
            Inputs = FaktAppCallback.Reported(faktAppId, data?.DocumentState, data?.PaymentStatus, data?.PaidDate, data?.AmountPaid, statusBefore?.Code, held, dateBefore),
            Reason = reason,
            Reversible = false,
            Correction = lowered ? App.Translations.MsgJournalCorrectionSupplierLowered : App.Translations.MsgJournalCorrectionSupplierFaktApp,
        });
    }

    public static string LoadFromFaktApp(AppDatabase db, Tenant tenant, int limit = 1000)
    {
        if (tenant == null)
            return string.Format(App.Translations.MsgIntFaktAppOff, "?");
        var target = OutgoingInvoiceDispatcher.TargetFor(db, tenant);
        if (!target.Enabled)
            return string.Format(App.Translations.MsgIntFaktAppOff, tenant?.Code);
        InvoiceService service;
        try { service = OutgoingInvoiceDispatcher.ServiceFor(target); }
        catch (Exception ex)
        {
            var detail = FaktAppShortList.Detail(ex);
            App.Log.Warning("[FaktApp] supplier invoices: FaktApp cannot be reached: " + detail);
            throw new BusinessException(string.Format(App.Translations.MsgIntFaktAppUnreachable, detail));
        }
        List<FaktAppShortList.Head> listed;
        var source = "";
        try
        {
            listed = FaktAppShortList.Of(target, "incomingInvoice", limit);
        }
        catch (Exception shortFailed)
        {
            App.Log.Warning($"[FaktApp] supplier invoices: the short list failed ({FaktAppShortList.Detail(shortFailed)}) - the full list instead.");
            try
            {
                listed = service.ListIncomingAsync(Math.Min(limit, 200)).GetAwaiter().GetResult()
                    .Where(d => FaktAppShortList.LoggedValidId(d.Id, "incomingInvoice"))
                    .Select(d => new FaktAppShortList.Head { Id = d.Id, Number = FaktAppShortList.NumberOf(d.Data?.DocumentNumber) }).ToList();
                source = " (full list)";
            }
            catch (Exception fullFailed)
            {
                App.Log.Warning($"[FaktApp] FaktApp lists no supplier invoices: short list {FaktAppShortList.Detail(shortFailed)}; full list {FaktAppShortList.Detail(fullFailed)}");
                throw new BusinessException(string.Format(App.Translations.MsgIntFaktAppNoList, FaktAppShortList.Detail(shortFailed), FaktAppShortList.Detail(fullFailed)));
            }
        }
        RemoveCopiesOfImported(db, tenant);
        var known = db.IncomingInvoiceSet.Where(i => i.FaktAppID != null && i.FaktAppID != "").Select(i => i.FaktAppID).ToList().ToHashSet();
        var loaded = new List<string>();
        var failed = new List<string>();
        foreach (var head in listed.Where(d => !string.IsNullOrEmpty(d.Id) && !known.Contains(d.Id)))
        {
            var label = head.Number.Length > 0 ? head.Number : head.Id;
            Alfaveo.FaktApp.Client.Documents.Invoice dto;
            try
            {
                dto = service.GetIncomingAsync(head.Id).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {

                var why = FaktAppShortList.Detail(ex);
                failed.Add($"{label}: {why}");
                App.Log.Warning($"[FaktApp] supplier invoice {head.Id} ({head.Number}) not loaded: {why}");
                continue;
            }
            if (!IsIncoming(dto))
                continue;
            try
            {

                Apply(db, dto, tenant, ai: false);

                db.SaveChanges();
                loaded.Add(label);
            }
            catch (Exception ex)
            {

                var why = FaktAppShortList.Detail(ex);
                App.Log.Warning($"[FaktApp] supplier invoice {head.Id} ({head.Number}) not loaded: {why} - the load stops, {loaded.Count} loaded before stay.");
                throw new BusinessException(string.Format(App.Translations.MsgIntFaktAppLoadStopped, loaded.Count, loaded.Count > 0 ? " (" + string.Join(", ", loaded) + ")" : "",
                    $"{label}: {why}", failed.Count > 0 ? string.Format(App.Translations.MsgIntFaktAppFailed, failed.Count, string.Join("; ", failed)) : ""));
            }
        }
        var knownCount = listed.Count(d => known.Contains(d.Id));
        var loadedList = loaded.Count > 0 ? " (" + string.Join(", ", loaded) + ")" : "";
        App.Log.Info($"[FaktApp] {listed.Count} supplier invoice(s) in FaktApp{source}, {knownCount} known, {loaded.Count} loaded{loadedList}"
            + (failed.Count > 0 ? $", {failed.Count} failed: " + string.Join("; ", failed) : "") + ".");

        return string.Format(App.Translations.MsgIntFaktAppLoaded, listed.Count, source.Length > 0 ? " " + App.Translations.MsgIntFaktAppFullList : "", knownCount, loaded.Count, loadedList,
            failed.Count > 0 ? string.Format(App.Translations.MsgIntFaktAppFailed, failed.Count, string.Join("; ", failed)) : "");
    }

    private static IQueryable<IncomingInvoice> WithoutFaktAppId(AppDatabase db, Tenant tenant) =>
        Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.FaktAppID == null || i.FaktAppID == "" || i.FaktAppID == FaktAppHandoff.ImportedMarker);

    private static IncomingInvoice ImportedOf(AppDatabase db, Tenant tenant, Alfaveo.FaktApp.Client.Documents.Invoice dto)
    {
        var number = (dto.Data?.DocumentNumber ?? "").Trim();
        if (number.Length == 0) return null;
        var total = dto.Data?.TotalAmountWithTax ?? 0m;
        var declined = dto.Data?.DocumentState == Alfaveo.FaktApp.Client.Enum.DocumentState.IncomingDeclined;
        return WithoutFaktAppId(db, tenant).Where(i => i.Number == number).ToList()
            .Where(i => SameSupplier(SupplierCompany(i), dto.Partner?.IdentificationNumber, dto.Partner?.Name))
            .Where(i => !declined || Math.Abs(InvoiceAmounts.Of(i).Gross - total) <= 1m)
            .OrderBy(i => Math.Abs(InvoiceAmounts.Of(i).Gross - total)).FirstOrDefault();
    }

    private static Company SupplierCompany(IncomingInvoice invoice) => (invoice.Supplier ?? invoice.Purchase?.Supplier)?.Company;

    private static bool SameSupplier(Company company, string ico, string name) => company != null
        && (Norm(ico).Length > 0 && Norm(company.IdentificationNumber).Length > 0
            ? Norm(company.IdentificationNumber) == Norm(ico)
            : string.Equals((company.Name ?? "").Trim(), (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

    private static void RemoveCopiesOfImported(AppDatabase db, Tenant tenant)
    {
        var removed = new List<string>();
        foreach (var imported in WithoutFaktAppId(db, tenant).Where(i => i.Number != null && i.Number != "").ToList())
        {
            var number = imported.Number;
            var company = SupplierCompany(imported);
            var copies = Scope.OfTenant(db, tenant, db.IncomingInvoiceSet).Where(i => i.Number == number).ToList()
                .Where(i => FaktAppCallback.InFaktApp(i.FaktAppID) && SameSupplier(SupplierCompany(i), company?.IdentificationNumber, company?.Name));
            foreach (var copy in copies)
            {
                var id = copy.Id;
                foreach (var x in db.BankMovementSet.Where(x => x.IncomingInvoice.Id == id).ToList()) x.IncomingInvoice = imported;
                foreach (var x in db.CommunicationSet.Where(x => x.IncomingInvoice.Id == id).ToList()) x.IncomingInvoice = imported;
                foreach (var x in db.InvoicePaymentSet.Where(x => x.IncomingInvoice.Id == id).ToList()) db.InvoicePaymentSet.Delete(x);
                foreach (var x in db.FinanceEntrySet.Where(x => x.IncomingInvoice.Id == id).ToList()) db.FinanceEntrySet.Delete(x);
                foreach (var x in db.SalesOrderCostSet.Where(x => x.IncomingInvoice.Id == id).ToList()) db.SalesOrderCostSet.Delete(x);
                foreach (var x in db.ActivitySet.Where(x => x.IncomingInvoice.Id == id).ToList()) db.ActivitySet.Delete(x);
                db.IncomingInvoiceSet.Delete(copy);
                removed.Add(number);
            }
        }
        if (removed.Count == 0) return;
        db.SaveChanges();
        App.Log.Info($"[FaktApp] {removed.Count} supplier invoice(s) of {tenant?.Code} recorded next to the imported ones removed: {string.Join(", ", removed)}.");
    }

    private static Supplier SupplierOf(AppDatabase db, Tenant tenant, Alfaveo.FaktApp.Client.Shared.Contact partner, Currency currency)
    {
        var name = (partner?.Name ?? "").Trim();
        var ico = Norm(partner?.IdentificationNumber);
        var dic = Norm(partner?.VATIdentificationNumber);
        var companies = Scope.OfTenant(db, tenant, db.CompanySet).ToList();
        var company = (dic.Length > 0 ? companies.FirstOrDefault(c => Norm(c.VATIdentificationNumber) == dic) : null)
            ?? (ico.Length > 0 ? companies.FirstOrDefault(c => Norm(c.IdentificationNumber) == ico) : null)
            ?? (ico.Length == 0 && dic.Length == 0 && name.Length > 0 ? companies.FirstOrDefault(c => string.Equals((c.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)) : null);
        if (company == null)
        {
            company = db.CompanySet.Add(new Company
            {
                Tenant = tenant,
                TenantCode = tenant?.Code ?? "",
                Name = name.Length > 0 ? name : "Supplier " + (partner?.IdentificationNumber ?? "?"),
                IdentificationNumber = partner?.IdentificationNumber ?? "",
                VATIdentificationNumber = partner?.VATIdentificationNumber ?? "",
                Email = partner?.Email ?? "",
                BillingCity = partner?.City ?? "",
                BillingPostalCode = partner?.PostalCode ?? "",
                IsSupplier = true,
                ReviewStatus = ReviewStatus.IS_UNKNOWN,
            });
            App.Log.Info($"[FaktApp] supplier {company.Name} ({company.IdentificationNumber}) created in {tenant?.Code}.");
        }
        var supplier = company.Supplier ?? db.SupplierSet.Add(new Supplier { Company = company, Currency = currency ?? tenant?.DefaultCurrency ?? db.CurrencySet.FirstOrDefault(c => c.IsDefault) });
        company.Supplier = supplier;
        company.IsSupplier = true;
        return supplier;
    }

    private static List<string> Lines(AppDatabase db, Tenant tenant, IncomingInvoice invoice, Alfaveo.FaktApp.Client.Documents.Invoice dto, ISet<Guid> removed, bool imported)
    {
        var texts = new List<string>();
        var accounts = new Dictionary<string, FaktAppAccount>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>();
        var units = db.UnitOfMeasureSet.ToList();
        var documentAccount = (dto.Data?.DebitAccount_MD ?? "").Trim();
        foreach (var l in dto.LineItems ?? Enumerable.Empty<Alfaveo.FaktApp.Client.Documents.LineItem>())
        {
            var name = (l.Description ?? "").Trim();
            var quantity = l.Quantity ?? 0m;
            var net = l.TotalPriceWithoutTax ?? (quantity * (l.UnitPrice ?? 0m));
            if (quantity == 0m && net == 0m)
            {
                if (name.Length > 0) texts.Add(name);
                continue;
            }
            if (quantity == 0m) quantity = 1m;
            var line = !string.IsNullOrEmpty(l.Id) ? invoice.Items.FirstOrDefault(i => i.FaktAppID == l.Id) : null;
            if (line == null && imported && !string.IsNullOrEmpty(l.Id))
            {
                line = invoice.Items.FirstOrDefault(i => string.IsNullOrEmpty(i.FaktAppID) && Math.Abs(i.Quantity * i.UnitPrice * (1m - i.DiscountPercent / 100m) - net) <= 1m);
                if (line != null) line.FaktAppID = l.Id;
            }
            if (line == null)
            {
                line = db.IncomingInvoiceItemSet.Add(new IncomingInvoiceItem
                {
                    Invoice = invoice,
                    FaktAppID = l.Id ?? "",
                    Description = "",
                    IsMined = true,
                    ReviewStatus = ReviewStatus.IS_UNKNOWN,
                    Classification = CostClassification.NONE,
                    ClassificationNote = "",
                    UnitStringToResolve = "",
                });
                invoice.Items.Add(line);
            }
            if (!string.IsNullOrEmpty(l.Id)) seen.Add(l.Id);
            line.Name = name.Length > 0 ? name : (dto.Data?.DocumentNumber ?? "Line");
            line.Description = (l.Note ?? "").Trim();
            line.Quantity = quantity;
            line.UnitPrice = Math.Round(net / quantity, 4);
            line.DiscountPercent = 0m;
            line.TaxType = TaxOf(l.TaxRate ?? 0m);
            var symbol = (l.SnapshotUnitShortcut ?? "").Trim();
            line.UnitOfMeasure = units.FirstOrDefault(u => symbol.Length > 0 && string.Equals(u.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                ?? line.UnitOfMeasure ?? units.FirstOrDefault(u => u.DefaultForDocument) ?? units.FirstOrDefault()
                ?? throw new BusinessException("FlowERP has no unit of measure.");
            var code = (l.DebitAccount_MD ?? "").Trim();
            line.Account = AccountOf(db, tenant, code.Length > 0 ? code : documentAccount, accounts) ?? line.Account;
        }

        foreach (var gone in invoice.Items.Where(i => (imported || !string.IsNullOrEmpty(i.FaktAppID)) && seen.Count > 0 && !seen.Contains(i.FaktAppID ?? "")).ToList())
        {
            db.IncomingInvoiceItemSet.Delete(gone);

            removed.Add(gone.Id);
        }
        return texts;
    }

    private static FaktAppAccount AccountOf(AppDatabase db, Tenant tenant, string code, Dictionary<string, FaktAppAccount> cache)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;
        if (cache.TryGetValue(code, out var cached))
            return cached;
        var account = Scope.OfTenant(db, tenant, db.FaktAppAccountSet).FirstOrDefault(a => a.Code == code)
            ?? db.FaktAppAccountSet.Add(new FaktAppAccount { Tenant = tenant, TenantCode = tenant?.Code ?? "", Code = code, Name = "", Archived = false });
        cache[code] = account;
        return account;
    }

    private static void Pdf(IncomingInvoice invoice, Alfaveo.FaktApp.Client.Documents.Invoice dto)
    {
        var file = dto.File;
        if (file == null || string.IsNullOrEmpty(file.Name) || file.Content == null || file.Content.Length == 0)
            return;
        try
        {
            var last = invoice.Document?.GetLatestRevision();
            if (last != null && last.Content != null && last.Content.Length == file.Content.Length && last.Content.SequenceEqual(file.Content))
                return;
        }
        catch (Exception) { }
        invoice.Document.AddRevision(file.Name, file.Content);
    }

    private static IncomingInvoiceStatus StatusOf(Alfaveo.FaktApp.Client.Documents.Invoice dto)
    {
        var state = dto.Data?.DocumentState;
        if (state == Alfaveo.FaktApp.Client.Enum.DocumentState.IncomingDeclined)
            return IncomingInvoiceStatus.CANCELLED;
        if (dto.Data?.PaymentStatus == Alfaveo.FaktApp.Client.Enum.InvoicePaymentStatus.Paid)
            return IncomingInvoiceStatus.PAID;
        if (state == Alfaveo.FaktApp.Client.Enum.DocumentState.IncomingApproved)
            return IncomingInvoiceStatus.APPROVED;
        return state == Alfaveo.FaktApp.Client.Enum.DocumentState.IncomingNew ? IncomingInvoiceStatus.NEW : null;
    }

    public static void SetStatus(AppDatabase db, IncomingInvoice invoice, IncomingInvoiceStatus status, PurchaseCases.CostPlan plan = null)
    {
        if (!Changes(invoice, status))
            return;
        App.Log.Info($"[FaktApp] supplier invoice {invoice.Number}: {invoice.Status?.Code} -> {status.Code}.");
        PurchaseCases.ApplyStatus(db, invoice, status, plan);
    }

    public static bool Changes(IncomingInvoice invoice, IncomingInvoiceStatus status) =>
        invoice.Status != status && !(invoice.Status == IncomingInvoiceStatus.PAID && status != IncomingInvoiceStatus.CANCELLED);

    private static Currency CurrencyOf(AppDatabase db, Alfaveo.FaktApp.Client.Documents.InvoiceData data, Tenant tenant)
    {
        string code = null;
        if (data?.Currency != null && Alfaveo.FaktApp.Client.Enum.CurrencyMap.Map.TryGetValue(data.Currency.Value, out var info))
            code = info.Code;
        code = (code ?? "").Trim().ToUpperInvariant();
        return (code.Length > 0 ? db.CurrencySet.FirstOrDefault(c => c.Code == code) : null)
            ?? tenant?.DefaultCurrency ?? db.CurrencySet.FirstOrDefault(c => c.IsDefault) ?? db.CurrencySet.FirstOrDefault();
    }

    private static TaxType TaxOf(decimal rate) =>
        TaxType.AllEntries.Where(t => t.CZ && t.VATRate == rate).OrderBy(t => t.Code.StartsWith("STANDARD") ? 0 : 1).FirstOrDefault()
        ?? (rate == 0m ? TaxType.EXEMPT_FROM_TAX : TaxType.STANDARD_RATE_21);

    public static string Norm(string s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
}
