namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class SaleLocks
{

    private const int Named = 5;

    public static bool Keeps(AppDatabase db, Sale sale)
    {
        if (sale == null || sale.Id == Guid.Empty)
            return true;
        var id = sale.Id;

        var stored = db.SaleSet.Where(s => s.Id == id)
            .Select(s => new { Currency = s.Currency == null ? (Guid?)null : s.Currency.Id, Customer = s.Customer == null ? (Guid?)null : s.Customer.Id })
            .ToList();
        if (stored.Count == 0)
            return true;
        var currencyChanged = stored[0].Currency != sale.Currency?.Id;
        var customerChanged = stored[0].Customer != sale.Customer?.Id;
        if (!currencyChanged && !customerChanged)
            return true;
        var facts = Facts.Of(db, id);
        return (!currencyChanged || CurrencyBlockers(db, id, facts).Count == 0)
            && (!customerChanged || CustomerBlockers(facts).Count == 0);
    }

    public static string CurrencyLock(AppDatabase db, Sale sale)
    {
        if (sale == null || sale.Id == Guid.Empty)
            return "";
        var blockers = CurrencyBlockers(db, sale.Id, Facts.Of(db, sale.Id));
        return blockers.Count == 0 ? "" : CurrencyMessage(blockers);
    }

    public static string CustomerLock(AppDatabase db, Sale sale)
    {
        if (sale == null || sale.Id == Guid.Empty)
            return "";
        var blockers = CustomerBlockers(Facts.Of(db, sale.Id));
        return blockers.Count == 0 ? "" : CustomerMessage(blockers);
    }

    public enum Kind { Enquiry, Offer, Order, DeliveryNote, Invoice, DraftInvoice, FaktAppDraft, Subscription }

    public sealed class CaseInvoice
    {
        public Guid Id { get; set; }
        public string Number { get; set; }
        public bool Draft { get; set; }
        public bool Cancelled { get; set; }
        public string FaktAppID { get; set; }
        public bool HasItems { get; set; }

        public bool InFaktApp => !string.IsNullOrEmpty(FaktAppID) && FaktAppID != FaktAppHandoff.ImportedMarker;
    }

    public sealed class Facts
    {
        public List<CaseInvoice> Invoices { get; private set; }
        public List<(string Name, DateTime? ValidTo)> Subscriptions { get; private set; }

        public static Facts Of(AppDatabase db, Guid saleId)
        {
            var bridged = db.SaleInvoiceBridgeSet.Where(b => b.Sale.Id == saleId && b.OutgoingInvoice != null).Select(b => b.OutgoingInvoice).Select(Project).ToList();
            var ofOrders = db.SalesOrderSet.Where(o => o.Sale.Id == saleId && o.OutgoingInvoice != null).Select(o => o.OutgoingInvoice).Select(Project).ToList();
            return new Facts
            {
                Invoices = bridged.Concat(ofOrders).GroupBy(i => i.Id).Select(g => g.First()).OrderBy(i => i.Number).ToList(),
                Subscriptions = db.SalesSubscriptionSet.Where(x => x.Sale.Id == saleId).Select(x => new { x.Name, x.ValidTo }).ToList()
                    .Select(x => (x.Name, x.ValidTo)).ToList(),
            };
        }

        private static readonly System.Linq.Expressions.Expression<Func<OutgoingInvoice, CaseInvoice>> Project = i => new CaseInvoice
        {
            Id = i.Id,
            Number = i.Number,
            Draft = i.Status == OutgoingInvoiceStatus.DRAFT,
            Cancelled = i.Status == OutgoingInvoiceStatus.CANCELLED,
            FaktAppID = i.FaktAppID,
            HasItems = i.Items.Any(),
        };
    }

    public static List<(Kind Kind, string Number)> CurrencyBlockers(AppDatabase db, Guid saleId, Facts facts)
    {
        var found = new List<(Kind, string)>();
        found.AddRange(db.SalesEnquirySet.Where(x => x.Sale.Id == saleId && x.Items.Any()).Select(x => x.Number).ToList().Select(n => (Kind.Enquiry, n)));
        found.AddRange(db.SalesOfferSet.Where(x => x.Sale.Id == saleId && x.Items.Any()).Select(x => x.Number).ToList().Select(n => (Kind.Offer, n)));
        found.AddRange(db.SalesOrderSet.Where(x => x.Sale.Id == saleId && x.Items.Any()).Select(x => x.Number).ToList().Select(n => (Kind.Order, n)));
        found.AddRange(db.SalesDeliveryNoteSet.Where(x => x.Sale.Id == saleId && x.Items.Any()).Select(x => x.Number).ToList().Select(n => (Kind.DeliveryNote, n)));

        found.AddRange(facts.Subscriptions.Select(s => (Kind.Subscription, s.Name)));
        found.AddRange(facts.Invoices.Where(i => i.HasItems).Select(i => (i.Draft ? Kind.DraftInvoice : Kind.Invoice, i.Number)));
        return found;
    }

    public static List<(Kind Kind, string Number)> CustomerBlockers(Facts facts)
    {
        var today = Clock.Today;
        var found = facts.Invoices
            .Where(i => !i.Cancelled && (!i.Draft || i.InFaktApp))
            .Select(i => (i.Draft ? Kind.FaktAppDraft : Kind.Invoice, i.Number))
            .ToList();
        found.AddRange(facts.Subscriptions.Where(s => s.ValidTo == null || s.ValidTo.Value.Date >= today).Select(s => (Kind.Subscription, s.Name)));
        return found;
    }

    public static string CurrencyMessage(List<(Kind Kind, string Number)> blockers)
    {
        var cs = LocalizationContext.CurrentLanguage == FrameworkLanguage.cs;
        var names = blockers.Take(Named).Select(b => Name(b.Kind, b.Number, cs)).ToList();
        var more = blockers.Count - names.Count;
        if (more > 0)
            names.Add(($"{more} more"));
        var list = string.Join(", ", names);
        return ($"The currency of the business case cannot be changed: the case has documents with lines ({list}). The documents keep the currency they were made in.");
    }

    private static string Name(Kind kind, string number, bool cs)
    {
        var what = kind switch
        {
            Kind.Enquiry => ("the enquiry"),
            Kind.Offer => ("the offer"),
            Kind.Order => ("the order"),
            Kind.DeliveryNote => ("the delivery note"),
            Kind.Invoice => ("the invoice"),
            Kind.Subscription => ("the subscription"),
            _ => ("the draft invoice"),
        };
        return string.IsNullOrWhiteSpace(number) ? what : what + " " + number;
    }

    public static string CustomerMessage(List<(Kind Kind, string Number)> blockers)
    {
        var names = blockers.Take(Named)
            .Select(b => string.Format(b.Kind switch
            {
                Kind.Subscription => App.Translations.MsgCaseCustomerLockSubscription,
                Kind.FaktAppDraft => App.Translations.MsgCaseCustomerLockFaktAppDraft,
                _ => App.Translations.MsgCaseCustomerLockInvoice,
            }, (b.Number ?? "").Trim()).Replace("  ", " ").Trim())
            .ToList();
        var more = blockers.Count - names.Count;
        if (more > 0)
            names.Add(string.Format(App.Translations.MsgCaseCustomerLockMore, more));
        return string.Format(App.Translations.MsgCaseCustomerLocked, string.Join(", ", names));
    }
}
