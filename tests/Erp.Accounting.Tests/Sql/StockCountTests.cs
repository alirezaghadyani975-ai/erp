using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Vouchers;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.SharedKernel.Domain;
using Microsoft.Data.SqlClient;

namespace Erp.Accounting.Tests.Sql;

/// <summary>انبارگردانی (سال ۱۴۰۰): سه شمارش، ثبت اختلاف با سند انبار، بها و سند ماه، قفل سندهای پیش از شمارش و باز کردن دوباره.</summary>
[Collection(SqlCollection.Name)]
public class StockCountTests(SqlFixture db)
{
    [Theory]
    [InlineData(5, null, null, 5, false)]
    [InlineData(5, 5, null, 5, false)]
    [InlineData(5, 6, null, null, true)]
    [InlineData(5, 6, 7, 7, false)]
    [InlineData(null, null, null, null, false)]
    public void Final_count_needs_a_third_only_when_two_differ(int? first, int? second, int? third, int? final, bool recount)
    {
        Assert.Equal(final, StockCountLine.FinalOf(first, second, third));
        Assert.Equal(recount, StockCountLine.NeedsRecountOf(first, second, third));
    }

    [Fact]
    public async Task Closing_posts_differences_and_reopening_takes_them_back()
    {
        if (!db.Enabled) return;
        var year = await db.Run<FiscalYearService, short>(s => s.CreateAsync(1400, 1, default));
        var month = (await db.Run<StockCostingService, List<CostPeriodDto>>(s => s.PeriodsAsync(year, default)))[0].PeriodId;
        var group = (await db.Run<ItemGroupService, List<ItemGroupDto>>(s => s.GetAllAsync(false, default))).Single(g => g.Title == "کالای بازرگانی").Id;
        var unit = (await db.Run<ItemService, List<ItemUnitDto>>(s => s.GetUnitsAsync(default)))[0].Id;
        Task<int> Item(string title) => db.Run<ItemService, int>(s => s.CreateAsync(new SaveItemRequest(null, title, group, unit, CategoryId: 5), default));
        var (a, b, c, d) = (await Item("شمارش الف"), await Item("شمارش ب"), await Item("شمارش پ"), await Item("شمارش ت"));
        var warehouse = await db.Run<WarehouseService, int>(s => s.CreateAsync(new SaveWarehouseRequest("CNT", "انبار شمارش"), default));
        Task<long> Stock(StockDocType type, string date, params StockLineRequest[] lines) =>
            db.Run<StockDocService, long>(s => s.CreateAsync(new SaveStockDocRequest(type, date, warehouse, null, null, [.. lines]), default));
        async Task<Dictionary<int, decimal>> Balances() => (await db.Run<StockReportService, List<StockBalanceDto>>(s => s.BalancesAsync(warehouse, null, null, true, default)))
            .ToDictionary(x => x.ItemId, x => x.Quantity);
        var opening = await Stock(StockDocType.Opening, "1400/01/01", new StockLineRequest(a, 10, EnteredPrice: 100), new StockLineRequest(b, 5, EnteredPrice: 200), new StockLineRequest(c, 3, EnteredPrice: 50));

        var candidates = await db.Run<StockCountService, List<StockCountLineDto>>(s => s.CandidatesAsync(warehouse, "1400/01/20", group, true, default));
        Assert.Equal([10m, 5m, 3m], candidates.Select(x => x.Book));

        SaveStockCountRequest Count(decimal? thirdOfB) => new("1400/01/20", warehouse, "شمارش آزمون",
            [new(a, 8), new(b, 5, 6, thirdOfB), new(c, null), new(d, 2, SurplusPrice: 70)]);
        var count = await db.Run<StockCountService, long>(s => s.SaveAsync(null, Count(null), default));
        var differ = await Assert.ThrowsAsync<DomainException>(() => db.Run<StockCountService, StockCountResultDto>(s => s.CloseAsync(count, default)));
        Assert.Contains("شمارش سوم", differ.Message);
        await db.Run<StockCountService, long>(s => s.SaveAsync(count, Count(6), default));
        Assert.Equal(10m, (await Balances())[a]); // تا بستن اثری ندارد

        Assert.Equal(new StockCountResultDto(2, 1), await db.Run<StockCountService, StockCountResultDto>(s => s.CloseAsync(count, default)));
        var after = await Balances();
        Assert.Equal((8m, 6m, 3m, 2m), (after[a], after[b], after[c], after[d]));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<StockCountService, long>(s => s.SaveAsync(count, Count(6), default)));

        // سند پیش از شمارش: کالای شمرده‌شده ممنوع، شمرده‌نشده آزاد، بعد از شمارش آزاد
        var surplusDocs = await db.Run<StockDocService, List<StockDocListItemDto>>(s => s.ListAsync(true, StockDocType.CountSurplus, null, null, null, default));
        var surplus = Assert.Single(surplusDocs);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<StockDocService>(s => s.DeleteAsync(surplus.Id, default)));
        var other = await db.Run<WarehouseService, int>(s => s.CreateAsync(new SaveWarehouseRequest("CNT2", "انبار شمارش ۲"), default));
        Task<long> Move(string date, int item) => db.Run<StockTransferService, long>(s => s.CreateAsync(new SaveStockTransferRequest(date, warehouse, other, null, [new(item, 1)]), default));
        var locked = await Assert.ThrowsAsync<DomainException>(() => Move("1400/01/10", a));
        Assert.Contains("انبارگردانی", locked.Message);
        long[] moves = [await Move("1400/01/10", c), await Move("1400/01/25", a)];
        await using (var sql = new SqlConnection(SqlFixture.ConnectionString))
        {
            await sql.OpenAsync();
            await using var cmd = new SqlCommand($"UPDATE l SET Quantity = 11 FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId WHERE d.DocType = 1 AND d.WarehouseId = {warehouse} AND l.ItemId = {a}", sql);
            Assert.Equal(50346, (await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync())).Number);
        }

        // بها: کسری با میانگین (۲ × ۱۰۰)، اضافی با میانگین (۱ × ۲۰۰) و فی واردشده (۲ × ۷۰)؛ هر دو در معین ۶۴۰۷
        var run = (await db.Run<StockCostingService, List<CostRunResultDto>>(s => s.RunUpToAsync(month, default)))[^1];
        Assert.DoesNotContain(run.Warnings, w => w.Type.IsCount());
        var voucher = await db.Run<VoucherService, VoucherDto>(s => s.GetAsync(run.VoucherId!.Value, default));
        var net = voucher.Lines.Where(l => l.AccountCode == "6407").ToList();
        Assert.Equal((200m, 340m), (net.Sum(l => l.Debit), net.Sum(l => l.Credit)));
        var dto = await db.Run<StockCountService, StockCountDto>(s => s.GetAsync(count, default));
        Assert.Equal([-200m, 200m, null, 140m], dto.Lines.Select(l => l.Amount));
        Assert.Equal(10m, dto.Lines[0].Book);

        await db.Run<StockCountService>(s => s.ReopenAsync(count, default));
        Assert.Equal(9m, (await Balances())[a]);
        Assert.Equal(CostRunStatus.Stale, (await db.Run<StockCostingService, List<CostPeriodDto>>(s => s.PeriodsAsync(year, default)))[0].Status);
        await db.Run<StockCountService>(s => s.DeleteAsync(count, default));
        // سندهای این سال نمانند: محاسبه بهای تست‌های دیگر از اولین ماه دارای سند شروع می‌شود
        foreach (var id in moves.Reverse()) await db.Run<StockTransferService>(s => s.DeleteAsync(id, default));
        await db.Run<StockDocService>(s => s.DeleteAsync(opening, default));
        await db.Run<StockCostingService, List<CostRunResultDto>>(s => s.RunUpToAsync(month, default));
    }
}
