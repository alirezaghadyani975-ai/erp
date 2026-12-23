using Erp.Security.Application;

namespace Erp.Api.Infrastructure;

/// <summary>پشتیبان خودکار روزانه: هر ۱۰ دقیقه نوبت امروز را کنترل می‌کند (تنظیم در «پشتیبان‌گیری»؛ پیش‌فرض خاموش).</summary>
public sealed class BackupWorker(IServiceScopeFactory scopes, ILogger<BackupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (await scope.ServiceProvider.GetRequiredService<BackupService>().RunDueAsync(stop) is not { } done) continue;
                    foreach (var b in done)
                        if (b.Ok) logger.LogInformation("پشتیبان خودکار {Database} در {File} گرفته شد.", b.Database, b.FilePath);
                        else logger.LogError("پشتیبان خودکار {Database} ناموفق بود: {Error}", b.Database, b.Error);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "اجرای پشتیبان خودکار ممکن نشد.");
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
