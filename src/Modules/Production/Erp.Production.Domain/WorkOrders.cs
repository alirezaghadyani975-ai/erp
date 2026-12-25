using Erp.Inventory.Contracts;
using Erp.SharedKernel.Domain;

namespace Erp.Production.Domain;

public enum WorkOrderStatus : byte
{
    /// <summary>در برنامه؛ هنوز اجازه تولید ندارد ولی در برنامه‌ریزی مواد حساب می‌شود.</summary>
    Planned = 1,
    /// <summary>آزاد برای تولید: گزارش تولید می‌پذیرد.</summary>
    Released = 2,
    /// <summary>باقی‌مانده دیگر تولید نمی‌شود.</summary>
    Closed = 3
}

/// <summary>
/// دستور تولید (prd.WorkOrders): چه محصولی، با کدام فرمول، چقدر و تا کی. اختیاری است و سند انبار و حسابداری ندارد؛
/// تولیدشده‌اش جمع گزارش‌های تولید وصل به آن و مواد لازمش از روی فرمول فعلی حساب می‌شود.
/// </summary>
public class WorkOrder : AggregateRoot<long>
{
    private WorkOrder() { } // EF

    public WorkOrder(int docNo, int createdBy, DateTime nowUtc) => (DocNo, CreatedBy, CreatedAt, Status) = (docNo, createdBy, nowUtc, WorkOrderStatus.Planned);

    public int DocNo { get; private set; }
    public DateOnly DocDate { get; private set; }
    public int BomId { get; private set; }
    public int ProductId { get; private set; }
    public decimal Quantity { get; private set; }
    public DateOnly? StartDate { get; private set; }
    public DateOnly DueDate { get; private set; }
    public int OutputWarehouseId { get; private set; }
    /// <summary>ردیف سفارش فروشی که این دستور برای آن است (فقط برای پیگیری).</summary>
    public long? SalesOrderLineId { get; private set; }
    public WorkOrderStatus Status { get; private set; }
    public DateTime? ReleasedAt { get; private set; }
    public string? CloseReason { get; private set; }
    public string? Description { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    /// <param name="done">مقداری که تا حالا گزارش تولیدش ثبت شده.</param>
    public void Set(DateOnly date, Bom bom, decimal quantity, DateOnly? start, DateOnly due, int warehouseId, string? description, decimal done, long? salesOrderLineId = null)
    {
        if (Status == WorkOrderStatus.Closed) throw new DomainException("دستور تولید بسته اصلاح نمی‌شود؛ اول «دوباره باز» کنید.");
        if (quantity <= 0) throw new DomainException("مقدار دستور تولید باید بیشتر از صفر باشد.");
        if (warehouseId <= 0) throw new DomainException("انبار رسید محصول الزامی است.");
        if (start > due) throw new DomainException("تاریخ شروع بعد از موعد تحویل است.");
        if (done > 0 && bom.ProductId != ProductId) throw new DomainException("از این دستور تولید ثبت شده است و محصولش عوض نمی‌شود.");
        if (quantity < done && quantity != Quantity) throw new DomainException($"{done:#,0.######} از این دستور تولید شده است و مقدار کمتر از آن نمی‌شود.");
        (DocDate, BomId, ProductId, Quantity, StartDate, DueDate, OutputWarehouseId, Description, SalesOrderLineId) =
            (date, bom.Id, bom.ProductId, Math.Round(quantity, 6), start, due, warehouseId, OrderText.Optional(description, "شرح", 500), salesOrderLineId ?? SalesOrderLineId);
    }

    public void Release(DateTime nowUtc)
    {
        if (Status != WorkOrderStatus.Planned) throw new DomainException(Status == WorkOrderStatus.Released ? "این دستور قبلاً آزاد شده است." : "دستور بسته آزاد نمی‌شود؛ اول «دوباره باز» کنید.");
        (Status, ReleasedAt) = (WorkOrderStatus.Released, nowUtc);
    }

    /// <summary>برگشت به برنامه، تا وقتی گزارش تولیدی ندارد.</summary>
    public void Hold(decimal done)
    {
        if (Status != WorkOrderStatus.Released) throw new DomainException("فقط دستور آزادشده به برنامه برمی‌گردد.");
        if (done > 0) throw new DomainException("از این دستور تولید ثبت شده است و به برنامه برنمی‌گردد.");
        (Status, ReleasedAt) = (WorkOrderStatus.Planned, null);
    }

    public void Close(string? reason)
    {
        if (Status == WorkOrderStatus.Closed) throw new DomainException("این دستور قبلاً بسته شده است.");
        (Status, CloseReason) = (WorkOrderStatus.Closed, OrderText.Optional(reason, "علت بستن", 300));
    }

    public void Reopen()
    {
        if (Status != WorkOrderStatus.Closed) throw new DomainException("این دستور باز است.");
        (Status, CloseReason) = (ReleasedAt is null ? WorkOrderStatus.Planned : WorkOrderStatus.Released, null);
    }

    public void Touch(DateTime nowUtc) => UpdatedAt = nowUtc;
}

/// <summary>ظرفیت روزانه یک مرکز تولیدی (prd.CenterCapacities) در روز کاری؛ خالی = نامحدود.</summary>
public class CenterCapacity
{
    private CenterCapacity() { } // EF

    public CenterCapacity(int costCenterId) => CostCenterId = costCenterId;

    public int CostCenterId { get; private set; }
    public decimal? ManHoursPerDay { get; private set; }
    public decimal? MachineHoursPerDay { get; private set; }

    public void Set(decimal? man, decimal? machine)
    {
        if (man <= 0 || machine <= 0) throw new DomainException("ظرفیت باید بیشتر از صفر باشد؛ برای نامحدود خالی بگذارید.");
        (ManHoursPerDay, MachineHoursPerDay) = (man is { } a ? Math.Round(a, 2) : null, machine is { } b ? Math.Round(b, 2) : null);
    }
}
