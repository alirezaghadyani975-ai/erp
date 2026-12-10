using Erp.Costing.Application.Abstractions;
using Erp.Costing.Contracts;
using Erp.Costing.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Costing.Application.Absorption;

/// <summary>مبنای تسهیم مراکز خدماتی و اداری (تاریخ‌دار): مقدار مبنا برای هر مرکز گیرنده.</summary>
public class ServiceBaseService(ICostingDbContext db, IAccessControl access)
{
    public async Task<List<CenterOptionDto>> CentersAsync(CancellationToken ct)
    {
        var bases = await db.LookupItems.Where(i => i.CategoryCode == CostLookupCodes.CostBase).ToDictionaryAsync(i => i.Id, i => i.Code, ct);
        return (await (from c in db.CostCenters join t in db.CostCenterTypes on c.CenterTypeId equals t.Id
                       orderby t.Function, c.Title
                       select new { c.Id, c.Title, t.Function, c.IsActive, c.AbsorptionBaseId }).ToListAsync(ct))
            .Select(c => new CenterOptionDto(c.Id, c.Title, c.Function, c.IsActive,
                c.AbsorptionBaseId is int b ? AbsorptionBases.FromCode(bases.GetValueOrDefault(b)) : null))
            .ToList();
    }

    public async Task<List<ServiceBaseRowDto>> ListAsync(CancellationToken ct)
    {
        access.Demand(CostingPermissions.ServiceBaseView);
        var list = await db.ServiceBases.AsNoTracking().Include(s => s.Lines).ToListAsync(ct);
        var centers = await db.CostCenters.ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var bases = await db.LookupItems.Where(i => i.CategoryCode == CostLookupCodes.CostBase).ToDictionaryAsync(i => i.Id, i => i.Title, ct);
        return list.OrderBy(s => centers.GetValueOrDefault(s.CenterId)).ThenByDescending(s => s.EffectiveDate)
            .Select(s => new ServiceBaseRowDto(s.Id, s.CenterId, centers.GetValueOrDefault(s.CenterId, "?"), PersianDate.ToPersian(s.EffectiveDate),
                s.BaseId is int b ? bases.GetValueOrDefault(b) : null, s.Lines.Count, s.Lines.Sum(l => l.Quantity)))
            .ToList();
    }

    public async Task<SaveServiceBaseRequest> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(CostingPermissions.ServiceBaseView);
        var s = await db.ServiceBases.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException("مبنای تسهیم پیدا نشد.");
        return new SaveServiceBaseRequest
        {
            CenterId = s.CenterId, EffectiveDate = PersianDate.ToPersian(s.EffectiveDate), BaseId = s.BaseId, Notes = s.Notes,
            Lines = s.Lines.Select(l => new ServiceBaseLineModel { TargetCenterId = l.TargetCenterId, Quantity = l.Quantity }).ToList()
        };
    }

    public async Task<int> SaveAsync(int? id, SaveServiceBaseRequest r, CancellationToken ct)
    {
        access.Demand(id is null ? CostingPermissions.ServiceBaseCreate : CostingPermissions.ServiceBaseEdit);
        if (r.CenterId is not int centerId) throw new DomainException("مرکز خدماتی را انتخاب کنید.");
        var date = PersianDate.TryParse(r.EffectiveDate, out var d) ? d : throw new DomainException("تاریخ اثر معتبر نیست (مثل 1405/07/01).");
        var function = await (from c in db.CostCenters join t in db.CostCenterTypes on c.CenterTypeId equals t.Id
                              where c.Id == centerId select (CostFunction?)t.Function).FirstOrDefaultAsync(ct)
                       ?? throw new NotFoundException("مرکز هزینه پیدا نشد.");
        if (function is not (CostFunction.Service or CostFunction.Admin))
            throw new DomainException("مبنای تسهیم فقط برای مراکز خدماتی و اداری است؛ مراکز تولیدی جذب می‌شوند و فروش هزینه دوره است.");
        if (r.BaseId is int baseId && !await db.LookupItems.AnyAsync(i => i.Id == baseId && i.CategoryCode == CostLookupCodes.CostBase, ct))
            throw new DomainException("مبنا از فهرست «مبنای تسهیم و جذب» نیست.");

        var rows = r.Lines.Where(l => l.TargetCenterId is not null || l.Quantity != 0).ToList();
        if (rows.Any(l => l.TargetCenterId is null)) throw new DomainException("مرکز گیرنده همه ردیف‌ها را انتخاب کنید.");
        var ids = rows.Select(l => l.TargetCenterId!.Value).Distinct().ToList();
        var targets = await (from c in db.CostCenters join t in db.CostCenterTypes on c.CenterTypeId equals t.Id
                             where ids.Contains(c.Id) select new { c.Id, c.Title, t.Function }).ToDictionaryAsync(x => x.Id, ct);
        var list = rows.Select(l => targets.TryGetValue(l.TargetCenterId!.Value, out var t)
            ? (t.Id, t.Function, t.Title, l.Quantity) : throw new NotFoundException("مرکز گیرنده پیدا نشد.")).ToList();

        ServiceBase entity;
        if (id is int existing)
        {
            entity = await db.ServiceBases.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == existing, ct)
                     ?? throw new NotFoundException("مبنای تسهیم پیدا نشد.");
            if (entity.CenterId != centerId) throw new DomainException("مرکز مبنای ذخیره‌شده عوض نمی‌شود؛ مبنای تازه بسازید.");
        }
        else
        {
            entity = new ServiceBase(centerId, date);
            db.Add(entity);
        }
        if (await db.ServiceBases.AnyAsync(s => s.Id != entity.Id && s.CenterId == centerId && s.EffectiveDate == date, ct))
            throw new DomainException("برای این مرکز در همین تاریخ مبنای تسهیم ثبت شده است.");
        entity.Update(date, r.BaseId, r.Notes, list);
        await db.SaveChangesAsync(ct);
        return entity.Id;
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(CostingPermissions.ServiceBaseDelete);
        var s = await db.ServiceBases.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException("مبنای تسهیم پیدا نشد.");
        db.Remove(s);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// جدول تسهیم یک‌طرفه برای یک بازه و ثبت نرخ سربار ماه‌ها از روی آن.
/// هزینه مستقیم مرکز = گردش معین‌های گروه ۸ با تفصیلی مرکز (سندهای موقت و دائم)؛ برای مراکز تولیدی «حقوق و دستمزد» کنار
/// می‌رود (با نرخ دستمزد جذب می‌شود). نرخ سربار = هزینه نهایی مرکز تولیدی ÷ مقدار مبنای جذبش در گزارش‌های تولید بازه.
/// </summary>
public class AllocationService(ICostingDbContext db, IAccessControl access, ICurrentUser user, TimeProvider clock)
{
    public async Task<List<AllocationSheetRowDto>> ListAsync(CancellationToken ct)
    {
        access.Demand(CostingPermissions.AllocationView);
        var sheets = await db.AllocationSheets.AsNoTracking().OrderByDescending(s => s.FromDate).ThenByDescending(s => s.Id).ToListAsync(ct);
        var applied = await AppliedMonthsAsync(sheets.Select(s => s.Id).ToList(), ct);
        return sheets.Select(s => new AllocationSheetRowDto(s.Id, s.Title, PersianDate.ToPersian(s.FromDate), PersianDate.ToPersian(s.ToDate),
            PersianDate.ToPersianDateTime(s.ComputedAt), applied.GetValueOrDefault(s.Id, []))).ToList();
    }

    public async Task<AllocationSheetDto> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(CostingPermissions.AllocationView);
        var sheet = await db.AllocationSheets.AsNoTracking().Include(s => s.Centers).Include(s => s.Flows).FirstOrDefaultAsync(s => s.Id == id, ct)
                    ?? throw new NotFoundException("جدول تسهیم پیدا نشد.");
        return await ToDtoAsync(sheet, [], ct);
    }

    public async Task<AllocationSheetDto> ComputeAsync(ComputeAllocationRequest r, CancellationToken ct)
    {
        access.Demand(CostingPermissions.AllocationCompute);
        var start = PersianDate.TryParse(r.FromDate, out var f) ? f : throw new DomainException("تاریخ شروع بازه معتبر نیست.");
        var end = PersianDate.TryParse(r.ToDate, out var t) ? t : throw new DomainException("تاریخ پایان بازه معتبر نیست.");
        var (rows, flows, warnings) = await BuildAsync(db, start, end, ct);

        var defaultTitle = $"جدول تسهیم {PersianDate.ToPersian(start)} تا {PersianDate.ToPersian(end)}";
        var sheet = new AllocationSheet(r.Title, start, end, defaultTitle, user.UserId, clock.GetUtcNow().UtcDateTime);
        sheet.SetResult(rows, flows.Select(x => new AllocationSheetFlow(x.From, x.To, x.Percent, x.Amount)));
        db.Add(sheet);
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(sheet, warnings, ct);
    }

    /// <summary>تسهیم یک‌طرفه بازه بدون ذخیره (برای جدول تسهیم و گزارش جذب کمتر/بیشتر).</summary>
    internal static async Task<(List<AllocationSheetCenter> Rows, List<(int From, int To, decimal Percent, decimal Amount)> Flows, List<string> Warnings)>
        BuildAsync(ICostingDbContext db, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var warnings = new List<string>();

        var bases = await db.LookupItems.Where(i => i.CategoryCode == CostLookupCodes.CostBase).ToDictionaryAsync(i => i.Id, i => i.Code, ct);
        var centers = await db.CostCenters.AsNoTracking().Include(c => c.Allocations).ToListAsync(ct);
        var functions = await db.CostCenterTypes.ToDictionaryAsync(x => x.Id, x => x.Function, ct);
        var titles = centers.ToDictionary(c => c.Id, c => c.Title);
        CostFunction Fn(CostCenter c) => functions[c.CenterTypeId];

        var direct = (await db.CenterCosts.Where(x => x.VoucherDate >= start && x.VoucherDate <= end)
                .GroupBy(x => new { x.CenterId, x.IsPayroll }).Select(g => new { g.Key.CenterId, g.Key.IsPayroll, Amount = g.Sum(x => x.Amount) })
                .ToListAsync(ct))
            .Where(x => titles.ContainsKey(x.CenterId))
            .Where(x => !(x.IsPayroll && Fn(centers.First(c => c.Id == x.CenterId)) == CostFunction.Production))
            .GroupBy(x => x.CenterId).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        // سهم گیرنده‌ها: آخرین مبنای تسهیم تا پایان بازه، وگرنه درصدهای ثابت مرکز
        var serviceBases = (await db.ServiceBases.AsNoTracking().Include(s => s.Lines).Where(s => s.EffectiveDate <= end).ToListAsync(ct))
            .GroupBy(s => s.CenterId).ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.EffectiveDate).First());
        var input = centers.Where(c => Fn(c) != CostFunction.Selling).Select(c =>
        {
            IReadOnlyDictionary<int, decimal> shares = serviceBases.TryGetValue(c.Id, out var sb)
                ? sb.Lines.ToDictionary(l => l.TargetCenterId, l => l.Quantity)
                : c.Allocations.ToDictionary(a => a.TargetCenterId, a => a.Percent);
            return new StepDownAllocation.Center(c.Id, Fn(c), c.AllocationOrder, direct.GetValueOrDefault(c.Id), shares);
        }).ToList();
        foreach (var c in centers.Where(c => Fn(c) == CostFunction.Selling && direct.GetValueOrDefault(c.Id) != 0))
            warnings.Add($"هزینه مرکز فروش «{c.Title}» هزینه دوره است و در تسهیم نیامد.");
        var result = StepDownAllocation.Compute(input, id => titles.GetValueOrDefault(id, "?"));
        warnings.AddRange(result.Warnings);

        // مقدار مبنای جذب مراکز تولیدی در گزارش‌های تولید بازه
        var ops = await (from o in db.ProdOperations
                         join p in db.ProdReports on o.ReportId equals p.Id
                         where p.ReportDate >= start && p.ReportDate <= end
                         select new { o.CostCenterId, o.ActualManSeconds, o.ActualMachineSeconds, p.Quantity }).ToListAsync(ct);
        var rows = new List<AllocationSheetCenter>();
        foreach (var c in input)
        {
            var center = centers.First(x => x.Id == c.Id);
            AbsorptionBasis? basis = null;
            decimal? qty = null, rate = null;
            var remaining = c.Direct + result.Received[c.Id] - result.Allocated[c.Id];
            if (c.Function == CostFunction.Production)
            {
                basis = center.AbsorptionBaseId is int b ? AbsorptionBases.FromCode(bases.GetValueOrDefault(b)) : null;
                var mine = ops.Where(o => o.CostCenterId == c.Id).ToList();
                if (basis is null)
                {
                    if (remaining != 0) warnings.Add($"مبنای جذب سربار مرکز تولیدی «{center.Title}» تعیین نشده است (صفحه مراکز هزینه).");
                }
                else
                {
                    qty = Math.Round(basis switch
                    {
                        AbsorptionBasis.ManHours => mine.Sum(o => o.ActualManSeconds) / 3600m,
                        AbsorptionBasis.MachineHours => mine.Sum(o => o.ActualMachineSeconds) / 3600m,
                        _ => mine.Sum(o => o.Quantity)
                    }, 4);
                    if (qty > 0) rate = Math.Round(remaining / qty.Value, 4);
                    else if (remaining != 0)
                        warnings.Add($"مرکز «{center.Title}» در این بازه {basis.Value.Title()} ثبت‌شده ندارد؛ نرخ سربار ندارد.");
                }
            }
            if (c.Direct == 0 && result.Received[c.Id] == 0 && c.Function != CostFunction.Production) continue;
            rows.Add(new AllocationSheetCenter(c.Id, c.Function, center.AllocationOrder, c.Direct, result.Received[c.Id], result.Allocated[c.Id],
                basis, qty, rate));
        }
        return (rows, result.Flows, warnings);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(CostingPermissions.AllocationDelete);
        var sheet = await db.AllocationSheets.Include(s => s.Centers).Include(s => s.Flows).FirstOrDefaultAsync(s => s.Id == id, ct)
                    ?? throw new NotFoundException("جدول تسهیم پیدا نشد.");
        if (await db.OverheadRates.AnyAsync(x => x.SheetId == id, ct))
            throw new DomainException("نرخ سربار ماهی از این جدول ثبت شده است؛ اول نرخ آن ماه‌ها را حذف یا از جدول دیگری ثبت کنید.");
        db.Remove(sheet);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>نرخ سربار مراکز تولیدی این جدول برای ماه‌های انتخابی ثبت می‌شود (نرخ‌های قبلی همان ماه‌ها جایگزین می‌شوند).</summary>
    public async Task ApplyRatesAsync(int sheetId, IReadOnlyCollection<int> periodIds, CancellationToken ct)
    {
        access.Demand(CostingPermissions.OverheadRateSet);
        if (periodIds.Count == 0) throw new DomainException("دست‌کم یک ماه را انتخاب کنید.");
        var sheet = await db.AllocationSheets.AsNoTracking().Include(s => s.Centers).FirstOrDefaultAsync(s => s.Id == sheetId, ct)
                    ?? throw new NotFoundException("جدول تسهیم پیدا نشد.");
        var rates = sheet.Centers.Where(c => c.Function == CostFunction.Production && c.Basis is not null && c.Rate is not null).ToList();
        if (rates.Count == 0) throw new DomainException("این جدول برای هیچ مرکز تولیدی نرخ سربار ندارد.");
        if (await db.FiscalPeriods.CountAsync(p => periodIds.Contains(p.Id), ct) != periodIds.Count)
            throw new NotFoundException("دوره مالی پیدا نشد.");

        var old = await db.OverheadRates.Where(x => periodIds.Contains(x.FiscalPeriodId)).ToListAsync(ct);
        foreach (var o in old) db.Remove(o);
        await db.SaveChangesAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var p in periodIds)
            foreach (var c in rates)
                db.Add(new OverheadRate(p, c.CenterId, c.Basis!.Value, Math.Max(0, c.Rate!.Value), sheetId, user.UserId, now));
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveRatesAsync(int periodId, CancellationToken ct)
    {
        access.Demand(CostingPermissions.OverheadRateSet);
        foreach (var o in await db.OverheadRates.Where(x => x.FiscalPeriodId == periodId).ToListAsync(ct)) db.Remove(o);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<CostMonthDto>> MonthsAsync(short fiscalYearId, CancellationToken ct) =>
        (await db.FiscalPeriods.Where(p => p.FiscalYearId == fiscalYearId).OrderBy(p => p.StartDate).ToListAsync(ct))
        .Select(p => new CostMonthDto(p.Id, p.Title, PersianDate.ToPersian(p.StartDate), PersianDate.ToPersian(p.EndDate))).ToList();

    /// <summary>نرخ‌های سربار ثبت‌شده ماه‌های یک سال مالی.</summary>
    public async Task<List<OverheadRateRowDto>> RatesAsync(short fiscalYearId, CancellationToken ct)
    {
        access.Demand(CostingPermissions.AllocationView);
        var periods = await db.FiscalPeriods.Where(p => p.FiscalYearId == fiscalYearId).ToDictionaryAsync(p => p.Id, ct);
        var ids = periods.Keys.ToList();
        var rates = await db.OverheadRates.AsNoTracking().Where(x => ids.Contains(x.FiscalPeriodId)).ToListAsync(ct);
        var centers = await db.CostCenters.ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var sheetIds = rates.Select(x => x.SheetId).OfType<int>().Distinct().ToList();
        var sheets = await db.AllocationSheets.Where(s => sheetIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Title, ct);
        return rates.OrderBy(x => periods[x.FiscalPeriodId].StartDate).ThenBy(x => centers.GetValueOrDefault(x.CenterId))
            .Select(x => new OverheadRateRowDto(x.FiscalPeriodId, periods[x.FiscalPeriodId].Title, x.CenterId, centers.GetValueOrDefault(x.CenterId, "?"),
                x.Basis, x.Rate, x.SheetId, x.SheetId is int s ? sheets.GetValueOrDefault(s) : null))
            .ToList();
    }

    private async Task<Dictionary<int, List<string>>> AppliedMonthsAsync(List<int> sheetIds, CancellationToken ct)
    {
        var rows = await (from r in db.OverheadRates
                          join p in db.FiscalPeriods on r.FiscalPeriodId equals p.Id
                          where r.SheetId != null && sheetIds.Contains(r.SheetId.Value)
                          select new { SheetId = r.SheetId!.Value, p.Title, p.StartDate }).Distinct().ToListAsync(ct);
        return rows.GroupBy(r => r.SheetId).ToDictionary(g => g.Key, g => g.OrderBy(x => x.StartDate).Select(x => x.Title).ToList());
    }

    private async Task<AllocationSheetDto> ToDtoAsync(AllocationSheet s, List<string> warnings, CancellationToken ct)
    {
        var titles = await db.CostCenters.ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var applied = await AppliedMonthsAsync([s.Id], ct);
        var centers = s.Centers.OrderBy(c => c.Function == CostFunction.Production ? 1 : 0).ThenBy(c => c.AllocationOrder ?? short.MaxValue)
            .ThenBy(c => titles.GetValueOrDefault(c.CenterId))
            .Select(c => new AllocationCenterDto(c.CenterId, titles.GetValueOrDefault(c.CenterId, "?"), c.Function, c.AllocationOrder, c.DirectCost,
                c.ReceivedCost, c.AllocatedCost, c.Remaining, c.Basis, c.BaseQuantity, c.Rate))
            .ToList();
        return new AllocationSheetDto(s.Id, s.Title, PersianDate.ToPersian(s.FromDate), PersianDate.ToPersian(s.ToDate),
            PersianDate.ToPersianDateTime(s.ComputedAt), s.Notes, centers,
            s.Flows.Select(f => new AllocationFlowDto(f.FromCenterId, f.ToCenterId, f.SharePercent, f.Amount)).ToList(),
            applied.GetValueOrDefault(s.Id, []), warnings);
    }
}
