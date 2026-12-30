namespace FlowERP;

using System;

public static class PriceListValidity
{

    public static string Of(DateTime? validFrom, DateTime? validTo)
    {
        var today = Clock.Today;

        if (validTo.HasValue && validTo.Value < today)
            return App.Translations.PriceListEnded;
        if (validFrom.HasValue && validFrom.Value > today)
            return App.Translations.PriceListNotYetValid;
        return App.Translations.PriceListValid;
    }

    public static string Caption(DateTime? validFrom, DateTime? validTo) => string.Format(App.Translations.PriceListValidityCaption, Of(validFrom, validTo));
}
