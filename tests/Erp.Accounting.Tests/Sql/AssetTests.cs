using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Vouchers;
using Erp.Assets.Application;
using Erp.Assets.Domain;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Costing.Application;
using Erp.Costing.Application.Centers;
using Erp.Costing.Contracts;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.Treasury.Application;
using Erp.Treasury.Contracts;
using Erp.Treasury.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Accounting.Tests.Sql;

/// <summary>دارایی ثابت (سال ۱۳۹۸): قواعد استهلاک، سند تحصیل، استهلاک ماهانه، جابه‌جایی، فروش و کنترل با دفتر.</summary>
[Collection(SqlCollection.Name)]
public class AssetTests(SqlFixture db)
{
    private static int Month(int year, int month) => year * 12 + month - 1;

    private static DepreciationCalculator Calculator(DepreciationMethod method, int? life, decimal? rate, string service, decimal cost, decimal salvage = 0, params CostChange[] changes) =>
        new(method, life, rate, salvage, PersianDate.Parse(service), null, cost, changes, Month(1398, 1));

    [Fact]
    public void Straight_line_starts_next_month_and_takes_the_remainder_in_the_last_month()
    {
        var c = Calculator(DepreciationMethod.StraightLine, 7, null, "1398/01/15", 1000, 100);
        Assert.Equal((0m, 0), c.Compute(Month(1398, 1), Month(1398, 1), 0, 0));
        Assert.Equal((129m, 1), c.Compute(Month(1398, 2), Month(1398, 2), 0, 0));
        Assert.Equal((900m, 7), c.Compute(Month(1398, 1), Month(1399, 12), 0, 0)); // جمع دقیق، نه یک ریال کم و زیاد
        Assert.Equal((0m, 0), c.Compute(Month(1398, 9), Month(1399, 12), 900, 900));
        Assert.Equal(Month(1398, 1), Calculator(DepreciationMethod.StraightLine, 7, null, "1398/01/01", 1000).FirstMonth); // روز اول ماه: همان ماه
    }

    [Fact]
    public void Later_costs_and_longer_life_spread_over_the_remaining_months()
    {
        var c = Calculator(DepreciationMethod.StraightLine, 12, null, "1398/01/01", 1200, 0, new CostChange(Month(1398, 7), 600, 6));
        Assert.Equal(600m, c.Compute(Month(1398, 1), Month(1398, 6), 0, 0).Amount);
        Assert.Equal((100m, 1), c.Compute(Month(1398, 7), Month(1398, 7), 600, 0)); // (۱۲۰۰ + ۶۰۰ − ۶۰۰) ÷ (۱۲ − ۶ + ۶)
        Assert.Equal(1800m, c.Compute(Month(1398, 1), Month(1400, 12), 0, 0).Amount);
    }

    [Fact]
    public void Declining_uses_book_value_at_the_start_of_each_year()
    {
        var c = Calculator(DepreciationMethod.Declining, null, 24, "1398/01/01", 12000);
        Assert.Equal(240m * 12, c.Compute(Month(1398, 1), Month(1398, 12), 0, 0).Amount);
        Assert.Equal((182m, 1), c.Compute(Month(1399, 1), Month(1399, 1), 2880, 2880)); // (۱۲۰۰۰ − ۲۸۸۰) × ۲۴٪ ÷ ۱۲
        Assert.Equal((182m, 1), c.Compute(Month(1399, 5), Month(1399, 5), 2880 + 4 * 182, 2880));
    }

    [Fact]
    public void Small_asset_is_fully_depreciated_in_its_first_month()
    {
        var c = Calculator(DepreciationMethod.Immediate, null, null, "1398/03/20", 5000);
        Assert.Equal((5000m, 1), c.Compute(Month(1398, 1), Month(1398, 3), 0, 0)); // همان ماه، حتی وسط ماه
        Assert.Equal((0m, 0), c.Compute(Month(1398, 4), Month(1398, 12), 5000, 0));
    }

    [Fact]
    public async Task Type_suggests_expense_account_and_small_limit_is_asked()
    {
        if (!db.Enabled) return;
        var tools = (await db.Run<AssetGroupService, List<AssetGroupDto>>(s => s.GetAllAsync(false, default))).Single(g => g.Title == "ابزار و تجهیزات");
        Assert.Equal((72, true), (tools.LifeMonths, tools.RateNote!.Contains("۱۴۹")));
        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand("SELECT Id FROM fin.Accounts WHERE [Level] = 3 AND Code = '6403'", c);
        var expense = (int)(await cmd.ExecuteScalarAsync())!;
        var type = await db.Run<AssetGroupService, int>(s => s.SaveAsync(null, new SaveAssetGroupRequest("تجهیزات آزمون", tools.AssetAccountId, tools.AccumulatedAccountId, tools.CostFactorId, false,
            DepreciationMethod.Declining, 60, 25, ExpenseAccountId: expense, RateNote: "آزمون"), default));
        var saved = (await db.Run<AssetGroupService, List<AssetGroupDto>>(s => s.GetAllAsync(false, default))).Single(g => g.Id == type);
        Assert.Equal((60, 25m, "آزمون"), (saved.LifeMonths, saved.AnnualRate, saved.RateNote)); // هر دو پیشنهاد می‌ماند
        Assert.StartsWith("6403", saved.ExpenseAccount);

        await db.Run<AssetGroupService>(s => s.SaveLimitAsync(1390, 1_000_000, 10, default));
        Assert.Equal(100_000m, (await db.Run<AssetGroupService, List<SmallAssetLimitDto>>(s => s.LimitsAsync(default))).Single(l => l.Year == 1390).Limit);
        var center = (await db.Run<CostCenterService, List<CostCenterListItemDto>>(s => s.GetAllAsync(false, default))).FirstOrDefault()?.Id;
        if (center is null)
        {
            var types = await db.Run<Erp.Costing.Application.Setup.CostSetupService, List<CostCenterTypeDto>>(s => s.GetCenterTypesAsync(true, default));
            center = await db.Run<CostCenterService, int>(s => s.CreateAsync(new SaveCostCenterRequest { Title = "مرکز حد نصاب", CenterTypeId = types.First(t => t.IsSystem).Id }, default));
        }
        async Task<int> Create(decimal cost, params string[] accept)
        {
            await using var scope = db.Services.CreateAsyncScope();
            var confirmations = scope.ServiceProvider.GetRequiredService<Confirmations>();
            confirmations.Interactive = true;
            foreach (var key in accept) confirmations.Accept(key);
            return await scope.ServiceProvider.GetRequiredService<AssetService>().CreateAsync(new SaveAssetRequest(null, "دریل دستی", type, DepreciationMethod.Immediate, null, null, 0, "1390/05/10", "1390/05/10",
                AssetFunding.Manual, cost, CenterId: center), default);
        }
        var small = await Create(90_000);
        var asked = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => Create(100_000));
        var big = await Create(100_000, asked.Key);
        foreach (var id in new[] { small, big }) await db.Run<AssetService>(s => s.DeleteAsync(id, default));
        await db.Run<AssetGroupService>(s => s.DeleteAsync(type, default));
        await db.Run<AssetGroupService>(s => s.DeleteLimitAsync(1390, default));
    }

    [Fact]
    public async Task Asset_life_from_purchase_to_sale()
    {
        if (!db.Enabled) return;
        var year = await db.Run<FiscalYearService, short>(s => s.CreateAsync(1398, 1, default));
        var groups = await db.Run<AssetGroupService, List<AssetGroupDto>>(s => s.GetAllAsync(false, default));
        Assert.Equal(13, groups.Count);
        var (machines, furniture) = (groups.Single(g => g.Title.StartsWith("ماشین‌آلات")).Id, groups.Single(g => g.Title == "اثاثه و منصوبات").Id);
        var centerTypes = await db.Run<Erp.Costing.Application.Setup.CostSetupService, List<CostCenterTypeDto>>(s => s.GetCenterTypesAsync(true, default));
        var centers = new List<int>();
        foreach (var f in new[] { CostFunction.Production, CostFunction.Admin })
            centers.Add(await db.Run<CostCenterService, int>(s => s.CreateAsync(new SaveCostCenterRequest { Title = $"دارایی {f}", CenterTypeId = centerTypes.First(t => t.Function == f && t.IsSystem).Id }, default)));
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        var person = await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest
        {
            Kind = PersonKind.Natural, FirstName = "طرف", LastName = "دارایی", RoleIds = [roles.Single(r => r.Code == RoleCodes.Supplier).Id]
        }, default));
        Task<int> Create(SaveAssetRequest r) => db.Run<AssetService, int>(s => s.CreateAsync(r, default));
        Task<AssetDto> Get(int id) => db.Run<AssetService, AssetDto>(s => s.GetAsync(id, default));
        async Task<int> Period(int no) => (await db.Run<DepreciationService, List<DepreciationPeriodDto>>(s => s.PeriodsAsync(year, default))).Single(p => p.PeriodNo == no).PeriodId;
        async Task<List<DepreciationResultDto>> Run(int no) { var id = await Period(no); return await db.Run<DepreciationService, List<DepreciationResultDto>>(s => s.RunUpToAsync(id, default)); }
        async Task<Dictionary<string, decimal>> Voucher(long id) =>
            (await db.Run<VoucherService, VoucherDto>(s => s.GetAsync(id, default))).Lines.GroupBy(l => l.AccountCode).ToDictionary(g => g.Key, g => g.Sum(l => l.Debit - l.Credit));

        var machine = new SaveAssetRequest(null, "دستگاه تراش", machines, DepreciationMethod.StraightLine, 12, null, 0, "1398/01/01", "1398/01/01", AssetFunding.Supplier, 1_200_000, 108_000, person,
            "F-1", CenterId: centers[0]);
        await Assert.ThrowsAsync<DomainException>(() => Create(machine with { CenterId = null }));
        await Assert.ThrowsAsync<DomainException>(() => Create(machine with { LifeMonths = null }));
        var lathe = await Create(machine);
        var desk = await Create(new SaveAssetRequest(null, "میز کنفرانس", furniture, DepreciationMethod.StraightLine, 50, null, 0, "1396/05/10", "1396/05/10", AssetFunding.Opening, 1_000_000,
            OpeningDate: "1398/01/01", OpeningAccumulated: 400_000, CenterId: centers[0]));
        var dto = await Get(lathe);
        var purchase = await Voucher(dto.Acquisition.Voucher!.VoucherId);
        Assert.Equal((1_200_000m, 108_000m, -1_308_000m), (purchase["1003"], purchase["2541"], purchase["5111"]));
        Assert.Null((await Get(desk)).Acquisition.Voucher);
        Assert.Equal(int.Parse(dto.Code) + 1, int.Parse((await Get(desk)).Code));

        // سه ماه پشت سر هم؛ میز: ۶۰۰٬۰۰۰ روی ۵۰ منهای ۱۹ ماه گذشته
        var results = await Run(3);
        Assert.Equal([119_355m, 119_355m, 119_355m], results.Select(r => r.Amount));
        var april = (await db.Run<DepreciationService, List<DepreciationPeriodDto>>(s => s.PeriodsAsync(year, default)))[0];
        var depreciation = await Voucher(april.Voucher!.VoucherId);
        Assert.Equal((-100_000m, -19_355m), (depreciation["1103"], depreciation["1106"]));

        // نوع با معین هزینه انتخابی: دارایی زیر حد نصاب تیر، همه بها در همان ماه و روی همان معین
        await using var sql = new SqlConnection(SqlFixture.ConnectionString);
        await sql.OpenAsync();
        await using var find = new SqlCommand("SELECT Id FROM fin.Accounts WHERE [Level] = 3 AND Code = '6403'", sql);
        var tools = groups.Single(g => g.Title == "ابزار و لوازم کار");
        await db.Run<AssetGroupService, int>(async s => await s.SaveAsync(tools.Id, new SaveAssetGroupRequest(tools.Title, tools.AssetAccountId, tools.AccumulatedAccountId, tools.CostFactorId, false, tools.Method,
            ExpenseAccountId: (int)(await find.ExecuteScalarAsync())!), default));
        var drill = await Create(new SaveAssetRequest(null, "دریل", tools.Id, DepreciationMethod.Immediate, null, null, 0, "1398/04/20", "1398/04/20", AssetFunding.Manual, 7000, CenterId: centers[0]));

        // دارایی دیر ثبت‌شده: ماه‌های عقب‌افتاده در محاسبه بعدی می‌آید
        var chair = await Create(new SaveAssetRequest("C-1", "صندلی", furniture, DepreciationMethod.StraightLine, 10, null, 0, "1398/01/20", "1398/01/20", AssetFunding.Manual, 1000, CenterId: centers[0]));
        var july = Assert.Single(await Run(4));
        Assert.Equal((4, 1, 126_655m), (july.AssetCount, july.CatchUp, july.Amount));
        Assert.Equal((0m, 1), ((await Get(drill)).Book, (await Get(drill)).Depreciation.Count));
        var julyVoucher = (await db.Run<DepreciationService, List<DepreciationPeriodDto>>(s => s.PeriodsAsync(year, default)))[3].Voucher!.VoucherId;
        Assert.Equal(7000m, (await Voucher(julyVoucher))["6403"]);

        // مشخصات مالی قفل، عنوان آزاد
        await Assert.ThrowsAsync<DomainException>(() => db.Run<AssetService>(s => s.UpdateAsync(lathe, machine with { Cost = 1_300_000 }, default)));
        await db.Run<AssetService>(s => s.UpdateAsync(lathe, machine with { Title = "دستگاه تراش CNC" }, default));

        // جابه‌جایی و محاسبه دوباره آخرین ماه
        Task<long> Event(int asset, SaveAssetDocRequest r) => db.Run<AssetService, long>(s => s.AddDocAsync(asset, r, default));
        await Event(lathe, new SaveAssetDocRequest(AssetDocKind.Move, "1398/04/15", CenterId: centers[1]));
        await Run(4);
        dto = await Get(lathe);
        Assert.Equal(4, dto.Depreciation.Count);
        Assert.NotEqual(dto.Depreciation[2].Center, dto.Depreciation[3].Center);

        // فروش: اول استهلاک تا ماه پیش از فروش
        var sale = new SaveAssetDocRequest(AssetDocKind.Sale, "1398/06/10", 900_000, 81_000, PersonId: person);
        var early = await Assert.ThrowsAsync<DomainException>(() => Event(lathe, sale));
        Assert.Contains("1398/05", early.Message);
        await Assert.ThrowsAsync<DomainException>(() => Event(lathe, sale with { Date = "1398/04/20" }));
        await Event(lathe, sale with { Date = "1398/05/10" });
        dto = await Get(lathe);
        var sold = Assert.Single(dto.Events, e => e.Kind == AssetDocKind.Sale);
        Assert.Equal((AssetStatus.Out, 100_000m), (dto.Status, sold.Gain));
        var saleVoucher = await Voucher(sold.Voucher!.VoucherId);
        Assert.Equal((400_000m, 981_000m, -1_200_000m, -81_000m, -100_000m), (saleVoucher["1103"], saleVoucher["2511"], saleVoucher["1003"], saleVoucher["5141"], saleVoucher["6501"]));
        var lastRun = (await db.Run<DepreciationService, List<DepreciationPeriodDto>>(s => s.PeriodsAsync(year, default)))[3];
        await Assert.ThrowsAsync<DomainException>(() => db.Run<DepreciationService>(s => s.DeleteLastAsync(lastRun.RunId!.Value, default)));
        Assert.Equal(2, Assert.Single(await Run(5)).AssetCount); // دارایی فروخته‌شده دیگر استهلاک ندارد

        // خرید و فروش نسیه در فاکتورهای باز خزانه‌داری
        var types = await db.Run<TreasurySetupService, List<TransactionTypeDto>>(s => s.GetTypesAsync(null, false, default));
        async Task<OpenInvoiceDto> Open(SettlementSource source, string type) =>
            Assert.Single(await db.Run<SettlementService, List<OpenInvoiceDto>>(s => s.OpenAsync(source, person, types.Single(t => t.Title == type).Id, null, default)));
        var payable = await Open(SettlementSource.Payment, "پرداخت سایر بدهی‌ها");
        var receivable = await Open(SettlementSource.Receipt, "سایر دریافت‌ها");
        Assert.Equal((InvoiceKind.AssetPurchase, 1_308_000m, InvoiceKind.AssetSale, 981_000m), (payable.Kind, payable.Remaining, receivable.Kind, receivable.Remaining));

        Assert.Equal(types.Single(t => t.Title == "پرداخت سایر بدهی‌ها").Id, await db.Run<SettlementService, short?>(s => s.TypeForAsync(InvoiceKind.AssetPurchase, payable.Id, default)));

        // گزارش‌ها: گردش گروه ماشین‌آلات بسته شده و دفتر با دارایی‌ها یکی است (میز اول دوره سند افتتاحیه ندارد)
        Task<ReportTable> Report(string type) => db.Run<AssetReportService, ReportTable>(s => s.RunAsync(type, new AssetReportFilter("1398/01/01", "1398/12/29"), default));
        var movement = (await Report("movement")).Rows.Single(r => ((string)r["title"]!).StartsWith("ماشین‌آلات"));
        Assert.Equal((0m, 1_200_000m, 1_200_000m, 0m), (movement["cost0"], movement["add"], movement["out"], movement["cost1"]));
        Assert.Equal((400_000m, 400_000m, 0m), (movement["depr"], movement["accout"], movement["book"]));
        var ledger = (await Report("ledger")).Rows;
        Assert.DoesNotContain(ledger, r => (string)r["code"]! is "1003" or "1103" && (decimal)r["diff"]! != 0);
        Assert.Equal(-400_000m, ledger.Single(r => (string)r["code"]! == "1106")["diff"]);
        Assert.All(AssetReportService.Types, t => Assert.NotNull(Report(t.Key).GetAwaiter().GetResult()));

        // حذف فروش، دارایی را برمی‌گرداند؛ پشتیبان دیتابیس
        await db.Run<DepreciationService>(async s => await s.DeleteLastAsync((await s.PeriodsAsync(year, default))[4].RunId!.Value, default));
        await db.Run<AssetService>(s => s.DeleteDocAsync(sold.Id, default));
        Assert.Equal(AssetStatus.InUse, (await Get(lathe)).Status);
        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand($"UPDATE ast.DepreciationLines SET Amount = 2000 WHERE AssetId = {chair}", c);
        Assert.Equal(50370, (await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync())).Number);

        // دارایی این سال نماند: محاسبه استهلاک تست‌های دیگر از اولین ماه محاسبه‌نشده همه دارایی‌ها شروع می‌شود
        while ((await db.Run<DepreciationService, List<DepreciationPeriodDto>>(s => s.PeriodsAsync(year, default))).LastOrDefault(p => p.RunId is not null) is { } run)
            await db.Run<DepreciationService>(s => s.DeleteLastAsync(run.RunId!.Value, default));
        foreach (var e in (await Get(lathe)).Events) await db.Run<AssetService>(s => s.DeleteDocAsync(e.Id, default));
        foreach (var id in new[] { lathe, desk, chair, drill }) await db.Run<AssetService>(s => s.DeleteAsync(id, default));
    }

    [Fact]
    public async Task Import_is_all_or_nothing()
    {
        if (!db.Enabled) return;
        var group = (await db.Run<AssetGroupService, List<AssetGroupDto>>(s => s.GetAllAsync(false, default))).Single(g => g.Title == "زمین").Id;
        SaveAssetRequest Land(string code, decimal cost) => new(code, $"زمین {code}", group, DepreciationMethod.None, null, null, 0, "1390/01/05", null, AssetFunding.Opening, cost, OpeningDate: "1398/01/01");
        var bad = await db.Run<AssetService, List<string?>>(s => s.ImportAsync([Land("L-1", 100), Land("L-1", 100), Land("L-2", 0)], true, default));
        Assert.Equal([false, true, true], bad.Select(e => e is not null));
        Assert.DoesNotContain(await db.Run<AssetService, List<AssetListItemDto>>(s => s.ListAsync("L-", null, null, true, default)), a => a.Code == "L-1");
        Assert.All(await db.Run<AssetService, List<string?>>(s => s.ImportAsync([Land("L-1", 100), Land("L-2", 200)], true, default)), Assert.Null);
        var list = await db.Run<AssetService, List<AssetListItemDto>>(s => s.ListAsync("L-", null, null, true, default));
        Assert.Equal([100m, 200m], list.Select(a => a.Book));
        foreach (var a in list) await db.Run<AssetService>(s => s.DeleteAsync(a.Id, default));
    }
}
