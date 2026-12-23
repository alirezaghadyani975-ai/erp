using Erp.Security.Application;
using Erp.SharedKernel.Domain;
using Microsoft.Data.SqlClient;

namespace Erp.Security.Infrastructure;

internal sealed class BackupRunner(CentralDatabase central) : IBackupRunner
{
    /// <summary>شماره خطاهای SQL Server برای باز نشدن یا نوشته نشدن فایل پشتیبان.</summary>
    private const int CannotOpenDevice = 3201, WriteFailed = 3202, BackupDenied = 262;

    public string CentralDatabase => DatabaseOf(central.ConnectionString);

    public string DatabaseOf(string connectionString) => new SqlConnectionStringBuilder(connectionString).InitialCatalog;

    public async Task<string?> DefaultFolderAsync(CancellationToken ct)
    {
        await using var connection = new SqlConnection(central.ConnectionString);
        await connection.OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS NVARCHAR(300))", connection);
        return (await cmd.ExecuteScalarAsync(ct) as string)?.TrimEnd('\\') is { Length: > 0 } path ? path : null;
    }

    public async Task<long?> BackupAsync(string? connectionString, string filePath, CancellationToken ct)
    {
        connectionString ??= central.ConnectionString;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        // نسخه Express فشرده‌سازی پشتیبان ندارد (EngineEdition = 4)
        await using var cmd = new SqlCommand("""
            DECLARE @sql NVARCHAR(MAX) = N'BACKUP DATABASE ' + QUOTENAME(DB_NAME()) + N' TO DISK = @f WITH COPY_ONLY, FORMAT, INIT, CHECKSUM, STATS = 100'
                + CASE WHEN CAST(SERVERPROPERTY('EngineEdition') AS INT) = 4 THEN N'' ELSE N', COMPRESSION' END;
            EXEC sys.sp_executesql @sql, N'@f NVARCHAR(400)', @f = @file;
            IF HAS_PERMS_BY_NAME(N'msdb.dbo.backupset', 'OBJECT', 'SELECT') = 1
                SELECT TOP (1) CAST(COALESCE(compressed_backup_size, backup_size) AS BIGINT) FROM msdb.dbo.backupset
                WHERE database_name = DB_NAME() ORDER BY backup_set_id DESC;
            """, connection) { CommandTimeout = 3600 };
        cmd.Parameters.AddWithValue("@file", filePath);
        try { return await cmd.ExecuteScalarAsync(ct) as long?; }
        catch (SqlException ex)
        {
            var numbers = ex.Errors.Cast<SqlError>().Select(e => e.Number).ToList();
            if (numbers.Any(n => n is CannotOpenDevice or WriteFailed))
                throw new DomainException($"SQL Server نتوانست فایل {filePath} را بنویسد؛ پوشه باید روی خود سرور باشد، جا داشته باشد و سرویس SQL Server اجازه نوشتن در آن داشته باشد.");
            if (numbers.Contains(BackupDenied)) throw new DomainException("حساب اتصال برنامه اجازه پشتیبان‌گیری از این دیتابیس را ندارد.");
            throw;
        }
    }
}
