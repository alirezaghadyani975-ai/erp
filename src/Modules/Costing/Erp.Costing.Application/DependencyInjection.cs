using Erp.Costing.Application.Absorption;
using Erp.Costing.Application.Centers;
using Erp.Costing.Application.Factors;
using Erp.Costing.Application.Setup;
using Erp.Costing.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Costing.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddCostingApplication(this IServiceCollection services)
    {
        services.AddSingleton(CostingPermissions.List);
        services.AddScoped<CostSetupService>();
        services.AddScoped<CostFactorService>();
        services.AddScoped<CostCenterService>();
        services.AddScoped<LaborRateService>();
        services.AddScoped<ServiceBaseService>();
        services.AddScoped<AllocationService>();
        services.AddScoped<AbsorptionReportService>();
        services.AddScoped<IProductionAbsorption, ProductionAbsorption>();
        return services;
    }
}
