using System.Data;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Microsoft.Data.SqlClient;

namespace Erp.Forms.Infrastructure;

/// <summary>
/// اجرای متن SQL طراح با کاربر erp_query (اسکریپت ۴۹): فقط db_datareader همین دیتابیس. اتصال جدا و بیرون از pool است و با
/// «EXECUTE AS ... WITH NO REVERT» تا بسته شدنش به حساب برنامه برنمی‌گردد؛ پس متن کاربر نه می‌نویسد و نه دیتابیس دیگری را می‌بیند.
/// تنها روال‌هایی که اجرا می‌شوند در schema rep هستند (اسکریپت ۵۱). چون روال می‌تواند با مالکیت dbo بنویسد، همیشه در تراکنشی اجرا می‌شود که برمی‌گردد.
/// </summary>
public sealed class QueryRunner(ICompanyContext company) : IQueryRunner
{
    private const int QueryTimeout = 20, ReportTimeout = 120;

    /// <summary>«پارامتر @x داده نشده».</summary>
    private const int MissingParameter = 201;

    public Task<QueryResult> RunAsync(string sql, IReadOnlyList<QueryField> inputs, IReadOnlyDictionary<string, FieldValue> values, int maxRows, CancellationToken ct) =>
        ExecuteAsync(QueryTimeout, async connection =>
        {
            await using var cmd = Command(connection, sql, QueryTimeout, inputs, values);
            return await ReadAsync(cmd, maxRows, false, ct);
        }, ct);

    public Task<QueryResult> RunReportAsync(string text, bool procedure, IReadOnlyList<QueryField> inputs, IReadOnlyDictionary<string, FieldValue> values, int maxRows, CancellationToken ct) =>
        ExecuteAsync(ReportTimeout, async connection =>
        {
            if (!procedure)
            {
                await using var select = Command(connection, text, ReportTimeout, inputs, values, true);
                return await ReadAsync(select, maxRows, true, ct);
            }
            // ورودی خالی فرستاده نمی‌شود تا مقدار پیش‌فرض خود روال بنشیند؛ فقط ورودی‌ای که پیش‌فرض ندارد (خطای ۲۰۱ نامش را می‌گوید) NULL می‌گیرد
            var sent = inputs.Where(i => values.TryGetValue(i.Name, out var v) && !(i.Type == FieldType.YesNo ? v.Number is null : v.IsEmpty(i.Type))).ToList();
            while (true)
            {
                try { return await ProcedureAsync(connection, text, sent, values, maxRows, ct); }
                catch (SqlException ex) when (ex.Number == MissingParameter && inputs.Except(sent).FirstOrDefault(i => ex.Message.Contains($"'@{i.Name}'", StringComparison.OrdinalIgnoreCase)) is not null)
                {
                    sent.Add(inputs.Except(sent).First(i => ex.Message.Contains($"'@{i.Name}'", StringComparison.OrdinalIgnoreCase)));
                }
            }
        }, ct);

    private static async Task<QueryResult> ProcedureAsync(SqlConnection connection, string name, IReadOnlyList<QueryField> inputs, IReadOnlyDictionary<string, FieldValue> values, int maxRows, CancellationToken ct)
    {
        await using (var begin = new SqlCommand("BEGIN TRANSACTION", connection)) await begin.ExecuteNonQueryAsync(ct);
        try
        {
            await using var cmd = Command(connection, $"rep.[{name.Replace("]", "]]")}]", ReportTimeout, inputs, values, true);
            cmd.CommandType = CommandType.StoredProcedure;
            return await ReadAsync(cmd, maxRows, true, ct);
        }
        finally
        {
            // روال ممکن است خودش تراکنش را بسته باشد یا اتصال قطع شده باشد؛ بستن اتصال هم برمی‌گرداند
            try { await using var rollback = new SqlCommand("IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION", connection); await rollback.ExecuteNonQueryAsync(CancellationToken.None); }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException) { }
        }
    }

    public Task<List<ProcedureInfo>> ProceduresAsync(CancellationToken ct) => ExecuteAsync(QueryTimeout, async connection =>
    {
        await using var cmd = new SqlCommand("""
            SELECT p.name, a.name, TYPE_NAME(a.system_type_id)
            FROM sys.procedures p LEFT JOIN sys.parameters a ON a.object_id = p.object_id AND a.is_output = 0
            WHERE p.schema_id = SCHEMA_ID('rep') ORDER BY p.name, a.parameter_id
            """, connection);
        var list = new List<ProcedureInfo>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var name = reader.GetString(0);
            if (list.LastOrDefault()?.Name != name) list.Add(new ProcedureInfo(name, []));
            if (reader.IsDBNull(1)) continue;
            var parameter = reader.GetString(1).TrimStart('@');
            list[^1].Inputs.Add(new QueryField { Name = parameter, Title = parameter, Type = TypeOf(reader.IsDBNull(2) ? "" : reader.GetString(2)), Optional = true });
        }
        return list;
    }, ct);

    // ---------- مشترک ----------

    private async Task<T> ExecuteAsync<T>(int timeout, Func<SqlConnection, Task<T>> run, CancellationToken ct)
    {
        var options = new SqlConnectionStringBuilder(company.ConnectionString) { Pooling = false, ApplicationName = "Erp Query", MultipleActiveResultSets = false };
        await using var connection = new SqlConnection(options.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using (var sandbox = new SqlCommand("EXECUTE AS USER = 'erp_query' WITH NO REVERT; SET LOCK_TIMEOUT 10000;", connection)) await sandbox.ExecuteNonQueryAsync(ct);
            return await run(connection);
        }
        catch (SqlException ex) { throw new DomainException(Explain(ex, timeout)); }
    }

    /// <param name="blankBits">بله/خیرِ بی‌جواب NULL شود (گزارش)؛ در فرم‌ها کلید خاموش یعنی خیر.</param>
    private static SqlCommand Command(SqlConnection connection, string text, int timeout, IReadOnlyList<QueryField> inputs, IReadOnlyDictionary<string, FieldValue> values, bool blankBits = false)
    {
        var cmd = new SqlCommand(text, connection) { CommandTimeout = timeout };
        foreach (var i in inputs) cmd.Parameters.Add(Parameter(i, values.GetValueOrDefault(i.Name), blankBits));
        return cmd;
    }

    /// <param name="anyName">نام ستون‌ها آزاد است (گزارش)؛ ستون بی‌نام شماره می‌گیرد.</param>
    private static async Task<QueryResult> ReadAsync(SqlCommand cmd, int maxRows, bool anyName, CancellationToken ct)
    {
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        // روال یا متن چنددستوری ممکن است پیش از SELECT نتیجه بی‌ستون بدهد
        while (reader.FieldCount == 0) if (!await reader.NextResultAsync(ct)) throw new DomainException(anyName ? "نتیجه‌ای برنگشت؛ آخرش باید SELECT باشد." : "این پرس‌وجو نتیجه‌ای برنمی‌گرداند؛ آخرش باید SELECT باشد.");
        var columns = Enumerable.Range(0, reader.FieldCount).Select(i => anyName && string.IsNullOrWhiteSpace(reader.GetName(i)) ? $"ستون {i + 1}" : reader.GetName(i))
            .Select((name, i) => new QueryField { Name = name, Title = name, Type = TypeOf(reader.GetFieldType(i)) }).ToList();
        if (!anyName && columns.Any(c => !QueryShape.IsName(c.Name))) throw new DomainException("همه ستون‌های خروجی نام لاتین لازم دارند (مثلاً AS quantity).");
        if (columns.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twin) throw new DomainException($"دو ستون خروجی با نام «{twin.Key}» هست.");
        var rows = new List<object?[]>();
        var more = false;
        while (await reader.ReadAsync(ct))
        {
            if (rows.Count == maxRows) { more = true; cmd.Cancel(); break; }
            var row = new object?[columns.Count];
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i) is byte[] b ? $"[{b.Length} بایت]" : reader.GetValue(i);
            rows.Add(row);
        }
        // خطای دستورهای بعد از اولین نتیجه هم باید دیده شود، نه اینکه بی‌صدا بماند
        if (!more) while (await reader.NextResultAsync(ct)) { }
        return new QueryResult(columns, rows, more);
    }

    private static string Explain(SqlException ex, int timeout) => ex.Number switch
    {
        -2 => $"در {timeout} ثانیه تمام نشد؛ شرط یا بازه کوچک‌تری بگذارید.",
        229 or 230 or 262 or 916 => $"به چیزی دست می‌زند که مجاز نیست؛ فقط خواندن داده‌های همین شرکت ممکن است. ({ex.Message})",
        2812 => "این روال دیگر در schema rep نیست.",
        MissingParameter => $"یکی از ورودی‌های روال داده نشده است. ({ex.Message})",
        15517 or 15404 => "کاربر بسته پرس‌وجو در دیتابیس آماده نیست؛ نصب‌کننده برنامه را یک بار دیگر اجرا کنید تا دسترسی‌ها درست شود.",
        1222 or 1205 => "داده‌ها همین الان در حال تغییرند؛ چند لحظه بعد دوباره بزنید.",
        _ => $"خطای SQL در سطر {ex.LineNumber}: {ex.Message}",
    };

    private static SqlParameter Parameter(QueryField i, FieldValue? v, bool blankBits)
    {
        var p = new SqlParameter { ParameterName = $"@{i.Name}" };
        switch (i.Type)
        {
            case FieldType.Number or FieldType.Amount or FieldType.Computed: (p.SqlDbType, p.Precision, p.Scale, p.Value) = (SqlDbType.Decimal, 28, 6, (object?)v?.Number ?? DBNull.Value); break;
            case FieldType.YesNo: (p.SqlDbType, p.Value) = (SqlDbType.Bit, blankBits && v?.Number is null ? DBNull.Value : v?.Number == 1); break;
            case FieldType.Date: (p.SqlDbType, p.Value) = (SqlDbType.Date, v?.Date is { } d ? d.ToDateTime(TimeOnly.MinValue) : DBNull.Value); break;
            case var t when t.IsReference(): (p.SqlDbType, p.Value) = (SqlDbType.BigInt, (object?)v?.RefId ?? DBNull.Value); break;
            default: (p.SqlDbType, p.Size, p.Value) = (SqlDbType.NVarChar, 4000, string.IsNullOrEmpty(v?.Text ?? v?.Title) ? DBNull.Value : v!.Text ?? v.Title); break;
        }
        return p;
    }

    private static FieldType TypeOf(Type t) => t == typeof(DateTime) || t == typeof(DateOnly) || t == typeof(DateTimeOffset) ? FieldType.Date : t == typeof(bool) ? FieldType.YesNo
        : t == typeof(decimal) || t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) || t == typeof(double) || t == typeof(float) ? FieldType.Number : FieldType.Text;

    private static FieldType TypeOf(string sqlType) => sqlType switch
    {
        "date" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" => FieldType.Date,
        "bit" => FieldType.YesNo,
        "money" or "smallmoney" or "decimal" or "numeric" or "int" or "bigint" or "smallint" or "tinyint" or "float" or "real" => FieldType.Number,
        _ => FieldType.Text,
    };
}
