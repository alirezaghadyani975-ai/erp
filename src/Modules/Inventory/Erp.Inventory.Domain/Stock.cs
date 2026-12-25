using Erp.Inventory.Contracts;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Inventory.Domain;

/// <summary>انبار (inv.Warehouses).</summary>
public class Warehouse : AggregateRoot<int>
{
    private Warehouse() { } // EF

    public Warehouse(string code, string title, int? keeperId, string? notes) => Update(code, title, keeperId, notes);

    public string Code { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public int? KeeperId { get; private set; }
    public bool IsActive { get; private set; } = true;
    public string? Notes { get; private set; }

    public void Update(string code, string title, int? keeperId, string? notes)
    {
        var c = PersianText.NormalizeOrNull(code) ?? throw new DomainException("کد انبار الزامی است.");
        if (c.Length > 10) throw new DomainException("کد انبار حداکثر ۱۰ نویسه است.");
        Code = c;
        Title = Texts.Required(title, "عنوان انبار", 100);
        KeeperId = keeperId is > 0 ? keeperId : null;
        Notes = Optional(notes, "توضیحات", 500);
    }

    public void Activate() => IsActive = true;
    public void Deactivate() => IsActive = false;

    internal static string? Optional(string? value, string label, int max)
    {
        var v = PersianText.NormalizeOrNull(value);
        return v is null || v.Length <= max ? v : throw new DomainException($"{label} حداکثر {max} نویسه است.");
    }
}

/// <summary>ردیف ورودی سند انبار.</summary>
/// <param name="SourceLineId">برگشت: ردیف حواله فروش یا رسید خرید مبدأ.</param>
/// <param name="EnteredPrice">اول دوره: فی (الزامی)؛ رسید خرید: فی تقریبی تا رسیدن فاکتور.</param>
/// <param name="Lots">سری‌های ساخت؛ جمع مقدارشان همان مقدار ردیف است (کالای بی‌رهگیری: خالی).</param>
/// <param name="OrderLineId">حواله فروش: ردیف سفارش فروش؛ رسید خرید: ردیف سفارش خرید.</param>
public sealed record StockLineInput(int ItemId, decimal Quantity, long? SourceLineId = null, int? CostFactorId = null,
    int? CostCenterId = null, decimal? EnteredPrice = null, string? Description = null, PackInput? Pack = null, long? OrderLineId = null, IReadOnlyList<LotQuantity>? Lots = null);

/// <summary>
/// رسید یا حواله انبار (inv.StockDocs). سند حسابداری مستقیم ندارد؛ بها و سند با محاسبه ماهانه بهای تمام‌شده می‌آید.
/// موجودی منفی را سرویس پیش از ذخیره (و تریگر دیتابیس به‌عنوان پشتیبان) کنترل می‌کند.
/// </summary>
public class StockDoc : AggregateRoot<long>
{
    private readonly List<StockDocLine> _lines = [];

    private StockDoc() { } // EF

    public StockDoc(StockDocType docType, int docNo, int createdBy, DateTime nowUtc)
    {
        if (!Enum.IsDefined(docType)) throw new DomainException("نوع سند انبار معتبر نیست.");
        if (docNo <= 0) throw new DomainException("شماره سند انبار نامعتبر است.");
        DocType = docType;
        DocNo = docNo;
        CreatedBy = createdBy;
        CreatedAt = nowUtc;
    }

    public StockDocType DocType { get; private set; }
    public int DocNo { get; private set; }
    public DateOnly DocDate { get; private set; }
    public int WarehouseId { get; private set; }
    public int? PartyId { get; private set; }
    public string? Description { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public byte[] RowVer { get; private set; } = [];
    /// <summary>ماژول سازنده (مثلاً production)؛ سند ساخته‌شده از ماژول دیگر از فرم انبار اصلاح نمی‌شود.</summary>
    public string? SourceModule { get; private set; }
    public long? SourceId { get; private set; }

    public void SetSource(string module, long id) => (SourceModule, SourceId) = (module, id);

    public IReadOnlyList<StockDocLine> Lines => _lines.AsReadOnly();

    public bool IsReceipt => DocType.IsReceipt();

    public void SetHeader(DateOnly date, int warehouseId, int? partyId, string? description)
    {
        if (warehouseId <= 0) throw new DomainException("انبار الزامی است.");
        if (DocType.HasParty() && partyId is not > 0) throw new DomainException($"{DocType.PartyTitle()} الزامی است.");
        DocDate = date;
        WarehouseId = warehouseId;
        PartyId = DocType.HasParty() ? partyId : null;
        Description = Warehouse.Optional(description, "شرح", 500);
    }

    /// <summary>جایگزینی کامل ردیف‌ها.</summary>
    public void SetLines(IEnumerable<StockLineInput> lines)
    {
        var list = lines.ToList();
        if (list.Count == 0) throw new DomainException("حداقل یک ردیف کالا لازم است.");
        if (list.Count > 500) throw new DomainException("تعداد ردیف‌ها بیش از حد مجاز است.");
        var sources = list.Where(l => l.SourceLineId is not null).Select(l => l.SourceLineId).ToList();
        if (sources.Distinct().Count() != sources.Count) throw new DomainException("یک ردیف مبدأ دو بار آمده است.");

        _lines.Clear();
        short row = 0;
        foreach (var l in list)
        {
            row++;
            if (l.ItemId <= 0) throw new DomainException($"ردیف {row}: کالا الزامی است.");
            if (l.Quantity <= 0) throw new DomainException($"ردیف {row}: مقدار باید بزرگتر از صفر باشد.");
            if (DocType.IsReturn() && l.SourceLineId is not > 0)
                throw new DomainException($"ردیف {row}: ردیف {DocType.SourceType()!.Value.Title()} مبدأ الزامی است.");
            if (DocType == StockDocType.Consumption && l.CostFactorId is not > 0)
                throw new DomainException($"ردیف {row}: عامل هزینه مصرف الزامی است.");
            if (DocType == StockDocType.Opening && l.EnteredPrice is null)
                throw new DomainException($"ردیف {row}: فی موجودی اول دوره الزامی است.");
            if (l.EnteredPrice < 0) throw new DomainException($"ردیف {row}: فی نمی‌تواند منفی باشد.");

            var price = DocType is StockDocType.Opening or StockDocType.CountSurplus && l.EnteredPrice is { } p ? Math.Round(p, 4) : (decimal?)null;
            _lines.Add(new StockDocLine(row, l.ItemId, Math.Round(l.Quantity, 6),
                DocType.IsReturn() ? l.SourceLineId : null,
                DocType == StockDocType.Consumption ? l.CostFactorId : null,
                DocType == StockDocType.Consumption ? l.CostCenterId : null,
                price, Warehouse.Optional(l.Description, $"شرح ردیف {row}", 500), l.Pack,
                DocType == StockDocType.SalesIssue ? l.OrderLineId : null, DocType == StockDocType.PurchaseReceipt ? l.OrderLineId : null, l.Lots));
        }
    }

    public void ClearLines() => _lines.Clear();

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;
}

/// <summary>وضعیت اجرای محاسبه بهای تمام‌شده یک ماه.</summary>
public enum CostRunStatus : byte
{
    Computed = 1,
    /// <summary>بعد از محاسبه، سند انبار یا فاکتور خرید آن ماه یا ماه‌های قبل تغییر کرده است.</summary>
    Stale = 2
}

/// <summary>اجرای محاسبه بهای تمام‌شده یک دوره مالی (inv.CostRuns)؛ سند حسابداری ماه با کلید همین شناسه صادر می‌شود.</summary>
public class CostRun
{
    public const string Module = "inventory";
    public const string DocType = "inv_cost";

    private CostRun() { } // EF

    public CostRun(int fiscalPeriodId, DateOnly start, DateOnly end)
    {
        FiscalPeriodId = fiscalPeriodId;
        StartDate = start;
        EndDate = end;
    }

    public int Id { get; private set; }
    public int FiscalPeriodId { get; private set; }
    public DateOnly StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public CostRunStatus Status { get; private set; }
    public DateTime RunAt { get; private set; }
    public int RunBy { get; private set; }

    public void Done(int userId, DateTime nowUtc)
    {
        Status = CostRunStatus.Computed;
        RunBy = userId;
        RunAt = nowUtc;
    }
}

/// <summary>مانده پایان ماه هر کالا × انبار (inv.CostBalances)؛ مانده اول ماه بعد.</summary>
public class CostBalance
{
    private CostBalance() { } // EF

    public CostBalance(int runId, int itemId, int warehouseId, decimal quantity, decimal amount, decimal laborAmount = 0, decimal overheadAmount = 0)
    {
        RunId = runId;
        ItemId = itemId;
        WarehouseId = warehouseId;
        Quantity = quantity;
        Amount = amount;
        LaborAmount = laborAmount;
        OverheadAmount = overheadAmount;
    }

    public int RunId { get; private set; }
    public int ItemId { get; private set; }
    public int WarehouseId { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal Amount { get; private set; }
    /// <summary>سهم دستمزد و سربار در مبلغ (محصول و نیم‌ساخته)؛ مواد = مبلغ − دستمزد − سربار.</summary>
    public decimal LaborAmount { get; private set; }
    public decimal OverheadAmount { get; private set; }
}

/// <summary>
/// اختلاف بهای فاکتور خریدی که بعد از بسته شدن ماهِ رسید رسیده (inv.CostAdjustments)؛ در اولین ماه باز ثبت می‌شود.
/// </summary>
public class CostAdjustment
{
    private CostAdjustment() { } // EF

    public CostAdjustment(int runId, long receiptLineId, int itemId, int? warehouseId, decimal amount)
    {
        RunId = runId;
        ReceiptLineId = receiptLineId;
        ItemId = itemId;
        WarehouseId = warehouseId;
        Amount = amount;
    }

    public int Id { get; private set; }
    public int RunId { get; private set; }
    public long ReceiptLineId { get; private set; }
    public int ItemId { get; private set; }
    /// <summary>انباری که سهم موجودی روی آن می‌نشیند؛ null = سهم کالای خارج‌شده (بهای تمام‌شده).</summary>
    public int? WarehouseId { get; private set; }
    public decimal Amount { get; private set; }

    /// <summary>
    /// تقسیم اختلاف: سهم هر واحدی که هنوز در انبار است روی موجودی (اول انبار رسید، بعد بقیه)، باقی روی بهای تمام‌شده.
    /// مقدارهای مصرف‌شده از <paramref name="available"/> کم می‌شود تا دو رسید یک کالا روی یک موجودی ننشینند.
    /// </summary>
    public static List<(int? WarehouseId, decimal Amount)> Split(decimal difference, decimal receiptQuantity, int receiptWarehouse,
        IDictionary<int, decimal> available)
    {
        var parts = new List<(int? WarehouseId, decimal Amount)>();
        decimal left = receiptQuantity, rest = difference;
        foreach (var warehouse in available.Keys.OrderBy(w => w == receiptWarehouse ? 0 : 1).ThenBy(w => w).ToList())
        {
            var take = Math.Min(available[warehouse], left);
            if (take <= 0) continue;
            left -= take;
            available[warehouse] -= take;
            var amount = left == 0 ? rest : Math.Round(difference * take / receiptQuantity, 0, MidpointRounding.AwayFromZero);
            rest -= amount;
            if (amount != 0) parts.Add((warehouse, amount));
        }
        if (rest != 0) parts.Add((null, rest));
        return parts;
    }
}

/// <summary>عنصر بها (inv.StockLineCosts.Element).</summary>
public enum CostElement : byte
{
    Material = 1,
    DirectLabor = 2,
    Overhead = 3
}

/// <summary>ردیف رسید یا حواله (inv.StockDocLines).</summary>
public class StockDocLine
{
    private StockDocLine() { } // EF

    internal StockDocLine(short rowNo, int itemId, decimal quantity, long? sourceLineId, int? costFactorId, int? costCenterId,
        decimal? enteredPrice, string? description, PackInput? pack = null, long? salesOrderLineId = null, long? purchaseOrderLineId = null, IReadOnlyList<LotQuantity>? lots = null)
    {
        (PackUnitId, PackQuantity) = (pack?.UnitId, pack is null ? null : Math.Round(pack.Quantity, 6));
        (SalesOrderLineId, PurchaseOrderLineId) = (salesOrderLineId, purchaseOrderLineId);
        RowNo = rowNo;
        ItemId = itemId;
        Quantity = quantity;
        SourceLineId = sourceLineId;
        CostFactorId = costFactorId;
        CostCenterId = costCenterId;
        EnteredPrice = enteredPrice;
        Description = description;
        if (lots is null || lots.Count == 0) return;
        if (lots.GroupBy(l => l.LotId).Any(g => g.Count() > 1)) throw new DomainException($"ردیف {rowNo}: یک سری ساخت دو بار آمده است.");
        if (lots.Any(l => l.Quantity <= 0)) throw new DomainException($"ردیف {rowNo}: مقدار هر سری باید بزرگتر از صفر باشد.");
        if (lots.Sum(l => l.Quantity) is var sum && sum != quantity) throw new DomainException($"ردیف {rowNo}: جمع سری‌ها {sum:#,0.######} است و مقدار ردیف {quantity:#,0.######}.");
        _lots.AddRange(lots.Select(l => new StockLineLot(l.LotId, l.Quantity)));
    }

    private readonly List<StockLineLot> _lots = [];
    /// <summary>سری‌های ساخت این ردیف.</summary>
    public IReadOnlyList<StockLineLot> Lots => _lots.AsReadOnly();

    public long Id { get; private set; }
    public long DocId { get; private set; }
    public short RowNo { get; private set; }
    public int ItemId { get; private set; }
    public decimal Quantity { get; private set; }
    public long? SourceLineId { get; private set; }
    public int? CostFactorId { get; private set; }
    public int? CostCenterId { get; private set; }
    public decimal? EnteredPrice { get; private set; }
    /// <summary>نتیجه محاسبه بهای تمام‌شده (مرحله ۲).</summary>
    public decimal? UnitCost { get; private set; }
    public decimal? Amount { get; private set; }
    public string? Description { get; private set; }
    /// <summary>مقداری که کاربر با واحد فرعی نوشته؛ محاسبه‌ها همیشه با <see cref="Quantity"/> است.</summary>
    public short? PackUnitId { get; private set; }
    public decimal? PackQuantity { get; private set; }
    public long? SalesOrderLineId { get; private set; }
    public long? PurchaseOrderLineId { get; private set; }
    public long? OrderLineId => SalesOrderLineId ?? PurchaseOrderLineId;
}
