namespace Erp.Api.Components.Shared;

/// <summary>ماه‌های پشت‌سرهم برای نمودار: ماهی که در داده نیست صفر می‌آید تا فاصله زمانی نقطه‌ها درست بماند.</summary>
public sealed record MonthSeries(List<string> Labels, List<List<decimal>> Series)
{
    private static readonly string[] Names =
        ["فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"];

    public static string NameOf(int month) => Names[month - 1];

    public static MonthSeries Fill(IEnumerable<(int Year, int Month, decimal[] Values)> rows)
    {
        var map = rows.ToDictionary(r => r.Year * 12 + r.Month - 1, r => r.Values);
        var result = new MonthSeries([], map.Values.First().Select(_ => new List<decimal>()).ToList());
        for (var i = map.Keys.Min(); i <= map.Keys.Max(); i++)
        {
            result.Labels.Add($"{Names[i % 12]} {i / 12}");
            for (var s = 0; s < result.Series.Count; s++) result.Series[s].Add(map.TryGetValue(i, out var v) ? v[s] : 0);
        }
        return result;
    }

    /// <summary>«1405/09» ← سال و ماه؛ برچسبی که ماه نباشد null.</summary>
    public static (int Year, int Month)? Parse(string? label) =>
        label?.Split('/') is [{ Length: 4 } y, { Length: 2 } m] && int.TryParse(y, out var year) && int.TryParse(m, out var month) && month is >= 1 and <= 12
            ? (year, month) : null;
}
