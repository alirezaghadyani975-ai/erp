using Erp.Forms.Domain;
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

    public static IPermissionSource List { get; } = new PermissionList("فرم‌های شرکت").Add("frm.design", "فرم‌ساز", ("manage", "طراحی و انتشار فرم"));
}

public sealed record FormListItemDto(int Id, string Code, string Title, string? MenuGroup, string? Description, bool IsActive, int? CurrentVersion, bool HasChanges, int RecordCount);

/// <param name="Errors">ایرادهایی که جلوی انتشار را می‌گیرند.</param>
public sealed record FormDesignDto(int Id, string Code, string Title, string? MenuGroup, string? Description, bool IsActive, int? CurrentVersion, bool HasChanges, int RecordCount,
    FormDefinition Definition, List<string> Errors);

public sealed record SaveFormDraftRequest(string Title, string? MenuGroup, string? Description, FormDefinition Definition);

/// <summary>فرم منتشرشده برای منو، جستجو و انتخاب فرم مرجع.</summary>
public sealed record MenuFormDto(string Code, string Title, string? MenuGroup, bool CanCreate);

/// <summary>طرحی که کاربر با آن فرم پر می‌کند.</summary>
public sealed record FormViewDto(string Code, string Title, string? Description, int VersionNo, FormDefinition Definition, bool IsActive);

public sealed record FormRecordDto(long Id, FormViewDto Form, int RecordNo, string Date, string? CreatedByName, DateTime CreatedAt, FormValues Values);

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
        return services;
    }
}
