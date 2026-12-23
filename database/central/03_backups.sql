/* =====================================================================
   دیتابیس مرکزی (ErpCentral) - 03: پشتیبان‌گیری از داخل برنامه

   - sec.BackupSettings: یک ردیف (Id = 1)؛ Folder خالی = پوشه پیش‌فرض پشتیبان SQL Server. مسیر روی خود سرور SQL است.
   - sec.Backups: سابقه هر پشتیبان (هر دیتابیس یک ردیف). پشتیبان خودکار هر روز فایل همان روز هفته را بازنویسی می‌کند
     و اولین پشتیبان هر ماه در فایل همان ماه هم می‌ماند؛ پس فایل‌ها بی‌حد زیاد نمی‌شوند.
   ===================================================================== */
CREATE TABLE sec.BackupSettings (
    Id        TINYINT       NOT NULL CONSTRAINT PK_BackupSettings PRIMARY KEY CONSTRAINT CK_BackupSettings_One CHECK (Id = 1),
    IsEnabled BIT           NOT NULL,
    [Hour]    TINYINT       NOT NULL CONSTRAINT CK_BackupSettings_Hour CHECK ([Hour] BETWEEN 0 AND 23),
    Folder    NVARCHAR(200) NULL
);
INSERT sec.BackupSettings (Id, IsEnabled, [Hour]) VALUES (1, 0, 22);
GO

CREATE TABLE sec.Backups (
    Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Backups PRIMARY KEY,
    DatabaseName NVARCHAR(128)  NOT NULL,
    FilePath     NVARCHAR(400)  NOT NULL,
    StartedAt    DATETIME2(0)   NOT NULL,
    FinishedAt   DATETIME2(0)   NOT NULL,
    SizeBytes    BIGINT         NULL,
    Error        NVARCHAR(500)  NULL,          -- NULL = موفق
    IsAutomatic  BIT            NOT NULL,
    UserName     NVARCHAR(50)   NULL
);
CREATE INDEX IX_Backups_Started ON sec.Backups (StartedAt DESC);
GO
