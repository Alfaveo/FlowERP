namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class CompanyActivity
{

    public const int Months = 12;

    public static IQueryable<Customer> Customers(AppDatabase db, IBusinessContext<UserProfile> ctx, Customer keep)
    {
        var set = Scope.Customers(db, ctx, db.CustomerSet);
        if (keep == null)
            return set.Where(c => c.Company.CustomerActive);
        var id = keep.Id;
        return set.Where(c => c.Company.CustomerActive || c.Id == id);
    }

    public static IQueryable<Supplier> Suppliers(AppDatabase db, IBusinessContext<UserProfile> ctx, Supplier keep)
    {
        var set = Scope.Suppliers(db, ctx, db.SupplierSet);
        if (keep == null)
            return set.Where(s => s.Company.SupplierActive);
        var id = keep.Id;
        return set.Where(s => s.Company.SupplierActive || s.Id == id);
    }
}
