using Erp.SharedKernel.Domain;

namespace Erp.BaseData.Domain.Attachments;

/// <summary>پیوست یک فرم (base.Attachments)؛ محتوای فایل جدا نگه داشته می‌شود.</summary>
public class Attachment : Entity<int>, IAttachedTo
{
    public const int MaxBytes = 10 * 1024 * 1024;

    /// <summary>پسوندهای مجاز و نوع محتوایی که هنگام دانلود اعلام می‌شود (نوع اعلام‌شده مرورگر فرستنده ملاک نیست).</summary>
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png", [".webp"] = "image/webp", [".bmp"] = "image/bmp",
        [".tif"] = "image/tiff", [".tiff"] = "image/tiff",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", [".xls"] = "application/vnd.ms-excel",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document", [".doc"] = "application/msword",
        [".csv"] = "text/csv", [".txt"] = "text/plain", [".xml"] = "application/xml",
        [".zip"] = "application/zip", [".rar"] = "application/vnd.rar", [".7z"] = "application/x-7z-compressed",
        [".dwg"] = "application/octet-stream", [".dxf"] = "application/octet-stream",
        [".eml"] = "message/rfc822", [".msg"] = "application/vnd.ms-outlook",
    };

    public static IEnumerable<string> Extensions => Types.Keys;

    /// <summary>انواعی که مرورگر بدون خطر نشان می‌دهد؛ بقیه فقط دانلود می‌شوند.</summary>
    public static bool CanPreview(string contentType) =>
        contentType is "application/pdf" or "image/jpeg" or "image/png" or "image/webp" or "image/bmp";

    private Attachment() { } // EF

    public Attachment(string entityName, long entityId, string fileName, int sizeBytes, DateTime nowUtc, int uploadedBy, string? uploadedByName)
    {
        if (entityId <= 0) throw new DomainException("اول فرم را ذخیره کنید، بعد فایل پیوست کنید.");
        if (sizeBytes == 0) throw new DomainException("فایل خالی است.");
        if (sizeBytes > MaxBytes) throw new DomainException("حجم فایل حداکثر ۱۰ مگابایت است.");
        // نام فایل ممکن است با مسیر ویندوز بیاید
        FileName = fileName.Trim().Split('/', '\\')[^1];
        if (FileName.Length > 260) FileName = FileName[^260..];
        var extension = Path.GetExtension(FileName);
        ContentType = Types.GetValueOrDefault(extension)
            ?? throw new DomainException($"فایل «{FileName}» پیوست نمی‌شود؛ PDF، عکس، اکسل، ورد، متن و فایل فشرده مجاز است.");
        (EntityName, EntityId, SizeBytes, UploadedAt, UploadedBy, UploadedByName) =
            (entityName, entityId, sizeBytes, nowUtc, uploadedBy, uploadedByName);
    }

    public string EntityName { get; private set; } = null!;
    public long EntityId { get; private set; }
    public string FileName { get; private set; } = null!;
    public string ContentType { get; private set; } = null!;
    public int SizeBytes { get; private set; }
    public DateTime UploadedAt { get; private set; }
    public int UploadedBy { get; private set; }
    public string? UploadedByName { get; private set; }
}
