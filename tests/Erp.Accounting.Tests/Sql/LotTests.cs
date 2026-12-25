using Erp.Accounting.Application.FiscalYears;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Production.Application;
using Erp.Production.Domain;
using Erp.Sales.Application;
using Erp.Sales.Domain;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.Data.SqlClient;

namespace Erp.Accounting.Tests.Sql;

/// <summary>سری ساخت و تاریخ انقضا (سال ۱۴۱۹).</summary>
[Collection(SqlCollection.Name)]
public class LotTests(SqlFixture db)
{
    private static int _code;

    private async Task<int> Item(string title, byte category = 5, ItemLotRequest? lots = null)
    {
        if ((await db.Run<FiscalYearService, List<FiscalYearDto>>(x => x.GetAllAsync(default))).All(y => y.Title != "1419")) await db.Run<FiscalYearService, short>(x => x.CreateAsync(1419, 1, default));
        var group = (await db.Run<ItemGroupService, List<ItemGroupDto>>(x => x.GetAllAsync(false, default))).Single(g => g.Title == "کالای بازرگانی").Id;
        var unit = (await db.Run<ItemService, List<ItemUnitDto>>(x => x.GetUnitsAsync(default)))[0].Id;
        return await db.Run<ItemService, int>(x => x.CreateAsync(new SaveItemRequest(null, title, group, unit, CategoryId: category, Lots: lots), default));
    }

    private async Task<int> Person(string name, string role)
    {
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        return await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest { Kind = PersonKind.Natural, FirstName = "سری", LastName = name, RoleIds = [roles.Single(r => r.Code == role).Id] }, default));
    }

    private Task<int> Warehouse() => db.Run<WarehouseService, int>(s => s.CreateAsync(new SaveWarehouseRequest($"LOT{++_code}", $"انبار سری {_code}"), default));

    private Task<long> Stock(StockDocType type, int warehouse, int? party, string date, params StockLineRequest[] lines) =>
        db.Run<StockDocService, long>(s => s.CreateAsync(new SaveStockDocRequest(type, date, warehouse, party, null, [.. lines]), default));

    private Task<StockDocDto> Doc(long id) => db.Run<StockDocService, StockDocDto>(s => s.GetAsync(id, default));

    private static string Text(StockDocDto d) => string.Join(" ", d.Lines.SelectMany(l => l.Lots).Select(l => $"{l.LotNo}:{l.Quantity:0.##}"));

    private static async Task<DomainException> Fails(Func<Task> action) => await Assert.ThrowsAnyAsync<DomainException>(action);

    [Fact]
    public async Task Lots_are_created_on_receipt_and_leave_by_nearest_expiry()
    {
        if (!db.Enabled) return;
        var item = await Item("شیر سری‌دار", lots: new(LotTracking.LotExpiry, 10));
        var (supplier, customer, warehouse, other) = (await Person("فروشنده", "supplier"), await Person("خریدار", "customer"), await Warehouse(), await Warehouse());

        // ورود: شماره و انقضا اجباری؛ انقضا از تاریخ تولید و عمر مفید
        Assert.Contains("شماره سری", (await Fails(() => Stock(StockDocType.PurchaseReceipt, warehouse, supplier, "1419/02/01", new StockLineRequest(item, 10)))).Message);
        Assert.Contains("انقضا", (await Fails(() => Stock(StockDocType.PurchaseReceipt, warehouse, supplier, "1419/02/01", new StockLineRequest(item, 10, Lots: [new("A1")])))).Message);
        Assert.Contains("جمع سری‌ها", (await Fails(() => Stock(StockDocType.PurchaseReceipt, warehouse, supplier, "1419/02/01", new StockLineRequest(item, 10, Lots: [new("A1", 9, "1419/02/01")])))).Message);
        var receipt = await Stock(StockDocType.PurchaseReceipt, warehouse, supplier, "1419/02/01",
            new StockLineRequest(item, 30, Lots: [new("B2", 10, ExpiryDate: "1419/02/20"), new("A1", 20, "1419/02/01")]));
        var lots = (await Doc(receipt)).Lines[0].Lots;
        Assert.Equal(["1419/02/11", "1419/02/20"], lots.Select(l => l.ExpiryDate));
        Assert.Contains("قبلاً", (await Fails(() => Stock(StockDocType.PurchaseReceipt, warehouse, supplier, "1419/02/02", new StockLineRequest(item, 1, Lots: [new("a1", 1, ExpiryDate: "1419/03/01")])))).Message);

        // خروج خودکار: اول A1 که زودتر منقضی می‌شود
        var issue = await Stock(StockDocType.SalesIssue, warehouse, customer, "1419/02/05", new StockLineRequest(item, 25));
        Assert.Equal("A1:20 B2:5", Text(await Doc(issue)));
        // با تاریخ قدیمی‌تر هم سری خرج‌شده دوباره برداشته نمی‌شود
        Assert.Contains("قابل برداشت", (await Fails(() => Stock(StockDocType.SalesIssue, warehouse, customer, "1419/02/03", new StockLineRequest(item, 5, Lots: [new("A1")])))).Message);
        // رسیدی که سری‌اش خارج شده کم نمی‌شود، حتی اگر جمع کالا منفی نشود
        var more = await Stock(StockDocType.PurchaseReceipt, warehouse, supplier, "1419/02/01", new StockLineRequest(item, 100, Lots: [new("C3", ExpiryDate: "1419/04/01")]));
        Assert.Contains("از این سری خارج شده", (await Fails(() => db.Run<StockDocService>(s => s.DeleteAsync(receipt, default)))).Message);

        // اصلاح حواله با سری دلخواه؛ سری منقضی بدون مجوز فروخته نمی‌شود
        SaveStockDocRequest Sale(string date, params LotInput[] use) => new(StockDocType.SalesIssue, date, warehouse, customer, null, [new StockLineRequest(item, 25, Lots: [.. use])]);
        await db.Run<StockDocService>(s => s.UpdateAsync(issue, Sale("1419/02/05", new LotInput("C3")), default));
        Assert.Equal("C3:25", Text(await Doc(issue)));
        using (TestAccess.As(new Restricted(5, InventoryPermissions.IssueView, InventoryPermissions.IssueCreate)))
            Assert.Contains("منقضی", (await Fails(() => Stock(StockDocType.SalesIssue, warehouse, customer, "1419/02/15", new StockLineRequest(item, 1, Lots: [new("A1")])))).Message);

        // انتقال همان سری‌ها را به مقصد می‌برد
        var transfer = await db.Run<StockTransferService, long>(s => s.CreateAsync(new SaveStockTransferRequest("1419/02/06", warehouse, other, null, [new(item, 22)]), default));
        var moved = await db.Run<StockTransferService, StockTransferDto>(s => s.GetAsync(transfer, default));
        Assert.Equal("A1:20 B2:2", string.Join(" ", moved.Lines[0].Lots.Select(l => $"{l.LotNo}:{l.Quantity:0.##}")));
        Assert.Equal("A1:20 B2:2", Text(await Doc(moved.ReceiptId)));

        // قرنطینه و مسدود: فروش ممنوع، مصرف و انتقال آزاد؛ «قابل فروش» کم می‌شود
        var b2 = (await db.Run<LotService, List<LotDto>>(s => s.ListAsync("B2", LotFilter.InStock, item, null, default))).Single();
        Assert.Equal(10m, b2.Quantity);
        await db.Run<LotService>(s => s.UpdateAsync(b2.Id, new SaveLotRequest("B2", null, "1419/02/20", LotStatus.Blocked, "نمونه مشکوک"), default));
        Assert.Contains("مسدود", (await Fails(() => Stock(StockDocType.SalesIssue, warehouse, customer, "1419/02/07", new StockLineRequest(item, 1, Lots: [new("B2")])))).Message);
        var balance = (await db.Run<StockReportService, List<StockBalanceDto>>(s => s.BalancesAsync(warehouse, null, null, false, default))).Single(b => b.ItemId == item);
        Assert.Equal((83m, 8m, 75m), (balance.Quantity, balance.Held, balance.Available));
        var options = (await db.Run<LotService, Dictionary<int, List<LotOptionDto>>>(s => s.OptionsAsync([item], warehouse, "1419/02/07", null, default)))[item];
        Assert.Equal([("B2", 8m), ("C3", 75m)], options.Select(o => (o.LotNo, o.Available)));

        // گزارش و پاک شدن سری بی‌گردش
        var report = await db.Run<InventoryReportService, Erp.SharedKernel.Reports.ReportTable>(s => s.RunAsync("lots", new InventoryReportFilter(null, "1419/02/15", other), default));
        Assert.Contains(report.Rows, r => (decimal)r.Cells["held"]! == 22m);
        await db.Run<StockTransferService>(s => s.DeleteAsync(transfer, default));
        await db.Run<StockDocService>(s => s.DeleteAsync(issue, default));
        await db.Run<StockDocService>(s => s.DeleteAsync(more, default));
        Assert.Empty(await db.Run<LotService, List<LotDto>>(s => s.ListAsync("C3", LotFilter.All, item, null, default)));

        await using var sql = new SqlConnection(SqlFixture.ConnectionString);
        await sql.OpenAsync();
        async Task<int> Error(string text) { await using var cmd = new SqlCommand(text, sql); return (await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync())).Number; }
        Assert.Equal(50541, await Error($"UPDATE k SET Quantity = 25 FROM inv.StockLineLots k JOIN inv.Lots o ON o.Id = k.LotId WHERE o.ItemId = {item} AND o.LotNo = N'A1'"));
        await db.Run<StockDocService>(s => s.DeleteAsync(receipt, default));
    }

    [Fact]
    public async Task Tracking_starts_with_a_legacy_lot_and_counts_go_lot_by_lot()
    {
        if (!db.Enabled) return;
        var item = await Item("چسب بی‌سری");
        var (supplier, warehouse) = (await Person("فروشنده دوم", "supplier"), await Warehouse());
        var old = await Stock(StockDocType.PurchaseReceipt, warehouse, supplier, "1419/02/01", new StockLineRequest(item, 10));

        async Task Track(LotTracking tracking)
        {
            var i = await db.Run<ItemService, ItemDto>(s => s.GetAsync(item, default));
            await db.Run<ItemService>(s => s.UpdateAsync(item, new SaveItemRequest(i.Code, i.Title, i.GroupId, i.UnitId, CategoryId: i.CategoryId, Lots: new(tracking, Quarantine: true)), default));
        }
        await Track(LotTracking.Lot);
        Assert.Equal("پیش از رهگیری:10", Text(await Doc(old)));
        await Track(LotTracking.None); // هنوز سری دیگری نیست
        Assert.Equal("", Text(await Doc(old)));
        await Track(LotTracking.Lot);

        await Stock(StockDocType.PurchaseReceipt, warehouse, supplier, "1419/02/02", new StockLineRequest(item, 5, Lots: [new("N1")]));
        Assert.Contains("خاموش نمی‌شود", (await Fails(() => Track(LotTracking.None))).Message);
        // سری رسید تازه در قرنطینه است و خودکار برداشته نمی‌شود
        Assert.Contains("قرنطینه", (await Fails(() => Stock(StockDocType.SalesIssue, warehouse, supplier, "1419/02/03", new StockLineRequest(item, 12)))).Message);

        var rows = await db.Run<StockCountService, List<StockCountLineDto>>(s => s.CandidatesAsync(warehouse, "1419/02/10", null, true, default));
        Assert.Equal([("پیش از رهگیری", 10m), ("N1", 5m)], rows.Select(r => (r.Lot!.LotNo, r.Book)));
        var request = new SaveStockCountRequest("1419/02/10", warehouse, null, [new(item, 9, Lot: rows[0].Lot!.ToInput()), new(item, 6, Lot: new("N1")), new(item, 2, SurplusPrice: 50, Lot: new("N9"))]);
        var count = await db.Run<StockCountService, long>(s => s.SaveAsync(null, request, default));
        Assert.Equal(new StockCountResultDto(2, 1), await db.Run<StockCountService, StockCountResultDto>(s => s.CloseAsync(count, default)));
        var stock = await db.Run<LotService, List<LotDto>>(s => s.ListAsync(null, LotFilter.InStock, item, null, default));
        Assert.Equal([("N1", 6m), ("N9", 2m), ("پیش از رهگیری", 9m)], stock.OrderBy(l => l.LotNo, StringComparer.Ordinal).Select(l => (l.LotNo, l.Quantity)));
        Assert.Equal([10m, 5m, 0m], (await db.Run<StockCountService, StockCountDto>(s => s.GetAsync(count, default))).Lines.Select(l => l.Book));
        await db.Run<StockCountService>(s => s.ReopenAsync(count, default));
        await db.Run<StockCountService>(s => s.DeleteAsync(count, default));
        Assert.Equal(2, (await db.Run<LotService, List<LotDto>>(s => s.ListAsync(null, LotFilter.All, item, null, default))).Count); // N9 پاک شد
    }

    [Fact]
    public async Task Production_links_lots_and_recall_finds_the_customers()
    {
        if (!db.Enabled) return;
        var material = await Item("پودر سری‌دار", 1, new(LotTracking.Lot));
        var product = await Item("قرص سری‌دار", 3, new(LotTracking.LotExpiry, 365));
        var (supplier, customer, warehouse) = (await Person("فروشنده سوم", "supplier"), await Person("داروخانه", "customer"), await Warehouse());
        await Stock(StockDocType.PurchaseReceipt, warehouse, supplier, "1419/02/01", new StockLineRequest(material, 100, Lots: [new("M1", 60), new("M2", 40)]));
        var bom = await db.Run<BomService, int>(x => x.CreateAsync(new SaveBomRequest("LOT-1", "فرمول سری", product, 10, warehouse, warehouse, null, null, true, true, null, [new BomMaterialInput(material, 7, null, 0, null, [])], [], []), default));
        SaveProductionReportRequest Report(decimal used, params ProductionLotsInput[] lots) => new("1419/02/05", bom, 100, warehouse, null, [new ProductionMaterialInput(material, warehouse, 70, used, null, null)], [], [], [], [.. lots]);
        var report = await db.Run<ProductionReportService, long>(x => x.CreateAsync(Report(70), default));
        var dto = await db.Run<ProductionReportService, ProductionReportDto>(x => x.GetAsync(report, default));
        Assert.Equal("M1:60 M2:10", string.Join(" ", dto.Lots.Single(l => !l.Output).Lots.Select(l => $"{l.LotNo}:{l.Quantity:0.##}")));
        var made = dto.Lots.Single(l => l.Output).Lots.Single();
        Assert.Equal(($"T{dto.DocNo:000000}", "1419/02/05", 100m), (made.LotNo, made.ProductionDate, made.Quantity));
        Assert.NotNull(made.ExpiryDate);
        // شماره سری دلخواه محصول و سری دلخواه ماده
        await db.Run<ProductionReportService>(x => x.UpdateAsync(report, Report(40, new(product, warehouse, true, [new("P-1")]), new(material, warehouse, false, [new("M2")])), default));
        dto = await db.Run<ProductionReportService, ProductionReportDto>(x => x.GetAsync(report, default));
        Assert.Equal(["M2", "P-1"], dto.Lots.OrderBy(l => l.Output).Select(l => l.Lots.Single().LotNo));

        // فروش، فاکتور و برگشت بخشی از یک سری
        var issue = await Stock(StockDocType.SalesIssue, warehouse, customer, "1419/02/10", new StockLineRequest(product, 30));
        var pending = (await db.Run<SalesInvoiceService, List<PendingStockLineDto>>(s => s.PendingIssuesAsync(customer, null, default))).Single();
        await db.Run<SalesInvoiceService, long>(s => s.CreateAsync(new SaveSalesInvoiceRequest("1419/02/10", customer, TaxInvoiceType.WithBuyer, SettlementMethod.Credit, null, null, null, [new SalesLineRequest(product, 30, 1000, IssueLineId: pending.LineId)]), default));
        var source = (await db.Run<StockDocService, List<ReturnSourceDto>>(s => s.ReturnSourcesAsync(StockDocType.SalesReturnReceipt, customer, null, default))).Single();
        Assert.Equal(("P-1", 30m), (source.Lots.Single().LotNo, source.Lots.Single().Quantity));
        Assert.Contains("برگشت", (await Fails(() => Stock(StockDocType.SalesReturnReceipt, warehouse, customer, "1419/02/12", new StockLineRequest(product, 4, source.LineId, Lots: [new("M2")])))).Message);
        var back = await Stock(StockDocType.SalesReturnReceipt, warehouse, customer, "1419/02/12", new StockLineRequest(product, 4, source.LineId));
        Assert.Equal("P-1:4", Text(await Doc(back)));

        // ردیابی از ماده تا مشتری
        var m2 = (await db.Run<LotService, List<LotDto>>(s => s.ListAsync("M2", LotFilter.All, material, null, default))).Single();
        var trace = await db.Run<LotService, LotTraceDto>(s => s.TraceAsync(m2.Id, default));
        Assert.Equal(("P-1", 100m, report), (trace.UsedIn.Single().LotNo, trace.UsedIn.Single().Quantity, trace.UsedIn.Single().ReportId));
        Assert.Equal((supplier, 40m), (trace.Suppliers.Single().PartyId, trace.Suppliers.Single().Quantity));
        Assert.Equal((customer, "P-1", 26m), (trace.Customers.Single().PartyId, trace.Customers.Single().LotNo, trace.Customers.Single().Quantity));
        var p1 = await db.Run<LotService, LotTraceDto>(s => s.TraceAsync(trace.UsedIn[0].LotId, default));
        Assert.Equal("M2", p1.MadeFrom.Single().LotNo);
        Assert.Equal(74m, p1.Moves[^1].Balance);
    }
}
