using Erp.BaseData.Application.Attachments;
using Erp.BaseData.Application.Banks;
using Erp.BaseData.Application.Lookups;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Application.Taxes;
using Erp.BaseData.Application.Users;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.BaseData.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddBaseDataApplication(this IServiceCollection services)
    {
        services.AddSingleton(BaseDataPermissions.List);
        services.AddScoped<PersonService>();
        services.AddScoped<LookupService>();
        services.AddScoped<BankService>();
        services.AddScoped<VatRateService>();
        services.AddScoped<UserStateService>();
        services.AddScoped<RecordAttachmentService>();
        services.AddScoped<Companies.CompanyProfileService>();
        return services;
    }
}
