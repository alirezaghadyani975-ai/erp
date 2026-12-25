using Erp.Forms.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Forms.Application;

public interface IFormsDbContext
{
    IQueryable<CustomForm> Forms { get; }
    IQueryable<CustomFormVersion> Versions { get; }
    IQueryable<FormRecord> Records { get; }
    IQueryable<FormRecordValue> Values { get; }

    /// <summary>فقط‌خواندنی: اشخاص، کارکنان، کالا، مراکز هزینه، واحدهای سازمانی و اقلام جدول پایه در یک شکل.</summary>
    IQueryable<ReferenceRow> References { get; }

    /// <summary>فقط‌خواندنی: کارمندِ هر کاربر برنامه.</summary>
    IQueryable<UserEmployeeRow> UserEmployees { get; }

    IQueryable<FormQuery> Queries { get; }
    IQueryable<FormConnection> Connections { get; }
    IQueryable<CustomReport> Reports { get; }
    IQueryable<BusinessProcess> Processes { get; }
    IQueryable<ProcessVersion> ProcessVersions { get; }
    IQueryable<ProcessInstance> Instances { get; }
    IQueryable<ProcessTask> Tasks { get; }
    IQueryable<ProcessNotice> Notices { get; }

    /// <summary>پست‌های فعال با عنوان واحدشان.</summary>
    Task<List<AssigneeRef>> PositionsAsync(CancellationToken ct);

    Task<int> PersonOfEmployeeAsync(int employeeId, CancellationToken ct);

    /// <summary>یک ردیف از SQL ثابت برنامه (اطلاعات فرم‌های خود برنامه برای فرایند) با پارامتر @id؛ null = نیست.</summary>
    Task<Dictionary<string, object?>?> ReadRowAsync(string sql, long id, CancellationToken ct);

    /// <summary>جدول‌ها و ستون‌های دیتابیس شرکت، هر جدول یک سطر (راهنمای نوشتن پرس‌وجو).</summary>
    Task<string> DescribeTablesAsync(CancellationToken ct);

    void Add<T>(T entity) where T : class;
    void Remove<T>(T entity) where T : class;
    Task<int> SaveChangesAsync(CancellationToken ct);
}

/// <param name="Kind">همان <see cref="FieldType"/>؛ برای جدول پایه <see cref="Source"/> کد فهرست است.</param>
public sealed class ReferenceRow
{
    public FieldType Kind { get; init; }
    public long Id { get; init; }
    public string? Source { get; init; }
    public string? Code { get; init; }
    public string Title { get; init; } = "";
    public bool IsActive { get; init; }
}

public sealed class UserEmployeeRow
{
    public int UserId { get; init; }
    public int EmployeeId { get; init; }
    public string Name { get; init; } = "";
}

public static class FormsPermissions
{
    public const string Design = "frm.design.manage";
    public const string Query = "frm.query.manage";
    /// <summary>گزارش با ویزارد؛ SELECT و روال مجوز <see cref="Query"/> هم می‌خواهد.</summary>
    public const string Report = "frm.report.manage";
    public const string Connection = "frm.connection.manage";
    public const string Process = "wf.process.manage";
    public const string Monitor = "wf.monitor.view";
    public const string MonitorManage = "wf.monitor.manage";

    public static IPermissionSource List { get; } = new PermissionList("فرم‌های شرکت")
        .Add("frm.design", "فرم‌ساز", ("manage", "طراحی و انتشار فرم"))
        .Add("wf.process", "فرایندساز", ("manage", "طراحی و انتشار فرایند"))
        .Add("wf.monitor", "پیگیری فرایندها", ("view", "دیدن همه کارهای در جریان"), ("manage", "جابه‌جایی مسئول، لغو و باز کردن قفل"))
        .Add("frm.report", "گزارش‌ساز", ("manage", "ساختن و تغییر گزارش"))
        .Add("frm.query", "پرس‌وجوها", ("manage", "نوشتن پرس‌وجو، و گزارش با SELECT یا روال (همه داده‌های شرکت را می‌تواند بخواند)"))
        .Add("frm.connection", "وب‌سرویس‌ها", ("manage", "تعریف وب‌سرویس بیرونی"));
}

public sealed record FormListItemDto(int Id, string Code, string Title, string? MenuGroup, string? Description, bool IsActive, int? CurrentVersion, bool HasChanges, int RecordCount);

/// <param name="Errors">ایرادهایی که جلوی انتشار را می‌گیرند.</param>
public sealed record FormDesignDto(int Id, string Code, string Title, string? MenuGroup, string? Description, bool IsActive, int? CurrentVersion, bool HasChanges, int RecordCount,
    FormDefinition Definition, List<string> Errors);

public sealed record SaveFormDraftRequest(string Title, string? MenuGroup, string? Description, FormDefinition Definition);

/// <summary>فرم منتشرشده برای منو، جستجو و انتخاب فرم مرجع.</summary>
public sealed record MenuFormDto(string Code, string Title, string? MenuGroup, bool CanCreate);

public sealed record FormShapeDto(string Code, string Title, FormDefinition Definition);

public sealed record LinkedRecordDto(string Url, string Title, string Date, string? CreatedByName);

/// <param name="Forms">فرم‌هایی که کاربر می‌تواند از روی این رکورد ثبت کند.</param>
public sealed record LinkedFormsDto(List<MenuFormDto> Forms, List<LinkedRecordDto> Records);

/// <summary>طرحی که کاربر با آن فرم پر می‌کند.</summary>
public sealed record FormViewDto(string Code, string Title, string? Description, int VersionNo, FormDefinition Definition, bool IsActive);

/// <param name="Lock">چرا اصلاح و حذف نمی‌شود (در فرایند است یا بعد از تأیید قفل شده).</param>
public sealed record FormRecordDto(long Id, FormViewDto Form, int RecordNo, string Date, string? CreatedByName, DateTime CreatedAt, FormValues Values, string? Lock = null);

/// <summary>رکورد تازه با مقدارهای اولیه و پیام کارهای «هنگام باز شدن».</summary>
public sealed record NewFormDto(FormViewDto Form, FormValues Values, List<ActionMessage> Messages);

/// <summary>دکمه یا تغییر یک فیلد در صفحه پر کردن فرم.</summary>
/// <param name="Table">جدول و شماره ردیف (از صفر) اگر فیلد ستون جدول است.</param>
public sealed record FormEventRequest(string FieldKey, string? Table, int Row, string? Date, FormValues Values);

public sealed record SaveFormRecordRequest(string Date, FormValues Values);

/// <param name="Cells">متن ستون‌های فهرست با کلید فیلد.</param>
public sealed record FormRecordRowDto(long Id, int RecordNo, string Date, string? CreatedByName, Dictionary<string, FieldValue> Cells);

/// <param name="More">رکوردهای بیشتری با این فیلتر هست که نیامده.</param>
public sealed record FormRecordListDto(FormViewDto Form, List<FormField> Columns, List<FormRecordRowDto> Rows, bool More);

public sealed record ReferenceDto(long Id, string Title, string? Code);

public static class DependencyInjection
{
    public static IServiceCollection AddFormsApplication(this IServiceCollection services)
    {
        services.AddSingleton(FormsPermissions.List);
        services.AddScoped<FormDesignService>();
        services.AddScoped<FormCatalogService>();
        services.AddScoped<FormRecordService>();
        services.AddScoped<FormReferenceService>();
        services.AddScoped<QueryService>();
        services.AddScoped<ReportEngine>();
        services.AddScoped<ReportDesignService>();
        services.AddScoped<ReportRunService>();
        services.AddScoped<AiAssistService>();
        services.AddScoped<ConnectionService>();
        services.AddScoped<ActionRunner>();
        services.AddScoped<SubjectReader>();
        services.AddScoped<AssigneeResolver>();
        services.AddScoped<ProcessNotifier>();
        services.AddScoped<ProcessRuntime>();
        services.AddScoped<ProcessDesignService>();
        services.AddScoped<ProcessTaskService>();
        services.AddScoped<ProcessMonitorService>();
        services.AddScoped<IProcessGate, ProcessGate>();
        services.AddScoped<IReminderSource, ProcessReminders>();
        return services;
    }
}
