using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Vouchers;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Costing.Application;
using Erp.Costing.Application.Absorption;
using Erp.Costing.Application.Centers;
using Erp.Costing.Application.Factors;
using Erp.Costing.Application.Setup;
using Erp.Costing.Contracts;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.Payroll.Application;
using Erp.Payroll.Domain;
using Erp.Personnel.Application;
using Erp.Personnel.Contracts;
using Erp.Production.Application;
using Erp.Production.Domain;

namespace Erp.Accounting.Tests.Sql;

/// <summary>جذب دستمزد (نرخ ساعتی هر نفر) و سربار (جدول تسهیم یک‌طرفه) در بهای تمام‌شده گزارش تولید.</summary>
[Collection(SqlCollection.Name)]
public class AbsorptionTests(SqlFixture db)
{
    [Fact]
    public async Task Labor_and_overhead_are_absorbed_into_production_cost()
    {
        if (!db.Enabled) return;
        var tag = Guid.NewGuid().ToString("N")[..6];
        var year = (await db.Run<FiscalYearService, List<FiscalYearDto>>(x => x.GetAllAsync(default))).Single(y => y.StartDate == "1405/01/01");
        var month = (await db.Run<AllocationService, List<CostMonthDto>>(x => x.MonthsAsync(year.Id, default))).Single(m => m.StartDate == "1405/09/01");

        // مراکز: خدماتی (۱۰۰٪ به تولید، ترتیب ۱) و تولیدی با مبنای جذب نفر-ساعت
        var types = await db.Run<CostSetupService, List<CostCenterTypeDto>>(x => x.GetCenterTypesAsync(true, default));
        var bases = await db.Run<CostSetupService, List<CostBaseDto>>(x => x.GetCostBasesAsync(default));
        var production = await db.Run<CostCenterService, int>(x => x.CreateAsync(new SaveCostCenterRequest
        {
            Title = $"تولید جذب {tag}", CenterTypeId = types.First(t => t.Function == CostFunction.Production && t.IsSystem).Id,
            AbsorptionBaseId = bases.Single(b => b.Code == "labor_hour").Id
        }, default));
        var service = await db.Run<CostCenterService, int>(x => x.CreateAsync(new SaveCostCenterRequest
        {
            Title = $"تعمیرات جذب {tag}", CenterTypeId = types.First(t => t.Function == CostFunction.Service && t.IsSystem).Id, AllocationOrder = 1,
            Allocations = [new AllocationTargetDto { CenterId = production, Percent = 100 }]
        }, default));
        var badBase = await Assert.ThrowsAsync<Erp.SharedKernel.Domain.DomainException>(() => db.Run<CostCenterService, int>(x => x.CreateAsync(
            new SaveCostCenterRequest
            {
                Title = $"تولید بد {tag}", CenterTypeId = types.First(t => t.Function == CostFunction.Production && t.IsSystem).Id,
                AbsorptionBaseId = bases.Single(b => b.Code == "area").Id
            }, default)));
        Assert.Contains("مبنای جذب", badBase.Message);
        var factor = await db.Run<CostFactorService, int>(x => x.CreateAsync(
            new SaveCostFactorRequest($"قطعات مصرفی جذب {tag}", CostNature.OtherOperating, CostBehavior.Variable, null, true, null), default));

        // کالا و انبار تازه با موجودی اول سال
        var groups = await db.Run<ItemGroupService, List<ItemGroupDto>>(x => x.GetAllAsync(false, default));
        var unit = (await db.Run<ItemService, List<ItemUnitDto>>(x => x.GetUnitsAsync(default)))[0].Id;
        Task<int> Item(string title, byte category) => db.Run<ItemService, int>(x => x.CreateAsync(
            new SaveItemRequest(null, $"{title} {tag}", groups.First(g => g.Kind == ItemKind.Goods).Id, unit, CategoryId: category), default));
        var material = await Item("ماده جذب", ItemCategory.Material);
        var consumable = await Item("مصرفی جذب", ItemCategory.Consumable);
        var product = await Item("محصول جذب", ItemCategory.Product);
        var scrap = await Item("ضایعات جذب", ItemCategory.Scrap);
        var wh = await db.Run<WarehouseService, int>(x => x.CreateAsync(new SaveWarehouseRequest($"A{tag}", $"انبار جذب {tag}"), default));
        await db.Run<StockDocService, long>(x => x.CreateAsync(new SaveStockDocRequest(StockDocType.Opening, "1405/01/01", wh, null, null,
            [new StockLineRequest(material, 1000, EnteredPrice: 100), new StockLineRequest(consumable, 100, EnteredPrice: 50)]), default));

        // سربار ماه: مصرف ۱٬۰۰۰ در خدماتی و ۵۰۰ در تولیدی (سند بهای تمام‌شده انبار)
        await db.Run<StockDocService, long>(x => x.CreateAsync(new SaveStockDocRequest(StockDocType.Consumption, "1405/09/05", wh, null, null,
            [new StockLineRequest(consumable, 20, CostFactorId: factor, CostCenterId: service),
             new StockLineRequest(consumable, 10, CostFactorId: factor, CostCenterId: production)]), default));

        // کارمند تولیدی با حکم و حقوق آذر
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(x => x.GetRoleTypesAsync(false, default));
        var person = await db.Run<PersonService, int>(x => x.CreateAsync(new SavePersonRequest
        {
            Kind = PersonKind.Natural, FirstName = "اپراتور", LastName = $"جذب {tag}", NationalId = PersonTests.NewNationalCode(),
            RoleIds = [roles.Single(r => r.Code == RoleCodes.Employee).Id]
        }, default));
        var workshop = await db.Run<WorkshopService, int>(x => x.CreateAsync(new SaveWorkshopRequest($"99{Random.Shared.Next(10000000, 99999999)}", $"کارگاه جذب {tag}"), default));
        var employee = await db.Run<EmployeeService, int>(x => x.CreateAsync(new SaveEmployeeRequest(person, null, workshop, null,
            ContractType.Temporary, "1405/01/15", "1234567893", InsuranceStatus.Insured, 0, production), default));
        var draftDecree = await db.Run<DecreeService, DecreeDto>(x => x.DraftAsync(employee, default));
        await db.Run<DecreeService, int>(x => x.CreateAsync(new SaveDecreeRequest(employee, "1405/01/15", DecreeType.Hire, null,
            [new DecreeItemInput(draftDecree.Items.Single(i => i.Code == DecreeService.DailyWageCode).PayItemId, 6_000_000)]), default));
        var run = await db.Run<PayRunService, int>(x => x.CreateAsync(new CreatePayRunRequest(1405, 9, workshop), default));
        await db.Run<PayRunService, CalcResultDto>(x => x.CalculateAsync(run, default));
        var attendance = (await db.Run<PayRunService, PayRunDto>(x => x.GetAsync(run, default))).Rows.Single().Id;
        await db.Run<PayRunService>(x => x.SavePresenceAsync(run, new Dictionary<int, decimal?> { [attendance] = 160 }, default));
        Assert.Equal(160m, (await db.Run<PayRunService, PayRunDto>(x => x.GetAsync(run, default))).Rows.Single().PresenceHours);

        // فرمول و گزارش تولید: ۱۰۰ محصول از ۲۰۰ ماده، ۱۰ ضایعات «فقط مواد»، ۱۰ نفر-ساعت در مرکز، اپراتور ۸ ساعت
        var bom = await db.Run<BomService, int>(x => x.CreateAsync(new SaveBomRequest($"J{tag}", "فرمول جذب", product, 100, wh, wh, null, null, true, true, null,
            [new BomMaterialInput(material, 200, null, 0, null, [])], [new BomScrapInput(scrap, 10, ScrapType.MaterialOnly)],
            [new BomOperationInput(production, 36000, 0, null)]), default));
        var reportId = await db.Run<ProductionReportService, long>(x => x.CreateAsync(new SaveProductionReportRequest("1405/09/10", bom, 100, wh, null,
            [new ProductionMaterialInput(material, wh, 200, 200, null, null)], [new ProductionScrapInput(scrap, 10, 10, ScrapType.MaterialOnly)],
            [new ProductionOperationInput(production, 36000, 0, 36000, 0)], [new ProductionOperatorInput(employee, production, 8)]), default));
        var receipt = (await db.Run<ProductionReportService, ProductionReportDto>(x => x.GetAsync(reportId, default))).StockDocs
            .Single(d => d.Type == StockDocType.ProductionReceipt).Id;

        // ۱) بها بدون نرخ: فقط مواد، با هشدار
        var first = (await db.Run<StockCostingService, List<CostRunResultDto>>(x => x.RunUpToAsync(month.PeriodId, default))).Last();
        Assert.Contains(first.Notes!, n => n.Contains("نرخ ساعتی دستمزد"));
        var lines = (await db.Run<StockDocService, StockDocDto>(x => x.GetAsync(receipt, default))).Lines;
        Assert.Equal(18_000m, lines.Single(l => l.ItemId == product).Amount);   // ۲۰٬۰۰۰ − ضایعات ۱۰ × ۲۰۰
        Assert.Equal(2_000m, lines.Single(l => l.ItemId == scrap).Amount);

        // ۲) نرخ دستمزد: سه نرخ، نرخ انتخابی پیش‌فرض = زمان تولید
        var sheet = await db.Run<LaborRateService, LaborRateSheetDto>(x => x.ComputeAsync(month.PeriodId, default));
        var row = sheet.Rows.Single(r => r.EmployeeId == employee);
        Assert.Equal(100m, row.ProductionShare);
        Assert.Equal(8m, row.ProductionHours);
        Assert.Equal(160m, row.PresenceHours);
        Assert.True(row.Cost > 0);
        Assert.Equal(Math.Round(row.Cost / 8, 2), row.ProductionRate);
        Assert.Equal(Math.Round(row.Cost / 160, 2), row.PresenceRate);
        Assert.Equal(LaborRateBasis.Production, sheet.Basis);

        // ۳) جدول تسهیم آذر: خدماتی ۱٬۰۰۰ ← تولیدی؛ سربار تولیدی ۱٬۵۰۰ ÷ ۱۰ ساعت = ۱۵۰
        var allocation = await db.Run<AllocationService, AllocationSheetDto>(x => x.ComputeAsync(
            new ComputeAllocationRequest { FromDate = "1405/09/01", ToDate = "1405/09/30" }, default));
        var svc = allocation.Centers.Single(c => c.CenterId == service);
        Assert.Equal(1_000m, svc.DirectCost);
        Assert.Equal(1_000m, svc.AllocatedCost);
        var prd = allocation.Centers.Single(c => c.CenterId == production);
        Assert.Equal(500m, prd.DirectCost);
        Assert.Equal(1_000m, prd.ReceivedCost);
        Assert.Equal(AbsorptionBasis.ManHours, prd.Basis);
        Assert.Equal(10m, prd.BaseQuantity);
        Assert.Equal(150m, prd.Rate);
        var flow = Assert.Single(allocation.Flows, f => f.FromCenterId == service);
        Assert.Equal((production, 1_000m), (flow.ToCenterId, flow.Amount));
        await db.Run<AllocationService>(x => x.ApplyRatesAsync(allocation.Id, [month.PeriodId], default));
        var applied = await db.Run<AllocationService, List<OverheadRateRowDto>>(x => x.RatesAsync(year.Id, default));
        Assert.Equal(150m, applied.Single(r => r.CenterId == production && r.PeriodId == month.PeriodId).Rate);
        var inUse = await Assert.ThrowsAsync<Erp.SharedKernel.Domain.DomainException>(() => db.Run<AllocationService>(x => x.DeleteAsync(allocation.Id, default)));
        Assert.Contains("نرخ سربار", inUse.Message);

        // ۴) نرخ‌ها ماه را «نیازمند محاسبه دوباره» کرده‌اند؛ محاسبه دوباره جذب می‌کند
        var periods = await db.Run<StockCostingService, List<CostPeriodDto>>(x => x.PeriodsAsync(year.Id, default));
        Assert.Equal(CostRunStatus.Stale, periods.Single(p => p.PeriodId == month.PeriodId).Status);
        var second = (await db.Run<StockCostingService, List<CostRunResultDto>>(x => x.RunUpToAsync(month.PeriodId, default))).Last();
        var labor = Math.Round(8 * row.ProductionRate!.Value, 0, MidpointRounding.AwayFromZero);
        lines = (await db.Run<StockDocService, StockDocDto>(x => x.GetAsync(receipt, default))).Lines;
        Assert.Equal(20_000m + labor + 1_500m - 2_000m, lines.Single(l => l.ItemId == product).Amount);
        Assert.Equal(2_000m, lines.Single(l => l.ItemId == scrap).Amount);

        var voucher = await db.Run<VoucherService, VoucherDto>(x => x.GetAsync(second.VoucherId!.Value, default));
        Assert.True(voucher.IsBalanced);
        Assert.Equal(labor, voucher.Lines.Where(l => l.AccountCode == "7602").Sum(l => l.Credit));
        Assert.Equal(1_500m, voucher.Lines.Where(l => l.AccountCode == "7603").Sum(l => l.Credit));
        Assert.Equal(20_000m + labor + 1_500m, voucher.Lines.Where(l => l.Description!.StartsWith("محصول تولیدشده و ضایعات ماه ")).Sum(l => l.Debit));
        // الگوی مالک: مواد اولیه از راه هزینه 8001 و بازیافت 7601
        Assert.Equal(20_000m, voucher.Lines.Where(l => l.AccountCode == "8001").Sum(l => l.Debit));
        Assert.Equal(20_000m, voucher.Lines.Where(l => l.AccountCode == "7601").Sum(l => l.Credit));
        Assert.Equal(20_000m, voucher.Lines.Where(l => l.Description!.StartsWith("بابت قیمت حواله‌های تولید")).Sum(l => l.Credit));

        // انتخاب نرخ حضور: جذب = ۸ × نرخ حضور
        await db.Run<LaborRateService>(x => x.SetBasisAsync(month.PeriodId, LaborRateBasis.Presence, null, default));
        await db.Run<StockCostingService, List<CostRunResultDto>>(x => x.RunUpToAsync(month.PeriodId, default));
        lines = (await db.Run<StockDocService, StockDocDto>(x => x.GetAsync(receipt, default))).Lines;
        var presenceLabor = Math.Round(8 * row.PresenceRate!.Value, 0, MidpointRounding.AwayFromZero);
        Assert.Equal(20_000m + presenceLabor + 1_500m - 2_000m, lines.Single(l => l.ItemId == product).Amount);

        // گزارش جذب کمتر/بیشتر: سربار واقعی خط تولید (۵۰۰ + ۱٬۰۰۰ از تعمیرات) = جذب‌شده (۱۰ ساعت × ۱۵۰)
        var report = await db.Run<AbsorptionReportService, Erp.SharedKernel.Reports.ReportTable>(x => x.RunAsync("1405/09/01", "1405/09/30", default));
        var line = report.Rows.Single(r => (string?)r["title"] == $"تولید جذب {tag}");
        Assert.Equal(1_500m, line["actOverhead"]);
        Assert.Equal(1_500m, line["absOverhead"]);
        Assert.Equal(0m, line["diffOverhead"]);
        Assert.Equal(presenceLabor, line["absLabor"]);
        Assert.Equal(0m, line["actLabor"]);                       // حقوق قطعی نشده و سند ندارد

        // گزارش‌های تحلیلی تولید با مبلغ: انحراف مواد و بهای واقعی به تفکیک عنصر
        var filter = new ProductionAnalysisFilter("1405/09/01", "1405/09/30", product);
        var matVar = Assert.Single((await db.Run<ProductionAnalysisService, Erp.SharedKernel.Reports.ReportTable>(x => x.RunAsync("material-variance", filter, default))).Rows);
        Assert.Equal(20_000m, matVar["amount"]);
        Assert.Equal(0m, matVar["rialVar"]);
        var cost = Assert.Single((await db.Run<ProductionAnalysisService, Erp.SharedKernel.Reports.ReportTable>(x => x.RunAsync("cost", filter, default))).Rows);
        Assert.Equal(presenceLabor, cost["labor"]);
        Assert.Equal(1_500m, cost["overhead"]);
        Assert.Equal(18_000m, cost["material"]);                  // ۲۰٬۰۰۰ − ضایعات ۲٬۰۰۰ (فقط مواد)
        Assert.Equal(2_000m, cost["scrap"]);

        // نیم‌ساخته: دستمزد و سربار گزارش اول همراه نیم‌ساخته به محصول گزارش دوم می‌رود (سند فقط جذب خود هر گزارش)
        var semi = await Item("نیم‌ساخته جذب", ItemCategory.SemiFinished);
        var product2 = await Item("محصول نهایی جذب", ItemCategory.Product);
        var bomSemi = await db.Run<BomService, int>(x => x.CreateAsync(new SaveBomRequest($"S{tag}", "فرمول نیم‌ساخته", semi, 100, wh, wh, null, null, true, true, null,
            [new BomMaterialInput(material, 100, null, 0, null, [])], [], [new BomOperationInput(production, 18000, 0, null)]), default));
        await db.Run<ProductionReportService, long>(x => x.CreateAsync(new SaveProductionReportRequest("1405/09/12", bomSemi, 100, wh, null,
            [new ProductionMaterialInput(material, wh, 100, 100, null, null)], [], [new ProductionOperationInput(production, 18000, 0, 18000, 0)],
            [new ProductionOperatorInput(employee, production, 5)]), default));
        var bomFinal = await db.Run<BomService, int>(x => x.CreateAsync(new SaveBomRequest($"F{tag}", "فرمول نهایی", product2, 50, wh, wh, null, null, true, true, null,
            [new BomMaterialInput(semi, 100, null, 0, null, [])], [], []), default));
        await db.Run<ProductionReportService, long>(x => x.CreateAsync(new SaveProductionReportRequest("1405/09/13", bomFinal, 50, wh, null,
            [new ProductionMaterialInput(semi, wh, 100, 100, null, null)], [], [], []), default));
        await db.Run<StockCostingService, List<CostRunResultDto>>(x => x.RunUpToAsync(month.PeriodId, default));
        var semiLabor = Math.Round(5 * row.PresenceRate!.Value, 0, MidpointRounding.AwayFromZero);
        var final = Assert.Single((await db.Run<ProductionAnalysisService, Erp.SharedKernel.Reports.ReportTable>(x => x.RunAsync("cost",
            new ProductionAnalysisFilter("1405/09/01", "1405/09/30", product2), default))).Rows);
        Assert.Equal(semiLabor, final["labor"]);
        Assert.Equal(750m, final["overhead"]);                    // ۵ ساعت × ۱۵۰
        Assert.Equal(10_000m, final["material"]);
        Assert.Equal(10_000m + semiLabor + 750m, final["total"]);
    }
}
