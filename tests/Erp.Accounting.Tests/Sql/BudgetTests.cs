using Erp.Accounting.Application;
using Erp.Accounting.Application.Budgets;
using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Vouchers;
using Erp.Accounting.Domain.Budgets;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Costing.Application;
using Erp.Costing.Application.Centers;
using Erp.Costing.Application.Factors;
using Erp.Costing.Application.Setup;
using Erp.Costing.Contracts;
using Erp.Expenses.Application;
using Erp.Expenses.Domain;
using Erp.Forms.Application;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Accounting.Tests.Sql;

/// <summary>بودجه: تصویب، اصلاحیه، کنترل هنگام ثبت و گزارش (سال ۱۴۰۹).</summary>
[Collection(SqlCollection.Name)]
public class BudgetTests(SqlFixture db)
{
    [Fact]
    public async Task Budget_is_approved_controls_expenses_and_reports()
    {
        if (!db.Enabled) return;
        var year = (await db.Run<FiscalYearService, List<FiscalYearDto>>(s => s.GetAllAsync(default))).FirstOrDefault(y => y.Title == "1409")?.Id // با AccessAndAuditTests مشترک است
                   ?? await db.Run<FiscalYearService, short>(s => s.CreateAsync(1409, 1, default));
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        var supplier = await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest { Kind = PersonKind.Natural, FirstName = "پیمانکار", LastName = "بودجه", RoleIds = [roles.Single(r => r.Code == RoleCodes.Supplier).Id] }, default));
        var types = await db.Run<CostSetupService, List<CostCenterTypeDto>>(s => s.GetCenterTypesAsync(true, default));
        Task<int> Center(string title) => db.Run<CostCenterService, int>(s => s.CreateAsync(new SaveCostCenterRequest { Title = title, CenterTypeId = types.First(t => t.Function == CostFunction.Admin && t.IsSystem).Id }, default));
        var (office, branch) = (await Center("دفتر بودجه"), await Center("شعبه بودجه"));
        var factors = await db.Run<CostFactorService, List<CostFactorDto>>(s => s.SearchAsync(null, null, true, default));
        var rent = factors.Single(f => f.Title == "اجاره مکان").Id;
        var repair = factors.Single(f => f.Title == "تعمیر و نگهداری ماشین‌آلات و تجهیزات").Id;

        Task<long> Spend(string date, int factor, int center, decimal amount) => db.Run<ExpenseInvoiceService, long>(s => s.CreateAsync(
            new SaveExpenseInvoiceRequest(date, supplier, PayableKind.Trade, null, null, "بودجه", [new ExpenseLineRequest(factor, center, amount)]), default));
        async Task Sell(string date, decimal amount)
        {
            var id = await db.Run<VoucherService, long>(s => s.CreateAsync(new SaveVoucherRequest(year, date, "فروش", [new("2901", null, amount, 0), new("6001", null, 0, amount)]), default));
            await db.Run<VoucherService>(s => s.MarkTemporaryAsync(id, default));
        }

        // پیش از بودجه: خرج دفتر ۱۰۰ در فروردین
        await Spend("1409/01/15", rent, office, 100);
        await Sell("1409/01/20", 5000);
        var options = await db.Run<BudgetService, BudgetOptionsDto>(s => s.OptionsAsync(default));
        var rentAccount = options.Accounts.Single(a => a.Code == "8480");
        var revenue = options.Accounts.Single(a => a.Code == "60");
        Assert.Equal((BudgetSide.Income, BudgetSide.Cost, BudgetSide.IncomeCut, BudgetSide.CostCut), (revenue.Side, rentAccount.Side, options.Accounts.Single(a => a.Code == "6301").Side, options.Accounts.Single(a => a.Code == "7602").Side));
        var officeDetail = options.Centers.Single(c => c.Title == "دفتر بودجه").Id;
        var branchDetail = options.Centers.Single(c => c.Title == "شعبه بودجه").Id;
        var rentDetail = options.Factors.Single(f => f.Title == "اجاره مکان").Id;
        List<decimal> Even(decimal month) => [.. Enumerable.Repeat(month, 12)];
        SaveBudgetRequest Request(BudgetControl control, params BudgetLineRequest[] lines) => new(year, "بودجه آزمون", control, BudgetBasis.ToDate, null, [.. lines]);
        BudgetLineRequest[] rows =
        [
            new(rentAccount.Id, null, null, null, Even(1000)),               // کل معین
            new(rentAccount.Id, officeDetail, rentDetail, "اجاره دفتر", Even(200)), // دقیق‌تر
            new(revenue.Id, null, null, null, Even(4000)),
        ];
        var other = await db.Run<BudgetService, int>(s => s.CreateAsync(Request(BudgetControl.None, rows[0]), default));
        await db.Run<BudgetService>(s => s.ApproveAsync(other, default));
        var id = await db.Run<BudgetService, int>(s => s.CreateAsync(Request(BudgetControl.Block, rows), default));
        await db.Run<BudgetService>(s => s.UpdateAsync(id, Request(BudgetControl.Block, rows[1], rows[0], rows[2]), default)); // عوض شدن ترتیب
        await db.Run<BudgetService>(s => s.ApproveAsync(id, default));
        var list = (await db.Run<BudgetService, List<BudgetListItemDto>>(s => s.ListAsync(default))).Where(b => b.FiscalYearId == year).ToList();
        Assert.Equal([(id, BudgetStatus.Approved), (other, BudgetStatus.Archived)], list.Select(b => (b.Id, b.Status)));
        Assert.Equal((48000m, 14400m), (list[0].Revenue, list[0].Expense));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<BudgetService>(s => s.DeleteAsync(id, default)));

        // کنترل: دفتر تا پایان اردیبهشت ۴۰۰ دارد و ۱۰۰ خرج کرده
        using (TestAccess.As(new Restricted(5, ExpensePermissions.Create, ExpensePermissions.View)))
        {
            await Spend("1409/02/10", rent, office, 300);
            var error = await Assert.ThrowsAsync<DomainException>(() => Spend("1409/02/11", rent, office, 1));
            Assert.Contains("400", error.Message);
            Assert.Contains("401", error.Message);
            await Spend("1409/02/12", rent, branch, 1500);   // ردیف کل معین (تا اردیبهشت ۲۰۰۰)، نه ردیف دفتر
            await Spend("1409/02/12", repair, branch, 500);  // عامل دیگر همان معین هم از همان ردیف
            await Assert.ThrowsAsync<DomainException>(() => Spend("1409/02/12", repair, branch, 1));
        }
        // هزینه بی‌ردیف: آزاد، تا وقتی کنترلش روشن شود
        var interest = factors.Single(f => f.Title == "سود تضمین‌شده و کارمزد تسهیلات").Id;
        using (TestAccess.As(new Restricted(5, ExpensePermissions.Create, ExpensePermissions.View))) await Spend("1409/03/01", interest, office, 7);
        await db.Run<BudgetService>(s => s.UpdateAsync(id, Request(BudgetControl.Block) with { Lines = null, ControlUnbudgeted = true }, default));
        using (TestAccess.As(new Restricted(5, ExpensePermissions.Create, ExpensePermissions.View)))
            Assert.Contains("ردیف بودجه ندارد", (await Assert.ThrowsAsync<DomainException>(() => Spend("1409/03/01", interest, office, 7))).Message);

        // دارنده مجوز، با تأیید
        await using (var scope = db.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<Confirmations>().Interactive = true;
            var service = scope.ServiceProvider.GetRequiredService<ExpenseInvoiceService>();
            await Assert.ThrowsAsync<ConfirmationRequiredException>(() => service.CreateAsync(new SaveExpenseInvoiceRequest("1409/02/13", supplier, PayableKind.Trade, null, null, "بودجه", [new ExpenseLineRequest(rent, office, 1)]), default));
        }

        // جابه‌جایی از خرداد به اردیبهشت، و متممی که ردیف را منفی می‌کند رد می‌شود
        var budget = await db.Run<BudgetService, BudgetDto>(s => s.GetAsync(id, default));
        var officeLine = budget.Lines.Single(l => l.CenterId == officeDetail).Id;
        SaveBudgetChangeRequest Change(BudgetChangeKind kind, params BudgetChangeLineInput[] lines) => new(id, "1409/02/15", kind, "آزمون", [.. lines]);
        var move = await db.Run<BudgetChangeService, int>(s => s.CreateAsync(Change(BudgetChangeKind.Transfer, new(officeLine, 3, -150), new(officeLine, 2, 150)), default));
        using (TestAccess.As(new Restricted(5, ExpensePermissions.Create, ExpensePermissions.View, AccountingPermissions.BudgetView)))
        {
            await Assert.ThrowsAsync<DomainException>(() => Spend("1409/02/14", rent, office, 100)); // هنوز تأیید نشده
            await Assert.ThrowsAnyAsync<Exception>(() => db.Run<BudgetChangeService>(s => s.ApproveAsync(move, default)));
        }
        await db.Run<BudgetChangeService>(s => s.ApproveAsync(move, default));
        using (TestAccess.As(new Restricted(5, ExpensePermissions.Create, ExpensePermissions.View))) await Spend("1409/02/14", rent, office, 100);
        var cut = await db.Run<BudgetChangeService, int>(s => s.CreateAsync(Change(BudgetChangeKind.Amendment, new BudgetChangeLineInput(officeLine, 3, -51)), default));
        Assert.Contains("منفی", (await Assert.ThrowsAsync<DomainException>(() => db.Run<BudgetChangeService>(s => s.ApproveAsync(cut, default)))).Message);
        await db.Run<BudgetChangeService>(s => s.DeleteAsync(cut, default));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<BudgetService>(s => s.ReturnToDraftAsync(id, default)));
        Assert.Equal(350m, (await db.Run<BudgetService, BudgetDto>(s => s.GetAsync(id, default))).Lines.Single(l => l.Id == officeLine).Final[1]);

        // گزارش: هر گردش یک بار، جهت درآمد برعکس، و سود
        Task<ReportTable> Report(string type, byte to = 2, int? center = null) => db.Run<BudgetReportService, ReportTable>(s => s.RunAsync(new BudgetReportRequest(type, id, to, center), default));
        var report = await Report("accounts");
        var cost = report.Rows.Single(r => (string?)r["code"] == "84");
        Assert.Equal((14400m, 2550m, 2500m), ((decimal)cost["year"]!, (decimal)cost["budget"]!, (decimal)cost["actual"]!));
        Assert.Equal([500m, 2000m], cost.Children!.Select(c => (decimal)c["actual"]!));
        var income = report.Rows.Single(r => (string?)r["code"] == "60");
        Assert.Equal((5000m, -3000m), ((decimal)income["actual"]!, (decimal)income["variance"]!));
        Assert.Equal(2500m, (decimal)report.Rows.Single(r => (string)r["title"]! == "سود (زیان)")["actual"]!);
        Assert.Equal(500m, (decimal)(await Report("centers", center: officeDetail)).Rows[0]["actual"]!);
        Assert.Empty((await Report("unbudgeted")).Rows);
        Assert.Equal(7m, (decimal)(await Report("unbudgeted", 3)).Rows.Single()["amount"]!);
        var monthly = (await Report("monthly")).Rows;
        Assert.Equal((100m, 2400m), ((decimal)monthly[0]["costA"]!, (decimal)monthly[1]["costA"]!));

        // ردیف تازه در بودجه مصوب، و پیشنهاد سال بعد از عملکرد
        await db.Run<BudgetService, int>(s => s.AddEmptyLineAsync(id, new BudgetLineRequest(rentAccount.Id, branchDetail, null, null, []), default));
        var suggested = await db.Run<BudgetService, List<BudgetLineDto>>(s => s.SuggestAsync(new SuggestBudgetRequest(year, null, 10, BudgetDetailLevel.Center, 50), default));
        Assert.Equal([5500m, 550m, 2200m], suggested.Select(l => l.Months.Sum()));
        Assert.Equal(110m, suggested.Single(l => l.CenterId == officeDetail).Months[0]);
        Assert.NotNull(BuiltInSubject.Find("Budget")!.Gate);
        Assert.NotNull(BuiltInSubject.Find("BudgetChange")!.Gate);
    }
}
