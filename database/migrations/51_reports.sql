/* =====================================================================
   51 - گزارش‌ساز (طرح docs/report-builder-design.md)

   - frm.Reports: گزارش‌هایی که خود شرکت می‌سازد: با ویزارد روی منابع آماده، با SELECT، یا با روال (stored procedure). طرح یک JSON است و
     Revision با هر ذخیره یکی بیشتر می‌شود (نشانه تغییر در لاگ). IsActive = در منو و برای کاربران باز است.
   - Code شناسه سراسری گزارش است (کلید مجوز rr.<code>.view در دیتابیس مرکزی) و عوض نمی‌شود.
   - schema rep: جای روال‌هایی که مشاور شرکت با SSMS می‌نویسد. برنامه فقط روال‌های همین schema را اجرا می‌کند، با کاربر بسته erp_query و در
     تراکنشی که همیشه برگردانده می‌شود؛ پس روال گزارش چیزی را عوض نمی‌کند. روالی که جای دیگری است: ALTER SCHEMA rep TRANSFER dbo.نام
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE frm.Reports (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Reports PRIMARY KEY,
    Code           VARCHAR(20)    NOT NULL CONSTRAINT UQ_Reports_Code UNIQUE,
    Title          NVARCHAR(100)  NOT NULL CONSTRAINT UQ_Reports_Title UNIQUE,
    MenuGroup      NVARCHAR(60)   NULL,
    [Description]  NVARCHAR(500)  NULL,
    DefinitionJson NVARCHAR(MAX)  NOT NULL CONSTRAINT CK_Reports_Json CHECK (ISJSON(DefinitionJson) = 1),
    Revision       INT            NOT NULL CONSTRAINT DF_Reports_Revision DEFAULT (1),
    IsActive       BIT            NOT NULL CONSTRAINT DF_Reports_Active DEFAULT (0),
    CreatedBy      INT            NOT NULL,
    CreatedAt      DATETIME2(0)   NOT NULL,
    CONSTRAINT CK_Reports_Code CHECK (Code NOT LIKE '%[^a-z0-9]%')
);
GO

CREATE SCHEMA rep AUTHORIZATION dbo;
GO
GRANT EXECUTE ON SCHEMA::rep TO erp_query;
GO

PRINT N'گزارش‌ساز آماده شد.';
GO
