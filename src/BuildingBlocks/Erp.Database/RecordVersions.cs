using System.Data;
using System.Data.Common;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;

namespace Erp.Database;

/// <summary>
/// جلوگیری از بازنویسی بی‌صدا: نسخه هر فرم = آخرین ردیفش در audit.ChangeLog (خودش یا زیرمجموعه‌هایش؛ پیوست‌ها جزو فرم نیستند).
/// نسخه‌ای که کاربر دیده با <see cref="Expect"/> داده می‌شود و پیش از اولین نوشتن عملیات، در همان تراکنش کنترل می‌شود
/// (<see cref="AuditInterceptor"/>). چون همه فرم‌ها لاگ دارند، جدول‌ها ستون نسخه جدا لازم ندارند.
/// </summary>
public sealed class RecordVersions(CompanyConnection company, ICurrentUser user)
{
    private const string Changes = """
        SELECT Id, UserName, [At] FROM audit.ChangeLog WHERE EntityName = @e AND EntityId = @i AND Id > @v
        UNION ALL
        SELECT Id, UserName, [At] FROM audit.ChangeLog WHERE ParentEntity = @e AND ParentId = @i AND Id > @v AND EntityName NOT LIKE '%Attachment'
        """;

    private RecordVersion? _expected;

    /// <summary>این عملیات فقط اگر رکورد از این نسخه به بعد تغییر نکرده باشد بنویسد.</summary>
    public void Expect(RecordVersion version) => _expected = version;

    public async Task<RecordVersion> ReadAsync(string entity, long id, CancellationToken ct)
    {
        if (company.Connection.State != ConnectionState.Open) await company.Connection.OpenAsync(ct);
        await using var cmd = Command(company.Connection, company.CurrentTransaction, new RecordVersion(entity, id, 0),
            $"SELECT ISNULL(MAX(Id), 0) FROM ({Changes}) x");
        return new RecordVersion(entity, id, Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)));
    }

    /// <summary>رکورد از این نسخه به بعد تغییر کرده است؟</summary>
    public async Task<bool> IsStaleAsync(RecordVersion version, CancellationToken ct) =>
        (await ReadAsync(version.Entity, version.Id, ct)).Version > version.Version;

    /// <summary>کنترل یک‌باره پیش از اولین نوشتن؛ با نوبت همان رکورد تا دو ذخیره هم‌زمان هر دو نسخه قدیم را نبینند.</summary>
    internal async Task DemandAsync(DbConnection connection, DbTransaction transaction, CancellationToken ct)
    {
        if (_expected is not { } expected) return;
        _expected = null;
        await AppLock.TakeAsync(connection, transaction, $"rec:{expected.Entity}:{expected.Id}", ct);
        await using var cmd = Command(connection, transaction, expected, $"SELECT TOP 1 UserName, [At] FROM ({Changes}) x ORDER BY Id DESC");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return;

        var by = reader.IsDBNull(0) ? null : reader.GetString(0);
        var at = DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc).ToLocalTime();
        var who = by is null ? "کاربر دیگری" : by == user.UserName ? "خودتان (در تب یا مرورگر دیگر)" : $"کاربر «{by}»";
        throw new DomainException($"از وقتی این فرم را باز کرده‌اید، {who} آن را تغییر داده است ({PersianDate.ToPersian(DateOnly.FromDateTime(at))} " +
                                  $"ساعت {at:HH:mm}). برای اینکه آن تغییر پاک نشود، ذخیره نشد. با «انصراف» یا باز کردن دوباره فرم، نسخه تازه را ببینید و تغییر خودتان را روی آن بزنید.");
    }

    private static DbCommand Command(DbConnection connection, DbTransaction? transaction, RecordVersion v, string sql)
    {
        var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        Add(cmd, "@e", DbType.AnsiString, v.Entity);
        Add(cmd, "@i", DbType.Int64, v.Id);
        Add(cmd, "@v", DbType.Int64, v.Version);
        return cmd;
    }

    private static void Add(DbCommand cmd, string name, DbType type, object value)
    {
        var p = cmd.CreateParameter();
        (p.ParameterName, p.DbType, p.Value) = (name, type, value);
        cmd.Parameters.Add(p);
    }
}
