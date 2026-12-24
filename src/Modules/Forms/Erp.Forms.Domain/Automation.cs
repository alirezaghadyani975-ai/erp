using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Formulas;

namespace Erp.Forms.Domain;

/// <summary>جایی که یک کار اجرا می‌شود: طرح و داده فرم، و اگر کار مال یک ردیف جدول است خود آن ردیف.</summary>
/// <param name="Extra">متغیرهای متنی اضافه برای پیام‌ها ({NO}، {USER}، ...).</param>
public sealed record FormScope(FormDefinition Definition, FormValues Values, FormField? Table = null, FormRow? Row = null, IReadOnlyDictionary<string, string?>? Extra = null)
{
    public FormField? Field(string? key) => key is null ? null : Table?.Columns.FirstOrDefault(c => c.Key == key) ?? Definition.Fields.FirstOrDefault(f => f.Key == key);

    public FieldValue? Value(string? key) =>
        key is null ? null : Row is not null && Table!.Columns.Any(c => c.Key == key) ? Row[key] : Definition.Fields.Any(f => f.Key == key) ? Values[key] : null;

    public decimal? Evaluate(string? formula) => FormEngine.Evaluate(formula, this);
}

// ---------------------------------------------------------------------- شرط

public enum ConditionOp : byte
{
    Equal = 1, NotEqual = 2, Less = 3, LessOrEqual = 4, Greater = 5, GreaterOrEqual = 6, Contains = 7, Empty = 8, NotEmpty = 9
}

/// <summary>یک مقایسه: فیلد (یا جمع ستون: SUM_F4) با مقدار ثابت یا فیلد دیگر.</summary>
public sealed class ConditionClause
{
    public string Key { get; set; } = "";
    public ConditionOp Op { get; set; } = ConditionOp.Equal;
    /// <summary>مقایسه با فیلد دیگر؛ خالی = با <see cref="Value"/>.</summary>
    public string? Other { get; set; }
    /// <summary>مقدار ثابت. تاریخ «today» = امروز.</summary>
    public FieldValue Value { get; set; } = new();
}

/// <summary>شرط ساده: چند مقایسه با «همه» یا «یکی»، یا یک فرمول (نتیجه غیرصفر = درست). بدون کد.</summary>
public sealed partial class Condition
{
    /// <summary>درست بودن یکی کافی است؛ وگرنه همه.</summary>
    public bool Any { get; set; }
    public List<ConditionClause> Clauses { get; set; } = [];
    public string? Formula { get; set; }

    [JsonIgnore] public bool IsEmpty => Clauses.Count == 0 && string.IsNullOrWhiteSpace(Formula);

    [GeneratedRegex(@"^(SUM|COUNT)_F\d+$|^(SUM|COUNT)_PF\d+$")]
    private static partial Regex Aggregate();

    public static bool IsAggregate(string key) => Aggregate().IsMatch(key);

    /// <summary>شرط خالی همیشه درست است.</summary>
    public bool IsTrue(FormScope scope, DateOnly today)
    {
        if (!string.IsNullOrWhiteSpace(Formula)) return scope.Evaluate(Formula) is { } r && r != 0;
        if (Clauses.Count == 0) return true;
        return Any ? Clauses.Any(c => Holds(c, scope, today)) : Clauses.All(c => Holds(c, scope, today));
    }

    private static bool Holds(ConditionClause c, FormScope scope, DateOnly today)
    {
        if (IsAggregate(c.Key)) return Compare(scope.Evaluate(c.Key), c.Other is null ? c.Value.Number : scope.Evaluate(c.Other), c.Op);
        if (scope.Field(c.Key) is not { } field || scope.Value(c.Key) is not { } left) return false;
        var empty = left.IsEmpty(field.Type);
        if (c.Op == ConditionOp.Empty) return empty;
        if (c.Op == ConditionOp.NotEmpty) return !empty;
        var right = c.Other is null ? c.Value : IsAggregate(c.Other) ? new FieldValue { Number = scope.Evaluate(c.Other) } : scope.Value(c.Other) ?? new FieldValue();
        if (field.Type.IsNumeric()) return Compare(left.Number, right.Number, c.Op);
        if (field.Type == FieldType.YesNo) return Compare(left.Number ?? 0, right.Number ?? 0, c.Op);
        if (field.Type == FieldType.Date) return Compare(left.Date?.DayNumber, (right.Text == "today" ? today : right.Date)?.DayNumber, c.Op);
        if (field.Type.IsReference()) return c.Op == ConditionOp.Equal ? left.RefId is not null && left.RefId == right.RefId : c.Op == ConditionOp.NotEqual && left.RefId != right.RefId;
        var (a, b) = (left.Text?.Trim() ?? "", right.Text?.Trim() ?? "");
        return c.Op switch
        {
            ConditionOp.Equal => a == b,
            ConditionOp.NotEqual => a != b,
            ConditionOp.Contains => b.Length > 0 && a.Contains(b, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    /// <summary>مقدار خالی با هیچ عددی برابر، کوچک‌تر یا بزرگ‌تر نیست.</summary>
    private static bool Compare(decimal? a, decimal? b, ConditionOp op) => a is not null && b is not null && op switch
    {
        ConditionOp.Equal => a == b, ConditionOp.NotEqual => a != b, ConditionOp.Less => a < b, ConditionOp.LessOrEqual => a <= b,
        ConditionOp.Greater => a > b, ConditionOp.GreaterOrEqual => a >= b, _ => false,
    };

    public static string TitleOf(ConditionOp op, FieldType? type = null) => op switch
    {
        ConditionOp.Equal => type is { } t && (t.IsNumeric() || t == FieldType.Date) ? "مساوی" : "هست", ConditionOp.NotEqual => type is { } t && (t.IsNumeric() || t == FieldType.Date) ? "نامساوی" : "نیست",
        ConditionOp.Less => type == FieldType.Date ? "پیش از" : "کمتر از", ConditionOp.LessOrEqual => type == FieldType.Date ? "تا" : "کمتر یا مساوی",
        ConditionOp.Greater => type == FieldType.Date ? "بعد از" : "بیشتر از", ConditionOp.GreaterOrEqual => type == FieldType.Date ? "از" : "بیشتر یا مساوی",
        ConditionOp.Contains => "شامل", ConditionOp.Empty => "خالی است", _ => "پر است",
    };

    /// <summary>عملگرهایی که برای این نوع فیلد معنی دارند.</summary>
    public static IReadOnlyList<ConditionOp> OpsOf(FieldType type) =>
        type.IsNumeric() || type == FieldType.Date ? [ConditionOp.Greater, ConditionOp.GreaterOrEqual, ConditionOp.Less, ConditionOp.LessOrEqual, ConditionOp.Equal, ConditionOp.NotEqual, ConditionOp.Empty, ConditionOp.NotEmpty]
        : type == FieldType.YesNo ? [ConditionOp.Equal]
        : type.IsReference() || type == FieldType.Choice ? [ConditionOp.Equal, ConditionOp.NotEqual, ConditionOp.Empty, ConditionOp.NotEmpty]
        : [ConditionOp.Contains, ConditionOp.Equal, ConditionOp.NotEqual, ConditionOp.Empty, ConditionOp.NotEmpty];

    /// <summary>شرط به زبان کاربر.</summary>
    public string Describe(FormDefinition def, FormField? table = null)
    {
        if (!string.IsNullOrWhiteSpace(Formula)) return $"فرمول: {FormText.Names(Formula, def)}";
        if (Clauses.Count == 0) return "همیشه";
        return string.Join(Any ? " یا " : " و ", Clauses.Select(c =>
        {
            var field = (table?.Columns ?? []).Concat(def.AllFields).FirstOrDefault(f => f.Key == c.Key);
            var type = IsAggregate(c.Key) ? FieldType.Number : field?.Type;
            var left = $"«{FormText.NameOf(c.Key, def)}»";
            if (c.Op is ConditionOp.Empty or ConditionOp.NotEmpty) return $"{left} {TitleOf(c.Op)}";
            if (type == FieldType.YesNo) return $"{left} {(c.Value.Number == 1 ? "بله" : "خیر")} است";
            var right = c.Other is not null ? $"«{FormText.NameOf(c.Other, def)}»" : c.Value.Text == "today" && type == FieldType.Date ? "امروز" : FormText.Show(type ?? FieldType.Text, c.Value, "؟");
            return c.Op is ConditionOp.Equal or ConditionOp.NotEqual && type is { } t && !(t.IsNumeric() || t == FieldType.Date) ? $"{left} {right} {TitleOf(c.Op, type)}" : $"{left} {TitleOf(c.Op, type)} {right}";
        }));
    }

    public IEnumerable<string> Errors(FormDefinition def, FormField? table)
    {
        if (!string.IsNullOrWhiteSpace(Formula)) { if (def.FormulaError(Formula, table) is { } e) yield return e; yield break; }
        foreach (var c in Clauses)
        {
            bool Known(string key) => IsAggregate(key) ? def.Variables(null).Any(v => v.Code == key) : (table?.Columns.Any(x => x.Key == key) ?? false) || def.Fields.Any(x => x.Key == key);
            if (!Known(c.Key)) yield return "فیلدی که در شرط آمده دیگر نیست.";
            else if (c.Other is not null && !Known(c.Other)) yield return $"«{FormText.NameOf(c.Key, def)}» با فیلدی مقایسه شده که دیگر نیست.";
            else if (c.Other is null && c.Op is not (ConditionOp.Empty or ConditionOp.NotEmpty) && c.Value is { Number: null, Date: null, RefId: null } && string.IsNullOrWhiteSpace(c.Value.Text))
                yield return $"مقدار مقایسه «{FormText.NameOf(c.Key, def)}» خالی است.";
        }
    }
}

// ---------------------------------------------------------------------- مقدار

public enum ValueMode : byte
{
    /// <summary>نتیجه فرمول؛ برای فیلد تاریخ، تاریخ به‌اضافه روز.</summary>
    Formula = 1,
    /// <summary>همان مقدار یک فیلد دیگر.</summary>
    Field = 2,
    /// <summary>متن با جای خالی {F1}.</summary>
    Text = 3,
    Today = 4,
    /// <summary>کارمندِ کاربری که کار را انجام می‌دهد.</summary>
    Me = 5,
    Empty = 6,
    /// <summary>مقدار ثابت (گزینه، شخص، مرکز هزینه، بله/خیر، ...).</summary>
    Fixed = 7
}

public sealed class ValueExpr
{
    public ValueMode Mode { get; set; } = ValueMode.Field;
    public string? Formula { get; set; }
    public string? Field { get; set; }
    public string? Text { get; set; }
    public FieldValue? Value { get; set; }

    public static ValueExpr OfField(string key) => new() { Mode = ValueMode.Field, Field = key };
    public static ValueExpr OfText(string text) => new() { Mode = ValueMode.Text, Text = text };
    public static ValueExpr OfFormula(string formula) => new() { Mode = ValueMode.Formula, Formula = formula };
    public static ValueExpr OfFixed(FieldValue value) => new() { Mode = ValueMode.Fixed, Value = value };

    /// <summary>مقدار برای نشاندن در فیلدی از نوع <paramref name="target"/>.</summary>
    /// <param name="me">کارمند کاربر جاری.</param>
    public FieldValue Resolve(FormScope scope, FieldType target, DateOnly today, (long Id, string Name)? me)
    {
        switch (Mode)
        {
            case ValueMode.Formula:
                var n = scope.Evaluate(Formula);
                if (n is null) return new();
                if (target == FieldType.Date) return new() { Date = n is > 0 and < 3_000_000 ? DateOnly.FromDayNumber((int)n) : null };
                return target is FieldType.Text or FieldType.LongText or FieldType.Choice ? new() { Text = n.Value.ToString("0.######", CultureInfo.InvariantCulture) } : new() { Number = n };
            case ValueMode.Field:
                return scope.Field(Field) is { } f && scope.Value(Field) is { } v ? Convert(f, v, target) : Condition.IsAggregate(Field ?? "") ? new() { Number = scope.Evaluate(Field) } : new();
            case ValueMode.Text: return FormText.Parse(target, FormText.Render(Text, scope));
            case ValueMode.Today: return target == FieldType.Date ? new() { Date = today } : new() { Text = PersianDate.ToPersian(today) };
            case ValueMode.Me: return me is { } m ? target == FieldType.Employee ? new() { RefId = m.Id, Title = m.Name } : new() { Text = m.Name } : new();
            case ValueMode.Fixed: return Value is null ? new() : Value.Copy();
            default: return new();
        }
    }

    private static FieldValue Convert(FormField from, FieldValue v, FieldType target)
    {
        if (from.Type == target || (from.Type.IsNumeric() && target.IsNumeric())) return v.Copy();
        if (target is FieldType.Text or FieldType.LongText or FieldType.Choice) return new() { Text = FormText.Show(from.Type, v) };
        if (from.Type.IsReference()) return target.IsReference() ? v.Copy() : new() { Number = v.RefId };
        return FormText.Parse(target, FormText.Show(from.Type, v));
    }

    public string Describe(FormDefinition def) => Mode switch
    {
        ValueMode.Formula => FormText.Names(Formula ?? "", def), ValueMode.Field => $"«{FormText.NameOf(Field, def)}»", ValueMode.Text => $"متن «{FormText.Names(Text ?? "", def)}»",
        ValueMode.Today => "امروز", ValueMode.Me => "خود کاربر", ValueMode.Empty => "خالی",
        _ => Value is null ? "؟" : Value.Title ?? Value.Text ?? (Value.Date is { } d ? PersianDate.ToPersian(d) : Value.Number?.ToString("#,0.######", CultureInfo.InvariantCulture)) ?? "؟",
    };

    public IEnumerable<string> Errors(FormDefinition def, FormField? table)
    {
        if (Mode == ValueMode.Formula && def.FormulaError(Formula, table) is { } e) yield return e;
        if (Mode == ValueMode.Field && !Condition.IsAggregate(Field ?? "") && !(table?.Columns.Any(c => c.Key == Field) ?? false) && !def.Fields.Any(f => f.Key == Field)) yield return Field is null ? "فیلد مبدأ انتخاب نشده است." : "فیلد مبدأ دیگر نیست.";
        if (Mode == ValueMode.Text) foreach (var x in FormText.Errors(Text, def, table)) yield return x;
        if (Mode == ValueMode.Fixed && Value is null) yield return "مقدار ثابت خالی است.";
    }
}

/// <summary>نمایش مقدارها و متن‌های دارای جای خالی.</summary>
public static partial class FormText
{
    [GeneratedRegex(@"\{([A-Z_]+[0-9]*)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"(?:SUM_|COUNT_)?P?F\d+")]
    private static partial Regex KeyPattern();

    /// <summary>متغیرهای متنی که در هر پیام می‌آیند.</summary>
    public static readonly IReadOnlyDictionary<string, string> Extras = new Dictionary<string, string>
    {
        ["NO"] = "شماره فرم", ["TITLE"] = "عنوان فرم با شماره", ["DATE"] = "تاریخ فرم", ["USER"] = "کاربر", ["REQUESTER"] = "درخواست‌کننده", ["TODAY"] = "امروز",
    };

    public static string? Show(FormField f, FieldValue? v) => v is null ? (f.Type == FieldType.YesNo ? "خیر" : null) : Show(f.Type, v);

    public static string? Show(FieldType type, FieldValue v, string? none = null) => type switch
    {
        FieldType.Number or FieldType.Amount or FieldType.Computed => v.Number?.ToString("#,0.######", CultureInfo.InvariantCulture),
        FieldType.Date => v.Date is { } d ? PersianDate.ToPersian(d) : null,
        FieldType.YesNo => v.Number == 1 ? "بله" : "خیر",
        _ when type.IsReference() => v.Title,
        _ => v.Text,
    } ?? none;

    /// <summary>متن کاربر یا وب‌سرویس به مقدار نوع‌دار؛ متن نامعتبر = خالی.</summary>
    public static FieldValue Parse(FieldType type, string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return new();
        return type switch
        {
            FieldType.Number or FieldType.Amount or FieldType.Computed => decimal.TryParse(Formula.Normalize(text).Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? new() { Number = n } : new(),
            FieldType.YesNo => new() { Number = text is "1" or "بله" or "true" or "True" ? 1 : 0 },
            FieldType.Date => PersianDate.TryParse(text, out var d) || DateOnly.TryParse(text, CultureInfo.InvariantCulture, out d) ? new() { Date = d } : new(),
            _ when type.IsReference() => new(),
            _ => new() { Text = text.Length > 4000 ? text[..4000] : text },
        };
    }

    public static string Render(string? template, FormScope scope) => string.IsNullOrEmpty(template) ? "" : Placeholder().Replace(template, m =>
    {
        var key = m.Groups[1].Value;
        if (scope.Extra is not null && scope.Extra.TryGetValue(key, out var x)) return x ?? "";
        if (Condition.IsAggregate(key)) return scope.Evaluate(key)?.ToString("#,0.######", CultureInfo.InvariantCulture) ?? "";
        return scope.Field(key) is { } f && scope.Value(key) is { } v ? Show(f, v) ?? "" : "";
    });

    public static string NameOf(string? key, FormDefinition def)
    {
        if (key is null) return "؟";
        if (Extras.TryGetValue(key, out var extra)) return extra;
        var field = def.Find(key.Split('_')[^1]);
        return field is null ? "فیلد حذف‌شده" : key.StartsWith("SUM_", StringComparison.Ordinal) ? $"جمع {field.Title}" : key.StartsWith("COUNT_", StringComparison.Ordinal) ? $"تعداد ردیف {field.Title}" : field.Title;
    }

    /// <summary>کد فیلدها در فرمول یا متن با عنوانشان.</summary>
    public static string Names(string text, FormDefinition def) => KeyPattern().Replace(Placeholder().Replace(text, m => Extras.ContainsKey(m.Groups[1].Value) ? $"[{Extras[m.Groups[1].Value]}]" : $"[{m.Groups[1].Value}]"), m => NameOf(m.Value, def));

    public static IEnumerable<string> Errors(string? template, FormDefinition def, FormField? table)
    {
        foreach (Match m in Placeholder().Matches(template ?? ""))
        {
            var key = m.Groups[1].Value;
            if (Extras.ContainsKey(key) || (table?.Columns.Any(c => c.Key == key) ?? false) || def.Fields.Any(f => f.Key == key) || def.Variables(null).Any(v => v.Code == key)) continue;
            yield return $"جای خالی {{{key}}} در متن به فیلدی نمی‌رسد.";
        }
    }
}

// ---------------------------------------------------------------------- کار خودکار

/// <summary>نوع کاری که با دکمه، رویداد فرم یا مرحله خودکار فرایند انجام می‌شود. شماره‌ها در طرح ذخیره‌شده‌اند؛ عوض نشوند.</summary>
public enum StepKind : byte
{
    SetField = 1,
    /// <summary>خواندن از برنامه با پرس‌وجوی آماده یا دلخواه و نشاندن نتیجه در فیلدها یا ردیف‌های جدول.</summary>
    Query = 2,
    Message = 3,
    /// <summary>پرسش از کاربر؛ «نه» یعنی ادامه داده نمی‌شود.</summary>
    Confirm = 4,
    /// <summary>توقف با پیام خطا.</summary>
    Stop = 5,
    CreateRecord = 6,
    UpdateRecord = 7,
    /// <summary>باز کردن یکی از صفحه‌های برنامه با اطلاعات این فرم.</summary>
    OpenPage = 8,
    /// <summary>سند حسابداری پیش‌نویس.</summary>
    Voucher = 9,
    Notify = 10,
    /// <summary>صدا زدن وب‌سرویس بیرونی.</summary>
    Http = 11,
    /// <summary>فرستادن فرم به فرایند.</summary>
    StartProcess = 12,
    ClearRows = 13
}

public enum MessageLevel : byte { Info = 1, Success = 2, Warning = 3 }

/// <summary>یک ردیف سند حسابداری پیش‌نویس.</summary>
public sealed class VoucherStepLine
{
    /// <summary>کد معین.</summary>
    public string Account { get; set; } = "";
    /// <summary>کد تفصیلی هر سطح (متن ثابت، یا فیلد شخص/کارمند/مرکز هزینه که کد تفصیلی‌اش پیدا می‌شود).</summary>
    public List<ValueExpr> Details { get; set; } = [];
    public string? Debit { get; set; }
    public string? Credit { get; set; }
    public string? Text { get; set; }
}

/// <summary>یک کار. فقط فیلدهای مربوط به نوعش پر است.</summary>
public sealed class ActionStep
{
    public StepKind Kind { get; set; }
    /// <summary>فقط وقتی این شرط درست است انجام شود.</summary>
    public Condition? When { get; set; }
    /// <summary>برای هر ردیف این جدول تکرار شود (مقدارها و نتیجه مال همان ردیف است).</summary>
    public string? EachRow { get; set; }

    /// <summary>فیلدی که مقدار می‌گیرد؛ در ساخت رکورد: فیلدی که پیوند رکورد تازه در آن می‌نشیند؛ در به‌روزرسانی: فیلدی که رکورد را نشان می‌دهد؛ در پاک کردن: جدول.</summary>
    public string? Target { get; set; }
    public ValueExpr? Value { get; set; }

    /// <summary>کلید پرس‌وجو: std.* آماده، q.کد دلخواه.</summary>
    public string? Query { get; set; }
    /// <summary>ورودی‌های پرس‌وجو یا صفحه: نام ← مقدار.</summary>
    public Dictionary<string, ValueExpr> Args { get; set; } = [];
    /// <summary>خروجی: ستون پرس‌وجو (یا مسیر پاسخ وب‌سرویس) ← فیلد این فرم.</summary>
    public Dictionary<string, string> Outputs { get; set; } = [];
    /// <summary>نتیجه ردیف‌های این جدول را پر کند؛ خالی = ردیف اول نتیجه در فیلدها.</summary>
    public string? FillTable { get; set; }
    /// <summary>به ردیف‌های قبلی اضافه شود؛ وگرنه جایگزین.</summary>
    public bool Append { get; set; }

    /// <summary>متن پیام، پرسش، خطا، اعلان، شرح سند یا بدنه وب‌سرویس.</summary>
    public string? Text { get; set; }
    public MessageLevel Level { get; set; } = MessageLevel.Info;

    /// <summary>کد فرم شرکت (ساخت رکورد).</summary>
    public string? Form { get; set; }
    /// <summary>فیلد فرم مقصد ← مقدار.</summary>
    public Dictionary<string, ValueExpr> Map { get; set; } = [];
    /// <summary>کپی ردیف‌ها: جدول این فرم ← جدول فرم مقصد، و ستون مقصد ← مقدار از همان ردیف.</summary>
    public string? RowsFrom { get; set; }
    public string? RowsTo { get; set; }
    public Dictionary<string, ValueExpr> RowMap { get; set; } = [];
    /// <summary>بعد از ساخت باز شود.</summary>
    public bool Open { get; set; }

    /// <summary>صفحه مقصد (کلید صفحه‌های آماده، یا آدرس با / ).</summary>
    public string? Page { get; set; }

    public List<VoucherStepLine> Lines { get; set; } = [];

    /// <summary>گیرنده اعلان.</summary>
    public AssigneeRule? To { get; set; }

    public string? Connection { get; set; }
    public string Method { get; set; } = "POST";

    /// <summary>عنوان نوع کار.</summary>
    public static string TitleOf(StepKind kind) => kind switch
    {
        StepKind.SetField => "مقدار دادن به فیلد", StepKind.Query => "گرفتن اطلاعات از برنامه", StepKind.Message => "نمایش پیام", StepKind.Confirm => "پرسش از کاربر", StepKind.Stop => "توقف با خطا",
        StepKind.CreateRecord => "ساخت فرم دیگر", StepKind.UpdateRecord => "به‌روزرسانی فرم دیگر", StepKind.OpenPage => "باز کردن صفحه برنامه", StepKind.Voucher => "سند حسابداری پیش‌نویس",
        StepKind.Notify => "اعلان به افراد", StepKind.Http => "صدا زدن وب‌سرویس", StepKind.StartProcess => "فرستادن به فرایند", _ => "پاک کردن ردیف‌های جدول",
    };

    /// <summary>چیزی را در دیتابیس یا بیرون برنامه عوض می‌کند؛ در پیش‌نمایش و پیش از ذخیره اجرا نمی‌شود.</summary>
    [JsonIgnore] public bool HasEffect => Kind is StepKind.CreateRecord or StepKind.UpdateRecord or StepKind.Voucher or StepKind.Notify or StepKind.Http or StepKind.StartProcess;

    /// <summary>به کاربر پشت صفحه نیاز دارد و در مرحله خودکار فرایند معنی ندارد.</summary>
    [JsonIgnore] public bool NeedsUser => Kind is StepKind.OpenPage or StepKind.Confirm or StepKind.StartProcess;

    public IEnumerable<string> Errors(FormDefinition def, FormField? table)
    {
        var inner = EachRow is null ? table : def.Fields.FirstOrDefault(f => f.Key == EachRow && f.IsTable);
        if (EachRow is not null && inner is null) { yield return "جدولی که کار برای ردیف‌هایش تکرار می‌شود دیگر نیست."; yield break; }
        FormField? Target_(string? key) => inner?.Columns.FirstOrDefault(c => c.Key == key) ?? def.Fields.FirstOrDefault(f => f.Key == key);
        if (When is not null) foreach (var e in When.Errors(def, inner)) yield return $"شرط انجام: {e}";
        switch (Kind)
        {
            case StepKind.SetField:
                if (Target_(Target) is not { } t) yield return Target is null ? "فیلد مقصد انتخاب نشده است." : "فیلد مقصد دیگر نیست.";
                else if (!t.Type.IsInput() || t.IsTable) yield return $"«{t.Title}» مقدار نمی‌گیرد.";
                if (Value is null) yield return "مقدار مشخص نشده است.";
                else foreach (var e in Value.Errors(def, inner)) yield return e;
                break;
            case StepKind.Query:
                if (string.IsNullOrEmpty(Query)) yield return "پرس‌وجو انتخاب نشده است.";
                var fill = FillTable is null ? null : def.Fields.FirstOrDefault(f => f.Key == FillTable && f.IsTable);
                if (FillTable is not null && fill is null) yield return "جدولی که باید پر شود دیگر نیست.";
                if (Query is not null && Outputs.Count == 0) yield return "مشخص نشده نتیجه در کدام فیلد بنشیند.";
                foreach (var key in Outputs.Values)
                    if ((fill is null ? Target_(key) : fill.Columns.FirstOrDefault(c => c.Key == key)) is not { } o) yield return "فیلدی که نتیجه در آن می‌نشیند دیگر نیست.";
                    else if (!o.Type.IsInput()) yield return $"«{o.Title}» مقدار نمی‌گیرد.";
                break;
            case StepKind.Message or StepKind.Confirm or StepKind.Stop:
                if (string.IsNullOrWhiteSpace(Text)) yield return "متن خالی است.";
                break;
            case StepKind.Notify:
                if (string.IsNullOrWhiteSpace(Text)) yield return "متن اعلان خالی است.";
                if (To is null) yield return "گیرنده اعلان مشخص نشده است.";
                else foreach (var e in To.Errors(def, null)) yield return e;
                break;
            case StepKind.CreateRecord:
                if (Form is null) yield return "فرم مقصد انتخاب نشده است.";
                if (Target is not null && Target_(Target) is not { Type: FieldType.CustomForm }) yield return "فیلد پیوند رکورد تازه باید از نوع «فرم شرکت» باشد.";
                if (RowsFrom is not null && !def.Fields.Any(f => f.Key == RowsFrom && f.IsTable)) yield return "جدول مبدأ ردیف‌ها دیگر نیست.";
                break;
            case StepKind.UpdateRecord:
                if (Target_(Target) is not { Type: FieldType.CustomForm }) yield return "فیلدی که رکورد مقصد را نشان می‌دهد باید از نوع «فرم شرکت» باشد.";
                if (Map.Count == 0) yield return "مشخص نشده چه فیلدهایی عوض شوند.";
                break;
            case StepKind.OpenPage:
                if (string.IsNullOrWhiteSpace(Page)) yield return "صفحه مقصد انتخاب نشده است.";
                break;
            case StepKind.Voucher:
                if (Lines.Count < 2) yield return "سند حداقل دو ردیف لازم دارد.";
                foreach (var l in Lines)
                {
                    if (string.IsNullOrWhiteSpace(l.Account)) yield return "یکی از ردیف‌های سند معین ندارد.";
                    if (string.IsNullOrWhiteSpace(l.Debit) == string.IsNullOrWhiteSpace(l.Credit)) yield return $"ردیف معین {l.Account}: یا بدهکار یا بستانکار باید مبلغ داشته باشد.";
                    foreach (var amount in new[] { l.Debit, l.Credit }.Where(a => !string.IsNullOrWhiteSpace(a)))
                        if (def.FormulaError(amount, null) is { } e) yield return $"مبلغ ردیف معین {l.Account}: {e}";
                    foreach (var d in l.Details) foreach (var e in d.Errors(def, null)) yield return $"تفصیلی معین {l.Account}: {e}";
                }
                if (Target is not null && Target_(Target) is not { Type: FieldType.AppDocument }) yield return "فیلد پیوند سند باید از نوع «فرم برنامه» باشد.";
                break;
            case StepKind.Http:
                if (Connection is null) yield return "وب‌سرویس انتخاب نشده است.";
                foreach (var key in Outputs.Values.Where(k => Target_(k) is null)) yield return "فیلدی که پاسخ در آن می‌نشیند دیگر نیست.";
                break;
            case StepKind.ClearRows:
                if (!def.Fields.Any(f => f.Key == Target && f.IsTable)) yield return "جدولی که باید پاک شود دیگر نیست.";
                break;
        }
        foreach (var e in FormText.Errors(Text, def, inner)) yield return e;
        foreach (var (name, arg) in Args.Concat(Map)) foreach (var e in arg.Errors(def, inner)) yield return $"{name}: {e}";
        if (RowsFrom is not null && def.Fields.FirstOrDefault(f => f.Key == RowsFrom) is { IsTable: true } rows)
            foreach (var arg in RowMap.Values) foreach (var e in arg.Errors(def, rows)) yield return $"کپی ردیف‌ها: {e}";
    }

    /// <summary>یک سطر توضیح برای فهرست کارها.</summary>
    public string Describe(FormDefinition def)
    {
        var text = Kind switch
        {
            StepKind.SetField => $"«{FormText.NameOf(Target, def)}» = {Value?.Describe(def) ?? "؟"}",
            StepKind.Query => FillTable is null ? $"نتیجه در {string.Join("، ", Outputs.Values.Distinct().Select(k => $"«{FormText.NameOf(k, def)}»"))}" : $"پر کردن جدول «{FormText.NameOf(FillTable, def)}»",
            StepKind.Message or StepKind.Confirm or StepKind.Stop or StepKind.Notify => FormText.Names(Text ?? "", def),
            StepKind.OpenPage => Page ?? "",
            StepKind.Voucher => $"{Lines.Count} ردیف",
            StepKind.ClearRows => $"«{FormText.NameOf(Target, def)}»",
            StepKind.UpdateRecord => $"رکوردِ «{FormText.NameOf(Target, def)}»، {Map.Count} فیلد",
            _ => "",
        };
        if (EachRow is not null) text = $"برای هر ردیف «{FormText.NameOf(EachRow, def)}»: {text}";
        return When is { IsEmpty: false } w ? $"{text} — اگر {w.Describe(def)}" : text;
    }
}
