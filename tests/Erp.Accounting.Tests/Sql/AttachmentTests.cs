using Erp.Accounting.Application.FiscalYears;
using Erp.Accounting.Application.Vouchers;
using Erp.BaseData.Application.Attachments;
using Erp.BaseData.Application.Persons;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.Data.SqlClient;

namespace Erp.Accounting.Tests.Sql;

/// <summary>پیوست فایل فرم‌ها (base.Attachments).</summary>
[Collection(SqlCollection.Name)]
public class AttachmentTests(SqlFixture db)
{
    private static async Task<int> Sql(string sql)
    {
        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand(sql, c);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    [Fact]
    public async Task File_is_attached_logged_under_its_form_and_removed_with_it()
    {
        if (!db.Enabled) return;
        var year = await db.Run<FiscalYearService, short>(s => s.CreateAsync(1396, 1, default));
        var voucher = await db.Run<VoucherService, long>(s => s.CreateAsync(new SaveVoucherRequest(year, "1396/02/01", "پیوست", []), default));
        byte[] content = [.. Enumerable.Range(0, 5000).Select(i => (byte)i)];
        Task<int> Add(string name, byte[] bytes) => db.Run<RecordAttachmentService, int>(s => s.AddAsync("Voucher", voucher, name, bytes, default));

        var id = await Add(@"C:\scan\فاکتور.PDF", content);
        var second = await Add("رسید.jpg", content);
        var list = await db.Run<RecordAttachmentService, List<RecordAttachmentDto>>(s => s.ListAsync("Voucher", voucher, default));
        Assert.Equal(["فاکتور.PDF", "رسید.jpg"], list.Select(a => a.FileName));
        Assert.True(list[0] is { ContentType: "application/pdf", SizeBytes: 5000, UploadedBy: "test", CanPreview: true });
        var file = await db.Run<RecordAttachmentService, AttachmentFile>(s => s.GetAsync(id, default));
        Assert.Equal(content, file.Content);

        await Assert.ThrowsAsync<DomainException>(() => Add("a.html", content));
        await Assert.ThrowsAsync<DomainException>(() => Add("بدون پسوند", content));
        await Assert.ThrowsAsync<DomainException>(() => Add("empty.pdf", []));

        await db.Run<RecordAttachmentService>(s => s.DeleteAsync(second, default));
        Assert.Equal(3, await Sql($"SELECT COUNT(*) FROM audit.ChangeLog WHERE EntityName = 'Attachment' AND ParentEntity = 'Voucher' AND ParentId = {voucher}"));

        await db.Run<VoucherService>(s => s.DeleteAsync(voucher, default));
        Assert.Equal(0, await Sql($"SELECT COUNT(*) FROM base.Attachments WHERE EntityName = 'Voucher' AND EntityId = {voucher}"));
        Assert.Equal(0, await Sql($"SELECT COUNT(*) FROM base.AttachmentContents WHERE AttachmentId IN ({id}, {second})"));
    }

    [Fact]
    public async Task Form_access_decides_about_its_attachments()
    {
        if (!db.Enabled) return;
        // FakeRecordAccess: فرم «Hidden» برای کاربر دیدنی نیست و پیوست «ReadOnly» حذف نمی‌شود
        await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<RecordAttachmentService, List<RecordAttachmentDto>>(s => s.ListAsync("Hidden", 1, default)));
        await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<RecordAttachmentService, int>(s => s.AddAsync("Hidden", 1, "a.pdf", [1], default)));
        var id = await db.Run<RecordAttachmentService, int>(s => s.AddAsync("ReadOnly", 1, "a.pdf", [1], default));
        await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<RecordAttachmentService>(s => s.DeleteAsync(id, default)));
        await Sql("DELETE base.Attachments WHERE EntityName = 'ReadOnly'; SELECT 0");
    }
}

internal sealed class FakeRecordAccess : IRecordAccess
{
    public Task DemandAsync(string entity, long id, RecordAction action, CancellationToken ct) =>
        entity == "Hidden" || (entity == "ReadOnly" && action == RecordAction.Detach) ? throw new ForbiddenException("مجاز نیست.") : Task.CompletedTask;
}
