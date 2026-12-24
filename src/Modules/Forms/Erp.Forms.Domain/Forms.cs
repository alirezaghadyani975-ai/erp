using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Forms.Domain;

/// <summary>
/// فرمی که خود شرکت طراحی کرده (frm.Forms). طرح در حال ویرایش تا انتشار روی کاربران اثری ندارد؛ هر انتشار یک <see cref="CustomFormVersion"/> است
/// و رکوردها با نسخه‌ای که با آن ثبت شده‌اند باز می‌شوند.
/// </summary>
public class CustomForm : AggregateRoot<int>
{
    private readonly List<CustomFormVersion> _versions = [];

    private CustomForm() { } // EF

    /// <param name="code">شناسه سراسری فرم (در کلید مجوز می‌آید)؛ عوض نمی‌شود.</param>
    public CustomForm(string code, string title, string? menuGroup, string? description, FormDefinition draft, int userId, DateTime nowUtc)
    {
        Code = code;
        (CreatedBy, CreatedAt) = (userId, nowUtc);
        SaveDraft(title, menuGroup, description, draft);
        Revision = 1;
    }

    public string Code { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public string? MenuGroup { get; private set; }
    public string? Description { get; private set; }
    public bool IsActive { get; private set; } = true;
    public string DraftJson { get; private set; } = null!;
    public int Revision { get; private set; }
    public int? CurrentVersion { get; private set; }
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public IReadOnlyCollection<CustomFormVersion> Versions => _versions;

    public CustomFormVersion? Published => _versions.FirstOrDefault(v => v.VersionNo == CurrentVersion);

    public bool HasUnpublishedChanges => Published?.DefinitionJson != DraftJson;

    public void SaveDraft(string title, string? menuGroup, string? description, FormDefinition draft)
    {
        Title = Text(title, "عنوان فرم", 100) ?? throw new DomainException("عنوان فرم الزامی است.");
        MenuGroup = Text(menuGroup, "گروه منو", 60);
        Description = Text(description, "توضیح فرم", 500);
        draft.Normalize();
        DraftJson = draft.ToJson();
        Revision++;
    }

    public CustomFormVersion Publish(int userId, DateTime nowUtc)
    {
        var errors = FormDefinition.Parse(DraftJson).Errors();
        if (errors.Count > 0) throw new DomainException($"فرم هنوز آماده انتشار نیست:\n{string.Join("\n", errors)}");
        if (!HasUnpublishedChanges) throw new DomainException($"از نسخه {CurrentVersion} تا حالا چیزی عوض نشده است.");
        var version = new CustomFormVersion(_versions.Count == 0 ? 1 : _versions.Max(v => v.VersionNo) + 1, DraftJson, userId, nowUtc);
        _versions.Add(version);
        CurrentVersion = version.VersionNo;
        IsActive = true;
        return version;
    }

    /// <summary>فرم غیرفعال از منو می‌رود و رکورد تازه نمی‌گیرد؛ رکوردهای قبلی می‌مانند.</summary>
    public void SetActive(bool active) => IsActive = active;

    private static string? Text(string? value, string label, int max)
    {
        var v = PersianText.NormalizeOrNull(value);
        return v is null || v.Length <= max ? v : throw new DomainException($"{label} حداکثر {max} نویسه است.");
    }
}

/// <summary>نسخه منتشرشده طرح (frm.FormVersions)؛ تغییرناپذیر (تریگر 50490).</summary>
public class CustomFormVersion : Entity<int>
{
    private CustomFormVersion() { } // EF

    internal CustomFormVersion(int no, string json, int userId, DateTime nowUtc) => (VersionNo, DefinitionJson, PublishedBy, PublishedAt) = (no, json, userId, nowUtc);

    public int FormId { get; private set; }
    public int VersionNo { get; private set; }
    public string DefinitionJson { get; private set; } = null!;
    public int PublishedBy { get; private set; }
    public DateTime PublishedAt { get; private set; }
}

/// <summary>یک فرم پرشده (frm.Records) با مقدارهای نوع‌دار.</summary>
public class FormRecord : AggregateRoot<long>
{
    private readonly List<FormRecordValue> _values = [];

    private FormRecord() { } // EF

    public FormRecord(int formId, int versionNo, int recordNo, DateOnly date, int userId, string? userName, DateTime nowUtc) =>
        (FormId, VersionNo, RecordNo, RecordDate, CreatedBy, CreatedByName, CreatedAt) = (formId, versionNo, recordNo, date, userId, userName, nowUtc);

    public int FormId { get; private set; }
    public int VersionNo { get; private set; }
    public int RecordNo { get; private set; }
    public DateOnly RecordDate { get; private set; }
    public int CreatedBy { get; private set; }
    public string? CreatedByName { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public IReadOnlyCollection<FormRecordValue> Values => _values;

    public void ChangeDate(DateOnly date, DateTime nowUtc) => (RecordDate, UpdatedAt) = (date, nowUtc);

    /// <summary>نشاندن مقدارها؛ مقداری که عوض نشده دست نمی‌خورد تا در تاریخچه فقط تغییر واقعی بیاید.</summary>
    /// <param name="values">از <see cref="FormEngine.Clean"/> و کنترل گذشته.</param>
    public void Fill(FormDefinition def, FormValues values)
    {
        var next = new List<FormRecordValue>();
        foreach (var f in def.Fields)
        {
            if (values.Fields.TryGetValue(f.Key, out var v) && !v.IsEmpty(f.Type)) next.Add(new FormRecordValue(null, 0, f, v));
            if (!values.Tables.TryGetValue(f.Key, out var rows)) continue;
            for (var i = 0; i < rows.Count; i++)
                foreach (var c in f.Columns.Where(c => !rows[i][c.Key].IsEmpty(c.Type))) next.Add(new FormRecordValue(f.Key, i + 1, c, rows[i][c.Key]));
        }
        foreach (var old in _values.ToList())
        {
            var same = next.FindIndex(n => n.SameAs(old));
            if (same >= 0) next.RemoveAt(same);
            else _values.Remove(old);
        }
        _values.AddRange(next);
    }

    public FormValues ToValues()
    {
        var result = new FormValues();
        foreach (var v in _values.Where(v => v.TableKey is null)) result.Fields[v.FieldKey] = v.ToValue();
        foreach (var table in _values.Where(v => v.TableKey is not null).GroupBy(v => v.TableKey!))
            result.Tables[table.Key] = table.GroupBy(v => v.RowNo).OrderBy(g => g.Key).Select(g => new FormRow { Cells = g.ToDictionary(v => v.FieldKey, v => v.ToValue()) }).ToList();
        return result;
    }
}

public class FormRecordValue : Entity<long>
{
    private FormRecordValue() { } // EF

    internal FormRecordValue(string? tableKey, int rowNo, FormField field, FieldValue v)
    {
        (TableKey, RowNo, FieldKey, FieldTitle) = (tableKey, rowNo, field.Key, field.Title);
        (TextValue, NumberValue, DateValue, RefId, RefTitle) = (v.Text, v.Number, v.Date, v.RefId, v.Title);
        RefKind = v.RefId is null ? null : KindOf(field);
    }

    public long RecordId { get; private set; }
    public string? TableKey { get; private set; }
    public int RowNo { get; private set; }
    public string FieldKey { get; private set; } = null!;
    public string FieldTitle { get; private set; } = null!;
    public string? TextValue { get; private set; }
    public decimal? NumberValue { get; private set; }
    public DateOnly? DateValue { get; private set; }
    public string? RefKind { get; private set; }
    public long? RefId { get; private set; }
    public string? RefTitle { get; private set; }

    /// <summary>نوع مرجع برای کنترل حذف و گزارش: Person، Item، ... یا form:کد.</summary>
    public static string KindOf(FormField field) => field.Type == FieldType.CustomForm ? $"form:{field.Source}" : field.Type.ToString();

    internal bool SameAs(FormRecordValue o) => (TableKey, RowNo, FieldKey, FieldTitle, TextValue, NumberValue, DateValue, RefKind, RefId, RefTitle)
        == (o.TableKey, o.RowNo, o.FieldKey, o.FieldTitle, o.TextValue, o.NumberValue, o.DateValue, o.RefKind, o.RefId, o.RefTitle);

    internal FieldValue ToValue() => new() { Text = TextValue, Number = NumberValue, Date = DateValue, RefId = RefId, Title = RefTitle };
}
