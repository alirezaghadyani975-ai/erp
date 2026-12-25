using System.Text;
using System.Text.RegularExpressions;
using Erp.Forms.Domain;

namespace Erp.Forms.Application;

/// <summary>
/// ساختن SELECT از طرح ویزارد. نام فیلدها فقط از فهرست منبع می‌آید و هر مقدار پارامتر است؛ متن کاربر وارد SQL نمی‌شود.
/// گزارش دسته‌بندی‌شده در خود SQL تا ریزترین دسته جمع می‌شود و بقیه را <see cref="ReportComposer"/> می‌سازد.
/// </summary>
public sealed class ReportSql
{
    private readonly ReportDefinition _def;
    private readonly ReportDataset _source;
    private readonly List<QueryField> _inputs = [];
    private readonly Dictionary<string, FieldValue> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _where = [];

    public IReadOnlyList<QueryField> Inputs => _inputs;
    public IReadOnlyDictionary<string, FieldValue> Values => _values;

    /// <param name="answers">پاسخ پرسش‌ها؛ null = شرط‌های پرسیدنی کنار می‌روند.</param>
    public ReportSql(ReportDefinition def, ReportDataset source, IReadOnlyDictionary<string, ReportAnswer>? answers, DateOnly today)
    {
        (_def, _source) = (def, source);
        var prompts = def.Prompts(source.Fields).ToDictionary(p => p.Key);
        foreach (var f in def.Filters)
        {
            var field = Field(f.Field);
            if (!f.Ask) Fixed(f, field, today);
            else if (prompts.TryGetValue(f.Key, out var prompt) && answers?.GetValueOrDefault(f.Key) is { } answer && !answer.IsEmpty(prompt)) Asked(prompt, field, answer);
        }
    }

    private ReportSourceField Field(string? name) => _source.Fields.First(f => f.Name == name);

    private static string Column(string name) => $"d.[{name}]";

    private string Parameter(string name, FieldType type, FieldValue value)
    {
        _inputs.Add(new QueryField { Name = name, Title = name, Type = type });
        _values[name] = value;
        return $"@{name}";
    }

    private string TextList(string key, IEnumerable<string> values) => string.Join(", ", values.Select((v, i) => Parameter($"{key}_{i}", FieldType.Text, new FieldValue { Text = v })));

    private void Fixed(ReportFilter f, ReportSourceField field, DateOnly today)
    {
        var c = Column(field.Name);
        var text = field.Type is FieldType.Text or FieldType.LongText;
        if (f.Op == ConditionOp.Empty) { _where.Add(text ? $"({c} IS NULL OR {c} = N'')" : field.Type == FieldType.YesNo ? $"ISNULL({c}, 0) = 0" : $"{c} IS NULL"); return; }
        if (f.Op == ConditionOp.NotEmpty) { _where.Add(text ? $"{c} <> N''" : field.Type == FieldType.YesNo ? $"{c} = 1" : $"{c} IS NOT NULL"); return; }
        if (f.Values.Count > 0 && text)
        {
            var list = TextList(f.Key, f.Values);
            _where.Add(f.Op == ConditionOp.NotEqual ? $"({c} IS NULL OR {c} NOT IN ({list}))" : $"{c} IN ({list})");
            return;
        }
        if (field.Type == FieldType.YesNo) { _where.Add($"ISNULL({c}, 0) = {(f.Value.Number == 1 ? 1 : 0)}"); return; }
        var p = Parameter(f.Key, field.Type, field.Type == FieldType.Date && f.Value.Text == "today" ? new FieldValue { Date = today } : f.Value);
        _where.Add(f.Op switch
        {
            ConditionOp.Contains => $"CHARINDEX({p}, {c}) > 0",
            ConditionOp.NotEqual => $"({c} IS NULL OR {c} <> {p})",
            ConditionOp.Less => $"{c} < {p}", ConditionOp.LessOrEqual => $"{c} <= {p}", ConditionOp.Greater => $"{c} > {p}", ConditionOp.GreaterOrEqual => $"{c} >= {p}",
            _ => $"{c} = {p}",
        });
    }

    private void Asked(ReportPrompt prompt, ReportSourceField field, ReportAnswer a)
    {
        var c = Column(field.Name);
        switch (prompt.Kind)
        {
            case PromptKind.Pick: _where.Add($"{c} IN ({TextList(prompt.Key, a.Picks)})"); break;
            case PromptKind.Range:
                if (!a.Value.IsEmpty(field.Type)) _where.Add($"{c} >= {Parameter($"{prompt.Key}_from", field.Type, a.Value)}");
                if (!a.To.IsEmpty(field.Type)) _where.Add($"{c} <= {Parameter($"{prompt.Key}_to", field.Type, a.To)}");
                break;
            default:
                if (field.Type == FieldType.YesNo) _where.Add($"ISNULL({c}, 0) = {(a.Value.Number == 1 ? 1 : 0)}");
                else
                {
                    var p = Parameter(prompt.Key, field.Type, a.Value);
                    _where.Add(prompt.Op == ConditionOp.Contains ? $"CHARINDEX({p}, {c}) > 0" : $"{c} = {p}");
                }
                break;
        }
    }

    private string From() => $"FROM (\n{_source.Sql}\n) d{(_where.Count == 0 ? "" : $"\nWHERE {string.Join("\n  AND ", _where)}")}";

    /// <summary>گزارش ریز؛ ستون‌ها هم‌نام فیلدهای منبع.</summary>
    public string Detail()
    {
        var names = Names(_def.Columns.Where(c => c.Field is not null).Select(c => c.Field!));
        var order = OrderColumn();
        // مرتب‌سازی و «چند ردیف اول» وقتی خود ستون منبع باشد در SQL انجام می‌شود تا ردیف‌های درست بیاید
        var top = _def.Top is int n && (order is not null || _def.SortBy is null) ? $"TOP ({n}) " : "";
        return $"SELECT {top}{(names.Count == 0 ? "1 AS one" : string.Join(", ", names.Select(Column)))}\n{From()}{(order is null ? "" : $"\nORDER BY {order}")}";
    }

    private string? OrderColumn()
    {
        if (_def.SortBy is { } s) return _def.Columns.FirstOrDefault(c => c.Key == s)?.Field is { } f ? $"CASE WHEN {Column(Shown(f))} IS NULL THEN 1 ELSE 0 END, {Column(Shown(f))}{(_def.SortDesc ? " DESC" : "")}" : null;
        return _source.DateField is { } date ? Column(date) : null;
    }

    private string Shown(string field) => Field(field) is { TitleColumn: { } title } ? title : field;

    /// <summary>هر فیلد همراه ستون عنوانش.</summary>
    private List<string> Names(IEnumerable<string> fields) => fields.SelectMany(f => Field(f).TitleColumn is { } t ? new[] { f, t } : [f]).Distinct().ToList();

    /// <summary>گزارش دسته‌بندی‌شده: کلیدها و برای هر ستون جمع، تعداد، کمترین و بیشترین.</summary>
    public string Grouped()
    {
        var keys = Names(GroupFields());
        // «تعداد بدون تکرار» با جمع زدن درست نمی‌شود؛ خود مقدار هم کلید می‌شود
        var distinct = _def.Columns.Where(c => c.Agg == ReportAgg.CountDistinct && c.Field is not null).Select(c => c.Field!);
        var group = keys.Concat(distinct).Distinct().ToList();
        var select = new StringBuilder("SELECT ");
        foreach (var k in group) select.Append(Column(k)).Append(", ");
        select.Append("COUNT_BIG(*) AS n_all");
        foreach (var f in Measured())
        {
            var c = Column(f.Name);
            if (f.Type.IsNumeric() || f.Type == FieldType.YesNo)
            {
                var number = $"CAST({c} AS DECIMAL(28, 6))";
                select.Append($",\n       SUM({number}) AS [s_{f.Name}], COUNT_BIG({c}) AS [n_{f.Name}], MIN({number}) AS [min_{f.Name}], MAX({number}) AS [max_{f.Name}]");
            }
            else select.Append($",\n       COUNT_BIG({c}) AS [n_{f.Name}], MIN({c}) AS [min_{f.Name}], MAX({c}) AS [max_{f.Name}]");
        }
        return $"{select}\n{From()}{(group.Count == 0 ? "" : $"\nGROUP BY {string.Join(", ", group.Select(Column))}")}";
    }

    private IEnumerable<string> GroupFields() => _def.Groups.Append(_def.Pivot).OfType<ReportGroup>().Select(g => g.Field).Distinct();

    private IEnumerable<ReportSourceField> Measured() =>
        _def.Columns.Where(c => c.Field is not null && c.Agg is not (ReportAgg.None or ReportAgg.Count or ReportAgg.CountDistinct)).Select(c => c.Field!).Distinct().Select(Field);

    /// <summary>ردیف‌های <see cref="Grouped"/> به شکلی که <see cref="ReportComposer.Summary"/> می‌خواهد.</summary>
    public List<ReportFact> Facts(QueryResult result)
    {
        var index = result.Columns.Select((c, i) => (c.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.OrdinalIgnoreCase);
        var groups = _def.Groups.Append(_def.Pivot).OfType<ReportGroup>().Select(g => (g.Unit, Field: Field(g.Field))).ToList();
        return result.Rows.Select(row =>
        {
            object? At(string name) => row[index[name]];
            return new ReportFact(
                groups.Select(g => ReportComposer.KeyOf(g.Field.Type, g.Unit, At(g.Field.Name), g.Field.TitleColumn is { } t ? At(t) : null)).ToArray(),
                _def.Columns.Select(c => c switch
                {
                    { Agg: ReportAgg.Count } => new ReportPart { Count = (long)At("n_all")! },
                    { Field: null } => new ReportPart(),
                    { Agg: ReportAgg.CountDistinct } => At(c.Field) is { } v ? new ReportPart { Distinct = [ReportComposer.DistinctKey(v)] } : new ReportPart(),
                    _ => new ReportPart
                    {
                        Sum = index.ContainsKey($"s_{c.Field}") ? At($"s_{c.Field}") as decimal? ?? 0 : 0, Count = (long)At($"n_{c.Field}")!,
                        Min = ReportComposer.Comparable(At($"min_{c.Field}")), Max = ReportComposer.Comparable(At($"max_{c.Field}")),
                    },
                }).ToArray());
        }).ToList();
    }

    /// <summary>
    /// همان گزارش به شکل SELECT برای کسی که می‌خواهد ادامه‌اش را خودش بنویسد: شرط‌های پرسیدنی ورودی می‌شوند و دسته‌بندی و ستون‌ها همان می‌مانند.
    /// </summary>
    public static ReportDefinition ToSelect(ReportDefinition def, ReportDataset source)
    {
        var next = def.Clone();
        var inputs = new List<ReportInput>();
        var where = new List<string>();
        foreach (var f in def.Filters)
        {
            var field = source.Fields.First(x => x.Name == f.Field);
            var c = Column(field.Name);
            var title = f.Title ?? field.Title;
            string Input(string suffix, string caption)
            {
                inputs.Add(new ReportInput { Name = $"{field.Name}{suffix}", Title = caption, Type = field.Type, Required = f.Required, Default = suffix == "_to" && f.Default is not null ? "today" : f.Default, Locked = f.Locked });
                return $"@{field.Name}{suffix}";
            }
            if (f.Ask && (field.Type == FieldType.Date || field.Type.IsNumeric()))
            {
                var (from, to) = (Input("_from", $"از {title}"), Input("_to", $"تا {title}"));
                where.Add($"({from} IS NULL OR {c} >= {from}) AND ({to} IS NULL OR {c} <= {to})");
            }
            else if (f.Ask) { var p = Input("", title); where.Add(field.Type is FieldType.Text or FieldType.LongText ? $"({p} IS NULL OR CHARINDEX({p}, {c}) > 0)" : field.Type == FieldType.YesNo ? $"({p} IS NULL OR ISNULL({c}, 0) = {p})" : $"({p} IS NULL OR {c} = {p})"); }
            else where.Add(Literal(f, field, c));
        }
        next.Source = ReportSource.Sql;
        next.Inputs = inputs.DistinctBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        next.Outputs = source.Fields.SelectMany(f => f.TitleColumn is { } t
            ? new[] { new QueryField { Name = f.Name, Title = f.Title, Type = f.Type, TitleColumn = t }, new QueryField { Name = t, Title = $"{f.Title} (نام)", Type = FieldType.Text } }
            : [new QueryField { Name = f.Name, Title = f.Title, Type = f.Type }]).ToList();
        next.Sql = $"SELECT d.*\nFROM (\n{source.Sql}\n) d{(where.Count == 0 ? "" : $"\nWHERE {string.Join("\n  AND ", where)}")}";
        return next;
    }

    private static string Literal(ReportFilter f, ReportSourceField field, string c)
    {
        static string Quote(string? s) => $"N'{s?.Replace("'", "''")}'";
        if (f.Op == ConditionOp.Empty) return $"{c} IS NULL";
        if (f.Op == ConditionOp.NotEmpty) return $"{c} IS NOT NULL";
        if (field.Type == FieldType.YesNo) return $"ISNULL({c}, 0) = {(f.Value.Number == 1 ? 1 : 0)}";
        if (f.Values.Count > 0) return $"{c} {(f.Op == ConditionOp.NotEqual ? "NOT IN" : "IN")} ({string.Join(", ", f.Values.Select(Quote))})";
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        var value = field.Type == FieldType.Date ? f.Value.Text == "today" ? "CAST(GETDATE() AS DATE)" : $"'{f.Value.Date?.ToString("yyyy-MM-dd", invariant)}'"
            : field.Type.IsNumeric() ? (f.Value.Number ?? 0).ToString(invariant) : field.Type.IsReference() ? (f.Value.RefId ?? 0).ToString(invariant) : Quote(f.Value.Text);
        return f.Op switch
        {
            ConditionOp.Contains => $"CHARINDEX({value}, {c}) > 0", ConditionOp.NotEqual => $"({c} IS NULL OR {c} <> {value})", ConditionOp.Less => $"{c} < {value}", ConditionOp.LessOrEqual => $"{c} <= {value}",
            ConditionOp.Greater => $"{c} > {value}", ConditionOp.GreaterOrEqual => $"{c} >= {value}", _ => $"{c} = {value}",
        };
    }
}

/// <summary>متن «CREATE PROCEDURE ...» که کاربر در کادر SELECT چسبانده: ورودی‌ها و بدنه جدا می‌شود و بدون ساختن روال در دیتابیس اجرا می‌شود.</summary>
public static partial class ProcedureText
{
    [GeneratedRegex(@"\A(?:\s|--[^\n]*\n|/\*.*?\*/|SET\s+\w+\s+(?:ON|OFF)\s*;?|GO\b)*(?:CREATE\s+OR\s+ALTER|CREATE|ALTER)\s+PROC(?:EDURE)?\s+(?<name>[\w\.\[\]]+)(?<args>.*?)\bAS\b(?<body>.*)\z", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Header();

    [GeneratedRegex(@"@(?<name>\w+)\s+(?:AS\s+)?(?<type>[\w\.\[\]]+)\s*(?:\([^)]*\))?\s*(?:=\s*(?<default>N?'(?:[^']|'')*'|[^\s,()]+))?", RegexOptions.IgnoreCase)]
    private static partial Regex Argument();

    [GeneratedRegex(@"(?:^|\n)\s*GO\s*\z", RegexOptions.IgnoreCase)]
    private static partial Regex LastGo();

    public static bool IsProcedure(string? sql) => !string.IsNullOrWhiteSpace(sql) && Header().IsMatch(sql);

    /// <summary>null = متن روال نیست.</summary>
    public static (string Body, List<ReportInput> Inputs)? Parse(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql) || Header().Match(sql) is not { Success: true } m) return null;
        var inputs = new List<ReportInput>();
        var defaults = new StringBuilder();
        foreach (Match a in Argument().Matches(m.Groups["args"].Value))
        {
            var name = a.Groups["name"].Value;
            var type = a.Groups["type"].Value.Trim('[', ']').ToLowerInvariant();
            inputs.Add(new ReportInput
            {
                Name = name, Title = name, Required = !a.Groups["default"].Success,
                Type = type is "date" or "datetime" or "datetime2" or "smalldatetime" ? FieldType.Date : type == "bit" ? FieldType.YesNo
                    : type is "int" or "bigint" or "smallint" or "tinyint" or "decimal" or "numeric" or "money" or "float" or "real" ? FieldType.Number : FieldType.Text,
            });
            if (a.Groups["default"] is { Success: true, Value: var value } && !value.Equals("NULL", StringComparison.OrdinalIgnoreCase)) defaults.Append($"IF @{name} IS NULL SET @{name} = {value};\n");
        }
        var body = LastGo().Replace(m.Groups["body"].Value.Trim(), "").Trim();
        return ($"{defaults}{body}", inputs);
    }
}

/// <summary>ورودی‌های یک متن SQL.</summary>
public static partial class SqlInputs
{
    [GeneratedRegex(@"N?'(?:[^']|'')*'|--[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Ignored();

    [GeneratedRegex(@"(?:\bDECLARE|,)\s*@(\w+)\s+(?:AS\s+)?(?:INT|BIGINT|SMALLINT|TINYINT|DATE|DATETIME2?|DECIMAL|NUMERIC|MONEY|FLOAT|N?VARCHAR|N?CHAR|BIT|TABLE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Declared();

    [GeneratedRegex(@"(?<!@)@([A-Za-z_]\w*)")]
    private static partial Regex Used();

    /// <summary>پارامترهای متن که متغیر تعریف‌شده خودش نیستند؛ متن داخل کوتیشن و توضیح‌ها حساب نمی‌شود.</summary>
    public static List<string> Find(string? sql)
    {
        var text = Ignored().Replace(sql ?? "", " ");
        var declared = Declared().Matches(text).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Used().Matches(text).Select(m => m.Groups[1].Value).Where(n => !declared.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>ورودی با عنوان فارسی و نوعی که از نامش پیداست؛ نام ناشناخته همان نام و نوع خودش می‌ماند.</summary>
    public static ReportInput Guess(string name, FieldType type = FieldType.Text)
    {
        (string Title, FieldType Type)? known = name.ToLowerInvariant().Replace("_", "") switch
        {
            "from" or "fromdate" or "startdate" or "datefrom" => ("از تاریخ", FieldType.Date),
            "to" or "todate" or "enddate" or "dateto" => ("تا تاریخ", FieldType.Date),
            "date" => ("تاریخ", FieldType.Date),
            "customer" or "customerid" => ("مشتری", FieldType.Person), "supplier" or "supplierid" => ("فروشنده", FieldType.Person), "person" or "personid" => ("شخص", FieldType.Person),
            "employee" or "employeeid" => ("کارمند", FieldType.Employee), "item" or "itemid" => ("کالا", FieldType.Item), "center" or "centerid" or "costcenter" or "costcenterid" => ("مرکز هزینه", FieldType.CostCenter),
            "warehouse" => ("انبار", FieldType.Text), "year" => ("سال", FieldType.Number), "month" => ("ماه", FieldType.Number),
            _ => null,
        };
        // نوعی که خود روال گفته (تاریخ، متن، بله/خیر) عوض نمی‌شود؛ فقط «عدد» می‌تواند شناسه باشد
        return known is not { } k ? new ReportInput { Name = name, Title = name, Type = type }
            : new ReportInput { Name = name, Title = k.Title, Type = type is FieldType.Number && k.Type.IsReference() ? k.Type : type };
    }

    /// <summary>ورودی متن SELECT، که نوعش جایی نوشته نشده و فقط از نام حدس زده می‌شود.</summary>
    public static ReportInput OfText(string name)
    {
        var number = Guess(name, FieldType.Number);
        var date = name.Contains("date", StringComparison.OrdinalIgnoreCase) || number.Title is "از تاریخ" or "تا تاریخ" or "تاریخ";
        if (date) number.Type = FieldType.Date;
        else if (number.Title == name || number.Title == "انبار") number.Type = FieldType.Text;
        return number;
    }
}
