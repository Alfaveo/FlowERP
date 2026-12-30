namespace FlowERP;

using System;
using System.Linq;

public static class ServiceMonthlyInvoicing
{

    public static bool CanSwitch(AppDatabase db, IBusinessContext<UserProfile> ctx) => Access.Can(ctx, db, Permission.TenantManage);

    public static bool KeepsFlag(AppDatabase db, IBusinessContext<UserProfile> ctx, Service service)
    {
        if (service == null || CanSwitch(db, ctx))
            return true;
        var (flag, isService) = Stored(db, service);
        return flag == service.MonthlyInvoicing && (!flag || isService == IsService(service));
    }

    private static bool IsService(Service service) => service.Type != null && service.Type.Code == ServiceType.SERVICE.Code;

    private static (bool Flag, bool IsService) Stored(AppDatabase db, Service service)
    {
        var id = service.Id;
        if (id == Guid.Empty)
            return (false, false);
        var rows = db.ServiceSet.Where(s => s.Id == id).Select(s => new { s.MonthlyInvoicing, IsService = s.Type == ServiceType.SERVICE }).Take(1).ToList();
        return rows.Count == 0 ? (false, false) : (rows[0].MonthlyInvoicing, rows[0].IsService);
    }
}
