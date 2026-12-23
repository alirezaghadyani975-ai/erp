using Erp.BaseData.Application.Abstractions;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Domain.Attachments;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.BaseData.Application.Attachments;

public sealed record RecordAttachmentDto(int Id, string FileName, string ContentType, int SizeBytes, string UploadedAt, string? UploadedBy)
{
    public bool CanPreview => Attachment.CanPreview(ContentType);
}

/// <summary>
/// پیوست فایل برای فرم‌ها. مجوز جدا ندارد: هر کس فرم را می‌بیند پیوست‌هایش را هم می‌بیند و هر کس فرم را ثبت یا اصلاح می‌کند
/// پیوست می‌گذارد (<see cref="IRecordAccess"/>).
/// </summary>
public class RecordAttachmentService(IBaseDataDbContext db, IRecordAccess records, IUnitOfWork uow, ICurrentUser user, TimeProvider clock)
{
    public async Task<List<RecordAttachmentDto>> ListAsync(string entity, long id, CancellationToken ct)
    {
        await records.DemandAsync(entity, id, RecordAction.View, ct);
        var rows = await db.Attachments.AsNoTracking().Where(a => a.EntityName == entity && a.EntityId == id).OrderBy(a => a.Id).ToListAsync(ct);
        return rows.Select(a => new RecordAttachmentDto(a.Id, a.FileName, a.ContentType, a.SizeBytes,
            PersianDate.ToPersian(DateOnly.FromDateTime(DateTime.SpecifyKind(a.UploadedAt, DateTimeKind.Utc).ToLocalTime())), a.UploadedByName)).ToList();
    }

    public async Task<int> AddAsync(string entity, long id, string fileName, byte[] content, CancellationToken ct)
    {
        await records.DemandAsync(entity, id, RecordAction.Attach, ct);
        var attachment = new Attachment(entity, id, fileName, content.Length, clock.GetUtcNow().UtcDateTime, user.UserId, user.UserName);
        await using var tx = await uow.BeginAsync(ct);
        db.Attachments.Add(attachment);
        await db.SaveChangesAsync(ct);
        await db.SaveAttachmentContentAsync(attachment.Id, content, ct);
        await tx.CommitAsync(ct);
        return attachment.Id;
    }

    public async Task<AttachmentFile> GetAsync(int id, CancellationToken ct)
    {
        var a = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("پیوست پیدا نشد.");
        await records.DemandAsync(a.EntityName, a.EntityId, RecordAction.View, ct);
        var content = await db.GetAttachmentContentAsync(id, ct) ?? throw new NotFoundException("پیوست پیدا نشد.");
        return new AttachmentFile(a.FileName, a.ContentType, content);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        var a = await db.Attachments.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("پیوست پیدا نشد.");
        await records.DemandAsync(a.EntityName, a.EntityId, RecordAction.Detach, ct);
        db.Attachments.Remove(a);
        await db.SaveChangesAsync(ct);
    }
}
