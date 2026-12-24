/* =====================================================================
   48 - فرم‌ساز (schema frm؛ طرح docs/custom-forms-design.md)

   - Forms: فرمی که خود شرکت طراحی می‌کند. طرح در حال ویرایش (DraftJson) تا «انتشار» روی کاربران اثری ندارد.
   - FormVersions: هر انتشار یک نسخه تغییرناپذیر؛ هر رکورد با نسخه‌ای که با آن ثبت شده باز می‌شود.
   - Records و RecordValues: داده فرم‌ها. مقدارها نوع‌دار و ردیفی‌اند (نه JSON) تا جستجو، گزارش و لاگ تغییرات هر فیلد ممکن باشد.
     RowNo = 0 فیلد سربرگ، از 1 ردیف جدول TableKey.
   - برنامه در زمان اجرا جدول نمی‌سازد؛ فرم تازه فقط داده است.
   - Code شناسه سراسری فرم است (در کلید مجوز ff.<code>.<action> دیتابیس مرکزی می‌آید) و عوض نمی‌شود.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE SCHEMA frm;
GO

CREATE TABLE frm.Forms (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Forms PRIMARY KEY,
    Code           VARCHAR(20)    NOT NULL CONSTRAINT UQ_Forms_Code UNIQUE,
    Title          NVARCHAR(100)  NOT NULL CONSTRAINT UQ_Forms_Title UNIQUE,
    MenuGroup      NVARCHAR(60)   NULL,
    [Description]  NVARCHAR(500)  NULL,
    IsActive       BIT            NOT NULL CONSTRAINT DF_Forms_Active DEFAULT (1),
    DraftJson      NVARCHAR(MAX)  NOT NULL CONSTRAINT CK_Forms_Draft CHECK (ISJSON(DraftJson) = 1),
    Revision       INT            NOT NULL CONSTRAINT DF_Forms_Revision DEFAULT (1),      -- با هر ذخیره طرح یکی بیشتر
    CurrentVersion INT            NULL,                                                   -- خالی = هنوز منتشر نشده
    CreatedBy      INT            NOT NULL,
    CreatedAt      DATETIME2(0)   NOT NULL,
    CONSTRAINT CK_Forms_Code CHECK (Code NOT LIKE '%[^a-z0-9]%')
);
GO

CREATE TABLE frm.FormVersions (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_FormVersions PRIMARY KEY,
    FormId         INT           NOT NULL CONSTRAINT FK_FormVersions_Form REFERENCES frm.Forms (Id),
    VersionNo      INT           NOT NULL,
    DefinitionJson NVARCHAR(MAX) NOT NULL CONSTRAINT CK_FormVersions_Json CHECK (ISJSON(DefinitionJson) = 1),
    PublishedBy    INT           NOT NULL,
    PublishedAt    DATETIME2(0)  NOT NULL,
    CONSTRAINT UQ_FormVersions_No UNIQUE (FormId, VersionNo)
);
GO

-- نسخه منتشرشده عوض نمی‌شود؛ رکوردهای ثبت‌شده به آن تکیه دارند
CREATE TRIGGER frm.trg_FormVersions_Immutable ON frm.FormVersions AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted) THROW 50490, N'نسخه منتشرشده فرم تغییر نمی‌کند؛ نسخه تازه منتشر کنید.', 1;
END;
GO

CREATE TABLE frm.Records (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_FormRecords PRIMARY KEY,
    FormId        INT           NOT NULL,
    VersionNo     INT           NOT NULL,
    RecordNo      INT           NOT NULL,
    RecordDate    DATE          NOT NULL,
    CreatedBy     INT           NOT NULL,
    CreatedByName NVARCHAR(150) NULL,
    CreatedAt     DATETIME2(0)  NOT NULL,
    UpdatedAt     DATETIME2(0)  NULL,
    CONSTRAINT FK_FormRecords_Version FOREIGN KEY (FormId, VersionNo) REFERENCES frm.FormVersions (FormId, VersionNo),
    CONSTRAINT UQ_FormRecords_No UNIQUE (FormId, RecordNo)
);
CREATE INDEX IX_FormRecords_Date ON frm.Records (FormId, RecordDate DESC, Id DESC);
GO

CREATE TABLE frm.RecordValues (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_FormRecordValues PRIMARY KEY,
    RecordId    BIGINT         NOT NULL CONSTRAINT FK_FormRecordValues_Record REFERENCES frm.Records (Id) ON DELETE CASCADE,
    TableKey    VARCHAR(10)    NULL,
    RowNo       INT            NOT NULL CONSTRAINT DF_FormRecordValues_Row DEFAULT (0),
    FieldKey    VARCHAR(10)    NOT NULL,
    FieldTitle  NVARCHAR(150)  NOT NULL,                    -- عنوان فیلد در زمان ثبت (تاریخچه و گزارش)
    TextValue   NVARCHAR(4000) NULL,                        -- متن، گزینه؛ برای فرم‌های برنامه: آدرس فرم
    NumberValue DECIMAL(28,6)  NULL,                        -- عدد، مبلغ، محاسبه، بله/خیر (1/0)
    DateValue   DATE           NULL,
    RefKind     VARCHAR(40)    NULL,                        -- Person، Item، ... یا form:<code>
    RefId       BIGINT         NULL,
    RefTitle    NVARCHAR(300)  NULL,
    CONSTRAINT CK_FormRecordValues_Row CHECK ((TableKey IS NULL AND RowNo = 0) OR (TableKey IS NOT NULL AND RowNo > 0)),
    CONSTRAINT CK_FormRecordValues_Ref CHECK ((RefId IS NULL AND RefKind IS NULL) OR (RefId IS NOT NULL AND RefKind IS NOT NULL))
);
CREATE UNIQUE INDEX UX_FormRecordValues_Cell ON frm.RecordValues (RecordId, TableKey, RowNo, FieldKey);
CREATE INDEX IX_FormRecordValues_Ref ON frm.RecordValues (RefKind, RefId) WHERE RefId IS NOT NULL;
GO

PRINT N'فرم‌ساز آماده شد.';
GO
