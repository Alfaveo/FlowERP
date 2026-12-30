namespace FlowERP;

using System;
using System.Collections.Generic;
using lib = Alfaveo.FlowErp.Client;

public class V1ResponseMapper
{

    public static lib.Models.SaleDocuments.Sale SaleToResponse(Sale sale)
    {
        if (sale == null)
        {
            return null;
        }

        return new lib.Models.SaleDocuments.Sale
        {
            Id = sale.Id,
            ExternalId = string.IsNullOrWhiteSpace(sale.CrmId) ? null : sale.CrmId,
            Number = SaleNumberForResponse(sale),
            Name = sale.Name,
            Currency = sale.Currency?.Code,
            DeliveryApp = string.IsNullOrWhiteSpace(sale.DeliveryApp) ? null : sale.DeliveryApp,
            Company = CompanyToReference(sale.Customer?.Company),
        };
    }

    public static lib.Models.SaleDocuments.Sale SaleToDetailedResponse(Sale sale, bool includeDocuments = false)
    {
        if (sale == null)
        {
            return null;
        }

        var saleDtoForResponse = new lib.Models.SaleDocuments.Sale
        {
            Id = sale.Id,
            Number = SaleNumberForResponse(sale),
            Name = sale.Name,
            Company = CompanyToResponse(sale.Customer?.Company),
            Currency = sale.Currency?.Code,
            DeliveryApp = string.IsNullOrWhiteSpace(sale.DeliveryApp) ? null : sale.DeliveryApp,
        };

        if (!includeDocuments)
        {
            return saleDtoForResponse;
        }

        if (sale.Offers != null)
        {
            foreach (var offer in sale.Offers)
            {
                saleDtoForResponse.Offers.Add(OfferToResponse(offer, includeSale: false, includeOrders: false));
            }
        }

        if (sale.Orders != null)
        {
            foreach (var order in sale.Orders)
            {
                saleDtoForResponse.Orders.Add(OrderToResponse(order, includeSale: false, includeOffer: false));
            }
        }

        return saleDtoForResponse;
    }

    public static string SaleNumberForResponse(Sale sale)
    {
        if (sale == null)
        {
            return null;
        }

        return !string.IsNullOrWhiteSpace(sale.RunningNumber)
            ? sale.RunningNumber
            : sale.Number.ToString();
    }

    public static lib.Models.SaleDocuments.SaleOffer OfferToResponse(
        SalesOffer offer,
        bool includeSale = true,
        bool includeOrders = true)
    {
        if (offer == null)
        {
            return null;
        }

        var offerDtoForResponse = new lib.Models.SaleDocuments.SaleOffer
        {
            Id = offer.Id,
            ExternalId = string.IsNullOrWhiteSpace(offer.CrmId) ? null : offer.CrmId,
            Number = offer.Number,
            Status = OfferStatusToResponse(offer.Status),
            InvoiceOnCompletion = offer.InvoiceOnCompletion,
            DeliveryApp = string.IsNullOrWhiteSpace(offer.Sale?.DeliveryApp) ? null : offer.Sale.DeliveryApp,
            ValidUntil = offer.ValidUntil,
            Name = string.IsNullOrWhiteSpace(offer.Name) ? null : offer.Name,
            Intro = string.IsNullOrWhiteSpace(offer.Intro) ? null : offer.Intro,
            Note = offer.Note,
            Conditions = offer.Conditions,
            Sale = includeSale ? SaleToDetailedResponse(offer.Sale) : null,
        };

        if (offer.Items != null)
        {
            foreach (var offerItem in offer.Items)
            {
                offerDtoForResponse.Items.Add(OfferItemToResponse(offerItem));
            }
        }

        if (includeOrders && offer.Orders != null)
        {
            foreach (var order in offer.Orders)
            {
                offerDtoForResponse.Orders.Add(OrderToResponse(order, includeSale: false, includeOffer: false));
            }
        }

        return offerDtoForResponse;
    }

    public static lib.Models.SaleDocuments.SaleOfferItem OfferItemToResponse(SalesOfferItem offerItem)
    {
        if (offerItem == null)
        {
            return null;
        }

        return new lib.Models.SaleDocuments.SaleOfferItem
        {
            Id = offerItem.Id,
            Name = offerItem.Name,
            Description = offerItem.Description,
            Quantity = offerItem.Quantity,
            UnitPrice = offerItem.UnitPrice,
            DiscountPercent = offerItem.DiscountPercent,
            UnitOfMeasure = offerItem.UnitOfMeasure?.Name,
            ItemId = offerItem.Item?.Id,
            ServiceId = offerItem.Service?.Id,
            ExternalId = string.IsNullOrWhiteSpace(offerItem.CrmId) ? null : offerItem.CrmId,
            Delivery = string.IsNullOrWhiteSpace(offerItem.Delivery) ? null : offerItem.Delivery,
        };
    }

    public static lib.Models.SaleDocuments.SaleOrder OrderToResponse(
        SalesOrder order,
        bool includeSale = true,
        bool includeOffer = true,
        IEnumerable<SalesOrderItem> items = null)
    {
        if (order == null)
        {
            return null;
        }

        var orderDtoForResponse = new lib.Models.SaleDocuments.SaleOrder
        {
            Id = order.Id,
            ExternalId = string.IsNullOrWhiteSpace(order.CrmId) ? null : order.CrmId,
            Number = order.Number,
            Status = OrderStatusToResponse(order.Status),
            RequiredDate = order.RequiredDate,
            BillingFrequency = BillingFrequencyToResponse(order.BillingFrequency),
            InvoiceOnCompletion = order.InvoiceOnCompletion,
            DeliveryApp = string.IsNullOrWhiteSpace(order.Sale?.DeliveryApp) ? null : order.Sale.DeliveryApp,
            Sale = includeSale ? SaleToDetailedResponse(order.Sale) : null,
        };

        if (includeOffer && order.Offer != null)
        {

            orderDtoForResponse.Offer = new lib.Models.SaleDocuments.SaleOffer
            {
                Id = order.Offer.Id,
                Number = order.Offer.Number,
                Status = OfferStatusToResponse(order.Offer.Status),
            };
        }

        var itemsToEcho = items ?? order.Items;
        if (itemsToEcho != null)
        {
            foreach (var orderItem in itemsToEcho)
            {
                orderDtoForResponse.Items.Add(OrderItemToResponse(orderItem));
            }
        }

        return orderDtoForResponse;
    }

    public static lib.Models.SaleDocuments.SaleOrderItem OrderItemToResponse(SalesOrderItem orderItem)
    {
        if (orderItem == null)
        {
            return null;
        }

        return new lib.Models.SaleDocuments.SaleOrderItem
        {
            Id = orderItem.Id,
            Name = orderItem.Name,
            Description = orderItem.Description,
            Quantity = orderItem.Quantity,
            UnitPrice = orderItem.UnitPrice,
            DiscountPercent = orderItem.DiscountPercent,
            UnitOfMeasure = orderItem.UnitOfMeasure?.Name,
            ItemId = orderItem.Item?.Id,
            ServiceId = orderItem.Service?.Id,
            SubscriptionId = orderItem.SalesSubscription?.Id,
            ExternalId = string.IsNullOrWhiteSpace(orderItem.CrmId) ? null : orderItem.CrmId,
            Delivery = string.IsNullOrWhiteSpace(orderItem.Delivery) ? null : orderItem.Delivery,
            BillingFrequency = orderItem.BillingFrequency == null || orderItem.BillingFrequency.Code == BillingFrequency.UNKNOWN.Code
                ? (lib.Models.Enums.BillingFrequency?)null
                : BillingFrequencyToResponse(orderItem.BillingFrequency),
            ValidFrom = orderItem.ValidFrom,
            BillingStart = orderItem.BillingStart,
            LastDayOfMonth = orderItem.LastDayOfMonth ? true : (bool?)null,
            ValidTo = orderItem.ValidTo,
        };
    }

    public static lib.Models.PriceLists.CustomerServicePriceList ServicePriceListToResponse(
        CustomerServicePriceList priceList,
        IEnumerable<CustomerServicePriceListItem> rowsForResponse = null,
        IEnumerable<Customer> customersForResponse = null)
    {
        if (priceList == null)
        {
            return null;
        }

        var priceListDtoForResponse = new lib.Models.PriceLists.CustomerServicePriceList
        {
            Id = priceList.Id,
            Name = priceList.Name,
            ValidFrom = priceList.ValidFrom,
            ValidTo = priceList.ValidTo,
            OriginPriceListId = priceList.OriginPriceList?.Id,
            IsDefault = priceList.IsDefault,
            CurrencyCode = priceList.Currency?.Code,
        };

        var rowsToEcho = rowsForResponse ?? priceList.Items;
        if (rowsToEcho != null)
        {
            foreach (var priceListRow in rowsToEcho)
            {
                priceListDtoForResponse.Items.Add(ServicePriceListItemToResponse(priceListRow));
            }
        }

        var customersToEcho = customersForResponse ?? priceList.Customers;
        if (customersToEcho != null)
        {
            foreach (var customer in customersToEcho)
            {
                priceListDtoForResponse.Companies.Add(CompanyToReference(customer?.Company));
            }
        }

        return priceListDtoForResponse;
    }

    public static lib.Models.PriceLists.CustomerServicePriceListItem ServicePriceListItemToResponse(
        CustomerServicePriceListItem priceListRow)
    {
        if (priceListRow == null)
        {
            return null;
        }

        return new lib.Models.PriceLists.CustomerServicePriceListItem
        {
            Id = priceListRow.Id,
            ServiceId = priceListRow.Service?.Id,
            Name = priceListRow.Name,
            Price = priceListRow.Price,
            DiscountPercent = priceListRow.DiscountPercent,
            DiscountAmount = priceListRow.DiscountAmount,
        };
    }

    public static lib.Models.Common.Company CompanyToReference(Company company)
    {
        if (company == null)
        {
            return null;
        }

        return new lib.Models.Common.Company
        {
            Id = company.Id,
            Name = company.Name,
            IdentificationNumber = company.IdentificationNumber,
        };
    }

    public static lib.Models.Common.Company CompanyToResponse(Company company)
    {
        if (company == null)
        {
            return null;
        }

        var companyDtoForResponse = new lib.Models.Common.Company
        {
            Id = company.Id,
            Name = company.Name,
            IdentificationNumber = company.IdentificationNumber,
            VATIdentificationNumber = company.VATIdentificationNumber,
            VATIdentificationNumber_SK = company.VATIdentificationNumber_SK,
            IsCustomer = company.IsCustomer,
            IsSupplier = company.IsSupplier,
            Email = company.Email,
            Phone = company.Phone,
            Note = company.Note,
            BillingCity = company.BillingCity,
            BillingPostalCode = company.BillingPostalCode,

            BillingStreet = company.BillingStreet,
            ShippingCity = company.ShippingCity,
            ShippingPostalCode = company.ShippingPostalCode,
            ShippingStreet = company.ShippingStreet,
            BankAccountNumber = company.BankAccountNumber,
            BankCode = company.BankCode,
        };

        if (company.Contacts != null)
        {
            foreach (var contact in company.Contacts)
            {
                companyDtoForResponse.Contacts.Add(ContactToResponse(contact));
            }
        }

        return companyDtoForResponse;
    }

    public static lib.Models.Common.Contact ContactToResponse(Contact contact)
    {
        if (contact == null)
        {
            return null;
        }

        return new lib.Models.Common.Contact
        {
            Id = contact.Id,
            Name = contact.Name,
            Title = contact.Title,
            Email = contact.Email,
            Phone = contact.Phone,
            Note = contact.Note,
            Status = ContactStatusToResponse(contact.Status),
        };
    }

    public static lib.Models.Enums.DocumentStatuses.SalesOfferStatus OfferStatusToResponse(SalesOfferStatus status)
    {
        return Enum.TryParse<lib.Models.Enums.DocumentStatuses.SalesOfferStatus>(status?.Code, out var parsedStatus)
            ? parsedStatus
            : lib.Models.Enums.DocumentStatuses.SalesOfferStatus.NEW;
    }

    public static lib.Models.Enums.DocumentStatuses.SalesOrderStatus OrderStatusToResponse(SalesOrderStatus status)
    {
        return Enum.TryParse<lib.Models.Enums.DocumentStatuses.SalesOrderStatus>(status?.Code, out var parsedStatus)
            ? parsedStatus
            : lib.Models.Enums.DocumentStatuses.SalesOrderStatus.NEW;
    }

    public static lib.Models.Enums.BillingFrequency BillingFrequencyToResponse(BillingFrequency frequency)
    {
        return Enum.TryParse<lib.Models.Enums.BillingFrequency>(frequency?.Code, out var parsedFrequency)
            ? parsedFrequency
            : lib.Models.Enums.BillingFrequency.UNKNOWN;
    }

    public static lib.Models.Enums.ContactPersonStatus? ContactStatusToResponse(ContactPersonStatus status)
    {
        if (status == null)
        {
            return null;
        }

        return Enum.TryParse<lib.Models.Enums.ContactPersonStatus>(status.Code, out var parsedStatus)
            ? parsedStatus
            : (lib.Models.Enums.ContactPersonStatus?)null;
    }
}
