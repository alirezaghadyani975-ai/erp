using System.Text.Json.Serialization;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Formulas;
using Erp.SharedKernel.Text;

namespace Erp.Forms.Domain;

/// <summary>نوع فیلد فرم. مقدارها در طرح ذخیره‌شده‌اند؛ شماره‌ها عوض نشوند.</summary>
public enum FieldType : byte
{
    Text = 1, LongText = 2, Number = 3, Amount = 4, Date = 5, YesNo = 6, Choice = 7,
    Person = 8, Employee = 9, Item = 10, CostCenter = 11, OrgUnit = 12, Lookup = 13,
    /// <summary>یکی از فرم‌های خود برنامه (فاکتور، پرداخت، ...) که با شماره پیدا می‌شود.</summary>
    AppDocument = 14,
    /// <summary>رکورد یکی دیگر از فرم‌های شرکت.</summary>
    CustomForm = 15,
    Computed = 16,
    Table = 17,
    Heading = 18,
    /// <summary>دکمه‌ای که <see cref="FormField.Steps"/> را اجرا می‌کند؛ در جدول برای همان ردیف.</summary>
    Button = 19
}

public static class FieldTypes
{
    public static bool IsNumeric(this FieldType t) => t is FieldType.Number or FieldType.Amount or FieldType.Computed;

    public static bool IsReference(this FieldType t) => t is >= FieldType.Person and <= FieldType.CustomForm;

    /// <summary>در فرمول می‌آید: عدد، بله/خیر (۱ یا ۰) و تاریخ (شماره روز؛ تفاضل دو تاریخ = تعداد روز).</summary>
    public static bool InFormula(this FieldType t) => t.IsNumeric() || t is FieldType.Date or FieldType.YesNo;

    public static bool AllowedInTable(this FieldType t) => t is not (FieldType.Table or FieldType.Heading or FieldType.LongText);

    /// <summary>کاربر مقدارش را وارد می‌کند.</summary>
    public static bool IsInput(this FieldType t) => t is not (FieldType.Computed or FieldType.Heading or FieldType.Button);

    /// <summary>مقداری ندارد؛ فقط ظاهر فرم است.</summary>
    public static bool IsVisual(this FieldType t) => t is FieldType.Heading or FieldType.Button;
}

/// <summary>این فیلد فقط وقتی دیده می‌شود که فیلد دیگری (بله/خیر یا انتخاب از گزینه) این مقدار را دارد.</summary>
/// <param name="Value">«1» یا «0» برای بله/خیر؛ متن گزینه برای انتخاب.</param>
public sealed record ShowRule(string Key, string Value);

public sealed class FormField
{
    /// <summary>شناسه ثابت فیلد در همه نسخه‌ها (F1، F2، ...) و نام متغیرش در فرمول.</summary>
    public string Key { get; set; } = "";
    public FieldType Type { get; set; }
    public string Title { get; set; } = "";
    public string? Help { get; set; }
    public bool Required { get; set; }
    /// <summary>ستون فهرست فرم.</summary>
    public bool InList { get; set; }
    /// <summary>پهنا از ۱۲: ۱۲ کامل، ۶ نصف، ۴ یک‌سوم.</summary>
    public int Width { get; set; } = 6;
    public List<string> Options { get; set; } = [];
    /// <summary>جدول پایه: کد فهرست؛ فرم شرکت: کد فرم؛ فرم برنامه: نام موجودیت (خالی = همه).</summary>
    public string? Source { get; set; }
    public string? Formula { get; set; }
    public int Decimals { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    /// <summary>مقدار اولیه: متن، عدد، گزینه، «1» برای بله؛ «today» برای تاریخ و «me» برای کارمند.</summary>
    public string? Default { get; set; }
    public ShowRule? ShowIf { get; set; }
    /// <summary>ستون عددی جدول: جمعش پایین جدول بیاید (مبلغ بله، فی نه).</summary>
    public bool Total { get; set; }
    /// <summary>ستون‌های جدول.</summary>
    public List<FormField> Columns { get; set; } = [];
    /// <summary>دکمه: کارهایی که با زدنش انجام می‌شود؛ بقیه فیلدها: وقتی کاربر مقدارش را عوض کرد.</summary>
    public List<ActionStep> Steps { get; set; } = [];
    /// <summary>کاربر نمی‌تواند تغییرش دهد (فقط با کار خودکار یا در فرایند پر می‌شود).</summary>
    public bool Locked { get; set; }
    /// <summary>دکمه در حالت نمایش فرم ثبت‌شده هم کار کند.</summary>
    public bool InView { get; set; }

    [JsonIgnore] public bool IsTable => Type == FieldType.Table;
}

/// <summary>شرطی که باید درست باشد وگرنه فرم ذخیره نمی‌شود (مثلاً «تا تاریخ» بعد از «از تاریخ»).</summary>
public sealed class FormRule
{
    public string Formula { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed record FormVariable(string Code, string Title, string Group);

/// <summary>طرح یک فرم: فیلدها به ترتیب نمایش و شرط‌های ذخیره.</summary>
public sealed class FormDefinition
{
    public const int MaxFields = 200;

    public List<FormField> Fields { get; set; } = [];
    public List<FormRule> Rules { get; set; } = [];
    /// <summary>وقتی فرم تازه باز می‌شود.</summary>
    public List<ActionStep> OnNew { get; set; } = [];
    /// <summary>پیش از هر ذخیره، در خود سرویس (دور زدنی نیست).</summary>
    public List<ActionStep> BeforeSave { get; set; } = [];
    /// <summary>بعد از ثبت رکورد تازه، در همان تراکنش.</summary>
    public List<ActionStep> AfterCreate { get; set; } = [];
    /// <summary>بزرگ‌ترین شماره کلیدی که تا حالا داده شده؛ کلید فیلد حذف‌شده دوباره به فیلد دیگری داده نمی‌شود.</summary>
    public int LastKey { get; set; }

    /// <summary>تقویم کاری برای WORKDAYS و ADDWORKDAYS؛ سرویسی که طرح را می‌خواند می‌نشاندش و جزو طرح ذخیره‌شده نیست.</summary>
    [JsonIgnore] public WorkCalendar Calendar { get; set; } = WorkCalendar.Everyday;

    [JsonIgnore] public IEnumerable<FormField> AllFields => Fields.Concat(Fields.SelectMany(f => f.Columns));

    /// <summary>همه کارهای خودکار طرح.</summary>
    [JsonIgnore] public IEnumerable<ActionStep> AllSteps => AllFields.SelectMany(f => f.Steps).Concat(OnNew).Concat(BeforeSave).Concat(AfterCreate);

    public FormField Add(FieldType type, string title, Action<FormField>? set = null) => AddTo(Fields, type, title, set);

    public FormField AddTo(List<FormField> list, FieldType type, string title, Action<FormField>? set = null)
    {
        var field = new FormField
        {
            Key = $"F{++LastKey}", Type = type, Title = title, Width = type is FieldType.LongText or FieldType.Table or FieldType.Heading ? 12 : 6,
            Decimals = type == FieldType.Number ? 2 : 0,
        };
        set?.Invoke(field);
        list.Add(field);
        return field;
    }

    public FormField? Find(string? key) => key is null ? null : AllFields.FirstOrDefault(f => f.Key == key);

    public string ToJson() => FormJson.Write(this);

    public static FormDefinition Parse(string json) => FormJson.Read<FormDefinition>(json);

    /// <summary>همین طرح با تقویم کاری شرکت (فهرست فیلدها مشترک است).</summary>
    public FormDefinition With(WorkCalendar calendar)
    {
        if (ReferenceEquals(calendar, Calendar)) return this;
        var copy = (FormDefinition)MemberwiseClone();
        copy.Calendar = calendar;
        return copy;
    }

    public FormDefinition Clone()
    {
        var copy = Parse(ToJson());
        copy.Calendar = Calendar;
        return copy;
    }

    // ---------- فرمول ----------

    /// <summary>متغیرهایی که فرمول یک فیلد (یا شرط فرم با null) می‌تواند داشته باشد.</summary>
    /// <param name="table">جدولی که فیلد محاسبه ستون آن است: ستون‌های همان ردیف و فیلدهای ورودی سربرگ.</param>
    public List<FormVariable> Variables(FormField? table)
    {
        if (table is not null)
            return [.. table.Columns.Where(c => c.Type.InFormula()).Select(c => new FormVariable(c.Key, c.Title, "همین ردیف")),
                .. Fields.Where(f => f.Type.InFormula() && f.Type != FieldType.Computed).Select(f => new FormVariable(f.Key, f.Title, "فیلدهای فرم"))];
        return [.. Fields.Where(f => f.Type.InFormula()).Select(f => new FormVariable(f.Key, f.Title, "فیلدهای فرم")),
            .. Fields.Where(f => f.IsTable).SelectMany(t => t.Columns.Where(c => c.Type.IsNumeric()).Select(c => new FormVariable($"SUM_{c.Key}", $"جمع {c.Title}", t.Title))
                .Prepend(new FormVariable($"COUNT_{t.Key}", $"تعداد ردیف {t.Title}", t.Title)))];
    }

    /// <summary>ایرادهایی که جلوی انتشار را می‌گیرند، به زبان کاربر.</summary>
    public List<string> Errors()
    {
        var errors = new List<string>();
        if (!Fields.Any(f => f.Type.IsInput())) errors.Add("فرم حداقل یک فیلد ورودی لازم دارد.");
        if (AllFields.Count() > MaxFields) errors.Add($"فرم حداکثر {MaxFields} فیلد دارد.");
        foreach (var f in Fields)
        {
            Check(f, null);
            foreach (var c in f.Columns) Check(c, f);
            if (f.IsTable && !f.Columns.Any(c => c.Type.IsInput())) errors.Add($"جدول «{f.Title}» حداقل یک ستون ورودی لازم دارد.");
        }
        foreach (var twin in Fields.Where(f => !f.Type.IsVisual()).GroupBy(f => f.Title.Trim()).Where(g => g.Key.Length > 0 && g.Count() > 1)) errors.Add($"دو فیلد با عنوان «{twin.Key}» هست.");
        foreach (var r in Rules)
        {
            if (string.IsNullOrWhiteSpace(r.Message)) errors.Add("هر شرط ذخیره یک پیام برای کاربر لازم دارد.");
            if (FormulaError(r.Formula, null) is { } e) errors.Add($"شرط «{(string.IsNullOrWhiteSpace(r.Message) ? "بی‌نام" : r.Message)}»: {e}");
        }
        foreach (var (steps, where) in new[] { (OnNew, "هنگام باز شدن فرم تازه"), (BeforeSave, "پیش از ذخیره"), (AfterCreate, "بعد از ثبت") }) CheckSteps(steps, where, null, steps == BeforeSave);
        foreach (var scope in Fields.Where(f => f.IsTable).Select(t => t.Columns).Prepend(Fields))
        {
            try { ComputeOrder(scope); }
            catch (DomainException ex) { errors.Add(ex.Message); }
        }
        return errors.Distinct().ToList();

        void CheckSteps(List<ActionStep> steps, string where, FormField? table, bool readOnly = false)
        {
            for (var i = 0; i < steps.Count; i++)
            {
                var name = $"{where}، کار {i + 1} ({ActionStep.TitleOf(steps[i].Kind)})";
                errors.AddRange(steps[i].Errors(this, table).Select(e => $"{name}: {e}"));
                if (readOnly && steps[i].HasEffect) errors.Add($"{name}: پیش از ذخیره فقط مقدار، پرس‌وجو و پیام مجاز است؛ این کار را «بعد از ثبت» بگذارید.");
            }
        }

        void Check(FormField f, FormField? table)
        {
            var name = string.IsNullOrWhiteSpace(f.Title) ? $"فیلد {f.Key}" : table is null ? $"«{f.Title}»" : $"«{f.Title}» در جدول «{table.Title}»";
            if (string.IsNullOrWhiteSpace(f.Title)) errors.Add(table is null ? $"یکی از فیلدها عنوان ندارد ({f.Key})." : $"یکی از ستون‌های جدول «{table.Title}» عنوان ندارد.");
            else if (f.Title.Length > 150) errors.Add($"عنوان {name[..60]}… حداکثر ۱۵۰ نویسه است.");
            if (table is not null && !f.Type.AllowedInTable()) errors.Add($"{name}: این نوع فیلد در جدول نمی‌آید.");
            if (f.Type == FieldType.Choice && f.Options.Count(o => !string.IsNullOrWhiteSpace(o)) < 2) errors.Add($"{name} حداقل دو گزینه لازم دارد.");
            if (f.Type == FieldType.Choice && f.Options.GroupBy(o => o.Trim()).Any(g => g.Count() > 1)) errors.Add($"{name} گزینه تکراری دارد.");
            if (f.Type == FieldType.Lookup && f.Source is null) errors.Add($"{name}: جدول پایه انتخاب نشده است.");
            if (f.Type == FieldType.CustomForm && f.Source is null) errors.Add($"{name}: فرم مرجع انتخاب نشده است.");
            if (f.Type == FieldType.Computed && FormulaError(f.Formula, table) is { } e) errors.Add($"{name}: {e}");
            if (f.Type == FieldType.Button && f.Steps.Count == 0) errors.Add($"{name}: دکمه هنوز کاری انجام نمی‌دهد؛ حداقل یک کار برایش بگذارید.");
            CheckSteps(f.Steps, f.Type == FieldType.Button ? $"دکمه {name}" : $"با تغییر {name}", table);
            if (f.Min > f.Max) errors.Add($"{name}: حداقل از حداکثر بیشتر است.");
            if (f.ShowIf is { } show)
            {
                var source = Fields.FirstOrDefault(x => x.Key == show.Key);
                if (table is not null || source is null || source == f || source.Type is not (FieldType.YesNo or FieldType.Choice)) errors.Add($"{name}: فیلدی که نمایش به آن بسته است دیگر نیست.");
                else if (source.Type == FieldType.Choice && !source.Options.Contains(show.Value)) errors.Add($"{name}: گزینه «{show.Value}» در «{source.Title}» نیست.");
                else if (source.ShowIf is not null) errors.Add($"{name}: «{source.Title}» خودش شرط نمایش دارد؛ شرط روی شرط نمی‌شود.");
            }
        }
    }

    /// <summary>خطای فرمول با عنوان فیلدها؛ null = درست.</summary>
    public string? FormulaError(string? formula, FormField? table)
    {
        if (string.IsNullOrWhiteSpace(formula)) return "فرمول خالی است.";
        try
        {
            var known = Variables(table).Select(v => v.Code).ToHashSet();
            var missing = Erp.SharedKernel.Formulas.Formula.Parse(formula).Variables.Where(v => !known.Contains(v)).ToList();
            return missing.Count == 0 ? null : $"فیلدی که در فرمول آمده دیگر نیست یا در اینجا به کار نمی‌آید ({string.Join("، ", missing.Select(m => Find(m.Split('_')[^1])?.Title ?? m))}).";
        }
        catch (DomainException ex) { return ex.Message; }
    }

    /// <summary>فیلدهای محاسباتی یک سطح به ترتیب وابستگی.</summary>
    internal static List<(FormField Field, Formula Formula)> ComputeOrder(IEnumerable<FormField> scope)
    {
        var fields = scope.Where(f => f.Type == FieldType.Computed && !string.IsNullOrWhiteSpace(f.Formula)).ToDictionary(f => f.Key);
        var parsed = new Dictionary<string, Formula>();
        foreach (var f in fields.Values)
            try { parsed[f.Key] = Erp.SharedKernel.Formulas.Formula.Parse(f.Formula); }
            catch (DomainException) { } // خطای نگارشی جدا گزارش می‌شود
        try { return FormulaOrder.Sort(parsed).Select(k => (fields[k], parsed[k])).ToList(); }
        catch (DomainException) { throw new DomainException($"فیلدهای محاسباتی به هم وابسته‌اند و دور دارند: {string.Join("، ", parsed.Keys.Select(k => fields[k].Title))}."); }
    }

    /// <summary>یکسان کردن متن‌ها پیش از ذخیره طرح.</summary>
    public void Normalize()
    {
        foreach (var f in AllFields)
        {
            f.Title = PersianText.NormalizeOrNull(f.Title) ?? "";
            f.Help = PersianText.NormalizeOrNull(f.Help);
            f.Options = f.Options.Select(o => PersianText.NormalizeOrNull(o) ?? "").Where(o => o.Length > 0).ToList();
            if (f.Type != FieldType.Table) f.Columns = [];
            f.Decimals = Math.Clamp(f.Decimals, 0, 6);
        }
        foreach (var r in Rules) r.Message = PersianText.NormalizeOrNull(r.Message) ?? "";
    }
}
