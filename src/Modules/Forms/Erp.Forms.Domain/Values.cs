using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Formulas;
using Erp.SharedKernel.Text;

namespace Erp.Forms.Domain;

/// <summary>مقدار یک فیلد؛ فقط ستون مربوط به نوع فیلد پر است.</summary>
public sealed class FieldValue
{
    public string? Text { get; set; }
    public decimal? Number { get; set; }
    public DateOnly? Date { get; set; }
    public long? RefId { get; set; }
    /// <summary>عنوان مرجع برای نمایش (نام شخص، کالا، شماره فرم).</summary>
    public string? Title { get; set; }

    public bool IsEmpty(FieldType type) => type switch
    {
        FieldType.Number or FieldType.Amount or FieldType.Computed => Number is null,
        FieldType.Date => Date is null,
        FieldType.YesNo => Number is null or 0,
        _ when type.IsReference() => RefId is null,
        _ => string.IsNullOrWhiteSpace(Text)
    };

    public FieldValue Copy() => new() { Text = Text, Number = Number, Date = Date, RefId = RefId, Title = Title };

    /// <summary>گرفتن مقدار یک خانه دیگر بدون عوض شدن خود شیء (صفحه به همین شیء بسته است).</summary>
    public void Take(FieldValue v) => (Text, Number, Date, RefId, Title) = (v.Text, v.Number, v.Date, v.RefId, v.Title);

    public bool Same(FieldValue v) => (Text, Number, Date, RefId) == (v.Text, v.Number, v.Date, v.RefId);

    public void Clear() => (Text, Number, Date, RefId, Title) = (null, null, null, null, null);
}

public sealed class FormRow
{
    public Dictionary<string, FieldValue> Cells { get; set; } = [];

    public FieldValue this[string key] => Cells.TryGetValue(key, out var v) ? v : Cells[key] = new FieldValue();
}

/// <summary>داده یک فرم پرشده: فیلدهای سربرگ و ردیف‌های هر جدول.</summary>
public sealed class FormValues
{
    public Dictionary<string, FieldValue> Fields { get; set; } = [];
    public Dictionary<string, List<FormRow>> Tables { get; set; } = [];

    public FieldValue this[string key] => Fields.TryGetValue(key, out var v) ? v : Fields[key] = new FieldValue();

    public FormValues Copy() => new()
    {
        Fields = Fields.ToDictionary(f => f.Key, f => f.Value.Copy()),
        Tables = Tables.ToDictionary(t => t.Key, t => t.Value.Select(r => new FormRow { Cells = r.Cells.ToDictionary(c => c.Key, c => c.Value.Copy()) }).ToList()),
    };

    /// <summary>نشاندن نتیجه کار خودکار در همین شیء؛ خانه‌هایی که مانده‌اند همان شیء می‌مانند تا صفحه دوباره ساخته نشود.</summary>
    public void Take(FormValues next)
    {
        foreach (var (key, v) in next.Fields) this[key].Take(v);
        foreach (var key in Fields.Keys.Except(next.Fields.Keys).ToList()) Fields[key].Clear();
        foreach (var (key, source) in next.Tables)
        {
            var rows = Rows(key);
            if (rows.Count > source.Count) rows.RemoveRange(source.Count, rows.Count - source.Count);
            for (var i = 0; i < source.Count; i++)
            {
                if (i == rows.Count) rows.Add(new FormRow());
                foreach (var (cell, v) in source[i].Cells) rows[i][cell].Take(v);
            }
        }
    }

    public List<FormRow> Rows(string tableKey) => Tables.TryGetValue(tableKey, out var rows) ? rows : Tables[tableKey] = [];
}

/// <summary>محاسبه و کنترل داده فرم با طرحش؛ صفحه برای نمایش زنده و سرویس پیش از ذخیره هر دو همین را صدا می‌زنند.</summary>
public static class FormEngine
{
    public static bool IsVisible(FormField field, FormValues values)
    {
        if (field.ShowIf is not { } show) return true;
        var v = values[show.Key];
        return show.Value is "1" or "0" && v.Text is null ? (v.Number == 1 ? "1" : "0") == show.Value : v.Text == show.Value;
    }

    /// <summary>ستون‌های محاسباتی هر ردیف و بعد فیلدهای محاسباتی سربرگ (که جمع ستون‌ها را هم می‌گیرند).</summary>
    public static void Compute(FormDefinition def, FormValues values)
    {
        foreach (var table in def.Fields.Where(f => f.IsTable))
        {
            var order = FormDefinition.ComputeOrder(table.Columns);
            if (order.Count == 0) continue;
            foreach (var row in values.Rows(table.Key))
                foreach (var (field, formula) in order)
                    row[field.Key].Number = Evaluate(def, formula, field, name => table.Columns.FirstOrDefault(c => c.Key == name) is { } c ? Variable(c, row[name]) : Header(def, values, name));
        }
        foreach (var (field, formula) in FormDefinition.ComputeOrder(def.Fields))
            values[field.Key].Number = IsVisible(field, values) ? Evaluate(def, formula, field, name => Header(def, values, name)) : null;
    }

    /// <summary>مقدار یک فرمول در فرم (یا یک ردیف جدولش)؛ null = خالی، نامعلوم یا نادرست.</summary>
    public static decimal? Evaluate(string? formula, FormScope scope)
    {
        if (string.IsNullOrWhiteSpace(formula)) return null;
        (bool Known, decimal Value) Variable_(string name) =>
            scope.Row is not null && scope.Table!.Columns.FirstOrDefault(c => c.Key == name) is { } c ? Variable(c, scope.Row[name]) : Header(scope.Definition, scope.Values, name);
        try
        {
            var parsed = Formula.Parse(formula);
            return parsed.Variables.Any(v => !Variable_(v).Known) ? null : parsed.Evaluate(v => Variable_(v).Value, scope.Definition.Calendar);
        }
        catch (DomainException) { return null; }
    }

    /// <summary>نتیجه null یعنی هنوز معلوم نیست: تاریخی خالی است یا تقسیم بر صفر.</summary>
    private static decimal? Evaluate(FormDefinition def, Formula formula, FormField field, Func<string, (bool Known, decimal Value)> variable)
    {
        if (formula.Variables.Any(v => !variable(v).Known)) return null;
        try { return Math.Round(formula.Evaluate(v => variable(v).Value, def.Calendar), field.Decimals, MidpointRounding.AwayFromZero); }
        catch (DomainException) { return null; }
    }

    private static (bool, decimal) Header(FormDefinition def, FormValues values, string name)
    {
        if (name.StartsWith("SUM_", StringComparison.Ordinal))
        {
            var column = name[4..];
            var table = def.Fields.FirstOrDefault(f => f.Columns.Any(c => c.Key == column));
            return table is null ? (false, 0) : (true, IsVisible(table, values) ? values.Rows(table.Key).Sum(r => r[column].Number ?? 0) : 0);
        }
        if (name.StartsWith("COUNT_", StringComparison.Ordinal))
        {
            var table = def.Find(name[6..]);
            return table is null ? (false, 0) : (true, values.Rows(table.Key).Count(r => !IsBlank(table, r)));
        }
        return def.Fields.FirstOrDefault(f => f.Key == name) is { } field ? IsVisible(field, values) ? Variable(field, values[name]) : (true, 0) : (false, 0);
    }

    private static (bool, decimal) Variable(FormField field, FieldValue v) =>
        field.Type == FieldType.Date ? (v.Date is not null, v.Date?.DayNumber ?? 0) : (field.Type != FieldType.Computed || v.Number is not null, v.Number ?? 0);

    private static bool IsBlank(FormField table, FormRow row) =>
        // «خیر» و محاسبه‌ها ردیف را پر حساب نمی‌کنند
        table.Columns.Where(c => c.Type.IsInput()).All(c => row[c.Key].IsEmpty(c.Type));

    /// <summary>آماده ذخیره: فیلد پنهان و چیزی که در طرح نیست خالی می‌شود، ردیف‌های خالی می‌روند، متن‌ها یکسان و محاسبه‌ها تازه می‌شوند.</summary>
    public static FormValues Clean(FormDefinition def, FormValues input)
    {
        var values = new FormValues();
        foreach (var f in def.Fields.Where(f => !f.Type.IsVisual() && IsVisible(f, input)))
        {
            if (!f.IsTable) { values.Fields[f.Key] = Copy(f, input[f.Key]); continue; }
            values.Tables[f.Key] = input.Rows(f.Key).Where(r => !IsBlank(f, r))
                .Select(r => new FormRow { Cells = f.Columns.ToDictionary(c => c.Key, c => Copy(c, r[c.Key])) }).ToList();
        }
        Compute(def, values);
        return values;
    }

    private static FieldValue Copy(FormField f, FieldValue v) => f.Type switch
    {
        FieldType.Number or FieldType.Amount => new() { Number = v.Number is { } n ? Math.Round(n, f.Type == FieldType.Amount ? 0 : f.Decimals, MidpointRounding.AwayFromZero) : null },
        FieldType.YesNo => new() { Number = v.Number == 1 ? 1 : 0 },
        FieldType.Date => new() { Date = v.Date },
        FieldType.Computed => new(),
        _ when f.Type.IsReference() => v.RefId is null ? new() : new() { RefId = v.RefId, Title = v.Title, Text = f.Type == FieldType.AppDocument ? v.Text : null },
        _ => new() { Text = PersianText.NormalizeOrNull(v.Text) }
    };

    /// <summary>خطاهای همه فیلدها با هم، به زبان کاربر. <paramref name="values"/> از <see cref="Clean"/> گذشته باشد.</summary>
    public static List<string> Check(FormDefinition def, FormValues values)
    {
        var errors = new List<string>();
        foreach (var f in def.Fields.Where(f => !f.Type.IsVisual() && IsVisible(f, values)))
        {
            if (!f.IsTable) { CheckValue(f, values[f.Key], $"«{f.Title}»"); continue; }
            var rows = values.Rows(f.Key);
            if (f.Required && rows.Count == 0) errors.Add($"جدول «{f.Title}» حداقل یک ردیف لازم دارد.");
            for (var i = 0; i < rows.Count; i++)
                foreach (var c in f.Columns) CheckValue(c, rows[i][c.Key], $"ردیف {i + 1} «{f.Title}»: «{c.Title}»");
        }
        if (errors.Count > 0) return errors;

        foreach (var rule in def.Rules)
        {
            var formula = Formula.Parse(rule.Formula);
            // شرطی که داده‌اش هنوز خالی است (تاریخ اختیاری) خطا حساب نمی‌شود
            if (formula.Variables.Any(v => !Header(def, values, v).Item1)) continue;
            try { if (formula.Evaluate(v => Header(def, values, v).Item2, def.Calendar) == 0) errors.Add(rule.Message); }
            catch (DomainException) { }
        }
        return errors;

        void CheckValue(FormField f, FieldValue v, string name)
        {
            var empty = v.IsEmpty(f.Type);
            if (f.Required && f.Type is not (FieldType.Computed or FieldType.YesNo) && empty) { errors.Add($"{name} الزامی است."); return; }
            if (empty) return;
            if (f.Type.IsNumeric())
            {
                if (v.Number < f.Min) errors.Add($"{name} نباید کمتر از {f.Min:#,0.######} باشد.");
                if (v.Number > f.Max) errors.Add($"{name} نباید بیشتر از {f.Max:#,0.######} باشد.");
                if (Math.Abs(v.Number!.Value) >= 1_000_000_000_000_000_000_000m) errors.Add($"{name} بیش از حد بزرگ است.");
            }
            if (f.Type == FieldType.Choice && !f.Options.Contains(v.Text!)) errors.Add($"{name}: «{v.Text}» از گزینه‌ها نیست.");
            if (v.Text?.Length > 4000) errors.Add($"{name} حداکثر ۴۰۰۰ نویسه است.");
        }
    }
}
