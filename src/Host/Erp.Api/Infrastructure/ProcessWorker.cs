using Erp.Forms.Application;
using Erp.Security.Application;
using Erp.SharedKernel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Infrastructure;

/// <summary>هر دقیقه: مرحله‌های «انتظار» که وقتشان رسیده و کارهایی که مهلتشان گذشته، در همه شرکت‌های فعال.</summary>
public sealed class ProcessWorker(IServiceScopeFactory scopes, ILogger<ProcessWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                List<Erp.Security.Domain.Company> companies;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    companies = await scope.ServiceProvider.GetRequiredService<ISecurityDbContext>().Companies.AsNoTracking().Where(c => c.IsActive).ToListAsync(stop);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "فهرست شرکت‌ها برای پیگیری فرایندها خوانده نشد.");
                    continue;
                }
                foreach (var company in companies)
                    try { await RunAsync(company, stop); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "پیگیری فرایندهای شرکت {Company} ممکن نشد.", company.Key); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunAsync(Erp.Security.Domain.Company company, CancellationToken stop)
    {
        AsyncServiceScope Scope()
        {
            var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<AppSession>().BeginSystem(company);
            return scope;
        }

        List<long> due;
        await using (var scope = Scope()) due = await scope.ServiceProvider.GetRequiredService<ProcessRuntime>().DueAsync(stop);
        foreach (var id in due)
        {
            try
            {
                // هر فرایند در scope و تراکنش خودش؛ خطای یکی بقیه را نگه نمی‌دارد
                await using var scope = Scope();
                await scope.ServiceProvider.GetRequiredService<ProcessRuntime>().TickAsync(id, stop);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (ex is not DomainException) logger.LogError(ex, "ادامه خودکار فرایند {Instance} در شرکت {Company} ممکن نشد.", id, company.Key);
                await using var scope = Scope();
                await scope.ServiceProvider.GetRequiredService<ProcessRuntime>().RecordErrorAsync(id, ErrorMessages.ForUser(ex) ?? "خطای فنی؛ در لاگ برنامه ثبت شد.", stop);
            }
        }
    }
}
