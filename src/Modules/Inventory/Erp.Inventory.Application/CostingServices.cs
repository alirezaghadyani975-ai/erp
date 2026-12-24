using Erp.Accounting.Contracts;
using Erp.Costing.Contracts;
using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Inventory.Application;

/// <summary>
/// محاسبه بهای تمام‌شده ماهانه با میانگین موزون متحرک به تفکیک کالا × انبار و صدور سند ماه.
/// <para>ترتیب در هر روز: رسید خرید و اول دوره، بعد حواله‌ها، بعد رسید برگشت از فروش (که بهایش از حواله مبدأ می‌آید).</para>
/// <para>بها: اول دوره = فی واردشده؛ رسید خرید = مبلغ ردیف فاکتور خرید (بدون فاکتور: صفر و در گزارش اطلاعات ناقص)؛
/// حواله فروش و مصرف = میانگین لحظه؛ برگشت‌ها = بهای ردیف مبدأ. حواله‌ای که آخرین مقدار را می‌برد باقی مبلغ را می‌گیرد.</para>
/// <para>سند ماه: فروش (بدهکار بهای تمام‌شده گروه، بستانکار موجودی)، مصرف (بدهکار هزینه عامل/مرکز)، برگشت از فروش (برعکس فروش)، کسری و اضافی انبارگردانی.
/// رسید خرید و حواله برگشت از خرید را فاکتورها ثبت کرده‌اند و اول دوره سند افتتاحیه دارد.</para>
/// <para>ماه بسته (سند دائم) دوباره محاسبه نمی‌شود: اختلاف فاکتور خریدی که بعدش رسیده، در اولین ماه باز روی موجودی مانده و
/// (سهم کالای خارج‌شده) بهای تمام‌شده می‌نشیند (inv.CostAdjustments).</para>
/// </summary>
public class StockCostingService(IInventoryDbContext db, IVoucherPosting posting, IUnitOfWork uow, ICurrentUser user, TimeProvider clock,
    IProductionAbsorption absorption,
    IAccessControl access)
{
    /// <summary>دوره‌های یک سال مالی با وضعیت محاسبه و سند هر ماه.</summary>
    public async Task<List<CostPeriodDto>> PeriodsAsync(short fiscalYearId, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.Costing);
        var periods = await db.FiscalPeriods.Where(p => p.FiscalYearId == fiscalYearId).OrderBy(p => p.PeriodNo).ToListAsync(ct);
        if (periods.Count == 0) return [];
        var periodIds = periods.Select(p => p.Id).ToList();
        var runs = await db.CostRuns.AsNoTracking().Where(r => periodIds.Contains(r.FiscalPeriodId)).ToDictionaryAsync(r => r.FiscalPeriodId, ct);
        var vouchers = await posting.FindAsync(CostRun.Module, CostRun.DocType, runs.Values.Select(r => (long)r.Id).ToList(), ct);

        var (from, to) = (periods[0].StartDate, periods[^1].EndDate);
        var lines = await db.StockDocs.AsNoTracking().Where(d => d.DocDate >= from && d.DocDate <= to)
            .SelectMany(d => d.Lines.Select(l => new { d.DocDate, In = (byte)d.DocType < 10, Amount = l.Amount ?? 0 }))
            .ToListAsync(ct);

        return periods.Select(p =>
        {
            var inPeriod = lines.Where(l => l.DocDate >= p.StartDate && l.DocDate <= p.EndDate).ToList();
            var run = runs.GetValueOrDefault(p.Id);
            var voucher = run is null ? null : vouchers.GetValueOrDefault(run.Id);
            return new CostPeriodDto(p.Id, p.PeriodNo, p.Title, PersianDate.ToPersian(p.StartDate), PersianDate.ToPersian(p.EndDate),
                inPeriod.Count > 0, run?.Status, run is null ? null : PersianDate.ToPersian(DateOnly.FromDateTime(run.RunAt)),
                voucher?.VoucherId, voucher?.TempNo, voucher?.Status,
                inPeriod.Where(l => !l.In).Sum(l => l.Amount), inPeriod.Where(l => l.In).Sum(l => l.Amount));
        }).ToList();
    }

    /// <summary>
    /// محاسبه همه ماه‌های لازم تا این دوره (از اولین ماه دارای سند انبار): ماهی که محاسبه نشده یا «نیازمند محاسبه دوباره» است،
    /// و خود این دوره همیشه. هر ماه در تراکنش خودش.
    /// </summary>
    public async Task<List<CostRunResultDto>> RunUpToAsync(int fiscalPeriodId, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.Costing);
        var target = await db.FiscalPeriods.FirstOrDefaultAsync(p => p.Id == fiscalPeriodId, ct) ?? throw new NotFoundException("دوره مالی پیدا نشد.");
        var first = await db.StockDocs.MinAsync(d => (DateOnly?)d.DocDate, ct);
        if (first is null || first > target.EndDate) return [await RunAsync(target, ct)];

        var periods = await db.FiscalPeriods.Where(p => p.EndDate >= first && p.EndDate <= target.EndDate).OrderBy(p => p.StartDate).ToListAsync(ct);
        var periodIds = periods.Select(p => p.Id).ToList();
        var runs = await db.CostRuns.AsNoTracking().Where(r => periodIds.Contains(r.FiscalPeriodId))
            .ToDictionaryAsync(r => r.FiscalPeriodId, r => r.Status, ct);

        // تا آخرین سند دائم، ماه‌ها بسته‌اند (محاسبه ماه قبل از آن، ماه دائم را بی‌اعتبار می‌کرد)
        var closed = await db.CostClosedThroughAsync(ct);
        if (target.EndDate <= closed)
            throw new DomainException($"سند بهای تمام‌شده تا {PersianDate.ToPersian(closed.Value)} دائم شده است؛ این ماه دوباره محاسبه نمی‌شود. " +
                                      "اختلاف فاکتورهای دیررس در محاسبه ماه باز بعدی می‌آید.");
        periods = periods.Where(p => closed is null || p.EndDate > closed).ToList();

        var results = new List<CostRunResultDto>();
        var rerun = false; // بعد از محاسبه دوباره یک ماه، ماه‌های بعد هم دوباره
        foreach (var p in periods)
        {
            if (!rerun && p.Id != target.Id && runs.GetValueOrDefault(p.Id) == CostRunStatus.Computed) continue;
            results.Add(await RunAsync(p, ct));
            rerun = true;
        }
        return results;
    }

    private sealed record Line(long Id, StockDocType Type, DateOnly Date, long DocId, int DocNo, short RowNo, int ItemId, int WarehouseId, decimal Quantity,
        long? SourceLineId, int? FactorId, int? CenterId, decimal? EnteredPrice, long? SourceId);

    private async Task<CostRunResultDto> RunAsync(FiscalPeriodRef period, CancellationToken ct)
    {
        var existing = await db.CostRuns.FirstOrDefaultAsync(r => r.FiscalPeriodId == period.Id, ct);
        if (existing is not null) await posting.EnsureChangeableAsync(CostRun.Module, CostRun.DocType, existing.Id, ct);

        // مانده اول ماه از اجرای ماه قبل
        var opening = new Dictionary<(int ItemId, int WarehouseId), Balance>();
        if (await db.StockDocs.AnyAsync(d => d.DocDate < period.StartDate, ct))
        {
            var previous = await db.FiscalPeriods.Where(p => p.EndDate < period.StartDate).OrderByDescending(p => p.EndDate).FirstOrDefaultAsync(ct)
                           ?? throw new DomainException("دوره مالی پیش از این ماه تعریف نشده است.");
            var prevRun = await db.CostRuns.AsNoTracking().FirstOrDefaultAsync(r => r.FiscalPeriodId == previous.Id, ct);
            if (prevRun is not { Status: CostRunStatus.Computed })
                throw new DomainException($"اول بهای تمام‌شده دوره «{previous.Title}» ({PersianDate.ToPersian(previous.StartDate)} تا " +
                                          $"{PersianDate.ToPersian(previous.EndDate)}) را محاسبه کنید.");
            opening = await db.CostBalances.AsNoTracking().Where(b => b.RunId == prevRun.Id)
                .ToDictionaryAsync(b => (b.ItemId, b.WarehouseId), b => new Balance(b.Quantity, b.Amount, b.LaborAmount, b.OverheadAmount), ct);
        }

        var lines = (await db.StockDocs.AsNoTracking().Where(d => d.DocDate >= period.StartDate && d.DocDate <= period.EndDate)
                .SelectMany(d => d.Lines.Select(l => new
                {
                    l.Id, d.DocType, d.DocDate, DocId = d.Id, d.DocNo, l.RowNo, l.ItemId, d.WarehouseId, l.Quantity, l.SourceLineId,
                    l.CostFactorId, l.CostCenterId, l.EnteredPrice, d.SourceId
                }))
                .ToListAsync(ct))
            .Select(l => new Line(l.Id, l.DocType, l.DocDate, l.DocId, l.DocNo, l.RowNo, l.ItemId, l.WarehouseId, l.Quantity, l.SourceLineId,
                l.CostFactorId, l.CostCenterId, l.EnteredPrice, l.SourceId))
            .OrderBy(l => l.Date).ThenBy(l => Phase(l.Type))
            // تولید: به ترتیب گزارش، اول حواله‌های مصرف و بعد رسید محصول
            .ThenBy(l => l.Type.IsProduction() ? l.SourceId ?? 0 : 0).ThenBy(l => l.Type == StockDocType.ProductionReceipt ? 1 : 0)
            .ThenBy(l => l.DocId).ThenBy(l => l.RowNo)
            .ToList();

        // بهای رسیدهای خرید (فقط از فاکتور خرید) و ردیف‌های مبدأ برگشت‌ها (اگر ماه قبل محاسبه شده‌اند).
        // هیچ بهایی از فی قبلی یا تقریبی حساب نمی‌شود: اطلاعات ناقص = صفر، و در گزارش بعد از محاسبه می‌آید.
        var receiptIds = lines.Where(l => l.Type == StockDocType.PurchaseReceipt).Select(l => l.Id).ToList();
        var invoiced = await db.ReceiptInvoiceAmountsAsync(receiptIds, ct);
        var lineIds = lines.Select(l => l.Id).ToHashSet();
        var outsideSources = lines.Where(l => l.SourceLineId is long s && !lineIds.Contains(s)).Select(l => l.SourceLineId!.Value).Distinct().ToList();
        var sourceCosts = await db.StockDocs.AsNoTracking().SelectMany(d => d.Lines)
            .Where(l => outsideSources.Contains(l.Id))
            .Select(l => new { l.Id, l.UnitCost }).ToDictionaryAsync(l => l.Id, l => l.UnitCost, ct);
        var itemIds = lines.Select(l => l.ItemId).Distinct().ToList();
        var itemTitles = await db.Items.Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => $"{i.Code} - {i.Title}", ct);

        // رسید انتقال = بهای ردیف هم‌شماره حواله انتقال (شناسه حواله = SourceId هر دو سند)
        var transferIssues = lines.Where(l => l.Type == StockDocType.TransferIssue).ToDictionary(l => (l.DocId, l.RowNo), l => l.Id);
        var state = new Dictionary<(int ItemId, int WarehouseId), Balance>(opening);
        var costs = new Dictionary<long, (decimal Unit, decimal Amount)>();
        // سهم دستمزد و سربار هر ردیف (همراه میانگین متحرک؛ نیم‌ساخته مصرفی آن را به محصول می‌برد)
        var elements = new Dictionary<long, (decimal Labor, decimal Overhead)>();
        var consumed = new Dictionary<long, (decimal Labor, decimal Overhead)>();
        var warnings = new List<CostWarningDto>();

        // تولید: بهای رسید هر گزارش = مواد حواله‌های همان گزارش + دستمزد و سربار جذب‌شده − ارزش تقریبی ضایعات
        var reportIds = lines.Where(l => l.Type == StockDocType.ProductionReceipt && l.SourceId is long).Select(l => l.SourceId!.Value).Distinct().ToList();
        var absorbed = await absorption.ForPeriodAsync(period.Id, reportIds, ct);
        var notes = absorbed.Warnings.ToList();
        var materials = new Dictionary<long, decimal>();
        var productionValues = new Dictionary<long, (decimal Value, decimal Labor, decimal Overhead)>();
        decimal laborTotal = 0, overheadTotal = 0;

        // فاکتور دیررس رسیدهای ماه بسته: پیش از همه گردش‌های این ماه روی موجودی اول ماه می‌نشیند
        var late = await db.CostClosedThroughAsync(ct) is { } closed && closed < period.StartDate
            ? await db.LateReceiptsAsync(closed, period.StartDate, ct) : [];
        var adjustments = new List<(long LineId, int ItemId, int? WarehouseId, decimal Amount)>();
        foreach (var byItem in late.GroupBy(x => x.ItemId))
        {
            var available = state.Where(s => s.Key.ItemId == byItem.Key && s.Value.Qty > 0).ToDictionary(s => s.Key.WarehouseId, s => s.Value.Qty);
            foreach (var x in byItem)
            {
                var parts = CostAdjustment.Split(x.Difference, x.Quantity, x.WarehouseId, available);
                foreach (var (warehouse, amount) in parts)
                {
                    adjustments.Add((x.LineId, x.ItemId, warehouse, amount));
                    if (warehouse is int w) state[(x.ItemId, w)] = state[(x.ItemId, w)] with { Amount = state[(x.ItemId, w)].Amount + amount };
                }
                var sold = parts.Where(p => p.WarehouseId is null).Sum(p => p.Amount);
                notes.Add($"فاکتور خرید رسید {x.DocNo} ({PersianDate.ToPersian(x.DocDate)}) بعد از بسته شدن ماهش ثبت یا اصلاح شده است: اختلاف " +
                          $"{x.Difference:#,0} ریال؛ {x.Difference - sold:#,0} روی موجودی و {sold:#,0} روی بهای تمام‌شده کالای خارج‌شده.");
            }
        }
        // برگشت از همان رسیدها با بهای اصلاح‌شده خارج می‌شود
        var adjustedSources = outsideSources.Count == 0 ? [] : (await db.CostAdjustments.AsNoTracking()
                .Where(a => outsideSources.Contains(a.ReceiptLineId) && db.CostRuns.Any(r => r.Id == a.RunId && r.StartDate < period.StartDate))
                .Select(a => new { a.ReceiptLineId, a.Amount }).ToListAsync(ct))
            .Select(a => (a.ReceiptLineId, a.Amount)).Concat(adjustments.Select(a => (ReceiptLineId: a.LineId, a.Amount)))
            .GroupBy(a => a.ReceiptLineId).ToDictionary(g => g.Key, g => g.Sum(a => a.Amount));
        foreach (var l in await db.StockDocs.AsNoTracking().SelectMany(d => d.Lines).Where(l => adjustedSources.Keys.Contains(l.Id) && outsideSources.Contains(l.Id))
                     .Select(l => new { l.Id, l.Quantity }).ToListAsync(ct))
            sourceCosts[l.Id] = (sourceCosts.GetValueOrDefault(l.Id) ?? 0) + Math.Round(adjustedSources[l.Id] / l.Quantity, 4);

        void Warn(Line l, string problem) => warnings.Add(new CostWarningDto(PersianDate.ToPersian(l.Date), l.Type, l.DocId, l.DocNo, l.RowNo,
            itemTitles.GetValueOrDefault(l.ItemId, "?"), l.Quantity, problem));

        foreach (var l in lines)
        {
            var key = (l.ItemId, l.WarehouseId);
            var b = state.GetValueOrDefault(key) ?? Balance.Empty;
            decimal value;
            (decimal Labor, decimal Overhead) el = (0, 0);
            if (l.Type.IsReceipt())
            {
                value = l.Type switch
                {
                    StockDocType.Opening => TradeMath.Rial((l.EnteredPrice ?? 0) * l.Quantity),
                    StockDocType.PurchaseReceipt when invoiced.TryGetValue(l.Id, out var inv) => inv,
                    StockDocType.PurchaseReceipt => Missing(l, "فاکتور خرید ندارد؛ بها صفر حساب شد."),
                    StockDocType.TransferReceipt => TransferValue(l),
                    StockDocType.ProductionReceipt => ProductionValue(l),
                    // اضافی انبارگردانی: فی واردشده، وگرنه میانگین همان لحظه انبار
                    StockDocType.CountSurplus => l.EnteredPrice is { } price ? TradeMath.Rial(price * l.Quantity)
                        : b.Qty > 0 ? TradeMath.Rial(b.Amount * l.Quantity / b.Qty)
                        : Missing(l, "اضافی انبارگردانی کالایی که در این انبار موجودی و میانگین ندارد؛ بها صفر حساب شد (در انبارگردانی فی بدهید)."),
                    _ => TradeMath.Rial(SourceUnit(l) * l.Quantity) // برگشت از فروش
                };
                el = l.Type switch
                {
                    StockDocType.ProductionReceipt => (productionValues[l.Id].Labor, productionValues[l.Id].Overhead),
                    StockDocType.TransferReceipt => SourceElements(TransferIssueLine(l), value),
                    StockDocType.SalesReturnReceipt => SourceElements(l.SourceLineId, value),
                    StockDocType.CountSurplus when l.EnteredPrice is null && b.Qty > 0 =>
                        (Math.Round(b.Labor * l.Quantity / b.Qty, 4), Math.Round(b.Overhead * l.Quantity / b.Qty, 4)),
                    _ => (0, 0)
                };
                if (l.Type == StockDocType.Opening && value == 0) Warn(l, "فی موجودی اول دوره صفر است.");
                state[key] = new Balance(b.Qty + l.Quantity, b.Amount + value, b.Labor + el.Labor, b.Overhead + el.Overhead);
            }
            else
            {
                if (l.Quantity > b.Qty)
                    throw new DomainException($"موجودی کالای ردیف {l.RowNo} سند {l.Type.Title()} در {PersianDate.ToPersian(l.Date)} کافی نیست " +
                                              "(داده ناسازگار؛ سندهای این کالا را بررسی کنید).");
                value = l.Quantity == b.Qty ? b.Amount
                    : l.Type == StockDocType.PurchaseReturnIssue ? TradeMath.Rial(SourceUnit(l) * l.Quantity)
                    : TradeMath.Rial(b.Amount * l.Quantity / b.Qty);
                // عنصرها به نسبت مقدار خارج‌شده (آخرین خروج باقی را می‌برد)
                el = l.Quantity == b.Qty ? (b.Labor, b.Overhead)
                    : (Math.Round(b.Labor * l.Quantity / b.Qty, 4), Math.Round(b.Overhead * l.Quantity / b.Qty, 4));
                state[key] = new Balance(b.Qty - l.Quantity, b.Amount - value, b.Labor - el.Labor, b.Overhead - el.Overhead);
                if (l.Type == StockDocType.ProductionIssue && l.SourceId is long report)
                {
                    materials[report] = materials.GetValueOrDefault(report) + value;
                    var c = consumed.GetValueOrDefault(report);
                    consumed[report] = (c.Labor + el.Labor, c.Overhead + el.Overhead);
                }
            }
            costs[l.Id] = (Math.Round(value / l.Quantity, 4), value);
            elements[l.Id] = el;
        }

        await using var tx = await uow.BeginAsync(ct);
        var run = existing ?? new CostRun(period.Id, period.StartDate, period.EndDate);
        run.Done(user.UserId, clock.GetUtcNow().UtcDateTime);
        if (existing is null) db.Add(run);
        await db.SaveChangesAsync(ct);

        await db.CostBalances.Where(b => b.RunId == run.Id).ExecuteDeleteAsync(ct);
        await db.CostAdjustments.Where(a => a.RunId == run.Id).ExecuteDeleteAsync(ct);
        foreach (var a in adjustments) db.Add(new CostAdjustment(run.Id, a.LineId, a.ItemId, a.WarehouseId, a.Amount));
        foreach (var ((itemId, warehouseId), s) in state.Where(s => s.Value.Qty != 0 || s.Value.Amount != 0))
            db.Add(new CostBalance(run.Id, itemId, warehouseId, s.Qty, s.Amount, s.Labor, s.Overhead));
        await db.SaveChangesAsync(ct);
        await db.WriteCostsAsync(costs.Select(c =>
            (c.Key, c.Value.Unit, c.Value.Amount, elements.GetValueOrDefault(c.Key).Labor, elements.GetValueOrDefault(c.Key).Overhead)).ToList(), ct);
        await db.MarkStaleAfterAsync(period.EndDate, ct);

        var request = await PostingRequestAsync(run, period, lines, costs, laborTotal, overheadTotal,
            adjustments.Where(a => a.WarehouseId is null).GroupBy(a => a.ItemId).Select(g => (g.Key, g.Sum(a => a.Amount))).ToList(), ct);
        PostedVoucher? voucher = null;
        if (request.Lines.Count > 0) voucher = await posting.PostAsync(request, ct);
        else await posting.UnpostAsync(CostRun.Module, CostRun.DocType, run.Id, ct);
        await tx.CommitAsync(ct);

        return new CostRunResultDto(run.Id, lines.Count, lines.Where(l => !l.Type.IsReceipt()).Sum(l => costs[l.Id].Amount),
            lines.Where(l => l.Type.IsReceipt()).Sum(l => costs[l.Id].Amount), voucher?.VoucherId, voucher?.TempNo, warnings, period.Title, notes);

        decimal ProductionValue(Line l)
        {
            if (!productionValues.ContainsKey(l.Id)) SplitProduction(l);
            return productionValues[l.Id].Value;
        }

        // تقسیم بهای گزارش بین ردیف‌های رسید: هر واحد ضایعات = مواد هر واحد محصول (نوع «فقط مواد») یا بهای کامل هر واحد
        // (نوع «مواد + دستمزد و سربار»)؛ باقی روی محصول. اگر ارزش ضایعات از کل بیشتر شود به نسبت کم می‌شود.
        void SplitProduction(Line first)
        {
            var docLines = lines.Where(x => x.DocId == first.DocId).OrderBy(x => x.RowNo).ToList();
            if (first.SourceId is not long report || !absorbed.Reports.TryGetValue(report, out var a))
            {
                foreach (var x in docLines)
                {
                    productionValues[x.Id] = (0, 0, 0);
                    Warn(x, "گزارش تولید این رسید پیدا نشد؛ بها صفر حساب شد.");
                }
                return;
            }
            var material = materials.GetValueOrDefault(report);
            var total = material + a.Labor + a.Overhead;
            laborTotal += a.Labor;
            overheadTotal += a.Overhead;
            // عنصرهای بها: دستمزد و سربار همین گزارش + آنچه نیم‌ساخته‌های مصرفی با خود آورده‌اند (سند فقط جذب همین گزارش را می‌گیرد)
            var carried = consumed.GetValueOrDefault(report);
            var (eLabor, eOverhead) = (a.Labor + carried.Labor, a.Overhead + carried.Overhead);
            var product = docLines.FirstOrDefault(x => x.ItemId == a.ProductId) ?? docLines[0];
            var fullByItem = a.Scraps.GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.First().FullCost);
            var scraps = docLines.Where(x => x != product).Select(x =>
            {
                var full = fullByItem.GetValueOrDefault(x.ItemId);
                var unit = a.Quantity > 0 ? (full ? total : material) / a.Quantity : 0;
                return (Line: x, Full: full, Value: TradeMath.Rial(unit * x.Quantity));
            }).ToList();
            var scrapSum = scraps.Sum(s => s.Value);
            if (scrapSum > total && scrapSum > 0)
            {
                scraps = scraps.Select(s => s with { Value = TradeMath.Rial(s.Value * total / scrapSum) }).ToList();
                notes.Add($"ارزش تقریبی ضایعات رسید تولید {first.DocNo} از بهای کل گزارش بیشتر بود و به نسبت کم شد.");
            }
            decimal restLabor = eLabor, restOverhead = eOverhead;
            foreach (var s in scraps)
            {
                var labor = s.Full && total > 0 ? Math.Min(TradeMath.Rial(s.Value * eLabor / total), restLabor) : 0;
                var overhead = s.Full && total > 0 ? Math.Min(TradeMath.Rial(s.Value * eOverhead / total), restOverhead) : 0;
                (restLabor, restOverhead) = (restLabor - labor, restOverhead - overhead);
                productionValues[s.Line.Id] = (s.Value, labor, overhead);
            }
            productionValues[product.Id] = (total - scraps.Sum(s => s.Value), restLabor, restOverhead);
            if (material == 0) Warn(product, "گزارش تولید حواله مصرف با بها ندارد؛ بهای مواد صفر است.");
        }

        decimal Missing(Line l, string problem)
        {
            Warn(l, problem);
            return 0;
        }

        decimal TransferValue(Line l) =>
            TransferIssueLine(l) is long issueLine && costs.TryGetValue(issueLine, out var c)
                ? c.Amount
                : Missing(l, "حواله انتقال این ردیف پیدا نشد؛ بها صفر حساب شد.");

        long? TransferIssueLine(Line l) =>
            l.SourceId is long issue && transferIssues.TryGetValue((issue, l.RowNo), out var issueLine) ? issueLine : null;

        // عنصرهای ردیف مبدأ (حواله انتقال یا فروش همین اجرا) به نسبت مبلغ؛ مبدأ ماه قبل = همه مواد
        (decimal, decimal) SourceElements(long? sourceLine, decimal value)
        {
            if (sourceLine is not long s || !elements.TryGetValue(s, out var e) || !costs.TryGetValue(s, out var c) || c.Amount == 0) return (0, 0);
            var ratio = Math.Min(1, value / c.Amount);
            return (Math.Round(e.Labor * ratio, 4), Math.Round(e.Overhead * ratio, 4));
        }

        decimal SourceUnit(Line l)
        {
            if (l.SourceLineId is not long s) return 0;
            if (costs.TryGetValue(s, out var c)) return c.Unit;
            if (sourceCosts.GetValueOrDefault(s) is { } unit) return unit;
            Missing(l, "بهای ردیف مبدأ برگشت محاسبه نشده است؛ بها صفر حساب شد.");
            return 0;
        }
    }

    /// <summary>
    /// ترتیب داخل یک روز: رسیدهای مستقل، حواله انتقال (میانگین مبدأ)، رسید انتقال (همان بها، پیش از خروج‌های مقصد)،
    /// تولید (هر گزارش: حواله‌های مصرف، بعد رسید محصول)، بقیه حواله‌ها، برگشت از فروش، اختلاف انبارگردانی (موجودی پایان روز).
    /// </summary>
    private static int Phase(StockDocType type) => type switch
    {
        StockDocType.Opening or StockDocType.PurchaseReceipt => 0,
        StockDocType.TransferIssue => 1,
        StockDocType.TransferReceipt => 2,
        StockDocType.ProductionIssue or StockDocType.ProductionReceipt => 3,
        StockDocType.SalesReturnReceipt => 5,
        StockDocType.CountSurplus or StockDocType.CountShortage => 6,
        _ => 4
    };

    private async Task<PostingRequest> PostingRequestAsync(CostRun run, FiscalPeriodRef period, List<Line> lines,
        Dictionary<long, (decimal Unit, decimal Amount)> costs, decimal laborAbsorbed, decimal overheadAbsorbed,
        List<(int ItemId, decimal Amount)> lateSold, CancellationToken ct)
    {
        var itemIds = lines.Select(l => l.ItemId).Concat(lateSold.Select(a => a.ItemId)).Distinct().ToList();
        var accounts = await db.Items.Where(i => itemIds.Contains(i.Id))
            .Join(db.ItemGroups, i => i.GroupId, g => g.Id, (i, g) => new { i.Id, i.Title, i.CategoryId, g.CostAccountId })
            .Select(x => new
            {
                x.Id, x.Title, x.CostAccountId, x.CategoryId,
                // معین موجودی از نوع کالا (تصمیم مالک)
                PurchaseAccountId = db.ItemCategories.Where(c => c.Id == x.CategoryId).Select(c => c.InventoryAccountId).FirstOrDefault()
            })
            .ToDictionaryAsync(x => x.Id, ct);

        var sums = new Dictionary<(string Key, int? Account, int? Factor, int? Center), decimal>();
        void Add(string key, int? account, int? factor, int? center, decimal amount)
        {
            if (amount == 0) return;
            sums[(key, account, factor, center)] = sums.GetValueOrDefault((key, account, factor, center)) + amount;
        }

        foreach (var l in lines)
        {
            var amount = costs[l.Id].Amount;
            var a = accounts[l.ItemId];
            if (a.CategoryId == ItemCategory.FixedAsset) continue; // بهای دارایی در معین دارایی است، نه موجودی
            var inventory = a.PurchaseAccountId ?? throw new DomainException($"نوع کالای «{a.Title}» معین موجودی ندارد.");
            switch (l.Type)
            {
                case StockDocType.SalesIssue:
                    Add("cogs", a.CostAccountId ?? throw new DomainException($"گروه کالای «{a.Title}» معین بهای تمام‌شده ندارد."), null, null, amount);
                    Add("inventory_out", inventory, null, null, amount);
                    break;
                case StockDocType.Consumption:
                    Add("consumption", null, l.FactorId, l.CenterId, amount);
                    Add("inventory_out", inventory, null, null, amount);
                    break;
                case StockDocType.ProductionIssue:
                    // الگوی مالک: مواد اولیه از راه هزینه 8001 و بازیافت 7601؛ نیم‌ساخته مستقیم به محصول
                    Add("production_out", inventory, null, null, amount);
                    if (a.CategoryId != ItemCategory.SemiFinished)
                    {
                        Add("production_material", null, null, null, amount);
                        Add("material_absorbed", null, null, null, amount);
                    }
                    break;
                case StockDocType.ProductionReceipt:
                    Add("production_in", inventory, null, null, amount);
                    break;
                case StockDocType.CountShortage:
                    Add("count_shortage", null, null, null, amount);
                    Add("count_out", inventory, null, null, amount);
                    break;
                case StockDocType.CountSurplus:
                    Add("count_in", inventory, null, null, amount);
                    Add("count_surplus", null, null, null, amount);
                    break;
                case StockDocType.SalesReturnReceipt:
                    Add("inventory_in", inventory, null, null, amount);
                    Add("cogs_return", a.CostAccountId ?? throw new DomainException($"گروه کالای «{a.Title}» معین بهای تمام‌شده ندارد."), null, null, amount);
                    break;
            }
        }

        // سهم کالای خارج‌شده از اختلاف فاکتورهای دیررس (فاکتور همه مبلغ را روی موجودی برده است)
        foreach (var (itemId, amount) in lateSold)
        {
            var a = accounts[itemId];
            if (a.CategoryId == ItemCategory.FixedAsset) continue;
            var inventory = a.PurchaseAccountId ?? throw new DomainException($"نوع کالای «{a.Title}» معین موجودی ندارد.");
            var cogs = a.CostAccountId ?? throw new DomainException($"گروه کالای «{a.Title}» معین بهای تمام‌شده ندارد.");
            Add(amount > 0 ? "cogs" : "cogs_return", cogs, null, null, Math.Abs(amount));
            Add(amount > 0 ? "inventory_out" : "inventory_in", inventory, null, null, Math.Abs(amount));
        }

        Add("labor_absorbed", null, null, null, laborAbsorbed);
        Add("overhead_absorbed", null, null, null, overheadAbsorbed);

        var postingLines = sums.Select(s => new PostingLine(s.Key.Key, s.Value,
                s.Key.Key == "consumption"
                    ? s.Key.Center is int c
                        ? [new PostingDetail(PostingDetailKind.CostFactor, s.Key.Factor!.Value), new PostingDetail(PostingDetailKind.CostCenter, c)]
                        : [new PostingDetail(PostingDetailKind.CostFactor, s.Key.Factor!.Value)]
                    : [],
                // شرح ردیف‌ها مثل نمونه سند مالک، با نام ماه
                (s.Key.Key switch
                {
                    "cogs" => "قیمت تمام‌شده کالای فروش‌رفته",
                    "consumption" => "مصرف کالا",
                    "inventory_in" => "برگشت کالا از فروش",
                    "cogs_return" => "برگشت بهای تمام‌شده فروش",
                    "production_in" => "محصول تولیدشده و ضایعات",
                    "production_out" => "بابت قیمت حواله‌های تولید",
                    "production_material" => "مواد مصرفی تولید",
                    "material_absorbed" => "بازیافت هزینه مواد",
                    "labor_absorbed" => "بازیافت هزینه دستمزد",
                    "overhead_absorbed" => "بازیافت هزینه سربار",
                    "count_shortage" or "count_out" => "کسری انبارگردانی",
                    "count_surplus" or "count_in" => "اضافی انبارگردانی",
                    _ => "خروج کالا از انبار"
                }) + $" ماه {period.Title}",
                AccountId: s.Key.Account))
            .ToList();

        return new PostingRequest(CostRun.Module, CostRun.DocType, run.Id, period.EndDate,
            $"بهای تمام‌شده انبار {period.Title} ({PersianDate.ToPersian(period.StartDate)} تا {PersianDate.ToPersian(period.EndDate)})",
            postingLines);
    }
}

/// <summary>مانده لحظه‌ای کالا × انبار در محاسبه بها: مقدار، مبلغ و سهم دستمزد و سربار در مبلغ.</summary>
internal sealed record Balance(decimal Qty, decimal Amount, decimal Labor, decimal Overhead)
{
    public static readonly Balance Empty = new(0, 0, 0, 0);
}
