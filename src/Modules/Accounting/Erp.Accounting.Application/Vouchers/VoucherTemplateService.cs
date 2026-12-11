using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Domain.Vouchers;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Vouchers;

public sealed record VoucherTemplateListItemDto(int Id, string Title, string? Description, bool IsActive, int LineCount, decimal TotalDebit, string CreatedAt);

/// <summary>ردیف الگو برای فرم سند: کد معین و تفصیلی‌ها (مثل VoucherDto) با شرح و مبلغ.</summary>
public sealed record VoucherTemplateLineDto(string AccountCode, List<DetailRefDto?> Details, string? Description, decimal Debit, decimal Credit);

public sealed record VoucherTemplateDto(int Id, string Title, string? Description, bool IsActive, List<VoucherTemplateLineDto> Lines);

public sealed record SaveVoucherTemplateRequest(string? Title, string? Description, bool IsActive, List<VoucherLineRequest> Lines);

/// <summary>
/// سند الگو: ردیف‌های سند تکراری با کد معین و تفصیلی ذخیره می‌شود و فرم سند پیش‌نویس تازه را از آن پر می‌کند.
/// فهرست و خواندن برای هر کسی که سند می‌سازد آزاد است؛ تعریف و اصلاح مجوز جدا دارد.
/// </summary>
public class VoucherTemplateService(IAccountingDbContext db, IAccessControl access, ICurrentUser user, TimeProvider clock)
{
    public async Task<List<VoucherTemplateListItemDto>> ListAsync(bool includeInactive, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherCreate);
        var list = await db.VoucherTemplates.AsNoTracking().Include(t => t.Lines)
            .Where(t => includeInactive || t.IsActive).OrderBy(t => t.Title).ToListAsync(ct);
        return list.Select(t => new VoucherTemplateListItemDto(t.Id, t.Title, t.Description, t.IsActive, t.Lines.Count, t.Lines.Sum(l => l.Debit),
            PersianDate.ToPersianDateTime(t.CreatedAt))).ToList();
    }

    public async Task<VoucherTemplateDto> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherCreate);
        var t = await db.VoucherTemplates.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException("سند الگو پیدا نشد.");
        var accountIds = t.Lines.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await db.Accounts.Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Code, ct);
        var detailIds = t.Lines.SelectMany(l => l.Details).OfType<int>().Distinct().ToList();
        var details = await db.DetailAccounts.Where(d => detailIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => new DetailRefDto(d.Id, d.Code, d.Title), ct);
        return new VoucherTemplateDto(t.Id, t.Title, t.Description, t.IsActive, t.Lines.OrderBy(l => l.RowNo).Select(l => new VoucherTemplateLineDto(
            accounts.GetValueOrDefault(l.AccountId, "?"),
            l.Details.Select(d => d is int id2 ? details.GetValueOrDefault(id2) : null).Reverse().SkipWhile(d => d is null).Reverse().ToList(),
            l.Description, l.Debit, l.Credit)).ToList());
    }

    /// <summary>ساخت یا جایگزین کردن الگو با ردیف‌های فرم سند (کد معین و کد تفصیلی‌ها).</summary>
    public async Task<int> SaveAsync(int? id, SaveVoucherTemplateRequest r, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherTemplateEdit);
        var rows = r.Lines.Where(l => !string.IsNullOrWhiteSpace(l.AccountCode)).ToList();
        var codes = rows.Select(l => l.AccountCode.Trim()).Distinct().ToList();
        var accounts = await db.Accounts.Where(a => codes.Contains(a.Code)).ToDictionaryAsync(a => a.Code, a => a.Id, ct);
        var detailCodes = rows.SelectMany(l => l.DetailCodes ?? []).OfType<string>().Select(c => c.Trim()).Distinct().ToList();
        var details = await db.DetailAccounts.Where(d => detailCodes.Contains(d.Code)).ToDictionaryAsync(d => d.Code, d => d.Id, ct);
        var lines = rows.Select((l, i) => (
            AccountId: accounts.TryGetValue(l.AccountCode.Trim(), out var a) ? a : throw new DomainException($"ردیف {i + 1}: حساب با کد {l.AccountCode} وجود ندارد."),
            Details: (l.DetailCodes ?? []).Take(6).Select(c => string.IsNullOrWhiteSpace(c) ? (int?)null
                : details.TryGetValue(c.Trim(), out var d) ? d : throw new DomainException($"ردیف {i + 1}: تفصیلی با کد {c} وجود ندارد.")).ToArray(),
            l.Description, l.Debit, l.Credit)).ToList();

        VoucherTemplate t;
        if (id is int existing)
            t = await db.VoucherTemplates.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == existing, ct) ?? throw new NotFoundException("سند الگو پیدا نشد.");
        else
        {
            t = new VoucherTemplate(user.UserId, clock.GetUtcNow().UtcDateTime);
            db.VoucherTemplates.Add(t);
        }
        t.Update(r.Title, r.Description, r.IsActive);
        t.SetLines(lines);
        if (await db.VoucherTemplates.AnyAsync(x => x.Id != t.Id && x.Title == t.Title, ct))
            throw new DomainException($"سند الگو با عنوان «{t.Title}» قبلاً تعریف شده است.");
        await db.SaveChangesAsync(ct);
        return t.Id;
    }

    /// <summary>تغییر عنوان، شرح یا فعال بودن بدون دست زدن به ردیف‌ها.</summary>
    public async Task UpdateInfoAsync(int id, string? title, string? description, bool isActive, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherTemplateEdit);
        var t = await db.VoucherTemplates.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("سند الگو پیدا نشد.");
        t.Update(title, description, isActive);
        if (await db.VoucherTemplates.AnyAsync(x => x.Id != t.Id && x.Title == t.Title, ct))
            throw new DomainException($"سند الگو با عنوان «{t.Title}» قبلاً تعریف شده است.");
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherTemplateEdit);
        var t = await db.VoucherTemplates.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("سند الگو پیدا نشد.");
        db.VoucherTemplates.Remove(t);
        await db.SaveChangesAsync(ct);
    }
}
