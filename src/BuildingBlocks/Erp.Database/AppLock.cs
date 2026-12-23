using System.Data;
using System.Data.Common;
using Erp.SharedKernel.Domain;

namespace Erp.Database;

/// <summary>قفل نام‌دار SQL Server (sp_getapplock) که با پایان تراکنش خودش آزاد می‌شود.</summary>
internal static class AppLock
{
    private const int TimeoutMs = 20_000;

    public static async Task TakeAsync(DbConnection connection, DbTransaction transaction, string resource, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "sp_getapplock";
        cmd.CommandType = CommandType.StoredProcedure;
        cmd.CommandTimeout = TimeoutMs / 1000 + 10;
        Add(cmd, "@Resource", resource);
        Add(cmd, "@LockMode", "Exclusive");
        Add(cmd, "@LockOwner", "Transaction");
        Add(cmd, "@LockTimeout", TimeoutMs);
        var result = cmd.CreateParameter();
        result.Direction = ParameterDirection.ReturnValue;
        result.DbType = DbType.Int32;
        cmd.Parameters.Add(result);
        await cmd.ExecuteNonQueryAsync(ct);
        if (result.Value is not int code || code < 0)
            throw new DomainException("کاربر دیگری هم‌زمان در حال ثبت است و کارش هنوز تمام نشده؛ چند لحظه بعد دوباره ذخیره کنید.");
    }

    private static void Add(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }
}
