using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Vouchers;
using Erp.Assets.Application;
using Erp.Assets.Domain;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Costing.Application;
using Erp.Costing.Application.Centers;
using Erp.Costing.Application.Setup;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.Purchases.Application;
using Erp.Purchases.Domain;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;

namespace Erp.Accounting.Tests.Sql;

/// <summary>خرید دارایی ثابت (سال ۱۴۱۶): رسید انبار، فاکتور خرید با صدور خودکار کارت، تحویل با حواله، استهلاک و برگشت به فروشنده.</summary>
[Collection(SqlCollection.Name)]
public class AssetPurchaseTests(SqlFixture db)
{
    [Fact]
    public async Task Receipt_and_invoice_issue_cards_and_delivery_starts_depreciation()
    {
        if (!db.Enabled) return;
        var year = await db.Run<FiscalYearService, short>(s => s.CreateAsync(1416, 1, default));
        var type = (await db.Run<AssetGroupService, List<AssetGroupDto>>(s => s.GetAllAsync(false, default))).Single(g => g.Title == "رایانه و تجهیزات اداری");
        var group = (await db.Run<ItemGroupService, List<ItemGroupDto>>(s => s.GetAllAsync(false, default))).Single(g => g.Title == "دارایی‌های ثابت").Id;
        var unit = (await db.Run<ItemService, List<ItemUnitDto>>(s => s.GetUnitsAsync(default)))[0].Id;
        Task<int> Item(int? assetType) => db.Run<ItemService, int>(s => s.CreateAsync(new SaveItemRequest(null, "لپ‌تاپ اداری", group, unit, CategoryId: ItemCategory.FixedAsset, AssetTypeId: assetType), default));
        await Assert.ThrowsAsync<DomainException>(() => Item(null));
        var laptop = await Item(type.Id);
        var supplier = await db.Run<PersonService, int>(async s => await s.CreateAsync(new SavePersonRequest
        {
            Kind = PersonKind.Natural, FirstName = "فروشنده", LastName = "رایانه", RoleIds = [(await s.GetRoleTypesAsync(false, default)).Single(r => r.Code == RoleCodes.Supplier).Id]
        }, default));
        var types = await db.Run<CostSetupService, List<CostCenterTypeDto>>(s => s.GetCenterTypesAsync(true, default));
        var center = await db.Run<CostCenterService, int>(s => s.CreateAsync(new SaveCostCenterRequest { Title = "مرکز خرید دارایی", CenterTypeId = types.First(t => t.IsSystem).Id }, default));
        var warehouse = await db.Run<WarehouseService, int>(s => s.CreateAsync(new SaveWarehouseRequest("AST", "انبار دارایی"), default));
        Task<long> Stock(StockDocType t, string date, int? party, params StockLineRequest[] lines) =>
            db.Run<StockDocService, long>(s => s.CreateAsync(new SaveStockDocRequest(t, date, warehouse, party, null, [.. lines]), default));
        async Task<decimal> OnHand() => (await db.Run<StockReportService, List<StockBalanceDto>>(s => s.BalancesAsync(warehouse, null, null, true, default))).Single(b => b.ItemId == laptop).Quantity;

        await Assert.ThrowsAsync<DomainException>(() => Stock(StockDocType.PurchaseReceipt, "1416/01/05", supplier, new StockLineRequest(laptop, 1.5m)));
        await Assert.ThrowsAsync<DomainException>(() => Stock(StockDocType.SalesIssue, "1416/01/05", supplier, new StockLineRequest(laptop, 1)));
        await Assert.ThrowsAsync<DomainException>(() => Stock(StockDocType.Opening, "1416/01/01", null, new StockLineRequest(laptop, 1, EnteredPrice: 5)));
        var receipt = await Stock(StockDocType.PurchaseReceipt, "1416/01/05", supplier, new StockLineRequest(laptop, 3));
        var receiptLine = (await db.Run<StockDocService, StockDocDto>(s => s.GetAsync(receipt, default))).Lines[0].Id;

        SavePurchaseInvoiceRequest Invoice(decimal price, decimal discount = 0) => new("1416/01/10", supplier, PayableKind.Trade, "A-1", null, null, null,
            [new PurchaseLineRequest(laptop, 3, price, discount, ReceiptLineId: receiptLine)]);
        var invoice = await db.Run<PurchaseInvoiceService, long>(s => s.CreateAsync(Invoice(1000, 200), default)); // ۲۸۰۰ روی سه کارت
        Task<List<AssetCardDto>> Cards() => db.Run<AssetDeliveryService, List<AssetCardDto>>(s => s.OfInvoiceAsync(invoice, default));
        Task<AssetDto> Get(int id) => db.Run<AssetService, AssetDto>(s => s.GetAsync(id, default));
        var cards = await Cards();
        Assert.Equal(3, cards.Count);
        Assert.All(cards, c => Assert.Equal(AssetStatus.InStock, c.Status));
        Assert.Equal([933m, 933m, 934m], (await Task.WhenAll(cards.Select(c => Get(c.Id)))).Select(a => a.Cost));
        var voucher = (await db.Run<PurchaseInvoiceService, PurchaseInvoiceDto>(s => s.GetAsync(invoice, default))).Voucher!.VoucherId;
        Assert.Equal(2800m, (await db.Run<VoucherService, VoucherDto>(s => s.GetAsync(voucher, default))).Lines.Single(l => l.AccountCode == "1006").Debit);

        // اصلاح فاکتور بهای همان کارت‌ها را عوض می‌کند
        await db.Run<PurchaseInvoiceService>(s => s.UpdateAsync(invoice, Invoice(1200), default));
        Assert.Equal(cards.Select(c => c.Id), (await Cards()).Select(c => c.Id));
        Assert.Equal(1200m, (await Get(cards[0].Id)).Cost);
        Assert.Equal((36, DepreciationMethod.StraightLine, "انبار دارایی"), ((await Get(cards[0].Id)).LifeMonths!.Value, (await Get(cards[0].Id)).Method, (await Get(cards[0].Id)).StockWarehouse));

        // تحویل دو تا: حواله از انبار؛ پیش از فاکتور هم ممکن است
        var deliver = new DeliverAssetRequest("1416/01/07", center);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<AssetDeliveryService>(s => s.DeliverAsync([cards[0].Id], deliver with { CenterId = null }, default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<AssetDeliveryService>(s => s.DeliverAsync([cards[0].Id], deliver with { Date = "1416/01/03" }, default))); // پیش از رسید
        Assert.Equal(AssetStatus.InStock, (await Get(cards[0].Id)).Status);
        await db.Run<AssetDeliveryService>(s => s.DeliverAsync([cards[0].Id, cards[1].Id], deliver, default));
        Assert.Equal(1m, await OnHand());
        var delivered = await Get(cards[0].Id);
        Assert.Equal((AssetStatus.InUse, "1416/01/07"), (delivered.Status, delivered.ServiceDate));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseInvoiceService>(s => s.UpdateAsync(invoice, Invoice(1300), default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseInvoiceService>(s => s.DeleteAsync(invoice, default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<AssetService>(s => s.DeleteAsync(cards[0].Id, default)));

        // برگشت یکی به انبار و دوباره تحویل با روش دیگر
        await db.Run<AssetDeliveryService>(s => s.ReturnToStockAsync(cards[1].Id, default));
        Assert.Equal((2m, AssetStatus.InStock), (await OnHand(), (await Get(cards[1].Id)).Status));
        await db.Run<AssetDeliveryService>(s => s.DeliverAsync([cards[1].Id], new DeliverAssetRequest("1416/01/12", center, Method: DepreciationMethod.StraightLine, LifeMonths: 12), default));

        // برگشت از خرید: فقط کارت تحویل‌نشده
        var issue = await Stock(StockDocType.PurchaseReturnIssue, "1416/01/20", supplier, new StockLineRequest(laptop, 1, receiptLine));
        var issueLine = (await db.Run<StockDocService, StockDocDto>(s => s.GetAsync(issue, default))).Lines[0].Id;
        var invoiceLine = (await db.Run<PurchaseInvoiceService, PurchaseInvoiceDto>(s => s.GetAsync(invoice, default))).Lines[0].Id;
        var ret = await db.Run<PurchaseReturnService, long>(s => s.CreateAsync(new SavePurchaseReturnRequest("1416/01/20", invoice, null, [new ReturnLineRequest(invoiceLine, 1, issueLine)]), default));
        var back = await Get(cards[2].Id);
        Assert.Equal((AssetStatus.Out, AssetDocKind.Returned), (back.Status, back.Events.Single().Kind));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<AssetService>(s => s.DeleteDocAsync(back.Events[0].Id, default)));

        // استهلاک: ۱۲۰۰ ÷ ۳۶ و ۱۲۰۰ ÷ ۱۲ از اردیبهشت؛ دفتر با کارت‌ها یکی است
        var month = (await db.Run<DepreciationService, List<DepreciationPeriodDto>>(s => s.PeriodsAsync(year, default)))[1].PeriodId;
        var run = (await db.Run<DepreciationService, List<DepreciationResultDto>>(s => s.RunUpToAsync(month, default)))[^1];
        Assert.Equal((33m, 100m), ((await Get(cards[0].Id)).Accumulated, (await Get(cards[1].Id)).Accumulated));
        var register = await db.Run<AssetReportService, ReportTable>(s => s.RunAsync("register", new AssetReportFilter(null, "1416/02/31", type.Id), default));
        Assert.Contains(register.Rows.Single().Children!, r => ((string)r["title"]!).StartsWith(cards[0].Code));
        Assert.DoesNotContain(register.Rows.Single().Children!, r => ((string)r["title"]!).StartsWith(cards[2].Code));

        // محاسبه بهای تمام‌شده انبار برای دارایی سند نمی‌زند
        var costing = (await db.Run<StockCostingService, List<CostPeriodDto>>(s => s.PeriodsAsync(year, default)))[0].PeriodId;
        Assert.Null((await db.Run<StockCostingService, List<CostRunResultDto>>(s => s.RunUpToAsync(costing, default)))[^1].VoucherId);

        // پاک کردن از آخر به اول تا محاسبه بهای تست‌های دیگر از این سال شروع نشود
        var last = (await db.Run<DepreciationService, List<DepreciationPeriodDto>>(s => s.PeriodsAsync(year, default))).Last(p => p.RunId is not null);
        Assert.Equal(last.PeriodId, month);
        await db.Run<PurchaseReturnService>(s => s.DeleteAsync(ret, default));
        Assert.Equal(AssetStatus.InStock, (await Get(cards[2].Id)).Status);
        while ((await db.Run<DepreciationService, List<DepreciationPeriodDto>>(s => s.PeriodsAsync(year, default))).LastOrDefault(p => p.RunId is not null) is { } r)
            await db.Run<DepreciationService>(s => s.DeleteLastAsync(r.RunId!.Value, default));
        foreach (var c in cards.Take(2)) await db.Run<AssetDeliveryService>(s => s.ReturnToStockAsync(c.Id, default));
        await db.Run<PurchaseInvoiceService>(s => s.DeleteAsync(invoice, default));
        Assert.Empty(await Cards());
        await db.Run<StockDocService>(s => s.DeleteAsync(issue, default));
        await db.Run<StockDocService>(s => s.DeleteAsync(receipt, default));
        await db.Run<StockCostingService, List<CostRunResultDto>>(s => s.RunUpToAsync(costing, default));
    }
}
