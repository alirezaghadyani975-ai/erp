using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Vouchers;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.Treasury.Application;
using Erp.Treasury.Domain;

namespace Erp.Accounting.Tests.Sql;

/// <summary>صورت مغایرت بانکی (سال ۱۴۱۵) و سند الگو.</summary>
[Collection(SqlCollection.Name)]
public class ReconciliationTests(SqlFixture db)
{
    [Fact]
    public async Task Bank_statement_is_matched_and_reconciled_with_books()
    {
        if (!db.Enabled) return;
        var tag = Guid.NewGuid().ToString("N")[..6];
        var year = await db.Run<FiscalYearService, short>(s => s.CreateAsync(1415, 1, default));
        var bankId = await db.Run<TreasurySetupService, int>(s => s.SaveBankAccountAsync(null,
            new SaveTreasuryBankAccountRequest($"بانک مغایرت {tag}", null, null, null, null, BankAccountKind.Current, true, null), default));
        var code = (await db.Run<TreasurySetupService, List<TreasuryBankAccountDto>>(s => s.GetBankAccountsAsync(false, default))).Single(b => b.Id == bankId).Code!;

        async Task Voucher(string date, decimal deposit, decimal withdrawal, string? followUp = null)
        {
            var bank = new VoucherLineRequest("2811", [code], deposit, withdrawal, "تست مغایرت", FollowUpNo: followUp);
            var other = new VoucherLineRequest("5609", null, withdrawal, deposit);
            var id = await db.Run<VoucherService, long>(s => s.CreateAsync(new SaveVoucherRequest(year, date, "تست مغایرت", [bank, other]), default));
            await db.Run<VoucherService>(s => s.MarkTemporaryAsync(id, default));
        }
        await Voucher("1415/02/05", 1_000_000, 0);
        await Voucher("1415/02/10", 0, 400_000, "778899");     // چک صادره پاس‌شده
        await Voucher("1415/02/20", 0, 300_000);               // چک صادره هنوز پاس نشده
        await Voucher("1415/02/25", 250_000, 0);               // دو واریز که بانک یک‌جا آورده
        await Voucher("1415/02/25", 150_000, 0);

        StatementLineModel L(string date, decimal dep, decimal wd, string? reference = null) =>
            new() { Date = date, Deposit = dep, Withdrawal = wd, Reference = reference, Description = "ردیف بانک" };
        var request = new SaveBankStatementRequest
        {
            BankAccountId = bankId, FromDate = "1415/02/01", ToDate = "1415/02/31", OpeningBalance = 0, ClosingBalance = 900_000,
            Lines = [L("1415/02/06", 1_000_000, 0), L("1415/02/12", 0, 400_000, "778899"), L("1415/02/26", 400_000, 0), L("1415/02/28", 0, 5_000)]
        };
        var wrong = await Assert.ThrowsAsync<DomainException>(() => db.Run<BankReconciliationService, int>(s => s.SaveAsync(null, request, default)));
        Assert.Contains("نمی‌خواند", wrong.Message);
        request.ClosingBalance = 995_000;
        var id = await db.Run<BankReconciliationService, int>(s => s.SaveAsync(null, request, default));

        // خودکار: واریز ۱ میلیون (۱ روز فاصله) و چک ۴۰۰ هزار (هم‌شماره پیگیری)؛ ۴۰۰ هزار یک‌جا با دو ردیف دفاتر خودکار جفت نمی‌شود
        Assert.Equal(2, await db.Run<BankReconciliationService, int>(s => s.AutoMatchAsync(id, 3, default)));
        var w = await db.Run<BankReconciliationService, ReconWorkspaceDto>(s => s.WorkspaceAsync(id, default));
        var combined = w.Statement.Single(x => x.Net == 400_000);
        var parts = w.Book.Where(x => x.Net is 250_000 or 150_000).Select(x => x.Id).ToList();
        var unequal = await Assert.ThrowsAsync<DomainException>(() => db.Run<BankReconciliationService>(s => s.MatchAsync(id, [combined.Id], [parts[0]], default)));
        Assert.Contains("برابر نیست", unequal.Message);
        await db.Run<BankReconciliationService>(s => s.MatchAsync(id, [combined.Id], parts, default));

        // صورت مغایرت: بانک ۹۹۵ هزار − چک پاس‌نشده ۳۰۰ هزار = دفاتر ۷۰۰ هزار − کارمزد ۵ هزار = ۶۹۵ هزار
        var report = await db.Run<BankReconciliationService, ReportTable>(s => s.ReportAsync(id, default));
        decimal Amount(string startsWith) => (decimal)report.Rows.Single(r => ((string)r["title"]!).StartsWith(startsWith))["amount"]!;
        Assert.Equal(695_000m, Amount("مانده تعدیل‌شده بانک"));
        Assert.Equal(700_000m, Amount("مانده طبق دفاتر"));
        Assert.Equal(695_000m, Amount("مانده تعدیل‌شده دفاتر"));
        Assert.Equal(0m, Amount("اختلاف"));

        // صورتحساب تطبیق‌شده اصلاح نمی‌شود؛ صورتحساب بسته تطبیق تازه نمی‌پذیرد
        await Assert.ThrowsAsync<DomainException>(() => db.Run<BankReconciliationService, int>(s => s.SaveAsync(id, request, default)));
        await db.Run<BankReconciliationService>(s => s.UnmatchAsync(id, null, default));   // فقط خودکارها
        w = await db.Run<BankReconciliationService, ReconWorkspaceDto>(s => s.WorkspaceAsync(id, default));
        Assert.Equal(3, w.Statement.Count(x => x.MatchNo is null));
        await db.Run<BankReconciliationService>(s => s.SetClosedAsync(id, true, default));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<BankReconciliationService, int>(s => s.AutoMatchAsync(id, 3, default)));
        var list = await db.Run<BankReconciliationService, List<BankStatementListItemDto>>(s => s.ListAsync(bankId, default));
        Assert.Equal(3, Assert.Single(list).UnmatchedCount);
    }

    [Fact]
    public async Task Voucher_template_keeps_lines_by_code()
    {
        if (!db.Enabled) return;
        var title = $"اجاره ماهانه {Guid.NewGuid():N}"[..20];
        var id = await db.Run<VoucherTemplateService, int>(s => s.SaveAsync(null, new SaveVoucherTemplateRequest(title, "اجاره دفتر", true,
            [new VoucherLineRequest("7001", null, 5_000_000, 0, "هزینه اجاره"), new VoucherLineRequest("6001", null, 0, 5_000_000)]), default));
        var t = await db.Run<VoucherTemplateService, VoucherTemplateDto>(s => s.GetAsync(id, default));
        Assert.Equal(["7001", "6001"], t.Lines.Select(l => l.AccountCode));
        Assert.Equal(5_000_000m, t.Lines[0].Debit);
        Assert.Equal("هزینه اجاره", t.Lines[0].Description);

        var bad = await Assert.ThrowsAsync<DomainException>(() => db.Run<VoucherTemplateService, int>(s => s.SaveAsync(null,
            new SaveVoucherTemplateRequest("الگوی بد", null, true, [new VoucherLineRequest("99999", null, 1, 0)]), default)));
        Assert.Contains("99999", bad.Message);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<VoucherTemplateService, int>(s => s.SaveAsync(null,
            new SaveVoucherTemplateRequest(title, null, true, [new VoucherLineRequest("7001", null, 1, 0)]), default)));

        await db.Run<VoucherTemplateService>(s => s.UpdateInfoAsync(id, title, null, false, default));
        Assert.DoesNotContain(await db.Run<VoucherTemplateService, List<VoucherTemplateListItemDto>>(s => s.ListAsync(false, default)), x => x.Id == id);
        await db.Run<VoucherTemplateService>(s => s.DeleteAsync(id, default));
        Assert.DoesNotContain(await db.Run<VoucherTemplateService, List<VoucherTemplateListItemDto>>(s => s.ListAsync(true, default)), x => x.Id == id);
    }
}
