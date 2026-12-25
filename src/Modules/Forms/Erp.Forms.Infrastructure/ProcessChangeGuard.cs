using System.Data.Common;
using Erp.Database;
using Erp.Forms.Application;
using Erp.SharedKernel.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Forms.Infrastructure;

/// <summary>
/// فرم‌های خود برنامه در فرایند: تا پایانش اصلاح و حذف نمی‌شوند (بعد از تأیید هم، مگر طرح گفته باشد)، و با ثبت رکورد تازه فرایند خودکارشان
/// در همان تراکنش شروع می‌شود. فرم‌های شرکت همین را در سرویس خودشان دارند.
/// </summary>
public sealed class ProcessChangeGuard(CompanyConnection company, IServiceProvider services) : IChangeGuard
{
    private static readonly HashSet<string> Entities = BuiltInSubject.All.Select(s => s.Entity).ToHashSet();

    /// <summary>ستون‌هایی که گردش خود برنامه عوضشان می‌کند، نه اصلاح فرم (تأیید مشتری، موقت و دائم کردن سند، شماره قطعی، وضعیت مودیان).</summary>
    private static readonly HashSet<string> Workflow = ["Status", "VoucherNo", "UpdatedAt", "ApprovedBy", "ApprovedAt", "TaxStatus", "CloseReason"];

    public bool Watches(string entity) => Entities.Contains(entity);

    public async Task DemandAsync(IReadOnlyCollection<TouchedRecord> records, DbConnection connection, DbTransaction transaction, CancellationToken ct)
    {
        foreach (var r in records.Where(r => r.Columns is null || r.Columns.Any(c => !Workflow.Contains(c))).DistinctBy(r => (r.Entity, r.Id)))
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = "SELECT TOP (1) CONCAT([Status], '|', Title, '|', ResultTitle) FROM wf.Instances WHERE EntityName = @e AND EntityId = @i AND ([Status] = 1 OR LocksRecord = 1) ORDER BY Id DESC";
            foreach (var (name, value) in new (string, object)[] { ("@e", r.Entity), ("@i", r.Id) })
            {
                var p = cmd.CreateParameter();
                (p.ParameterName, p.Value) = (name, value);
                if (value is string) p.DbType = System.Data.DbType.AnsiString;
                cmd.Parameters.Add(p);
            }
            if (await cmd.ExecuteScalarAsync(ct) is not string found) continue;
            var parts = found.Split('|');
            throw new DomainException(parts[0] == "1"
                ? $"{parts[1]} در فرایند است و تا پایان آن اصلاح و حذف نمی‌شود."
                : $"{parts[1]} با نتیجه «{parts[^1]}» از فرایند گذشته و قفل است؛ مسئول فرایندها می‌تواند از «پیگیری فرایندها» بازش کند.");
        }
    }

    public void Created(string entity, long id) => company.BeforeCommit(ct => services.GetRequiredService<ProcessRuntime>().OnCreatedAsync(entity, id, false, ct));
}
