using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Contracts;
using Erp.Accounting.Domain.Details;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Details;

/// <summary>تفصیلی پرونده‌های خرید خارجی در گروه «اعتبارات اسنادی» (کلید lc) برای معین‌های سفارشات خارجی و کالای در راه.</summary>
public class ImportDetailLinks(IAccountingDbContext db, IUnitOfWork uow) : IImportDetailLinks
{
    public const string SourceModule = "imports";

    public async Task<string> SyncAsync(long fileId, string title, CancellationToken ct)
    {
        var detail = await FindAsync(fileId, ct);
        if (detail is null)
        {
            var type = await db.DetailTypes.Where(t => t.SystemKey == DetailSystemKeys.LetterOfCredit).OrderByDescending(t => t.IsActive).FirstOrDefaultAsync(ct)
                       ?? throw new DomainException("گروه تفصیلی «اعتبارات اسنادی» تعریف نشده است.");
            if (!type.IsActive) throw new DomainException($"گروه تفصیلی «{type.Title}» غیرفعال است.");
            detail = new DetailAccount(type, await DetailService.NextCodeAsync(db, uow, type, ct), title, null, SourceModule, fileId);
            db.DetailAccounts.Add(detail);
        }
        if (detail.Title != title) detail.Rename(title);
        await db.SaveChangesAsync(ct);
        return detail.Code;
    }

    public async Task DeleteAsync(long fileId, CancellationToken ct)
    {
        if (await FindAsync(fileId, ct) is not { } detail) return;
        if (await db.VoucherLines.AnyAsync(l => l.Detail1Id == detail.Id || l.Detail2Id == detail.Id || l.Detail3Id == detail.Id || l.Detail4Id == detail.Id || l.Detail5Id == detail.Id || l.Detail6Id == detail.Id, ct))
            throw new DomainException($"تفصیلی {detail.Code} این پرونده در سند استفاده شده است و پرونده حذف نمی‌شود.");
        db.DetailAccounts.Remove(detail);
        await db.SaveChangesAsync(ct);
    }

    private Task<DetailAccount?> FindAsync(long fileId, CancellationToken ct) => db.DetailAccounts.FirstOrDefaultAsync(d => d.SourceModule == SourceModule && d.SourceEntityId == fileId, ct);
}
