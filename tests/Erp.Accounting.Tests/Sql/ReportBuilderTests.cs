using Erp.Forms.Application;
using Erp.Forms.Domain;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.Data.SqlClient;

namespace Erp.Accounting.Tests.Sql;

/// <summary>ساختن جدول گزارش بدون دیتابیس: دسته، چرخش، فرمول، جمع و مرتب‌سازی.</summary>
public class ReportComposerTests
{
    private static readonly List<ReportSourceField> Fields =
        [new("date", "تاریخ", FieldType.Date), new("customer", "مشتری", FieldType.Person, "customer_name"), new("item", "کالا", FieldType.Text), new("amount", "مبلغ", FieldType.Amount), new("cost", "بها", FieldType.Amount)];

    private static readonly string[] Columns = ["date", "customer", "customer_name", "item", "amount", "cost"];

    private static DateTime D(string s) => PersianDate.Parse(s).ToDateTime(TimeOnly.MinValue);

    /// <summary>دو مشتری هم‌نام با شناسه جدا؛ یک ردیف بی‌بها.</summary>
    private static readonly List<object?[]> Rows =
    [
        [D("1405/01/05"), 1, "احمدی", "پیچ", 100m, 60m], [D("1405/01/20"), 1, "احمدی", "مهره", 300m, 200m], [D("1405/02/03"), 2, "احمدی", "پیچ", 400m, 300m],
        [D("1405/02/10"), 3, "بهرامی", "پیچ", 200m, null], [null, 3, "بهرامی", null, 0m, 0m],
    ];

    private static ReportTable Run(ReportDefinition d)
    {
        Assert.Empty(d.Errors(Fields));
        return ReportComposer.Compose(d, "تست", [], Fields, Columns, Rows);
    }

    private static ReportSourceField F(string name) => Fields.First(f => f.Name == name);

    [Fact]
    public void Groups_formulas_and_totals()
    {
        var d = new ReportDefinition { Dataset = "x", Groups = { new() { Field = "customer" } } };
        var amount = d.AddColumn(F("amount"), ReportAgg.Sum);
        var cost = d.AddColumn(F("cost"), ReportAgg.Sum, set: c => c.Hidden = true);
        var margin = d.AddColumn(null, set: c => (c.Title, c.Formula, c.Kind) = ("درصد سود", $"({amount.Key} - {cost.Key}) / {amount.Key} * 100", ReportColumnKind.Percent));
        var share = d.AddColumn(F("amount"), ReportAgg.Share, "سهم");
        var items = d.AddColumn(F("item"), ReportAgg.CountDistinct, "کالا");
        var last = d.AddColumn(F("date"), ReportAgg.Max, "آخرین");
        (d.SortBy, d.SortDesc) = (amount.Key, true);
        var t = Run(d);

        // دو «احمدی» با هم جمع نمی‌شوند
        Assert.Equal(["احمدی", "احمدی", "بهرامی"], t.Rows.Select(r => r["G1"]));
        Assert.Equal([400m, 400m, 200m], t.Rows.Select(r => r[amount.Key]));
        Assert.DoesNotContain(t.Columns, c => c.Key == cost.Key);
        Assert.Equal((35m, 25m), ((decimal)t.Rows[0][margin.Key]!, (decimal)t.Rows[1][margin.Key]!));
        Assert.Equal((40m, 2m, "1405/01/20"), ((decimal)t.Rows[0][share.Key]!, (decimal)t.Rows[0][items.Key]!, (string)t.Rows[0][last.Key]!));
        // جمع کل: درصد دوباره حساب می‌شود، نه جمع درصدها؛ «آخرین» جمع ندارد
        Assert.Equal((1000m, 44m, 100m, 2m), ((decimal)t.Totals![amount.Key]!, (decimal)t.Totals[margin.Key]!, (decimal)t.Totals[share.Key]!, (decimal)t.Totals[items.Key]!));
        Assert.Null(t.Totals.GetValueOrDefault(last.Key));

        d.Top = 1;
        t = Run(d);
        Assert.Equal((1, 400m), (t.Rows.Count, (decimal)t.Totals![amount.Key]!)); // جمع همان چیزی که دیده می‌شود
    }

    [Fact]
    public void Tree_flat_and_pivot()
    {
        var d = new ReportDefinition { Dataset = "x", Groups = { new() { Field = "item" }, new() { Field = "date", Unit = DateUnit.Month, Title = "ماه" } } };
        var amount = d.AddColumn(F("amount"), ReportAgg.Sum);
        var t = Run(d);
        Assert.Equal(("کالا / ماه", "به تفکیک ماه"), (t.Columns[0].Title, t.ChildTitle));
        Assert.Equal(["پیچ", "مهره", "(خالی)"], t.Rows.Select(r => r["G1"])); // خالی همیشه آخر
        Assert.Equal([("1405/01", 100m), ("1405/02", 600m)], t.Rows[0].Children!.Select(c => ((string)c["G1"]!, (decimal)c[amount.Key]!)));

        d.Flat = true;
        t = Run(d);
        Assert.Equal(["G1", "G2", amount.Key], t.Columns.Select(c => c.Key));
        Assert.Equal(4, t.Rows.Count);
        Assert.Equal(("پیچ", "1405/02"), ((string)t.Rows[1]["G1"]!, (string)t.Rows[1]["G2"]!));

        // ماه‌ها در ستون: یک ستون عددی = عنوان ستون خود ماه است
        (d.Groups, d.Pivot) = ([new() { Field = "customer" }], new() { Field = "date", Unit = DateUnit.MonthOfYear });
        t = Run(d);
        Assert.Equal(["مشتری", "فروردین", "اردیبهشت", "(خالی)", "کل (مبلغ)"], t.Columns.Select(c => c.Title));
        Assert.Equal((400m, null, 400m), ((decimal)t.Totals!["P1_" + amount.Key]!, t.Rows[2]["P1_" + amount.Key], (decimal)t.Rows[0][amount.Key]!));

        d.AddColumn(null, ReportAgg.Count, "تعداد");
        t = Run(d);
        Assert.Equal(["فروردین", "فروردین", "اردیبهشت"], t.Columns.Skip(1).Take(3).Select(c => c.Group));

        // فقط چرخش، بی‌دسته: یک ردیف کل
        d.Groups = [];
        Assert.Equal("کل", Assert.Single(Run(d).Rows)["G1"]);
    }

    [Fact]
    public void Detail_list_sorts_sums_and_formats()
    {
        var d = new ReportDefinition { Dataset = "x" };
        var date = d.AddColumn(F("date"));
        var customer = d.AddColumn(F("customer"));
        var amount = d.AddColumn(F("amount"));
        var profit = d.AddColumn(null, set: c => (c.Title, c.Formula) = ("دو برابر", $"{amount.Key} * 2"));
        (d.SortBy, d.SortDesc) = (profit.Key, true);
        var t = Run(d);
        Assert.Equal(("1405/02/03", "احمدی", 400m, 800m), ((string)t.Rows[0][date.Key]!, (string)t.Rows[0][customer.Key]!, (decimal)t.Rows[0][amount.Key]!, (decimal)t.Rows[0][profit.Key]!));
        Assert.Equal(1000m, t.Totals![amount.Key]);
        (d.SortBy, d.SortDesc) = (date.Key, false);
        Assert.Equal(["1405/01/05", null], new[] { Run(d).Rows[0], Run(d).Rows[^1] }.Select(r => r[date.Key]));
    }

    [Fact]
    public void Errors_are_explained()
    {
        var d = new ReportDefinition { Dataset = "x" };
        Assert.Contains("ستونی ندارد", Assert.Single(d.Errors(Fields)));
        Assert.Contains("دیگر وجود ندارد", Assert.Single(d.Errors(null)));
        var a = d.AddColumn(F("amount"));
        d.Groups.Add(new() { Field = "gone" });
        d.AddColumn(null, set: c => (c.Title, c.Formula) = ("خراب", "C99 + 1"));
        d.AddFilter(F("customer"), f => f.Locked = true);
        d.AddFilter(F("amount"), f => f.Ask = false);
        var errors = string.Join("\n", d.Errors(Fields));
        foreach (var part in new[] { "دسته‌بندی «gone»", "باید جمع", "C99", "قفل است", "خالی است" }) Assert.Contains(part, errors);
        Assert.Contains("مقدار دارد و ستون نمی‌شود", Assert.Throws<DomainException>(() =>
        {
            var many = new ReportDefinition { Dataset = "x", Pivot = new() { Field = "item" } };
            many.AddColumn(null, ReportAgg.Count);
            ReportComposer.Compose(many, "", [], Fields, ["item"], Enumerable.Range(0, 40).Select(i => new object?[] { $"کالا {i}" }).ToList());
        }).Message);
        Assert.NotNull(a);
    }

    [Fact]
    public void Pasted_procedure_becomes_inputs_and_body()
    {
        const string text = """
            SET ANSI_NULLS ON
            GO
            -- گزارش فروش
            CREATE OR ALTER PROCEDURE [dbo].[SalesOf] (@from DATE, @customer INT = NULL, @min DECIMAL(18, 2) = 1000, @kind NVARCHAR(20) = N'فروش')
            WITH RECOMPILE
            AS
            BEGIN
                SELECT 1 AS a WHERE @min > 0;
            END
            GO
            """;
        var (body, inputs) = ProcedureText.Parse(text)!.Value;
        Assert.Equal([("from", FieldType.Date, true), ("customer", FieldType.Number, false), ("min", FieldType.Number, false), ("kind", FieldType.Text, false)], inputs.Select(i => (i.Name, i.Type, i.Required)));
        Assert.StartsWith("IF @min IS NULL SET @min = 1000;\nIF @kind IS NULL SET @kind = N'فروش';\nBEGIN", body);
        Assert.EndsWith("END", body);
        Assert.Null(ProcedureText.Parse("SELECT 1 AS a -- CREATE PROCEDURE x AS"));
        Assert.Equal(["from", "customer"], SqlInputs.Find("DECLARE @x INT = 1, @y DATE; SELECT @@ROWCOUNT, @x, @From, N'a@b' -- @no\n WHERE @from = @y AND @customer = 1").Select(n => n.ToLowerInvariant()));
        Assert.Equal([FieldType.Date, FieldType.Person, FieldType.Text, FieldType.Text], new[] { "from", "customer_id", "warehouse", "other" }.Select(n => SqlInputs.OfText(n).Type));
        Assert.Equal((FieldType.Person, FieldType.Text), (SqlInputs.Guess("Customer", FieldType.Number).Type, SqlInputs.Guess("Customer", FieldType.Text).Type));
    }
}

[Collection(SqlCollection.Name)]
public class ReportBuilderTests(SqlFixture db)
{
    private static readonly Dictionary<string, ReportAnswer> None = [];

    private Task<ReportRunDto> Preview(ReportDefinition d, Dictionary<string, ReportAnswer>? answers = null) => db.Run<ReportDesignService, ReportRunDto>(s => s.PreviewAsync("تست", d, answers ?? None, default));

    private static async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(SqlFixture.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = new SqlCommand(sql, connection);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Every_ready_source_runs_in_all_shapes()
    {
        if (!db.Enabled) return;
        foreach (var source in ReportDatasets.All)
        {
            Assert.Equal(source.Fields.Count, source.Fields.Select(f => f.Name).Distinct().Count());
            Assert.True(source.DateField is null || source.Fields.Any(f => f.Name == source.DateField && f.Type == FieldType.Date), source.Key);
            // ریز با همه ستون‌ها و همه شرط‌ها
            var detail = new ReportDefinition { Dataset = source.Key, Top = 50 };
            var answers = new Dictionary<string, ReportAnswer>();
            foreach (var f in source.Fields)
            {
                detail.AddColumn(f);
                var filter = detail.AddFilter(f);
                answers[filter.Key] = new ReportAnswer { Value = new() { Text = "الف", Number = 1, Date = new(2026, 1, 1), RefId = 1, Title = "الف" }, To = new() { Number = 2, Date = new(2026, 2, 1) }, Picks = ["الف", "ب"] };
                foreach (var op in Condition.OpsOf(f.Type)) detail.AddFilter(f, x => (x.Ask, x.Op, x.Value) = (false, op, new() { Text = "الف", Number = 1, Date = new(2026, 1, 1), RefId = 1 }));
            }
            await Preview(detail, answers);
            detail.Filters.Clear();
            await Preview(detail);
            // دسته‌بندی با هر فیلد و همه تجمیع‌های هر فیلد
            var summary = new ReportDefinition { Dataset = source.Key, Groups = { new() { Field = source.Fields[0].Name } } };
            foreach (var f in source.Fields) foreach (var agg in ReportDefinition.AggsOf(f.Type)) if (summary.Columns.Count < ReportDefinition.MaxColumns) summary.AddColumn(f, agg);
            await Preview(summary);
            // همان گزارش به شکل SELECT همان جواب را می‌دهد
            var small = new ReportDefinition { Dataset = source.Key, Groups = { new() { Field = source.Fields[0].Name } } };
            small.AddColumn(null, ReportAgg.Count);
            foreach (var f in source.Fields.Where(f => f.Type.IsNumeric()).Take(3)) small.AddColumn(f, ReportAgg.Sum);
            if (source.DateField is { } date) small.AddFilter(source.Fields.First(f => f.Name == date));
            var select = await db.Run<ReportDesignService, ReportDefinition>(s => s.ToSelectAsync(small, default));
            var (a, b) = (await Preview(small), await Preview(select));
            if (!b.More) Assert.Equal(a.Table!.Rows.Select(r => string.Join("|", r.Cells.OrderBy(c => c.Key).Select(c => c.Value is decimal n ? n.ToString("0.####") : c.Value))), b.Table!.Rows.Select(r => string.Join("|", r.Cells.OrderBy(c => c.Key).Select(c => c.Value is decimal n ? n.ToString("0.####") : c.Value))));
            foreach (var f in source.Fields.Where(f => f.Pick)) await db.Run<ReportRunService, List<string>>(s => s.OptionsAsync(null, source.Key, f.Name, default));
        }
        foreach (var t in ReportTemplates.All)
        {
            var d = t.Create();
            Assert.Empty(d.Errors(ReportDatasets.Find(t.Dataset)!.Fields));
            await Preview(d);
        }
        Assert.Contains("Request (Persian): فروش", await db.Run<AiAssistService, string>(async s => await s.ReportPromptAsync("فروش", new(), [], default)));
    }

    [Fact]
    public async Task Select_with_inputs_grouping_and_limits()
    {
        if (!db.Enabled) return;
        var d = new ReportDefinition
        {
            Source = ReportSource.Sql, Sql = "DECLARE @k INT = 3; SELECT v.n AS [شماره], v.n % @k AS mod3, v.n * @factor AS [مبلغ] FROM (VALUES (1),(2),(3),(4),(5)) v(n) WHERE @min IS NULL OR v.n >= @min",
            Inputs = [new() { Name = "factor", Title = "ضریب", Type = FieldType.Number, Required = true }, new() { Name = "min", Title = "از", Type = FieldType.Number }],
        };
        var answers = new Dictionary<string, ReportAnswer> { ["factor"] = new() { Value = new() { Number = 10 } } };
        Assert.Contains("ضریب", (await Assert.ThrowsAsync<DomainException>(() => Preview(d))).Message);
        var first = await Preview(d, answers);
        Assert.Null(first.Table); // هنوز ستونی چیده نشده، ولی ستون‌های خروجی پیدا شد
        Assert.Equal(["شماره", "mod3", "مبلغ"], first.Outputs.Select(o => o.Name));
        d.Outputs = first.Outputs;
        d.Groups.Add(new() { Field = "mod3" });
        var sum = d.AddColumn(d.FieldsOf(null)[2], ReportAgg.Sum);
        var run = await Preview(d, answers);
        Assert.Equal([30m, 50m, 70m], run.Table!.Rows.Select(r => r[sum.Key]));
        answers["min"] = new() { Value = new() { Number = 4 } };
        Assert.Equal([40m, 50m], (await Preview(d, answers)).Table!.Rows.Select(r => r[sum.Key]));

        // نوشتن و دیدن چیزهای بسته ممکن نیست؛ خطای SQL به زبان کاربر
        foreach (var bad in new[] { "UPDATE base.Banks SET Title = N'هک'; SELECT 1 AS a", "SELECT * FROM frm.Connections", "SELEC 1" })
            await Assert.ThrowsAsync<DomainException>(() => Preview(new ReportDefinition { Source = ReportSource.Sql, Sql = bad }));
        // سقف ردیف گفته می‌شود، نه بی‌صدا
        var big = await Preview(new ReportDefinition { Source = ReportSource.Sql, Sql = "SELECT TOP (30000) a.object_id AS id FROM sys.all_columns a CROSS JOIN (VALUES (1),(2),(3),(4),(5)) b(x)" });
        Assert.Equal((true, ReportEngine.MaxRows), (big.More, big.RowCount));
    }

    [Fact]
    public async Task Procedures_of_rep_run_and_change_nothing()
    {
        if (!db.Enabled) return;
        await ExecuteAsync("CREATE OR ALTER PROCEDURE rep.TestBanks @like NVARCHAR(50) = N'ب', @from DATE, @active BIT = 1 AS BEGIN SET NOCOUNT ON; UPDATE base.Banks SET Title = Title + N' تغییر'; CREATE TABLE #t (Title NVARCHAR(100)); INSERT #t SELECT Title FROM base.Banks WHERE CHARINDEX(@like, Title) > 0; SELECT Title AS [بانک], @from AS [تاریخ], @active AS [فعال] FROM #t; END");
        await ExecuteAsync("CREATE OR ALTER PROCEDURE dbo.TestOutside AS SELECT 1 AS a");
        try
        {
            var list = await db.Run<ReportDesignService, List<ProcedureInfo>>(s => s.ProceduresAsync(default));
            var info = list.Single(p => p.Name == "TestBanks");
            Assert.Equal([("like", FieldType.Text), ("from", FieldType.Date), ("active", FieldType.YesNo)], info.Inputs.Select(i => (i.Name, i.Type)));
            Assert.DoesNotContain(list, p => p.Name == "TestOutside");

            var d = new ReportDefinition { Source = ReportSource.Procedure, Procedure = "TestBanks", Inputs = info.Inputs.Select(i => new ReportInput { Name = i.Name, Title = i.Name, Type = i.Type }).ToList() };
            var run = await Preview(d); // ورودی‌های خالی: پیش‌فرض روال، و NULL برای آن که پیش‌فرض ندارد
            Assert.True(run.RowCount > 0);
            d.Outputs = run.Outputs;
            var bank = d.AddColumn(d.FieldsOf(null)[0]);
            run = await Preview(d, new() { ["like"] = new() { Value = new() { Text = "ملت" } }, ["from"] = new() { Value = new() { Date = new(2026, 3, 21) } } });
            Assert.All(run.Table!.Rows, r => Assert.Contains("ملت", (string)r[bank.Key]!));
            // UPDATE روال برگردانده شده است
            var banks = await db.Run<IQueryRunner, QueryResult>(r => r.RunAsync("SELECT Title AS t FROM base.Banks WHERE Title LIKE N'%تغییر%'", [], new Dictionary<string, FieldValue>(), 10, default));
            Assert.Empty(banks.Rows);
            await Assert.ThrowsAsync<DomainException>(() => Preview(new ReportDefinition { Source = ReportSource.Procedure, Procedure = "TestOutside" }));
        }
        finally { await ExecuteAsync("DROP PROCEDURE rep.TestBanks; DROP PROCEDURE dbo.TestOutside"); }
    }

    [Fact]
    public async Task Company_form_is_a_source_and_locked_filters_hold()
    {
        if (!db.Enabled) return;
        var form = FormTemplates.Build("purchase");
        var id = await db.Run<FormDesignService, int>(s => s.CreateAsync("درخواست خرید گزارشی", null, "purchase", null, default));
        await db.Run<FormDesignService, int>(s => s.PublishAsync(id, default));
        var code = (await db.Run<FormDesignService, FormDesignDto>(s => s.GetAsync(id, default))).Code;
        var sources = (await db.Run<ReportDesignService, List<DatasetInfoDto>>(s => s.DatasetsAsync(default))).Where(d => d.Key.StartsWith($"form:{code}")).ToList();
        Assert.Equal(1 + form.Fields.Count(f => f.IsTable), sources.Count);
        foreach (var source in sources)
        {
            var d = new ReportDefinition { Dataset = source.Key };
            foreach (var f in source.Fields) d.AddColumn(f);
            await Preview(d);
            d.Groups.Add(new() { Field = "process_status" });
            d.Columns.Clear();
            d.AddColumn(null, ReportAgg.Count);
            await Preview(d);
        }

        // گزارش با شرط قفل‌شده «خود کاربر»: جواب کاربر نادیده گرفته می‌شود
        var employee = new ReportDefinition { Dataset = "employees" };
        employee.AddColumn(ReportDatasets.Find("employees")!.Fields[0]);
        var own = employee.AddFilter(ReportDatasets.Find("employees")!.Fields[0], f => (f.Locked, f.Default) = (true, ReportDefaults.Me));
        var report = await db.Run<ReportDesignService, int>(s => s.SaveAsync(null, new("پرونده خودم", "کارکنان", null, employee, true), default));
        var saved = await db.Run<ReportDesignService, ReportDesignDto>(s => s.GetAsync(report, default));
        Assert.Equal((true, 1), (saved.IsActive, saved.Definition.Columns.Count));
        using (TestAccess.As(new Restricted(987654, FormPermission.OfReport(saved.Code))))
        {
            Assert.Contains(await db.Run<ReportRunService, List<MenuReportDto>>(s => s.MenuAsync(default)), r => r.Code == saved.Code && r.MenuGroup == "کارکنان");
            var view = await db.Run<ReportRunService, ReportViewDto>(s => s.GetAsync(saved.Code, default));
            Assert.True(view.Prompts.Single().Locked);
            Assert.False(view.CanEdit);
            var error = await Assert.ThrowsAsync<DomainException>(() => db.Run<ReportRunService, ReportRunDto>(s => s.RunAsync(saved.Code, new() { [own.Key] = new() { Value = new() { RefId = 1, Title = "دیگری" } } }, default)));
            Assert.Contains("به پرونده پرسنلی وصل نیست", error.Message);
            await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<ReportDesignService, ReportDesignDto>(s => s.GetAsync(report, default)));
        }
        // بی‌مجوز گزارش، بی‌مجوز منبع و بی‌مجوز SELECT
        using (TestAccess.As(new Restricted(987654, "sls.report.view"))) await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<ReportRunService, ReportViewDto>(s => s.GetAsync(saved.Code, default)));
        using (TestAccess.As(new Restricted(987654, FormsPermissions.Report, "sls.report.view")))
        {
            Assert.All(await db.Run<ReportDesignService, List<DatasetInfoDto>>(s => s.DatasetsAsync(default)), d => Assert.Equal("sales", d.Key));
            await Assert.ThrowsAsync<ForbiddenException>(() => Preview(employee));
            await Assert.ThrowsAsync<ForbiddenException>(() => Preview(new ReportDefinition { Source = ReportSource.Sql, Sql = "SELECT 1 AS a" }));
            await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<ReportDesignService, int>(s => s.SaveAsync(report, new("دزدیدن", null, null, ReportTemplates.All[0].Create(), false), default)));
        }
        Assert.Contains(await db.Run<ReportRunService, List<PermissionDef>>(s => s.PermissionsAsync(default)), p => p.Key == $"rr.{saved.Code}.view");
        await Assert.ThrowsAsync<DomainException>(() => db.Run<ReportDesignService, int>(s => s.SaveAsync(null, new("پرونده خودم", null, null, employee, false), default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<ReportDesignService, int>(s => s.SaveAsync(null, new("ناتمام", null, null, new ReportDefinition { Dataset = "sales" }, true), default)));
        await db.Run<ReportDesignService>(s => s.DeleteAsync(report, default));
        Assert.True(FormPermission.IsKey("rr.r1234.view") && !FormPermission.IsKey("rr.r1234.edit"));
    }
}
