namespace Erp.Assets.Domain;

/// <summary>افزایش بهای دارایی که از یک ماه به بعد در استهلاک می‌آید.</summary>
public sealed record CostChange(int FromMonth, decimal Amount, int AddedMonths);

/// <summary>
/// استهلاک یک دارایی. ماهی که دارایی در آن آماده بهره‌برداری شده حساب نمی‌شود (مگر روز اول ماه) و ماه خروج هم.
/// <para>خط مستقیم: مانده قابل استهلاک تقسیم بر ماه‌های باقی‌مانده عمر؛ پس مخارج بعدی و گرد کردن خودش در ماه‌های بعد پخش می‌شود
/// و ماه آخر همه مانده را می‌برد.</para>
/// <para>زیر حد نصاب: همه بها در همان ماه بهره‌برداری، بدون قاعده «ماه بعد».</para>
/// <para>نزولی: نرخ سالانه ÷ ۱۲ روی ارزش دفتری اول سال مالی (به‌علاوه مخارج همان سال).</para>
/// </summary>
/// <param name="fiscalStartMonth">یک ماه که اول سال مالی است (<see cref="PersianMonth"/>).</param>
public sealed class DepreciationCalculator(DepreciationMethod method, int? lifeMonths, decimal? annualRate, decimal salvage, DateOnly? serviceDate,
    DateOnly? openingDate, decimal cost, IReadOnlyList<CostChange> changes, int fiscalStartMonth)
{
    /// <summary>ماهی که عمر از آن شمرده می‌شود.</summary>
    public int StartMonth { get; } = serviceDate is { } d ? PersianMonth.Of(d) + (method == DepreciationMethod.Immediate || PersianMonth.Day(d) == 1 ? 0 : 1) : int.MaxValue;

    /// <summary>اولین ماهی که این برنامه استهلاکش را حساب می‌کند (دارایی اول دوره: از تاریخ اول دوره).</summary>
    public int FirstMonth => openingDate is { } o ? Math.Max(StartMonth, PersianMonth.Of(o)) : StartMonth;

    /// <summary>اولین ماه سال مالی‌ای که این ماه در آن است.</summary>
    public int YearStart(int month) => month - ((month - fiscalStartMonth) % 12 + 12) % 12;

    public decimal CostAt(int month) => cost + changes.Where(c => c.FromMonth <= month).Sum(c => c.Amount);

    /// <summary>استهلاک ماه‌های <paramref name="from"/> تا <paramref name="to"/> روی استهلاک انباشته فعلی.</summary>
    /// <param name="accumulatedAtYearStart">استهلاک انباشته در اول سال مالیِ ماه <paramref name="from"/> (فقط نزولی).</param>
    /// <returns>مبلغ و تعداد ماه‌هایی که استهلاک داشته‌اند.</returns>
    public (decimal Amount, int Months) Compute(int from, int to, decimal accumulated, decimal accumulatedAtYearStart)
    {
        if (method == DepreciationMethod.None) return (0, 0);
        decimal total = 0;
        var months = 0;
        var yearBase = accumulatedAtYearStart;
        for (var month = Math.Max(from, FirstMonth); month <= to; month++)
        {
            if (month == YearStart(month)) yearBase = accumulated;
            var left = CostAt(month) - accumulated - salvage;
            if (left <= 0) continue;
            decimal amount;
            if (method == DepreciationMethod.Immediate) amount = left;
            else if (method == DepreciationMethod.StraightLine)
            {
                var remaining = lifeMonths!.Value + changes.Where(c => c.FromMonth <= month).Sum(c => c.AddedMonths) - (month - StartMonth);
                amount = remaining <= 1 ? left : Math.Round(left / remaining, 0, MidpointRounding.AwayFromZero);
            }
            else
            {
                amount = Math.Round((CostAt(month) - yearBase) * annualRate!.Value / 1200, 0, MidpointRounding.AwayFromZero);
            }
            amount = Math.Min(amount, left);
            if (amount <= 0) continue;
            accumulated += amount;
            total += amount;
            months++;
        }
        return (total, months);
    }
}
