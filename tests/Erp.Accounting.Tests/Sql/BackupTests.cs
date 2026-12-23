using Erp.Security.Application;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Accounting.Tests.Sql;

/// <summary>پشتیبان‌گیری (اسکریپت مرکزی ۰۳) با اجراکننده ساختگی؛ خود دستور BACKUP در برنامه امتحان می‌شود.</summary>
[Collection(CentralCollection.Name)]
public class BackupTests(CentralFixture db)
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Runner : IBackupRunner
    {
        public readonly List<string> Files = [];
        public bool Fail;
        public string CentralDatabase => "Central";
        public Task<string?> DefaultFolderAsync(CancellationToken ct) => Task.FromResult<string?>(@"D:\Default");
        public string DatabaseOf(string connectionString) => "Company"; // هر دو شرکت آزمون یک دیتابیس دارند
        public Task<long?> BackupAsync(string? connectionString, string filePath, CancellationToken ct)
        {
            if (Fail) throw new DomainException("پوشه نیست.");
            Files.Add(filePath);
            return Task.FromResult<long?>(1000);
        }
    }

    [Fact]
    public async Task Daily_backup_rotates_runs_once_a_day_and_retries_after_failure()
    {
        if (!db.Enabled) return;
        // ۱۴۰۵/۰۲/۰۵ شنبه
        var (clock, runner) = (new Clock { Now = new DateTimeOffset(2026, 4, 25, 8, 0, 0, TimeSpan.Zero) }, new Runner());
        async Task<T> Run<T>(Func<BackupService, Task<T>> f)
        {
            await using var scope = db.Services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            return await f(new BackupService(sp.GetRequiredService<ISecurityDbContext>(), sp.GetRequiredService<IAccessControl>(),
                sp.GetRequiredService<Erp.SharedKernel.Abstractions.IClientInfo>(), runner, clock));
        }
        Task Save(bool on, int hour, string? folder) => Run(async s => { await s.SaveSettingsAsync(on, hour, folder, default); return 0; });
        Task<List<BackupDto>?> Due() => Run(s => s.RunDueAsync(default));
        async Task<List<string>> Reminders()
        {
            await using var scope = db.Services.CreateAsyncScope();
            return (await new BackupReminders(scope.ServiceProvider.GetRequiredService<ISecurityDbContext>(), new FullAccess(), clock).GetAsync(default)).Select(r => r.Text).ToList();
        }

        Assert.Contains("هنوز از داخل برنامه", Assert.Single(await Reminders()));
        Assert.Null(await Due()); // پیش‌فرض خاموش
        foreach (var bad in new[] { "Backup", @"..\x", @"D:\a'b", "/tmp", @"D:\a\..\b" }) await Assert.ThrowsAsync<DomainException>(() => Save(true, 9, bad));
        await Assert.ThrowsAsync<DomainException>(() => Save(true, 24, null));
        await Save(true, 9, @"D:\Bak\");
        Assert.Null(await Due()); // هنوز ساعت ۸ است

        clock.Now = clock.Now.AddHours(1);
        runner.Fail = true;
        Assert.All((await Due())!, b => Assert.Equal("پوشه نیست.", b.Error));
        Assert.Contains("ناموفق", Assert.Single(await Reminders()));
        runner.Fail = false;
        clock.Now = clock.Now.AddMinutes(30);
        Assert.Null(await Due()); // تا یک ساعت بعد از خطا دوباره نه
        clock.Now = clock.Now.AddMinutes(31);
        await Due();
        Assert.Equal([@"D:\Bak\Central_day1.bak", @"D:\Bak\Central_1405-02.bak", @"D:\Bak\Company_day1.bak", @"D:\Bak\Company_1405-02.bak"], runner.Files);
        Assert.Empty(await Reminders());
        clock.Now = clock.Now.AddHours(5);
        Assert.Null(await Due()); // نوبت امروز گرفته شده

        runner.Files.Clear();
        clock.Now = clock.Now.AddDays(1);
        await Due();
        Assert.Equal([@"D:\Bak\Central_day2.bak", @"D:\Bak\Company_day2.bak"], runner.Files); // نسخه ماه یک بار
        clock.Now = clock.Now.AddDays(3);
        Assert.Contains("آخرین پشتیبان", Assert.Single(await Reminders()));

        runner.Files.Clear();
        await Save(false, 9, null);
        var manual = await Run(s => s.RunNowAsync("admin", default));
        Assert.All(manual, b => Assert.True(b is { Ok: true, IsAutomatic: false, UserName: "admin" }));
        Assert.StartsWith(@"D:\Default\Central_1405-02-", runner.Files[0]);
        Assert.Contains("خاموش", Assert.Single(await Reminders()));

        using var _ = TestAccess.As(new Restricted(5));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run(s => s.RunNowAsync(null, default)));
        await Assert.ThrowsAsync<ForbiddenException>(() => Run(s => s.HistoryAsync(default)));
    }
}
