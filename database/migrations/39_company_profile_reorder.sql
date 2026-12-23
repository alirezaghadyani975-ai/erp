/* =====================================================================
   39 - مشخصات شرکت برای چاپ فرم‌ها، و نقطه سفارش کالا

   - base.CompanyProfile: یک ردیف (Id = 1) با نام، شناسه‌ها و نشانی شرکت؛ سربرگ فاکتور فروش و فرم‌های چاپی از همین می‌آید.
     تا وقتی ثبت نشده باشد نام شرکت از کاتالوگ مرکزی چاپ می‌شود. نشان (لوگو) جداست تا در لاگ تغییرات نیاید.
   - inv.Items.MinStock: نقطه سفارش (واحد خود کالا)؛ جمع موجودی همه انبارها با آن سنجیده می‌شود. NULL = کنترل نمی‌شود.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE base.CompanyProfile (
    Id             INT            NOT NULL CONSTRAINT PK_CompanyProfile PRIMARY KEY CONSTRAINT CK_CompanyProfile_One CHECK (Id = 1),
    Name           NVARCHAR(200)  NOT NULL,
    NationalId     VARCHAR(11)    NULL,      -- شناسه ملی (۱۱ رقم) یا کد ملی (۱۰ رقم)
    EconomicCode   VARCHAR(14)    NULL,
    RegistrationNo NVARCHAR(20)   NULL,
    CityId         INT            NULL CONSTRAINT FK_CompanyProfile_City REFERENCES base.LookupItems (Id),
    Address        NVARCHAR(500)  NULL,
    PostalCode     VARCHAR(10)    NULL,
    Phone          VARCHAR(20)    NULL,
    InvoiceNote    NVARCHAR(500)  NULL       -- متن پایین فاکتور فروش (شماره حساب، شرایط، ...)
);
GO

CREATE TABLE base.CompanyLogo (
    CompanyId   INT            NOT NULL CONSTRAINT PK_CompanyLogo PRIMARY KEY CONSTRAINT FK_CompanyLogo_Profile REFERENCES base.CompanyProfile (Id) ON DELETE CASCADE,
    ContentType VARCHAR(50)    NOT NULL,
    Content     VARBINARY(MAX) NOT NULL,
    CONSTRAINT CK_CompanyLogo_Size CHECK (DATALENGTH(Content) BETWEEN 1 AND 524288)   -- حداکثر ۵۱۲ کیلوبایت
);
GO

ALTER TABLE inv.Items ADD MinStock DECIMAL(24,6) NULL CONSTRAINT CK_Items_MinStock CHECK (MinStock > 0);
GO
