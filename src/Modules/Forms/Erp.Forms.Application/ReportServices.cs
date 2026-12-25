using Erp.Forms.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Forms.Application;

/// <summary>روالی که مشاور شرکت در schema rep ساخته است.</summary>
public sealed record ProcedureInfo(string Name, List<QueryField> Inputs);

/// <summary>منبع آماده برای انتخاب در گزارش‌ساز.</summary>
public sealed record DatasetInfoDto(string Key, string Title, string Group, string Description, List<ReportSourceField> Fields, string? DateField);

public sealed record ReportListItemDto(int Id, string Code, string Title, string? MenuGroup, string? Description, bool IsActive, ReportSource Source, string SourceTitle, bool CanEdit);

/// <param name="Errors">ایرادهای طرح با منبع امروز.</param>
public sealed record ReportDesignDto(int Id, string Code, string Title, string? MenuGroup, string? Description, bool IsActive, ReportDefinition Definition, List<ReportSourceField>? Fields, List<string> Errors);

public sealed record SaveReportRequest(string Title, string? MenuGroup, string? Description, ReportDefinition Definition, bool IsActive);

public sealed record MenuReportDto(string Code, string Title, string? MenuGroup);

/// <summary>آنچه صفحه اجرای گزارش لازم دارد.</summary>
public sealed record ReportViewDto(int Id, string Code, string Title, string? Description, List<ReportPrompt> Prompts, Dictionary<string, ReportAnswer> Defaults, bool CanEdit);

/// <param name="Table">null = نتیجه به شکل جدول آماده نشد (فقط در آزمایش SELECT و روال).</param>
/// <param name="More">ردیف‌های بیشتری بود که خوانده نشد.</param>
public sealed record ReportRunDto(ReportTable? Table, bool More, int RowCount, List<QueryField> Outputs);

/// <summary>منبع‌های آماده و خواندن و ساختن گزارش؛ مشترک بین طراحی و اجرا.</summary>
public class ReportEngine(IFormsDbContext db, IQueryRunner runner, IAccessControl access, ICurrentUser user, TimeProvider clock)
{
    /// <summary>سقف ردیف گزارش ریز و نتیجه SELECT و روال.</summary>
    public const int MaxRows = 20_000;
    /// <summary>سقف دسته‌هایی که از گزارش دسته‌بندی‌شده خوانده می‌شود.</summary>
    public const int MaxGroups = 100_000;

    public DateOnly Today => DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));

    public async Task<ReportDataset?> DatasetAsync(string? key, CancellationToken ct)
    {
        if (key?.StartsWith(ReportDatasets.FormPrefix, StringComparison.Ordinal) != true) return ReportDatasets.Find(key);
        var code = key.Split(':')[1];
        var form = await db.Forms.AsNoTracking().Include(f => f.Versions).FirstOrDefaultAsync(f => f.Code == code && f.CurrentVersion != null, ct);
        return form is null ? null : ReportDatasets.OfForm(form.Code, form.Title, FormDefinition.Parse(form.Published!.DefinitionJson)).FirstOrDefault(d => d.Key == key);
    }

    /// <summary>منبع‌هایی که سازنده گزارش مجوز دیدن داده‌شان را دارد.</summary>
    public async Task<List<DatasetInfoDto>> DatasetsAsync(CancellationToken ct)
    {
        var forms = await db.Forms.AsNoTracking().Include(f => f.Versions).Where(f => f.CurrentVersion != null).OrderBy(f => f.Title).ToListAsync(ct);
        return ReportDatasets.All.Concat(forms.SelectMany(f => ReportDatasets.OfForm(f.Code, f.Title, FormDefinition.Parse(f.Published!.DefinitionJson)))).Where(d => d.IsOpen(access))
            .Select(d => new DatasetInfoDto(d.Key, d.Title, d.Group, d.Description, [.. d.Fields], d.DateField)).ToList();
    }

    /// <summary>مقدارهای اولیه پرسش‌ها با تاریخ و کارمند امروز.</summary>
    public async Task<Dictionary<string, ReportAnswer>> DefaultsAsync(IEnumerable<ReportPrompt> prompts, CancellationToken ct)
    {
        var result = new Dictionary<string, ReportAnswer>();
        foreach (var p in prompts)
        {
            var a = result[p.Key] = new ReportAnswer();
            if (ReportDefaults.Resolve(p.Default, Today) is { } range && p.Type == FieldType.Date) (a.Value.Date, a.To.Date) = (range.From, p.Kind == PromptKind.Range ? range.To : null);
            else if (p.Default == ReportDefaults.User && p.Type.IsNumeric()) a.Value.Number = user.UserId;
            else if (p.Default == ReportDefaults.Me && p.Type is FieldType.Employee or FieldType.Person)
            {
                var userId = user.UserId;
                if (await db.UserEmployees.FirstOrDefaultAsync(e => e.UserId == userId, ct) is not { } me) continue;
                (a.Value.RefId, a.Value.Title) = (p.Type == FieldType.Employee ? me.EmployeeId : await db.PersonOfEmployeeAsync(me.EmployeeId, ct), me.Name);
            }
        }
        return result;
    }

    /// <summary>خواندن داده و ساختن جدول. پاسخ پرسش قفل‌شده نادیده گرفته و مقدار اولیه جایش می‌نشیند.</summary>
    /// <param name="preview">آزمایش طراحی: ایراد طرح جلوی دیدن ستون‌های SELECT و روال را نمی‌گیرد.</param>
    public async Task<ReportRunDto> RunAsync(string title, ReportDefinition def, IReadOnlyDictionary<string, ReportAnswer> answers, bool preview, CancellationToken ct)
    {
        var source = def.Source == ReportSource.Dataset ? await DatasetAsync(def.Dataset, ct) : null;
        if (def.SourceErrors(source?.Fields) is [var problem, ..]) throw new DomainException(problem);
        var fields = def.FieldsOf(source?.Fields);
        var prompts = def.Prompts(fields);
        var final = await FinalAnswersAsync(prompts, answers, ct);
        var subtitle = Subtitle(def, prompts, final);

        if (source is not null)
        {
            Demand(def.Errors(source.Fields));
            var sql = new ReportSql(def, source, final, Today);
            if (def.IsSummary)
            {
                var grouped = await runner.RunReportAsync(sql.Grouped(), false, sql.Inputs, sql.Values, MaxGroups, ct);
                if (grouped.More) throw new DomainException($"این گزارش بیش از {MaxGroups:#,0} دسته جدا دارد؛ بازه را کوچک‌تر یا دسته‌بندی را کلی‌تر کنید.");
                return new ReportRunDto(ReportComposer.Summary(def, title, subtitle, source.Fields, sql.Facts(grouped)), false, grouped.Rows.Count, []);
            }
            var detail = await runner.RunReportAsync(sql.Detail(), false, sql.Inputs, sql.Values, MaxRows, ct);
            return new ReportRunDto(ReportComposer.Compose(def, title, subtitle, fields, detail.Columns.Select(c => c.Name).ToList(), detail.Rows), detail.More, detail.Rows.Count, []);
        }

        var procedure = def.Source == ReportSource.Procedure;
        var text = procedure ? def.Procedure! : def.Sql!;
        if (procedure && (await runner.ProceduresAsync(ct)).All(p => !p.Name.Equals(text, StringComparison.OrdinalIgnoreCase))) throw new DomainException($"روال «{text}» در schema rep نیست.");
        var result = await runner.RunReportAsync(text, procedure, def.Inputs.Select(i => i.ToField()).ToList(), final.ToDictionary(a => a.Key, a => a.Value.Value, StringComparer.OrdinalIgnoreCase), MaxRows, ct);
        // ستون تازه خروجی به طرح اضافه و ستون رفته برداشته می‌شود؛ عنوان و نوعی که طراح داده می‌ماند
        var outputs = result.Columns.Select(c => def.Outputs.FirstOrDefault(o => o.Name.Equals(c.Name, StringComparison.OrdinalIgnoreCase)) is { } o ? new QueryField { Name = c.Name, Title = o.Title, Type = o.Type, TitleColumn = o.TitleColumn } : c).ToList();
        if (preview)
        {
            def = def.Clone();
            def.Outputs = outputs;
            if (def.Errors(null).Count > 0) return new ReportRunDto(null, result.More, result.Rows.Count, outputs);
        }
        else Demand(def.Errors(null));
        return new ReportRunDto(ReportComposer.Compose(def, title, subtitle, def.FieldsOf(null), result.Columns.Select(c => c.Name).ToList(), result.Rows), result.More, result.Rows.Count, outputs);
    }

    private static void Demand(List<string> errors)
    {
        if (errors.Count > 0) throw new DomainException(string.Join("\n", errors));
    }

    private async Task<Dictionary<string, ReportAnswer>> FinalAnswersAsync(List<ReportPrompt> prompts, IReadOnlyDictionary<string, ReportAnswer> answers, CancellationToken ct)
    {
        var defaults = prompts.Any(p => p.Locked) ? await DefaultsAsync(prompts.Where(p => p.Locked), ct) : [];
        var final = new Dictionary<string, ReportAnswer>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in prompts)
        {
            var a = final[p.Key] = p.Locked ? defaults[p.Key] : answers.GetValueOrDefault(p.Key) ?? new ReportAnswer();
            if (!a.IsEmpty(p)) continue;
            if (p.Locked) throw new DomainException(p.Default == ReportDefaults.Me ? $"این گزارش فقط اطلاعات خود شما را نشان می‌دهد («{p.Title}»)، ولی کاربر شما به پرونده پرسنلی وصل نیست." : $"مقدار قفل‌شده «{p.Title}» پیدا نشد.");
            if (p.Required) throw new DomainException($"اول «{p.Title}» را پر کنید.");
        }
        return final;
    }

    private static List<string> Subtitle(ReportDefinition def, List<ReportPrompt> prompts, Dictionary<string, ReportAnswer> answers)
    {
        var parts = new List<string>();
        foreach (var p in prompts)
        {
            var a = answers[p.Key];
            if (a.IsEmpty(p)) continue;
            string? Text(FieldValue v) => v.IsEmpty(p.Type) ? null : FormText.Show(p.Type, v);
            parts.Add(p.Kind switch
            {
                PromptKind.Pick => $"{p.Title}: {string.Join("، ", a.Picks)}",
                PromptKind.Range => $"{p.Title}: {(Text(a.Value) is { } from ? $"از {from}" : "")}{(Text(a.To) is { } to ? $" تا {to}" : "")}",
                _ => $"{p.Title}: {(p.Type == FieldType.YesNo ? a.Value.Number == 1 ? "بله" : "خیر" : Text(a.Value))}",
            });
        }
        var list = new List<string>();
        if (parts.Count > 0) list.Add(string.Join(" - ", parts));
        if (def.Note is not null) list.Add(def.Note);
        return list;
    }
}

/// <summary>طراحی گزارش‌های شرکت.</summary>
public class ReportDesignService(IFormsDbContext db, ReportEngine engine, IQueryRunner runner, IAccessControl access, ICurrentUser user, TimeProvider clock)
{
    public async Task<List<ReportListItemDto>> ListAsync(CancellationToken ct)
    {
        access.Demand(FormsPermissions.Report);
        var titles = (await engine.DatasetsAsync(ct)).ToDictionary(d => d.Key, d => d.Title);
        return (await db.Reports.AsNoTracking().OrderBy(r => r.Title).ToListAsync(ct)).Select(r =>
        {
            var d = r.Definition;
            return new ReportListItemDto(r.Id, r.Code, r.Title, r.MenuGroup, r.Description, r.IsActive, d.Source,
                d.Source switch { ReportSource.Sql => "SELECT", ReportSource.Procedure => $"روال {d.Procedure}", _ => d.Dataset is null ? "هنوز انتخاب نشده" : titles.GetValueOrDefault(d.Dataset, "منبعی که مجوزش را ندارید") },
                d.Source == ReportSource.Dataset ? d.Dataset is null || titles.ContainsKey(d.Dataset) : access.Has(FormsPermissions.Query));
        }).ToList();
    }

    public Task<List<DatasetInfoDto>> DatasetsAsync(CancellationToken ct)
    {
        access.Demand(FormsPermissions.Report);
        return engine.DatasetsAsync(ct);
    }

    public Task<List<ProcedureInfo>> ProceduresAsync(CancellationToken ct)
    {
        access.Demand(FormsPermissions.Query);
        return runner.ProceduresAsync(ct);
    }

    public async Task<ReportDesignDto> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Report);
        var r = await db.Reports.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("گزارش پیدا نشد.");
        var def = r.Definition;
        await DemandSourceAsync(def, ct);
        var source = await engine.DatasetAsync(def.Dataset, ct);
        return new ReportDesignDto(r.Id, r.Code, r.Title, r.MenuGroup, r.Description, r.IsActive, def, source?.Fields.ToList(), def.Errors(source?.Fields));
    }

    /// <summary>سازنده باید خودش مجوز دیدن داده منبع را داشته باشد؛ SELECT و روال همه داده شرکت را می‌بینند.</summary>
    private async Task DemandSourceAsync(ReportDefinition def, CancellationToken ct)
    {
        if (def.Source != ReportSource.Dataset) { access.Demand(FormsPermissions.Query); return; }
        if (await engine.DatasetAsync(def.Dataset, ct) is { } d && !d.IsOpen(access)) throw new ForbiddenException($"برای ساختن گزارش از «{d.Title}» خودتان باید مجوز دیدن همین اطلاعات را داشته باشید.");
    }

    public async Task<int> SaveAsync(int? id, SaveReportRequest r, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Report);
        await DemandSourceAsync(r.Definition, ct);
        CustomReport report;
        if (id is int existing)
        {
            report = await db.Reports.FirstOrDefaultAsync(x => x.Id == existing, ct) ?? throw new NotFoundException("گزارش پیدا نشد.");
            await DemandSourceAsync(report.Definition, ct); // کسی که داده منبع فعلی را نباید ببیند، گزارش را هم عوض نمی‌کند
        }
        else
        {
            string code;
            do code = "r" + Convert.ToHexStringLower(Guid.NewGuid().ToByteArray())[..8];
            while (await db.Reports.AnyAsync(x => x.Code == code, ct));
            db.Add(report = new CustomReport(code, user.UserId, clock.GetUtcNow().UtcDateTime));
        }
        report.Update(r.Title, r.MenuGroup, r.Description, r.Definition, r.IsActive);
        if (await db.Reports.AnyAsync(x => x.Id != report.Id && x.Title == report.Title, ct)) throw new DomainException($"گزارش «{report.Title}» قبلاً ساخته شده است.");
        if (r.IsActive && r.Definition.Errors((await engine.DatasetAsync(r.Definition.Dataset, ct))?.Fields) is { Count: > 0 } errors) throw new DomainException($"گزارش هنوز آماده کاربران نیست:\n{string.Join("\n", errors)}");
        await db.SaveChangesAsync(ct);
        return report.Id;
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Report);
        var report = await db.Reports.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("گزارش پیدا نشد.");
        await DemandSourceAsync(report.Definition, ct);
        db.Remove(report);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>اجرای آزمایشی طرح ذخیره‌نشده.</summary>
    public async Task<ReportRunDto> PreviewAsync(string title, ReportDefinition def, Dictionary<string, ReportAnswer> answers, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Report);
        await DemandSourceAsync(def, ct);
        return await engine.RunAsync(string.IsNullOrWhiteSpace(title) ? "گزارش آزمایشی" : title, def, answers, true, ct);
    }

    /// <summary>پرسش‌های طرح ذخیره‌نشده با مقدار اولیه، برای آزمایش.</summary>
    public async Task<ReportViewDto> PromptsAsync(ReportDefinition def, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Report);
        var prompts = def.Prompts(def.FieldsOf((await engine.DatasetAsync(def.Dataset, ct))?.Fields));
        return new ReportViewDto(0, "", "", null, prompts, await engine.DefaultsAsync(prompts, ct), true);
    }

    /// <summary>تبدیل گزارش ویزارد به SELECT برای ادامه دستی.</summary>
    public async Task<ReportDefinition> ToSelectAsync(ReportDefinition def, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Query);
        await DemandSourceAsync(def, ct);
        var source = await engine.DatasetAsync(def.Dataset, ct) ?? throw new DomainException("منبع گزارش انتخاب نشده است.");
        if (def.Errors(source.Fields) is [var e, ..]) throw new DomainException(e);
        return ReportSql.ToSelect(def, source);
    }

    /// <summary>گزارش‌های آماده برای شروع؛ آن‌هایی که منبعشان برای این کاربر باز است.</summary>
    public List<ReportTemplate> Templates()
    {
        access.Demand(FormsPermissions.Report);
        return ReportTemplates.All.Where(t => ReportDatasets.Find(t.Dataset)!.IsOpen(access)).ToList();
    }
}

/// <summary>دیدن و اجرای گزارش‌های شرکت؛ مجوز هر گزارش جداست (rr.کد.view).</summary>
public class ReportRunService(IFormsDbContext db, ReportEngine engine, IQueryRunner runner, IAccessControl access, ICurrentUser user)
{
    private bool CanSee(CustomReport r) => access.Has(FormPermission.OfReport(r.Code)) || r.CreatedBy == user.UserId && access.Has(FormsPermissions.Report);

    public async Task<List<MenuReportDto>> MenuAsync(CancellationToken ct) =>
        (await db.Reports.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.Title).ToListAsync(ct)).Where(CanSee).Select(r => new MenuReportDto(r.Code, r.Title, r.MenuGroup)).ToList();

    /// <summary>مجوز هر گزارش برای صفحه نقش‌ها.</summary>
    public async Task<List<PermissionDef>> PermissionsAsync(CancellationToken ct) =>
        (await db.Reports.AsNoTracking().OrderBy(r => r.Title).Select(r => new { r.Code, r.Title }).ToListAsync(ct)).Select(r => new PermissionDef(FormPermission.OfReport(r.Code), "گزارش‌های شرکت", r.Title, "مشاهده")).ToList();

    private async Task<CustomReport> LoadAsync(string code, CancellationToken ct)
    {
        var r = await db.Reports.AsNoTracking().FirstOrDefaultAsync(x => x.Code == code, ct) ?? throw new NotFoundException("این گزارش وجود ندارد یا حذف شده است.");
        if (!CanSee(r)) throw new ForbiddenException($"شما مجوز دیدن گزارش «{r.Title}» را ندارید.");
        if (!r.IsActive && !access.Has(FormsPermissions.Report)) throw new DomainException($"گزارش «{r.Title}» فعلاً بسته است.");
        return r;
    }

    public async Task<ReportViewDto> GetAsync(string code, CancellationToken ct)
    {
        var r = await LoadAsync(code, ct);
        var def = r.Definition;
        var prompts = def.Prompts(def.FieldsOf((await engine.DatasetAsync(def.Dataset, ct))?.Fields));
        return new ReportViewDto(r.Id, r.Code, r.Title, r.Description, prompts, await engine.DefaultsAsync(prompts, ct), access.Has(FormsPermissions.Report));
    }

    public async Task<ReportRunDto> RunAsync(string code, Dictionary<string, ReportAnswer> answers, CancellationToken ct)
    {
        var r = await LoadAsync(code, ct);
        return await engine.RunAsync(r.Title, r.Definition, answers, false, ct);
    }

    /// <summary>گزینه‌های یک فیلد انتخابی (انبار، نوع، ...) از خود داده؛ در طراحی با کلید منبع و در اجرا با کد گزارش.</summary>
    public async Task<List<string>> OptionsAsync(string? reportCode, string? dataset, string field, CancellationToken ct)
    {
        if (reportCode is not null)
        {
            var def = (await LoadAsync(reportCode, ct)).Definition;
            dataset = def.Dataset;
            if (def.Filters.All(f => f.Field != field)) return []; // فقط فیلدهایی که گزارش خودش می‌پرسد
        }
        else access.Demand(FormsPermissions.Report);
        if (await engine.DatasetAsync(dataset, ct) is not { } source || source.Fields.FirstOrDefault(f => f.Name == field && f.Pick) is not { } f) return [];
        if (reportCode is null && !source.IsOpen(access)) return [];
        var result = await runner.RunReportAsync($"SELECT DISTINCT TOP (300) d.[{f.Name}] AS v FROM (\n{source.Sql}\n) d WHERE d.[{f.Name}] <> N'' ORDER BY 1", false, [], new Dictionary<string, FieldValue>(), 300, ct);
        return result.Rows.Select(r => r[0]!.ToString()!).ToList();
    }
}

/// <summary>گزارش آماده برای شروع.</summary>
public sealed record ReportTemplate(string Key, string Title, string Description, string Dataset, Action<ReportDefinition, Func<string, ReportSourceField>> Build)
{
    public ReportDefinition Create()
    {
        var source = ReportDatasets.Find(Dataset)!;
        var def = new ReportDefinition { Dataset = Dataset };
        Build(def, name => source.Fields.First(f => f.Name == name));
        return def;
    }
}

public static class ReportTemplates
{
    private static ReportGroup By(string field, DateUnit unit = DateUnit.Day, string? title = null) => new() { Field = field, Unit = unit, Title = title };

    private static void Period(ReportDefinition d, ReportSourceField date, string range = "year") => d.AddFilter(date, f => f.Default = range);

    public static readonly IReadOnlyList<ReportTemplate> All =
    [
        new("sales-month", "فروش ماهانه با نمودار", "هر ماه: فروش خالص، سود و درصد سود، با نمودار.", "sales", (d, f) =>
        {
            d.Groups.Add(By("date", DateUnit.Month, "ماه"));
            var amount = d.AddColumn(f("amount"), ReportAgg.Sum, "فروش خالص");
            var profit = d.AddColumn(f("profit"), ReportAgg.Sum, "سود ناخالص");
            d.AddColumn(null, set: c => (c.Title, c.Formula, c.Kind) = ("درصد سود", $"{profit.Key} / {amount.Key} * 100", ReportColumnKind.Percent));
            d.Chart = [amount.Key, profit.Key];
            Period(d, f("date"));
            d.AddFilter(f("customer"));
        }),
        new("sales-pivot", "فروش مشتری در ماه‌ها", "مشتری‌ها در ردیف، ماه‌ها در ستون.", "sales", (d, f) =>
        {
            d.Groups.Add(By("customer"));
            d.Pivot = By("date", DateUnit.Month, "ماه");
            var amount = d.AddColumn(f("amount"), ReportAgg.Sum, "فروش خالص");
            (d.SortBy, d.SortDesc, d.Landscape) = (amount.Key, true, true);
            Period(d, f("date"));
            d.AddFilter(f("item_group"));
        }),
        new("top-items", "پرفروش‌ترین کالاها", "۲۰ کالای اول با سهم هر کدام از کل فروش.", "sales", (d, f) =>
        {
            d.Groups.Add(By("item"));
            d.AddColumn(f("quantity"), ReportAgg.Sum, "مقدار");
            var amount = d.AddColumn(f("amount"), ReportAgg.Sum, "فروش خالص");
            d.AddColumn(f("amount"), ReportAgg.Share, "درصد از کل");
            d.AddColumn(f("customer"), ReportAgg.CountDistinct, "تعداد مشتری");
            (d.SortBy, d.SortDesc, d.Top) = (amount.Key, true, 20);
            Period(d, f("date"));
        }),
        new("purchases-supplier", "خرید از هر فروشنده", "فروشنده و زیرش کالاها: مقدار، مبلغ و آخرین خرید.", "purchases", (d, f) =>
        {
            d.Groups.AddRange([By("supplier"), By("item")]);
            d.AddColumn(f("quantity"), ReportAgg.Sum, "مقدار");
            d.AddColumn(f("amount"), ReportAgg.Sum, "مبلغ خالص");
            d.AddColumn(f("price"), ReportAgg.Average, "میانگین فی");
            d.AddColumn(f("date"), ReportAgg.Max, "آخرین خرید");
            Period(d, f("date"));
        }),
        new("cost-center", "هزینه مراکز در ماه‌ها", "از گردش حساب‌ها: هر مرکز هزینه در هر ماه.", "ledger", (d, f) =>
        {
            d.Groups.Add(By("center"));
            d.Pivot = By("date", DateUnit.Month, "ماه");
            d.AddColumn(f("balance"), ReportAgg.Sum, "هزینه");
            d.Landscape = true;
            d.AddFilter(f("center"), x => (x.Ask, x.Op) = (false, ConditionOp.NotEmpty));
            Period(d, f("date"));
        }),
        new("overdue", "فاکتورهای سررسید گذشته", "ریز فاکتورهای باز فروش با روزهای گذشته از سررسید.", "open_invoices", (d, f) =>
        {
            foreach (var name in new[] { "doc_no", "date", "due", "person", "total", "remaining" }) d.AddColumn(f(name));
            var days = d.AddColumn(f("overdue_days"), title: "روز گذشته");
            (d.SortBy, d.SortDesc) = (days.Key, true);
            d.AddFilter(f("overdue_days"), x => (x.Ask, x.Op, x.Value) = (false, ConditionOp.Greater, new FieldValue { Number = 0 }));
            d.AddFilter(f("kind"), x => (x.Ask, x.Values) = (false, ["فروش"]));
            d.AddFilter(f("person"));
        }),
        new("stock-move", "گردش کالا در انبارها", "هر انبار و زیرش کالاها: ورود، خروج و خالص بازه.", "stock", (d, f) =>
        {
            d.Groups.AddRange([By("warehouse"), By("item")]);
            d.AddColumn(f("quantity_in"), ReportAgg.Sum);
            d.AddColumn(f("quantity_out"), ReportAgg.Sum);
            d.AddColumn(f("quantity"), ReportAgg.Sum, "خالص");
            Period(d, f("date"), "month");
            d.AddFilter(f("warehouse"));
            d.AddFilter(f("item"));
        }),
        new("production-month", "تولید ماهانه محصولات", "محصول‌ها در ردیف، ماه‌ها در ستون.", "production", (d, f) =>
        {
            d.Groups.Add(By("item", title: "محصول"));
            d.Pivot = By("date", DateUnit.Month, "ماه");
            d.AddColumn(f("quantity"), ReportAgg.Sum, "مقدار تولید");
            d.Landscape = true;
            Period(d, f("date"));
        }),
        new("payroll-items", "حقوق کارکنان به تفکیک اقلام", "هر کارمند یک ردیف و هر قلم فیش یک ستون.", "payroll", (d, f) =>
        {
            d.Groups.Add(By("employee"));
            d.Pivot = By("pay_item");
            d.AddColumn(f("amount"), ReportAgg.Sum, "مبلغ");
            d.Landscape = true;
            Period(d, f("month"), "last-month");
            d.AddFilter(f("item_kind"), x => x.Title = "نوع قلم");
        }),
        new("process-speed", "سرعت تأیید در فرایندها", "هر مرحله و زیرش انجام‌دهنده‌ها: تعداد، میانگین ساعت و دیرکرد.", "process_tasks", (d, f) =>
        {
            d.Groups.AddRange([By("step"), By("done_by")]);
            d.AddColumn(null, ReportAgg.Count, "تعداد کار");
            d.AddColumn(f("hours"), ReportAgg.Average, "میانگین ساعت");
            d.AddColumn(f("late"), ReportAgg.Sum, "دیرتر از مهلت");
            d.AddFilter(f("status"), x => (x.Ask, x.Values) = (false, ["انجام‌شده"]));
            Period(d, f("date"), "season");
        }),
    ];
}
