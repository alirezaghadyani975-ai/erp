using Erp.SharedKernel.Domain;

namespace Erp.Inventory.Domain;

public enum StockCountStatus : byte
{
    /// <summary>در حال شمارش؛ هنوز اثری روی موجودی ندارد.</summary>
    Counting = 1,
    /// <summary>بسته؛ اختلاف با رسید اضافی و حواله کسری ثبت شده است.</summary>
    Closed = 2
}

public sealed record StockCountInput(int ItemId, decimal? Count1, decimal? Count2, decimal? Count3, decimal? SurplusPrice, string? Note, int? LotId = null);

/// <summary>انبارگردانی (inv.StockCounts): موجودی واقعی یک انبار در پایان یک روز.</summary>
public class StockCount : AggregateRoot<long>
{
    public const string Module = "count";
    public const int MaxLines = 20_000;

    private readonly List<StockCountLine> _lines = [];

    private StockCount() { } // EF

    public StockCount(int docNo, int createdBy, DateTime nowUtc)
    {
        if (docNo <= 0) throw new DomainException("شماره انبارگردانی نامعتبر است.");
        (DocNo, CreatedBy, CreatedAt, Status) = (docNo, createdBy, nowUtc, StockCountStatus.Counting);
    }

    public int DocNo { get; private set; }
    public DateOnly DocDate { get; private set; }
    public int WarehouseId { get; private set; }
    public StockCountStatus Status { get; private set; }
    public string? Description { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public int? ClosedBy { get; private set; }
    public DateTime? ClosedAt { get; private set; }
    public byte[] RowVer { get; private set; } = [];

    public IReadOnlyList<StockCountLine> Lines => _lines.AsReadOnly();

    public void SetHeader(DateOnly date, int warehouseId, string? description)
    {
        EnsureCounting("اصلاح");
        if (warehouseId <= 0) throw new DomainException("انبار الزامی است.");
        (DocDate, WarehouseId, Description) = (date, warehouseId, Warehouse.Optional(description, "شرح", 500));
    }

    /// <summary>ردیف‌ها با کالا جفت می‌شوند تا ردیفی که عوض نشده دست نخورد (تاریخچه خوانا و ذخیره سبک).</summary>
    public void SetLines(IReadOnlyCollection<StockCountInput> lines)
    {
        EnsureCounting("اصلاح");
        if (lines.Count == 0) throw new DomainException("حداقل یک کالا برای شمارش لازم است.");
        if (lines.Count > MaxLines) throw new DomainException($"در هر انبارگردانی حداکثر {MaxLines:#,0} کالا می‌آید.");
        if (lines.GroupBy(l => (l.ItemId, l.LotId)).Any(g => g.Count() > 1)) throw new DomainException("یک کالا (یا یک سری آن) دو بار در انبارگردانی آمده است.");
        var byItem = lines.Select(l => (l.ItemId, l.LotId)).ToHashSet();
        _lines.RemoveAll(l => !byItem.Contains((l.ItemId, l.LotId)));
        var existing = _lines.ToDictionary(l => (l.ItemId, l.LotId));
        var row = 0;
        foreach (var l in lines)
        {
            row++;
            if (l.ItemId <= 0) throw new DomainException($"ردیف {row}: کالا الزامی است.");
            if (l.Count1 < 0 || l.Count2 < 0 || l.Count3 < 0) throw new DomainException($"ردیف {row}: شمارش نمی‌تواند منفی باشد.");
            if (l.SurplusPrice < 0) throw new DomainException($"ردیف {row}: فی نمی‌تواند منفی باشد.");
            if (l.Count1 is null && (l.Count2 is not null || l.Count3 is not null)) throw new DomainException($"ردیف {row}: اول «شمارش اول» را وارد کنید.");
            if (!existing.TryGetValue((l.ItemId, l.LotId), out var line)) _lines.Add(line = new StockCountLine(l.ItemId, l.LotId));
            line.Set(row, l);
        }
    }

    /// <param name="book">موجودی سیستم کالاها (یا سری‌ها) در پایان روز شمارش.</param>
    public void Close(IReadOnlyDictionary<(int ItemId, int? LotId), decimal> book, int userId, DateTime nowUtc)
    {
        EnsureCounting("بستن");
        EnsureRecounted();
        // کالای شمرده‌نشده بدون موجودی ثابت‌شده می‌ماند: نه اختلاف دارد و نه سندهایش قفل می‌شود
        foreach (var l in _lines) l.Freeze(l.Final is null ? null : book.GetValueOrDefault((l.ItemId, l.LotId)));
        if (_lines.All(l => l.Final is null)) throw new DomainException("هنوز کالایی شمرده نشده است.");
        (Status, ClosedBy, ClosedAt) = (StockCountStatus.Closed, userId, nowUtc);
    }

    public void EnsureRecounted()
    {
        if (_lines.Where(l => l.NeedsRecount).Select(l => l.RowNo).Order().ToList() is { Count: > 0 } rows)
            throw new DomainException($"ردیف {string.Join("، ", rows.Take(5))}{(rows.Count > 5 ? $" و {rows.Count - 5} ردیف دیگر" : "")}: شمارش اول و دوم یکی نیست؛ شمارش سوم لازم است.");
    }

    public void Reopen()
    {
        if (Status != StockCountStatus.Closed) throw new DomainException("این انبارگردانی باز است.");
        foreach (var l in _lines) l.Freeze(null);
        (Status, ClosedBy, ClosedAt) = (StockCountStatus.Counting, null, null);
    }

    public void EnsureCounting(string action)
    {
        if (Status == StockCountStatus.Closed)
            throw new DomainException($"انبارگردانی {DocNo:000000} بسته شده و {action} نمی‌شود؛ اول «باز کردن دوباره» را بزنید.");
    }

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;
}

/// <summary>یک کالای انبارگردانی (inv.StockCountLines).</summary>
public class StockCountLine
{
    private StockCountLine() { } // EF

    internal StockCountLine(int itemId, int? lotId) => (ItemId, LotId) = (itemId, lotId);

    public long Id { get; private set; }
    public long CountId { get; private set; }
    public int RowNo { get; private set; }
    public int ItemId { get; private set; }
    /// <summary>کالای سری‌دار سری به سری شمرده می‌شود.</summary>
    public int? LotId { get; private set; }
    public decimal? Count1 { get; private set; }
    public decimal? Count2 { get; private set; }
    public decimal? Count3 { get; private set; }
    public decimal? SurplusPrice { get; private set; }
    /// <summary>موجودی سیستم هنگام بستن؛ null = باز یا شمرده‌نشده.</summary>
    public decimal? BookQuantity { get; private set; }
    public string? Note { get; private set; }

    public decimal? Final => FinalOf(Count1, Count2, Count3);
    public bool NeedsRecount => NeedsRecountOf(Count1, Count2, Count3);

    /// <summary>شمارش سوم اگر هست، وگرنه اول وقتی دومی نیست یا با آن یکی است؛ null = شمرده نشده یا شمارش سوم لازم دارد.</summary>
    public static decimal? FinalOf(decimal? first, decimal? second, decimal? third) =>
        third ?? (second is null || second == first ? first : null);

    public static bool NeedsRecountOf(decimal? first, decimal? second, decimal? third) => third is null && second is not null && second != first;

    internal void Set(int rowNo, StockCountInput l)
    {
        static decimal? Q(decimal? v) => v is { } x ? Math.Round(x, 6) : null;
        (RowNo, Count1, Count2, Count3) = (rowNo, Q(l.Count1), Q(l.Count2), Q(l.Count3));
        SurplusPrice = l.SurplusPrice is > 0 ? Math.Round(l.SurplusPrice.Value, 4) : null;
        Note = Warehouse.Optional(l.Note, $"توضیح ردیف {rowNo}", 200);
    }

    internal void Freeze(decimal? book) => BookQuantity = book;
}
