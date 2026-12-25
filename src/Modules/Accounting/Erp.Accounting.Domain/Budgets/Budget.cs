using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Accounting.Domain.Budgets;

public enum BudgetStatus : byte { Draft = 1, Approved = 2, Archived = 3 }

/// <summary>برخورد با هزینه بیش از بودجه هنگام ثبت سند.</summary>
public enum BudgetControl : byte { None = 0, Warn = 1, Block = 2 }

public enum BudgetBasis : byte
{
    /// <summary>جمع خرج تا پایان ماه در برابر جمع بودجه تا همان ماه.</summary>
    ToDate = 1,
    /// <summary>جمع خرج سال در برابر بودجه کل سال.</summary>
    Year = 2
}

/// <summary>حساب (کل یا معین)، عامل و مرکز هزینه؛ هر کدام خالی = «همه»، ولی دست‌کم یکی پر است. عامل و مرکز شناسه حساب تفصیلی‌اند.</summary>
public readonly record struct BudgetKey(int? AccountId, int? FactorId, int? CenterId)
{
    public bool IsEmpty => AccountId is null && FactorId is null && CenterId is null;
}

public sealed record BudgetLineInput(BudgetKey Key, string? Description, IReadOnlyList<decimal> Months);

/// <summary>
/// بودجه یک سال مالی (fin.Budgets). پیش‌نویس آزاد است و چند تا می‌شود داشت؛ در هر سال یکی «مصوب» است و گزارش و کنترل با همان است.
/// رقم بودجه مصوب دیگر دست نمی‌خورد و فقط با <see cref="BudgetChange"/> کم و زیاد می‌شود.
/// </summary>
public class Budget : AggregateRoot<int>
{
    public const int Months = 12;

    private readonly List<BudgetLine> _lines = [];

    private Budget() { } // EF

    public Budget(short fiscalYearId, int createdBy, DateTime nowUtc) => (FiscalYearId, CreatedBy, CreatedAt, Status) = (fiscalYearId, createdBy, nowUtc, BudgetStatus.Draft);

    public short FiscalYearId { get; private set; }
    public string Title { get; private set; } = null!;
    public BudgetStatus Status { get; private set; }
    public BudgetControl Control { get; private set; }
    public BudgetBasis Basis { get; private set; }
    /// <summary>هزینه‌ای که هیچ ردیف بودجه‌ای ندارد هم مثل بیش از بودجه است.</summary>
    public bool ControlUnbudgeted { get; private set; }
    public string? Description { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public int? ApprovedBy { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    public IReadOnlyCollection<BudgetLine> Lines => _lines.AsReadOnly();

    /// <summary>عنوان و شیوه کنترل در بودجه مصوب هم عوض می‌شود.</summary>
    public void SetHeader(string title, BudgetControl control, BudgetBasis basis, string? description, bool controlUnbudgeted = false)
    {
        if (Status == BudgetStatus.Archived) throw new DomainException("بودجه بایگانی‌شده اصلاح نمی‌شود.");
        if (!Enum.IsDefined(control) || !Enum.IsDefined(basis)) throw new DomainException("شیوه کنترل بودجه معتبر نیست.");
        Title = PersianText.NormalizeOrNull(title) is { } t ? t.Length <= 100 ? t : throw new DomainException("عنوان بودجه حداکثر ۱۰۰ نویسه است.") : throw new DomainException("عنوان بودجه الزامی است.");
        (Control, Basis, ControlUnbudgeted, Description) = (control, basis, controlUnbudgeted && control != BudgetControl.None, Limit(description, "شرح", 500));
    }

    /// <summary>ردیف با کلید سر جایش به‌روز می‌شود.</summary>
    public void SetLines(IReadOnlyList<BudgetLineInput> inputs)
    {
        if (Status != BudgetStatus.Draft) throw new DomainException("ردیف‌های بودجه مصوب فقط با متمم یا جابه‌جایی عوض می‌شود.");
        var keep = new List<BudgetLine>();
        foreach (var (input, row) in inputs.Select((x, i) => (x, i + 1)))
        {
            if (keep.Any(l => l.Key == input.Key)) throw new DomainException($"ردیف {row} تکراری است؛ حساب، مرکز و عامل هر ردیف باید یکتا باشد.");
            var line = _lines.FirstOrDefault(l => l.Key == input.Key);
            if (line is null) _lines.Add(line = new BudgetLine(input.Key));
            line.Set(row, input.Description, input.Months);
            keep.Add(line);
        }
        _lines.RemoveAll(l => !keep.Any(k => ReferenceEquals(k, l)));
    }

    /// <summary>ردیف تازه با رقم صفر در بودجه مصوب، تا متمم یا جابه‌جایی به آن مبلغ بدهد.</summary>
    public BudgetLine AddEmptyLine(BudgetKey key, string? description)
    {
        if (Status != BudgetStatus.Approved) throw new DomainException("ردیف صفر فقط به بودجه مصوب اضافه می‌شود.");
        if (_lines.Any(l => l.Key == key)) throw new DomainException("این ردیف در بودجه هست.");
        var line = new BudgetLine(key);
        line.Set(_lines.Select(l => l.RowNo).DefaultIfEmpty(0).Max() + 1, description, new decimal[Months]);
        _lines.Add(line);
        return line;
    }

    public void Approve(int userId, DateTime nowUtc)
    {
        if (Status == BudgetStatus.Approved) throw new DomainException("این بودجه قبلاً تصویب شده است.");
        if (_lines.Count == 0) throw new DomainException("بودجه بی‌ردیف تصویب نمی‌شود.");
        (Status, ApprovedBy, ApprovedAt) = (BudgetStatus.Approved, userId, nowUtc);
    }

    public void Archive()
    {
        if (Status != BudgetStatus.Approved) throw new DomainException("فقط بودجه مصوب بایگانی می‌شود.");
        Status = BudgetStatus.Archived;
    }

    /// <param name="hasChanges">متمم یا جابه‌جایی دارد.</param>
    public void ReturnToDraft(bool hasChanges)
    {
        if (Status == BudgetStatus.Draft) throw new DomainException("این بودجه پیش‌نویس است.");
        if (hasChanges) throw new DomainException("این بودجه متمم یا جابه‌جایی دارد و به پیش‌نویس برنمی‌گردد؛ اول آن‌ها را حذف کنید یا رقم‌ها را با متمم اصلاح کنید.");
        (Status, ApprovedBy, ApprovedAt) = (BudgetStatus.Draft, null, null);
    }

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;

    internal static string? Limit(string? text, string label, int max) =>
        PersianText.NormalizeOrNull(text) is { } t ? t.Length <= max ? t : throw new DomainException($"{label} حداکثر {max} نویسه است.") : null;
}

/// <summary>رقم هر دوره سال مالی برای یک کلید (fin.BudgetLines)؛ درآمد و هزینه هر دو مثبت نوشته می‌شوند.</summary>
public class BudgetLine : Entity<int>
{
    private BudgetLine() { } // EF

    internal BudgetLine(BudgetKey key)
    {
        if (key.IsEmpty) throw new DomainException("ردیف بودجه حساب، مرکز یا عامل هزینه می‌خواهد.");
        (AccountId, FactorId, CenterId) = (key.AccountId, key.FactorId, key.CenterId);
    }

    public int BudgetId { get; private set; }
    public int RowNo { get; private set; }
    public int? AccountId { get; private set; }
    public int? FactorId { get; private set; }
    public int? CenterId { get; private set; }
    public string? Description { get; private set; }
    public decimal M1 { get; private set; }
    public decimal M2 { get; private set; }
    public decimal M3 { get; private set; }
    public decimal M4 { get; private set; }
    public decimal M5 { get; private set; }
    public decimal M6 { get; private set; }
    public decimal M7 { get; private set; }
    public decimal M8 { get; private set; }
    public decimal M9 { get; private set; }
    public decimal M10 { get; private set; }
    public decimal M11 { get; private set; }
    public decimal M12 { get; private set; }

    public BudgetKey Key => new(AccountId, FactorId, CenterId);
    public decimal[] Amounts => [M1, M2, M3, M4, M5, M6, M7, M8, M9, M10, M11, M12];

    internal void Set(int rowNo, string? description, IReadOnlyList<decimal> months)
    {
        if (months.Count != Budget.Months) throw new DomainException($"ردیف {rowNo}: بودجه باید دوازده ماه داشته باشد.");
        if (months.Any(m => m < 0)) throw new DomainException($"ردیف {rowNo}: رقم بودجه منفی نمی‌شود؛ درآمد و هزینه هر دو مثبت نوشته می‌شوند.");
        var m = months.Select(x => Math.Round(x, 0, MidpointRounding.AwayFromZero)).ToArray();
        (RowNo, Description) = (rowNo, Budget.Limit(description, $"شرح ردیف {rowNo}", 200));
        (M1, M2, M3, M4, M5, M6, M7, M8, M9, M10, M11, M12) = (m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11]);
    }
}

public enum BudgetChangeKind : byte
{
    /// <summary>متمم: افزایش یا کاهش رقم ردیف‌ها.</summary>
    Amendment = 1,
    /// <summary>جابه‌جایی بین ردیف‌ها یا ماه‌ها؛ جمعش صفر است.</summary>
    Transfer = 2
}

public enum BudgetChangeStatus : byte { Draft = 1, Approved = 2 }

public sealed record BudgetChangeLineInput(int BudgetLineId, byte PeriodNo, decimal Amount);

/// <summary>متمم یا جابه‌جایی بودجه مصوب (fin.BudgetChanges)؛ تا تأیید نشود اثری ندارد.</summary>
public class BudgetChange : AggregateRoot<int>
{
    private readonly List<BudgetChangeLine> _lines = [];

    private BudgetChange() { } // EF

    public BudgetChange(int budgetId, int docNo, int createdBy, DateTime nowUtc) => (BudgetId, DocNo, CreatedBy, CreatedAt, Status) = (budgetId, docNo, createdBy, nowUtc, BudgetChangeStatus.Draft);

    public int BudgetId { get; private set; }
    public int DocNo { get; private set; }
    public DateOnly DocDate { get; private set; }
    public BudgetChangeKind Kind { get; private set; }
    public BudgetChangeStatus Status { get; private set; }
    public string? Description { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public int? ApprovedBy { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    public IReadOnlyCollection<BudgetChangeLine> Lines => _lines.AsReadOnly();

    public void Set(DateOnly date, BudgetChangeKind kind, string? description, IReadOnlyList<BudgetChangeLineInput> lines)
    {
        if (Status != BudgetChangeStatus.Draft) throw new DomainException("اصلاحیه تأییدشده عوض نمی‌شود؛ اول تأییدش را برگردانید.");
        if (!Enum.IsDefined(kind)) throw new DomainException("نوع اصلاحیه معتبر نیست.");
        if (lines.Count == 0) throw new DomainException("حداقل یک ردیف لازم است.");
        var rounded = lines.Select(l => l with { Amount = Math.Round(l.Amount, 0, MidpointRounding.AwayFromZero) }).ToList();
        for (var i = 0; i < rounded.Count; i++)
        {
            if (rounded[i].PeriodNo is < 1 or > Budget.Months) throw new DomainException($"ردیف {i + 1}: ماه معتبر نیست.");
            if (rounded[i].Amount == 0) throw new DomainException($"ردیف {i + 1}: مبلغ صفر است.");
        }
        if (kind == BudgetChangeKind.Transfer && rounded.Sum(l => l.Amount) is not 0 and var rest)
            throw new DomainException($"جمع جابه‌جایی باید صفر باشد (الان {rest:#,0})؛ از یک ردیف کم و به ردیف دیگر اضافه کنید.");
        (DocDate, Kind, Description) = (date, kind, Budget.Limit(description, "شرح", 500));
        _lines.Clear();
        _lines.AddRange(rounded.Select((l, i) => new BudgetChangeLine(i + 1, l.BudgetLineId, l.PeriodNo, l.Amount)));
    }

    public void Approve(int userId, DateTime nowUtc)
    {
        if (Status == BudgetChangeStatus.Approved) throw new DomainException("این اصلاحیه قبلاً تأیید شده است.");
        (Status, ApprovedBy, ApprovedAt) = (BudgetChangeStatus.Approved, userId, nowUtc);
    }

    public void ReturnToDraft()
    {
        if (Status == BudgetChangeStatus.Draft) throw new DomainException("این اصلاحیه پیش‌نویس است.");
        (Status, ApprovedBy, ApprovedAt) = (BudgetChangeStatus.Draft, null, null);
    }

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;
}

public class BudgetChangeLine : Entity<int>
{
    private BudgetChangeLine() { } // EF

    internal BudgetChangeLine(int rowNo, int budgetLineId, byte periodNo, decimal amount) => (RowNo, BudgetLineId, PeriodNo, Amount) = (rowNo, budgetLineId, periodNo, amount);

    public int ChangeId { get; private set; }
    public int RowNo { get; private set; }
    public int BudgetLineId { get; private set; }
    public byte PeriodNo { get; private set; }
    public decimal Amount { get; private set; }
}

/// <summary>قاعده‌های محاسبه بودجه، بدون دیتابیس.</summary>
public static class BudgetMath
{
    /// <summary>
    /// ردیف بودجه یک گردش: از ردیف‌هایی که همه بخش‌های پرشان با گردش یکی است، دقیق‌ترین (مرکز، بعد عامل، بعد معین، بعد کل). پس هر گردش فقط یک بار
    /// حساب می‌شود، حتی اگر هم حسابش بودجه داشته باشد هم مرکزش.
    /// </summary>
    public static T? Match<T>(IEnumerable<T> lines, Func<T, BudgetKey> key, int accountId, int? generalId, int? factorId, int? centerId) where T : class
    {
        var (best, score) = ((T?)null, -1);
        foreach (var line in lines)
        {
            var k = key(line);
            if (k.CenterId is int c && c != centerId || k.FactorId is int f && f != factorId) continue;
            if (k.AccountId is int a && a != accountId && a != generalId) continue;
            var s = (k.CenterId is null ? 0 : 8) + (k.FactorId is null ? 0 : 4) + (k.AccountId is null ? 0 : k.AccountId == accountId ? 2 : 1);
            if (s > score) (best, score) = (line, s);
        }
        return best;
    }

    /// <summary>تقسیم مبلغ سال بین ماه‌ها به نسبت وزن‌ها (همه صفر = مساوی)؛ جمع ماه‌ها همیشه همان مبلغ سال است.</summary>
    public static decimal[] Spread(decimal total, IReadOnlyList<decimal>? weights = null)
    {
        var w = (weights ?? []).Select(x => Math.Max(0, x)).ToArray();
        if (w.Length != Budget.Months || w.Sum() == 0) w = Enumerable.Repeat(1m, Budget.Months).ToArray();
        var sum = w.Sum();
        var result = new decimal[w.Length];
        var (share, before) = (0m, 0m);
        for (var i = 0; i < w.Length; i++)
        {
            share += w[i];
            var upTo = Math.Round(total * share / sum, 0, MidpointRounding.AwayFromZero);
            (result[i], before) = (upTo - before, upTo);
        }
        return result;
    }

    public static decimal[] Cumulate(IReadOnlyList<decimal> months)
    {
        var result = new decimal[months.Count];
        for (var i = 0; i < months.Count; i++) result[i] = months[i] + (i == 0 ? 0 : result[i - 1]);
        return result;
    }

    /// <summary>اولین ماهی که خرج از بودجه بیشتر شده و همین سند در آن سهم دارد؛ null = در حد بودجه.</summary>
    /// <param name="spent">خرج هر ماه با همین سند.</param>
    /// <param name="delta">سهم همین سند در هر ماه.</param>
    public static (int Month, decimal Limit, decimal Spent)? Over(BudgetBasis basis, IReadOnlyList<decimal> budget, IReadOnlyList<decimal> spent, IReadOnlyList<decimal> delta)
    {
        var (b, s, d) = (Cumulate(budget), Cumulate(spent), Cumulate(delta));
        if (basis == BudgetBasis.Year) return d[^1] > 0 && s[^1] > b[^1] ? (budget.Count, b[^1], s[^1]) : null;
        for (var m = 0; m < budget.Count; m++) if (d[m] > 0 && s[m] > b[m]) return (m + 1, b[m], s[m]);
        return null;
    }
}
