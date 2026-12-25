using System.Globalization;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Formulas;
using Erp.SharedKernel.Reports;

namespace Erp.Forms.Domain;

/// <summary>مقدار یک دسته: شناسه (برای یکی بودن)، متن نمایش و ترتیب.</summary>
public sealed record ReportKey(string Id, string Label, IComparable? Order)
{
    public static readonly ReportKey Blank = new("", "(خالی)", null);
}

/// <summary>جمع جزئی یک ستون روی چند ردیف منبع. از هر دو راه پر می‌شود: جمع‌زده در SQL (منبع آماده)، یا یکی‌یکی از ردیف‌های SELECT و روال.</summary>
public sealed class ReportPart
{
    public decimal Sum { get; set; }
    public long Count { get; set; }
    public IComparable? Min { get; set; }
    public IComparable? Max { get; set; }
    public HashSet<string>? Distinct { get; set; }

    public void Add(ReportPart p)
    {
        (Sum, Count) = (Sum + p.Sum, Count + p.Count);
        if (p.Min is not null && (Min is null || Compare(p.Min, Min) < 0)) Min = p.Min;
        if (p.Max is not null && (Max is null || Compare(p.Max, Max) > 0)) Max = p.Max;
        if (p.Distinct is not null) (Distinct ??= new(StringComparer.Ordinal)).UnionWith(p.Distinct);
    }

    /// <summary>ترتیب الفبای فارسی؛ ترتیب کد نویسه‌ها پ، چ، ژ و گ را آخر می‌برد.</summary>
    private static readonly CompareInfo Persian = CultureInfo.GetCultureInfo("fa-IR").CompareInfo;

    internal static int Compare(IComparable a, IComparable b) =>
        a is string x && b is string y ? Persian.Compare(x, y) : a.GetType() == b.GetType() ? a.CompareTo(b) : string.CompareOrdinal(a.ToString(), b.ToString());
}

/// <summary>یک ردیف پایه: کلید هر دسته (و آخرش کلید چرخش) و جمع جزئی هر ستون به ترتیب <see cref="ReportDefinition.Columns"/>.</summary>
public sealed record ReportFact(ReportKey[] Keys, ReportPart[] Parts);

/// <summary>ساختن جدول گزارش از داده خوانده‌شده: دسته‌بندی، چرخش به ستون، فرمول، مرتب‌سازی و جمع کل. بدون دیتابیس.</summary>
public static class ReportComposer
{
    private static readonly string[] Months = ["فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"];
    private static readonly string[] Seasons = ["بهار", "تابستان", "پاییز", "زمستان"];
    private static readonly string[] WeekDays = ["شنبه", "یکشنبه", "دوشنبه", "سه‌شنبه", "چهارشنبه", "پنجشنبه", "جمعه"];

    // ---------- مقدارها ----------

    public static decimal? Number(object? raw) => raw switch
    {
        null or DateTime => null,
        decimal d => d,
        bool b => b ? 1 : 0,
        double f => double.IsFinite(f) && Math.Abs(f) < 7e27 ? (decimal)f : null,
        string s => decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : null,
        IConvertible c => c.ToDecimal(CultureInfo.InvariantCulture),
        _ => null,
    };

    public static DateOnly? Date(object? raw) => raw switch
    {
        DateOnly d => d,
        DateTime d => DateOnly.FromDateTime(d),
        DateTimeOffset d => DateOnly.FromDateTime(d.DateTime),
        string s => PersianDate.TryParse(s, out var d) || DateOnly.TryParse(s, CultureInfo.InvariantCulture, out d) ? d : null,
        _ => null,
    };

    /// <summary>کلید دسته از مقدار خام یک فیلد.</summary>
    public static ReportKey KeyOf(FieldType type, DateUnit unit, object? raw, object? title)
    {
        if (raw is null or string { Length: 0 }) return ReportKey.Blank;
        if (type == FieldType.Date) return Date(raw) is { } d ? DateKey(d, unit) : ReportKey.Blank;
        if (type == FieldType.YesNo) return Number(raw) == 1 ? new("1", "بله", 0) : new("0", "خیر", 1);
        if (type.IsNumeric()) return Number(raw) is { } n ? new(n.ToString("0.############", CultureInfo.InvariantCulture), n.ToString("#,0.######", CultureInfo.InvariantCulture), n) : ReportKey.Blank;
        var id = Convert.ToString(raw, CultureInfo.InvariantCulture)!.Trim();
        var label = title?.ToString()?.Trim() is { Length: > 0 } t ? t : id;
        return new(id, label, label);
    }

    private static ReportKey DateKey(DateOnly d, DateUnit unit)
    {
        var text = PersianDate.ToPersian(d);
        var (y, m) = (int.Parse(text[..4], CultureInfo.InvariantCulture), int.Parse(text[5..7], CultureInfo.InvariantCulture));
        var season = (m - 1) / 3;
        var day = ((int)d.DayOfWeek + 1) % 7;
        return unit switch
        {
            DateUnit.Month => new(text[..7], text[..7], text[..7]),
            DateUnit.Season => new($"{y}-{season}", $"{Seasons[season]} {y}", y * 4 + season),
            DateUnit.Year => new($"{y}", $"{y}", y),
            DateUnit.MonthOfYear => new($"{m}", Months[m - 1], m),
            DateUnit.WeekDay => new($"{day}", WeekDays[day], day),
            _ => new(text, text, text),
        };
    }

    /// <summary>جمع جزئی یک ردیف خام.</summary>
    private static ReportPart PartOf(ReportField column, FieldType type, object? raw)
    {
        if (column.Agg == ReportAgg.Count) return new ReportPart { Count = 1 };
        if (raw is null or string { Length: 0 }) return new ReportPart();
        var part = new ReportPart { Count = 1 };
        if (column.Agg == ReportAgg.CountDistinct) part.Distinct = new(StringComparer.Ordinal) { DistinctKey(raw) };
        else if (type.IsNumeric() || type == FieldType.YesNo) { var n = Number(raw) ?? 0; (part.Sum, part.Min, part.Max) = (n, n, n); }
        else (part.Min, part.Max) = (Comparable(raw), Comparable(raw));
        return part;
    }

    public static string DistinctKey(object raw) => raw is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : raw.ToString() ?? "";

    public static IComparable? Comparable(object? raw) => raw switch
    {
        null => null, string s => s, DateTime d => DateOnly.FromDateTime(d), IConvertible c and not bool => c.ToDecimal(CultureInfo.InvariantCulture), IComparable c => c, _ => raw.ToString(),
    };

    // ---------- ردیف‌های خام (گزارش ریز، و همه گزارش‌های SELECT و روال) ----------

    /// <param name="columns">نام ستون‌های <paramref name="rows"/>.</param>
    public static ReportTable Compose(ReportDefinition def, string title, List<string> subtitle, IReadOnlyList<ReportSourceField> fields, IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows)
    {
        var index = columns.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i, StringComparer.OrdinalIgnoreCase);
        ReportSourceField Field(string? name) => fields.FirstOrDefault(f => f.Name == name && index.ContainsKey(f.Name))
            ?? throw new DomainException($"ستون «{name}» در نتیجه نیست؛ گزارش را در گزارش‌ساز باز و دوباره آزمایش کنید.");
        object? Raw(object?[] row, string? name) => name is not null && index.TryGetValue(name, out var i) ? row[i] : null;
        if (!def.IsSummary) return Detail(def, title, subtitle, Field, Raw, rows);

        var keys = def.Groups.Append(def.Pivot).OfType<ReportGroup>().Select(g => (g.Unit, Field: Field(g.Field))).ToList();
        var measures = def.Columns.Select(c => (Column: c, Type: c.Field is null || c.IsFormula ? FieldType.Number : Field(c.Field).Type)).ToList();
        return Summary(def, title, subtitle, fields, rows.Select(row => new ReportFact(
            keys.Select(k => KeyOf(k.Field.Type, k.Unit, Raw(row, k.Field.Name), Raw(row, k.Field.TitleColumn))).ToArray(),
            measures.Select(m => m.Column.IsFormula ? new ReportPart() : PartOf(m.Column, m.Type, Raw(row, m.Column.Field))).ToArray())).ToList());
    }

    private sealed record DetailRow(ReportRow Row, Dictionary<string, decimal?> Numbers, IComparable? Sort);

    private static ReportTable Detail(ReportDefinition def, string title, List<string> subtitle, Func<string?, ReportSourceField> field, Func<object?[], string?, object?> raw, IReadOnlyList<object?[]> rows)
    {
        var formulas = def.FormulaOrderOf();
        var visible = def.Columns.Where(c => !c.Hidden).ToList();
        var types = def.Columns.ToDictionary(c => c.Key, c => c.IsFormula || c.Agg == ReportAgg.Count ? FieldType.Number : field(c.Field).Type);
        var built = new List<DetailRow>(rows.Count);
        foreach (var row in rows)
        {
            var (numbers, cells) = (new Dictionary<string, decimal?>(), new Dictionary<string, object?>());
            IComparable? sort = null;
            foreach (var c in def.Columns.Where(c => !c.IsFormula))
            {
                var type = types[c.Key];
                var value = c.Agg == ReportAgg.Count ? 1m : raw(row, c.Field);
                if (type.IsNumeric()) cells[c.Key] = numbers[c.Key] = Number(value);
                else
                {
                    if (type == FieldType.YesNo) numbers[c.Key] = Number(value);
                    if (type == FieldType.Date) numbers[c.Key] = Date(value)?.DayNumber;
                    var key = KeyOf(type, c.Unit, value, type.IsReference() ? raw(row, field(c.Field).TitleColumn) : null);
                    cells[c.Key] = key == ReportKey.Blank ? null : key.Label;
                    if (c.Key == def.SortBy) sort = key.Order;
                }
            }
            foreach (var (c, formula) in formulas) cells[c.Key] = numbers[c.Key] = Evaluate(formula, numbers);
            if (def.SortBy is { } s && types[s].IsNumeric()) sort = numbers[s];
            built.Add(new DetailRow(new ReportRow(cells), numbers, sort));
        }
        IEnumerable<DetailRow> ordered = def.SortBy is null ? built : Sorted(built, x => x.Sort, def.SortDesc);
        var shown = (def.Top is int top ? ordered.Take(top) : ordered).ToList();

        var totals = new Dictionary<string, object?>();
        foreach (var c in visible.Where(c => !c.IsFormula && types[c.Key].IsNumeric()))
        {
            var values = shown.Select(x => x.Numbers[c.Key]).OfType<decimal>().ToList();
            if (values.Count == 0) continue;
            // در گزارش ریز «جمع»، «میانگین» و ... فقط پایین ستون می‌آید؛ مبلغ خودش جمع دارد
            var agg = c.Agg == ReportAgg.None && KindOf(c, types[c.Key]) == ReportColumnKind.Amount ? ReportAgg.Sum : c.Agg;
            totals[c.Key] = agg switch
            {
                ReportAgg.Sum or ReportAgg.Count => values.Sum(), ReportAgg.Average => Math.Round(values.Average(), 4), ReportAgg.Min => values.Min(), ReportAgg.Max => values.Max(), _ => null,
            };
        }
        return new ReportTable(title, subtitle, visible.Select(c => new ReportColumn(c.Key, c.Title, KindOf(c, types[c.Key]), c.Header, false)).ToList(), shown.Select(x => x.Row).ToList(), def.Landscape, Totals: totals);
    }

    // ---------- گزارش دسته‌بندی‌شده ----------

    private sealed record BuiltRow(ReportRow Row, List<ReportFact> Facts, IComparable?[] Order, IComparable? Sort);

    /// <summary>گزارش از ردیف‌های پایه؛ چند ردیف پایه با یک کلید با هم جمع می‌شوند.</summary>
    public static ReportTable Summary(ReportDefinition def, string title, List<string> subtitle, IReadOnlyList<ReportSourceField> fields, IReadOnlyList<ReportFact> facts)
    {
        var formulas = def.FormulaOrderOf();
        var visible = def.Columns.Where(c => !c.Hidden).ToList();
        var count = def.Groups.Count;
        FieldType TypeOf(ReportField c) => c.IsFormula || c.Agg is ReportAgg.Count or ReportAgg.CountDistinct ? FieldType.Number : fields.FirstOrDefault(f => f.Name == c.Field)?.Type ?? FieldType.Number;
        string GroupTitle(int g) => def.Groups[g].Title ?? fields.FirstOrDefault(f => f.Name == def.Groups[g].Field)?.Title ?? def.Groups[g].Field;

        var pivots = def.Pivot is null ? [] : Sorted(facts.Select(f => f.Keys[count]).DistinctBy(k => k.Id).ToList(), k => k.Order, false).ToList();
        if (pivots.Count > ReportDefinition.MaxPivot)
            throw new DomainException($"«{def.Pivot!.Title ?? fields.FirstOrDefault(f => f.Name == def.Pivot.Field)?.Title}» {pivots.Count} مقدار دارد و ستون نمی‌شود (حداکثر {ReportDefinition.MaxPivot})؛ بازه را کوچک‌تر کنید یا فیلد دیگری بگذارید.");
        var pivotIndex = pivots.Select((p, i) => (p.Id, i)).ToDictionary(x => x.Id, x => x.i);

        // جمع هر ستون: خانه ۰ روی همه مقدارهای چرخش، خانه‌های بعد برای هر مقدار
        ReportPart[][] Measure(IEnumerable<ReportFact> rows)
        {
            var parts = Enumerable.Range(0, pivots.Count + 1).Select(_ => def.Columns.Select(_ => new ReportPart()).ToArray()).ToArray();
            foreach (var fact in rows)
                for (var c = 0; c < def.Columns.Count; c++)
                {
                    parts[0][c].Add(fact.Parts[c]);
                    if (pivots.Count > 0) parts[pivotIndex[fact.Keys[count].Id] + 1][c].Add(fact.Parts[c]);
                }
            return parts;
        }

        var all = Measure(facts); // «درصد از کل» هر ستون چرخشی نسبت به جمع همان ستون است

        Dictionary<string, object?> Cells(ReportPart[][] parts, bool total = false)
        {
            var cells = new Dictionary<string, object?>();
            for (var slot = 0; slot < parts.Length; slot++)
            {
                var numbers = new Dictionary<string, decimal?>();
                var prefix = slot == 0 ? "" : $"P{slot}_";
                for (var i = 0; i < def.Columns.Count; i++)
                {
                    var c = def.Columns[i];
                    if (c.IsFormula) continue;
                    var value = ValueOf(c, parts[slot][i], all[slot][i]);
                    numbers[c.Key] = value as decimal?;
                    // «اولین/آخرین» متن و تاریخ در ردیف جمع معنی ندارد
                    if (!total || value is decimal) cells[prefix + c.Key] = value;
                }
                foreach (var (c, formula) in formulas) cells[prefix + c.Key] = numbers[c.Key] = Evaluate(formula, numbers);
            }
            return cells;
        }

        var columns = new List<ReportColumn>();
        if (count == 0) columns.Add(new ReportColumn("G1", "", ReportColumnKind.Text));
        else if (def.IsTree) columns.Add(new ReportColumn("G1", $"{GroupTitle(0)} / {GroupTitle(1)}", ReportColumnKind.Text));
        else for (var g = 0; g < count; g++) columns.Add(new ReportColumn($"G{g + 1}", GroupTitle(g), fields.FirstOrDefault(f => f.Name == def.Groups[g].Field)?.Type == FieldType.Date && def.Groups[g].Unit is DateUnit.Day or DateUnit.Month ? ReportColumnKind.Code : ReportColumnKind.Text));
        var single = visible.Count == 1;
        for (var p = 0; p < pivots.Count; p++)
            foreach (var c in visible) columns.Add(new ReportColumn($"P{p + 1}_{c.Key}", single ? pivots[p].Label : c.Title, KindOf(c, TypeOf(c)), single ? null : pivots[p].Label, false));
        foreach (var c in visible) columns.Add(new ReportColumn(c.Key, pivots.Count > 0 && single ? $"کل ({c.Title})" : c.Title, KindOf(c, TypeOf(c)), pivots.Count > 0 ? single ? null : "کل" : c.Header, false));

        List<BuiltRow> Build(IEnumerable<ReportFact> source, int from, int depth)
        {
            var built = new List<BuiltRow>();
            foreach (var group in source.GroupBy(f => string.Join('\u001f', f.Keys.Skip(from).Take(depth).Select(k => k.Id))))
            {
                var rows = group.ToList();
                var cells = Cells(Measure(rows));
                for (var g = 0; g < depth; g++) cells[$"G{(def.IsTree ? 1 : g + 1)}"] = rows[0].Keys[from + g].Label;
                var order = rows[0].Keys.Skip(from).Take(depth).Select(k => k.Order).ToArray();
                var sort = def.SortBy is not { } s ? null : s[0] != 'G' ? cells.GetValueOrDefault(s) as IComparable : order.ElementAtOrDefault(int.Parse(s[1..], CultureInfo.InvariantCulture) - 1 - from);
                built.Add(new BuiltRow(new ReportRow(cells, def.IsTree && from == 0 ? Build(rows, 1, 1).Select(x => x.Row).ToList() : null), rows, order, sort));
            }
            // اول ترتیب خود دسته‌ها، بعد (اگر خواسته شده) ستون مرتب‌سازی
            built = [.. built.Order(Comparer<BuiltRow>.Create((a, b) => a.Order.Zip(b.Order, CompareNullable).FirstOrDefault(r => r != 0)))];
            return def.SortBy is null ? built : Sorted(built, x => x.Sort, def.SortDesc).ToList();
        }

        List<BuiltRow> result = count > 0 ? Build(facts, 0, def.IsTree ? 1 : count)
            : facts.Count == 0 ? [] : [new BuiltRow(new ReportRow(new Dictionary<string, object?>(Cells(all)) { ["G1"] = "کل" }), [.. facts], [], null)];
        // جمع پایین، جمع همان ردیف‌هایی است که دیده می‌شوند
        var cut = def.Top is int top && result.Count > top;
        if (cut) result = result.Take(def.Top!.Value).ToList();
        var totals = result.Count == 0 || count == 0 ? null : Cells(cut ? Measure(result.SelectMany(x => x.Facts)) : all, true);

        // دو سری نمودار فقط وقتی هم‌جنس‌اند (مبلغ با مبلغ)
        var series = columns.Where(c => def.Chart.Contains(c.Key) && c.Kind is ReportColumnKind.Amount or ReportColumnKind.Number or ReportColumnKind.Percent).ToList();
        if (series.Count == 2 && series[0].Kind != series[1].Kind) series.RemoveAt(1);
        var chart = series.Count == 0 || count == 0 ? null : new ReportChart(string.Join(" و ", series.Select(c => c.Title)), "G1", [.. series.Select(c => c.Key)]);
        return new ReportTable(title, subtitle, columns, result.Select(x => x.Row).ToList(), def.Landscape, def.IsTree ? $"به تفکیک {GroupTitle(1)}" : null, chart, totals);
    }

    private static object? ValueOf(ReportField c, ReportPart p, ReportPart total) => c.Agg switch
    {
        ReportAgg.Count => (decimal)p.Count,
        ReportAgg.CountDistinct => (decimal)(p.Distinct?.Count ?? 0),
        ReportAgg.Sum => p.Count == 0 ? null : p.Sum,
        ReportAgg.Average => p.Count == 0 ? null : Math.Round(p.Sum / p.Count, 4, MidpointRounding.AwayFromZero),
        ReportAgg.Share => p.Count == 0 || total.Sum == 0 ? null : Math.Round(100 * p.Sum / total.Sum, 2, MidpointRounding.AwayFromZero),
        ReportAgg.Min => Show(p.Min),
        ReportAgg.Max => Show(p.Max),
        _ => null,
    };

    private static object? Show(IComparable? v) => v is DateOnly d ? PersianDate.ToPersian(d) : v;

    /// <summary>خانه خالی صفر است، ولی اگر همه ستون‌های فرمول خالی باشند نتیجه هم خالی است؛ تقسیم بر صفر = خالی.</summary>
    private static decimal? Evaluate(Formula formula, Dictionary<string, decimal?> numbers)
    {
        if (formula.Variables.Count > 0 && formula.Variables.All(v => numbers.GetValueOrDefault(v) is null)) return null;
        try { return Math.Round(formula.Evaluate(v => numbers.GetValueOrDefault(v) ?? 0), 4, MidpointRounding.AwayFromZero); }
        catch (DomainException) { return null; }
    }

    public static ReportColumnKind KindOf(ReportField c, FieldType type)
    {
        if (c.Kind is { } fixedKind) return fixedKind;
        if (c.Agg == ReportAgg.Share) return ReportColumnKind.Percent;
        if (c.IsFormula || c.Agg is ReportAgg.Count or ReportAgg.CountDistinct) return ReportColumnKind.Number;
        return type switch
        {
            FieldType.Amount => ReportColumnKind.Amount,
            FieldType.Number or FieldType.Computed => ReportColumnKind.Number,
            FieldType.YesNo => c.Agg == ReportAgg.None ? ReportColumnKind.Text : ReportColumnKind.Number,
            FieldType.Date => c.Agg == ReportAgg.None && c.Unit is not (DateUnit.Day or DateUnit.Month) ? ReportColumnKind.Text : ReportColumnKind.Code,
            _ => ReportColumnKind.Text,
        };
    }

    private static int CompareNullable(IComparable? a, IComparable? b) => a is null ? b is null ? 0 : 1 : b is null ? -1 : ReportPart.Compare(a, b);

    /// <summary>مرتب‌سازی پایدار؛ خالی همیشه آخر.</summary>
    private static IEnumerable<T> Sorted<T>(IReadOnlyCollection<T> rows, Func<T, IComparable?> key, bool desc)
    {
        var comparer = Comparer<IComparable?>.Create(CompareNullable);
        var filled = rows.Where(r => key(r) is not null);
        return (desc ? filled.OrderByDescending(key, comparer) : filled.OrderBy(key, comparer)).Concat(rows.Where(r => key(r) is null));
    }
}
