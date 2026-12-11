using Erp.Accounting.Contracts;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Erp.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Treasury.Application;

public sealed record BankStatementListItemDto(int Id, int BankAccountId, string BankAccount, string FromDate, string ToDate, decimal OpeningBalance,
    decimal ClosingBalance, BankStatementStatus Status, int LineCount, int UnmatchedCount);

public sealed class StatementLineModel
{
    public string? Date { get; set; }
    public string? Description { get; set; }
    public string? Reference { get; set; }
    public decimal Deposit { get; set; }
    public decimal Withdrawal { get; set; }
}

public sealed class SaveBankStatementRequest
{
    public int? BankAccountId { get; set; }
    public string? FromDate { get; set; }
    public string? ToDate { get; set; }
    public decimal OpeningBalance { get; set; }
    public decimal ClosingBalance { get; set; }
    public string? Notes { get; set; }
    public List<StatementLineModel> Lines { get; set; } = [];
}

/// <summary>ردیف صورتحساب یا دفاتر در صفحه تطبیق؛ Net مثبت = واریز (بانک) / بدهکار (دفاتر).</summary>
public sealed record ReconItemDto(long Id, string Date, string? Description, string? Reference, decimal Net, int? MatchNo, bool IsAuto,
    long? VoucherId = null, string? VoucherNo = null, bool PriorPeriod = false);

public sealed record ReconWorkspaceDto(int StatementId, int BankAccountId, string BankAccount, string FromDate, string ToDate,
    decimal OpeningBalance, decimal ClosingBalance, BankStatementStatus Status, string? Notes, List<ReconItemDto> Statement, List<ReconItemDto> Book,
    decimal BookBalance);

/// <summary>
/// صورت مغایرت بانکی: صورتحساب بانک (ورود دستی یا از اکسل) با ردیف‌های سند معین بانک همان حساب تطبیق می‌شود
/// (خودکار یک‌به‌یک یا دستی گروهی) و صورت مغایرت دو طرف را به مانده تعدیل‌شده یکسان می‌رساند.
/// </summary>
public class BankReconciliationService(ITreasuryDbContext db, ITreasuryDetailLinks links, IAccessControl access,
    ICurrentUser user, TimeProvider clock)
{
    public async Task<List<BankStatementListItemDto>> ListAsync(int? bankAccountId, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ReconcileView);
        var query = db.BankStatements.AsNoTracking();
        if (bankAccountId is int b)
        {
            access.DemandScope(ScopeKind.BankAccount, b);
            query = query.Where(s => s.BankAccountId == b);
        }
        var list = await query.Include(s => s.Lines).OrderByDescending(s => s.ToDate).ToListAsync(ct);
        list = list.Where(s => access.CanUse(ScopeKind.BankAccount, s.BankAccountId)).ToList();
        var accounts = await db.BankAccounts.ToDictionaryAsync(a => a.Id, a => a.Title, ct);
        var lineIds = list.SelectMany(s => s.Lines.Select(l => l.Id)).ToList();
        var matched = (await db.BankMatches.Where(m => m.StatementLineId != null && lineIds.Contains(m.StatementLineId.Value))
            .Select(m => m.StatementLineId!.Value).ToListAsync(ct)).ToHashSet();
        return list.Select(s => new BankStatementListItemDto(s.Id, s.BankAccountId, accounts.GetValueOrDefault(s.BankAccountId, "?"),
            PersianDate.ToPersian(s.FromDate), PersianDate.ToPersian(s.ToDate), s.OpeningBalance, s.ClosingBalance, s.Status, s.Lines.Count,
            s.Lines.Count(l => !matched.Contains(l.Id)))).ToList();
    }

    public async Task<SaveBankStatementRequest> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ReconcileView);
        var s = await LoadAsync(id, tracking: false, ct);
        return new SaveBankStatementRequest
        {
            BankAccountId = s.BankAccountId, FromDate = PersianDate.ToPersian(s.FromDate), ToDate = PersianDate.ToPersian(s.ToDate),
            OpeningBalance = s.OpeningBalance, ClosingBalance = s.ClosingBalance, Notes = s.Notes,
            Lines = s.Lines.OrderBy(l => l.RowNo).Select(l => new StatementLineModel
            {
                Date = PersianDate.ToPersian(l.LineDate), Description = l.Description, Reference = l.Reference, Deposit = l.Deposit, Withdrawal = l.Withdrawal
            }).ToList()
        };
    }

    /// <summary>ثبت یا اصلاح صورتحساب؛ اصلاح ردیف‌ها فقط وقتی هیچ ردیفش تطبیق نشده باشد.</summary>
    public async Task<int> SaveAsync(int? id, SaveBankStatementRequest r, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ReconcileEdit);
        if (r.BankAccountId is not int accountId) throw new DomainException("حساب بانکی را انتخاب کنید.");
        access.DemandScope(ScopeKind.BankAccount, accountId);
        if (!await db.BankAccounts.AnyAsync(a => a.Id == accountId, ct)) throw new NotFoundException("حساب بانکی پیدا نشد.");
        var from = Date(r.FromDate, "تاریخ شروع");
        var to = Date(r.ToDate, "تاریخ پایان");

        BankStatement s;
        if (id is int existing)
        {
            s = await LoadAsync(existing, tracking: true, ct);
            if (s.BankAccountId != accountId) throw new DomainException("حساب بانکی صورتحساب ثبت‌شده عوض نمی‌شود.");
            var lineIds = s.Lines.Select(l => l.Id).ToList();
            if (await db.BankMatches.AnyAsync(m => m.StatementLineId != null && lineIds.Contains(m.StatementLineId.Value), ct))
                throw new DomainException("ردیف‌های این صورتحساب تطبیق شده‌اند؛ برای اصلاح، اول تطبیق‌ها را بردارید.");
        }
        else
        {
            s = new BankStatement(accountId, user.UserId, clock.GetUtcNow().UtcDateTime);
            db.Add(s);
        }
        if (await db.BankStatements.AnyAsync(x => x.Id != s.Id && x.BankAccountId == accountId && x.FromDate <= to && x.ToDate >= from, ct))
            throw new DomainException("برای این حساب صورتحساب دیگری با بازه هم‌پوشان ثبت شده است.");
        s.Update(from, to, r.OpeningBalance, r.ClosingBalance, r.Notes);
        s.SetLines(r.Lines.Where(l => l.Deposit != 0 || l.Withdrawal != 0 || l.Date is not null)
            .Select((l, i) => new BankStatementLineInput(Date(l.Date, $"تاریخ ردیف {i + 1}"), l.Description, l.Reference, l.Deposit, l.Withdrawal)).ToList());
        await db.SaveChangesAsync(ct);
        return s.Id;
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ReconcileEdit);
        var s = await LoadAsync(id, tracking: true, ct);
        s.EnsureOpen();
        db.Remove(s); // تطبیق‌ها با ردیف‌ها پاک می‌شوند (cascade)
        await db.SaveChangesAsync(ct);
    }

    public async Task SetClosedAsync(int id, bool closed, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ReconcileEdit);
        var s = await LoadAsync(id, tracking: true, ct);
        if (closed) s.Close(); else s.Reopen();
        await db.SaveChangesAsync(ct);
    }

    // ---------------- تطبیق ----------------

    public async Task<ReconWorkspaceDto> WorkspaceAsync(int id, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ReconcileView);
        var s = await LoadAsync(id, tracking: false, ct);
        var (book, bookBalance) = await BookAsync(s, ct);
        var lineIds = s.Lines.Select(l => l.Id).ToList();
        var bookIds = book.Select(b => b.LineId).ToList();
        var matches = await db.BankMatches.AsNoTracking().Where(m => m.BankAccountId == s.BankAccountId
                && ((m.StatementLineId != null && lineIds.Contains(m.StatementLineId.Value)) || (m.VoucherLineId != null && bookIds.Contains(m.VoucherLineId.Value))))
            .ToListAsync(ct);
        var byLine = matches.Where(m => m.StatementLineId != null).ToDictionary(m => m.StatementLineId!.Value);
        var byVoucher = matches.Where(m => m.VoucherLineId != null).ToDictionary(m => m.VoucherLineId!.Value);

        var statement = s.Lines.OrderBy(l => l.RowNo).Select(l => new ReconItemDto(l.Id, PersianDate.ToPersian(l.LineDate), l.Description, l.Reference, l.Net,
            byLine.GetValueOrDefault(l.Id)?.MatchNo, byLine.GetValueOrDefault(l.Id)?.IsAuto ?? false)).ToList();
        // دفاتر: ردیف‌های بازه، به‌اضافه ردیف‌های تطبیق‌نشده پیش از بازه (اقلام باز دوره‌های قبل)
        var bookItems = book.Where(b => b.Date >= s.FromDate || !byVoucher.ContainsKey(b.LineId))
            .Select(b => new ReconItemDto(b.LineId, PersianDate.ToPersian(b.Date), b.Description, b.FollowUpNo, b.Debit - b.Credit,
                byVoucher.GetValueOrDefault(b.LineId)?.MatchNo, byVoucher.GetValueOrDefault(b.LineId)?.IsAuto ?? false, b.VoucherId,
                b.VoucherNo?.ToString() ?? $"موقت {b.TempNo}", b.Date < s.FromDate)).ToList();
        var account = await db.BankAccounts.Where(a => a.Id == s.BankAccountId).Select(a => a.Title).FirstAsync(ct);
        return new ReconWorkspaceDto(s.Id, s.BankAccountId, account, PersianDate.ToPersian(s.FromDate), PersianDate.ToPersian(s.ToDate),
            s.OpeningBalance, s.ClosingBalance, s.Status, s.Notes, statement, bookItems, bookBalance);
    }

    /// <summary>تطبیق خودکار یک‌به‌یک ردیف‌های تطبیق‌نشده (هم‌مبلغ، هم‌جهت، با فاصله تاریخ حداکثر toleranceDays روز). تعداد تطبیق‌ها.</summary>
    public async Task<int> AutoMatchAsync(int id, int toleranceDays, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ReconcileEdit);
        if (toleranceDays is < 0 or > 60) throw new DomainException("فاصله تاریخ باید بین ۰ و ۶۰ روز باشد.");
        var w = await WorkspaceAsync(id, ct);
        if (w.Status == BankStatementStatus.Closed) throw new DomainException("صورتحساب بسته شده است؛ اول آن را باز کنید.");
        BankAutoMatch.Side Side(ReconItemDto x) => new(x.Id, PersianDate.Parse(x.Date), x.Net, x.Reference, x.Description);
        var pairs = BankAutoMatch.Find(w.Statement.Where(x => x.MatchNo is null).Select(Side).ToList(),
            w.Book.Where(x => x.MatchNo is null).Select(Side).ToList(), toleranceDays);
        if (pairs.Count == 0) return 0;
        var next = await NextMatchNoAsync(w.BankAccountId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var (line, voucherLine) in pairs)
        {
            db.Add(new BankMatch(w.BankAccountId, next, line, null, true, user.UserId, now));
            db.Add(new BankMatch(w.BankAccountId, next, null, voucherLine, true, user.UserId, now));
            next++;
        }
        await db.SaveChangesAsync(ct);
        return pairs.Count;
    }

    /// <summary>تطبیق دستی گروهی: جمع ردیف‌های صورتحساب باید با جمع ردیف‌های سند برابر باشد.</summary>
    public async Task MatchAsync(int id, IReadOnlyCollection<long> statementLineIds, IReadOnlyCollection<long> voucherLineIds, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ReconcileEdit);
        if (statementLineIds.Count == 0 || voucherLineIds.Count == 0)
            throw new DomainException("دست‌کم یک ردیف صورتحساب و یک ردیف دفاتر را انتخاب کنید.");
        var w = await WorkspaceAsync(id, ct);
        if (w.Status == BankStatementStatus.Closed) throw new DomainException("صورتحساب بسته شده است؛ اول آن را باز کنید.");
        var lines = w.Statement.Where(x => statementLineIds.Contains(x.Id)).ToList();
        var book = w.Book.Where(x => voucherLineIds.Contains(x.Id)).ToList();
        if (lines.Count != statementLineIds.Count || book.Count != voucherLineIds.Count)
            throw new DomainException("ردیف انتخاب‌شده در این صورتحساب یا دفاتر این حساب نیست.");
        if (lines.Concat(book).Any(x => x.MatchNo is not null)) throw new DomainException("یکی از ردیف‌های انتخاب‌شده قبلاً تطبیق شده است.");
        var (bank, books) = (lines.Sum(x => x.Net), book.Sum(x => x.Net));
        if (bank != books)
            throw new DomainException($"جمع ردیف‌های صورتحساب ({bank:#,0}) با جمع ردیف‌های دفاتر ({books:#,0}) برابر نیست.");
        var no = await NextMatchNoAsync(w.BankAccountId, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var l in lines) db.Add(new BankMatch(w.BankAccountId, no, l.Id, null, false, user.UserId, now));
        foreach (var b in book) db.Add(new BankMatch(w.BankAccountId, no, null, b.Id, false, user.UserId, now));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>برداشتن تطبیق‌ها (یک گروه یا همه تطبیق‌های خودکار این صورتحساب).</summary>
    public async Task UnmatchAsync(int id, int? matchNo, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ReconcileEdit);
        var w = await WorkspaceAsync(id, ct);
        if (w.Status == BankStatementStatus.Closed) throw new DomainException("صورتحساب بسته شده است؛ اول آن را باز کنید.");
        var numbers = matchNo is int n ? [n] : w.Statement.Where(x => x.IsAuto && x.MatchNo is not null).Select(x => x.MatchNo!.Value).Distinct().ToList();
        var mine = w.Statement.Where(x => x.MatchNo is int m && numbers.Contains(m)).Select(x => x.MatchNo!.Value).Distinct().ToList();
        if (matchNo is not null && mine.Count == 0) throw new DomainException("این تطبیق در این صورتحساب نیست.");
        foreach (var m in await db.BankMatches.Where(x => x.BankAccountId == w.BankAccountId && mine.Contains(x.MatchNo)).ToListAsync(ct)) db.Remove(m);
        await db.SaveChangesAsync(ct);
    }

    // ---------------- صورت مغایرت ----------------

    public async Task<ReportTable> ReportAsync(int id, CancellationToken ct)
    {
        var w = await WorkspaceAsync(id, ct);
        ReportRow Row(string title, decimal? amount, List<ReportRow>? children = null, string? date = null, string? reference = null) =>
            new(new Dictionary<string, object?> { ["title"] = title, ["date"] = date, ["ref"] = reference, ["amount"] = amount }, children);
        List<ReportRow> Items(IEnumerable<ReconItemDto> items, bool book) => items.Select(x => Row(
            (x.Description ?? "") + (book && x.VoucherNo is not null ? $" (سند {x.VoucherNo})" : ""), Math.Abs(x.Net), null, x.Date, x.Reference)).ToList();

        var openBook = w.Book.Where(x => x.MatchNo is null).ToList();
        var openBank = w.Statement.Where(x => x.MatchNo is null).ToList();
        var bookIn = openBook.Where(x => x.Net > 0).ToList();   // واریز در دفاتر که بانک هنوز ندارد
        var bookOut = openBook.Where(x => x.Net < 0).ToList();  // برداشت در دفاتر (چک صادره) که بانک هنوز ندارد
        var bankIn = openBank.Where(x => x.Net > 0).ToList();   // واریز بانک که در دفاتر نیامده (سود، واریز مستقیم)
        var bankOut = openBank.Where(x => x.Net < 0).ToList();  // برداشت بانک که در دفاتر نیامده (کارمزد، برداشت مستقیم)
        var adjustedBank = w.ClosingBalance + bookIn.Sum(x => x.Net) + bookOut.Sum(x => x.Net);
        var adjustedBook = w.BookBalance + bankIn.Sum(x => x.Net) + bankOut.Sum(x => x.Net);

        var rows = new List<ReportRow>
        {
            Row("مانده طبق صورتحساب بانک", w.ClosingBalance),
            Row("به‌اضافه: واریزهای دفاتر که در صورتحساب نیامده", bookIn.Sum(x => x.Net), Items(bookIn, true)),
            Row("منهای: برداشت‌های دفاتر (چک‌های صادره) که در صورتحساب نیامده", -bookOut.Sum(x => x.Net), Items(bookOut, true)),
            Row("مانده تعدیل‌شده بانک", adjustedBank),
            Row("مانده طبق دفاتر (معین بانک)", w.BookBalance),
            Row("به‌اضافه: واریزهای بانک که در دفاتر نیامده (سود، واریز مستقیم)", bankIn.Sum(x => x.Net), Items(bankIn, false)),
            Row("منهای: برداشت‌های بانک که در دفاتر نیامده (کارمزد، برداشت مستقیم)", -bankOut.Sum(x => x.Net), Items(bankOut, false)),
            Row("مانده تعدیل‌شده دفاتر", adjustedBook),
            Row("اختلاف (باید صفر باشد)", adjustedBank - adjustedBook)
        };
        return new ReportTable($"صورت مغایرت بانکی — {w.BankAccount}", [$"تا تاریخ {w.ToDate} (صورتحساب {w.FromDate} تا {w.ToDate})"],
        [
            new("title", "شرح"), new("date", "تاریخ", ReportColumnKind.Code), new("ref", "شماره پیگیری"), new("amount", "مبلغ", ReportColumnKind.Amount, null, false)
        ], rows, false, "اقلام");
    }

    // ---------------- کمکی ----------------

    private async Task<(List<FundLedgerLine> Lines, decimal Balance)> BookAsync(BankStatement s, CancellationToken ct)
    {
        access.DemandScope(ScopeKind.BankAccount, s.BankAccountId);
        var lines = (await links.GetLedgerAsync(TreasuryDetailKind.BankAccount, s.BankAccountId, null, s.ToDate, ct)).ToList();
        return (lines, lines.Sum(l => l.Debit - l.Credit));
    }

    private async Task<int> NextMatchNoAsync(int bankAccountId, CancellationToken ct) =>
        (await db.BankMatches.Where(m => m.BankAccountId == bankAccountId).MaxAsync(m => (int?)m.MatchNo, ct) ?? 0) + 1;

    private async Task<BankStatement> LoadAsync(int id, bool tracking, CancellationToken ct)
    {
        var q = db.BankStatements.Include(s => s.Lines);
        var s = await (tracking ? q : q.AsNoTracking()).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("صورتحساب بانک پیدا نشد.");
        access.DemandScope(ScopeKind.BankAccount, s.BankAccountId);
        return s;
    }

    private static DateOnly Date(string? text, string label) =>
        PersianDate.TryParse(text, out var d) ? d : throw new DomainException($"{label} معتبر نیست (مثل 1405/09/01).");
}
