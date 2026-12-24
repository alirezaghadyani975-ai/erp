using Erp.Api.Components.Shared;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using FieldType = Erp.Forms.Domain.FieldType;

namespace Erp.Api.Components.Pages.Forms;

/// <summary>فیلدی که در شرط، مقدار یا متن می‌شود انتخاب کرد.</summary>
public sealed record FieldOption(string Key, string Title, FieldType Type, string Group);

/// <summary>چیزهایی که ویرایشگرهای کار، شرط و مسئول لازم دارند؛ یک بار برای کل صفحه طراحی خوانده می‌شود.</summary>
public sealed class DesignCatalog
{
    public List<QueryInfoDto> Queries { get; private init; } = [];
    public List<FormShapeDto> Forms { get; private init; } = [];
    public List<ConnectionDto> Connections { get; private init; } = [];
    public AssigneeOptionsDto People { get; private init; } = new([], [], [], [], [], []);

    public static async Task<DesignCatalog> LoadAsync(Backend backend) => new()
    {
        Queries = (await backend.Run<QueryService, List<QueryInfoDto>>(s => s.CatalogAsync(default))).Value ?? [],
        Forms = (await backend.Run<FormCatalogService, List<FormShapeDto>>(s => s.ShapesAsync(default))).Value ?? [],
        Connections = (await backend.Run<ConnectionService, List<ConnectionDto>>(s => s.ListAsync(default))).Value ?? [],
        People = (await backend.Run<ProcessDesignService, AssigneeOptionsDto>(s => s.OptionsAsync(default))).Value ?? new([], [], [], [], [], []),
    };

    /// <summary>فیلدهای فرم و (در ردیف جدول) ستون‌های همان ردیف؛ جمع و تعداد ردیف جدول‌ها هم.</summary>
    public static List<FieldOption> Options(FormDefinition def, FormField? table, bool aggregates = true)
    {
        List<FieldOption> list = [];
        if (table is not null) list.AddRange(table.Columns.Where(c => c.Type != FieldType.Button).Select(c => new FieldOption(c.Key, c.Title, c.Type, $"همین ردیف «{table.Title}»")));
        list.AddRange(def.Fields.Where(f => !f.Type.IsVisual() && !f.IsTable).Select(f => new FieldOption(f.Key, f.Title, f.Type, f.Key.StartsWith('P') ? "اطلاعات فرایند" : "فیلدهای فرم")));
        if (aggregates) list.AddRange(def.Variables(null).Where(v => Condition.IsAggregate(v.Code)).Select(v => new FieldOption(v.Code, v.Title, FieldType.Number, v.Group)));
        return list;
    }
}
