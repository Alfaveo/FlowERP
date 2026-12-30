namespace FlowERP;

using System;
using Microsoft.Extensions.DependencyInjection;

public static class AppServices
{
    public static void Configure(IServiceCollection services)
    {
        CustomerExtensions.Load();

        services.AddHostedService<MesPartnerLoop>();
        services.AddHostedService<FaktAppRetryLoop>();
        services.AddHostedService<EngineQueueLoop>();
    }
}
