using System.Globalization;
using Erp.Security.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Security.Application;

/// <param name="DefaultFolder">پوشه‌ای که وقتی Folder خالی است به کار می‌رود.</param>
public sealed record BackupSettingsDto(bool IsEnabled, int Hour, string? Folder, string? DefaultFolder);

public sealed record BackupDto(int Id, string Database, string FilePath, string StartedAt, int Seconds, long? SizeBytes, string? Error, bool IsAutomatic, string? UserName)
{
    public bool Ok => Error is null;
}

/// <summary>اجرای پشتیبان روی SQL Server (پیاده‌سازی در Infrastructure).</summary>
public interface IBackupRunner
{
    /// <summary>پوشه پیش‌فرض پشتیبان نمونه SQL Server.</summary>
    Task<string?> DefaultFolderAsync(CancellationToken ct);

    string CentralDatabase { get; }

    string DatabaseOf(string connectionString);

    /// <summary>پشتیبان کامل (COPY_ONLY تا زنجیره پشتیبان‌های دیگر سرور به هم نخورد)؛ فایل هم‌نام بازنویسی می‌شود. خروجی: حجم فایل.</summary>
    /// <param name="connectionString">null = دیتابیس مرکزی.</param>
    Task<long?> BackupAsync(string? connectionString, string filePath, CancellationToken ct);
}

/// <summary>
/// پشتیبان‌گیری از دیتابیس مرکزی و همه شرکت‌های فعال، دستی یا خودکار روزانه (BackupWorker در Host).
/// خودکار: فایل روز هفته بازنویسی می‌شود (هفت نسخه آخر) و اولین پشتیبان موفق هر ماه در فایل همان ماه هم می‌ماند.
/// </summary>
public class BackupService(ISecurityDbContext db, IAccessControl access, IClientInfo client, IBackupRunner runner, TimeProvider clock)
{
    private static readonly SemaphoreSlim Running = new(1, 1);

    public async Task<BackupSettingsDto> GetSettingsAsync(CancellationToken ct)
    {
        access.Demand(SecurityPermissions.Backup);
        var s = await db.BackupSettings.AsNoTracking().SingleAsync(ct);
        return new BackupSettingsDto(s.IsEnabled, s.Hour, s.Folder, await runner.DefaultFolderAsync(ct));
    }

    public async Task SaveSettingsAsync(bool isEnabled, int hour, string? folder, CancellationToken ct)
    {
        access.Demand(SecurityPermissions.Backup);
        var s = await db.BackupSettings.SingleAsync(ct);
        s.Update(isEnabled, hour, folder);
        db.Add(new SecurityLogEntry(SecurityEvent.SettingsChanged, null, null, access.UserId, null, client.Ip,
            $"پشتیبان‌گیری خودکار: {(s.IsEnabled ? $"روشن، ساعت {s.Hour}" : "خاموش")}، پوشه {s.Folder ?? "پیش‌فرض"}", clock.GetUtcNow().UtcDateTime));
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<BackupDto>> HistoryAsync(CancellationToken ct)
    {
        access.Demand(SecurityPermissions.Backup);
        var rows = await db.Backups.AsNoTracking().OrderByDescending(b => b.Id).Take(100).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    /// <summary>پشتیبان دستی همین حالا؛ فایل‌ها تاریخ و ساعت دارند و بازنویسی نمی‌شوند.</summary>
    public async Task<List<BackupDto>> RunNowAsync(string? userName, CancellationToken ct)
    {
        access.Demand(SecurityPermissions.Backup);
        return await RunAsync(false, userName, ct);
    }

    /// <summary>اگر نوبت پشتیبان خودکار امروز رسیده و هنوز گرفته نشده باشد، می‌گیرد (بعد از خطا هر ساعت دوباره). بدون کاربر؛ فقط از BackupWorker.</summary>
    /// <returns>null = نوبتش نبود.</returns>
    public async Task<List<BackupDto>?> RunDueAsync(CancellationToken ct)
    {
        var s = await db.BackupSettings.AsNoTracking().SingleAsync(ct);
        var now = clock.GetLocalNow();
        if (!s.IsEnabled || now.Hour < s.Hour) return null;
        var dayStart = new DateTimeOffset(now.Date, now.Offset).UtcDateTime;
        var today = await db.Backups.AsNoTracking().Where(b => b.IsAutomatic && b.StartedAt >= dayStart).ToListAsync(ct);
        // گروه آخرین نوبت: همه دیتابیس‌ها موفق بوده‌اند؟
        if (today.GroupBy(b => b.DatabaseName).Select(g => g.OrderByDescending(b => b.Id).First()).ToList() is { Count: > 0 } last)
        {
            if (last.All(b => b.Error is null) && last.Count >= (await TargetsAsync(ct)).Count) return null;
            if (last.Max(b => b.StartedAt) > clock.GetUtcNow().UtcDateTime.AddHours(-1)) return null;
        }
        return await RunAsync(true, null, ct);
    }

    private async Task<List<(string Name, string? Connection)>> TargetsAsync(CancellationToken ct)
    {
        var companies = await db.Companies.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Id).Select(c => c.ConnectionString).ToListAsync(ct);
        // چند شرکت با یک دیتابیس فقط یک پشتیبان می‌خواهند
        return [(runner.CentralDatabase, null), .. companies.Select(c => (runner.DatabaseOf(c), (string?)c)).DistinctBy(x => x.Item1, StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<List<BackupDto>> RunAsync(bool automatic, string? userName, CancellationToken ct)
    {
        if (!await Running.WaitAsync(0, ct)) throw new DomainException("پشتیبان‌گیری دیگری در حال انجام است؛ کمی بعد دوباره امتحان کنید.");
        try
        {
            var folder = (await db.BackupSettings.AsNoTracking().SingleAsync(ct)).Folder ?? await runner.DefaultFolderAsync(ct)
                ?? throw new DomainException("پوشه پیش‌فرض پشتیبان SQL Server پیدا نشد؛ پوشه را در همین صفحه مشخص کنید.");
            var now = clock.GetLocalNow().DateTime;
            var calendar = new PersianCalendar();
            var month = $"{calendar.GetYear(now)}-{calendar.GetMonth(now):00}";
            var result = new List<BackupDto>();
            foreach (var (name, connection) in await TargetsAsync(ct))
            {
                if (!automatic)
                {
                    result.Add(await OneAsync(name, connection, $@"{folder}\{name}_{month}-{calendar.GetDayOfMonth(now):00}_{now:HHmmss}.bak", false, userName, ct));
                    continue;
                }
                var day = await OneAsync(name, connection, $@"{folder}\{name}_day{((int)now.DayOfWeek + 1) % 7 + 1}.bak", true, null, ct);
                result.Add(day);
                var monthly = $@"{folder}\{name}_{month}.bak";
                if (day.Ok && !await db.Backups.AnyAsync(b => b.FilePath == monthly && b.Error == null, ct))
                    result.Add(await OneAsync(name, connection, monthly, true, null, ct));
            }
            return result;
        }
        finally { Running.Release(); }
    }

    private async Task<BackupDto> OneAsync(string name, string? connection, string file, bool automatic, string? userName, CancellationToken ct)
    {
        var started = clock.GetUtcNow().UtcDateTime;
        long? size = null;
        string? error = null;
        try { size = await runner.BackupAsync(connection, file, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { error = ex is DomainException ? ex.Message : $"پشتیبان گرفته نشد: {ex.Message}"; }
        var record = new BackupRecord(name, file, started, clock.GetUtcNow().UtcDateTime, size, error, automatic, userName);
        db.Add(record);
        await db.SaveChangesAsync(ct);
        return ToDto(record);
    }

    private static BackupDto ToDto(BackupRecord b) => new(b.Id, b.DatabaseName, b.FilePath, PersianDate.ToPersianDateTime(b.StartedAt),
        (int)Math.Ceiling((b.FinishedAt - b.StartedAt).TotalSeconds), b.SizeBytes, b.Error, b.IsAutomatic, b.UserName);
}

/// <summary>پشتیبان‌گیری خاموش، ناموفق یا عقب‌مانده؛ فقط برای کسی که مجوزش را دارد.</summary>
public class BackupReminders(ISecurityDbContext db, IAccessControl access, TimeProvider clock) : IReminderSource
{
    private const string Backups = "sec.backup";

    public IEnumerable<ReminderKind> Kinds
    {
        get { if (access.Has(SecurityPermissions.Backup)) yield return new(Backups, "پشتیبان‌گیری از اطلاعات"); }
    }

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        if (!access.Has(SecurityPermissions.Backup)) return [];
        const string url = "/admin/backup";
        var settings = await db.BackupSettings.AsNoTracking().SingleAsync(ct);
        var last = await db.Backups.AsNoTracking().OrderByDescending(b => b.Id).FirstOrDefaultAsync(ct);
        var lastOk = await db.Backups.AsNoTracking().Where(b => b.Error == null).OrderByDescending(b => b.Id).Select(b => (DateTime?)b.StartedAt).FirstOrDefaultAsync(ct);
        if (last?.Error is not null)
            return [new Reminder(Backups, $"آخرین پشتیبان‌گیری ({PersianDate.ToPersianDateTime(last.StartedAt)}) ناموفق بود.", url, true)];
        if (lastOk is null || lastOk < clock.GetUtcNow().UtcDateTime.AddDays(-2))
            return [new Reminder(Backups, lastOk is { } at ? $"آخرین پشتیبان از داخل برنامه مال {PersianDate.ToPersianDateTime(at)} است."
                : "هنوز از داخل برنامه پشتیبانی گرفته نشده است.", url, true)];
        return settings.IsEnabled ? [] : [new Reminder(Backups, "پشتیبان‌گیری خودکار روزانه خاموش است.", url)];
    }
}
