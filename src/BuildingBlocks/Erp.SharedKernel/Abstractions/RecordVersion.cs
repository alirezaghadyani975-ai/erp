namespace Erp.SharedKernel.Abstractions;

/// <summary>
/// نسخه‌ای از یک رکورد که کاربر دیده است (آخرین تغییرش در لاگ تغییرات، با ردیف‌ها و زیرمجموعه‌ها).
/// فرم آن را موقع باز شدن نگه می‌دارد و با ذخیره برمی‌گرداند تا تغییر کاربر دیگر بی‌صدا پاک نشود.
/// </summary>
public sealed record RecordVersion(string Entity, long Id, long Version);
