/* =====================================================================
   37 - وضعیت کاربر در برنامه: ترجیح‌ها و پیش‌نویس خودکار فرم‌ها

   هر ردیف مال یک کاربر و یک کلید (مسیر صفحه) است و فقط خود او می‌بیند:
     Kind 1 = ترجیح (مثلاً آخرین فیلتر یک گزارش)، Kind 2 = پیش‌نویس فرمی که هنوز ذخیره نشده.
   پیش‌نویس سند یا رکورد نیست: در هیچ گزارشی نمی‌آید، لاگ تغییرات ندارد و با ذخیره یا انصراف پاک می‌شود.
   شناسه کاربر از دیتابیس مرکزی است (کلید خارجی ندارد).
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE base.UserStates (
    UserId    INT           NOT NULL,
    Kind      TINYINT       NOT NULL,
    StateKey  VARCHAR(200)  NOT NULL,
    Title     NVARCHAR(200) NULL,
    Payload   NVARCHAR(MAX) NOT NULL,
    UpdatedAt DATETIME2(0)  NOT NULL,
    CONSTRAINT PK_UserStates PRIMARY KEY (UserId, Kind, StateKey),
    CONSTRAINT CK_UserStates_Kind CHECK (Kind IN (1, 2)),
    CONSTRAINT CK_UserStates_Json CHECK (ISJSON(Payload) = 1)
);
GO
