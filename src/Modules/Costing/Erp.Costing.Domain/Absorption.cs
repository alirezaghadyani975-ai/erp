using Erp.Costing.Contracts;
using Erp.SharedKernel.Domain;

namespace Erp.Costing.Domain;

/// <summary>
/// نرخ ساعتی دستمزد مستقیم یک ماه (cost.LaborRateRuns): سه نرخ هر کارمند و نرخ انتخابی که محاسبه بهای تمام‌شده با آن جذب می‌کند.
/// </summary>
public class LaborRateRun : AggregateRoot<int>
{
    private readonly List<LaborRate> _rates = [];

    private LaborRateRun() { } // EF

    public LaborRateRun(int fiscalPeriodId) => (FiscalPeriodId, Basis) = (fiscalPeriodId, LaborRateBasis.Production);

    public int FiscalPeriodId { get; private set; }
    public LaborRateBasis Basis { get; private set; }
    public int ComputedBy { get; private set; }
    public DateTime ComputedAt { get; private set; }
    public string? Notes { get; private set; }
    public IReadOnlyList<LaborRate> Rates => _rates.AsReadOnly();

    public void Replace(IEnumerable<LaborRate> rates, int by, DateTime at)
    {
        _rates.Clear();
        _rates.AddRange(rates);
        (ComputedBy, ComputedAt) = (by, at);
    }

    public void SetBasis(LaborRateBasis basis, string? notes)
    {
        if (!Enum.IsDefined(basis)) throw new DomainException("نرخ جذب دستمزد معتبر نیست.");
        Basis = basis;
        Notes = Texts.Optional(notes, "توضیحات", 500);
    }

    /// <summary>میانگین نرخ ماه برای مبنا (جمع هزینه ÷ جمع ساعت)؛ برای اپراتور بی‌نرخ و گزارش بدون اپراتور.</summary>
    public decimal? AverageRate(LaborRateBasis basis)
    {
        var rows = _rates.Where(r => r.Hours(basis) > 0).ToList();
        var hours = rows.Sum(r => r.Hours(basis));
        return hours > 0 ? Math.Round(rows.Sum(r => r.Cost) / hours, 2) : null;
    }
}

/// <summary>نرخ‌های یک کارمند در یک ماه؛ هزینه و ساعت‌ها سهم مراکز تولیدی‌اند.</summary>
public class LaborRate
{
    private LaborRate() { } // EF

    public LaborRate(int employeeId, decimal productionShare, decimal cost, decimal payrollHours, decimal? presenceHours, decimal productionHours)
    {
        EmployeeId = employeeId;
        ProductionShare = Math.Round(productionShare, 2);
        Cost = Math.Round(cost, 0);
        PayrollHours = Math.Round(payrollHours, 2);
        PresenceHours = presenceHours is decimal p ? Math.Round(p, 2) : null;
        ProductionHours = Math.Round(productionHours, 2);
        PayrollRate = Divide(Cost, PayrollHours);
        PresenceRate = PresenceHours is decimal ph ? Divide(Cost, ph) : null;
        ProductionRate = Divide(Cost, ProductionHours);
    }

    public int RunId { get; private set; }
    public int EmployeeId { get; private set; }
    public decimal ProductionShare { get; private set; }
    public decimal Cost { get; private set; }
    public decimal PayrollHours { get; private set; }
    public decimal? PresenceHours { get; private set; }
    public decimal ProductionHours { get; private set; }
    public decimal? PayrollRate { get; private set; }
    public decimal? PresenceRate { get; private set; }
    public decimal? ProductionRate { get; private set; }

    public decimal? Rate(LaborRateBasis basis) => basis switch
    {
        LaborRateBasis.Payroll => PayrollRate,
        LaborRateBasis.Presence => PresenceRate,
        _ => ProductionRate
    };

    public decimal Hours(LaborRateBasis basis) => basis switch
    {
        LaborRateBasis.Payroll => PayrollHours,
        LaborRateBasis.Presence => PresenceHours ?? 0,
        _ => ProductionHours
    };

    private static decimal? Divide(decimal cost, decimal hours) => hours > 0 ? Math.Round(cost / hours, 2) : null;
}

/// <summary>
/// مبنای تسهیم یک مرکز خدماتی/اداری از تاریخ اثر (cost.ServiceBases): مقدار مبنا (مثلاً کیلووات، متر، نفر) برای هر مرکز گیرنده.
/// سهم هر گیرنده = مقدارش ÷ جمع مقادیر.
/// </summary>
public class ServiceBase : AggregateRoot<int>
{
    private readonly List<ServiceBaseLine> _lines = [];

    private ServiceBase() { } // EF

    public ServiceBase(int centerId, DateOnly effectiveDate) => (CenterId, EffectiveDate) = (centerId, effectiveDate);

    public int CenterId { get; private set; }
    public DateOnly EffectiveDate { get; private set; }
    public int? BaseId { get; private set; }
    public string? Notes { get; private set; }
    public IReadOnlyList<ServiceBaseLine> Lines => _lines.AsReadOnly();

    public void Update(DateOnly effectiveDate, int? baseId, string? notes,
        IReadOnlyList<(int CenterId, CostFunction Function, string Title, decimal Quantity)> targets)
    {
        if (targets.Count == 0) throw new DomainException("دست‌کم یک مرکز گیرنده با مقدار مبنا لازم است.");
        var seen = new HashSet<int>();
        foreach (var t in targets)
        {
            if (t.CenterId == CenterId) throw new DomainException("مرکز نمی‌تواند به خودش تسهیم شود.");
            if (!seen.Add(t.CenterId)) throw new DomainException($"مرکز «{t.Title}» دو بار آمده است.");
            if (t.Quantity <= 0) throw new DomainException($"مقدار مبنای «{t.Title}» باید بیشتر از صفر باشد.");
            if (t.Function == CostFunction.Selling) throw new DomainException($"به مرکز فروش و توزیع («{t.Title}») تسهیم نمی‌شود.");
        }
        EffectiveDate = effectiveDate;
        BaseId = baseId;
        Notes = Texts.Optional(notes, "توضیحات", 500);
        _lines.RemoveAll(l => targets.All(t => t.CenterId != l.TargetCenterId));
        foreach (var t in targets)
        {
            var line = _lines.FirstOrDefault(l => l.TargetCenterId == t.CenterId);
            if (line is null) _lines.Add(new ServiceBaseLine(t.CenterId, Math.Round(t.Quantity, 4)));
            else line.SetQuantity(Math.Round(t.Quantity, 4));
        }
    }
}

public class ServiceBaseLine
{
    private ServiceBaseLine() { } // EF

    internal ServiceBaseLine(int targetCenterId, decimal quantity) => (TargetCenterId, Quantity) = (targetCenterId, quantity);

    public int ServiceBaseId { get; private set; }
    public int TargetCenterId { get; private set; }
    public decimal Quantity { get; private set; }

    internal void SetQuantity(decimal quantity) => Quantity = quantity;
}

/// <summary>جدول تسهیم ذخیره‌شده یک بازه (cost.AllocationSheets).</summary>
public class AllocationSheet : AggregateRoot<int>
{
    private readonly List<AllocationSheetCenter> _centers = [];
    private readonly List<AllocationSheetFlow> _flows = [];

    private AllocationSheet() { } // EF

    public AllocationSheet(string? title, DateOnly from, DateOnly to, string defaultTitle, int by, DateTime at)
    {
        if (from > to) throw new DomainException("تاریخ شروع بازه بعد از تاریخ پایان است.");
        Title = Texts.Optional(title, "عنوان", 200) ?? defaultTitle;
        (FromDate, ToDate, ComputedBy, ComputedAt) = (from, to, by, at);
    }

    public string Title { get; private set; } = null!;
    public DateOnly FromDate { get; private set; }
    public DateOnly ToDate { get; private set; }
    public int ComputedBy { get; private set; }
    public DateTime ComputedAt { get; private set; }
    public string? Notes { get; private set; }
    public IReadOnlyList<AllocationSheetCenter> Centers => _centers.AsReadOnly();
    public IReadOnlyList<AllocationSheetFlow> Flows => _flows.AsReadOnly();

    public void SetResult(IEnumerable<AllocationSheetCenter> centers, IEnumerable<AllocationSheetFlow> flows)
    {
        _centers.Clear();
        _centers.AddRange(centers);
        _flows.Clear();
        _flows.AddRange(flows);
    }

    public void Rename(string? title, string? notes)
    {
        Title = Texts.Required(title, "عنوان", 200);
        Notes = Texts.Optional(notes, "توضیحات", 500);
    }
}

public class AllocationSheetCenter
{
    private AllocationSheetCenter() { } // EF

    public AllocationSheetCenter(int centerId, CostFunction function, short? allocationOrder, decimal directCost, decimal receivedCost,
        decimal allocatedCost, AbsorptionBasis? basis, decimal? baseQuantity, decimal? rate)
    {
        (CenterId, Function, AllocationOrder, DirectCost, ReceivedCost, AllocatedCost) =
            (centerId, function, allocationOrder, directCost, receivedCost, allocatedCost);
        (Basis, BaseQuantity, Rate) = (basis, baseQuantity, rate);
    }

    public int SheetId { get; private set; }
    public int CenterId { get; private set; }
    public CostFunction Function { get; private set; }
    public short? AllocationOrder { get; private set; }
    public decimal DirectCost { get; private set; }
    public decimal ReceivedCost { get; private set; }
    public decimal AllocatedCost { get; private set; }
    public AbsorptionBasis? Basis { get; private set; }
    public decimal? BaseQuantity { get; private set; }
    public decimal? Rate { get; private set; }

    /// <summary>هزینه باقی‌مانده مرکز (سربار مرکز تولیدی یا تسهیم‌نشده مرکز دیگر).</summary>
    public decimal Remaining => DirectCost + ReceivedCost - AllocatedCost;
}

public class AllocationSheetFlow
{
    private AllocationSheetFlow() { } // EF

    public AllocationSheetFlow(int fromCenterId, int toCenterId, decimal sharePercent, decimal amount) =>
        (FromCenterId, ToCenterId, SharePercent, Amount) = (fromCenterId, toCenterId, sharePercent, amount);

    public int SheetId { get; private set; }
    public int FromCenterId { get; private set; }
    public int ToCenterId { get; private set; }
    public decimal SharePercent { get; private set; }
    public decimal Amount { get; private set; }
}

/// <summary>نرخ جذب سربار یک مرکز تولیدی در یک ماه (cost.OverheadRates).</summary>
public class OverheadRate
{
    private OverheadRate() { } // EF

    public OverheadRate(int fiscalPeriodId, int centerId, AbsorptionBasis basis, decimal rate, int? sheetId, int by, DateTime at)
    {
        if (rate < 0) throw new DomainException("نرخ سربار منفی نمی‌شود.");
        (FiscalPeriodId, CenterId, Basis, Rate, SheetId, SetBy, SetAt) = (fiscalPeriodId, centerId, basis, Math.Round(rate, 4), sheetId, by, at);
    }

    public int FiscalPeriodId { get; private set; }
    public int CenterId { get; private set; }
    public AbsorptionBasis Basis { get; private set; }
    public decimal Rate { get; private set; }
    public int? SheetId { get; private set; }
    public int SetBy { get; private set; }
    public DateTime SetAt { get; private set; }
}

/// <summary>
/// تسهیم یک‌طرفه (step-down): مراکز به ترتیب تسهیم، کل هزینه‌شان (مستقیم + دریافتی) را به نسبت سهم بین گیرنده‌هایی
/// که هنوز تسهیم نشده‌اند پخش می‌کنند؛ آخرین گیرنده باقی‌مانده را می‌گیرد تا جمع دقیق بماند (ریال).
/// </summary>
public static class StepDownAllocation
{
    public sealed record Center(int Id, CostFunction Function, short? Order, decimal Direct, IReadOnlyDictionary<int, decimal> Shares);

    public sealed record Result(Dictionary<int, decimal> Received, Dictionary<int, decimal> Allocated,
        List<(int From, int To, decimal Percent, decimal Amount)> Flows, List<string> Warnings);

    public static Result Compute(IReadOnlyList<Center> centers, Func<int, string> title)
    {
        var received = centers.ToDictionary(c => c.Id, _ => 0m);
        var allocated = centers.ToDictionary(c => c.Id, _ => 0m);
        var flows = new List<(int, int, decimal, decimal)>();
        var warnings = new List<string>();
        var done = new HashSet<int>();
        var ordered = centers.Where(c => c.Function is not (CostFunction.Production or CostFunction.Selling) && c.Shares.Count > 0)
            .OrderBy(c => c.Order ?? short.MaxValue).ThenBy(c => c.Id).ToList();
        foreach (var c in ordered)
        {
            done.Add(c.Id);
            var total = c.Direct + received[c.Id];
            var targets = c.Shares.Where(s => !done.Contains(s.Key) && received.ContainsKey(s.Key) && s.Value > 0).ToList();
            var sum = targets.Sum(t => t.Value);
            if (total == 0) continue;
            if (sum == 0)
            {
                warnings.Add($"گیرنده‌های «{title(c.Id)}» همه پیش‌تر تسهیم شده‌اند؛ هزینه‌اش تسهیم نشد (ترتیب تسهیم را بررسی کنید).");
                continue;
            }
            var rest = total;
            for (var i = 0; i < targets.Count; i++)
            {
                var (to, share) = (targets[i].Key, targets[i].Value);
                var amount = i == targets.Count - 1 ? rest : Math.Round(total * share / sum, 0, MidpointRounding.AwayFromZero);
                rest -= amount;
                received[to] += amount;
                flows.Add((c.Id, to, Math.Round(share / sum * 100, 4), amount));
            }
            allocated[c.Id] = total;
        }
        foreach (var c in centers.Where(c => c.Function is CostFunction.Service && !done.Contains(c.Id) && c.Direct + received[c.Id] != 0))
            warnings.Add($"مرکز خدماتی «{title(c.Id)}» گیرنده تسهیم ندارد؛ هزینه‌اش تسهیم نشد.");
        return new Result(received, allocated, flows, warnings);
    }
}
