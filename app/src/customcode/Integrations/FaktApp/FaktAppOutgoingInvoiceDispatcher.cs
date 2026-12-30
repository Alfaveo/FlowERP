namespace FlowERP;

using System.Net.Http;
using System.Text;
using System.Text.Json;
using Alfaveo.FaktApp.Client;

public static class OutgoingInvoiceDispatcher
{
    private static InvoiceService FeatureService => App.Services.GetRequiredService<InvoiceService>();

    public static Func<string, bool> FailAfterIssueFor;

    public static PartnerTargets.Target TargetFor(AppDatabase db, OutgoingInvoice invoice) =>
        PartnerTargets.For(db, PartnerTargets.TenantOf(db, invoice), IntegrationPartner.FAKTAPP);

    public static PartnerTargets.Target TargetFor(AppDatabase db, Tenant tenant) =>
        PartnerTargets.For(db, tenant, IntegrationPartner.FAKTAPP);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, InvoiceService> TenantServices =
        new System.Collections.Concurrent.ConcurrentDictionary<string, InvoiceService>();

    public static InvoiceService ServiceFor(PartnerTargets.Target target)
    {
        OutboundUrls.RequireTestMode(target.Url, "FaktApp");
        OutboundUrls.Require(target.Url, "FaktApp", target);
        return TenantServices.GetOrAdd(target.Url + "|" + target.Key, _ => new InvoiceService(
            Alfaveo.FaktApp.Client.Client.FaktAppClientFactory.Create(opts =>
            {
                opts.BaseUrl = new Uri(target.Url);
                opts.Timeout = TimeSpan.FromSeconds(30);
                opts.Auth = new Alfaveo.FaktApp.Client.Client.Configuration.ApiKeyHeader { Value = target.Key };
            })));
    }

    public static bool ShouldDispatch(AppDatabase db, OutgoingInvoice invoice) =>
        invoice != null && invoice.FaktAppID != FaktAppHandoff.ImportedMarker && TargetFor(db, invoice).Enabled
        && (!string.IsNullOrEmpty(invoice.FaktAppID) || (invoice.Status == OutgoingInvoiceStatus.ISSUED && !Origins.IsImport(invoice)));

    public static void CreateOrUpdateInvoice(OutgoingInvoice invoiceToExport, AppDatabase db)
    {
        if (!ShouldDispatch(db, invoiceToExport))
        {
            App.Log.Debug($"Invoice {invoiceToExport?.Number} not sent to FaktApp (status {invoiceToExport?.Status?.Code}, FaktApp of its tenant off).");
            return;
        }
        var isNew = String.IsNullOrEmpty(invoiceToExport.FaktAppID);
        if (!isNew && invoiceToExport.Status == OutgoingInvoiceStatus.CANCELLED && FaktAppCallback.CancelledInFaktApp(invoiceToExport))
        {

            App.Log.Debug($"Invoice {invoiceToExport.Number} was cancelled by FaktApp ({invoiceToExport.FaktAppID}) - the cancel not sent back.");
            return;
        }
        var InvoiceService = ServiceFor(TargetFor(db, invoiceToExport));

        var dto = InvoiceToFaktAppMapper.InvoiceToFaktAppDTO(db, invoiceToExport);
        App.Log.Debug("DTO for Create/Edit", dto);

        if (isNew)
        {

            if (!IssueInFaktApp && invoiceToExport.Status != OutgoingInvoiceStatus.CANCELLED)
                dto.Data.DocumentState = Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingDraft;
            Create(db, TargetFor(db, invoiceToExport), InvoiceService, dto, invoiceToExport, issue: IssueInFaktApp && invoiceToExport.Status == OutgoingInvoiceStatus.ISSUED);
        }
        else if (invoiceToExport.Status == OutgoingInvoiceStatus.CANCELLED)
        {

            dto.Id = invoiceToExport.FaktAppID;
            PushState(InvoiceService, dto, invoiceToExport);
        }
        else
        {

            App.Log.Debug($"Invoice {invoiceToExport.Number} is in FaktApp ({invoiceToExport.FaktAppID}) - FlowERP's change ({invoiceToExport.Status?.Code}) not sent there.");
        }
    }

    public static void HandOverDraft(OutgoingInvoice invoice, AppDatabase db)
    {
        if (invoice == null || invoice.Status != OutgoingInvoiceStatus.DRAFT || !string.IsNullOrEmpty(invoice.FaktAppID))
            throw new InvalidOperationException($"Invoice {invoice?.Number} is not a draft outside FaktApp.");
        var target = TargetFor(db, invoice);
        if (!target.Enabled)
            throw new InvalidOperationException($"FaktApp is off for the tenant of invoice {invoice.Number}.");
        var dto = InvoiceToFaktAppMapper.InvoiceToFaktAppDTO(db, invoice);
        App.Log.Debug("DTO for the draft hand-over", dto);
        Create(db, target, ServiceFor(target), dto, invoice, issue: false);
    }

    public static readonly bool IssueInFaktApp = false;

    public static void HandOverIssued(OutgoingInvoice invoice, AppDatabase db)
    {
        if (invoice == null || !string.IsNullOrEmpty(invoice.FaktAppID))
            throw new InvalidOperationException($"Invoice {invoice?.Number} is in FaktApp already.");
        var target = TargetFor(db, invoice);
        if (!target.Enabled)
            throw new InvalidOperationException($"FaktApp is off for the tenant of invoice {invoice.Number}.");
        var dto = InvoiceToFaktAppMapper.InvoiceToFaktAppDTO(db, invoice);
        dto.Data.DocumentState = IssueInFaktApp
            ? Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingIssued
            : Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingDraft;
        App.Log.Debug("DTO for the hand-over of an issued invoice", dto);
        Create(db, target, ServiceFor(target), dto, invoice, issue: IssueInFaktApp);
    }

    public sealed class NotIssuedInFaktApp : InvalidOperationException
    {
        public string FaktAppId { get; }
        public bool Confirmed { get; }

        public NotIssuedInFaktApp(string faktAppId, string number, Exception inner, bool confirmed)
            : base(confirmed
                ? $"FaktApp holds invoice {number} as its draft {faktAppId} and did not issue it ({FaktAppShortList.Detail(inner)})."
                : $"The issue and the mail of invoice {number} are not confirmed: FaktApp's document {faktAppId} does not read issued ({FaktAppShortList.Detail(inner)}). Check the document in FaktApp and do not edit the draft; the next issue takes FaktApp's document over without issuing it twice.", inner)
        {
            FaktAppId = faktAppId;
            Confirmed = confirmed;
        }
    }

    public sealed class OlderDraftInFaktApp : InvalidOperationException
    {
        public string FaktAppId { get; }

        public OlderDraftInFaktApp(string faktAppId, string number, string what)
            : base($"FaktApp holds an older draft {faktAppId} of invoice {number} ({what} differ from the invoice now): delete it in FaktApp, then issue the invoice again.")
        {
            FaktAppId = faktAppId;
        }
    }

    public sealed class TakeoverFailed : BusinessException
    {

        public bool Applied { get; }

        public TakeoverFailed(string faktAppId, string number, Exception inner)
            : base($"FaktApp has issued invoice {number} as its document {faktAppId}, but FlowERP could not take that document over: nothing was saved, the invoice stays as it was. Try the issue again; if it keeps failing, the server log names the reason.", inner)
        {
            Applied = true;
        }

        public TakeoverFailed(string faktAppId, string number, string why)
            : base($"FaktApp has issued and sent invoice {number} as its document {faktAppId}, but FlowERP does not take that document over: {why} Fix it (in FaktApp or here), then issue the invoice again; until then it stays a draft here.")
        {
            Applied = false;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, object> Gates = new System.Collections.Concurrent.ConcurrentDictionary<Guid, object>();

    private static Alfaveo.FaktApp.Client.Documents.Invoice Create(AppDatabase db, PartnerTargets.Target target, InvoiceService service, Alfaveo.FaktApp.Client.Documents.OutgoingInvoice dto, OutgoingInvoice invoiceToExport, bool issue)
    {
        lock (Gates.GetOrAdd(invoiceToExport.Id, _ => new object()))
            return CreateUnderGate(db, target, service, dto, invoiceToExport, issue);
    }

    private static Alfaveo.FaktApp.Client.Documents.Invoice ReadOrNull(InvoiceService service, string id)
    {
        try { return service.GetOutgoingAsync(id).GetAwaiter().GetResult(); }
        catch (Exception ex) { App.Log.Warning($"[FaktApp] document {id} not read: {FaktAppShortList.Detail(ex)}"); return null; }
    }

    private static string Differs(Alfaveo.FaktApp.Client.Documents.Invoice ours, Alfaveo.FaktApp.Client.Documents.Invoice theirs)
    {

        string Key(Alfaveo.FaktApp.Client.Documents.LineItem l) => (l.ExternalId ?? "").Trim().ToLowerInvariant();
        bool Same(Alfaveo.FaktApp.Client.Documents.LineItem a, Alfaveo.FaktApp.Client.Documents.LineItem b) =>
            (a.Quantity ?? 0m) == (b.Quantity ?? 0m) && (a.UnitPrice ?? 0m) == (b.UnitPrice ?? 0m)
            && (a.Discount ?? 0m) == (b.Discount ?? 0m) && (a.TaxRate ?? 0m) == (b.TaxRate ?? 0m) && Equals(a.TaxType, b.TaxType)
            && (a.Description ?? "").Trim() == (b.Description ?? "").Trim();
        List<Alfaveo.FaktApp.Client.Documents.LineItem> LinesOf(Alfaveo.FaktApp.Client.Documents.Invoice d) =>
            (d?.LineItems ?? Enumerable.Empty<Alfaveo.FaktApp.Client.Documents.LineItem>()).Where(l => l != null).ToList();
        var mine = LinesOf(ours);
        var theirsLines = LinesOf(theirs);
        if (mine.Count != theirsLines.Count) return "its lines";
        foreach (var line in mine)
        {
            var other = theirsLines.Where(l => Key(l) == Key(line)).ToList();
            if (Key(line).Length == 0 || other.Count != 1 || !Same(other[0], line)) return "its lines";
        }
        if (theirs?.Data?.Currency != null && ours?.Data?.Currency != theirs.Data.Currency) return "its currency";
        var theirIco = (theirs?.Partner?.IdentificationNumber ?? "").Trim();
        if (theirIco.Length > 0 && theirIco != (ours?.Partner?.IdentificationNumber ?? "").Trim()) return "its customer";
        return null;
    }

    private static Alfaveo.FaktApp.Client.Documents.Invoice CreateUnderGate(AppDatabase db, PartnerTargets.Target target, InvoiceService service, Alfaveo.FaktApp.Client.Documents.OutgoingInvoice dto, OutgoingInvoice invoiceToExport, bool issue)
    {
        var existing = Existing(target, invoiceToExport);
        Alfaveo.FaktApp.Client.Documents.Invoice created;
        if (existing != null)
        {
            App.Log.Warning($"[FaktApp] invoice {invoiceToExport.Number}: FaktApp has it already as {existing.Id} ({existing.Number}) - taken, not created again.");
            created = service.GetOutgoingAsync(existing.Id).Result;
            if (created != null && string.IsNullOrEmpty(created.Id)) created.Id = existing.Id;

            var what = issue && created?.Data?.DocumentState != Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingIssued ? Differs(dto, created) : null;
            if (what != null)
            {
                App.Log.Warning($"[FaktApp] invoice {invoiceToExport.Number}: FaktApp's draft {created.Id} differs from it ({what}) - not issued.");
                throw new OlderDraftInFaktApp(created.Id, invoiceToExport.Number, what);
            }
        }
        else
            created = service.CreateOutgoingAsync(dto).Result;
        App.Log.Debug("Response from FaktApp Create/Edit", created);

        var takenOver = existing != null && created?.Data?.DocumentState == Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingIssued;

        if (issue && created.Data?.DocumentState != Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingIssued)
        {
            dto.Id = created.Id;
            dto.Data.DocumentState = Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingIssued;
            Exception failed = null;
            try { PushState(service, dto, invoiceToExport); }
            catch (Exception ex) { failed = ex; }

            var issued = ReadIssued(service, created.Id);
            if (issued?.Data?.DocumentState != Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingIssued)
            {

                var confirmed = failed != null && Refused(failed) && issued?.Data?.DocumentState == Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingDraft;
                var why = failed ?? new InvalidOperationException("FaktApp took the issue, but its document does not read issued yet");

                var read = issued == null ? "not readable" : issued.Data == null ? "read without its state" : Convert.ToString(issued.Data.DocumentState);
                App.Log.Warning($"[FaktApp] invoice {invoiceToExport.Number}: FaktApp's document {created.Id} not issued ({(confirmed ? "refused" : "not confirmed")}, FaktApp reads it: {read}) - nothing kept, the next attempt takes it over or issues it: {FaktAppShortList.Detail(why)}");
                throw new NotIssuedInFaktApp(created.Id, invoiceToExport.Number, why, confirmed);
            }
            if (failed != null)
                App.Log.Warning($"[FaktApp] invoice {invoiceToExport.Number}: the answer of its issue was lost, FaktApp's document {created.Id} reads issued.");
            if (string.IsNullOrEmpty(issued.Id)) issued.Id = created.Id;
            created = issued;
        }

        var draftBefore = takenOver && WasDraft(db, invoiceToExport);
        if (takenOver)
        {

            string refused;
            try
            {
                FaktAppCallback.CheckBeforeApply(db, invoiceToExport, created);
                refused = draftBefore && invoiceToExport.Status != OutgoingInvoiceStatus.DRAFT ? FaktAppSplit.RefusalOf(db, invoiceToExport, created.LineItems) : null;
            }
            catch (BusinessException ex) { refused = ex.Message; }
            if (refused != null)
            {
                App.Log.Warning($"[FaktApp] invoice {invoiceToExport.Number}: FaktApp's issued document {created.Id} is not taken over - {refused}");
                throw new TakeoverFailed(created.Id, invoiceToExport.Number, refused);
            }
        }

        invoiceToExport.FaktAppID = created.Id;
        var document = created;
        var number = invoiceToExport.Number;
        void Step(string what, Action step)
        {
            try { step(); }
            catch (Exception ex) { App.Log.Error($"[FaktApp] invoice {number}: FaktApp has it as {document.Id}; its {what} after the hand-over failed here: {(ex.InnerException ?? ex).Message}", ex); }
        }
        if (takenOver)
        {

            Step("journal entry", () => JournalHandOver(db, invoiceToExport, document.Id));
            Step("line ids", () => TakeLineIds(invoiceToExport, document));
            InvoiceStoredFields.NumberedByCode(invoiceToExport, document.Data?.DocumentNumber);
            try { App.Log.Info($"[FaktApp] invoice {number}: FaktApp's issued document {document.Id} taken over - {FaktAppCallback.ApplyDocument(db, invoiceToExport, document, read: true, draftBefore: draftBefore)}"); }
            catch (Exception ex)
            {
                App.Log.Error($"[FaktApp] invoice {number}: the takeover of FaktApp's issued document {document.Id} failed while applying it - the command saves none of it", ex);
                throw new TakeoverFailed(document.Id, number, ex);
            }
            return created;
        }
        Step("number", () =>
        {
            if (!string.IsNullOrWhiteSpace(document.Data?.DocumentNumber))
            {
                invoiceToExport.Number = document.Data.DocumentNumber;

                InvoiceStoredFields.NumberedByCode(invoiceToExport, document.Data.DocumentNumber);
            }
        });
        Step("journal entry", () => JournalHandOver(db, invoiceToExport, document.Id));

        Step("PDF", () =>
        {
            if (issue && FailAfterIssueFor != null && FailAfterIssueFor(number ?? ""))
                throw new InvalidOperationException("a failure the test instance forces after FaktApp issued the invoice");
            if (document.File != null && !string.IsNullOrEmpty(document.File.Name) && document.File.Content != null && document.File.Content.Length > 0)
                invoiceToExport.Document.AddRevision(document.File.Name, document.File.Content);
        });
        Step("line ids", () => TakeLineIds(invoiceToExport, document));
        return created;
    }

    private static bool WasDraft(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice.Status == OutgoingInvoiceStatus.DRAFT)
            return true;
        var id = invoice.Id;
        return db.OutgoingInvoiceSet.Where(i => i.Id == id && i.Status == OutgoingInvoiceStatus.DRAFT).Select(i => i.Id).Any();
    }

    private static void TakeLineIds(OutgoingInvoice invoice, Alfaveo.FaktApp.Client.Documents.Invoice document)
    {
        var remainingLineItems = document.LineItems?.Where(l => l != null).ToList() ?? new List<Alfaveo.FaktApp.Client.Documents.LineItem>();
        var open = invoice.Items.Where(item => string.IsNullOrEmpty(item.FaktAppID)).ToList();
        foreach (var item in open.ToList())
        {
            var exact = remainingLineItems.FirstOrDefault(i => i.ExternalId == item.Id.ToString());
            if (exact == null)
                continue;
            item.FaktAppID = exact.Id;
            remainingLineItems.Remove(exact);
            open.Remove(item);
        }
        foreach (var item in open)
        {
            var byText = remainingLineItems.Where(i => i.Description == item.Name).ToList();
            var match = byText.Count == 1 ? byText[0] : null;
            if (match == null)
                continue;
            item.FaktAppID = match.Id;
            remainingLineItems.Remove(match);
        }
    }

    private static Alfaveo.FaktApp.Client.Documents.Invoice ReadIssued(InvoiceService service, string id)
    {
        var read = ReadOrNull(service, id);
        if (read?.Data?.DocumentState == Alfaveo.FaktApp.Client.Enum.DocumentState.OutgoingIssued)
            return read;
        System.Threading.Thread.Sleep(1000);
        return ReadOrNull(service, id) ?? read;
    }

    private static bool Refused(Exception ex)
    {
        var e = ex is AggregateException agg && agg.InnerException != null ? agg.InnerException : ex;
        if (e is Alfaveo.FaktApp.Client.Client.Http.FaktAppApiException api)
        {
            var status = (int)api.StatusCode;
            return status >= 400 && status < 500 && status != 408 && status != 429;
        }
        return false;
    }

    private static void JournalHandOver(AppDatabase db, OutgoingInvoice invoice, string faktAppId)
    {
        if (db == null || invoice == null)
            return;
        if (invoice.Tenant == null)
        {
            App.Log.Info($"[Journal] invoice {invoice.Number} handed to FaktApp has no tenant: not in the journal.");
            return;
        }

        Journal.AppendOnce(db, invoice.Tenant, Journal.InvoiceFaktApp, new JournalEntry
        {
            Origin = Origin.INTEGRATION,
            Actor = JournalUi.ActorFaktApp,
            Area = Area.INVOICING,
            EntityType = nameof(OutgoingInvoice),
            EntityId = invoice.Id.ToString(),
            RecordLabel = invoice.Number ?? "",
            Reason = $"Handed to FaktApp as its document {faktAppId} ({invoice.Status?.Code}).",

            Reversible = false,
            Correction = App.Translations.MsgJournalCorrectionFaktApp,
        });
    }

    private static FaktAppShortList.Head Existing(PartnerTargets.Target target, OutgoingInvoice invoice)
    {
        var id = invoice.Id.ToString();
        List<FaktAppShortList.Head> heads;
        try { heads = FaktAppShortList.All(target, "outgoingInvoice"); }
        catch (Exception ex)
        {
            var detail = FaktAppShortList.Detail(ex);
            App.Log.Warning($"[FaktApp] invoice {invoice.Number}: FaktApp's documents not read before the create ({detail}) - not handed over.");
            throw new InvalidOperationException($"FaktApp's documents could not be checked before the hand-over of invoice {invoice.Number} ({detail}).", ex);
        }
        var found = heads.FirstOrDefault(h => !h.Skipped && string.Equals(h.ExternalId, id, StringComparison.OrdinalIgnoreCase));
        if (found != null)
            return found;
        if (heads.Any(h => h.Skipped && string.Equals(h.ExternalId, id, StringComparison.OrdinalIgnoreCase)))
        {
            App.Log.Warning($"[FaktApp] invoice {invoice.Number}: FaktApp has it already under an id that is no FaktApp id (logged by the short list) - not handed over.");
            throw new InvalidOperationException(string.Format(App.Translations.MsgIntFaktAppHasItOddId, invoice.Number));
        }
        if (heads.Any(h => h.Skipped && h.ExternalId.Length == 0))
        {
            App.Log.Warning($"[FaktApp] invoice {invoice.Number}: FaktApp lists a document under an id that is no FaktApp id and without FlowERP's external id - nothing proves it is not this invoice, not handed over.");
            throw new InvalidOperationException(string.Format(App.Translations.MsgIntFaktAppListUnprovable, invoice.Number));
        }
        return null;
    }

    private static void PushState(InvoiceService service, Alfaveo.FaktApp.Client.Documents.Invoice dto, OutgoingInvoice invoice)
    {
        App.Log.Info($"[FaktApp] invoice {invoice.Number}: state {dto.Data.DocumentState} -> FaktApp {dto.Id}");
        service.UpdateOutgoingInvoiceStateAsync(dto).GetAwaiter().GetResult();
    }
}
