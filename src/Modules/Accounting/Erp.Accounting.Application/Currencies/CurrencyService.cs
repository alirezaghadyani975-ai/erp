using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Contracts;
using Erp.Accounting.Domain.BaseData;
using Erp.Accounting.Domain.Vouchers;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Accounting.Application.Currencies;

/// <param name="Rate">آخرین نرخ ثبت‌شده.</param>
public sealed record CurrencyListItemDto(short Id, string Code, string Title, byte DecimalPlaces, bool IsActive, decimal? Rate, string? RateDate);

public sealed record CurrencyRateDto(int Id, short CurrencyId, string Date, decimal Rate, string? Note);

/// <summary>ارزها و نرخ روز. نرخ فقط پیشنهاد فرم‌ها و تسعیر است و سند ثبت‌شده را عوض نمی‌کند.</summary>
public class CurrencyService(IAccountingDbContext db, IAccessControl access) : ICurrencies
{
    public async Task<IReadOnlyList<CurrencyInfo>> ListAsync(CancellationToken ct) =>
        await db.Currencies.AsNoTracking().Where(c => !c.IsBase).OrderBy(c => c.Id).Select(c => new CurrencyInfo(c.Id, c.Code, c.Title, c.DecimalPlaces, c.IsActive)).ToListAsync(ct);

    public async Task<CurrencyInfo> DemandAsync(short id, bool allowInactive, CancellationToken ct)
    {
        var c = await db.Currencies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && !x.IsBase, ct) ?? throw new DomainException("ارز انتخاب نشده یا پیدا نشد.");
        if (!c.IsActive && !allowInactive) throw new DomainException($"ارز «{c.Title}» غیرفعال است.");
        return new CurrencyInfo(c.Id, c.Code, c.Title, c.DecimalPlaces, c.IsActive);
    }

    public Task<decimal?> RateAsync(short currencyId, DateOnly date, CancellationToken ct) =>
        db.CurrencyRates.Where(r => r.CurrencyId == currencyId && r.RateDate <= date).OrderByDescending(r => r.RateDate).Select(r => (decimal?)r.Rate).FirstOrDefaultAsync(ct);

    /// <summary>آخرین نرخ همه ارزها تا یک تاریخ شمسی (برای پیشنهاد در فرم‌ها)؛ مجوز نمی‌خواهد.</summary>
    public async Task<Dictionary<short, decimal>> RatesOnAsync(string? date, CancellationToken ct)
    {
        var day = PersianDate.TryParse(date, out var d) ? d : DateOnly.MaxValue;
        var rows = await db.CurrencyRates.AsNoTracking().Where(r => r.RateDate <= day).GroupBy(r => r.CurrencyId).Select(g => g.OrderByDescending(r => r.RateDate).First()).ToListAsync(ct);
        return rows.ToDictionary(r => r.CurrencyId, r => r.Rate);
    }

    public async Task<CurrencyBalance> PersonBalanceAsync(int personId, int accountId, short currencyId, DateOnly asOf, CancellationToken ct)
    {
        var details = db.DetailAccounts.Where(d => d.PersonId == personId).Select(d => d.Id);
        var row = await db.CurrencyLines(asOf).Where(l => l.AccountId == accountId && l.CurrencyId == currencyId && l.Detail1Id != null && details.Contains(l.Detail1Id.Value))
            .GroupBy(l => 1).Select(g => new { Fx = g.Sum(l => l.Debit > 0 ? l.CurrencyAmount!.Value : -l.CurrencyAmount!.Value), Rials = g.Sum(l => l.Debit - l.Credit) }).FirstOrDefaultAsync(ct);
        return new CurrencyBalance(row?.Fx ?? 0, row?.Rials ?? 0);
    }

    public async Task<IReadOnlyList<PartyCurrencyBalance>> PartyBalancesAsync(DateOnly asOf, CancellationToken ct)
    {
        var rows = await (from l in db.CurrencyLines(asOf)
                          join v in db.Vouchers on l.VoucherId equals v.Id
                          join d in db.DetailAccounts on l.Detail1Id equals d.Id
                          where d.PersonId != null
                          group new { l, v } by new { PersonId = d.PersonId!.Value, CurrencyId = l.CurrencyId!.Value } into g
                          select new
                          {
                              g.Key.PersonId, g.Key.CurrencyId, Fx = g.Sum(x => x.l.Debit > 0 ? x.l.CurrencyAmount!.Value : -x.l.CurrencyAmount!.Value), Rials = g.Sum(x => x.l.Debit - x.l.Credit),
                              Credit = g.Max(x => x.l.Credit > 0 ? (DateOnly?)x.v.VoucherDate : null), Last = g.Max(x => x.v.VoucherDate)
                          }).ToListAsync(ct);
        return rows.Where(r => Math.Round(r.Fx, 2) != 0).Select(r => new PartyCurrencyBalance(r.PersonId, r.CurrencyId, r.Fx, r.Rials, r.Credit ?? r.Last)).ToList();
    }

    // ---------- تعریف ----------

    public async Task<List<CurrencyListItemDto>> GetAllAsync(CancellationToken ct)
    {
        access.Demand(AccountingPermissions.CurrencyView);
        var list = await db.Currencies.AsNoTracking().Where(c => !c.IsBase).OrderBy(c => c.Id).ToListAsync(ct);
        var rates = (await db.CurrencyRates.AsNoTracking().GroupBy(r => r.CurrencyId).Select(g => g.OrderByDescending(r => r.RateDate).First()).ToListAsync(ct)).ToDictionary(r => r.CurrencyId);
        return list.Select(c => new CurrencyListItemDto(c.Id, c.Code, c.Title, c.DecimalPlaces, c.IsActive, rates.GetValueOrDefault(c.Id)?.Rate, rates.GetValueOrDefault(c.Id) is { } r ? PersianDate.ToPersian(r.RateDate) : null)).ToList();
    }

    public async Task<short> SaveAsync(short? id, string code, string title, byte decimals, bool active, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.CurrencyEdit);
        Currency currency;
        if (id is short existing)
        {
            currency = await db.Currencies.FirstOrDefaultAsync(c => c.Id == existing, ct) ?? throw new NotFoundException("ارز پیدا نشد.");
            currency.Update(title, decimals, active); // کد ارز استاندارد جهانی است و عوض نمی‌شود
        }
        else
        {
            currency = new Currency(code, title, decimals);
            currency.Update(title, decimals, active);
            if (await db.Currencies.AnyAsync(c => c.Code == currency.Code, ct)) throw new DomainException($"ارز {currency.Code} قبلاً تعریف شده است.");
            db.Currencies.Add(currency);
        }
        await db.SaveChangesAsync(ct);
        return currency.Id;
    }

    public async Task DeleteAsync(short id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.CurrencyEdit);
        var currency = await db.Currencies.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("ارز پیدا نشد.");
        if (currency.IsBase) throw new DomainException("ریال ارز پایه برنامه است و حذف نمی‌شود.");
        if (await db.VoucherLines.AnyAsync(l => l.CurrencyId == id, ct) || await db.DetailAccounts.AnyAsync(d => d.CurrencyId == id, ct) || await db.CurrencyRates.AnyAsync(r => r.CurrencyId == id, ct))
            throw new DomainException($"ارز «{currency.Title}» نرخ یا گردش دارد و حذف نمی‌شود؛ غیرفعالش کنید.");
        db.Currencies.Remove(currency);
        await db.SaveChangesAsync(ct);
    }

    // ---------- نرخ روز ----------

    public async Task<List<CurrencyRateDto>> RatesAsync(short currencyId, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.CurrencyView);
        return (await db.CurrencyRates.AsNoTracking().Where(r => r.CurrencyId == currencyId).OrderByDescending(r => r.RateDate).ToListAsync(ct))
            .Select(r => new CurrencyRateDto(r.Id, r.CurrencyId, PersianDate.ToPersian(r.RateDate), r.Rate, r.Note)).ToList();
    }

    /// <summary>ثبت نرخ یک روز؛ اگر آن روز نرخ داشته باشد همان عوض می‌شود.</summary>
    public async Task SaveRateAsync(short currencyId, string date, decimal rate, string? note, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.CurrencyEdit);
        await DemandAsync(currencyId, true, ct);
        var day = PersianDate.Parse(date);
        if (await db.CurrencyRates.FirstOrDefaultAsync(r => r.CurrencyId == currencyId && r.RateDate == day, ct) is { } row) row.Set(rate, note);
        else db.CurrencyRates.Add(new CurrencyRate(currencyId, day, rate, note));
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteRateAsync(int id, CancellationToken ct)
    {
        access.Demand(AccountingPermissions.CurrencyEdit);
        var row = await db.CurrencyRates.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("نرخ پیدا نشد.");
        db.CurrencyRates.Remove(row);
        await db.SaveChangesAsync(ct);
    }
}

internal static class CurrencyQueries
{
    /// <summary>
    /// ردیف‌های ارزی سندهای موقت و دائم تا یک تاریخ، از همه سال‌ها. سندهای بستن سال و افتتاحیه بعدی ارز ندارند و خودشان در این جمع نمی‌آیند،
    /// پس مانده ارزی از سالی به سال دیگر پیوسته می‌ماند.
    /// </summary>
    public static IQueryable<VoucherLine> CurrencyLines(this IAccountingDbContext db, DateOnly asOf) =>
        from l in db.VoucherLines.AsNoTracking()
        join v in db.Vouchers on l.VoucherId equals v.Id
        where l.CurrencyId != null && v.VoucherDate <= asOf && (v.Status == VoucherStatus.Temporary || v.Status == VoucherStatus.Permanent)
        select l;
}
