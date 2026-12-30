namespace FlowERP;

public class SaleBuilderHandler
{

    public static Customer CustomerOf(SaleBuilder saleBuilder) => saleBuilder?.Customer;

    public static Currency CurrencyOf(SaleBuilder saleBuilder) => saleBuilder?.Customer != null ? saleBuilder.Customer.Currency : saleBuilder?.Currency;

    public static Sale CreateSale(AppDatabase db, SaleBuilder saleBuilder)
    {
        var offer = saleBuilder.DocumentType.Code switch
        {
            nameof(BusinessDocumentType.OFFER) => true,
            nameof(BusinessDocumentType.ORDER) => false,
            _ => throw new InvalidOperationException($"Unexpected document type: {saleBuilder.DocumentType.Name}"),
        };

        GoodsSales.Require(saleBuilder.Items.Any(i => i.Item != null), GoodsSales.Sells(saleBuilder), "sale builder");
        var sale = db.SaleSet.Add(new Sale
        {
            Customer = saleBuilder.Customer,
            Currency = saleBuilder.Currency
        });
        if (offer)
            AddOffer(db, saleBuilder, sale);
        else
            AddOrder(db, saleBuilder, sale);
        return sale;
    }

    private static void AddOffer(AppDatabase db, SaleBuilder saleBuilder, Sale sale)
    {
        var newOffer = db.SalesOfferSet.Add(new SalesOffer { Currency = saleBuilder.Currency });
        newOffer.Items = Lines(db, saleBuilder).Select(l => new SalesOfferItem
        {
            Item = l.Source.Item,
            Service = l.Source.Service,
            UnitOfMeasure = l.Unit,
            Offer = newOffer,
            Name = l.Name,
            Quantity = 1,
            UnitPrice = l.Price,
            ListPrice = l.ListPrice,
            PriceSource = l.PriceSource ?? string.Empty,
        }).ToList();
        sale.Offers.Add(newOffer);
    }

    private static void AddOrder(AppDatabase db, SaleBuilder saleBuilder, Sale sale)
    {
        var newOrder = db.SalesOrderSet.Add(new SalesOrder { Currency = saleBuilder.Currency });
        newOrder.Items = Lines(db, saleBuilder).Select(l => new SalesOrderItem
        {
            Item = l.Source.Item,
            Service = l.Source.Service,
            UnitOfMeasure = l.Unit,
            Order = newOrder,
            Name = l.Name,
            Quantity = 1,
            UnitPrice = l.Price,
            ListPrice = l.ListPrice,
            PriceSource = l.PriceSource ?? string.Empty,
        }).ToList();
        sale.Orders.Add(newOrder);
    }

    private static List<(SaleBuilderItem Source, string Name, UnitOfMeasure Unit, decimal Price, decimal? ListPrice, string PriceSource)> Lines(AppDatabase db, SaleBuilder saleBuilder)
    {
        var defaultUom = db.UnitOfMeasureSet.FirstOrDefault(u => u.DefaultForDocument);
        return saleBuilder.Items.ToList()
            .Select(i =>
            {
                var p = Price(db, saleBuilder.Customer, saleBuilder.Currency, i);
                return (i, i.Item?.Name ?? i.Service?.Name, i.Item?.UnitOfMeasure ?? i.Service?.UnitOfMeasure ?? defaultUom, p.Price, p.ListPrice, p.Source);
            })
            .ToList();
    }

    private static (decimal Price, decimal? ListPrice, string Source) Price(AppDatabase db, Customer customer, Currency currency, SaleBuilderItem line)
    {
        if (line.Item != null) return PricingQuery.GetItemPriceWithSource(db, customer, line.Item, currency);
        if (line.Service != null) return PricingQuery.GetServicePriceWithSource(db, customer, line.Service, currency);
        return (0m, null, string.Empty);
    }
}
