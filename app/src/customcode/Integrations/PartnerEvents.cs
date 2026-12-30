namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using lib = Alfaveo.FlowErp.Client;
using P = Alfaveo.FlowErp.Client.Models.Partners;

public static class PartnerEvents
{

    public static (bool Enabled, string Url, string Key) Config() => (false, "", "");

    public static (bool Enabled, string Url, string Key) Target() => (false, "", "");

    public static PartnerTargets.Target Target(AppDatabase db, Tenant tenant, string document = null)
    {
        if (tenant == null)
        {
            if (document != null)
                App.Log.Warning($"[Partner] {document} has no company: no partner event is raised (fail closed).");
            return new PartnerTargets.Target { Enabled = false, Source = "no-tenant" };
        }
        return PartnerTargets.For(db, tenant, IntegrationPartner.MAKEJ);
    }

    private static readonly JsonSerializerOptions Json = lib.Serialization.FlowErpJson.Options;

    private static string JsonOf(object payload) => JsonSerializer.Serialize(payload, payload.GetType(), Json);

    public static void Enqueue(AppDatabase db, string path, object payload, string key, PartnerTargets.Target target)
    {
        if (!target.Enabled)
        {
            App.Log.Debug($"[Partner] off - not sent: {key}");
            return;
        }
        if (target.Tenant == null)
        {
            App.Log.Info($"[Partner] the event {key} has no company: not sent.");
            return;
        }
        var json = JsonOf(payload);
        JournalEvent(db, target, path, key, json);
        Send(target, path, key, json);
    }

    private static void Send(PartnerTargets.Target target, string path, string key, string json)
    {
        string failure;
        try
        {
            if (!target.Enabled)
                failure = "off";
            else
            {
                var reply = PartnerHttp.Post(target.Url, path, json, target.Key ?? "", target: target);
                failure = reply.Success && !reply.Refused ? null : reply.Success ? "refused" : "http " + reply.Status;
            }
        }
        catch (Exception ex)
        {
            failure = FailureClass(PartnerHttp.Failure(ex, "Partner " + path));
        }
        if (failure == null)
            App.Log.Info($"[Partner] delivered {key} ({path})");
        else
            App.Log.Warning($"[Partner] not delivered {key} ({path}, {failure}): not retried, Resend to Makej sends it again");
    }

    private static void JournalEvent(AppDatabase db, PartnerTargets.Target target, string path, string key, string json)
    {
        try
        {
            var tenant = target?.Tenant;
            if (db == null || tenant == null)
            {
                App.Log.Info($"[Journal] the partner event {key} has no tenant: not in the journal.");
                return;
            }
            object content;
            try { content = JsonDocument.Parse(json ?? "null").RootElement.Clone(); }
            catch (JsonException) { content = json; }
            var inputs = Journal.Values(("key", key), ("path", path), ("payload", content));
            Journal.AppendOnce(db, tenant, Journal.PartnerEvent, new JournalEntry
            {
                Origin = Origin.INTEGRATION,
                Actor = JournalUi.ActorMakej,
                Area = Area.SALES,
                EntityType = JournalEventType,
                EntityId = key ?? "",
                RecordLabel = key ?? "",
                RecordCount = 1,
                Reason = string.Format(App.Translations.MsgJournalPartnerEventReason, path),
                Inputs = inputs,
                Reversible = false,
                Correction = App.Translations.MsgJournalCorrectionPartner,
            });
        }
        catch (Exception ex)
        {
            App.Log.Warning($"[Journal] the partner event {key} is not in the journal, the event goes on - {ex.Message}");
        }
    }

    public const string JournalEventType = "PartnerEvent";

    public static string FailureClass(string failure)
    {
        if (failure == App.Translations.MsgIntFailTimeout) return "timeout";
        if (failure == App.Translations.MsgIntFailConnection) return "connection";
        if (failure == App.Translations.MsgIntFailUnreadable) return "unreadable";
        if (failure == App.Translations.MsgIntFailCall) return "call";
        return "refused";
    }

    public static bool IsMakej(string deliveryApp) => string.Equals(deliveryApp, P.DeliveryApps.Makej, StringComparison.OrdinalIgnoreCase);

    private static bool IsDelivered(string delivery) => !string.IsNullOrWhiteSpace(delivery)
        && !string.Equals(delivery, P.DeliveryKinds.None, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(delivery, P.DeliveryKinds.Rate, StringComparison.OrdinalIgnoreCase);

    private static bool IsDelivered(SalesOrderItem line) => LineDelivery(line) != null;

    private static string ServiceDeliveryOf(Service service)
    {
        try { return service?.Delivery?.Code; }
        catch (Exception) { return null; }
    }

    private static string LineDelivery(SalesOrderItem line)
    {
        if (line == null) return null;
        if (IsDelivered(line.Delivery)) return line.Delivery;
        var own = ServiceDeliveryOf(line.Service);
        return IsDelivered(own) ? own : null;
    }

    private static bool IsRate(SalesOrderItem line) => line.Service != null && line.Quantity == 0m && line.UnitPrice != 0m && !MakejRates.IsRateService(line.Service);

    public static string SaleExternalId(Sale sale) => "flowerp:sale:" + sale.Id;

    public static string DealAlias(string crmId)
    {
        const string salePrefix = "closeveo:sale:";
        var id = (crmId ?? "").Trim();
        return id.StartsWith(salePrefix, StringComparison.OrdinalIgnoreCase) && id.Length > salePrefix.Length
            ? "closeveo:deal:" + id.Substring(salePrefix.Length)
            : null;
    }

    public static bool NeedsApplication(SalesOrder order) =>
        order?.Sale != null && (IsMakej(order.Sale.DeliveryApp) || order.Items.Any(IsDelivered));

    private static bool FollowedByPartner(Sale sale, string documentExternalId) =>
        sale != null && (IsMakej(sale.DeliveryApp) || (documentExternalId ?? "").StartsWith("makej:", StringComparison.OrdinalIgnoreCase));

    public static void OnOrderConfirmed(AppDatabase db, SalesOrder order)
    {
        if (order?.Sale == null)
            return;
        if (!NeedsApplication(order))
        {
            App.Log.Debug($"[Partner] order {order.Number}: the sale is not delivered through the partner.");
            return;
        }
        var target = Target(db, order.Tenant ?? order.Sale.Tenant, "order " + order.Id);
        if (!target.Enabled)
            return;
        var sale = order.Sale;
        if (!IsMakej(sale.DeliveryApp))
            sale.DeliveryApp = P.DeliveryApps.Makej;
        Enqueue(db, P.PartnerEventPaths.ApplicationUpsert, ApplicationOf(db, sale), "application " + SaleExternalId(sale), target);
        foreach (var entitlement in EntitlementsOf(db, order))
            Enqueue(db, P.PartnerEventPaths.EntitlementUpsert, entitlement, "entitlement " + entitlement.ExternalId, target);
    }

    private static readonly string[] Decisions =
    {
        SalesOfferStatus.CONFIRMED.Code, SalesOfferStatus.DECLINED.Code, SalesOfferStatus.CANCELLED.Code, SalesOfferStatus.EXPIRED.Code,
    };

    public static void OnOfferDecided(AppDatabase db, SalesOffer offer, SalesOrder order = null)
    {
        if (offer == null)
            return;
        var status = offer.Status?.Code;
        if (!Decisions.Contains(status) || !FollowedByPartner(offer.Sale, offer.CrmId))
            return;
        var target = Target(db, offer.Tenant ?? offer.Sale?.Tenant, "offer " + offer.Id);
        if (!target.Enabled)
            return;
        Enqueue(db, P.PartnerEventPaths.OfferDecision, OfferDecisionOf(offer, status, order), $"offer {offer.Id} {status}", target);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> Confirming = new();

    public static void HoldConfirmation(SalesOffer offer)
    {
        var now = DateTime.UtcNow;
        foreach (var stale in Confirming.Where(x => now - x.Value > TimeSpan.FromDays(1)).Select(x => x.Key).ToList())
            Confirming.TryRemove(stale, out _);
        Confirming[offer.Id] = now;
    }

    public static void OnOrderCreated(AppDatabase db, SalesOrder order)
    {
        Guid? offerId = null;
        try
        {
            if (order?.Offer == null || !Confirming.TryRemove(order.Offer.Id, out _))
                return;
            offerId = order.Offer.Id;
            OnOfferDecided(db, order.Offer, order);
        }
        catch (Exception ex)
        {
            App.Log.Error($"[Partner] decision of offer {(offerId.HasValue ? offerId.Value.ToString() : "(unknown)")} lost: it could not be queued for the partner ({ex.Message})", ex);
        }
    }

    private static OfferDecisionWithComment OfferDecisionOf(SalesOffer offer, string status, SalesOrder made = null)
    {
        var order = made ?? offer.Orders?.OrderByDescending(o => o.DateCreated).FirstOrDefault();
        return new OfferDecisionWithComment
        {
            Comment = OfferResponse.CommentOf(offer),
            OfferId = offer.Id,
            OfferExternalId = Null(offer.CrmId),
            OfferNumber = offer.Number,
            Status = status,
            OrderId = order?.Id,
            OrderExternalId = Null(order?.CrmId),
            OrderNumber = order?.Number,
            OrderStatus = order?.Status?.Code,
            SaleId = offer.Sale?.Id,
            SaleExternalId = Null(offer.Sale?.CrmId),
            InvoiceOnCompletion = offer.InvoiceOnCompletion,
            ValidUntil = offer.ValidUntil.Year < 2000 ? (DateTime?)null : offer.ValidUntil,
        };
    }

    public sealed class OfferDecisionWithComment : P.OfferDecision
    {
        [System.Text.Json.Serialization.JsonPropertyName("comment")] public string Comment { get; set; }
    }

    public static void OnInvoiceStatusChanged(AppDatabase db, OutgoingInvoice invoice)
    {
        if (invoice == null)
            return;
        var status = invoice.Status?.Code;
        if (status == null || status == OutgoingInvoiceStatus.DRAFT.Code)
            return;
        var target = Target(db, invoice.Tenant, "invoice " + invoice.Id);
        if (!target.Enabled)
            return;
        var orders = OrdersOf(db, invoice);
        foreach (var order in orders.Where(o => FollowedByPartner(o.Sale, o.CrmId)))
            Enqueue(db, P.PartnerEventPaths.OrderInvoiced, OrderInvoicedOf(db, invoice, order, status), $"invoice {invoice.Id} {status} order {order.Id}", target);
    }

    private static List<SalesOrder> OrdersOf(AppDatabase db, OutgoingInvoice invoice)
    {
        var byLines = db.SalesOrderItemSet.Where(l => l.OutgoingInvoiceItem != null && l.OutgoingInvoiceItem.Invoice == invoice).Select(l => l.Order).ToList();
        return db.SalesOrderSet.Where(o => o.OutgoingInvoice == invoice).ToList().Concat(byLines)
            .Where(o => o != null).GroupBy(o => o.Id).Select(g => g.First()).ToList();
    }

    public static List<OutgoingInvoice> InvoicesOf(SalesOrder order) =>
        order.Items.Where(l => l.OutgoingInvoiceItem?.Invoice != null).Select(l => l.OutgoingInvoiceItem.Invoice)
            .Concat(order.OutgoingInvoice == null ? Enumerable.Empty<OutgoingInvoice>() : new[] { order.OutgoingInvoice })
            .GroupBy(i => i.Id).Select(g => g.First())
            .OrderBy(i => i.DateCreated.Year < 2000 ? DateTime.MaxValue : i.DateCreated).ToList();

    private static bool IsIssued(OutgoingInvoice invoice) => invoice?.Status != null
        && invoice.Status != OutgoingInvoiceStatus.DRAFT && invoice.Status != OutgoingInvoiceStatus.CANCELLED;

    private static (decimal Total, decimal Hours) PartOf(AppDatabase db, OutgoingInvoice invoice, SalesOrder order)
    {
        var ofOrder = new HashSet<Guid>(order.Items.Where(l => l.OutgoingInvoiceItem != null).Select(l => l.OutgoingInvoiceItem.Id));
        var ordersCount = OrdersOf(db, invoice).Count;
        if (ordersCount > 1 && ofOrder.Count > 0)
        {
            var invItemIds = ofOrder.ToList();
            var sharedAcrossOrders = db.SalesOrderItemSet
                .Any(l => l.OutgoingInvoiceItem != null && invItemIds.Contains(l.OutgoingInvoiceItem.Id) && l.Order != order);
            if (sharedAcrossOrders)
            {
                var mine = order.Items.Where(l => l.OutgoingInvoiceItem != null && l.OutgoingInvoiceItem.Invoice == invoice).ToList();
                return (mine.Sum(l => l.Quantity * l.UnitPrice * (100m - l.DiscountPercent) / 100m), mine.Sum(l => l.Quantity));
            }
        }
        var part = ordersCount <= 1 ? invoice.Items.ToList() : invoice.Items.Where(i => ofOrder.Contains(i.Id)).ToList();

        return (InvoiceAmounts.PartnerNetOf(part),
            part.Where(i => i.Service != null || ofOrder.Contains(i.Id)).Sum(i => i.Quantity));
    }

    private static P.OrderInvoiced OrderInvoicedOf(AppDatabase db, OutgoingInvoice invoice, SalesOrder order, string status)
    {

        var part = PartOf(db, invoice, order);
        var hours = InvoicesOf(order).Where(i => i.Id != invoice.Id && IsIssued(i)).Sum(i => PartOf(db, i, order).Hours)
            + (IsIssued(invoice) ? part.Hours : 0m);
        return new P.OrderInvoiced
        {
            OrderId = order.Id,
            OrderExternalId = Null(order.CrmId),
            OrderNumber = order.Number,
            SaleId = order.Sale?.Id,
            SaleExternalId = Null(order.Sale?.CrmId),
            Invoice = new P.PartnerInvoice
            {
                Id = invoice.Id,
                Number = Null(invoice.Number),
                Status = status,
                FaktAppId = Null(invoice.FaktAppID == FaktAppHandoff.ImportedMarker ? "" : invoice.FaktAppID),
                IssueDate = invoice.IssueDate,
                DueDate = invoice.DueDate,
                Total = part.Total,
                Currency = invoice.Currency?.Code ?? order.Sale?.Currency?.Code,
                Quantity = hours,
            },
        };
    }

    public static bool CanSendSale(AppDatabase db, Sale sale) => sale != null && !IsMakej(sale.DeliveryApp) && Target(db, sale.Tenant).Enabled;

    public static bool CanResendSale(AppDatabase db, Sale sale) => sale != null && IsMakej(sale.DeliveryApp) && Target(db, sale.Tenant).Enabled;

    public static string SetSaleDelivery(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale, bool throughMakej)
    {
        if (throughMakej)
            return SendSale(db, ctx, sale);
        if (sale == null)
            throw new BusinessException(App.Translations.MsgIntNoSale);
        Access.Require(ctx, db, Permission.OrderConfirm);
        if (!IsMakej(sale.DeliveryApp))
            return string.Format(App.Translations.MsgIntMakejNotDelivered, sale.RunningNumber);
        sale.DeliveryApp = "";
        App.Log.Info($"[Partner] business case {sale.RunningNumber}: no longer delivered through Makej (by hand).");
        return string.Format(App.Translations.MsgIntMakejStopped, sale.RunningNumber);
    }

    public static string SendSale(AppDatabase db, IBusinessContext<UserProfile> ctx, Sale sale)
    {
        if (sale == null)
            throw new BusinessException(App.Translations.MsgIntNoSale);
        Access.Require(ctx, db, Permission.OrderConfirm);
        var target = Target(db, sale.Tenant);
        if (!target.Enabled)
            throw new BusinessException(string.Format(App.Translations.MsgIntMakejOff, sale.Tenant?.Code ?? "(default)"));
        if (sale.Customer?.Company == null)
            throw new BusinessException(string.Format(App.Translations.MsgIntMakejNoCustomer, sale.RunningNumber));

        var marked = !IsMakej(sale.DeliveryApp);
        if (marked)
            sale.DeliveryApp = P.DeliveryApps.Makej;

        var orders = sale.Orders
            .Where(o => o.Status == SalesOrderStatus.CONFIRMED || o.Status == SalesOrderStatus.PROCESSED)
            .OrderBy(o => o.DateCreated)
            .ToList();
        var events = SaleEvents(db, sale, orders);

        foreach (var e in events)
            Enqueue(db, e.Path, e.Payload, e.Key, target);
        var invoices = ResendIssuedInvoices(db, orders);

        var what = $"the application and {events.Count - 1} entitlement(s) from {orders.Count} confirmed order(s)"
            + (invoices > 0 ? $", {invoices} issued invoice(s)" : "");
        var head = $"Business case {sale.RunningNumber}: " + (marked ? "delivered through Makej from now on; " : "");
        App.Log.Info($"[Partner] {head}{what} - {events.Count} event(s) sent.");

        var said = string.Format(App.Translations.MsgIntMakejWhat, events.Count - 1, orders.Count)
            + (invoices > 0 ? string.Format(App.Translations.MsgIntMakejWhatInvoices, invoices) : "");
        var fromNow = marked ? App.Translations.MsgIntMakejFromNow + " " : "";
        return string.Format(App.Translations.MsgIntMakejQueued, sale.RunningNumber, fromNow, said);
    }

    private static int ResendIssuedInvoices(AppDatabase db, List<SalesOrder> orders)
    {
        var invoices = orders.SelectMany(InvoicesOf)
            .Where(i => i.Status != null && i.Status != OutgoingInvoiceStatus.DRAFT)
            .GroupBy(i => i.Id).Select(g => g.First())
            .ToList();
        foreach (var invoice in invoices)
            OnInvoiceStatusChanged(db, invoice);
        return invoices.Count;
    }

    private static List<(string Path, object Payload, string Key)> SaleEvents(AppDatabase db, Sale sale, List<SalesOrder> orders)
    {
        var events = new List<(string Path, object Payload, string Key)>
        {
            (P.PartnerEventPaths.ApplicationUpsert, ApplicationOf(db, sale), "application " + SaleExternalId(sale)),
        };
        events.AddRange(orders.SelectMany(o => EntitlementsOf(db, o))
            .Select(e => (P.PartnerEventPaths.EntitlementUpsert, (object)e, "entitlement " + e.ExternalId)));
        return events;
    }

    public static P.ApplicationUpsert ApplicationOf(AppDatabase db, Sale sale)
    {
        var company = sale.Customer?.Company;
        var partnerCompany = CompanyOf(db, company, sale.Customer);
        var payload = new P.ApplicationUpsert
        {
            Name = string.IsNullOrWhiteSpace(sale.Name) ? (company?.Name ?? "") : sale.Name,
            DeliveryApp = P.DeliveryApps.Makej,
            SaleId = sale.Id,
            SaleNumber = V1ResponseMapper.SaleNumberForResponse(sale),
            Company = partnerCompany,
            ApprovalContact = ApprovalContactOf(partnerCompany),
        };
        foreach (var id in ApplicationIds(sale, withDealAlias: true))
            payload.ExternalIds.Add(id);
        return payload;
    }

    private static P.PartnerContact ApprovalContactOf(P.PartnerCompany company) =>
        company?.Contacts.FirstOrDefault(c => c.Roles.Contains("APPROVER"))
        ?? company?.Contacts.FirstOrDefault(c => c.Roles.Contains("OWNER"))
        ?? company?.Contacts.FirstOrDefault();

    public static P.PartnerCompany CompanyOf(AppDatabase db, Company company, Customer customer)
    {
        if (company == null)
            return null;
        var own = db.InvoicingSettingsSet.FirstOrDefault(s => s.Company == company && s.Sale == null);
        var dto = new P.PartnerCompany
        {
            Name = company.Name,
            Ico = Null(company.IdentificationNumber),
            Vat = Null(company.VATIdentificationNumber),
            Country = company.BillingCountry == null || company.BillingCountry.Code == Country.UNKNOWN.Code ? null : company.BillingCountry.CountryCode,
            Language = company.Language?.Code,
            Currency = customer?.Currency?.Code,
            PaymentDueDays = own == null ? (int?)null : (int)own.StandardLeadTimesDays,
            Email = Null(company.Email),
            Phone = Null(company.Phone),
            Billing = new P.PartnerAddress { Street = Null(company.BillingStreet), City = Null(company.BillingCity), Zip = Null(company.BillingPostalCode) },
        };
        dto.ExternalIds["flowerp"] = company.Id.ToString();
        if (!string.IsNullOrWhiteSpace(company.CrmId))
            dto.ExternalIds["closeveo"] = company.CrmId.Trim();

        foreach (var contact in (company.Contacts ?? new List<Contact>()).OrderBy(ContactKey, StringComparer.Ordinal).ThenBy(c => c.Id))
            dto.Contacts.Add(ContactOf(contact));
        return dto;
    }

    private static string ContactKey(Contact contact) =>
        string.IsNullOrWhiteSpace(contact.Email) ? (contact.Name ?? "").Trim() : contact.Email.Trim();

    private static P.PartnerContact ContactOf(Contact contact)
    {
        var c = new P.PartnerContact { Name = contact.Name, Title = Null(contact.Title), Email = Null(contact.Email), Phone = Null(contact.Phone) };

        foreach (var role in ContactRoles.Of(contact))
            c.Roles.Add(role);
        return c;
    }

    private static List<string> ApplicationIds(Sale sale, bool withDealAlias = false)
    {
        var ids = new List<string> { SaleExternalId(sale) };
        var dealAlias = withDealAlias ? DealAlias(sale.CrmId) : null;
        if (dealAlias != null) ids.Add(dealAlias);
        if (!string.IsNullOrWhiteSpace(sale.CrmId)) ids.Add(sale.CrmId.Trim());
        return ids;
    }

    public static List<P.EntitlementUpsert> EntitlementsOf(AppDatabase db, SalesOrder order)
    {
        var result = new List<P.EntitlementUpsert>();

        foreach (var line in order.Items.Where(l => !IsRate(l)))
        {
            var subscription = line.SalesSubscription ?? db.SalesSubscriptionSet.FirstOrDefault(s => s.OrderItems.Any(i => i.Id == line.Id));
            if (subscription != null && IsSla(line, subscription))
                result.Add(SlaOf(order, line, subscription));
        }
        return result;
    }

    private static P.EntitlementUpsert SlaOf(SalesOrder order, SalesOrderItem line, SalesSubscription subscription)
    {
        var service = subscription.Service;
        return OfOrder(order, new P.EntitlementUpsert
        {
            ExternalId = "flowerp:subscription:" + subscription.Id,
            Kind = P.EntitlementKinds.Sla,
            Name = string.IsNullOrWhiteSpace(subscription.Name) ? service?.Name : subscription.Name,
            ServiceId = service?.Id,
            ServiceCode = Null(service?.Code),
            Currency = order.Sale?.Currency?.Code,
            Delivery = Null(LineDelivery(line)),
            Rate = subscription.UnitPrice,
            Unit = UnitText(subscription.UnitOfMeasure ?? service?.UnitOfMeasure),
            Quantity = subscription.Quantity,
            BillingFrequency = ServiceManagementService.FrequencyOf(subscription)?.Code,
            ValidFrom = subscription.ValidFrom,
            ValidTo = subscription.ValidTo,

            IncludedHours = subscription.IncludedQuantity > 0 ? subscription.IncludedQuantity : (decimal?)null,
            SlaLevel = SlaLevelOf(service, subscription.Name, line.Name),
        });
    }

    private static P.EntitlementUpsert OfOrder(SalesOrder order, P.EntitlementUpsert entitlement)
    {
        var applicationIds = ApplicationIds(order.Sale);
        entitlement.ApplicationExternalId = applicationIds[0];
        entitlement.ApplicationExternalIds = applicationIds;
        entitlement.SaleId = order.Sale.Id;
        entitlement.OrderId = order.Id;
        entitlement.OrderNumber = order.Number;
        return entitlement;
    }

    private static string RateCurrency(MakejRates.Rate rate)
    {
        var list = rate?.List;
        if (list == null) return rate?.Currency?.Code;
        var code = (list.Type == PriceListType.GLOBAL_PERCENTAGE ? list.OriginPriceList?.Currency?.Code : null) ?? list.Currency?.Code;
        return string.IsNullOrWhiteSpace(code) ? null : code;
    }

    public static List<P.EntitlementUpsert> RateEntitlementsOf(AppDatabase db, SalesOrder order)
    {
        var sale = order?.Sale;
        if (sale?.Customer == null)
            return new List<P.EntitlementUpsert>();
        var named = order.Items.Select(l => l.Service).Where(s => s != null).ToList();
        return MakejRates.For(db, sale.Customer, named, order.Currency).Select(rate => OfOrder(order, new P.EntitlementUpsert
        {
            ExternalId = MakejRates.ExternalId(sale, rate.Service),
            Kind = P.EntitlementKinds.Rate,
            Name = rate.Service.Name,
            ServiceId = rate.Service.Id,
            ServiceCode = Null(rate.Service.Code),

            Currency = RateCurrency(rate) ?? sale.Currency?.Code ?? sale.Customer.Currency?.Code,
            Rate = rate.Price,
            Unit = UnitText(rate.Service.UnitOfMeasure) ?? "h",
            Quantity = 0m,
            ValidFrom = order.DateCreated.Date,
        })).ToList();
    }

    private static bool IsSla(SalesOrderItem line, SalesSubscription subscription) =>
        string.Equals(LineDelivery(line), P.DeliveryKinds.Support, StringComparison.OrdinalIgnoreCase)
        || new[] { subscription?.Service?.Code, subscription?.Service?.Name, line?.Service?.Code, line?.Service?.Name, subscription?.Name }
            .Any(text => !string.IsNullOrWhiteSpace(text) && Regex.IsMatch(text, @"(^|[^A-Za-z])SLA([^A-Za-z]|$)"));

    public static string SlaLevelOf(Service service, params string[] names) =>
        new[] { service?.Code, service?.Name }.Concat(names ?? new string[0])
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(text => Regex.Split(text.ToUpperInvariant(), "[^A-Z]+"))
            .Select(words => P.SlaLevels.All.FirstOrDefault(l => words.Contains(l)))
            .FirstOrDefault(level => level != null);

    private static string UnitText(UnitOfMeasure unit) => unit == null ? null : (string.IsNullOrWhiteSpace(unit.Symbol) ? unit.Name : unit.Symbol);
    private static string Null(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
