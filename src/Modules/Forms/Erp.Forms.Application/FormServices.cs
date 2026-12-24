using Erp.Forms.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Forms.Application;

/// <summary>طراحی فرم‌های شرکت: ساخت (خالی، از الگو یا کپی)، ذخیره طرح، انتشار نسخه، غیرفعال و حذف.</summary>
public class FormDesignService(IFormsDbContext db, IAccessControl access, ICurrentUser user, TimeProvider clock)
{
    public async Task<List<FormListItemDto>> ListAsync(CancellationToken ct)
    {
        access.Demand(FormsPermissions.Design);
        var counts = await db.Records.GroupBy(r => r.FormId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var forms = await db.Forms.AsNoTracking().OrderBy(f => f.Title).Select(f => new
        {
            f.Id, f.Code, f.Title, f.MenuGroup, f.Description, f.IsActive, f.CurrentVersion, Changed = !db.Versions.Any(v => v.FormId == f.Id && v.VersionNo == f.CurrentVersion && v.DefinitionJson == f.DraftJson)
        }).ToListAsync(ct);
        return forms.Select(f => new FormListItemDto(f.Id, f.Code, f.Title, f.MenuGroup, f.Description, f.IsActive, f.CurrentVersion, f.Changed, counts.GetValueOrDefault(f.Id))).ToList();
    }

    public async Task<FormDesignDto> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Design);
        var f = await LoadAsync(id, false, ct);
        var definition = FormDefinition.Parse(f.DraftJson);
        return new FormDesignDto(f.Id, f.Code, f.Title, f.MenuGroup, f.Description, f.IsActive, f.CurrentVersion, f.HasUnpublishedChanges, await db.Records.CountAsync(r => r.FormId == id, ct),
            definition, definition.Errors());
    }

    /// <param name="template">کلید الگوی آماده (<see cref="FormTemplates"/>)؛ خالی = فرم خالی.</param>
    /// <param name="copyFrom">کپی از طرح فرم دیگر.</param>
    public async Task<int> CreateAsync(string title, string? menuGroup, string? template, int? copyFrom, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Design);
        var definition = copyFrom is int source ? FormDefinition.Parse((await LoadAsync(source, false, ct)).DraftJson)
            : template is null ? new FormDefinition() : FormTemplates.Build(template);
        string code;
        do code = "f" + Convert.ToHexStringLower(Guid.NewGuid().ToByteArray())[..8];
        while (await db.Forms.AnyAsync(f => f.Code == code, ct));
        var form = new CustomForm(code, title, menuGroup, template is null ? null : FormTemplates.All.First(t => t.Key == template).Description, definition, user.UserId, clock.GetUtcNow().UtcDateTime);
        await EnsureUniqueAsync(form, ct);
        db.Add(form);
        await db.SaveChangesAsync(ct);
        return form.Id;
    }

    public async Task SaveDraftAsync(int id, SaveFormDraftRequest r, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Design);
        var form = await LoadAsync(id, true, ct);
        form.SaveDraft(r.Title, r.MenuGroup, r.Description, r.Definition);
        await EnsureUniqueAsync(form, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <returns>شماره نسخه تازه.</returns>
    public async Task<int> PublishAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Design);
        var form = await LoadAsync(id, true, ct);
        var sources = FormDefinition.Parse(form.DraftJson).AllFields.Where(f => f.Type == FieldType.CustomForm && f.Source is not null).ToList();
        foreach (var f in sources)
            if (f.Source != form.Code && !await db.Forms.AnyAsync(x => x.Code == f.Source && x.CurrentVersion != null, ct))
                throw new DomainException($"«{f.Title}» به فرمی وصل است که منتشر نشده یا حذف شده است.");
        var version = form.Publish(user.UserId, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        return version.VersionNo;
    }

    public async Task SetActiveAsync(int id, bool active, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Design);
        (await LoadAsync(id, true, ct)).SetActive(active);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Design);
        var form = await LoadAsync(id, true, ct);
        if (await db.Records.AnyAsync(r => r.FormId == id, ct)) throw new DomainException($"با فرم «{form.Title}» رکورد ثبت شده و حذف نمی‌شود؛ غیرفعالش کنید.");
        foreach (var other in await db.Forms.AsNoTracking().Where(f => f.Id != id && f.DraftJson.Contains(form.Code)).Select(f => f.Title).ToListAsync(ct))
            throw new DomainException($"فرم «{other}» به «{form.Title}» وصل است؛ اول آن فیلد را بردارید.");
        foreach (var v in form.Versions) db.Remove(v);
        db.Remove(form);
        await db.SaveChangesAsync(ct);
    }

    private async Task<CustomForm> LoadAsync(int id, bool track, CancellationToken ct) =>
        await (track ? db.Forms : db.Forms.AsNoTracking()).Include(f => f.Versions).FirstOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("فرم پیدا نشد.");

    private async Task EnsureUniqueAsync(CustomForm form, CancellationToken ct)
    {
        if (await db.Forms.AnyAsync(f => f.Id != form.Id && f.Title == form.Title, ct)) throw new DomainException($"فرم «{form.Title}» قبلاً ساخته شده است.");
    }
}

/// <summary>فرم‌های منتشرشده: منو و جستجوی کاربر، و فهرست مجوزهایشان برای صفحه نقش‌ها.</summary>
public class FormCatalogService(IFormsDbContext db, IAccessControl access)
{
    /// <summary>فرم‌های فعالی که کاربر مجوز مشاهده‌شان را دارد.</summary>
    public async Task<List<MenuFormDto>> MenuAsync(CancellationToken ct) =>
        (await PublishedAsync(ct)).Where(f => f.IsActive && access.Has(FormPermission.Of(f.Code, "view")))
            .Select(f => new MenuFormDto(f.Code, f.Title, f.MenuGroup, access.Has(FormPermission.Of(f.Code, "create")))).ToList();

    public async Task<List<PermissionDef>> PermissionsAsync(CancellationToken ct) =>
        (await PublishedAsync(ct)).SelectMany(f => FormPermission.Actions.Select(a => new PermissionDef(FormPermission.Of(f.Code, a.Action), "فرم‌های شرکت", f.Title, a.Title))).ToList();

    private Task<List<CustomForm>> PublishedAsync(CancellationToken ct) =>
        db.Forms.AsNoTracking().Where(f => f.CurrentVersion != null).OrderBy(f => f.MenuGroup).ThenBy(f => f.Title).ToListAsync(ct);
}

/// <summary>انتخاب مرجع در فرم‌ها (شخص، کارمند، کالا، ...، رکورد فرم دیگر) و کنترلش هنگام ذخیره.</summary>
public class FormReferenceService(IFormsDbContext db, IAccessControl access)
{
    private const int Take = 50;

    /// <summary>فهرست‌های پایه مثل بقیه فرم‌ها آزادند؛ رکورد فرم دیگر مجوز مشاهده همان فرم را می‌خواهد.</summary>
    public async Task<List<ReferenceDto>> SearchAsync(FieldType type, string? source, string? term, CancellationToken ct)
    {
        term = PersianText.NormalizeOrNull(term);
        if (type == FieldType.CustomForm)
        {
            if (source is null || !access.Has(FormPermission.Of(source, "view"))) return [];
            var form = await db.Forms.AsNoTracking().FirstOrDefaultAsync(f => f.Code == source, ct);
            if (form is null) return [];
            var records = db.Records.AsNoTracking().Where(r => r.FormId == form.Id);
            if (access.OwnDocsOnly) records = records.Where(r => r.CreatedBy == access.UserId);
            if (term is not null)
            {
                var no = int.TryParse(term, out var n) ? n : 0;
                records = records.Where(r => r.RecordNo == no || r.Values.Any(v => v.TextValue!.Contains(term) || v.RefTitle!.Contains(term)));
            }
            return (await records.OrderByDescending(r => r.RecordNo).Take(Take).Select(r => new { r.Id, r.RecordNo, r.CreatedByName }).ToListAsync(ct))
                .Select(r => new ReferenceDto(r.Id, RecordTitle(form.Title, r.RecordNo), r.CreatedByName)).ToList();
        }
        var query = db.References.Where(r => r.Kind == type && r.IsActive && (type != FieldType.Lookup || r.Source == source));
        if (term is not null) query = query.Where(r => r.Title.Contains(term) || r.Code!.StartsWith(term));
        return await query.OrderBy(r => r.Title).Take(Take).Select(r => new ReferenceDto(r.Id, r.Title, r.Code)).ToListAsync(ct);
    }

    public static string RecordTitle(string formTitle, int no) => $"{formTitle} {no:000000}";

    /// <summary>مرجع‌ها هنوز هستند؟ عنوانشان هم از خود داده تازه می‌شود (نه از چیزی که صفحه فرستاده).</summary>
    /// <param name="before">مقدارهای ذخیره‌شده قبلی: مرجعی که عوض نشده دوباره کنترل نمی‌شود (ممکن است بعداً غیرفعال شده باشد).</param>
    internal async Task ResolveAsync(FormDefinition def, FormValues values, FormValues? before, CancellationToken ct)
    {
        var cells = def.Fields.Where(f => f.Type.IsReference()).Select(f => (Field: f, Value: values[f.Key]))
            .Concat(def.Fields.Where(f => f.IsTable).SelectMany(t => values.Rows(t.Key).SelectMany(r => t.Columns.Where(c => c.Type.IsReference()).Select(c => (Field: c, Value: r[c.Key])))))
            .Where(x => x.Value.RefId is not null && x.Field.Type != FieldType.AppDocument).ToList();
        var known = before is null ? [] : before.Fields.Select(f => (f.Key, f.Value.RefId)).Concat(before.Tables.SelectMany(t => t.Value.SelectMany(r => r.Cells.Select(c => (c.Key, c.Value.RefId))))).ToHashSet();
        foreach (var batch in cells.GroupBy(x => (x.Field.Type, x.Field.Source)))
        {
            var ids = batch.Select(x => x.Value.RefId!.Value).Distinct().ToList();
            Dictionary<long, (string Title, bool Active)> found;
            if (batch.Key.Type == FieldType.CustomForm)
                found = await (from r in db.Records join f in db.Forms on r.FormId equals f.Id where f.Code == batch.Key.Source && ids.Contains(r.Id) select new { r.Id, r.RecordNo, f.Title })
                    .ToDictionaryAsync(x => x.Id, x => (RecordTitle(x.Title, x.RecordNo), true), ct);
            else
                found = await db.References.Where(r => r.Kind == batch.Key.Type && ids.Contains(r.Id) && (batch.Key.Type != FieldType.Lookup || r.Source == batch.Key.Source))
                    .ToDictionaryAsync(r => r.Id, r => (r.Title, r.IsActive), ct);
            foreach (var (field, value) in batch)
            {
                if (!found.TryGetValue(value.RefId!.Value, out var x)) throw new DomainException($"«{field.Title}»: مورد انتخاب‌شده دیگر وجود ندارد.");
                if (!x.Active && !known.Contains((field.Key, value.RefId))) throw new DomainException($"«{field.Title}»: «{x.Title}» غیرفعال است.");
                value.Title = x.Title;
            }
        }
    }
}

/// <summary>پر کردن فرم‌های شرکت. مجوز هر فرم جداست (<see cref="FormPermission"/>) و «فقط اسناد خودش» هم رعایت می‌شود.</summary>
public class FormRecordService(IFormsDbContext db, FormReferenceService references, IAccessControl access, IUnitOfWork uow, ICurrentUser user, TimeProvider clock)
{
    /// <summary>تعداد رکوردی که فهرست یک‌جا می‌آورد؛ بیشتر از آن با پیام و فیلتر.</summary>
    public const int ListLimit = 1000;

    /// <summary>فرم تازه با مقدارهای اولیه (امروز، خود کاربر، ...).</summary>
    public async Task<(FormViewDto Form, FormValues Values)> NewAsync(string code, CancellationToken ct)
    {
        var form = await FormAsync(code, "create", ct);
        if (!form.IsActive) throw new DomainException($"فرم «{form.Title}» غیرفعال است و رکورد تازه نمی‌گیرد.");
        var view = View(form, form.CurrentVersion!.Value);
        var values = new FormValues();
        var me = view.Definition.AllFields.Any(f => f.Default == "me") ? await db.UserEmployees.FirstOrDefaultAsync(e => e.UserId == user.UserId, ct) : null;
        foreach (var f in view.Definition.Fields.Where(f => f.Default is not null)) SetDefault(f, values[f.Key], me);
        FormEngine.Compute(view.Definition, values);
        return (view, values);
    }

    private void SetDefault(FormField f, FieldValue v, UserEmployeeRow? me)
    {
        switch (f.Type)
        {
            case FieldType.Date when f.Default == "today": v.Date = DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime)); break;
            case FieldType.Employee when f.Default == "me" && me is not null: (v.RefId, v.Title) = (me.EmployeeId, me.Name); break;
            case FieldType.Number or FieldType.Amount or FieldType.YesNo when decimal.TryParse(f.Default, System.Globalization.CultureInfo.InvariantCulture, out var n): v.Number = n; break;
            case FieldType.Text or FieldType.LongText or FieldType.Choice: v.Text = f.Default; break;
        }
    }

    public async Task<FormRecordDto> GetAsync(long id, CancellationToken ct)
    {
        var record = await db.Records.AsNoTracking().Include(r => r.Values).FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("فرم پیدا نشد.");
        var form = await db.Forms.AsNoTracking().Include(f => f.Versions).FirstAsync(f => f.Id == record.FormId, ct);
        Demand(form, "view");
        access.DemandOwner(record.CreatedBy);
        return new FormRecordDto(record.Id, View(form, record.VersionNo), record.RecordNo, PersianDate.ToPersian(record.RecordDate), record.CreatedByName, record.CreatedAt, record.ToValues());
    }

    /// <param name="term">شماره، نام ثبت‌کننده، متن یا نام هر مرجع.</param>
    public async Task<FormRecordListDto> ListAsync(string code, string? term, string? from, string? to, CancellationToken ct, int limit = ListLimit)
    {
        var form = await FormAsync(code, "view", ct);
        var view = View(form, form.CurrentVersion!.Value);
        var query = db.Records.AsNoTracking().Where(r => r.FormId == form.Id);
        if (access.OwnDocsOnly) query = query.Where(r => r.CreatedBy == access.UserId);
        if (PersianDate.TryParse(from, out var start)) query = query.Where(r => r.RecordDate >= start);
        if (PersianDate.TryParse(to, out var end)) query = query.Where(r => r.RecordDate <= end);
        if (PersianText.NormalizeOrNull(term) is { } t)
        {
            var no = int.TryParse(t, out var n) ? n : 0;
            query = query.Where(r => r.RecordNo == no || r.CreatedByName!.Contains(t) || r.Values.Any(v => v.TextValue!.Contains(t) || v.RefTitle!.Contains(t)));
        }
        var columns = view.Definition.Fields.Where(f => f.InList && !f.IsTable && f.Type != FieldType.Heading).ToList();
        var keys = columns.Select(c => c.Key).ToList();
        var rows = await query.OrderByDescending(r => r.RecordNo).Take(limit + 1).Select(r => new
        {
            r.Id, r.RecordNo, r.RecordDate, r.CreatedByName, Cells = r.Values.Where(v => v.TableKey == null && keys.Contains(v.FieldKey)).ToList()
        }).ToListAsync(ct);
        return new FormRecordListDto(view, columns, rows.Take(limit).Select(r => new FormRecordRowDto(r.Id, r.RecordNo, PersianDate.ToPersian(r.RecordDate), r.CreatedByName,
            r.Cells.ToDictionary(v => v.FieldKey, v => new FieldValue { Text = v.TextValue, Number = v.NumberValue, Date = v.DateValue, RefId = v.RefId, Title = v.RefTitle }))).ToList(), rows.Count > limit);
    }

    public async Task<long> CreateAsync(string code, SaveFormRecordRequest r, CancellationToken ct)
    {
        var form = await FormAsync(code, "create", ct);
        if (!form.IsActive) throw new DomainException($"فرم «{form.Title}» غیرفعال است و رکورد تازه نمی‌گیرد.");
        var version = form.CurrentVersion!.Value;
        var definition = View(form, version).Definition;
        var date = PersianDate.Parse(r.Date);
        var values = await PrepareAsync(definition, r.Values, null, ct);

        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync($"no:FormRecord:{form.Id}", ct);
        var no = (await db.Records.Where(x => x.FormId == form.Id).MaxAsync(x => (int?)x.RecordNo, ct) ?? 0) + 1;
        var record = new FormRecord(form.Id, version, no, date, user.UserId, user.UserName, clock.GetUtcNow().UtcDateTime);
        record.Fill(definition, values);
        db.Add(record);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return record.Id;
    }

    /// <summary>اصلاح با همان نسخه‌ای که رکورد با آن ثبت شده است.</summary>
    public async Task UpdateAsync(long id, SaveFormRecordRequest r, CancellationToken ct)
    {
        var (form, record) = await RecordAsync(id, "edit", ct);
        var definition = View(form, record.VersionNo).Definition;
        var values = await PrepareAsync(definition, r.Values, record.ToValues(), ct);
        record.ChangeDate(PersianDate.Parse(r.Date), clock.GetUtcNow().UtcDateTime);
        record.Fill(definition, values);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        var (form, record) = await RecordAsync(id, "delete", ct);
        var kind = $"form:{form.Code}";
        if (await db.Values.Where(v => v.RefKind == kind && v.RefId == id).Select(v => v.RecordId).FirstOrDefaultAsync(ct) is > 0 and var other)
        {
            var user = await (from x in db.Records join f in db.Forms on x.FormId equals f.Id where x.Id == other select new { f.Title, x.RecordNo }).FirstAsync(ct);
            throw new DomainException($"این فرم در «{FormReferenceService.RecordTitle(user.Title, user.RecordNo)}» آمده و حذف نمی‌شود.");
        }
        db.Remove(record);
        await db.SaveChangesAsync(ct);
    }

    private async Task<FormValues> PrepareAsync(FormDefinition definition, FormValues input, FormValues? before, CancellationToken ct)
    {
        var values = FormEngine.Clean(definition, input);
        var errors = FormEngine.Check(definition, values);
        if (errors.Count > 0) throw new DomainException(string.Join("\n", errors));
        await references.ResolveAsync(definition, values, before, ct);
        return values;
    }

    private async Task<(CustomForm, FormRecord)> RecordAsync(long id, string action, CancellationToken ct)
    {
        var record = await db.Records.Include(r => r.Values).FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("فرم پیدا نشد.");
        var form = await db.Forms.AsNoTracking().Include(f => f.Versions).FirstAsync(f => f.Id == record.FormId, ct);
        Demand(form, action);
        access.DemandOwner(record.CreatedBy);
        return (form, record);
    }

    private async Task<CustomForm> FormAsync(string code, string action, CancellationToken ct)
    {
        var form = await db.Forms.AsNoTracking().Include(f => f.Versions).FirstOrDefaultAsync(f => f.Code == code && f.CurrentVersion != null, ct) ?? throw new NotFoundException("این فرم وجود ندارد یا هنوز منتشر نشده است.");
        Demand(form, action);
        return form;
    }

    private void Demand(CustomForm form, string action)
    {
        if (!access.Has(FormPermission.Of(form.Code, action)))
            throw new ForbiddenException($"شما مجوز «{form.Title} - {FormPermission.Actions.First(a => a.Action == action).Title}» را ندارید.");
    }

    private static FormViewDto View(CustomForm form, int version) =>
        new(form.Code, form.Title, form.Description, version, FormDefinition.Parse(form.Versions.First(v => v.VersionNo == version).DefinitionJson), form.IsActive);
}
