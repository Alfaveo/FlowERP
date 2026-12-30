namespace FlowERP;

using System.Collections.Generic;
using System.Linq;
using lib = Alfaveo.FlowErp.Client;

public static class V1ChangesHandler
{

    public static lib.Models.Sync.ChangeSet ReadHandler(AppDatabase db, string requestBody) =>
        Read(db, V1RequestMapper.ReadRequestBody<lib.Models.Sync.ChangeRequest>(requestBody), TenantContext.Current(db));

    public static lib.Models.Sync.ChangeSet Read(AppDatabase db, lib.Models.Sync.ChangeRequest request) =>
        Read(db, request, TenantContext.Current(db));

    public static lib.Models.Sync.ChangeSet Read(AppDatabase db, lib.Models.Sync.ChangeRequest request, Tenant tenant)
    {

        var answer = new lib.Models.Sync.ChangeSet { Until = DateTime.Now };
        var since = request.Since;

        var companyIds = (request.CompanyIds ?? new List<Guid>()).Distinct().ToList();
        var companies = companyIds.Count == 0
            ? new List<Company>()
            : Scope.OfTenant(db, tenant, db.CompanySet).Where(c => companyIds.Contains(c.Id)).ToList();

        var priceListIds = new List<Guid>(request.PriceListIds ?? new List<Guid>());

        foreach (var company in companies)
        {
            answer.Companies.Add(CompanyToState(db, company));
            var listId = company.Customer?.ServicePriceList?.Id;
            if (listId.HasValue)
            {
                priceListIds.Add(listId.Value);
            }
        }

        foreach (var priceList in PriceListsWithOrigins(db, priceListIds, tenant))
        {
            answer.PriceLists.Add(PriceListToState(priceList));
        }

        var saleIds = (request.SaleIds ?? new List<Guid>()).Distinct().ToList();
        var reported = new HashSet<Guid>();
        if (saleIds.Count > 0)
        {
            foreach (var sale in Scope.OfTenant(db, tenant, db.SaleSet).Where(s => saleIds.Contains(s.Id)).ToList())
            {
                if (reported.Add(sale.Id))
                {
                    answer.Sales.Add(SaleToState(sale));
                }
            }
        }

        var customerIds = companies.Where(c => c.Customer != null).Select(c => c.Customer.Id).ToList();
        if (customerIds.Count > 0)
        {
            var sales = Scope.OfTenant(db, tenant, db.SaleSet).Where(s => customerIds.Contains(s.Customer.Id)).ToList();
            foreach (var sale in sales.Where(s => !reported.Contains(s.Id) && ChangedSince(s, since)))
            {
                reported.Add(sale.Id);
                answer.Sales.Add(SaleToState(sale));
            }
        }

        App.Log.Debug(
            "v1-changes",
            $"since={since:O} companies={answer.Companies.Count} priceLists={answer.PriceLists.Count} sales={answer.Sales.Count}");

        return answer;
    }

    private static string NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static int? OwnDueDays(AppDatabase db, Company company)
    {
        var own = db.InvoicingSettingsSet.FirstOrDefault(s => s.Company == company && s.Sale == null);
        return own == null ? (int?)null : (int)own.StandardLeadTimesDays;
    }

    private static bool ChangedSince(Sale sale, DateTime? since) =>
        !since.HasValue
        || sale.DateModified >= since.Value
        || sale.Orders.Any(o => o.DateModified >= since.Value)
        || sale.Offers.Any(o => o.DateModified >= since.Value)
        || sale.Subscriptions.Any(s => s.DateModified >= since.Value);

    private static List<CustomerServicePriceList> PriceListsWithOrigins(AppDatabase db, IEnumerable<Guid> ids, Tenant tenant)
    {
        var result = new List<CustomerServicePriceList>();
        var seen = new HashSet<Guid>();
        var queue = new Queue<Guid>(ids);

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!seen.Add(id))
            {
                continue;
            }

            var priceList = Scope.OfTenant(db, tenant, db.CustomerServicePriceListSet).FirstOrDefault(l => l.Id == id);
            if (priceList == null)
            {
                continue;
            }

            result.Add(priceList);
            if (priceList.OriginPriceList != null)
            {
                queue.Enqueue(priceList.OriginPriceList.Id);
            }
        }

        return result;
    }

    private static lib.Models.Sync.CompanyState CompanyToState(AppDatabase db, Company company)
    {
        var customer = company.Customer;
        var state = new lib.Models.Sync.CompanyState
        {
            Id = company.Id,
            ExternalId = NullIfEmpty(company.CrmId),
            Name = company.Name,
            IdentificationNumber = company.IdentificationNumber,
            VatIdentificationNumber = company.VATIdentificationNumber,
            Email = company.Email,
            Phone = company.Phone,
            BillingStreet = company.BillingStreet,
            BillingCity = company.BillingCity,
            BillingPostalCode = company.BillingPostalCode,
            DateModified = company.DateModified,
            CustomerId = customer?.Id,
            Currency = customer?.Currency?.Code,
            ServicePriceListId = customer?.ServicePriceList?.Id,
            Country = company.BillingCountry == null || company.BillingCountry.Code == Country.UNKNOWN.Code ? null : company.BillingCountry.CountryCode,
            Language = company.Language?.Code,
            PaymentDueDays = OwnDueDays(db, company),
        };

        foreach (var contact in company.Contacts ?? new List<Contact>())
        {
            state.Contacts.Add(new lib.Models.Sync.ContactState
            {
                Id = contact.Id,
                ExternalId = NullIfEmpty(contact.CrmId),
                Name = contact.Name,
                Title = contact.Title,
                Email = contact.Email,
                Phone = contact.Phone,
                Status = contact.Status?.Code,
                ReceivesCommunicationFor = contact.ReceivesCommunicationFor.Select(t => t.Code).OrderBy(c => c).ToList(),
            });
        }

        return state;
    }

    private static lib.Models.Sync.PriceListState PriceListToState(CustomerServicePriceList priceList)
    {
        var state = new lib.Models.Sync.PriceListState
        {
            Id = priceList.Id,
            ExternalId = NullIfEmpty(priceList.CrmId),
            Name = priceList.Name,
            IsDefault = priceList.IsDefault,
            OriginPriceListId = priceList.OriginPriceList?.Id,
            DateModified = priceList.DateModified,
        };

        foreach (var row in priceList.Items.Where(r => r.Service != null))
        {
            state.Items.Add(new lib.Models.Sync.PriceListRowState
            {
                ServiceId = row.Service.Id,
                Name = row.Name,
                Price = row.Price,
                DiscountPercent = row.DiscountPercent,
                DiscountAmount = row.DiscountAmount,
            });
        }

        foreach (var customer in priceList.Customers.Where(c => c.Company != null))
        {
            state.CompanyIds.Add(customer.Company.Id);
        }

        return state;
    }

    public static lib.Models.Sync.OfferState OfferToState(SalesOffer offer) => new lib.Models.Sync.OfferState
    {
        Id = offer.Id,
        ExternalId = NullIfEmpty(offer.CrmId),
        Number = offer.Number,
        Status = offer.Status?.Code,
        ValidUntil = offer.ValidUntil,
        InvoiceOnCompletion = offer.InvoiceOnCompletion,
        OrderIds = offer.Orders.Select(o => o.Id).ToList(),
        Items = offer.Items.Select(item => new lib.Models.Sync.OfferLineState
        {
            Id = item.Id,
            ExternalId = NullIfEmpty(item.CrmId),
            Name = item.Name,
            ServiceId = item.Service?.Id,
            Quantity = item.Quantity,
            UnitPrice = item.UnitPrice,
            DiscountPercent = item.DiscountPercent,
            Unit = UnitSymbol(item.UnitOfMeasure, item.Service?.UnitOfMeasure),
            Delivery = NullIfEmpty(item.Delivery),
        }).ToList(),
    };

    private static string UnitSymbol(UnitOfMeasure own, UnitOfMeasure ofService)
    {
        var unit = own ?? ofService;
        if (unit == null) return null;
        return !string.IsNullOrWhiteSpace(unit.Symbol) ? unit.Symbol : unit.Name;
    }

    public static lib.Models.Sync.InvoiceState InvoiceToState(OutgoingInvoice invoice) => invoice == null ? null : new lib.Models.Sync.InvoiceState
    {
        Id = invoice.Id,
        Number = NullIfEmpty(invoice.Number),
        Status = invoice.Status?.Code,
        IssueDate = invoice.IssueDate,
        DueDate = invoice.DueDate,

        Total = InvoiceAmounts.PartnerNetOf(invoice.Items),
    };

    private static OutgoingInvoice InvoiceOf(SalesOrder order)
    {
        var invoices = PartnerEvents.InvoicesOf(order);
        var live = invoices.Where(i => i.Status != OutgoingInvoiceStatus.CANCELLED).ToList();
        return (live.Count > 0 ? live : invoices)
            .Select((invoice, n) => (invoice, n))
            .OrderBy(x => Progress(x.invoice.Status))
            .ThenByDescending(x => x.n)
            .Select(x => x.invoice).FirstOrDefault();
    }

    private static int Progress(OutgoingInvoiceStatus status) =>
        status == null || status == OutgoingInvoiceStatus.DRAFT ? 0
        : status == OutgoingInvoiceStatus.PARTIALLY_PAID ? 2
        : status == OutgoingInvoiceStatus.PAID ? 3
        : 1;

    public static lib.Models.Sync.OrderState OrderToState(SalesOrder order)
    {
        var orderState = new lib.Models.Sync.OrderState
        {
            Id = order.Id,
            ExternalId = NullIfEmpty(order.CrmId),
            Number = order.Number,
            Status = order.Status?.Code,
            RequiredDate = order.RequiredDate,
            DateModified = order.DateModified,
            InvoiceOnCompletion = order.InvoiceOnCompletion,
            Invoice = InvoiceToState(InvoiceOf(order)),
        };

        foreach (var item in order.Items)
        {
            orderState.Items.Add(new lib.Models.Sync.OrderLineState
            {
                Id = item.Id,
                ExternalId = NullIfEmpty(item.CrmId),
                Name = item.Name,
                ServiceId = item.Service?.Id,
                Quantity = item.Quantity,
                UnitPrice = item.UnitPrice,
                DiscountPercent = item.DiscountPercent,
                SubscriptionId = item.SalesSubscription?.Id,
                Delivery = NullIfEmpty(item.Delivery),
                Invoiced = item.OutgoingInvoiceItem != null,
                Unit = UnitSymbol(item.UnitOfMeasure, item.Service?.UnitOfMeasure),
                BillingFrequency = item.BillingFrequency == null || item.BillingFrequency.Code == BillingFrequency.UNKNOWN.Code ? null : item.BillingFrequency.Code,
                ValidFrom = item.ValidFrom,
                BillingStart = item.BillingStart,
                LastDayOfMonth = item.LastDayOfMonth,
                ValidTo = item.ValidTo,
            });
        }
        return orderState;
    }

    public static lib.Models.Sync.SubscriptionState SubscriptionToState(SalesSubscription subscription) => new lib.Models.Sync.SubscriptionState
    {
        Id = subscription.Id,
        Name = subscription.Name,
        ServiceId = subscription.Service?.Id,
        Quantity = subscription.Quantity,
        UnitPrice = subscription.UnitPrice,
        ValidFrom = subscription.ValidFrom,
        ValidTo = subscription.ValidTo,
        NextBilling = subscription.NextBilling,
        LastBilling = subscription.LastBilling,
        LastDayOfMonth = subscription.LastDayOfMonth,
        DateModified = subscription.DateModified,
        BillingFrequency = ServiceManagementService.FrequencyOf(subscription)?.Code,
        OrderItemIds = subscription.OrderItems.Select(i => i.Id).ToList(),
    };

    private static lib.Models.Sync.SaleState SaleToState(Sale sale)
    {
        var state = new lib.Models.Sync.SaleState
        {
            Id = sale.Id,
            ExternalId = NullIfEmpty(sale.CrmId),
            Number = V1ResponseMapper.SaleNumberForResponse(sale),
            Name = sale.Name,
            Status = sale.Status?.Code,
            CompanyId = sale.Customer?.Company?.Id,
            Currency = sale.Currency?.Code,
            DeliveryApp = NullIfEmpty(sale.DeliveryApp),
            DateModified = sale.DateModified,
        };

        foreach (var order in sale.Orders)
            state.Orders.Add(OrderToState(order));

        foreach (var subscription in sale.Subscriptions)
            state.Subscriptions.Add(SubscriptionToState(subscription));

        foreach (var offer in sale.Offers)
            state.Offers.Add(OfferToState(offer));

        return state;
    }
}
