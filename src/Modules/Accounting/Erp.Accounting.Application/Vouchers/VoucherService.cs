using Erp.SharedKernel.Security;
using Erp.Accounting.Application.Budgets;
using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Application.Posting;
using Erp.Accounting.Domain.ChartOfAccounts;
using Erp.Accounting.Domain.Details;
using Erp.Accounting.Domain.FiscalYears;
using Erp.Accounting.Domain.Vouchers;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Vouchers;

/// <summary>نام نوبت شماره‌گذاری سند در هر سال مالی (IUnitOfWork.LockAsync).</summary>
internal static class VoucherLocks
{
    public static string TempNo(short fiscalYearId) => $"no:Voucher:{fiscalYearId}";
    public static string VoucherNo(short fiscalYearId) => $"no:VoucherFinal:{fiscalYearId}";
}

public class VoucherService(IAccountingDbContext db, ICurrentUser user, TimeProvider clock, IUnitOfWork uow, IAccessControl access, FundGuard funds, BudgetGuard budgets, IProcessGate gate)
{
    /// <param name="latest">فقط این تعداد سند آخر (بر اساس شماره موقت)؛ برای فهرست کنار فرم روی داده سنگین.</param>
    public async Task<List<VoucherSummaryDto>> ListAsync(short fiscalYearId, VoucherStatus? status, CancellationToken ct, int? latest = null)
    {
        access.Demand(AccountingPermissions.VoucherView);
        access.DemandScope(ScopeKind.FiscalYear, fiscalYearId);
        var query = db.Vouchers.AsNoTracking().Where(v => v.FiscalYearId == fiscalYearId);
        if (access.OwnDocsOnly) query = query.Where(v => v.CreatedBy == access.UserId);
        if (status is not null)
            query = query.Where(v => v.Status == status);
        if (latest is int n) query = query.OrderByDescending(v => v.TempNo).Take(n);

        var rows = await query.OrderBy(v => v.TempNo)
            .Select(v => new { v.Id, v.TempNo, v.VoucherNo, v.VoucherDate, v.Description, v.Type, v.Status,
                Total = v.Lines.Sum(l => l.Debit), v.SourceDocType })
            .ToListAsync(ct);

        return rows.Select(r => new VoucherSummaryDto(r.Id, r.TempNo, r.VoucherNo, PersianDate.ToPersian(r.VoucherDate),
            r.Description, r.Type, r.Status, r.Total, r.SourceDocType)).ToList();
    }

    public async Task<VoucherDto> GetAsync(long id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherView);
        var v = await LoadAsync(id, ct, tracking: false);

        var accountIds = v.Lines.Select(l => l.AccountId).Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => (a.Code, a.Title), ct);

        var detailIds = v.Lines.SelectMany(l => l.DetailIds).OfType<int>().Distinct().ToList();
        var details = await db.DetailAccounts.AsNoTracking().Where(d => detailIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, d => new DetailRefDto(d.Id, d.Code, d.Title), ct);

        var currencyIds = v.Lines.Select(l => l.CurrencyId).OfType<short>().Distinct().ToList();
        var currencies = await db.Currencies.AsNoTracking().Where(c => currencyIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Code, ct);

        return new VoucherDto(
            v.Id, v.FiscalYearId, v.TempNo, v.VoucherNo, PersianDate.ToPersian(v.VoucherDate), v.Description,
            v.Type, v.Status, v.SourceModule, v.SourceDocType, v.SourceDocumentId,
            v.TotalDebit, v.TotalCredit, v.IsBalanced,
            v.Lines.OrderBy(l => l.RowNo).Select(l => new VoucherLineDto(
                l.RowNo, l.AccountId, accounts[l.AccountId].Code, accounts[l.AccountId].Title,
                l.DetailIds.TakeWhile(d => d is not null).Select(d => details.GetValueOrDefault(d!.Value)).ToList(),
                l.Description, l.Debit, l.Credit,
                l.CurrencyId is short c ? currencies[c] : null, l.CurrencyAmount, l.ExchangeRate,
                l.Quantity, l.UnitId, l.FollowUpNo,
                l.FollowUpDate is DateOnly f ? PersianDate.ToPersian(f) : null)).ToList());
    }

    /// <summary>
    /// کپی سند در یک سند پیش‌نویس تازه به تاریخ داده‌شده؛ با <paramref name="reverse"/> بدهکار و بستانکار جابه‌جا می‌شوند (سند معکوس).
    /// سند مبدأ می‌تواند خودکار یا دائم باشد؛ نتیجه همیشه سند دستی عادی است. سال مالی از تاریخ پیدا می‌شود.
    /// </summary>
    public async Task<long> CopyAsync(long id, string date, bool reverse, CancellationToken ct)
    {
        var source = await GetAsync(id, ct);
        if (source.Type != VoucherType.Normal) throw new DomainException("سند افتتاحیه یا اختتامیه کپی یا معکوس نمی‌شود.");
        var day = PersianDate.Parse(date);
        var years = await db.FiscalYears.AsNoTracking().ToListAsync(ct);
        var year = years.FirstOrDefault(y => y.Contains(day)) ?? throw new DomainException($"تاریخ {date} در هیچ سال مالی نیست.");
        var no = source.VoucherNo?.ToString() ?? $"موقت {source.TempNo}";
        var description = reverse ? $"معکوس سند {no} ({source.Date}){(source.Description is { Length: > 0 } d ? ": " + d : "")}" : source.Description;
        var lines = source.Lines.Select(l => new VoucherLineRequest(l.AccountCode, l.Details.Select(x => x?.Code).ToList(),
            reverse ? l.Credit : l.Debit, reverse ? l.Debit : l.Credit, l.Description, l.CurrencyCode,
            l.CurrencyAmount, l.ExchangeRate, l.Quantity, l.UnitId, l.FollowUpNo, l.FollowUpDate)).ToList();
        return await CreateAsync(new SaveVoucherRequest(year.Id, date, description, lines), ct);
    }

    /// <summary>ثبت سند جدید (پیش‌نویس) با شماره موقت بعدی.</summary>
    public async Task<long> CreateAsync(SaveVoucherRequest request, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherCreate);
        var fiscalYear = await GetFiscalYearAsync(request.FiscalYearId, ct);
        var date = PersianDate.Parse(request.Date);

        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync(VoucherLocks.TempNo(fiscalYear.Id), ct);
        await EnsureTypeAllowedAsync(request.Type, fiscalYear, date, ct);
        var tempNo = await db.Vouchers.Where(v => v.FiscalYearId == fiscalYear.Id).MaxAsync(v => (int?)v.TempNo, ct) ?? 0;
        var voucher = Voucher.Create(fiscalYear, tempNo + 1, date, request.Description, user.UserId,
            clock.GetUtcNow().UtcDateTime, request.Type);
        await AddLinesAsync(voucher, request.Lines, ct);
        db.Vouchers.Add(voucher);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return voucher.Id;
    }

    /// <summary>
    /// بررسی سند بدون ثبت (برای ورود از اکسل): همه خطاها با شماره ردیف برمی‌گردد، نه فقط اولی.
    /// نبودن تراز خطا نیست (پیش‌نویس می‌تواند ناتراز باشد) و جدا گزارش می‌شود.
    /// </summary>
    public async Task<VoucherCheckResult> CheckAsync(SaveVoucherRequest request, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherCreate);
        var errors = new List<string>();
        var fiscalYear = await GetFiscalYearAsync(request.FiscalYearId, ct);
        Voucher voucher;
        try
        {
            var date = PersianDate.Parse(request.Date);
            await EnsureTypeAllowedAsync(request.Type, fiscalYear, date, ct);
            voucher = Voucher.Create(fiscalYear, 1, date, request.Description, user.UserId, clock.GetUtcNow().UtcDateTime, request.Type);
        }
        catch (Exception ex) when (ex is DomainException or FormatException)
        {
            return new VoucherCheckResult([ex.Message], 0, 0);
        }
        if (request.Lines.Count == 0) errors.Add("سند ردیف ندارد.");
        await AddLinesAsync(voucher, request.Lines, ct, errors);
        return new VoucherCheckResult(errors, request.Lines.Sum(l => l.Debit), request.Lines.Sum(l => l.Credit));
    }

    /// <summary>
    /// سند افتتاحیه: یکی در هر سال (غیرباطل) و فقط با تاریخ روز اول سال. سند بستن و اختتامیه فقط از عملیات بستن سال صادر می‌شود.
    /// </summary>
    private async Task EnsureTypeAllowedAsync(VoucherType type, FiscalYear year, DateOnly date, CancellationToken ct)
    {
        switch (type)
        {
            case VoucherType.Opening:
                if (date != year.StartDate)
                    throw new DomainException($"تاریخ سند افتتاحیه باید روز اول سال مالی ({PersianDate.ToPersian(year.StartDate)}) باشد.");
                var existing = await db.Vouchers.Where(v => v.FiscalYearId == year.Id && v.Type == VoucherType.Opening
                        && v.Status != VoucherStatus.Void).Select(v => (int?)v.TempNo).FirstOrDefaultAsync(ct);
                if (existing is int no)
                    throw new DomainException($"سال مالی {year.Title} سند افتتاحیه دارد (شماره موقت {no}); همان را اصلاح کنید یا اول باطلش کنید.");
                break;
            case VoucherType.ClosingTemporary or VoucherType.Closing:
                throw new DomainException("سند بستن حساب‌ها و اختتامیه فقط از عملیات «بستن سال مالی» صادر می‌شود.");
        }
    }

    /// <summary>ویرایش سند پیش‌نویس (سربرگ و جایگزینی کامل ردیف‌ها).</summary>
    public async Task UpdateAsync(long id, SaveVoucherRequest request, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherEdit);
        var voucher = await LoadAsync(id, ct);
        await EnsureManualAsync(voucher, ct);
        var fiscalYear = await GetFiscalYearAsync(voucher.FiscalYearId, ct);

        await using var tx = await uow.BeginAsync(ct);
        var newDate = PersianDate.Parse(request.Date);
        if (voucher.Type == VoucherType.Opening && newDate != fiscalYear.StartDate)
            throw new DomainException($"تاریخ سند افتتاحیه باید روز اول سال مالی ({PersianDate.ToPersian(fiscalYear.StartDate)}) باشد.");
        if (voucher.Type is VoucherType.ClosingTemporary or VoucherType.Closing)
            throw new DomainException("سند بستن حساب‌ها و اختتامیه دستی اصلاح نمی‌شود؛ بستن سال را برگردانید و دوباره اجرا کنید.");
        voucher.UpdateHeader(fiscalYear, newDate, request.Description);
        voucher.ClearLines();
        await db.SaveChangesAsync(ct); // ردیف‌های قبلی پیش از درج ردیف‌های جدید حذف شوند (شماره ردیف یکتاست)

        await AddLinesAsync(voucher, request.Lines, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>حذف سند؛ فقط پیش‌نویس. سند موقت باطل می‌شود و سند دائم هیچ‌وقت حذف نمی‌شود.</summary>
    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherDelete);
        var voucher = await LoadAsync(id, ct);
        await EnsureManualAsync(voucher, ct);
        if (voucher.Status != VoucherStatus.Draft)
            throw new DomainException("فقط سند پیش‌نویس حذف می‌شود؛ سند موقت را برگردانید به پیش‌نویس یا باطل کنید، سند دائم حذف نمی‌شود.");
        db.Vouchers.Remove(voucher);
        await db.SaveChangesAsync(ct);
    }

    public Task MarkTemporaryAsync(long id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherTemporary);
        return ChangeAsync(id, v => v.MarkTemporary(), ct);
    }

    public Task ReturnToDraftAsync(long id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherDraft);
        return ChangeAsync(id, v => v.ReturnToDraft(), ct, manualOnly: true);
    }

    public Task VoidAsync(long id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherVoid);
        return ChangeAsync(id, v => v.Void(), ct, manualOnly: true);
    }

    /// <summary>دائم کردن سند با شماره قطعی بعدی (پیوسته و بدون جای خالی در سال مالی).</summary>
    public async Task<int> MarkPermanentAsync(long id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.VoucherPermanent);
        await using var tx = await uow.BeginAsync(ct);
        var voucher = await LoadAsync(id, ct);
        await gate.DemandApprovedAsync("Voucher", id, ct);
        var fiscalYear = await GetFiscalYearAsync(voucher.FiscalYearId, ct);
        await uow.LockAsync(VoucherLocks.VoucherNo(fiscalYear.Id), ct);
        var no = (await db.Vouchers.Where(v => v.FiscalYearId == voucher.FiscalYearId && v.VoucherNo != null)
            .MaxAsync(v => v.VoucherNo, ct) ?? 0) + 1;
        voucher.MarkPermanent(fiscalYear, no, user.UserId, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return no;
    }

    private async Task ChangeAsync(long id, Action<Voucher> change, CancellationToken ct, bool manualOnly = false)
    {
        var voucher = await LoadAsync(id, ct);
        if (manualOnly) await EnsureManualAsync(voucher, ct);
        var (before, budgetBefore) = (FundGuard.Of(voucher), BudgetGuard.Of(voucher));
        await using var tx = await uow.BeginAsync(ct);
        change(voucher);
        await db.SaveChangesAsync(ct);
        await funds.CheckAsync(before, FundGuard.Of(voucher), ct);
        await budgets.CheckAsync(budgetBefore, BudgetGuard.Of(voucher), ct);
        await tx.CommitAsync(ct);
    }

    private async Task AddLinesAsync(Voucher voucher, List<VoucherLineRequest> lines, CancellationToken ct,
        List<string>? collectErrors = null)
    {
        var accountCodes = lines.Select(l => l.AccountCode.Trim()).Distinct().ToList();
        var accounts = await db.Accounts.Include(a => a.DetailLevels).ThenInclude(l => l.AllowedTypes)
            .Where(a => accountCodes.Contains(a.Code))
            .ToDictionaryAsync(a => a.Code, ct);

        var detailCodes = lines.SelectMany(l => l.DetailCodes ?? []).OfType<string>().Select(c => c.Trim()).Distinct().ToList();
        var details = await db.DetailAccounts.Where(d => detailCodes.Contains(d.Code)).ToDictionaryAsync(d => d.Code, ct);

        var currencyCodes = lines.Select(l => l.CurrencyCode).OfType<string>().Select(c => c.Trim().ToUpperInvariant()).Distinct().ToList();
        var currencies = await db.Currencies.Where(c => currencyCodes.Contains(c.Code)).ToDictionaryAsync(c => c.Code, c => c.Id, ct);

        var row = 0;
        foreach (var line in lines)
        {
            row++;
            try
            {
                if (!accounts.TryGetValue(line.AccountCode.Trim(), out Account? account))
                    throw new DomainException($"حساب با کد {line.AccountCode} وجود ندارد.");

                var lineDetails = (line.DetailCodes ?? []).Select(code =>
                    string.IsNullOrWhiteSpace(code)
                        ? null
                        : details.GetValueOrDefault(code.Trim()) ?? throw new DomainException($"تفصیلی با کد {code} وجود ندارد."))
                    .ToList();

                CurrencyAmount? currency = null;
                if (!string.IsNullOrWhiteSpace(line.CurrencyCode))
                {
                    if (!currencies.TryGetValue(line.CurrencyCode.Trim().ToUpperInvariant(), out var currencyId))
                        throw new DomainException($"ارز {line.CurrencyCode} تعریف نشده است.");
                    currency = new CurrencyAmount(currencyId, line.CurrencyAmount ?? 0, line.ExchangeRate ?? 0);
                }

                LineQuantity? quantity = null;
                if (line.Quantity is not null || line.UnitId is not null)
                {
                    if (line.Quantity is null || line.UnitId is null)
                        throw new DomainException("مقدار و واحد با هم لازم‌اند.");
                    quantity = new LineQuantity(line.Quantity.Value, line.UnitId.Value);
                }

                var extras = new LineExtras(line.Description, currency, quantity, line.FollowUpNo,
                    string.IsNullOrWhiteSpace(line.FollowUpDate) ? null : PersianDate.Parse(line.FollowUpDate));

                voucher.AddLine(account, lineDetails, line.Debit, line.Credit, extras);
            }
            catch (Exception ex) when (ex is DomainException or FormatException)
            {
                if (collectErrors is null) throw new DomainException($"ردیف {row}: {ex.Message}", (ex as DomainException)?.Code);
                collectErrors.Add($"ردیف {row}: {ex.Message}");
            }
        }
    }

    /// <summary>سندی که زیرسیستم صادر کرده فقط از همان فرم اصلاح یا حذف می‌شود.</summary>
    private async Task EnsureManualAsync(Voucher voucher, CancellationToken ct)
    {
        if (!voucher.IsSystemGenerated) return;
        if (voucher.SourceModule == Closing.ClosingService.Module)
            throw new DomainException("این سند از عملیات «بستن سال مالی» صادر شده است؛ برای تغییر، بستن سال را برگردانید و دوباره اجرا کنید.");
        var source = await db.PostingTemplates.Where(t => t.SourceDocType == voucher.SourceDocType)
            .Select(t => t.Title).FirstOrDefaultAsync(ct) ?? voucher.SourceDocType;
        throw new DomainException($"این سند خودکار از «{source}» صادر شده است؛ اصلاح و حذفش فقط از همان فرم ممکن است.");
    }

    private async Task<FiscalYear> GetFiscalYearAsync(short id, CancellationToken ct)
    {
        access.DemandScope(ScopeKind.FiscalYear, id);
        return await db.FiscalYears.Include(f => f.Periods).FirstOrDefaultAsync(f => f.Id == id, ct)
            ?? throw new NotFoundException($"سال مالی {id} پیدا نشد.");
    }

    private async Task<Voucher> LoadAsync(long id, CancellationToken ct, bool tracking = true)
    {
        var query = db.Vouchers.Include(v => v.Lines).AsQueryable();
        if (!tracking) query = query.AsNoTracking();
        var voucher = await query.FirstOrDefaultAsync(v => v.Id == id, ct)
               ?? throw new NotFoundException($"سند با شناسه {id} پیدا نشد.");
        access.DemandScope(ScopeKind.FiscalYear, voucher.FiscalYearId);
        access.DemandOwner(voucher.CreatedBy);
        return voucher;
    }
}
