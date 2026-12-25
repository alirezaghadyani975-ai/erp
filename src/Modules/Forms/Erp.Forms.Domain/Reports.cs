using System.Globalization;
using System.Text.Json.Serialization;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Formulas;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Text;

namespace Erp.Forms.Domain;

/// <summary>گزارش از کجا می‌خواند. شماره‌ها در طرح ذخیره‌شده‌اند؛ عوض نشوند.</summary>
public enum ReportSource : byte
{
    /// <summary>منبع آماده برنامه یا فرم شرکت (ویزارد).</summary>
    Dataset = 1,
    /// <summary>متن SELECT.</summary>
    Sql = 2,
    /// <summary>روالی در schema rep.</summary>
    Procedure = 3
}

public enum ReportAgg : byte
{
    /// <summary>خود مقدار (گزارش ریز).</summary>
    None = 0,
    Sum = 1, Count = 2, CountDistinct = 3, Average = 4, Min = 5, Max = 6,
    /// <summary>درصد از جمع کل.</summary>
    Share = 7
}

/// <summary>تاریخ به چه دقتی دسته شود.</summary>
public enum DateUnit : byte
{
    Day = 0, Month = 1, Season = 2, Year = 3,
    /// <summary>فروردین تا اسفند، بدون سال (مقایسه سال‌ها).</summary>
    MonthOfYear = 4,
    WeekDay = 5
}

/// <summary>یک فیلد منبع گزارش.</summary>
/// <param name="Pick">متنی با مقدارهای محدود (انبار، نوع، وضعیت): فیلترش انتخاب از فهرست است.</param>
public sealed record ReportSourceField(string Name, string Title, FieldType Type, string? TitleColumn = null, bool Pick = false);

/// <summary>دسته‌بندی ردیف‌ها یا ستون‌ها با یک فیلد.</summary>
public sealed class ReportGroup
{
    public string Field { get; set; } = "";
    public string? Title { get; set; }
    public DateUnit Unit { get; set; }
}

public sealed class ReportField
{
    /// <summary>C1، C2، ...: نام ستون در فرمول ستون‌های دیگر.</summary>
    public string Key { get; set; } = "";
    /// <summary>فیلد منبع؛ خالی برای ستون فرمولی و «تعداد ردیف».</summary>
    public string? Field { get; set; }
    public string Title { get; set; } = "";
    public ReportAgg Agg { get; set; }
    public DateUnit Unit { get; set; }
    /// <summary>ستون محاسباتی از ستون‌های دیگر همین ردیف (بعد از جمع زدن).</summary>
    public string? Formula { get; set; }
    /// <summary>شکل نمایش؛ خالی = از روی نوع فیلد.</summary>
    public ReportColumnKind? Kind { get; set; }
    /// <summary>سرگروه ستون.</summary>
    public string? Header { get; set; }
    /// <summary>فقط برای فرمول‌ها؛ در گزارش دیده نمی‌شود.</summary>
    public bool Hidden { get; set; }

    [JsonIgnore] public bool IsFormula => !string.IsNullOrWhiteSpace(Formula);
}

/// <summary>شرط روی داده منبع آماده: مقدار ثابت، یا پرسیدن هنگام اجرا.</summary>
public sealed class ReportFilter
{
    /// <summary>P1، P2، ...</summary>
    public string Key { get; set; } = "";
    public string Field { get; set; } = "";
    /// <summary>هنگام اجرا از کاربر پرسیده شود (تاریخ و عدد به صورت بازه).</summary>
    public bool Ask { get; set; }
    public ConditionOp Op { get; set; } = ConditionOp.Equal;
    public FieldValue Value { get; set; } = new();
    /// <summary>چند گزینه (متن‌های انتخابی)؛ «نیست» = هیچ‌کدام از این‌ها.</summary>
    public List<string> Values { get; set; } = [];
    public string? Title { get; set; }
    public bool Required { get; set; }
    /// <summary>مقدار اولیه: today، month، last-month، season، year، last-year، me.</summary>
    public string? Default { get; set; }
    /// <summary>کاربر نمی‌تواند عوضش کند؛ مثلاً «فقط درخواست‌های خودش».</summary>
    public bool Locked { get; set; }
}

/// <summary>ورودی SELECT یا روال.</summary>
public sealed class ReportInput
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public FieldType Type { get; set; } = FieldType.Text;
    /// <summary>گزینه‌ها برای نوع انتخابی.</summary>
    public List<string> Options { get; set; } = [];
    public bool Required { get; set; }
    /// <summary>مقدار اولیه، مثل <see cref="ReportFilter.Default"/>؛ user = شماره کاربر جاری.</summary>
    public string? Default { get; set; }
    public bool Locked { get; set; }

    public QueryField ToField() => new() { Name = Name, Title = Title, Type = Type == FieldType.Choice ? FieldType.Text : Type, Optional = !Required };
}

/// <summary>چیزی که هنگام اجرای گزارش پرسیده می‌شود.</summary>
public enum PromptKind : byte { Single = 1, Range = 2, Pick = 3 }

/// <param name="Field">فیلد منبع آماده (برای آوردن گزینه‌ها)؛ در SELECT و روال خالی.</param>
public sealed record ReportPrompt(string Key, string Title, FieldType Type, PromptKind Kind, bool Required, string? Default, bool Locked, string? Field, List<string> Options, ConditionOp Op);

/// <summary>پاسخ کاربر به یک <see cref="ReportPrompt"/>.</summary>
public sealed class ReportAnswer
{
    /// <summary>مقدار، یا شروع بازه.</summary>
    public FieldValue Value { get; set; } = new();
    public FieldValue To { get; set; } = new();
    public List<string> Picks { get; set; } = [];

    public bool IsEmpty(ReportPrompt p) => p.Kind switch
    {
        PromptKind.Pick => Picks.Count == 0,
        PromptKind.Range => Value.IsEmpty(p.Type) && To.IsEmpty(p.Type),
        _ => p.Type == FieldType.YesNo ? Value.Number is null : Value.IsEmpty(p.Type),
    };
}

/// <summary>مقدارهای اولیه‌ای که هر روز با تاریخ همان روز حساب می‌شوند.</summary>
public static class ReportDefaults
{
    public const string Me = "me", User = "user";

    public static readonly IReadOnlyList<(string Key, string Range, string Single)> Dates =
    [
        ("today", "امروز", "امروز"), ("month", "این ماه", "اول این ماه"), ("last-month", "ماه قبل", "اول ماه قبل"), ("season", "این فصل", "اول این فصل"),
        ("year", "از اول سال", "اول سال"), ("last-year", "سال قبل", "اول سال قبل"),
    ];

    public static (DateOnly From, DateOnly To)? Resolve(string? key, DateOnly today)
    {
        var text = PersianDate.ToPersian(today);
        var (y, m) = (int.Parse(text[..4], CultureInfo.InvariantCulture), int.Parse(text[5..7], CultureInfo.InvariantCulture));
        var month = PersianDate.FromPersian(y, m, 1);
        return key switch
        {
            "today" => (today, today),
            "month" => (month, today),
            "last-month" => (PersianDate.FromPersian(m == 1 ? y - 1 : y, m == 1 ? 12 : m - 1, 1), month.AddDays(-1)),
            "season" => (PersianDate.FromPersian(y, (m - 1) / 3 * 3 + 1, 1), today),
            "year" => (PersianDate.FromPersian(y, 1, 1), today),
            "last-year" => (PersianDate.FromPersian(y - 1, 1, 1), PersianDate.FromPersian(y, 1, 1).AddDays(-1)),
            _ => null,
        };
    }
}

/// <summary>طرح یک گزارش.</summary>
public sealed class ReportDefinition
{
    public const int MaxGroups = 6, MaxColumns = 60, MaxPivot = 36;

    public ReportSource Source { get; set; } = ReportSource.Dataset;
    /// <summary>کلید منبع آماده؛ فرم شرکت: form:کد یا form:کد:جدول.</summary>
    public string? Dataset { get; set; }
    public string? Sql { get; set; }
    /// <summary>نام روال در schema rep.</summary>
    public string? Procedure { get; set; }
    public List<ReportInput> Inputs { get; set; } = [];
    /// <summary>ستون‌هایی که SELECT یا روال برمی‌گرداند (از اجرای آزمایشی).</summary>
    public List<QueryField> Outputs { get; set; } = [];

    /// <summary>خالی = گزارش ریز (هر ردیف منبع یک ردیف).</summary>
    public List<ReportGroup> Groups { get; set; } = [];
    /// <summary>با دو دسته، هر دو ستون جدا باشند؛ وگرنه دومی زیر اولی باز و بسته می‌شود.</summary>
    public bool Flat { get; set; }
    /// <summary>مقدارهای این فیلد ستون می‌شوند (مثلاً ماه‌ها).</summary>
    public ReportGroup? Pivot { get; set; }
    public List<ReportField> Columns { get; set; } = [];
    public List<ReportFilter> Filters { get; set; } = [];

    /// <summary>G1، G2، ... یا کلید ستون؛ خالی = ترتیب دسته‌ها.</summary>
    public string? SortBy { get; set; }
    public bool SortDesc { get; set; }
    /// <summary>فقط چند ردیف اول.</summary>
    public int? Top { get; set; }
    /// <summary>نمودار بالای جدول: یک یا دو ستون عددی.</summary>
    public List<string> Chart { get; set; } = [];
    public bool Landscape { get; set; }
    public string? Note { get; set; }
    /// <summary>بزرگ‌ترین شماره کلید ستون و شرط.</summary>
    public int LastKey { get; set; }

    [JsonIgnore] public bool IsSummary => Groups.Count > 0 || Pivot is not null;
    [JsonIgnore] public bool IsTree => !Flat && Groups.Count == 2;

    public string ToJson() => FormJson.Write(this);
    public static ReportDefinition Parse(string json) => FormJson.Read<ReportDefinition>(json);
    public ReportDefinition Clone() => Parse(ToJson());

    public ReportField AddColumn(ReportSourceField? field, ReportAgg agg = ReportAgg.None, string? title = null, Action<ReportField>? set = null)
    {
        var c = new ReportField { Key = $"C{++LastKey}", Field = field?.Name, Agg = agg, Title = title ?? field?.Title ?? "تعداد" };
        set?.Invoke(c);
        Columns.Add(c);
        return c;
    }

    public ReportFilter AddFilter(ReportSourceField field, Action<ReportFilter>? set = null)
    {
        var f = new ReportFilter { Key = $"P{++LastKey}", Field = field.Name, Ask = true, Op = field.Type is FieldType.Text or FieldType.LongText && !field.Pick ? ConditionOp.Contains : ConditionOp.Equal };
        set?.Invoke(f);
        Filters.Add(f);
        return f;
    }

    /// <summary>فیلدهایی که ستون‌ها از آن‌ها ساخته می‌شوند: منبع آماده، یا خروجی SELECT و روال.</summary>
    public IReadOnlyList<ReportSourceField> FieldsOf(IReadOnlyList<ReportSourceField>? dataset) =>
        Source == ReportSource.Dataset ? dataset ?? [] : Outputs.Select(o => new ReportSourceField(o.Name, o.Title, o.Type, o.TitleColumn)).ToList();

    /// <summary>تجمیعی که برای نوع فیلد معنی دارد؛ اولی پیشنهاد است.</summary>
    public static IReadOnlyList<ReportAgg> AggsOf(FieldType type) =>
        type.IsNumeric() ? [ReportAgg.Sum, ReportAgg.Average, ReportAgg.Min, ReportAgg.Max, ReportAgg.Share, ReportAgg.CountDistinct]
        : type == FieldType.YesNo ? [ReportAgg.Sum, ReportAgg.Average]
        : type == FieldType.Date ? [ReportAgg.Max, ReportAgg.Min, ReportAgg.CountDistinct]
        : type.IsReference() ? [ReportAgg.CountDistinct]
        : [ReportAgg.CountDistinct, ReportAgg.Min, ReportAgg.Max];

    public static string TitleOf(ReportAgg agg) => agg switch
    {
        ReportAgg.Sum => "جمع", ReportAgg.Count => "تعداد ردیف", ReportAgg.CountDistinct => "تعداد بدون تکرار", ReportAgg.Average => "میانگین", ReportAgg.Min => "کمترین (اولین)",
        ReportAgg.Max => "بیشترین (آخرین)", ReportAgg.Share => "درصد از کل", _ => "خود مقدار",
    };

    public static string TitleOf(DateUnit unit) => unit switch
    {
        DateUnit.Month => "ماه", DateUnit.Season => "فصل", DateUnit.Year => "سال", DateUnit.MonthOfYear => "نام ماه، بدون سال", DateUnit.WeekDay => "روز هفته", _ => "روز",
    };

    /// <summary>پرسش‌های هنگام اجرا، به ترتیب.</summary>
    public List<ReportPrompt> Prompts(IReadOnlyList<ReportSourceField> fields)
    {
        if (Source != ReportSource.Dataset)
            return Inputs.Select(i => new ReportPrompt(i.Name, string.IsNullOrWhiteSpace(i.Title) ? i.Name : i.Title, i.Type, PromptKind.Single, i.Required, i.Default, i.Locked, null, i.Options, ConditionOp.Equal)).ToList();
        var list = new List<ReportPrompt>();
        foreach (var f in Filters.Where(f => f.Ask))
        {
            if (fields.FirstOrDefault(x => x.Name == f.Field) is not { } field) continue;
            var kind = field.Type == FieldType.Date || field.Type.IsNumeric() ? PromptKind.Range : field.Pick ? PromptKind.Pick : PromptKind.Single;
            list.Add(new ReportPrompt(f.Key, f.Title ?? field.Title, field.Type, kind, f.Required, f.Default, f.Locked, field.Name, [], f.Op));
        }
        return list;
    }

    // ---------- کنترل ----------

    /// <summary>ایرادهایی که جلوی اجرا را می‌گیرند، به زبان کاربر.</summary>
    /// <param name="dataset">فیلدهای منبع آماده؛ null = منبع پیدا نشد.</param>
    public List<string> Errors(IReadOnlyList<ReportSourceField>? dataset)
    {
        var errors = SourceErrors(dataset);
        if (errors.Count > 0) return errors;
        if (Source != ReportSource.Dataset && Outputs.Count == 0) return ["ستون‌های خروجی هنوز معلوم نیست؛ یک بار «اجرای آزمایشی» را بزنید."];

        var fields = FieldsOf(dataset);
        ReportSourceField? Find(string? name) => fields.FirstOrDefault(f => f.Name == name);
        if (Groups.Count > MaxGroups) errors.Add($"حداکثر {MaxGroups} دسته‌بندی ممکن است.");
        if (Columns.Count > MaxColumns) errors.Add($"گزارش حداکثر {MaxColumns} ستون دارد.");
        foreach (var g in Groups.Append(Pivot).OfType<ReportGroup>()) if (Find(g.Field) is null) errors.Add($"فیلد دسته‌بندی «{g.Title ?? g.Field}» در منبع نیست.");
        if (Columns.All(c => c.Hidden)) errors.Add("گزارش هنوز ستونی ندارد.");
        foreach (var c in Columns)
        {
            var name = $"ستون «{(string.IsNullOrWhiteSpace(c.Title) ? c.Key : c.Title)}»";
            if (string.IsNullOrWhiteSpace(c.Title)) errors.Add($"{name} عنوان ندارد.");
            if (c.IsFormula) { if (FormulaError(c) is { } e) errors.Add($"{name}: {e}"); continue; }
            if (c.Agg == ReportAgg.Count) continue;
            if (Find(c.Field) is not { } field) { errors.Add($"{name}: فیلدش در منبع نیست."); continue; }
            if (IsSummary && c.Agg == ReportAgg.None) errors.Add($"{name}: در گزارش دسته‌بندی‌شده باید جمع، تعداد، میانگین یا مانند آن باشد.");
            if (c.Agg != ReportAgg.None && !AggsOf(field.Type).Contains(c.Agg)) errors.Add($"{name}: «{TitleOf(c.Agg)}» برای این نوع فیلد ممکن نیست.");
        }
        try { FormulaOrderOf(); }
        catch (DomainException) { errors.Add("ستون‌های فرمولی به هم وابسته‌اند و دور دارند."); }
        if (Source == ReportSource.Dataset)
            foreach (var f in Filters)
            {
                if (Find(f.Field) is not { } field) { errors.Add($"فیلد شرط «{f.Title ?? f.Field}» در منبع نیست."); continue; }
                var name = f.Title ?? field.Title;
                if (!f.Ask && f.Op is not (ConditionOp.Empty or ConditionOp.NotEmpty) && f.Values.Count == 0 && field.Type != FieldType.YesNo && f.Value.IsEmpty(field.Type) && f.Value.Text != "today")
                    errors.Add($"مقدار شرط «{name}» خالی است.");
                if (f is { Ask: true, Locked: true, Default: null }) errors.Add($"شرط «{name}» قفل است ولی مقدار ندارد.");
            }
        else errors.AddRange(Inputs.Where(i => i is { Locked: true, Default: null }).Select(i => $"ورودی «{i.Title}» قفل است ولی مقدار ندارد."));
        if (SortBy is { } s && Columns.All(c => c.Key != s) && !IsGroupKey(s)) errors.Add("ستون مرتب‌سازی دیگر نیست.");
        if (Top is <= 0 or > 100_000) errors.Add("تعداد ردیف اول باید بین ۱ و ۱۰۰٬۰۰۰ باشد.");
        if (Chart.Count > 2 || Chart.Any(k => Columns.All(c => c.Key != k || c.Hidden))) errors.Add("ستون نمودار دیگر نیست.");
        return errors.Distinct().ToList();
    }

    /// <summary>ایراد خود منبع (پیش از اجرای آزمایشی هم سنجیده می‌شود).</summary>
    public List<string> SourceErrors(IReadOnlyList<ReportSourceField>? dataset)
    {
        switch (Source)
        {
            case ReportSource.Dataset: return dataset is not null ? [] : [Dataset is null ? "منبع گزارش انتخاب نشده است." : "منبع این گزارش دیگر وجود ندارد."];
            case ReportSource.Sql when string.IsNullOrWhiteSpace(Sql): return ["متن SELECT خالی است."];
            case ReportSource.Procedure when string.IsNullOrWhiteSpace(Procedure): return ["روال انتخاب نشده است."];
        }
        var errors = Inputs.Where(i => !QueryShape.IsName(i.Name)).Select(i => $"نام ورودی «{i.Name}» فقط با حروف لاتین، رقم و زیرخط است.").ToList();
        if (Inputs.GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twin) errors.Add($"دو ورودی با نام «{twin.Key}» هست.");
        return errors;
    }

    private bool IsGroupKey(string key) => key.Length > 1 && key[0] == 'G' && int.TryParse(key[1..], out var n) && n >= 1 && n <= Groups.Count;

    /// <summary>ستون‌هایی که فرمول یک ستون می‌تواند داشته باشد.</summary>
    public List<FormVariable> Variables(ReportField column) =>
        Columns.Where(c => c != column).Select(c => new FormVariable(c.Key, string.IsNullOrWhiteSpace(c.Title) ? c.Key : c.Title, "ستون‌های گزارش")).ToList();

    private string? FormulaError(ReportField c)
    {
        try
        {
            var known = Variables(c).Select(v => v.Code).ToHashSet();
            var missing = Formula.Parse(c.Formula).Variables.Where(v => !known.Contains(v)).ToList();
            return missing.Count == 0 ? null : $"ستون {string.Join("، ", missing)} که در فرمول آمده دیگر نیست.";
        }
        catch (DomainException ex) { return ex.Message; }
    }

    internal List<(ReportField Column, Formula Formula)> FormulaOrderOf()
    {
        var parsed = new Dictionary<string, Formula>();
        foreach (var c in Columns.Where(c => c.IsFormula))
            try { parsed[c.Key] = Formula.Parse(c.Formula); }
            catch (DomainException) { } // جدا گزارش می‌شود
        return FormulaOrder.Sort(parsed).Select(k => (Columns.First(c => c.Key == k), parsed[k])).ToList();
    }

    /// <summary>مرتب کردن طرحی که از بیرون آمده (هوش مصنوعی): کلید ستون‌ها و شرط‌ها یکتا و شمارنده درست.</summary>
    public void Repair()
    {
        static int No(string key) => key.Length > 1 && int.TryParse(key[1..], out var n) ? n : 0;
        LastKey = Math.Max(LastKey, Columns.Select(c => No(c.Key)).Concat(Filters.Select(f => No(f.Key))).DefaultIfEmpty(0).Max());
        var seen = new HashSet<string>();
        foreach (var c in Columns) if (No(c.Key) == 0 || c.Key[0] != 'C' || !seen.Add(c.Key)) c.Key = $"C{++LastKey}";
        foreach (var f in Filters) if (No(f.Key) == 0 || f.Key[0] != 'P' || !seen.Add(f.Key)) f.Key = $"P{++LastKey}";
        Normalize();
    }

    public void Normalize()
    {
        foreach (var c in Columns)
        {
            c.Title = PersianText.NormalizeOrNull(c.Title) ?? "";
            c.Header = PersianText.NormalizeOrNull(c.Header);
            if (c.IsFormula) (c.Field, c.Agg) = (null, ReportAgg.None);
        }
        foreach (var g in Groups.Append(Pivot).OfType<ReportGroup>()) g.Title = PersianText.NormalizeOrNull(g.Title);
        foreach (var f in Filters) f.Title = PersianText.NormalizeOrNull(f.Title);
        foreach (var i in Inputs) i.Title = PersianText.NormalizeOrNull(i.Title) ?? i.Name;
        Note = PersianText.NormalizeOrNull(Note);
        // فقط بخش همان منبع می‌ماند
        if (Source == ReportSource.Dataset) (Inputs, Outputs) = ([], []);
        else (Dataset, Filters) = (null, []);
        if (Source != ReportSource.Sql) Sql = null;
        if (Source != ReportSource.Procedure) Procedure = null;
        Chart = Chart.Where(k => Columns.Any(c => c.Key == k)).Take(2).ToList();
    }
}

/// <summary>گزارش شرکت (frm.Reports).</summary>
public class CustomReport : AggregateRoot<int>
{
    private CustomReport() { } // EF

    public CustomReport(string code, int userId, DateTime nowUtc) => (Code, CreatedBy, CreatedAt) = (code, userId, nowUtc);

    public string Code { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public string? MenuGroup { get; private set; }
    public string? Description { get; private set; }
    public string DefinitionJson { get; private set; } = null!;
    /// <summary>با هر تغییر طرح یکی بیشتر می‌شود (متن طرح در لاگ تغییرات نمی‌آید).</summary>
    public int Revision { get; private set; }
    /// <summary>برای کاربران باز است.</summary>
    public bool IsActive { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }

    public ReportDefinition Definition => ReportDefinition.Parse(DefinitionJson);

    public void Update(string title, string? menuGroup, string? description, ReportDefinition definition, bool active)
    {
        Title = PersianText.NormalizeOrNull(title) ?? throw new DomainException("عنوان گزارش الزامی است.");
        if (Title.Length > 100) throw new DomainException("عنوان گزارش حداکثر ۱۰۰ نویسه است.");
        MenuGroup = PersianText.NormalizeOrNull(menuGroup);
        if (MenuGroup?.Length > 60) throw new DomainException("گروه منو حداکثر ۶۰ نویسه است.");
        Description = PersianText.NormalizeOrNull(description);
        if (Description?.Length > 500) throw new DomainException("توضیح گزارش حداکثر ۵۰۰ نویسه است.");
        definition.Normalize();
        var json = definition.ToJson();
        if (json != DefinitionJson) (DefinitionJson, Revision) = (json, Revision + 1);
        IsActive = active;
    }
}
