using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Vouchers;
using Erp.Accounting.Domain.FiscalYears;
using Erp.Accounting.Domain.Vouchers;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Database;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Inventory.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Erp.Treasury.Application;
using Erp.Treasury.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Accounting.Tests.Sql;

/// <summary>چند کاربر هم‌زمان: شماره‌گذاری نوبتی، جلوگیری از بازنویسی بی‌صدا، و سند انبار در دوره قفل. سال ۱۳۹۵.</summary>
[Collection(SqlCollection.Name)]
public class ConcurrencyTests(SqlFixture db)
{
    private static short _year;

    private async Task<short> YearAsync() =>
        _year != 0 ? _year : _year = await db.Run<FiscalYearService, short>(s => s.CreateAsync(1395, 1, default));

    private async Task<int> PersonAsync(string last, string role)
    {
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        return await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest
        {
            Kind = PersonKind.Natural, FirstName = "هم‌زمان", LastName = last, RoleIds = [roles.Single(r => r.Code == role).Id]
        }, default));
    }

    private static VoucherLineRequest L(string account, decimal d, decimal c) => new(account, null, d, c);

    /// <summary>یک عملیات با نسخه‌ای که فرم دیده است (همان کاری که Backend.Run با expected می‌کند).</summary>
    private async Task RunAs<TService>(RecordVersion seen, Func<TService, Task> operation) where TService : notnull
    {
        await using var scope = db.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<RecordVersions>().Expect(seen);
        await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private Task<RecordVersion> Seen(string entity, long id) => db.Run<RecordVersions, RecordVersion>(v => v.ReadAsync(entity, id, default));

    [Fact]
    public async Task Simultaneous_saves_all_succeed_with_consecutive_numbers()
    {
        if (!db.Enabled) return;
        var year = await YearAsync();
        var customer = await PersonAsync("شماره", RoleCodes.Customer);
        var box = await db.Run<TreasurySetupService, int>(s => s.SaveCashBoxAsync(null, new SaveCashBoxRequest("صندوق هم‌زمان", true, null), default));
        var type = (await db.Run<TreasurySetupService, List<TransactionTypeDto>>(s => s.GetTypesAsync(null, false, default))).Single(t => t.Title == "دریافت از مشتری").Id;

        var receipts = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => db.Run<ReceiptService, long>(s => s.CreateAsync(
            new SaveReceiptPaymentRequest("1395/02/01", customer, type, null, [new TreasuryLineRequest(Instrument.Cash, box, null, 1000 * i)]), default))));
        var numbers = new List<int>();
        foreach (var id in receipts) numbers.Add((await db.Run<ReceiptService, ReceiptPaymentDto>(s => s.GetAsync(id, default))).DocNo);
        Assert.Equal(Enumerable.Range(numbers.Min(), 8), numbers.Order());

        var vouchers = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => db.Run<VoucherService, long>(s => s.CreateAsync(
            new SaveVoucherRequest(year, "1395/02/02", null, [L("7001", i, 0), L("6001", 0, i)]), default))));
        var temp = new List<int>();
        foreach (var id in vouchers) temp.Add((await db.Run<VoucherService, VoucherDto>(s => s.GetAsync(id, default))).TempNo);
        Assert.Equal(Enumerable.Range(temp.Min(), 8), temp.Order());

        foreach (var id in vouchers) await db.Run<VoucherService>(s => s.MarkTemporaryAsync(id, default));
        var permanent = await Task.WhenAll(vouchers.Select(id => db.Run<VoucherService, int>(s => s.MarkPermanentAsync(id, default))));
        Assert.Equal(Enumerable.Range(1, 8), permanent.Order());

        // تفصیلی اشخاص هم کد پشت سر هم می‌گیرد
        await Task.WhenAll(Enumerable.Range(1, 6).Select(i => PersonAsync($"کد {i}", RoleCodes.Supplier)));
    }

    [Fact]
    public async Task Saving_a_stale_form_is_refused_and_keeps_the_other_change()
    {
        if (!db.Enabled) return;
        var year = await YearAsync();
        SaveVoucherRequest Request(string text, decimal amount) => new(year, "1395/03/01", text, [L("7001", amount, 0), L("6001", 0, amount)]);
        var id = await db.Run<VoucherService, long>(s => s.CreateAsync(Request("اول", 100), default));

        var (ali, sara) = (await Seen("Voucher", id), await Seen("Voucher", id));
        await RunAs<VoucherService>(ali, s => s.UpdateAsync(id, Request("نسخه علی", 200), default));
        Assert.True(await db.Run<RecordVersions, bool>(v => v.IsStaleAsync(sara, default)));

        var error = await Assert.ThrowsAsync<DomainException>(() => RunAs<VoucherService>(sara, s => s.UpdateAsync(id, Request("نسخه سارا", 300), default)));
        Assert.Contains("تغییر داده است", error.Message);
        await Assert.ThrowsAsync<DomainException>(() => RunAs<VoucherService>(sara, s => s.DeleteAsync(id, default)));
        await Assert.ThrowsAsync<DomainException>(() => RunAs<VoucherService>(sara, s => s.MarkTemporaryAsync(id, default)));
        var kept = await db.Run<VoucherService, VoucherDto>(s => s.GetAsync(id, default));
        Assert.Equal(("نسخه علی", 200m), (kept.Description, kept.Lines[0].Debit));

        // با نسخه تازه ذخیره می‌شود و فرم دیگر روی نتیجه اثر ندارد
        await RunAs<VoucherService>(await Seen("Voucher", id), s => s.UpdateAsync(id, Request("نسخه سارا", 300), default));

        // دقیقاً هم‌زمان: فقط یکی
        var seen = await Seen("Voucher", id);
        var results = await Task.WhenAll(Enumerable.Range(1, 5).Select(async i =>
        {
            try { await RunAs<VoucherService>(seen, s => s.UpdateAsync(id, Request($"هم‌زمان {i}", i), default)); return true; }
            catch (Exception e) when (e is DomainException or Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException) { return false; }
        }));
        Assert.Single(results, r => r);
    }

    [Fact]
    public async Task Person_without_row_version_column_is_protected_too()
    {
        if (!db.Enabled) return;
        var id = await PersonAsync("نسخه", RoleCodes.Customer);
        var seen = await Seen("Person", id);
        Assert.True(seen.Version > 0);
        var role = (await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default))).Single(r => r.Code == RoleCodes.Customer).Id;
        SavePersonRequest Edit(string notes) => new() { Kind = PersonKind.Natural, FirstName = "هم‌زمان", LastName = "نسخه", Notes = notes, RoleIds = [role] };
        await RunAs<PersonService>(seen, s => s.UpdateAsync(id, Edit("یک"), default));
        var error = await Assert.ThrowsAsync<DomainException>(() => RunAs<PersonService>(seen, s => s.UpdateAsync(id, Edit("دو"), default)));
        Assert.Contains("تغییر داده است", error.Message);
    }

    [Fact]
    public async Task Stock_documents_follow_the_fiscal_period_lock()
    {
        if (!db.Enabled) return;
        var year = await YearAsync();
        var supplier = await PersonAsync("انبار", RoleCodes.Supplier);
        var group = (await db.Run<ItemGroupService, List<ItemGroupDto>>(s => s.GetAllAsync(false, default))).Single(g => g.Title == "کالای بازرگانی").Id;
        var unit = (await db.Run<ItemService, List<ItemUnitDto>>(s => s.GetUnitsAsync(default)))[0].Id;
        var item = await db.Run<ItemService, int>(s => s.CreateAsync(new SaveItemRequest(null, "کالای دوره قفل", group, unit, CategoryId: 5), default));
        var warehouse = await db.Run<WarehouseService, int>(s => s.CreateAsync(new SaveWarehouseRequest("95", "انبار دوره قفل"), default));
        SaveStockDocRequest Request(string date) => new(StockDocType.PurchaseReceipt, date, warehouse, supplier, null, [new StockLineRequest(item, 5)]);
        var id = await db.Run<StockDocService, long>(s => s.CreateAsync(Request("1395/05/10"), default));
        Task Set(PeriodStatus status) => db.Run<FiscalYearService>(s => s.SetPeriodStatusAsync(year, 5, status, default));

        await Set(PeriodStatus.Locked);
        async Task Refused(Func<StockDocService, Task> op) =>
            Assert.Contains("مرداد 1395» باز نیست", (await Assert.ThrowsAsync<DomainException>(() => db.Run(op))).Message);
        await Refused(s => s.CreateAsync(Request("1395/05/11"), default));
        await Refused(s => s.UpdateAsync(id, Request("1395/06/01"), default));
        await Refused(s => s.DeleteAsync(id, default));

        // پشتیبان دیتابیس، و آزاد بودن نوشتن بها
        async Task Sql(string sql)
        {
            await using var c = new SqlConnection(SqlFixture.ConnectionString);
            await c.OpenAsync();
            await using var cmd = new SqlCommand(sql, c);
            await cmd.ExecuteNonQueryAsync();
        }
        foreach (var sql in new[] { $"UPDATE inv.StockDocs SET DocDate = '2016-10-01' WHERE Id = {id}", $"UPDATE inv.StockDocLines SET Quantity = 6 WHERE DocId = {id}", $"DELETE inv.StockDocs WHERE Id = {id}" })
            Assert.Equal(50345, (await Assert.ThrowsAsync<SqlException>(() => Sql(sql))).Number);
        await Sql($"UPDATE inv.StockDocLines SET UnitCost = 1, Amount = 5 WHERE DocId = {id}");

        await Set(PeriodStatus.Open);
        await db.Run<StockDocService>(s => s.UpdateAsync(id, Request("1395/06/01"), default));
        await db.Run<StockDocService>(s => s.DeleteAsync(id, default));
    }
}
