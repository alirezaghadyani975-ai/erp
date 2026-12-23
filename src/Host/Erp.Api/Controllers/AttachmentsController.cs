using Erp.BaseData.Application.Attachments;
using Erp.BaseData.Domain.Attachments;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>پیوست فرم‌ها</summary>
[ApiController]
[Route("api/attachments")]
public class AttachmentsController(RecordAttachmentService service) : ControllerBase
{
    /// <summary>دریافت فایل؛ با view=true عکس و PDF در خود مرورگر باز می‌شود.</summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, [FromQuery] bool view, CancellationToken ct)
    {
        var file = await service.GetAsync(id, ct);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, no-store";
        return view && Attachment.CanPreview(file.ContentType)
            ? File(file.Content, file.ContentType)
            : File(file.Content, file.ContentType, file.FileName);
    }
}
