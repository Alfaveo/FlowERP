namespace FlowERP;

using System;
using System.Linq;

public static class InstanceDefaults
{
    public static void Ensure(AppDatabase db)
    {

        if (!db.UnitOfMeasureSet.Any())
        {
            var units = new[]
            {
                new UnitOfMeasure { Name = "Piece",    Symbol = "ks", DefaultForDocument = true, ReviewStatus = ReviewStatus.IS_KNOWN },
                new UnitOfMeasure { Name = "Kilogram", Symbol = "kg", DefaultWeightUnit = true, ReviewStatus = ReviewStatus.IS_KNOWN },
                new UnitOfMeasure { Name = "Gram",     Symbol = "g", ReviewStatus = ReviewStatus.IS_KNOWN  },
                new UnitOfMeasure { Name = "Meter",    Symbol = "m", ReviewStatus = ReviewStatus.IS_KNOWN  },
                new UnitOfMeasure { Name = "Litre",    Symbol = "l", ReviewStatus = ReviewStatus.IS_KNOWN  },
                new UnitOfMeasure { Name = "Hour",     Symbol = "h", ReviewStatus = ReviewStatus.IS_KNOWN  },
                new UnitOfMeasure { Name = "Package",  Symbol = "bal", ReviewStatus = ReviewStatus.IS_KNOWN },
            };

            foreach (var unit in units)
            {
                db.UnitOfMeasureSet.Add(unit);
            }
        }

        if (!db.CurrencySet.Any())
        {
            var currencies = new[]
            {
                new Currency { Name = "Czech Koruna", Symbol = "Kč", Code = "CZK", IsDefault = true },
                new Currency { Name = "Euro", Symbol = "€", Code = "EUR" },
                new Currency { Name = "British Pound", Symbol = "£", Code = "GBP" },
                new Currency { Name = "US Dollar", Symbol = "$", Code = "USD" },
            };

            foreach (var curr in currencies)
            {
                db.CurrencySet.Add(curr);
            }
        }

        db.SaveChanges();

        App.Log.Info("InstanceSetup tenancy: " + TenantSeed.OnStartup(db));
    }
}
