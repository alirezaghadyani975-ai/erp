using System.Data.Common;

namespace Erp.Database;

/// <summary>یک رکورد ریشه که در همین ذخیره دست خورده است.</summary>
/// <param name="Columns">ستون‌های تغییرکرده خود رکورد؛ null = حذف یا تغییر زیرمجموعه.</param>
public sealed record TouchedRecord(string Entity, long Id, IReadOnlyCollection<string>? Columns);

/// <summary>
/// نگهبانی که پیش از نوشتن هر ذخیره صدا زده می‌شود (رکوردی که در فرایند است اصلاح و حذف نشود) و از رکورد تازه خبر می‌گیرد
/// (فرایندی که با ثبت فرم شروع می‌شود). چون همه DbContextها از <see cref="AuditInterceptor"/> می‌گذرند، فرم‌ها چیزی درباره‌اش نمی‌دانند.
/// </summary>
public interface IChangeGuard
{
    /// <summary>موجودیت‌هایی که نگهبان می‌خواهد؛ بقیه اصلاً فرستاده نمی‌شوند.</summary>
    bool Watches(string entity);

    /// <summary>رکورد قفل = DomainException.</summary>
    Task DemandAsync(IReadOnlyCollection<TouchedRecord> records, DbConnection connection, DbTransaction transaction, CancellationToken ct);

    void Created(string entity, long id);
}
