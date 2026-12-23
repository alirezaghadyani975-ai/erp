using Erp.Accounting.Application.Closing;
using Erp.Accounting.Application.Details;
using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Vouchers;
using Erp.Accounting.Domain.Vouchers;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Erp.Treasury.Application;
using Erp.Treasury.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Accounting.Tests.Sql;

/// <summary>آماده‌سازی پایلوت: منفی شدن صندوق و بانک (سال ۱۴۱۸) و ورود کالا از اکسل.</summary>
[Collection(SqlCollection.Name)]
public class PilotTests(SqlFixture db)
{
    /// <summary>همان کاری که رابط کاربری می‌کند: هشدار پرسیده می‌شود، و با accept کلیدش تأیید شده است.</summary>
    private async Task<T> Ask<TService, T>(Func<TService, Task<T>> operation, params string[] accept) where TService : notnull
    {
        await using var scope = db.Services.CreateAsyncScope();
        var confirmations = scope.ServiceProvider.GetRequiredService<Confirmations>();
        confirmations.Interactive = true;
        foreach (var key in accept) confirmations.Accept(key);
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    [Fact]
    public async Task Negative_cash_is_blocked_or_asked_and_balance_survives_year_closing()
    {
        if (!db.Enabled) return;
        var year = await db.Run<FiscalYearService, short>(s => s.CreateAsync(1418, 1, default));
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        var person = await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest
        {
            Kind = PersonKind.Natural, FirstName = "طرف", LastName = "صندوق منفی",
            RoleIds = [.. roles.Where(r => r.Code is RoleCodes.Customer or RoleCodes.Supplier).Select(r => r.Id)]
        }, default));
        var types = await db.Run<TreasurySetupService, List<TransactionTypeDto>>(s => s.GetTypesAsync(null, false, default));
        short Type(string title) => types.Single(t => t.Title == title).Id;
        var strict = await db.Run<TreasurySetupService, int>(s => s.SaveCashBoxAsync(null, new SaveCashBoxRequest("صندوق سخت‌گیر", true, null, NegativePolicy.Block), default));
        var soft = await db.Run<TreasurySetupService, int>(s => s.SaveCashBoxAsync(null, new SaveCashBoxRequest("صندوق هشدار", true, null), default));
        SaveReceiptPaymentRequest Doc(string type, string date, int box, decimal amount) =>
            new(date, person, Type(type), null, [new TreasuryLineRequest(Instrument.Cash, box, null, amount)]);
        SaveReceiptPaymentRequest In(string date, int box, decimal amount) => Doc("دریافت از مشتری", date, box, amount);
        SaveReceiptPaymentRequest Out(string date, int box, decimal amount) => Doc("پرداخت به تأمین‌کننده", date, box, amount);

        // ممنوع: بیشتر از موجودی، یا پیش از تاریخ دریافت؛ سند و فرم هیچ‌کدام نمی‌ماند
        var receipt = await Ask<ReceiptService, long>(s => s.CreateAsync(In("1418/02/10", strict, 1000), default));
        var error = await Assert.ThrowsAsync<DomainException>(() => Ask<PaymentService, long>(s => s.CreateAsync(Out("1418/02/11", strict, 1500), default)));
        Assert.Contains("صندوق سخت‌گیر", error.Message);
        Assert.Contains("منفی 500", error.Message);
        await Assert.ThrowsAsync<DomainException>(() => Ask<PaymentService, long>(s => s.CreateAsync(Out("1418/02/09", strict, 100), default)));
        await Ask<PaymentService, long>(s => s.CreateAsync(Out("1418/02/11", strict, 900), default));
        // حذف دریافتی که خرج شده هم مانده را منفی می‌کند
        await Assert.ThrowsAsync<DomainException>(() => Ask<ReceiptService, int>(async s => { await s.DeleteAsync(receipt, default); return 0; }));
        Assert.Equal(100m, (await db.Run<TreasurySetupService, List<CashBoxDto>>(s => s.GetCashBoxesAsync(false, default))).Single(b => b.Id == strict).Balance);

        // هشدار: اول پرسیده می‌شود، با تأیید ثبت می‌شود، و سندی که مانده منفی را بهتر می‌کند سؤالی ندارد
        var ask = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => Ask<PaymentService, long>(s => s.CreateAsync(Out("1418/02/11", soft, 700), default)));
        await Ask<PaymentService, long>(s => s.CreateAsync(Out("1418/02/11", soft, 700), default), ask.Key);
        await Ask<ReceiptService, long>(s => s.CreateAsync(In("1418/02/12", soft, 300), default));

        // سند دستی هم با موقت شدن همین قاعده را دارد
        var code = (await db.Run<DetailService, List<DetailAccountDto>>(s => s.SearchAsync((short?)null, "صندوق سخت‌گیر", default))).Single().Code;
        var manual = await db.Run<VoucherService, long>(s => s.CreateAsync(new SaveVoucherRequest(year, "1418/03/01", null,
            [new("7001", null, 500, 0), new("2801", [code], 0, 500)]), default));
        await Assert.ThrowsAsync<DomainException>(() => Ask<VoucherService, int>(async s => { await s.MarkTemporaryAsync(manual, default); return 0; }));
        Assert.Equal(VoucherStatus.Draft, (await db.Run<VoucherService, VoucherDto>(s => s.GetAsync(manual, default))).Status);
        await db.Run<VoucherService>(s => s.DeleteAsync(manual, default));

        // بعد از بستن سال، مانده صندوق دو بار شمرده نمی‌شود
        await db.Run<VoucherNumberingService, int>(s => s.MakePermanentAsync(year, null, default));
        await db.Run<ClosingService, ClosingStatusDto>(s => s.CloseAsync(year, default));
        var boxes = await db.Run<TreasurySetupService, List<CashBoxDto>>(s => s.GetCashBoxesAsync(false, default));
        Assert.Equal((100m, -400m), (boxes.Single(b => b.Id == strict).Balance, boxes.Single(b => b.Id == soft).Balance));
        await db.Run<ClosingService, ClosingStatusDto>(s => s.UndoAsync(year, default));
    }

    [Fact]
    public async Task Items_are_imported_all_or_nothing()
    {
        if (!db.Enabled) return;
        var group = (await db.Run<ItemGroupService, List<ItemGroupDto>>(s => s.GetAllAsync(false, default))).Single(g => g.Title == "کالای بازرگانی").Id;
        var unit = (await db.Run<ItemService, List<ItemUnitDto>>(s => s.GetUnitsAsync(default)))[0].Id;
        SaveItemRequest Item(string title, string? code = null, byte? category = 5, string? barcode = null) => new(code, title, group, unit, CategoryId: category, Barcode: barcode);

        var bad = await db.Run<ItemService, List<string?>>(s => s.ImportAsync(
            [Item("ورودی الف"), Item("ورودی ب", category: null), Item("ورودی الف"), Item("ورودی ج", barcode: "777"), Item("ورودی د", barcode: "777"), Item(" ")], true, default));
        Assert.Null(bad[0]);
        Assert.Contains("نوع کالا", bad[1]);
        Assert.Contains("ورودی الف", bad[2]);
        Assert.Null(bad[3]);
        Assert.Contains("777", bad[4]);
        Assert.NotNull(bad[5]);
        Assert.Empty(await db.Run<ItemService, List<ItemDto>>(s => s.SearchAsync("ورودی", null, null, true, default)));

        List<SaveItemRequest> rows = [Item("ورودی یک"), Item("ورودی دو", "777001"), Item("ورودی سه")];
        Assert.All(await db.Run<ItemService, List<string?>>(s => s.ImportAsync(rows, false, default)), Assert.Null);
        Assert.Empty(await db.Run<ItemService, List<ItemDto>>(s => s.SearchAsync("ورودی", null, null, true, default))); // فقط بررسی
        Assert.All(await db.Run<ItemService, List<string?>>(s => s.ImportAsync(rows, true, default)), Assert.Null);
        var saved = await db.Run<ItemService, List<ItemDto>>(s => s.SearchAsync("ورودی", null, null, true, default));
        Assert.Equal(["777001", "777002", "777003"], saved.Select(i => i.Code).Order());
        Assert.All(await db.Run<ItemService, List<string?>>(s => s.ImportAsync(rows, true, default)), Assert.NotNull); // دوباره همان فایل
        foreach (var i in saved) await db.Run<ItemService>(s => s.DeleteAsync(i.Id, default)); // کد خودکار تست‌های دیگر بزرگ نشود
    }
}
