using System.Data;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Microsoft.Data.SqlClient;

namespace Erp.Forms.Infrastructure;

/// <summary>
/// اجرای متن SQL طراح با کاربر erp_query (اسکریپت ۴۹): فقط db_datareader همین دیتابیس. اتصال جدا و بیرون از pool است و با
/// «EXECUTE AS ... WITH NO REVERT» تا بسته شدنش به حساب برنامه برنمی‌گردد؛ پس متن کاربر نه می‌نویسد، نه روال اجرا می‌کند و نه دیتابیس دیگری را می‌بیند.
/// </summary>
public sealed class QueryRunner(ICompanyContext company) : IQueryRunner
{
    private const int TimeoutSeconds = 20;

    public async Task<QueryResult> RunAsync(string sql, IReadOnlyList<QueryField> inputs, IReadOnlyDictionary<string, FieldValue> values, int maxRows, CancellationToken ct)
    {
        var options = new SqlConnectionStringBuilder(company.ConnectionString) { Pooling = false, ApplicationName = "Erp Query", MultipleActiveResultSets = false };
        await using var connection = new SqlConnection(options.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using (var sandbox = new SqlCommand("EXECUTE AS USER = 'erp_query' WITH NO REVERT; SET LOCK_TIMEOUT 10000;", connection)) await sandbox.ExecuteNonQueryAsync(ct);
            await using var cmd = new SqlCommand(sql, connection) { CommandTimeout = TimeoutSeconds };
            foreach (var i in inputs) cmd.Parameters.Add(Parameter(i, values.GetValueOrDefault(i.Name)));
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (reader.FieldCount == 0) throw new DomainException("این پرس‌وجو نتیجه‌ای برنمی‌گرداند؛ آخرش باید SELECT باشد.");
            var columns = Enumerable.Range(0, reader.FieldCount).Select(i => new QueryField { Name = reader.GetName(i), Title = reader.GetName(i), Type = TypeOf(reader.GetFieldType(i)) }).ToList();
            if (columns.Any(c => !QueryShape.IsName(c.Name))) throw new DomainException("همه ستون‌های خروجی نام لاتین لازم دارند (مثلاً AS quantity).");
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
        catch (SqlException ex) { throw new DomainException(Explain(ex)); }
    }

    private static string Explain(SqlException ex) => ex.Number switch
    {
        -2 => $"پرس‌وجو در {TimeoutSeconds} ثانیه تمام نشد؛ شرط یا بازه بگذارید.",
        229 or 230 or 262 or 916 => $"این پرس‌وجو به چیزی دست می‌زند که مجاز نیست؛ فقط خواندن داده‌های همین شرکت ممکن است. ({ex.Message})",
        15517 or 15404 => "کاربر بسته پرس‌وجو در دیتابیس آماده نیست؛ نصب‌کننده برنامه را یک بار دیگر اجرا کنید تا دسترسی‌ها درست شود.",
        1222 or 1205 => "داده‌ها همین الان در حال تغییرند؛ چند لحظه بعد دوباره بزنید.",
        _ => $"خطای SQL در سطر {ex.LineNumber}: {ex.Message}",
    };

    private static SqlParameter Parameter(QueryField i, FieldValue? v)
    {
        var p = new SqlParameter { ParameterName = $"@{i.Name}" };
        switch (i.Type)
        {
            case FieldType.Number or FieldType.Amount or FieldType.Computed: (p.SqlDbType, p.Precision, p.Scale, p.Value) = (SqlDbType.Decimal, 28, 6, (object?)v?.Number ?? DBNull.Value); break;
            case FieldType.YesNo: (p.SqlDbType, p.Value) = (SqlDbType.Bit, v?.Number == 1); break;
            case FieldType.Date: (p.SqlDbType, p.Value) = (SqlDbType.Date, v?.Date is { } d ? d.ToDateTime(TimeOnly.MinValue) : DBNull.Value); break;
            case var t when t.IsReference(): (p.SqlDbType, p.Value) = (SqlDbType.BigInt, (object?)v?.RefId ?? DBNull.Value); break;
            default: (p.SqlDbType, p.Size, p.Value) = (SqlDbType.NVarChar, 4000, string.IsNullOrEmpty(v?.Text ?? v?.Title) ? DBNull.Value : v!.Text ?? v.Title); break;
        }
        return p;
    }

    private static FieldType TypeOf(Type t) => t == typeof(DateTime) || t == typeof(DateOnly) || t == typeof(DateTimeOffset) ? FieldType.Date : t == typeof(bool) ? FieldType.YesNo
        : t == typeof(decimal) || t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) || t == typeof(double) || t == typeof(float) ? FieldType.Number : FieldType.Text;
}
