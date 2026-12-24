using System.Text.Json;
using System.Text.RegularExpressions;
using Erp.Accounting.Contracts;
using Erp.Forms.Domain;
using Erp.Personnel.Contracts;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Forms.Application;

public sealed record ActionMessage(MessageLevel Level, string Text);

/// <summary>نتیجه اجرای چند کار برای صفحه: مقدارهای تازه، پیام‌ها و صفحه‌ای که باید باز شود.</summary>
/// <param name="Submit">کار «فرستادن به فرایند» خواسته شده؛ صفحه بعد از ذخیره انجامش می‌دهد.</param>
public sealed record ActionResult(FormValues Values, List<ActionMessage> Messages, string? Url, bool Submit);

/// <summary>صدا زدن وب‌سرویس بیرونی؛ فقط آدرس‌های زیر همان وب‌سرویس تعریف‌شده، با مهلت و سقف حجم.</summary>
public interface IHttpCaller
{
    /// <returns>متن پاسخ. پاسخ ناموفق = DomainException.</returns>
    Task<string> CallAsync(FormConnection connection, string method, string path, string? body, CancellationToken ct);

    string Protect(string secret);
}

/// <summary>کاربران و نقش‌های برنامه (دیتابیس مرکزی)؛ پیاده‌سازی در میزبان.</summary>
public interface IUserDirectory
{
    Task<List<AppUserRef>> UsersAsync(CancellationToken ct);
    Task<List<AssigneeRef>> RolesAsync(CancellationToken ct);
    Task<List<AppUserRef>> InRolesAsync(IReadOnlyCollection<int> roleIds, CancellationToken ct);
}

public sealed record AppUserRef(int Id, string UserName, string Name);

/// <summary>چیزی که کارها در آن اجرا می‌شوند.</summary>
public sealed class ActionContext
{
    public required FormDefinition Definition { get; init; }
    public required FormValues Values { get; set; }
    public FormField? Table { get; init; }
    public FormRow? Row { get; init; }
    public Dictionary<string, string?> Extra { get; init; } = [];
    /// <summary>فقط نمایش: کارهایی که چیزی را عوض می‌کنند گزارش می‌شوند ولی انجام نمی‌شوند.</summary>
    public bool Preview { get; init; }
    /// <summary>اجرای داخل فرایند، برای گیرنده اعلان و پیوند به کار.</summary>
    public ProcessRun? Run { get; init; }
    public DateOnly Date { get; init; }

    public List<ActionMessage> Messages { get; } = [];
    public string? Url { get; set; }
    public bool Submit { get; set; }
}

/// <summary>
/// اجرای کارهای خودکار (دکمه، رویداد فرم، مرحله فرایند). هر چه می‌نویسد از سرویس خود همان چیز می‌گذرد: فرم شرکت با کنترل‌هایش،
/// سند حسابداری همیشه پیش‌نویس. مجوز طراح هنگام انتشار سنجیده شده، نه مجوز کسی که دکمه را می‌زند.
/// </summary>
public class ActionRunner(IFormsDbContext db, QueryService queries, IServiceProvider services, IHttpCaller http, IOrgDirectory org, IVoucherDrafts vouchers,
    Confirmations confirmations, IAccessControl access, TimeProvider clock)
{
    private DateOnly Today => DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));

    private (long Id, string Name)? _me;
    private bool _meLoaded;

    private async Task<(long, string)?> MeAsync(ActionContext c, CancellationToken ct)
    {
        if (_meLoaded) return _me;
        _meLoaded = true;
        var user = c.Run?.Actor.UserId ?? access.UserId;
        return _me = await org.EmployeeOfAsync(user, ct) is { } e ? (e.Id, e.Name) : null;
    }

    public async Task<ActionResult> RunAsync(IReadOnlyList<ActionStep> steps, ActionContext c, CancellationToken ct)
    {
        FormEngine.Compute(c.Definition, c.Values);
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.EachRow is { } key && c.Definition.Fields.FirstOrDefault(f => f.Key == key && f.IsTable) is { } table)
            {
                foreach (var row in c.Values.Rows(key).ToList()) await StepAsync(step, $"{i}", c, table, row, ct);
            }
            else await StepAsync(step, $"{i}", c, c.Table, c.Row, ct);
            FormEngine.Compute(c.Definition, c.Values);
        }
        return new ActionResult(c.Values, c.Messages, c.Url, c.Submit);
    }

    private async Task StepAsync(ActionStep s, string path, ActionContext c, FormField? table, FormRow? row, CancellationToken ct)
    {
        var scope = new FormScope(c.Definition, c.Values, row is null ? null : table, row, c.Extra);
        if (s.When is { IsEmpty: false } && !s.When.IsTrue(scope, Today)) return;
        if (c.Preview && s.HasEffect)
        {
            c.Messages.Add(new ActionMessage(MessageLevel.Info, $"در فرم واقعی اینجا انجام می‌شود: {ActionStep.TitleOf(s.Kind)} {s.Describe(c.Definition)}"));
            return;
        }
        var me = Uses(s, ValueMode.Me) ? await MeAsync(c, ct) : null;
        FieldValue Resolve(ValueExpr e, FieldType type, FormScope at) => e.Resolve(at, type, Today, me);
        string Text(string? template) => FormText.Render(template, scope);

        switch (s.Kind)
        {
            case StepKind.SetField:
                if (scope.Field(s.Target) is { } target && s.Value is not null) scope.Value(s.Target)!.Take(Fit(target, Resolve(s.Value, target.Type, scope)));
                break;

            case StepKind.Query:
                await QueryAsync(s, c, scope, me, ct);
                break;

            case StepKind.Message: c.Messages.Add(new ActionMessage(s.Level, Text(s.Text))); break;

            case StepKind.Confirm:
                if (!c.Preview) confirmations.Demand($"step:{path}:{(row is null ? -1 : c.Values.Rows(table!.Key).IndexOf(row))}", Text(s.Text));
                break;

            case StepKind.Stop: throw new DomainException(Text(s.Text));

            case StepKind.ClearRows: c.Values.Rows(s.Target!).Clear(); break;

            case StepKind.CreateRecord:
                var (id, title) = await CreateAsync(s, c, scope, me, ct);
                if (s.Target is not null && scope.Value(s.Target) is { } link) link.Take(new FieldValue { RefId = id, Title = title });
                if (s.Open) c.Url = $"/f/{s.Form}/{id}";
                c.Messages.Add(new ActionMessage(MessageLevel.Success, $"{title} ثبت شد."));
                break;

            case StepKind.UpdateRecord:
                if (scope.Value(s.Target)?.RefId is not { } record) throw new DomainException($"«{FormText.NameOf(s.Target, c.Definition)}» خالی است و معلوم نیست کدام رکورد به‌روز شود.");
                await services.GetRequired<FormRecordService>().PatchAsync(record, target => Fill(s.Map, target, scope, me), ct);
                break;

            case StepKind.OpenPage:
                c.Url = Page(s, scope);
                break;

            case StepKind.Voucher:
                await VoucherAsync(s, c, scope, me, ct);
                break;

            case StepKind.Notify:
                await services.GetRequired<ProcessNotifier>().SendAsync(s.To!, Text(s.Text), c, ct);
                break;

            case StepKind.Http:
                await HttpAsync(s, scope, me, ct);
                break;

            case StepKind.StartProcess: c.Submit = true; break;
        }
    }

    private static bool Uses(ActionStep s, ValueMode mode) =>
        s.Value?.Mode == mode || s.Args.Values.Concat(s.Map.Values).Concat(s.RowMap.Values).Concat(s.Lines.SelectMany(l => l.Details)).Any(v => v.Mode == mode);

    /// <summary>مقدار در قالب فیلد مقصد: گزینه‌ای که در فهرست نیست پذیرفته نمی‌شود.</summary>
    private static FieldValue Fit(FormField field, FieldValue v)
    {
        if (field.Type == FieldType.Choice && !string.IsNullOrEmpty(v.Text) && !field.Options.Contains(v.Text)) throw new DomainException($"«{v.Text}» از گزینه‌های «{field.Title}» نیست.");
        if (field.Type.IsNumeric() && v.Number is { } n) return new() { Number = Math.Round(n, field.Type == FieldType.Amount ? 0 : field.Decimals, MidpointRounding.AwayFromZero) };
        return field.Type switch
        {
            FieldType.Text or FieldType.LongText or FieldType.Choice => new() { Text = v.Text },
            FieldType.Date => new() { Date = v.Date },
            FieldType.AppDocument => new() { RefId = v.RefId, Title = v.Title, Text = v.Text },
            _ when field.Type.IsReference() => new() { RefId = v.RefId, Title = v.Title },
            _ => new() { Number = v.Number },
        };
    }

    private async Task QueryAsync(ActionStep s, ActionContext c, FormScope scope, (long, string)? me, CancellationToken ct)
    {
        var args = s.Args.ToDictionary(a => a.Key, a =>
        {
            // نوع ورودی را خود پرس‌وجو می‌داند؛ مقدار فیلد همان‌طور که هست می‌رود
            var type = a.Value.Mode == ValueMode.Field ? scope.Field(a.Value.Field)?.Type ?? FieldType.Number : a.Value.Mode is ValueMode.Formula ? FieldType.Number : a.Value.Mode == ValueMode.Today ? FieldType.Date : a.Value.Mode == ValueMode.Me ? FieldType.Employee : FieldType.Text;
            return a.Value.Resolve(scope, type, Today, me);
        });
        var (shape, rows) = await queries.ExecuteAsync(s.Query!, args, ct);
        var types = shape.Outputs.ToDictionary(o => o.Name, o => o);
        FieldValue Cast(FormField field, FieldValue v) => field.Type switch
        {
            FieldType.Text or FieldType.LongText or FieldType.Choice => new() { Text = v.Title ?? v.Text ?? v.Number?.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) },
            _ => v,
        };
        if (s.FillTable is { } key && c.Definition.Fields.FirstOrDefault(f => f.Key == key) is { } table)
        {
            var target = c.Values.Rows(key);
            if (!s.Append) target.Clear();
            else target.RemoveAll(r => table.Columns.Where(x => x.Type.IsInput()).All(x => r[x.Key].IsEmpty(x.Type)));
            foreach (var found in rows)
            {
                var row = new FormRow();
                foreach (var (column, field) in s.Outputs)
                    if (table.Columns.FirstOrDefault(x => x.Key == field) is { } cell && found.TryGetValue(column, out var v)) row[field].Take(Fit(cell, Cast(cell, v)));
                target.Add(row);
            }
            if (rows.Count == 0 && !string.IsNullOrWhiteSpace(s.Text)) c.Messages.Add(new ActionMessage(MessageLevel.Warning, FormText.Render(s.Text, scope)));
            return;
        }
        var first = rows.FirstOrDefault();
        foreach (var (column, field) in s.Outputs)
            if (scope.Field(field) is { } cell && types.ContainsKey(column)) scope.Value(field)!.Take(first is not null && first.TryGetValue(column, out var v) ? Fit(cell, Cast(cell, v)) : new FieldValue());
        if (first is null && !string.IsNullOrWhiteSpace(s.Text)) c.Messages.Add(new ActionMessage(MessageLevel.Warning, FormText.Render(s.Text, scope)));
    }

    /// <summary>نشاندن نگاشت در فرم مقصد؛ فیلدی که دیگر در آن فرم نیست رد می‌شود.</summary>
    private void Fill(Dictionary<string, ValueExpr> map, (FormDefinition Definition, FormValues Values) target, FormScope scope, (long, string)? me)
    {
        foreach (var (key, expr) in map)
            if (target.Definition.Fields.FirstOrDefault(f => f.Key == key && f.Type.IsInput() && !f.IsTable) is { } field) target.Values[key].Take(Fit(field, expr.Resolve(scope, field.Type, Today, me)));
    }

    /// <summary>ساخت رکورد فرم دیگر؛ مقدارهای اولیه آن فرم هم می‌آید و همه کنترل‌هایش انجام می‌شود.</summary>
    internal async Task<(long Id, string Title)> CreateAsync(ActionStep s, ActionContext c, FormScope scope, (long, string)? me, CancellationToken ct)
    {
        return await services.GetRequired<FormRecordService>().CreateFromAsync(s.Form!, c.Date == default ? Today : c.Date, target =>
        {
            Fill(s.Map, target, scope, me);
            if (s.RowsFrom is null || s.RowsTo is null) return;
            var from = c.Definition.Fields.First(f => f.Key == s.RowsFrom);
            if (target.Definition.Fields.FirstOrDefault(f => f.Key == s.RowsTo && f.IsTable) is not { } to) throw new DomainException("جدول فرم مقصد دیگر نیست.");
            foreach (var row in c.Values.Rows(from.Key))
            {
                var next = new FormRow();
                foreach (var (key, expr) in s.RowMap)
                    if (to.Columns.FirstOrDefault(x => x.Key == key) is { } column) next[key].Take(Fit(column, expr.Resolve(new FormScope(c.Definition, c.Values, from, row, c.Extra), column.Type, Today, me)));
                target.Values.Rows(to.Key).Add(next);
            }
        }, ct);
    }

    internal async Task<(long Id, string Title)> CreateChildAsync(ActionStep s, ActionContext c, CancellationToken ct) =>
        await CreateAsync(s, c, new FormScope(c.Definition, c.Values, Extra: c.Extra), Uses(s, ValueMode.Me) ? await MeAsync(c, ct) : null, ct);

    /// <summary>آدرس صفحه با مقدار فیلدها؛ فقط داخل برنامه.</summary>
    private static string Page(ActionStep s, FormScope scope)
    {
        var url = PageTemplate().Replace(s.Page ?? "/", m =>
        {
            var key = m.Groups[1].Value;
            var value = scope.Field(key) is { } f && scope.Value(key) is { } v ? f.Type.IsReference() ? m.Groups[2].Success ? v.Title : v.RefId?.ToString() : f.Type.IsNumeric() ? v.Number?.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) : FormText.Show(f, v)
                : FormText.Render($"{{{key}}}", scope);
            return Uri.EscapeDataString(value ?? "");
        });
        if (!url.StartsWith('/') || url.StartsWith("//", StringComparison.Ordinal) || url.Contains('\\')) throw new DomainException("صفحه مقصد باید یکی از صفحه‌های همین برنامه باشد (با / شروع شود).");
        return url;
    }

    /// <summary>{F1} شناسه یا مقدار، {F1:title} عنوان مرجع.</summary>
    private static Regex PageTemplate() => PagePattern;
    private static readonly Regex PagePattern = new(@"\{([A-Z_]+[0-9]*)(:title)?\}", RegexOptions.Compiled);

    private async Task VoucherAsync(ActionStep s, ActionContext c, FormScope scope, (long, string)? me, CancellationToken ct)
    {
        var lines = new List<VoucherDraftLine>();
        foreach (var l in s.Lines)
        {
            decimal Amount(string? formula) => string.IsNullOrWhiteSpace(formula) ? 0 : Math.Round(scope.Evaluate(formula) ?? throw new DomainException($"مبلغ ردیف معین {l.Account} معلوم نیست؛ فیلدهایش را پر کنید."), 0, MidpointRounding.AwayFromZero);
            var (debit, credit) = (Amount(l.Debit), Amount(l.Credit));
            if (debit == 0 && credit == 0) continue;
            var (details, codes) = (new List<PostingDetail>(), new List<string>());
            foreach (var d in l.Details)
            {
                var type = d.Mode == ValueMode.Field ? scope.Field(d.Field)?.Type : d.Mode == ValueMode.Me ? FieldType.Employee : null;
                var v = d.Resolve(scope, type ?? FieldType.Text, Today, me);
                switch (type)
                {
                    case FieldType.Person when v.RefId is long p: details.Add(new PostingDetail(PostingDetailKind.Person, p)); break;
                    case FieldType.Employee when v.RefId is long e: details.Add(new PostingDetail(PostingDetailKind.Person, await db.PersonOfEmployeeAsync((int)e, ct))); break;
                    case FieldType.CostCenter when v.RefId is long center: details.Add(new PostingDetail(PostingDetailKind.CostCenter, center)); break;
                    case null or FieldType.Text or FieldType.Choice or FieldType.Number when (v.Text ?? v.Number?.ToString("0")) is { Length: > 0 } code: codes.Add(code.Trim()); break;
                }
            }
            lines.Add(new VoucherDraftLine(l.Account.Trim(), details, codes, debit, credit, FormText.Render(l.Text ?? s.Text, scope) is { Length: > 0 } text ? text : null));
        }
        if (lines.Count == 0) return;
        var title = c.Extra.GetValueOrDefault("TITLE") ?? "فرم شرکت";
        var (id, no) = await vouchers.CreateAsync(c.Date == default ? Today : c.Date, FormText.Render(s.Text, scope) is { Length: > 0 } d2 ? d2 : title, lines, ct);
        if (s.Target is not null && scope.Value(s.Target) is { } link) link.Take(new FieldValue { RefId = id, Title = $"سند {no}", Text = $"/vouchers/{id}" });
        c.Messages.Add(new ActionMessage(MessageLevel.Success, $"سند پیش‌نویس {no} ثبت شد."));
    }

    private async Task HttpAsync(ActionStep s, FormScope scope, (long, string)? me, CancellationToken ct)
    {
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(x => x.Code == s.Connection, ct) ?? throw new DomainException("وب‌سرویسی که این کار لازم دارد حذف شده است.");
        if (!connection.IsActive) throw new DomainException($"وب‌سرویس «{connection.Title}» غیرفعال است.");
        var path = PageTemplate().Replace(s.Page ?? "", m => Uri.EscapeDataString(FormText.Render($"{{{m.Groups[1].Value}}}", scope)));
        // ورودی‌ها بدنه JSON می‌شوند؛ اگر «بدنه» متن خودش را دارد همان می‌رود و جای خالی‌ها امن جایگزین می‌شوند
        string? body = s.Method == "GET" ? null
            : !string.IsNullOrWhiteSpace(s.Text) ? PageTemplate().Replace(s.Text, m => JsonEncodedText.Encode(FormText.Render($"{{{m.Groups[1].Value}}}", scope), System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString())
            : JsonSerializer.Serialize(s.Args.ToDictionary(a => a.Key, a => Plain(a.Value.Resolve(scope, a.Value.Mode == ValueMode.Field ? scope.Field(a.Value.Field)?.Type ?? FieldType.Text : a.Value.Mode == ValueMode.Formula ? FieldType.Number : FieldType.Text, Today, me))));
        var response = await http.CallAsync(connection, s.Method, path, body, ct);
        if (s.Outputs.Count == 0) return;
        JsonDocument json;
        try { json = JsonDocument.Parse(response); }
        catch (JsonException) { throw new DomainException($"پاسخ «{connection.Title}» JSON نبود و در فیلدها ننشست."); }
        using (json)
            foreach (var (pointer, field) in s.Outputs)
                if (scope.Field(field) is { } cell) scope.Value(field)!.Take(Fit(cell, FormText.Parse(cell.Type, Read(json.RootElement, pointer))));
    }

    private static object? Plain(FieldValue v) => v.Number is { } n ? n : v.Date is { } d ? PersianDate.ToPersian(d) : v.Title ?? v.Text;

    /// <summary>مقدار یک مسیر مثل data.items.0.price در پاسخ.</summary>
    private static string? Read(JsonElement e, string path)
    {
        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (e.ValueKind == JsonValueKind.Array && int.TryParse(part, out var i) && i >= 0 && i < e.GetArrayLength()) e = e[i];
            else if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(part, out var next)) e = next;
            else return null;
        }
        return e.ValueKind switch { JsonValueKind.Null or JsonValueKind.Undefined => null, JsonValueKind.String => e.GetString(), JsonValueKind.True => "1", JsonValueKind.False => "0", _ => e.GetRawText() };
    }

    /// <summary>کنترل‌های انتشار: هر کاری که طرح می‌خواهد، خود منتشرکننده هم مجاز باشد و مقصدهایش وجود داشته باشند.</summary>
    internal async Task DemandAsync(IReadOnlyCollection<ActionStep> steps, CancellationToken ct)
    {
        await queries.DemandAsync(steps, ct);
        if (steps.Any(s => s.Kind == StepKind.Voucher) && !access.Has("acc.voucher.create"))
            throw new ForbiddenException("این طرح سند حسابداری پیش‌نویس می‌سازد؛ برای انتشارش مجوز ثبت سند لازم است.");
        foreach (var code in steps.Select(s => s.Kind == StepKind.CreateRecord ? s.Form : null).OfType<string>().Distinct())
            if (!await db.Forms.AnyAsync(f => f.Code == code && f.CurrentVersion != null, ct)) throw new DomainException("یکی از کارها فرمی می‌سازد که منتشر نشده یا حذف شده است.");
        foreach (var code in steps.Where(s => s.Kind == StepKind.Http).Select(s => s.Connection).OfType<string>().Distinct())
            if (!await db.Connections.AnyAsync(f => f.Code == code && f.IsActive, ct)) throw new DomainException("یکی از کارها وب‌سرویسی را صدا می‌زند که حذف یا غیرفعال شده است.");
    }
}

internal static class ServiceProviderExtensions
{
    /// <summary>سرویس‌هایی که به هم رفت‌وبرگشت دارند (کار ← رکورد ← کار) دیر گرفته می‌شوند.</summary>
    public static T GetRequired<T>(this IServiceProvider services) where T : notnull =>
        (T)(services.GetService(typeof(T)) ?? throw new InvalidOperationException($"سرویس {typeof(T).Name} ثبت نشده است."));
}
