using Erp.Accounting.Application;
using Erp.Accounting.Application.Abstractions;
using Erp.Accounting.Application.Details;
using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Reports;
using Erp.Accounting.Application.Vouchers;
using Erp.Accounting.Domain.Vouchers;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Erp.Treasury.Application;
using Erp.Treasury.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Accounting.Tests.Sql;

/// <summary>یادآوری‌های ماژول‌ها (IReminderSource) و روند ماهانه صفحه نخست با تاریخ ثابت.</summary>
[Collection(SqlCollection.Name)]
public class ReminderTests(SqlFixture db)
{
    private sealed class Clock(string persianDate) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => new(PersianDate.Parse(persianDate).ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
    }

    [Fact]
    public async Task Cheques_and_guarantees_are_reminded_before_and_after_due()
    {
        if (!db.Enabled) return;
        await db.Run<FiscalYearService, short>(s => s.CreateAsync(1397, 1, default));
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        var customer = await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest
        {
            Kind = PersonKind.Natural, FirstName = "مشتری", LastName = "یادآوری", RoleIds = [roles.Single(r => r.Code == RoleCodes.Customer).Id]
        }, default));
        var box = await db.Run<TreasurySetupService, int>(s => s.SaveCashBoxAsync(null, new SaveCashBoxRequest("صندوق یادآوری", true, null), default));
        var bank = await db.Run<TreasurySetupService, int>(s => s.SaveBankAccountAsync(null,
            new SaveTreasuryBankAccountRequest("بانک یادآوری", null, null, "77", null, BankAccountKind.Current, true, null), default));
        var type = (await db.Run<TreasurySetupService, List<TransactionTypeDto>>(s => s.GetTypesAsync(null, false, default))).Single(t => t.Title == "دریافت از مشتری").Id;
        TreasuryLineRequest Cheque(string serial, string due, decimal amount) =>
            new(Instrument.Cheque, box, null, amount, Cheque: new ChequeInput(serial, null, due));
        await db.Run<ReceiptService, long>(s => s.CreateAsync(new SaveReceiptPaymentRequest("1397/02/01", customer, type, "تست",
            [Cheque("R-1", "1397/03/01", 1000), Cheque("R-2", "1397/03/14", 2000), Cheque("R-3", "1397/03/16", 3000), Cheque("R-4", "1397/04/20", 4000)]), default));
        await db.Run<InstrumentService, int>(s => s.SaveBankGuaranteeAsync(null,
            new SaveBankGuaranteeRequest(bank, "G-77", 5000, "1397/01/10", "1397/03/25", null, null), default));

        async Task<List<Reminder>> Get(string today, params string[] permissions)
        {
            var access = new Restricted(1, permissions).Limit(ScopeKind.CashBox, box).Limit(ScopeKind.BankAccount, bank);
            return await db.Run<ITreasuryDbContext, List<Reminder>>(c => new TreasuryReminders(c, access, new Clock(today)).GetAsync(default));
        }

        var cheques = await Get("1397/03/10", TreasuryPermissions.Reports);
        Assert.Equal(["/treasury/reports/cheques-in", "/treasury/reports/cheques-in"], cheques.Select(r => r.Url));
        Assert.True(cheques[0].Overdue && cheques[0].Text.StartsWith("1 چک دریافتنی سررسیدش گذشته") && cheques[0].Text.Contains("1,000"));
        Assert.True(!cheques[1].Overdue && cheques[1].Text.StartsWith("2 چک دریافتنی تا 7 روز") && cheques[1].Text.Contains("5,000"));

        var guarantee = Assert.Single(await Get("1397/03/10", TreasuryPermissions.InstrumentView));
        Assert.False(guarantee.Overdue);
        Assert.True(Assert.Single(await Get("1397/03/26", TreasuryPermissions.InstrumentView)).Overdue);
        Assert.Empty(await Get("1397/01/20", TreasuryPermissions.InstrumentView));
        Assert.Empty(await Get("1397/03/10", TreasuryPermissions.ReceiptView)); // بدون مجوز صفحه مقصد
    }

    [Fact]
    public async Task Home_trend_is_continuous_across_years_and_old_vouchers_are_reminded()
    {
        if (!db.Enabled) return;
        var y1 = await db.Run<FiscalYearService, short>(s => s.CreateAsync(1401, 1, default));
        var y2 = await db.Run<FiscalYearService, short>(s => s.CreateAsync(1402, 1, default));
        await db.Run<TreasurySetupService, int>(s => s.SaveCashBoxAsync(null, new SaveCashBoxRequest("صندوق روند", true, null), default));
        var cash = (await db.Run<DetailService, List<DetailAccountDto>>(s => s.SearchAsync((short?)null, "صندوق روند", default))).Single().Code;

        async Task Voucher(short year, string date, VoucherType type, bool temporary, params VoucherLineRequest[] lines)
        {
            var id = await db.Run<VoucherService, long>(s => s.CreateAsync(new SaveVoucherRequest(year, date, "روند", [.. lines], type), default));
            if (temporary) await db.Run<VoucherService>(s => s.MarkTemporaryAsync(id, default));
        }
        VoucherLineRequest Cash(decimal d, decimal c) => new("2801", [cash], d, c);
        VoucherLineRequest L(string account, decimal d, decimal c) => new(account, null, d, c);
        await Voucher(y1, "1401/11/10", VoucherType.Normal, true, Cash(1000, 0), L("6001", 0, 1000));
        await Voucher(y1, "1401/12/05", VoucherType.Normal, true, L("7001", 300, 0), Cash(0, 300));
        await Voucher(y2, "1402/01/01", VoucherType.Opening, true, Cash(700, 0), L("3701", 0, 700));
        await Voucher(y2, "1402/02/10", VoucherType.Normal, true, Cash(500, 0), L("6001", 0, 500));
        await Voucher(y2, "1402/02/11", VoucherType.Normal, false, Cash(9, 0), L("6001", 0, 9)); // پیش‌نویس در روند نمی‌آید

        var home = await db.Run<IAccountingDbContext, DashboardDto>(c => new DashboardService(c, new Clock("1402/02/20"), new FullAccess()).GetAsync(default));
        Assert.Equal(
        [
            new("بهمن 1401", 1000, 0, 1000), new("اسفند 1401", 0, 300, 700), new("فروردین 1402", 0, 0, 700), new("اردیبهشت 1402", 500, 0, 1200),
        ], home.Trend);
        Assert.Equal(home.Kpis.Single(k => k.Key == "cash").Amount, home.Trend[^1].Cash);

        var access = new Restricted(1, AccountingPermissions.VoucherView, AccountingPermissions.FiscalView).Limit(ScopeKind.FiscalYear, y1, y2);
        Task<List<Reminder>> Get(string today) =>
            db.Run<IAccountingDbContext, List<Reminder>>(c => new AccountingReminders(c, access, new Clock(today)).GetAsync(default));
        var spring = await Get("1402/03/05");
        Assert.Contains(spring, r => r.Overdue && r.Text.StartsWith("1 سند ماه‌های قبل هنوز پیش‌نویس"));
        Assert.Contains(spring, r => r.Text.StartsWith("4 سند ماه‌های قبل هنوز موقت"));
        Assert.Contains(spring, r => r.Text.StartsWith("سال مالی 1401 تمام شده"));
        Assert.DoesNotContain(spring, r => r.Text.Contains("سال بعد"));
        Assert.Contains(await Get("1402/12/15"), r => r.Text.StartsWith("سال مالی 1402 در 1402/12/29 تمام می‌شود"));
    }

    [Fact]
    public async Task Every_module_source_answers_and_hides_topics_without_permission()
    {
        if (!db.Enabled) return;
        await using var scope = db.Services.CreateAsyncScope();
        var sources = scope.ServiceProvider.GetServices<IReminderSource>().ToList();
        Assert.Equal(11, sources.Count);
        foreach (var source in sources)
        {
            var kinds = source.Kinds.Select(k => k.Key).ToHashSet();
            Assert.NotEmpty(kinds);
            Assert.All(await source.GetAsync(default), r => Assert.Contains(r.Kind, kinds));
        }
        // کارتابل مال هر کاربر است و مجوز نمی‌خواهد؛ کسی که کاری ندارد چیزی نمی‌گیرد
        using var _ = TestAccess.As(new Restricted(99));
        foreach (var source in sources)
        {
            if (source is Erp.Forms.Application.ProcessReminders) Assert.NotEmpty(source.Kinds);
            else Assert.Empty(source.Kinds);
            Assert.Empty(await source.GetAsync(default));
        }
    }
}
