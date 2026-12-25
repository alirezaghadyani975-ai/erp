using Erp.Accounting.Application.FiscalYears;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Costing.Application;
using Erp.Costing.Application.Centers;
using Erp.Forms.Application;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Production.Application;
using Erp.Production.Domain;
using Erp.Purchases.Application;
using Erp.Sales.Application;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;

namespace Erp.Accounting.Tests.Sql;

/// <summary>دستور تولید و برنامه‌ریزی مواد (سندها در سال ۱۴۱۹).</summary>
[Collection(SqlCollection.Name)]
public class WorkOrderTests(SqlFixture db)
{
    private static string Date(int days) => PersianDate.ToPersian(DateOnly.FromDateTime(PersianDate.ToIranTime(DateTime.UtcNow)).AddDays(days));

    private async Task<int> Item(string title, byte category, ItemPlanningRequest? planning = null)
    {
        var group = (await db.Run<ItemGroupService, List<ItemGroupDto>>(x => x.GetAllAsync(false, default))).Single(g => g.Title == "کالای بازرگانی").Id;
        var unit = (await db.Run<ItemService, List<ItemUnitDto>>(x => x.GetUnitsAsync(default)))[0].Id;
        return await db.Run<ItemService, int>(x => x.CreateAsync(new SaveItemRequest(null, title, group, unit, CategoryId: category, Planning: planning), default));
    }

    private Task<int> Bom(string code, int product, int warehouse, decimal quantity, int material, int? center = null) => db.Run<BomService, int>(x => x.CreateAsync(new SaveBomRequest(code, $"فرمول {code}", product, 10, warehouse, warehouse, null, null, true, true, null,
        [new BomMaterialInput(material, quantity, null, 0, null, [])], [], center is int c ? [new BomOperationInput(c, 3600, 1800, null)] : []), default));

    [Fact]
    public async Task Order_is_released_produced_and_planned()
    {
        if (!db.Enabled) return;
        if ((await db.Run<FiscalYearService, List<FiscalYearDto>>(x => x.GetAllAsync(default))).All(y => y.Title != "1419")) await db.Run<FiscalYearService, short>(x => x.CreateAsync(1419, 1, default));
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        Task<int> Person(string name, string role) => db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest { Kind = PersonKind.Natural, FirstName = "دستور", LastName = name, RoleIds = [roles.Single(r => r.Code == role).Id] }, default));
        var (supplier, customer) = (await Person("فروشنده", "supplier"), await Person("خریدار", "customer"));
        var warehouse = await db.Run<WarehouseService, int>(s => s.CreateAsync(new SaveWarehouseRequest("WO1", "انبار دستور"), default));
        var type = (await db.Run<Erp.Costing.Application.Setup.CostSetupService, List<CostCenterTypeDto>>(x => x.GetCenterTypesAsync(true, default))).First(t => t.Function == Erp.Costing.Contracts.CostFunction.Production && t.IsSystem);
        var center = await db.Run<CostCenterService, int>(x => x.CreateAsync(new SaveCostCenterRequest { Title = "خط دستور تولید", CenterTypeId = type.Id }, default));

        var material = await Item("ماده دستور", 1, new(5, 50, 25));
        var semi = await Item("نیم‌ساخته دستور", 2, new(2, null, null));
        var product = await Item("محصول دستور", 3, new(1, null, null));
        await Bom("WO-S", semi, warehouse, 30, material);           // هر نیم‌ساخته ۳ ماده
        var bom = await Bom("WO-P", product, warehouse, 20, semi, center); // هر محصول ۲ نیم‌ساخته، ۶ دقیقه نفر

        // سفارش فروش ← دستور «در برنامه» با یک دکمه؛ دوباره زدن چیزی نمی‌سازد
        var sales = await db.Run<SalesOrderService, long>(s => s.CreateAsync(new SaveSalesOrderRequest("1404/01/10", Date(20), customer, warehouse, null, null, false, null, null, [new SalesOrderLineRequest(null, product, 10, 1000)]), default));
        Assert.Equal(1, await db.Run<WorkOrderService, int>(s => s.CreateFromSalesAsync(sales, default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<WorkOrderService, int>(s => s.CreateFromSalesAsync(sales, default)));
        var order = (await db.Run<WorkOrderService, List<WorkOrderListItemDto>>(s => s.ListAsync("محصول دستور", null, null, null, true, default))).Single();
        Assert.Equal((10m, 0m, WorkOrderStatus.Planned, Date(20)), (order.Quantity, order.Done, order.Status, order.DueDate));
        Assert.StartsWith("سفارش فروش", order.SalesOrder);

        // برنامه: محصول با همین دستور پوشیده است؛ نیم‌ساخته و ماده کم است
        async Task<Dictionary<int, PlanRowDto>> Plan() => (await db.Run<PlanningService, PlanDto>(s => s.RunAsync(new PlanRequest(null), default))).Rows.Where(r => r.ItemId == product || r.ItemId == semi || r.ItemId == material).ToDictionary(r => r.ItemId);
        var plan = await Plan();
        Assert.Equal([semi, material], plan.Keys.OrderBy(k => k == semi ? 0 : 1));
        Assert.Equal((true, 20m, Date(20), Date(18)), (plan[semi].Make, plan[semi].Quantity, plan[semi].Need, plan[semi].Start));
        Assert.Equal((false, 75m, Date(18), Date(13)), (plan[material].Make, plan[material].Quantity, plan[material].Need, plan[material].Start)); // ۶۰ با مضرب ۲۵
        Assert.Contains("دستور تولید", plan[semi].Reasons);
        await db.Run<WorkOrderService, int>(s => s.CreateManyAsync([new PlannedWorkOrder(semi, 20, plan[semi].Start, plan[semi].Need)], default));
        plan = await Plan();
        Assert.Equal([material], plan.Keys);
        await db.Run<PurchaseRequestService, long>(s => s.CreateAsync(new SavePurchaseRequestRequest("1404/01/10", null, null, Date(18), null, [new PurchaseRequestLineRequest(null, material, 75)]), default));
        Assert.Empty(await Plan());

        // نیاز دستور در «پیشنهاد خرید» و «در راه»
        var available = (await db.Run<SupplyService, Dictionary<int, AvailabilityDto>>(s => s.AvailabilityAsync([product], warehouse, null, default)))[product];
        Assert.Equal((0m, 10m), (available.OnHand, available.OnOrder));

        // گزارش تولید فقط از دستور آزادشده و همان محصول
        await db.Run<StockDocService, long>(s => s.CreateAsync(new SaveStockDocRequest(StockDocType.PurchaseReceipt, "1419/02/01", warehouse, supplier, null, [new StockLineRequest(material, 100)]), default));
        var semiOrder = (await db.Run<WorkOrderService, List<WorkOrderListItemDto>>(s => s.ListAsync("نیم‌ساخته دستور", null, null, null, true, default))).Single();
        SaveProductionReportRequest Report(int bomId, int item, decimal quantity, decimal used, long? workOrder) => new("1419/02/05", bomId, quantity, warehouse, null, [new ProductionMaterialInput(item, warehouse, used, used, null, null)], [], [], [], null, workOrder);
        var semiBom = (await db.Run<WorkOrderService, WorkOrderDto>(s => s.GetAsync(semiOrder.Id, default))).BomId;
        Assert.Contains("آزاد نشده", (await Assert.ThrowsAsync<DomainException>(() => db.Run<ProductionReportService, long>(s => s.CreateAsync(Report(semiBom, material, 20, 60, semiOrder.Id), default)))).Message);
        using (TestAccess.As(new Restricted(5, ProductionPermissions.OrderView, ProductionPermissions.OrderEdit)))
            await Assert.ThrowsAnyAsync<Exception>(() => db.Run<WorkOrderService>(s => s.ReleaseAsync(semiOrder.Id, default)));
        using (TestAccess.As(new Restricted(5, ProductionPermissions.Plan).Limit(ScopeKind.Warehouse, warehouse)))
            await Assert.ThrowsAsync<DomainException>(() => db.Run<PlanningService, PlanDto>(s => s.RunAsync(new PlanRequest(null), default)));
        foreach (var id in new[] { semiOrder.Id, order.Id }) await db.Run<WorkOrderService>(s => s.ReleaseAsync(id, default));
        Assert.Contains("یکی نیست", (await Assert.ThrowsAsync<DomainException>(() => db.Run<ProductionReportService, long>(s => s.CreateAsync(Report(semiBom, material, 20, 60, order.Id), default)))).Message);
        await db.Run<ProductionReportService, long>(s => s.CreateAsync(Report(semiBom, material, 20, 60, semiOrder.Id), default));

        var dto = await db.Run<WorkOrderService, WorkOrderDto>(s => s.GetAsync(order.Id, default));
        var need = Assert.Single(dto.Materials);
        Assert.Equal((20m, 20m, 0m), (need.Required, need.InWarehouse, need.Short));
        Assert.Equal((1m, 0.5m), (dto.Operations.Single().ManHours, dto.Operations.Single().MachineHours));
        var report = await db.Run<ProductionReportService, long>(s => s.CreateAsync(Report(bom, semi, 4, 8, order.Id), default));
        dto = await db.Run<WorkOrderService, WorkOrderDto>(s => s.GetAsync(order.Id, default));
        Assert.Equal((4m, 6m, 12m), (dto.Done, dto.Remaining, dto.Materials[0].Required));
        Assert.Equal(report, dto.Reports.Single().Id);

        // تولید بیش از دستور جلوی اصلاح شرح و موعد را نمی‌گیرد
        await db.Run<ProductionReportService, long>(s => s.CreateAsync(Report(semiBom, material, 5, 15, semiOrder.Id), default));
        await db.Run<WorkOrderService>(s => s.UpdateAsync(semiOrder.Id, new SaveWorkOrderRequest("1404/01/10", semiBom, 20, null, Date(19), warehouse, "کامل"), default));

        // بار مراکز و ظرفیت
        await db.Run<PlanningService>(s => s.SaveCapacitiesAsync([new CenterCapacityDto(center, "خط", 0.01m, null)], default));
        var load = (await db.Run<PlanningService, Erp.SharedKernel.Reports.ReportTable>(s => s.LoadAsync(8, default))).Rows.Single(r => (string)r["title"]! == "خط دستور تولید");
        Assert.InRange((decimal)load["man"]!, 0.4m, 0.8m);
        Assert.True((decimal)load["manLoad"]! > 100);

        // اصلاح و حذف: کمتر از تولیدشده نه، محصول دیگر نه، با گزارش حذف نه
        SaveWorkOrderRequest Edit(int bomId, decimal quantity) => new("1404/01/10", bomId, quantity, null, Date(20), warehouse, null);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<WorkOrderService>(s => s.UpdateAsync(order.Id, Edit(bom, 3), default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<WorkOrderService>(s => s.UpdateAsync(order.Id, Edit(semiBom, 30), default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<WorkOrderService>(s => s.DeleteAsync(order.Id, default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<WorkOrderService>(s => s.HoldAsync(order.Id, default)));
        await db.Run<WorkOrderService>(s => s.CloseAsync(order.Id, "لغو باقی", default));
        dto = await db.Run<WorkOrderService, WorkOrderDto>(s => s.GetAsync(order.Id, default));
        Assert.Equal((0m, WorkOrderStatus.Closed), (dto.Remaining, dto.Status));
        // شش محصول باقی‌مانده سفارش فروش دوباره در برنامه می‌آید
        Assert.Equal(6m, (await Plan())[product].Quantity);
        await db.Run<WorkOrderService>(s => s.ReopenAsync(order.Id, default));
        Assert.Equal(WorkOrderStatus.Released, (await db.Run<WorkOrderService, WorkOrderDto>(s => s.GetAsync(order.Id, default))).Status);
        Assert.NotNull(BuiltInSubject.Find("WorkOrder")!.Gate);
    }
}
