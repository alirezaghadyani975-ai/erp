/* =====================================================================
   38 - پیوست فایل برای فرم‌ها (اسکن فاکتور، رسید بانکی، قرارداد، نقشه و ...)

   - هر پیوست با نام موجودیت (همان نام لاگ تغییرات، مثلاً Payment) و شناسه رکورد به فرمش وصل است؛ کلید خارجی ندارد
     و با حذف فرم در همان تراکنش پاک می‌شود (AuditInterceptor). شناسه رکورد حذف‌شده دوباره استفاده نمی‌شود.
   - محتوای فایل در جدول جداست تا فهرست پیوست‌ها سبک بماند.
   - مدارک شخص مثل قبل در base.PersonAttachments است.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE base.Attachments (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Attachments PRIMARY KEY,
    EntityName     VARCHAR(50)    NOT NULL,
    EntityId       BIGINT         NOT NULL,
    FileName       NVARCHAR(260)  NOT NULL,
    ContentType    VARCHAR(100)   NOT NULL,
    SizeBytes      INT            NOT NULL,
    UploadedAt     DATETIME2(0)   NOT NULL,
    UploadedBy     INT            NOT NULL,          -- کاربر دیتابیس مرکزی
    UploadedByName NVARCHAR(50)   NULL,
    CONSTRAINT CK_Attachments_Size CHECK (SizeBytes BETWEEN 1 AND 10485760)   -- حداکثر ۱۰ مگابایت
);
CREATE INDEX IX_Attachments_Entity ON base.Attachments (EntityName, EntityId);
GO

CREATE TABLE base.AttachmentContents (
    AttachmentId INT            NOT NULL CONSTRAINT PK_AttachmentContents PRIMARY KEY
                                CONSTRAINT FK_AttachmentContents_Attachment REFERENCES base.Attachments (Id) ON DELETE CASCADE,
    Content      VARBINARY(MAX) NOT NULL
);
GO
