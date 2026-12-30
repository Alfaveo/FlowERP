namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

public static class JournalPage
{

    public static string CurrentCompany(AppDatabase db, IBusinessContext<UserProfile> ctx)
    {
        try { return TenantContext.Current(db, ctx)?.Code ?? ""; }
        catch (Exception) { return ""; }
    }

    public static string RecordLink(string current, string tenantCode, string entityType, string entityId, string recordLabel)
    {
        if (string.IsNullOrWhiteSpace(recordLabel)) return "";
        var mine = !string.IsNullOrEmpty(tenantCode) && tenantCode == current;
        var url = mine ? RecordUrl(entityType, entityId) : "";
        return string.IsNullOrEmpty(url) ? ActivityInbox.Md(recordLabel) : "[" + ActivityInbox.Md(recordLabel) + "](<" + url + ">)";
    }

    public static string Trust(string originCode, string action, string trustLevelCode)
    {
        if (!string.IsNullOrEmpty(trustLevelCode))
            return TrustLevel.AllEntries.ToList().FirstOrDefault(l => l.Code == trustLevelCode)?.Name ?? trustLevelCode;
        if (originCode == nameof(Origin.PERSON)) return "";
        if (Journal.TrustActionOf(action) != null) return App.Translations.JournalTrustUnknown;
        if (originCode == nameof(Origin.AI)) return TrustLevel.EXECUTE.Name;
        return "";
    }

    public static bool IsFailed(string action, string reason) =>
        action == Journal.PartnerEvent
        && !string.IsNullOrWhiteSpace(reason)
        && (reason.IndexOf("Not delivered", StringComparison.OrdinalIgnoreCase) >= 0
            || reason.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0);

    public static string State(string action, bool undone) => State(action, null, undone);

    public static string State(string action, string reason, bool undone)
    {
        if (undone) return App.Translations.JournalStateUndone;
        if (IsFailed(action, reason)) return App.Translations.JournalStateNotDelivered;
        if (action == Journal.CostConfirm) return App.Translations.JournalStateApproved;
        return App.Translations.JournalStateDone;
    }

    private static bool Reads(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry) => entry != null && Journal.CanRead(db, ctx, entry);

    public static string Title(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry) =>
        !Reads(db, ctx, entry) ? "" : JournalUi.What(entry.Action, entry.RecordCount, entry.Inputs, StateName(entry.EntityType, entry.FromState), StateName(entry.EntityType, entry.ToState), JournalUi.Undone(db, ctx).Contains(entry.Id));

    public static string Facts(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry)
    {
        if (!Reads(db, ctx, entry)) return "";
        var undone = JournalUi.Undone(db, ctx).Contains(entry.Id);
        var lines = new List<string>
        {
            Line(App.Translations.JournalDetailWhen, Md(JournalUi.When(entry.At))),
            Line(App.Translations.JournalDetailWho, Md(JournalUi.Who(entry.Origin?.Code, entry.Actor))),
            Line(App.Translations.JournalDetailCompany, Md(entry.Tenant?.Name ?? entry.TenantCode)),
            Line(App.Translations.JournalDetailRecord, RecordLink(CurrentCompany(db, ctx), entry.TenantCode, entry.EntityType, entry.EntityId, entry.RecordLabel)),
        };
        if (entry.RecordCount > 1) lines.Add(Line(App.Translations.JournalDetailRecords, Md(Number(entry.RecordCount))));
        if (entry.Amount != null) lines.Add(Line(App.Translations.JournalDetailAmount, Md(Money(entry.Amount.Value, CurrencyOf(db, entry)))));
        if (entry.Area != null && entry.Area.Code != nameof(Area.NONE)) lines.Add(Line(App.Translations.JournalDetailArea, Md(entry.Area.Name)));
        lines.Add(Line(App.Translations.JournalDetailTrust, Md(Trust(entry.Origin?.Code, entry.Action, entry.TrustLevelCode))));
        lines.Add(Line(App.Translations.JournalDetailState, Md(State(entry.Action, entry.Reason, undone))));
        if (entry.Confidence != null) lines.Add(Line(App.Translations.JournalDetailConfidence, Md(Percent(entry.Confidence.Value))));
        if (!string.IsNullOrWhiteSpace(entry.ConfigVersion)) lines.Add(Line(App.Translations.JournalDetailConfig, Md(entry.ConfigVersion)));
        lines.Add(Line(App.Translations.JournalDetailWhy, Md(JournalUi.Why(entry.Action, entry.Reason))));

        if (entry.Undoes != null && Journal.CanRead(db, ctx, entry.Undoes))
            lines.Add(Line(App.Translations.JournalDetailUndoes, "[" + Md(Title(db, ctx, entry.Undoes)) + "](<" + EntryUrl(entry.Undoes.Id) + ">)"));
        return string.Join("\n", lines.Where(l => l != null));
    }

    public static string Changes(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry)
    {
        if (!Reads(db, ctx, entry)) return "";
        if (entry.Action == Journal.State)
            return Line(App.Translations.JournalDetailStateChange, Md(StateName(entry.EntityType, entry.FromState)) + " → " + Md(StateName(entry.EntityType, entry.ToState)));
        var reader = new Values(db, entry);
        var before = Members(reader, entry.Before);
        var after = Members(reader, entry.After);

        var keys = MembersOf(reader, entry.Before).Select(p => p.Key).Concat(MembersOf(reader, entry.After).Select(p => p.Key)).Distinct().ToList();
        if (keys.Count == 0) return App.Translations.JournalDetailNone;
        return string.Join("\n", keys.Select(k => Line(MemberName(k), Md(before.TryGetValue(k, out var b) ? b : None) + " → " + Md(after.TryGetValue(k, out var a) ? a : None))));
    }

    public static string Inputs(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry)
    {
        if (!Reads(db, ctx, entry)) return "";
        var inputs = MembersOf(new Values(db, entry), entry.Inputs);
        if (inputs.Count == 0) return App.Translations.JournalDetailNone;
        return string.Join("\n", inputs.Select(p => Line(MemberName(p.Key), Md(p.Value))));
    }

    public static string UndoNote(AppDatabase db, IBusinessContext<UserProfile> ctx, JournalEntry entry)
    {
        try { return entry == null || Journal.MayUndo(db, ctx, entry) ? "" : Journal.UndoText(db, ctx, entry); }
        catch (Exception ex)
        {
            App.Log.Warning($"[Journal] the note of Undo could not be read: {ex.Message}");
            return App.Translations.MsgFinUndoNotReversible;
        }
    }

    private const string None = "–";

    private static string Md(string text) => ActivityInbox.Md(string.IsNullOrWhiteSpace(text) ? None : text);

    private static string Line(string label, string value) => "- **" + ActivityInbox.Md(label) + ":** " + (string.IsNullOrWhiteSpace(value) ? None : value);

    public static string EntryUrl(Guid id) => AppUrls.Path(App.Urls.Pages.Journal_Entry_detail.Generate(id));

    private static string RecordUrl(string entityType, string entityId)
    {
        if (!Guid.TryParse(entityId, out var id)) return "";
        string url;
        switch (entityType)
        {
            case nameof(OutgoingInvoice): url = App.Urls.Pages.Outgoing_Invoice_detail.Generate(id); break;
            case nameof(IncomingInvoice): url = App.Urls.Pages.Incoming_Invoice_detail.Generate(id); break;
            case nameof(IncomingInvoiceItem): url = App.Urls.Pages.Incoming_Invoice_Item_detail.Generate(id); break;
            case nameof(Sale): url = App.Urls.Pages.Sale_detail.Generate(id); break;
            case nameof(Purchase): url = App.Urls.Pages.Purchase_detail.Generate(id); break;
            case nameof(SalesEnquiry): url = App.Urls.Pages.Sales_Enquiry_detail.Generate(id); break;
            case nameof(SalesOffer): url = App.Urls.Pages.Sales_Offer_detail.Generate(id); break;
            case nameof(SalesOrder): url = App.Urls.Pages.Sales_Order_detail.Generate(id); break;
            case nameof(SalesDeliveryNote): url = App.Urls.Pages.Sales_Delivery_Note_detail.Generate(id); break;
            case nameof(PurchaseOrder): url = App.Urls.Pages.Purchase_Order_detail.Generate(id); break;
            case nameof(PurchaseDeliveryNote): url = App.Urls.Pages.Purchase_Delivery_Note_detail.Generate(id); break;
            case nameof(Contact): url = App.Urls.Pages.Contact_detail.Generate(id); break;
            case nameof(CustomerItemPriceList): url = App.Urls.Pages.Customer_Item_Price_List_detail.Generate(id); break;
            default: return "";
        }
        return AppUrls.Path(url);
    }

    private static readonly HashSet<string> Hidden = new HashSet<string>(StringComparer.Ordinal) { "CostCategoryId" };

    private static readonly HashSet<string> MoneyMembers = new HashSet<string>(StringComparer.Ordinal) { "Amount", "AmountPaid", "HeldAmountPaid", "Total" };

    private static string MemberName(string key)
    {
        foreach (var pair in (App.Translations.JournalMemberNames ?? "").Split('|'))
        {
            var i = pair.IndexOf('=');
            if (i > 0 && pair.Substring(0, i).Trim() == key) return pair.Substring(i + 1).Trim();
        }
        return key ?? "";
    }

    public static string StateName(string entityType, string code)
    {
        if (string.IsNullOrEmpty(code)) return code ?? "";
        string name = null;
        switch (entityType)
        {
            case nameof(OutgoingInvoice): name = OutgoingInvoiceStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
            case nameof(IncomingInvoice): name = IncomingInvoiceStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
            case nameof(Sale):
            case nameof(Purchase): name = SaleStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
            case nameof(SalesEnquiry): name = EnquiryStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
            case nameof(SalesOffer): name = SalesOfferStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
            case nameof(SalesOrder): name = SalesOrderStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
            case nameof(SalesDeliveryNote):
            case nameof(PurchaseDeliveryNote): name = DeliveryNoteStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
            case nameof(PurchaseOrder): name = PurchaseOrderStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
            case nameof(CustomerItemPriceList): name = PriceListStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
            case nameof(Contact): name = ContactPersonStatus.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
            case nameof(Activity): name = ActivityState.AllEntries.ToList().FirstOrDefault(s => s.Code == code)?.Name; break;
        }
        return string.IsNullOrWhiteSpace(name) ? code : name;
    }

    private static string CurrencyOf(AppDatabase db, JournalEntry entry)
    {
        try
        {
            var written = Journal.ValueOf(entry?.Inputs, "Currency");
            if (!string.IsNullOrWhiteSpace(written)) return written;
            if (db == null || entry?.Tenant == null || !Guid.TryParse(entry.EntityId, out var id)) return "";
            var tenant = entry.Tenant.Id;
            switch (entry.EntityType)
            {
                case nameof(OutgoingInvoice):
                    return db.OutgoingInvoiceSet.Where(i => i.Id == id && i.Tenant != null && i.Tenant.Id == tenant).Select(i => i.Currency.Code).FirstOrDefault() ?? "";
                case nameof(IncomingInvoice):
                    return db.IncomingInvoiceSet.Where(i => i.Id == id && i.Tenant != null && i.Tenant.Id == tenant).Select(i => i.Currency.Code).FirstOrDefault() ?? "";
                case nameof(IncomingInvoiceItem):
                    return db.IncomingInvoiceItemSet.Where(l => l.Id == id && l.Invoice.Tenant != null && l.Invoice.Tenant.Id == tenant).Select(l => l.Invoice.Currency.Code).FirstOrDefault() ?? "";
                default: return "";
            }
        }
        catch (Exception ex)
        {
            App.Log.Warning($"[Journal] the currency of an entry could not be read: {ex.Message}");
            return "";
        }
    }

    private static readonly CultureInfo Reader = CultureInfo.GetCultureInfo("cs-CZ");

    private static string Number(decimal value) => value.ToString("#,##0.##########", Reader);

    private static string Money(decimal value, string currency) => string.IsNullOrWhiteSpace(currency) ? Fin.N2(value) : Fin.Money2(value, currency);

    private static string Percent(decimal value) => (value <= 1m ? value * 100m : value).ToString("0.#", Reader) + " %";

    private sealed class Values
    {
        public Values(AppDatabase db, JournalEntry entry)
        {
            Db = db;
            Entry = entry;
        }

        public readonly AppDatabase Db;
        public readonly JournalEntry Entry;
        private string currency;
        public string Currency => currency ??= CurrencyOf(Db, Entry);
    }

    private static List<KeyValuePair<string, string>> MembersOf(Values reader, string json)
    {
        var members = new List<KeyValuePair<string, string>>();
        try
        {
            if (string.IsNullOrWhiteSpace(json)) return members;
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return members;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (!Hidden.Contains(p.Name))
                    members.Add(new KeyValuePair<string, string>(p.Name, Text(reader, p.Name, p.Value)));
        }
        catch (Exception) { members.Clear(); }
        return members;
    }

    private static Dictionary<string, string> Members(Values reader, string json)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in MembersOf(reader, json))
            map[p.Key] = p.Value;
        return map;
    }

    private static string Text(Values reader, string key, JsonElement v)
    {
        var raw = v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Null ? null : v.GetRawText();
        var named = Named(reader, key, raw, v.ValueKind);
        if (named != null) return named;
        switch (v.ValueKind)
        {
            case JsonValueKind.String:
                var s = v.GetString() ?? "";
                if (MoneyMembers.Contains(key) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)) return Money(amount, reader.Currency);
                return s.Length == 10 && DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? Fin.Date(d) : s;
            case JsonValueKind.Number:
                if (!v.TryGetDecimal(out var n)) return v.GetRawText();
                return MoneyMembers.Contains(key) ? Money(n, reader.Currency) : Number(n);
            case JsonValueKind.True: return App.Translations.JournalDetailYes;
            case JsonValueKind.False: return App.Translations.JournalDetailNo;
            case JsonValueKind.Object:
                if (v.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String) return name.GetString() ?? "";

                if ((key == "Amounts" || key == "amounts") && v.EnumerateObject().All(p => p.Value.ValueKind == JsonValueKind.Number))
                    return string.Join(", ", v.EnumerateObject().Select(p => Money(p.Value.GetDecimal(), p.Name)));
                return v.GetRawText();
            case JsonValueKind.Array: return string.Join(", ", v.EnumerateArray().Select(x => Text(reader, "", x)));
            default: return None;
        }
    }

    private static string Named(Values reader, string key, string raw, JsonValueKind kind)
    {
        if (kind != JsonValueKind.String && kind != JsonValueKind.Null) return null;
        var entry = reader.Entry;
        switch (key)
        {
            case "CostCategory":
            case "Classification":
                return new CostClassificationProposalText().Value(reader.Db, entry?.Tenant, key, raw);
            case "Purpose":
            case "Split":
                return new PurposeAssignmentProposalText().Value(reader.Db, entry?.Tenant, key, raw);
        }
        if (raw == null) return null;
        switch (key)
        {
            case "Status":
            case "HeldStatus": return StateName(entry?.EntityType, raw);
            case "Level":
            case "TrustLevel": return TrustLevel.AllEntries.ToList().FirstOrDefault(l => l.Code == raw)?.Name;
            case "ProposedBy": return Origin.AllEntries.ToList().FirstOrDefault(o => o.Code == raw)?.Name;
            case "Action": return entry?.EntityType == nameof(Tenant) || entry?.EntityType == "AiTrustLevel" ? AiAction.AllEntries.ToList().FirstOrDefault(a => a.Code == raw)?.Name : null;
            default: return null;
        }
    }
}
