using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.Data.SqlClient;

namespace Erp.Accounting.Tests.Sql;

/// <summary>موتور فرم‌ساز بدون دیتابیس: محاسبه، نمایش شرطی، کنترل و درستی طرح.</summary>
public class FormEngineTests
{
    [Fact]
    public void Templates_are_publishable()
    {
        foreach (var t in FormTemplates.All) Assert.Empty(FormTemplates.Build(t.Key).Errors());
    }

    [Fact]
    public void Rows_and_header_are_computed()
    {
        var d = FormTemplates.Build("purchase");
        var table = d.Fields.Single(f => f.IsTable);
        string Key(string title) => d.AllFields.Single(f => f.Title == title).Key;
        var v = new FormValues();
        foreach (var (q, p) in new[] { (2m, 1000m), (3m, 500m), (0m, 0m) })
        {
            var row = new FormRow();
            if (q > 0) (row[Key("مقدار")].Number, row[Key("برآورد فی")].Number) = (q, p);
            v.Rows(table.Key).Add(row);
        }
        var clean = FormEngine.Clean(d, v);
        Assert.Equal(2, clean.Rows(table.Key).Count); // ردیف خالی رفت
        Assert.Equal(3500m, clean[Key("جمع برآورد")].Number);
        var errors = FormEngine.Check(d, clean);
        Assert.Contains(errors, e => e.Contains("درخواست‌کننده"));
        Assert.DoesNotContain(errors, e => e.Contains("علت فوریت")); // پنهان است
        v[Key("فوریت")].Text = "فوری";
        Assert.Contains(FormEngine.Check(d, FormEngine.Clean(d, v)), e => e.Contains("علت فوریت"));
    }

    [Fact]
    public void Dates_rules_and_hidden_fields()
    {
        var d = FormTemplates.Build("leave");
        string Key(string title) => d.AllFields.Single(f => f.Title == title).Key;
        var v = new FormValues();
        (v[Key("کارمند")].RefId, v[Key("نوع مرخصی")].Text) = (1, "استحقاقی");
        (v[Key("از تاریخ")].Date, v[Key("تا تاریخ")].Date) = (new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 3));
        var clean = FormEngine.Clean(d, v);
        Assert.Equal(3, clean[Key("تعداد روز")].Number);
        Assert.Empty(FormEngine.Check(d, clean));

        v[Key("تا تاریخ")].Date = new DateOnly(2026, 3, 1);
        Assert.Contains("نباید پیش از", Assert.Single(FormEngine.Check(d, FormEngine.Clean(d, v))));

        v[Key("ساعتی است")].Number = 1; // «تا تاریخ» و «تعداد روز» پنهان می‌شوند و مقدارشان نمی‌ماند
        v[Key("ساعت مرخصی")].Number = 12;
        clean = FormEngine.Clean(d, v);
        Assert.Null(clean[Key("تعداد روز")].Number);
        Assert.Contains("بیشتر از 8", Assert.Single(FormEngine.Check(d, clean)));
    }

    [Fact]
    public void Definition_errors_are_reported_together()
    {
        var d = new FormDefinition();
        Assert.Contains("ورودی", Assert.Single(d.Errors()));
        var a = d.Add(FieldType.Computed, "الف");
        var b = d.Add(FieldType.Computed, "ب", f => f.Formula = a.Key);
        a.Formula = $"{b.Key} + 1";
        d.Add(FieldType.Choice, "گزینه", f => f.Options = ["یک"]);
        d.Add(FieldType.Text, "");
        d.Add(FieldType.Computed, "ج", f => f.Formula = "F99 * 2");
        var errors = string.Join("\n", d.Errors());
        foreach (var part in new[] { "دور دارند", "دو گزینه", "عنوان ندارد", "دیگر نیست" }) Assert.Contains(part, errors);

        // کلید فیلد حذف‌شده دوباره داده نمی‌شود
        d.Fields.RemoveAt(d.Fields.Count - 1);
        Assert.Equal("F6", d.Clone().Add(FieldType.Text, "تازه").Key);
    }
}

/// <summary>فرم‌ساز روی دیتابیس: انتشار و نسخه، ثبت و اصلاح رکورد، مرجع‌ها، مجوز هر فرم.</summary>
[Collection(SqlCollection.Name)]
public class CustomFormTests(SqlFixture db)
{
    private Task<T> Design<T>(Func<FormDesignService, Task<T>> f) => db.Run(f);

    private async Task<int> Publish(string title, FormDefinition definition)
    {
        var id = await Design(s => s.CreateAsync(title, null, null, null, default));
        await db.Run<FormDesignService>(s => s.SaveDraftAsync(id, new SaveFormDraftRequest(title, null, null, definition), default));
        await Design(s => s.PublishAsync(id, default));
        return id;
    }

    [Fact]
    public async Task Published_version_stays_with_its_records()
    {
        if (!db.Enabled) return;
        var id = await Design(s => s.CreateAsync("فرم نسخه تست", "آزمایشی", null, null, default));
        Assert.Contains("آماده انتشار نیست", (await Assert.ThrowsAsync<DomainException>(() => Design(s => s.PublishAsync(id, default)))).Message);
        var d = new FormDefinition();
        var name = d.Add(FieldType.Text, "نام", f => (f.Required, f.InList) = (true, true));
        var old = d.Add(FieldType.Number, "مقدار قدیم");
        await db.Run<FormDesignService>(s => s.SaveDraftAsync(id, new SaveFormDraftRequest("فرم نسخه تست", "آزمایشی", null, d), default));
        Assert.Equal(1, await Design(s => s.PublishAsync(id, default)));
        Assert.Contains("چیزی عوض نشده", (await Assert.ThrowsAsync<DomainException>(() => Design(s => s.PublishAsync(id, default)))).Message);
        var code = (await Design(s => s.GetAsync(id, default))).Code;

        var values = new FormValues();
        (values[name.Key].Text, values[old.Key].Number) = ("اولي", 5);
        var first = await db.Run<FormRecordService, long>(s => s.CreateAsync(code, new SaveFormRecordRequest("1405/03/01", values), default));

        d = (await Design(s => s.GetAsync(id, default))).Definition;
        d.Fields.RemoveAll(f => f.Key == old.Key);
        var added = d.Add(FieldType.YesNo, "فیلد تازه");
        await db.Run<FormDesignService>(s => s.SaveDraftAsync(id, new SaveFormDraftRequest("فرم نسخه تست", "آزمایشی", null, d), default));
        Assert.Equal(1, (await db.Run<FormRecordService, (FormViewDto Form, FormValues)>(s => s.NewAsync(code, default))).Form.VersionNo); // هنوز منتشر نشده
        Assert.Equal(2, await Design(s => s.PublishAsync(id, default)));
        var second = await db.Run<FormRecordService, long>(s => s.CreateAsync(code, new SaveFormRecordRequest("1405/03/02", new FormValues { Fields = { [name.Key] = new() { Text = "دومی" }, [added.Key] = new() { Number = 1 } } }), default));

        var a = await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(first, default));
        var b = await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(second, default));
        Assert.Equal((1, 1, "اولی", 5m), (a.Form.VersionNo, a.RecordNo, a.Values[name.Key].Text, a.Values[old.Key].Number)); // «ي» عربی یکسان شد
        Assert.Equal((2, 2), (b.Form.VersionNo, b.RecordNo));

        // اصلاح رکورد قدیمی با طرح خودش؛ مقدار عوض‌نشده دست نمی‌خورد
        a.Values[old.Key].Number = 7;
        await db.Run<FormRecordService>(s => s.UpdateAsync(first, new SaveFormRecordRequest(a.Date, a.Values), default));
        Assert.Equal(7m, (await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(first, default))).Values[old.Key].Number);
        var list = await db.Run<FormRecordService, FormRecordListDto>(s => s.ListAsync(code, "اولی", null, null, default));
        Assert.Equal(first, Assert.Single(list.Rows).Id);
        Assert.Equal("اولی", list.Rows[0].Cells[name.Key].Text);

        var listed = (await Design(s => s.ListAsync(default))).Single(f => f.Id == id);
        Assert.Equal((2, false, 2), (listed.CurrentVersion, listed.HasChanges, listed.RecordCount));

        Assert.Contains("غیرفعالش کنید", (await Assert.ThrowsAsync<DomainException>(() => db.Run<FormDesignService>(s => s.DeleteAsync(id, default)))).Message);
        await db.Run<FormDesignService>(s => s.SetActiveAsync(id, false, default));
        Assert.Contains("غیرفعال", (await Assert.ThrowsAsync<DomainException>(() => db.Run<FormRecordService, long>(s => s.CreateAsync(code, new SaveFormRecordRequest("1405/03/02", values), default)))).Message);

        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand($"UPDATE frm.FormVersions SET DefinitionJson = N'{{}}' WHERE FormId = {id}", c);
        Assert.Equal(50490, (await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync())).Number);
    }

    [Fact]
    public async Task References_are_checked_and_block_delete()
    {
        if (!db.Enabled) return;
        var role = (await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default))).Single(r => r.Code == RoleCodes.Customer).Id;
        var person = await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest { Kind = PersonKind.Natural, FirstName = "مرجع", LastName = "فرم‌ساز", RoleIds = [role] }, default));
        var d = new FormDefinition();
        var who = d.Add(FieldType.Person, "طرف", f => f.Required = true);
        var parent = await Publish("فرم مرجع تست", d);
        var parentCode = (await Design(s => s.GetAsync(parent, default))).Code;
        long bad = 99999999;
        Assert.Contains("دیگر وجود ندارد", (await Assert.ThrowsAsync<DomainException>(() => db.Run<FormRecordService, long>(s =>
            s.CreateAsync(parentCode, new SaveFormRecordRequest("1405/03/01", new FormValues { Fields = { [who.Key] = new() { RefId = bad, Title = "جعلی" } } }), default)))).Message);
        var record = await db.Run<FormRecordService, long>(s => s.CreateAsync(parentCode, new SaveFormRecordRequest("1405/03/01", new FormValues { Fields = { [who.Key] = new() { RefId = person, Title = "جعلی" } } }), default));
        Assert.Equal("مرجع فرم‌ساز", (await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default))).Values[who.Key].Title); // عنوان از خود داده

        d = new FormDefinition();
        var table = d.Add(FieldType.Table, "ردیف‌ها", f => f.Required = true);
        var link = d.AddTo(table.Columns, FieldType.CustomForm, "فرم مرجع", f => f.Source = parentCode);
        var child = await Publish("فرم وابسته تست", d);
        var childCode = (await Design(s => s.GetAsync(child, default))).Code;
        var found = Assert.Single(await db.Run<FormReferenceService, List<ReferenceDto>>(s => s.SearchAsync(FieldType.CustomForm, parentCode, "مرجع", default)));
        await db.Run<FormRecordService, long>(s => s.CreateAsync(childCode, new SaveFormRecordRequest("1405/03/02",
            new FormValues { Tables = { [table.Key] = [new FormRow { Cells = { [link.Key] = new() { RefId = found.Id } } }, new FormRow()] } }), default));
        Assert.Contains("فرم وابسته تست 000001", (await Assert.ThrowsAsync<DomainException>(() => db.Run<FormRecordService>(s => s.DeleteAsync(record, default)))).Message);

        // فرم بی‌رکورد حذف می‌شود مگر فرم دیگری به آن وصل باشد
        var spare = await Publish("فرم بی‌رکورد تست", FormTemplates.Build("payment"));
        var linked = new FormDefinition();
        var spareCode = (await Design(s => s.GetAsync(spare, default))).Code;
        linked.Add(FieldType.CustomForm, "پیوند", f => f.Source = spareCode);
        var holder = await Publish("فرم پیونددار تست", linked);
        Assert.Contains("فرم پیونددار تست", (await Assert.ThrowsAsync<DomainException>(() => db.Run<FormDesignService>(s => s.DeleteAsync(spare, default)))).Message);
        await db.Run<FormDesignService>(s => s.DeleteAsync(holder, default));
        await db.Run<FormDesignService>(s => s.DeleteAsync(spare, default));
    }

    [Fact]
    public async Task Every_form_has_its_own_permissions()
    {
        if (!db.Enabled) return;
        var d = new FormDefinition();
        var name = d.Add(FieldType.Text, "نام");
        var id = await Publish("فرم مجوز تست", d);
        var code = (await Design(s => s.GetAsync(id, default))).Code;
        Assert.Contains(await db.Run<FormCatalogService, List<PermissionDef>>(s => s.PermissionsAsync(default)), p => p.Key == $"ff.{code}.create" && p.Group == "فرم مجوز تست");
        var request = new SaveFormRecordRequest("1405/03/01", new FormValues { Fields = { [name.Key] = new() { Text = "x" } } });
        var record = await db.Run<FormRecordService, long>(s => s.CreateAsync(code, request, default));

        using var _ = TestAccess.As(new Restricted(5, FormPermission.Of(code, "view")));
        Assert.Contains(await db.Run<FormCatalogService, List<MenuFormDto>>(s => s.MenuAsync(default)), f => f.Code == code && !f.CanCreate);
        Assert.NotNull(await db.Run<FormRecordService, FormRecordDto>(s => s.GetAsync(record, default)));
        Assert.Contains("ایجاد", (await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<FormRecordService, long>(s => s.CreateAsync(code, request, default)))).Message);
        await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<FormRecordService>(s => s.DeleteAsync(record, default)));
        await Assert.ThrowsAsync<ForbiddenException>(() => Design(s => s.ListAsync(default)));
    }
}
