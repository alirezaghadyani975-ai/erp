using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Security.Domain;

/// <summary>تنظیم پشتیبان‌گیری خودکار (sec.BackupSettings، یک ردیف).</summary>
public class BackupSettings
{
    private BackupSettings() { } // EF

    public byte Id { get; private set; }
    public bool IsEnabled { get; private set; }
    /// <summary>ساعت شروع پشتیبان خودکار روزانه (وقت سرور).</summary>
    public byte Hour { get; private set; }
    /// <summary>پوشه روی سرور SQL؛ null = پوشه پیش‌فرض پشتیبان SQL Server.</summary>
    public string? Folder { get; private set; }

    public void Update(bool isEnabled, int hour, string? folder)
    {
        if (hour is < 0 or > 23) throw new DomainException("ساعت پشتیبان‌گیری باید بین ۰ و ۲۳ باشد.");
        folder = PersianText.NormalizeOrNull(folder)?.TrimEnd('\\');
        if (folder is not null)
        {
            // مسیر را SQL Server می‌خواند؛ فقط مسیر کامل دیسک یا شبکه و بدون نویسه‌های ویژه
            var rooted = folder.Length >= 2 && char.IsAsciiLetter(folder[0]) && folder[1] == ':' && (folder.Length == 2 || folder[2] == '\\') || folder.StartsWith(@"\\", StringComparison.Ordinal);
            if (!rooted) throw new DomainException(@"مسیر کامل پوشه را روی سرور وارد کنید (مثل D:\Backup\ERP).");
            if (folder.IndexOfAny(['"', '<', '>', '|', '?', '*', '/', '\'']) >= 0 || folder.Contains("..")) throw new DomainException("مسیر پوشه نویسه غیرمجاز دارد.");
            if (folder.Length > 200) throw new DomainException("مسیر پوشه حداکثر ۲۰۰ نویسه است.");
        }
        (IsEnabled, Hour, Folder) = (isEnabled, (byte)hour, folder);
    }
}

/// <summary>سابقه پشتیبان یک دیتابیس (sec.Backups).</summary>
public class BackupRecord
{
    private BackupRecord() { } // EF

    public BackupRecord(string databaseName, string filePath, DateTime startedAt, DateTime finishedAt, long? sizeBytes, string? error,
        bool isAutomatic, string? userName)
    {
        (DatabaseName, FilePath, StartedAt, FinishedAt, SizeBytes, IsAutomatic, UserName) =
            (databaseName, filePath, startedAt, finishedAt, sizeBytes, isAutomatic, userName);
        Error = error is { Length: > 500 } ? error[..500] : error;
    }

    public int Id { get; private set; }
    public string DatabaseName { get; private set; } = null!;
    public string FilePath { get; private set; } = null!;
    public DateTime StartedAt { get; private set; }
    public DateTime FinishedAt { get; private set; }
    public long? SizeBytes { get; private set; }
    public string? Error { get; private set; }
    public bool IsAutomatic { get; private set; }
    public string? UserName { get; private set; }
}
