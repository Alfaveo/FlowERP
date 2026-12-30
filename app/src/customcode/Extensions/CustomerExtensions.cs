namespace FlowERP;

using System;
using System.Collections.Generic;

public sealed record PriceQuestion(Customer Customer, Service Service, Item Item, Currency Currency, DateTime AsOf, decimal CorePrice);

public interface IPriceExtension
{

    string TenantCode { get; }

    string Name { get; }

    decimal? Price(PriceQuestion question);
}

public static partial class CustomerExtensions
{
    private static readonly Dictionary<string, IPriceExtension> Prices = new(StringComparer.OrdinalIgnoreCase);

    static partial void Register();

    public static void Load()
    {
        Prices.Clear();
        Register();
    }

    private static void Add(IPriceExtension extension)
    {
        if (string.IsNullOrWhiteSpace(extension.TenantCode) || string.IsNullOrWhiteSpace(extension.Name))
            throw new InvalidOperationException($"The price extension {extension.GetType().Name} names no company or has no name.");
        if (!Prices.TryAdd(extension.TenantCode, extension))
            throw new InvalidOperationException($"The company {extension.TenantCode} has two price extensions.");
    }

    public static (decimal Price, string Source)? PriceOf(Tenant tenant, PriceQuestion question)
    {
        if (tenant?.Code == null || !Prices.TryGetValue(tenant.Code, out var extension))
            return null;
        decimal? price;
        try
        {
            price = extension.Price(question);
        }
        catch (Exception ex)
        {
            App.Log.Error($"[Extensions] {extension.GetType().Name} failed", ex);
            throw Refused(extension, question);
        }
        if (price < 0m)
        {
            App.Log.Error($"[Extensions] {extension.GetType().Name} returned a negative price");
            throw Refused(extension, question);
        }
        return price == null ? null : (price.Value, extension.Name);
    }

    private static BusinessException Refused(IPriceExtension extension, PriceQuestion question) =>
        new(string.Format(App.Translations.MsgExtensionPriceFailed,
            System.Net.WebUtility.HtmlEncode(extension.Name),
            System.Net.WebUtility.HtmlEncode(question.Service?.Name ?? question.Item?.Name ?? "")));
}
