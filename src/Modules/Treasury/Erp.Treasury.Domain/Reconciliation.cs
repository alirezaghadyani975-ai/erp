using Erp.SharedKernel.Domain;

namespace Erp.Treasury.Domain;

public enum BankStatementStatus : byte
{
    Open = 1,
    Closed = 2
}

/// <summary>ورودی یک ردیف صورتحساب بانک (از دید بانک: واریز یا برداشت).</summary>
public sealed record BankStatementLineInput(DateOnly Date, string? Description, string? Reference, decimal Deposit, decimal Withdrawal);

/// <summary>صورتحساب بانک یک حساب برای یک بازه (trs.BankStatements) با ردیف‌ها؛ مبنای صورت مغایرت.</summary>
public class BankStatement : AggregateRoot<int>
{
    private readonly List<BankStatementLine> _lines = [];

    private BankStatement() { } // EF

    public BankStatement(int bankAccountId, int by, DateTime at) => (BankAccountId, CreatedBy, CreatedAt) = (bankAccountId, by, at);

    public int BankAccountId { get; private set; }
    public DateOnly FromDate { get; private set; }
    public DateOnly ToDate { get; private set; }
    public decimal OpeningBalance { get; private set; }
    public decimal ClosingBalance { get; private set; }
    public BankStatementStatus Status { get; private set; } = BankStatementStatus.Open;
    public string? Notes { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public IReadOnlyList<BankStatementLine> Lines => _lines.AsReadOnly();

    public void EnsureOpen()
    {
        if (Status == BankStatementStatus.Closed) throw new DomainException("صورتحساب بسته شده است؛ اول آن را باز کنید.");
    }

    public void Update(DateOnly from, DateOnly to, decimal opening, decimal closing, string? notes)
    {
        EnsureOpen();
        if (from > to) throw new DomainException("تاریخ شروع صورتحساب بعد از تاریخ پایان است.");
        (FromDate, ToDate, OpeningBalance, ClosingBalance) = (from, to, Math.Round(opening, 0), Math.Round(closing, 0));
        Notes = Texts.Optional(notes, "توضیحات", 500);
    }

    /// <summary>ردیف‌ها جایگزین می‌شوند؛ مانده آخر باید با مانده اول + واریزها − برداشت‌ها بخواند.</summary>
    public void SetLines(IReadOnlyList<BankStatementLineInput> inputs)
    {
        EnsureOpen();
        var rows = new List<BankStatementLine>();
        var row = 0;
        foreach (var i in inputs)
        {
            row++;
            var (dep, wd) = (Math.Round(i.Deposit, 0), Math.Round(i.Withdrawal, 0));
            if (dep < 0 || wd < 0) throw new DomainException($"ردیف {row}: مبلغ منفی نمی‌شود.");
            if (dep > 0 && wd > 0) throw new DomainException($"ردیف {row}: هم واریز و هم برداشت دارد؛ یکی را وارد کنید.");
            if (dep + wd == 0) throw new DomainException($"ردیف {row}: مبلغ واریز یا برداشت را وارد کنید.");
            if (i.Date < FromDate || i.Date > ToDate)
                throw new DomainException($"ردیف {row}: تاریخ بیرون از بازه صورتحساب است.");
            rows.Add(new BankStatementLine(row, i.Date, Texts.Optional(i.Description, "شرح", 300), Texts.Optional(i.Reference, "شماره پیگیری", 50), dep, wd));
        }
        var expected = OpeningBalance + rows.Sum(r => r.Deposit) - rows.Sum(r => r.Withdrawal);
        if (expected != ClosingBalance)
            throw new DomainException($"مانده آخر صورتحساب ({ClosingBalance:#,0}) با مانده اول + واریزها − برداشت‌ها ({expected:#,0}) نمی‌خواند.");
        _lines.Clear();
        _lines.AddRange(rows);
    }

    public void Close() => Status = BankStatementStatus.Closed;
    public void Reopen() => Status = BankStatementStatus.Open;
}

public class BankStatementLine
{
    private BankStatementLine() { } // EF

    internal BankStatementLine(int rowNo, DateOnly date, string? description, string? reference, decimal deposit, decimal withdrawal) =>
        (RowNo, LineDate, Description, Reference, Deposit, Withdrawal) = (rowNo, date, description, reference, deposit, withdrawal);

    public long Id { get; private set; }
    public int StatementId { get; private set; }
    public int RowNo { get; private set; }
    public DateOnly LineDate { get; private set; }
    public string? Description { get; private set; }
    public string? Reference { get; private set; }
    public decimal Deposit { get; private set; }
    public decimal Withdrawal { get; private set; }

    /// <summary>اثر روی مانده (واریز مثبت، برداشت منفی).</summary>
    public decimal Net => Deposit - Withdrawal;
}

/// <summary>
/// یک طرف تطبیق (trs.BankMatches): ردیف صورتحساب یا ردیف سند. ردیف‌های هم‌شماره (MatchNo) یک گروه‌اند و جمع
/// دو طرف برابر است (واریز بانک = بدهکار دفاتر، برداشت بانک = بستانکار دفاتر).
/// </summary>
public class BankMatch
{
    private BankMatch() { } // EF

    public BankMatch(int bankAccountId, int matchNo, long? statementLineId, long? voucherLineId, bool isAuto, int by, DateTime at)
    {
        if ((statementLineId is null) == (voucherLineId is null)) throw new DomainException("هر ردیف تطبیق دقیقاً یک طرف دارد.");
        (BankAccountId, MatchNo, StatementLineId, VoucherLineId, IsAuto, CreatedBy, CreatedAt) =
            (bankAccountId, matchNo, statementLineId, voucherLineId, isAuto, by, at);
    }

    public long Id { get; private set; }
    public int BankAccountId { get; private set; }
    public int MatchNo { get; private set; }
    public long? StatementLineId { get; private set; }
    public long? VoucherLineId { get; private set; }
    public bool IsAuto { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
}

/// <summary>
/// تطبیق خودکار یک‌به‌یک: هر ردیف صورتحساب با ردیف سند هم‌مبلغ و هم‌جهت در فاصله چند روز؛ اول آنکه شماره پیگیری‌اش
/// در شماره پیگیری یا شرح سند آمده، بعد نزدیک‌ترین تاریخ.
/// </summary>
public static class BankAutoMatch
{
    public sealed record Side(long Id, DateOnly Date, decimal Net, string? Reference, string? Text);

    public static List<(long StatementLine, long VoucherLine)> Find(IReadOnlyList<Side> statement, IReadOnlyList<Side> book, int toleranceDays)
    {
        var used = new HashSet<long>();
        var result = new List<(long, long)>();
        foreach (var s in statement.OrderBy(x => x.Date).ThenBy(x => x.Id))
        {
            var best = book.Where(b => !used.Contains(b.Id) && b.Net == s.Net && Math.Abs(b.Date.DayNumber - s.Date.DayNumber) <= toleranceDays)
                .OrderByDescending(b => RefHit(s.Reference, b))
                .ThenBy(b => Math.Abs(b.Date.DayNumber - s.Date.DayNumber))
                .ThenBy(b => b.Id)
                .FirstOrDefault();
            if (best is null) continue;
            used.Add(best.Id);
            result.Add((s.Id, best.Id));
        }
        return result;
    }

    private static bool RefHit(string? reference, Side book) =>
        reference is { Length: > 2 } r && ((book.Reference?.Contains(r) ?? false) || (book.Text?.Contains(r) ?? false));
}
