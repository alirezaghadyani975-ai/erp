using Erp.Accounting.Application.Currencies;
using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Vouchers;
using Erp.Accounting.Domain.ChartOfAccounts;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Purchases.Application;
using Erp.Purchases.Domain;
using Erp.SharedKernel.Domain;
using Erp.Treasury.Application;
using Erp.Treasury.Contracts;
using Erp.Treasury.Domain;
using Microsoft.Data.SqlClient;

namespace Erp.Accounting.Tests.Sql;

/// <summary>ارز، خزانه ارزی، تسعیر و خرید خارجی (سال ۱۴۱۹).</summary>
[Collection(SqlCollection.Name)]
public class CurrencyTests(SqlFixture db)
{
    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static Seed? _seed;
    private static int _code;

    private sealed record Seed(short Usd, short Eur, int RialBank, int UsdBank, int UsdBox, short PayTrade, short ReceiveTrade);

    private async Task<Seed> SeedAsync()
    {
        await Lock.WaitAsync();
        try
        {
            if (_seed is { } s) return s;
            if ((await db.Run<FiscalYearService, List<FiscalYearDto>>(x => x.GetAllAsync(default))).All(y => y.Title != "1419")) await db.Run<FiscalYearService, short>(x => x.CreateAsync(1419, 1, default));
            var list = await db.Run<CurrencyService, List<CurrencyListItemDto>>(x => x.GetAllAsync(default));
            var (usd, eur) = (list.Single(c => c.Code == "USD").Id, list.Single(c => c.Code == "EUR").Id);
            var rial = await db.Run<TreasurySetupService, int>(x => x.SaveBankAccountAsync(null, new SaveTreasuryBankAccountRequest("بانک ریالی ارز", null, null, null, null, BankAccountKind.Current, true, null, NegativePolicy.Allow), default));
            var bank = await db.Run<TreasurySetupService, int>(x => x.SaveBankAccountAsync(null, new SaveTreasuryBankAccountRequest("بانک دلاری", null, null, null, null, BankAccountKind.Current, true, null, NegativePolicy.Block, usd), default));
            var box = await db.Run<TreasurySetupService, int>(x => x.SaveCashBoxAsync(null, new SaveCashBoxRequest("صندوق دلاری", true, null, CurrencyId: usd), default));
            var pay = await db.Run<TreasurySetupService, short>(x => x.SaveTypeAsync(null, new SaveTransactionTypeRequest(TransactionKind.Payment, "پرداخت ارزی تجاری تست", "5011", 90, true), default));
            var receive = await db.Run<TreasurySetupService, short>(x => x.SaveTypeAsync(null, new SaveTransactionTypeRequest(TransactionKind.Receipt, "دریافت ارزی تجاری تست", "2411", 90, true), default));
            return _seed = new Seed(usd, eur, rial, bank, box, pay, receive);
        }
        finally { Lock.Release(); }
    }

    private async Task<int> Person(string name, string role = RoleCodes.Supplier)
    {
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        return await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest { Kind = PersonKind.Natural, FirstName = "ارز", LastName = name, RoleIds = [roles.Single(r => r.Code == role).Id] }, default));
    }

    private async Task<VoucherDto> Voucher(long id) => await db.Run<VoucherService, VoucherDto>(s => s.GetAsync(id, default));

    private async Task<TreasuryBankAccountDto> UsdBank() => (await db.Run<TreasurySetupService, List<TreasuryBankAccountDto>>(s => s.GetBankAccountsAsync(true, default))).Single(b => b.Id == _seed!.UsdBank);

    private Task<long> Buy(string date, decimal amount, decimal rate, decimal fee = 0) => db.Run<TransferService, long>(s => s.CreateAsync(
        new SaveTransferRequest(date, FundKind.BankAccount, _seed!.RialBank, FundKind.BankAccount, _seed.UsdBank, 0, 0, null, null, null, null, new LineCurrencyInput(_seed.Usd, amount, rate), fee), default));

    [Fact]
    public void Landed_cost_is_split_exactly_by_each_basis()
    {
        // کالا ۱۰۰۰ (۳۰۰ + ۷۰۰ ارزی)، حمل ۱۰۰ با وزن ۱ و ۳، بیمه ۱۰۱ با ارزش، بازرسی ۵۰ با مقدار ۴ و ۱
        List<(decimal, decimal, decimal?)> lines = [(4, 300, 1), (1, 700, 3)];
        var landed = LandedCost.Lines(lines, 1000, [(100, AllocationBasis.Weight, "حمل"), (101, AllocationBasis.Value, "بیمه"), (50, AllocationBasis.Quantity, "بازرسی")]);
        Assert.Equal([300 + 25 + 30 + 40, 700 + 75 + 71 + 10], landed);
        Assert.Equal([33m, 33m, 34m], LandedCost.Split(100, [1, 1, 1.0001m]));
        Assert.Throws<DomainException>(() => LandedCost.Lines([(1, 1, null)], 10, [(5, AllocationBasis.Weight, "حمل")]));
    }

    [Fact]
    public async Task Rates_are_suggestions_by_day_and_currency_is_protected()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        await db.Run<CurrencyService>(x => x.SaveRateAsync(s.Eur, "1419/01/10", 700_000, null, default));
        await db.Run<CurrencyService>(x => x.SaveRateAsync(s.Eur, "1419/01/20", 720_000, "حواله", default));
        await db.Run<CurrencyService>(x => x.SaveRateAsync(s.Eur, "1419/01/20", 725_000, null, default)); // همان روز عوض می‌شود
        Assert.Equal((700_000m, 725_000m), ((await db.Run<CurrencyService, Dictionary<short, decimal>>(x => x.RatesOnAsync("1419/01/15", default)))[s.Eur], (await db.Run<CurrencyService, Dictionary<short, decimal>>(x => x.RatesOnAsync("1419/02/01", default)))[s.Eur]));
        Assert.Single(await db.Run<CurrencyService, List<CurrencyRateDto>>(x => x.RatesAsync(s.Eur, default)), r => r.Date == "1419/01/20");
        await Assert.ThrowsAsync<DomainException>(() => db.Run<CurrencyService>(x => x.DeleteAsync(s.Eur, default)));
        var id = await db.Run<CurrencyService, short>(x => x.SaveAsync(null, "xts", "ارز آزمون", 3, true, default));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<CurrencyService, short>(x => x.SaveAsync(null, "XTS", "تکراری", 2, true, default)));
        await db.Run<CurrencyService>(x => x.DeleteAsync(id, default));
    }

    [Fact]
    public async Task Foreign_funds_party_accounts_and_revaluation_agree()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var supplier = await Person("فروشنده دلاری");

        // خرید ارز: بانک ریالی −۵۰۰٬۰۰۰٬۰۰۰، بانک دلاری +۱۰۰۰ در معین ارزی
        var transfer = await Buy("1419/02/01", 1000, 500_000);
        var bank = await UsdBank();
        Assert.Equal((1000m, 500_000_000m), (bank.CurrencyBalance, bank.Balance));
        var t = await db.Run<TransferService, TransferDto>(x => x.GetAsync(transfer, default));
        var tv = await Voucher(t.Voucher!.VoucherId);
        Assert.Equal((500_000_000m, "2812", "USD", 1000m), tv.Lines.Where(l => l.Debit > 0).Select(l => (l.Debit, l.AccountCode, l.CurrencyCode!.Trim(), l.CurrencyAmount!.Value)).Single());
        Assert.Null(tv.Lines.Single(l => l.Credit > 0).CurrencyCode);
        // بی ارز، با ارز دیگر، و دو ارز مختلف رد می‌شوند
        await Assert.ThrowsAsync<DomainException>(() => db.Run<TransferService, long>(x => x.CreateAsync(new SaveTransferRequest("1419/02/01", FundKind.BankAccount, s.RialBank, FundKind.BankAccount, s.UsdBank, 100, 0, null, null, null, null), default)));
        await Assert.ThrowsAsync<DomainException>(() => Buy("1419/02/01", 0, 500_000));

        // پرداخت بدهی ارزی از بانک دلاری: طرف حساب هم ارزی
        SaveReceiptPaymentRequest Pay(string date, decimal usd, decimal rate, bool party) => new(date, supplier, s.PayTrade, null, [new TreasuryLineRequest(Instrument.Bank, null, s.UsdBank, 0, Currency: new LineCurrencyInput(s.Usd, usd, rate))], PartyInCurrency: party);
        var payment = await db.Run<PaymentService, long>(x => x.CreateAsync(Pay("1419/02/05", 400, 520_000, true), default));
        var p = await db.Run<PaymentService, ReceiptPaymentDto>(x => x.GetAsync(payment, default));
        Assert.Equal((208_000_000m, true, 400m), (p.Total, p.PartyInCurrency, p.Lines[0].Currency!.Amount));
        var pv = await Voucher(p.Voucher!.VoucherId);
        Assert.All(pv.Lines, l => Assert.Equal((400m, 520_000m), (l.CurrencyAmount!.Value, l.ExchangeRate!.Value)));
        // مانده دلاری منفی نمی‌شود (سنجش با ارز، نه ریال)
        var negative = await Assert.ThrowsAsync<DomainException>(() => db.Run<PaymentService, long>(x => x.CreateAsync(Pay("1419/02/06", 601, 100, true), default)));
        Assert.Contains("منفی 1 دلار", negative.Message);
        // چک در صندوق ارزی، و ردیف ریالی در حساب ارزی
        await Assert.ThrowsAsync<DomainException>(() => db.Run<ReceiptService, long>(x => x.CreateAsync(new SaveReceiptPaymentRequest("1419/02/06", supplier, s.ReceiveTrade, null, [new TreasuryLineRequest(Instrument.Cheque, s.UsdBox, null, 100, Cheque: new ChequeInput("FX-1", null, "1419/05/01"))]), default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PaymentService, long>(x => x.CreateAsync(new SaveReceiptPaymentRequest("1419/02/06", supplier, s.PayTrade, null, [new TreasuryLineRequest(Instrument.Bank, null, s.UsdBank, 100)]), default)));

        // پرداخت ریالی معادل ۱۰۰ دلار (صرافی): بانک ریالی بی ارز، طرف حساب با ارز و نرخ واقعی
        var rial = await db.Run<PaymentService, long>(x => x.CreateAsync(new SaveReceiptPaymentRequest("1419/02/07", supplier, s.PayTrade, null,
            [new TreasuryLineRequest(Instrument.Bank, null, s.RialBank, 53_000_000, Currency: new LineCurrencyInput(s.Usd, 100, 0))], PartyInCurrency: true), default));
        var rv = await Voucher((await db.Run<PaymentService, ReceiptPaymentDto>(x => x.GetAsync(rial, default))).Voucher!.VoucherId);
        Assert.Equal((530_000m, null), (rv.Lines.Single(l => l.Debit > 0).ExchangeRate, rv.Lines.Single(l => l.Credit > 0).CurrencyCode));
        // پولی که بدهی ارزی را بسته برای فاکتور ریالی آزاد نیست
        Assert.Empty((await db.Run<SettlementService, PersonSettlementDto>(x => x.PersonAsync(SettlementSource.Payment, supplier, default))).Sources);

        // تسعیر: بانک ۶۰۰ دلار با دفتر ۲۹۲ میلیون، پیش‌پرداخت فروشنده ۵۰۰ دلار با دفتر ۲۶۱ میلیون؛ نرخ ۵۵۰٬۰۰۰
        await db.Run<CurrencyService>(x => x.SaveRateAsync(s.Usd, "1419/02/28", 540_000, null, default));
        var rates = new List<RevaluationRateInput> { new(s.Usd, 550_000) };
        var preview = await db.Run<RevaluationService, RevaluationPreviewDto>(x => x.PreviewAsync("1419/02/31", rates, default));
        RevaluationRowDto Row(RevaluationPreviewDto d, string account, string name) => d.Rows.Single(r => r.AccountCode == account && r.Details.Contains(name));
        Assert.Equal((600m, 292_000_000m, 38_000_000m, FxRevaluation.NonOperating), (Row(preview, "2812", "بانک دلاری").Amount, Row(preview, "2812", "بانک دلاری").Rials, Row(preview, "2812", "بانک دلاری").Difference, Row(preview, "2812", "بانک دلاری").Kind));
        Assert.Equal((500m, 14_000_000m, FxRevaluation.Operating), (Row(preview, "5011", "فروشنده دلاری").Amount, Row(preview, "5011", "فروشنده دلاری").Difference, Row(preview, "5011", "فروشنده دلاری").Kind));
        var suggested = await db.Run<RevaluationService, RevaluationPreviewDto>(x => x.PreviewAsync("1419/02/31", null, default));
        Assert.Equal(540_000m, suggested.Rates.Single(r => r.CurrencyId == s.Usd).Rate);

        var run = await db.Run<RevaluationService, int>(x => x.RunAsync("1419/02/31", rates, "پایان اردیبهشت", default));
        var dto = (await db.Run<RevaluationService, List<RevaluationDto>>(x => x.ListAsync(default))).Single(r => r.Id == run);
        var voucher = await Voucher(dto.VoucherId!.Value);
        Assert.Contains(voucher.Lines, l => l.AccountCode == "6510" && l.Credit > 0);
        Assert.Contains(voucher.Lines, l => l.AccountCode == "6402" && l.Credit > 0);
        bank = await UsdBank();
        Assert.Equal((600m, 330_000_000m), (bank.CurrencyBalance, bank.Balance)); // ارز دست نخورد، دفتر = ارزش روز
        await Assert.ThrowsAsync<DomainException>(() => db.Run<RevaluationService, int>(x => x.RunAsync("1419/02/31", rates, null, default))); // چیزی نمانده
        await Assert.ThrowsAsync<DomainException>(() => db.Run<RevaluationService, int>(x => x.RunAsync("1419/02/30", [new(s.Usd, 1)], null, default))); // پیش از آخرین تسعیر

        // فروش همه ارز با نرخ ۵۶۰٬۰۰۰: مانده ارزی صفر، سود تسویه‌شده در تسعیر بعد
        await db.Run<TransferService, long>(x => x.CreateAsync(new SaveTransferRequest("1419/03/01", FundKind.BankAccount, s.UsdBank, FundKind.BankAccount, s.RialBank, 0, 0, null, null, null, null, new LineCurrencyInput(s.Usd, 600, 560_000)), default));
        var next = Row(await db.Run<RevaluationService, RevaluationPreviewDto>(x => x.PreviewAsync("1419/03/31", rates, default)), "2812", "بانک دلاری");
        Assert.Equal((0m, -6_000_000m, 6_000_000m), (next.Amount, next.Rials, next.Difference));

        // گزارش‌ها
        var balances = await db.Run<CurrencyReportService, Erp.SharedKernel.Reports.ReportTable>(x => x.RunAsync("balances", new CurrencyReportFilter(null, "1419/02/31", s.Usd, "5011"), default));
        Assert.Contains(balances.Rows.Single().Children!, c => (decimal)c["fx"]! == 500m && (decimal)c["rials"]! == 275_000_000m);
        var code = (string)balances.Rows[0].Children!.Single(c => ((string)c["title"]!).Contains("فروشنده دلاری"))["code"]!;
        var ledger = await db.Run<CurrencyReportService, Erp.SharedKernel.Reports.ReportTable>(x => x.RunAsync("ledger", new CurrencyReportFilter("1419/02/06", null, s.Usd, null, code), default));
        Assert.Equal([400m, 500m, 500m], ledger.Rows.Single().Children!.Select(c => (decimal)c["fx"]!)); // مانده از قبل، پرداخت، تسعیر

        await db.Run<RevaluationService>(x => x.DeleteAsync(run, default));
        // ارز حسابی که گردش دارد عوض نمی‌شود؛ پشتیبان دیتابیس هم ردیف بی‌ارز را نمی‌پذیرد
        await Assert.ThrowsAsync<DomainException>(() => db.Run<TreasurySetupService, int>(x => x.SaveBankAccountAsync(s.UsdBank, new SaveTreasuryBankAccountRequest("بانک دلاری", null, null, null, null, BankAccountKind.Current, true, null), default)));
        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand("UPDATE l SET CurrencyId = NULL, CurrencyAmount = NULL, ExchangeRate = NULL FROM fin.VoucherLines l JOIN fin.DetailAccounts d ON d.Id = l.Detail1Id WHERE d.CurrencyId IS NOT NULL", c);
        Assert.True((await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync())).Number is 50530 or >= 50000);
    }

    [Fact]
    public async Task Import_file_collects_costs_and_lands_them_on_the_receipt()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var (supplier, customs) = (await Person("فروشنده خارجی"), await Person("گمرک"));
        var goods = (await db.Run<ItemGroupService, List<ItemGroupDto>>(x => x.GetAllAsync(false, default))).Single(g => g.Title == "کالای بازرگانی");
        var unit = (await db.Run<ItemService, List<ItemUnitDto>>(x => x.GetUnitsAsync(default)))[0].Id;
        Task<int> Item(string title) => db.Run<ItemService, int>(x => x.CreateAsync(new SaveItemRequest(null, title, goods.Id, unit, CategoryId: 5), default));
        var (a, b) = (await Item("واردات الف"), await Item("واردات ب"));
        var warehouse = await db.Run<WarehouseService, int>(x => x.CreateAsync(new SaveWarehouseRequest($"IMP{++_code}", "انبار واردات"), default));

        // سفارش ارزی: مبلغ‌ها به یورو با دو رقم اعشار، ارزش افزوده ندارد
        SavePurchaseOrderRequest Order(decimal vat) => new("1419/06/01", null, supplier, warehouse, null, null, null, null, [new(null, a, 3, 33.333m, 0, vat), new(null, b, 10, 90)], s.Eur, 700_000);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseOrderService, long>(x => x.CreateAsync(Order(5), default)));
        var order = await db.Run<PurchaseOrderService, long>(x => x.CreateAsync(Order(0), default));
        var po = await db.Run<PurchaseOrderService, PurchaseOrderDto>(x => x.GetAsync(order, default));
        Assert.Equal((1000m, "یورو"), (po.Total, po.Currency));

        // پیش‌پرداخت ۵۰۰ یورو با نرخ ۶۸۰٬۰۰۰ از بانک ریالی
        await db.Run<PaymentService, long>(x => x.CreateAsync(new SaveReceiptPaymentRequest("1419/06/02", supplier, s.PayTrade, null, [new TreasuryLineRequest(Instrument.Bank, null, s.RialBank, 340_000_000, Currency: new LineCurrencyInput(s.Eur, 500, 0))], PartyInCurrency: true), default));
        await db.Run<CurrencyService>(x => x.SaveRateAsync(s.Eur, "1419/06/10", 720_000, null, default));
        var rate = await db.Run<ImportFileService, ImportRateDto>(x => x.SuggestRateAsync(null, supplier, s.Eur, 1000, "1419/06/10", default));
        Assert.Equal((500m, 680_000m, 700_000m), (rate.PaidAmount, rate.PaidRate!.Value, rate.Suggested!.Value)); // نیمی با ۶۸۰، نیمی با ۷۲۰

        SaveImportFileRequest File(string? invoiceDate, decimal? fx) => new("1419/06/03", supplier, s.Eur, order, "REG-1", "FOB", "INV-9", invoiceDate, fx, null, [new(a, 3, 100, 10), new(b, 10, 70, 30)]);
        var file = await db.Run<ImportFileService, long>(x => x.CreateAsync(File(null, null), default));
        Task<ImportFileDto> Get() => db.Run<ImportFileService, ImportFileDto>(x => x.GetAsync(file, default));
        Assert.Equal((ImportStage.Open, 1000m, null), ((await Get()).Stage, (await Get()).Amount, (await Get()).Voucher));
        await db.Run<ImportFileService>(x => x.UpdateAsync(file, File("1419/06/10", 700_000), default));
        var dto = await Get();
        var voucher = await Voucher(dto.Voucher!.VoucherId);
        Assert.Equal((ImportStage.Invoiced, 700_000_000m), (dto.Stage, dto.Rials));
        Assert.Equal(("2250", (string?)null), voucher.Lines.Where(l => l.Debit > 0).Select(l => (l.AccountCode, l.CurrencyCode)).Single()); // کالا غیرپولی
        Assert.Equal(1000m, voucher.Lines.Single(l => l.AccountCode == "5011").CurrencyAmount);

        // هزینه‌ها: حمل ارزی با وزن (۱ به ۳)، گمرک ریالی با ارزش و ارزش افزوده جدا
        var types = await db.Run<ImportCostTypeService, List<ImportCostTypeDto>>(x => x.GetAllAsync(default));
        short Type(string title) => types.Single(t => t.Title == title).Id;
        SaveImportCostRequest Duty(decimal amount) => new("1419/06/20", Type("حقوق و عوارض گمرکی"), customs, PayableKind.Other, "K-1", null, null, null, amount, 90_000_000, AllocationBasis.Value, null);
        await db.Run<ImportFileService, long>(x => x.SaveCostAsync(file, null, new("1419/06/15", Type("حمل خارجی"), supplier, PayableKind.Trade, null, s.Eur, 100, 720_000, 0, 0, AllocationBasis.Weight, null), default));
        var duty = await db.Run<ImportFileService, long>(x => x.SaveCostAsync(file, null, Duty(100_000_000), default));
        dto = await Get();
        Assert.Equal([210_000_000 + 18_000_000 + 30_000_000, 490_000_000 + 54_000_000 + 70_000_000], dto.Lines.Select(l => l.Landed!.Value));
        // بدهی ریالی گمرک مثل فاکتور باز است؛ بدهی ارزی حمل نه
        var open = (await db.Run<SettlementService, PersonSettlementDto>(x => x.PersonAsync(SettlementSource.Payment, customs, default))).Invoices.Single();
        Assert.Equal((InvoiceKind.ImportCost, duty, 190_000_000m), (open.Kind, open.Id, open.Total));
        Assert.Empty((await db.Run<SettlementService, PersonSettlementDto>(x => x.PersonAsync(SettlementSource.Payment, supplier, default))).Invoices);

        // رسید: کالای ب ۹ عدد رسیده (کسری)، در دو ردیف
        await db.Run<StockDocService, long>(x => x.CreateAsync(new SaveStockDocRequest(StockDocType.PurchaseReceipt, "1419/06/25", warehouse, supplier, null, [new StockLineRequest(a, 3), new StockLineRequest(b, 6), new StockLineRequest(b, 3)]), default));
        var receipts = await db.Run<ImportFileService, List<ImportReceiptDto>>(x => x.ReceiptsAsync(file, default));
        Assert.Equal(3, receipts.Count);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<ImportFileService, long>(x => x.ReceiveAsync(file, "1419/06/26", [receipts[0].LineId], default))); // کالای ب بی رسید
        var ids = receipts.Select(r => r.LineId).ToList();
        var invoice = await db.Run<ImportFileService, long>(x => x.ReceiveAsync(file, "1419/06/26", ids, default));
        var pi = await db.Run<PurchaseInvoiceService, PurchaseInvoiceDto>(x => x.GetAsync(invoice, default));
        Assert.Equal([258_000_000m, 409_333_333m, 204_666_667m], pi.Lines.Select(l => l.Amount));
        Assert.Equal((file, 872_000_000m), (pi.ImportFileId!.Value, pi.NetAmount));
        var final = await Voucher(pi.Voucher!.VoucherId);
        Assert.Equal([("2104", 72_000_000m), ("2105", 100_000_000m), ("2250", 700_000_000m)], final.Lines.Where(l => l.Credit > 0).Select(l => (l.AccountCode, l.Credit)).OrderBy(x => x.AccountCode));
        // فاکتورش فقط از پرونده عوض می‌شود و در فاکتورهای باز نیست
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseInvoiceService>(x => x.DeleteAsync(invoice, default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseReturnService, List<ReturnableLineDto>>(x => x.ReturnableAsync(invoice, null, default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<ImportFileService>(x => x.UpdateAsync(file, File("1419/06/10", 1), default)));
        Assert.Empty((await db.Run<SettlementService, PersonSettlementDto>(x => x.PersonAsync(SettlementSource.Payment, supplier, default))).Invoices);

        // هزینه دیررس: بها قدیمی می‌شود و با اجرای دوباره همان فاکتور بازنویسی می‌شود
        await db.Run<ImportFileService, long>(x => x.SaveCostAsync(file, duty, Duty(130_000_000), default));
        Assert.True((await Get()).Outdated);
        Assert.Equal(invoice, await db.Run<ImportFileService, long>(x => x.ReceiveAsync(file, "1419/06/26", ids, default)));
        dto = await Get();
        Assert.Equal((false, ImportStage.Received, 3), (dto.Outdated, dto.Stage, dto.ReceiptLineIds.Count));
        Assert.Equal(902_000_000m, (await db.Run<PurchaseInvoiceService, PurchaseInvoiceDto>(x => x.GetAsync(invoice, default))).NetAmount);

        // معین‌های پرونده صفر شده‌اند؛ بعد از برگشت دوباره پر
        async Task<decimal> FileBalance()
        {
            await using var c = new SqlConnection(SqlFixture.ConnectionString);
            await c.OpenAsync();
            await using var cmd = new SqlCommand($"SELECT ISNULL(SUM(l.Debit - l.Credit), 0) FROM fin.VoucherLines l JOIN fin.DetailAccounts d ON d.Id = l.Detail1Id WHERE d.SourceModule = 'imports' AND d.SourceEntityId = {file}", c);
            return (decimal)(await cmd.ExecuteScalarAsync())!;
        }
        Assert.Equal(0m, await FileBalance());
        await db.Run<ImportFileService>(x => x.UndoReceiveAsync(file, default));
        Assert.Equal(902_000_000m, await FileBalance());
        await Assert.ThrowsAsync<DomainException>(() => db.Run<ImportFileService>(x => x.DeleteAsync(file, default))); // هزینه دارد
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseOrderService>(x => x.DeleteAsync(order, default))); // پرونده دارد
        foreach (var cost in (await Get()).Costs) await db.Run<ImportFileService>(x => x.DeleteCostAsync(file, cost.Id, default));
        await db.Run<ImportFileService>(x => x.DeleteAsync(file, default));
        Assert.Equal(0m, await FileBalance());
    }
}
