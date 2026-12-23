using Erp.Accounting.Application.FiscalYears;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Sales.Application;
using Erp.Sales.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.Treasury.Application;
using Erp.Treasury.Contracts;
using Erp.Treasury.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Accounting.Tests.Sql;

/// <summary>حلقه فروش (سال ۱۴۰۴): تسویه فاکتور با دریافت، سقف اعتبار، لیست قیمت و پیش‌فاکتور. فاکتورها خدمت‌اند تا انبار لازم نباشد.</summary>
[Collection(SqlCollection.Name)]
public class SalesCycleTests(SqlFixture db)
{
    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static (int Service, int Box, short Receipt)? _seed;

    private async Task<(int Service, int Box, short Receipt)> SeedAsync()
    {
        await Lock.WaitAsync();
        try
        {
            if (_seed is { } s) return s;
            await db.Run<FiscalYearService, short>(x => x.CreateAsync(1404, 1, default));
            // گروه خدمتی با معین‌های کالای بازرگانی: معین درآمد خدمات (6101) پروژه می‌خواهد
            var goods = (await db.Run<ItemGroupService, List<ItemGroupDto>>(x => x.GetAllAsync(false, default))).Single(g => g.Title == "کالای بازرگانی");
            var group = await db.Run<ItemGroupService, int>(x => x.CreateAsync(new SaveItemGroupRequest("خدمت بی‌پروژه", ItemKind.Service, goods.SalesAccountId, goods.SalesReturnAccountId, null, null), default));
            var unit = (await db.Run<ItemService, List<ItemUnitDto>>(x => x.GetUnitsAsync(default)))[0].Id;
            var service = await db.Run<ItemService, int>(x => x.CreateAsync(new SaveItemRequest(null, "خدمت حلقه فروش", group, unit, VatExempt: true, SalesPrice: 100), default));
            var box = await db.Run<TreasurySetupService, int>(x => x.SaveCashBoxAsync(null, new SaveCashBoxRequest("صندوق حلقه فروش", true, null), default));
            var type = (await db.Run<TreasurySetupService, List<TransactionTypeDto>>(x => x.GetTypesAsync(null, false, default))).Single(t => t.Title == "دریافت از مشتری").Id;
            _seed = (service, box, type);
            return _seed.Value;
        }
        finally { Lock.Release(); }
    }

    private async Task<int> CustomerAsync(string name)
    {
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        return await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest
        {
            Kind = PersonKind.Natural, FirstName = "مشتری", LastName = name, RoleIds = [roles.Single(r => r.Code == RoleCodes.Customer).Id]
        }, default));
    }

    private static SaveSalesInvoiceRequest Invoice(int customer, int service, string date, decimal price, string? due = null, long? quote = null) =>
        new(date, customer, TaxInvoiceType.WithBuyer, SettlementMethod.Credit, null, null, null, [new SalesLineRequest(service, 1, price)], due, quote);

    private Task<long> Sell(int customer, int service, string date, decimal price, string? due = null) =>
        db.Run<SalesInvoiceService, long>(s => s.CreateAsync(Invoice(customer, service, date, price, due), default));

    private async Task<decimal> Remaining(long invoice)
    {
        var x = await db.Run<SalesInvoiceService, SalesInvoiceDto>(s => s.GetAsync(invoice, default));
        return x.Due - x.Settled;
    }

    [Fact]
    public async Task Receipts_settle_invoices_and_stay_consistent_with_later_changes()
    {
        if (!db.Enabled) return;
        var (service, box, type) = await SeedAsync();
        var (ali, sara) = (await CustomerAsync("تسویه الف"), await CustomerAsync("تسویه ب"));
        var first = await Sell(ali, service, "1404/02/01", 1000, "1404/03/01");
        var second = await Sell(ali, service, "1404/02/02", 2000);
        var foreign = await Sell(sara, service, "1404/02/02", 500);

        SaveReceiptPaymentRequest Cash(decimal amount, params SettlementInput[] lines) =>
            new("1404/02/10", ali, type, null, [new TreasuryLineRequest(Instrument.Cash, box, null, amount)], false, lines.Length == 0 ? null : [.. lines]);
        SettlementInput For(long invoice, decimal amount) => new(InvoiceKind.Sales, invoice, amount);

        var receipt = await db.Run<ReceiptService, long>(s => s.CreateAsync(Cash(1500, For(first, 1000), For(second, 500)), default));
        Assert.Equal((0m, 1500m), (await Remaining(first), await Remaining(second)));

        // بیشتر از مانده فاکتور، بیشتر از مبلغ دریافت، فاکتور مشتری دیگر؛ هیچ‌کدام دریافت را هم ثبت نمی‌کند
        foreach (var bad in new[] { Cash(5000, For(second, 1600)), Cash(100, For(second, 200)), Cash(500, For(foreign, 500)) })
            await Assert.ThrowsAsync<DomainException>(() => db.Run<ReceiptService, long>(s => s.CreateAsync(bad, default)));

        // دریافت کمتر شد: تسویه‌ای که جا ندارد از آخرین فاکتور برداشته می‌شود
        await db.Run<ReceiptService>(s => s.UpdateAsync(receipt, Cash(1200), default));
        Assert.Equal((0m, 1800m), (await Remaining(first), await Remaining(second)));

        // برگشت از فروش فاکتور تسویه‌شده، پولش را آزاد می‌کند
        var line = (await db.Run<SalesInvoiceService, SalesInvoiceDto>(s => s.GetAsync(first, default))).Lines[0].Id;
        var ret = await db.Run<SalesReturnService, long>(s => s.CreateAsync(new SaveSalesReturnRequest("1404/02/12", first, null, [new SalesReturnLineRequest(line, 0.4m)]), default));
        Assert.Equal(0m, await Remaining(first));
        var person = await db.Run<SettlementService, PersonSettlementDto>(s => s.PersonAsync(SettlementSource.Receipt, ali, default));
        Assert.Equal(400m, Assert.Single(person.Sources).Free);
        Assert.Equal(second, Assert.Single(person.Invoices).Id);

        // تسویه خودکار از قدیمی‌ترین؛ با حذف برگشت، فاکتور دوباره همان ۴۰۰ را باز دارد
        Assert.Equal(1, await db.Run<SettlementService, int>(s => s.AutoAsync(SettlementSource.Receipt, ali, default)));
        Assert.Equal(1400m, await Remaining(second));
        await db.Run<SalesReturnService>(s => s.DeleteAsync(ret, default));
        Assert.Equal(400m, await Remaining(first));

        // چک: تا وقتی عودت نشده تسویه می‌ماند
        var cheque = await db.Run<ReceiptService, long>(s => s.CreateAsync(new SaveReceiptPaymentRequest("1404/02/15", ali, type, null,
            [new TreasuryLineRequest(Instrument.Cheque, box, null, 900, Cheque: new ChequeInput("SC-1", null, "1404/04/01"))], false, [For(second, 900)]), default));
        Assert.Equal(500m, await Remaining(second));
        var chequeId = (await db.Run<ReceiptService, ReceiptPaymentDto>(s => s.GetAsync(cheque, default))).Lines[0].Cheque!.Id;
        await db.Run<ChequeOperationService, long>(s => s.CreateAsync(new SaveChequeOperationRequest(ChequeOperationType.ReturnToDrawer, "1404/02/20", null, null, null, [chequeId]), default));
        Assert.Equal(1400m, await Remaining(second));

        // گزارش فاکتورهای باز با سررسید، و حذف فاکتور
        var report = await db.Run<SettlementService, ReportTable>(s => s.OpenReportAsync(SettlementSource.Receipt, ali, false, default));
        var row = Assert.Single(report.Rows);
        Assert.Equal(1800m, row["remaining"]);
        Assert.Equal(["1404/03/01", null], row.Children!.Select(c => (string?)c["due"]).OrderByDescending(x => x));
        await db.Run<SalesInvoiceService>(s => s.DeleteAsync(second, default));
        var free = await db.Run<SettlementService, PersonSettlementDto>(s => s.PersonAsync(SettlementSource.Receipt, ali, default));
        Assert.Equal(600m, Assert.Single(free.Sources).Free);

        // پشتیبان دیتابیس
        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand($"INSERT trs.InvoiceSettlements (SourceKind, SourceId, InvoiceKind, InvoiceId, Amount, CreatedBy) VALUES (1, {receipt}, 1, {foreign}, 1, 1)", c);
        Assert.Equal(50360, (await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync())).Number);
    }

    [Fact]
    public async Task Credit_limit_is_asked_or_blocked_with_open_cheques_counted()
    {
        if (!db.Enabled) return;
        var (service, box, type) = await SeedAsync();
        var customer = await CustomerAsync("اعتبار");
        async Task<long> Ask(SaveSalesInvoiceRequest r, params string[] accept)
        {
            await using var scope = db.Services.CreateAsyncScope();
            var c = scope.ServiceProvider.GetRequiredService<Confirmations>();
            c.Interactive = true;
            foreach (var key in accept) c.Accept(key);
            return await scope.ServiceProvider.GetRequiredService<SalesInvoiceService>().CreateAsync(r, default);
        }
        Task Terms(CreditPolicy policy) => db.Run<CustomerTermsService>(s => s.SaveAsync(customer, new SaveCustomerTermsRequest(3000, policy, 30, null, null), default));
        await Terms(CreditPolicy.Warn);

        await Ask(Invoice(customer, service, "1404/05/01", 2500));
        await db.Run<ReceiptService, long>(s => s.CreateAsync(new SaveReceiptPaymentRequest("1404/05/02", customer, type, null,
            [new TreasuryLineRequest(Instrument.Cheque, box, null, 2000, Cheque: new ChequeInput("CR-1", null, "1404/09/01"))]), default));
        var status = await db.Run<CustomerTermsService, CustomerStatusDto?>(s => s.StatusAsync(customer, default));
        Assert.Equal((500m, 2000m, 2500m, 500m), (status!.Balance, status.OpenCheques, status.Exposure, status.Room!.Value));

        var ask = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => Ask(Invoice(customer, service, "1404/05/03", 600)));
        Assert.Contains("100 ریال بیشتر", ask.Message);
        var over = await Ask(Invoice(customer, service, "1404/05/03", 600), ask.Key);

        await Terms(CreditPolicy.Block);
        await Assert.ThrowsAsync<DomainException>(() => Ask(Invoice(customer, service, "1404/05/04", 1)));
        // اصلاح بی‌افزایش مبلغ با وجود گذشتن از سقف آزاد است
        await db.Run<SalesInvoiceService>(s => s.UpdateAsync(over, Invoice(customer, service, "1404/05/05", 550), default));
        Assert.Contains(await db.Run<CustomerTermsService, List<CustomerStatusDto>>(s => s.ListAsync("اعتبار", true, default)), c => c.PersonId == customer && c.Room < 0);
    }

    [Fact]
    public async Task Prices_come_from_customer_list_then_default_and_quote_becomes_invoice()
    {
        if (!db.Enabled) return;
        var (service, _, _) = await SeedAsync();
        var (vip, normal) = (await CustomerAsync("ویژه"), await CustomerAsync("عادی"));
        SavePriceListRequest List(string title, string from, string? to, bool isDefault, decimal price) => new(title, from, to, isDefault, true, null, [new PriceInput(service, price)]);
        Task<int> Save(SavePriceListRequest r) => db.Run<PriceListService, int>(s => s.SaveAsync(null, r, default));
        await Save(List("عمومی ۱۴۰۴", "1404/01/01", "1404/12/29", true, 80));
        await Assert.ThrowsAsync<DomainException>(() => Save(List("عمومی دوم", "1404/06/01", null, true, 90)));
        var special = await Save(List("ویژه", "1404/01/01", "1404/06/31", false, 60));
        await db.Run<CustomerTermsService>(s => s.SaveAsync(vip, new SaveCustomerTermsRequest(null, CreditPolicy.Warn, null, special, null), default));

        async Task<decimal?> Price(int customer, string date) =>
            (await db.Run<PriceListService, Dictionary<int, decimal>>(s => s.PricesAsync(customer, date, default))).TryGetValue(service, out var p) ? p : null;
        Assert.Equal(80m, await Price(normal, "1404/03/01"));
        Assert.Equal(60m, await Price(vip, "1404/03/01"));
        Assert.Equal(80m, await Price(vip, "1404/08/01")); // لیست خودش تمام شده
        Assert.Null(await Price(vip, "1405/03/01"));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PriceListService>(s => s.DeleteAsync(special, default)));

        var request = new SaveQuoteRequest("1404/03/01", "1404/03/10", vip, null, "نقد پیش از تحویل", [new SalesLineRequest(service, 2, 60, 20)]);
        var quote = await db.Run<QuoteService, long>(s => s.CreateAsync(request, default));
        var dto = await db.Run<QuoteService, QuoteDto>(s => s.GetAsync(quote, default));
        Assert.Equal((100m, true), (dto.Total, dto.Expired));
        await db.Run<QuoteService>(s => s.SetStatusAsync(quote, QuoteStatus.Accepted, default));
        await db.Run<QuoteService>(s => s.UpdateAsync(quote, request with { Lines = [new SalesLineRequest(service, 3, 60)] }, default));

        await Assert.ThrowsAsync<DomainException>(() => db.Run<SalesInvoiceService, long>(s => s.CreateAsync(Invoice(normal, service, "1404/03/05", 180, null, quote), default)));
        var invoice = await db.Run<SalesInvoiceService, long>(s => s.CreateAsync(Invoice(vip, service, "1404/03/05", 180, null, quote), default));
        Assert.Equal(invoice, Assert.Single((await db.Run<QuoteService, QuoteDto>(s => s.GetAsync(quote, default))).Invoices).Id);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<QuoteService>(s => s.DeleteAsync(quote, default)));
        await db.Run<SalesInvoiceService>(s => s.DeleteAsync(invoice, default));
        await db.Run<QuoteService>(s => s.DeleteAsync(quote, default));
    }
}
