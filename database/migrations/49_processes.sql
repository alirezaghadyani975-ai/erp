/* =====================================================================
   49 - فرایندساز، کارتابل، پرس‌وجو و وب‌سرویس (طرح docs/process-design.md)

   - frm.Queries: پرس‌وجوهای SQL که مشاور شرکت می‌نویسد و دکمه‌ها و فرایندها صدایشان می‌زنند. متن SQL هرگز با حساب برنامه اجرا نمی‌شود؛
     با کاربر erp_query (بدون لاگین، فقط خواندن همین دیتابیس) اجرا می‌شود و چیزی را نمی‌تواند تغییر دهد.
   - frm.Connections: وب‌سرویس بیرونی (پیامک، سامانه دیگر). کلید محرمانه رمزشده است و پرس‌وجوها این جدول را نمی‌بینند.
   - wf.Processes / ProcessVersions: طرح فرایند مثل فرم‌ساز نسخه‌دار است و نسخه منتشرشده عوض نمی‌شود؛ کار در جریان با نسخه خودش تمام می‌شود.
   - wf.Instances: یک بار اجرای فرایند روی یک رکورد (FormRecord یا فرم خود برنامه). روی هر رکورد در هر لحظه یک فرایند در جریان است.
   - wf.Tokens: جایی که کار الان هست (در مسیر موازی چند تا). wf.Tasks و TaskUsers: کارتابل. wf.Events: سرگذشت. wf.Notices: اعلان به کاربر.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE frm.Queries (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_FormQueries PRIMARY KEY,
    Code          VARCHAR(20)    NOT NULL CONSTRAINT UQ_FormQueries_Code UNIQUE,
    Title         NVARCHAR(100)  NOT NULL CONSTRAINT UQ_FormQueries_Title UNIQUE,
    [Description] NVARCHAR(500)  NULL,
    SqlText       NVARCHAR(MAX)  NOT NULL,
    ShapeJson     NVARCHAR(MAX)  NOT NULL CONSTRAINT CK_FormQueries_Shape CHECK (ISJSON(ShapeJson) = 1),  -- ورودی‌ها و ستون‌های خروجی
    IsActive      BIT            NOT NULL CONSTRAINT DF_FormQueries_Active DEFAULT (1),
    CreatedBy     INT            NOT NULL,
    CreatedAt     DATETIME2(0)   NOT NULL,
    CONSTRAINT CK_FormQueries_Code CHECK (Code NOT LIKE '%[^a-z0-9]%')
);
GO

CREATE TABLE frm.Connections (
    Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_FormConnections PRIMARY KEY,
    Code        VARCHAR(20)     NOT NULL CONSTRAINT UQ_FormConnections_Code UNIQUE,
    Title       NVARCHAR(100)   NOT NULL CONSTRAINT UQ_FormConnections_Title UNIQUE,
    BaseUrl     NVARCHAR(300)   NOT NULL,
    HeaderName  VARCHAR(60)     NULL,                       -- سربرگ احراز هویت، مثلاً Authorization
    SecretData  NVARCHAR(2000)  NULL,                       -- مقدار سربرگ، رمزشده با کلیدهای برنامه
    IsActive    BIT             NOT NULL CONSTRAINT DF_FormConnections_Active DEFAULT (1),
    CONSTRAINT CK_FormConnections_Url CHECK (BaseUrl LIKE 'http://%' OR BaseUrl LIKE 'https://%'),
    CONSTRAINT CK_FormConnections_Code CHECK (Code NOT LIKE '%[^a-z0-9]%')
);
GO

CREATE SCHEMA wf;
GO

CREATE TABLE wf.Processes (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Processes PRIMARY KEY,
    Code           VARCHAR(20)    NOT NULL CONSTRAINT UQ_Processes_Code UNIQUE,
    Title          NVARCHAR(100)  NOT NULL CONSTRAINT UQ_Processes_Title UNIQUE,
    [Description]  NVARCHAR(500)  NULL,
    Subject        VARCHAR(50)    NOT NULL,                 -- form:<کد فرم شرکت> یا نام فرم برنامه (Quote، Payment، ...)
    IsActive       BIT            NOT NULL CONSTRAINT DF_Processes_Active DEFAULT (1),
    DraftJson      NVARCHAR(MAX)  NOT NULL CONSTRAINT CK_Processes_Draft CHECK (ISJSON(DraftJson) = 1),
    Revision       INT            NOT NULL CONSTRAINT DF_Processes_Revision DEFAULT (1),
    CurrentVersion INT            NULL,
    CreatedBy      INT            NOT NULL,
    CreatedAt      DATETIME2(0)   NOT NULL
);
CREATE INDEX IX_Processes_Subject ON wf.Processes (Subject, IsActive);
GO

CREATE TABLE wf.ProcessVersions (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProcessVersions PRIMARY KEY,
    ProcessId      INT            NOT NULL CONSTRAINT FK_ProcessVersions_Process REFERENCES wf.Processes (Id),
    VersionNo      INT            NOT NULL,
    DefinitionJson NVARCHAR(MAX)  NOT NULL CONSTRAINT CK_ProcessVersions_Json CHECK (ISJSON(DefinitionJson) = 1),
    PublishedBy    INT            NOT NULL,
    PublishedAt    DATETIME2(0)   NOT NULL,
    CONSTRAINT UQ_ProcessVersions UNIQUE (ProcessId, VersionNo)
);
GO

CREATE TRIGGER wf.trg_ProcessVersions_Immutable ON wf.ProcessVersions AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted) THROW 50491, N'نسخه منتشرشده فرایند تغییر نمی‌کند؛ نسخه تازه منتشر کنید.', 1;
END;
GO

CREATE TABLE wf.Instances (
    Id              BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Instances PRIMARY KEY,
    ProcessId       INT            NOT NULL,
    VersionNo       INT            NOT NULL,
    EntityName      VARCHAR(50)    NOT NULL,
    EntityId        BIGINT         NOT NULL,
    Title           NVARCHAR(300)  NOT NULL,                -- «درخواست خرید 000012»
    StartedBy       INT            NOT NULL,
    StartedByName   NVARCHAR(150)  NULL,
    RequesterId     INT            NULL,                    -- hr.Employees؛ مسیر چارت از او شروع می‌شود
    StartedAt       DATETIME2(0)   NOT NULL,
    [Status]        TINYINT        NOT NULL CONSTRAINT CK_Instances_Status CHECK ([Status] IN (1, 2, 3)),   -- 1 در جریان، 2 تمام‌شده، 3 لغوشده
    ResultKind      TINYINT        NULL CONSTRAINT CK_Instances_Result CHECK (ResultKind IN (1, 2, 3)),     -- 1 تأیید، 2 رد، 3 بی‌طرف
    ResultTitle     NVARCHAR(100)  NULL,
    EndedAt         DATETIME2(0)   NULL,
    DataJson        NVARCHAR(MAX)  NULL CONSTRAINT CK_Instances_Data CHECK (DataJson IS NULL OR ISJSON(DataJson) = 1),
    LocksRecord     BIT            NOT NULL CONSTRAINT DF_Instances_Locks DEFAULT (0),  -- بعد از پایان هم رکورد قفل بماند
    ParentTokenId   BIGINT         NULL,                    -- فرایند زیرمجموعه: توکنی که منتظر پایان این است
    Error           NVARCHAR(1000) NULL,                    -- آخرین خطای کار زمان‌بندی‌شده
    CONSTRAINT FK_Instances_Version FOREIGN KEY (ProcessId, VersionNo) REFERENCES wf.ProcessVersions (ProcessId, VersionNo),
    CONSTRAINT CK_Instances_End CHECK (([Status] = 1 AND EndedAt IS NULL) OR ([Status] <> 1 AND EndedAt IS NOT NULL))
);
CREATE UNIQUE INDEX UX_Instances_Running ON wf.Instances (EntityName, EntityId) WHERE [Status] = 1;
CREATE INDEX IX_Instances_Entity ON wf.Instances (EntityName, EntityId, Id DESC);
CREATE INDEX IX_Instances_Starter ON wf.Instances (StartedBy, Id DESC);
CREATE INDEX IX_Instances_Process ON wf.Instances (ProcessId, StartedAt DESC);
GO

CREATE TABLE wf.Tokens (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Tokens PRIMARY KEY,
    InstanceId  BIGINT         NOT NULL CONSTRAINT FK_Tokens_Instance REFERENCES wf.Instances (Id) ON DELETE CASCADE,
    NodeKey     VARCHAR(10)    NOT NULL,
    FromKey     VARCHAR(10)    NULL,                        -- از کدام مرحله آمده (خط رفته در نقشه)؛ خالی = شروع
    [Status]    TINYINT        NOT NULL CONSTRAINT CK_Tokens_Status CHECK ([Status] IN (1, 2, 3)),          -- 1 اینجاست، 2 گذشته، 3 لغو
    EnteredAt   DATETIME2(0)   NOT NULL,
    LeftAt      DATETIME2(0)   NULL,
    DueAt       DATETIME2(0)   NULL                         -- مرحله انتظار: زمان ادامه
);
CREATE INDEX IX_Tokens_Instance ON wf.Tokens (InstanceId, [Status]);
CREATE INDEX IX_Tokens_Active ON wf.Tokens ([Status], DueAt) INCLUDE (InstanceId, NodeKey) WHERE [Status] = 1;
ALTER TABLE wf.Instances ADD CONSTRAINT FK_Instances_ParentToken FOREIGN KEY (ParentTokenId) REFERENCES wf.Tokens (Id);
GO

CREATE TABLE wf.Tasks (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Tasks PRIMARY KEY,
    InstanceId    BIGINT         NOT NULL CONSTRAINT FK_Tasks_Instance REFERENCES wf.Instances (Id) ON DELETE CASCADE,
    TokenId       BIGINT         NOT NULL CONSTRAINT FK_Tasks_Token REFERENCES wf.Tokens (Id),
    NodeKey       VARCHAR(10)    NOT NULL,
    Title         NVARCHAR(150)  NOT NULL,
    OrderNo       INT            NOT NULL,                  -- در تأیید نوبتی
    [Status]      TINYINT        NOT NULL CONSTRAINT CK_Tasks_Status CHECK ([Status] IN (0, 1, 2, 3)),      -- 0 منتظر نوبت، 1 باز، 2 انجام‌شده، 3 لغو
    [Role]        NVARCHAR(200)  NULL,                      -- پست یا عنوان مسئول
    CreatedAt     DATETIME2(0)   NOT NULL,
    OpenedAt      DATETIME2(0)   NULL,
    DueAt         DATETIME2(0)   NULL,
    LateAt        DATETIME2(0)   NULL,                      -- زمانی که کار مهلت‌گذشته (یادآوری/ارجاع) انجام شد
    DoneAt        DATETIME2(0)   NULL,
    DoneBy        INT            NULL,
    DoneByName    NVARCHAR(150)  NULL,
    OutcomeKey    VARCHAR(10)    NULL,
    OutcomeTitle  NVARCHAR(100)  NULL,
    Note          NVARCHAR(2000) NULL
);
CREATE INDEX IX_Tasks_Instance ON wf.Tasks (InstanceId, [Status]);
CREATE INDEX IX_Tasks_Open ON wf.Tasks ([Status], DueAt) INCLUDE (InstanceId) WHERE [Status] = 1;
CREATE INDEX IX_Tasks_Done ON wf.Tasks (DoneBy, DoneAt DESC) WHERE DoneBy IS NOT NULL;
CREATE INDEX IX_Tasks_Token ON wf.Tasks (TokenId);
GO

CREATE TABLE wf.TaskUsers (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_TaskUsers PRIMARY KEY,
    TaskId      BIGINT         NOT NULL CONSTRAINT FK_TaskUsers_Task REFERENCES wf.Tasks (Id) ON DELETE CASCADE,
    EmployeeId  INT            NULL CONSTRAINT FK_TaskUsers_Employee REFERENCES hr.Employees (Id),
    UserId      INT            NULL,                        -- کاربر دیتابیس مرکزی؛ برای کارمند بی‌کاربر خالی است
    [Name]      NVARCHAR(150)  NOT NULL,
    Kind        TINYINT        NOT NULL,                    -- 1 مسئول، 2 سرپرست موقت، 3 جانشین، 4 ارجاع، 5 پله بالاتر (مهلت گذشته)
    CONSTRAINT CK_TaskUsers_Who CHECK (EmployeeId IS NOT NULL OR UserId IS NOT NULL)
);
CREATE INDEX IX_TaskUsers_Task ON wf.TaskUsers (TaskId);
CREATE INDEX IX_TaskUsers_User ON wf.TaskUsers (UserId, TaskId);
CREATE INDEX IX_TaskUsers_Employee ON wf.TaskUsers (EmployeeId, TaskId);
GO

CREATE TABLE wf.Events (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Events PRIMARY KEY,
    InstanceId  BIGINT         NOT NULL CONSTRAINT FK_Events_Instance REFERENCES wf.Instances (Id) ON DELETE CASCADE,
    [At]        DATETIME2(0)   NOT NULL,
    Kind        TINYINT        NOT NULL,                    -- 1 شروع، 2 انجام کار، 3 خودکار، 4 ارجاع/جابه‌جایی، 5 مهلت، 6 پایان، 7 لغو، 8 یادداشت
    NodeKey     VARCHAR(10)    NULL,
    UserId      INT            NULL,
    UserName    NVARCHAR(150)  NULL,
    [Text]      NVARCHAR(1000) NOT NULL,
    Note        NVARCHAR(2000) NULL
);
CREATE INDEX IX_Events_Instance ON wf.Events (InstanceId, Id);
GO

CREATE TABLE wf.Notices (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Notices PRIMARY KEY,
    UserId      INT            NOT NULL,
    InstanceId  BIGINT         NULL CONSTRAINT FK_Notices_Instance REFERENCES wf.Instances (Id) ON DELETE CASCADE,
    [Text]      NVARCHAR(500)  NOT NULL,
    Url         NVARCHAR(300)  NULL,
    CreatedAt   DATETIME2(0)   NOT NULL,
    ReadAt      DATETIME2(0)   NULL
);
CREATE INDEX IX_Notices_User ON wf.Notices (UserId, ReadAt, Id DESC);
CREATE INDEX IX_Notices_Instance ON wf.Notices (InstanceId);
GO

-- کاربر بدون لاگین برای اجرای پرس‌وجوها: فقط خواندن همین دیتابیس (نه دیتابیس مرکزی، نه نوشتن، نه اجرای روال)
IF DATABASE_PRINCIPAL_ID('erp_query') IS NULL CREATE USER erp_query WITHOUT LOGIN;
GO
ALTER ROLE db_datareader ADD MEMBER erp_query;
DENY SELECT ON OBJECT::frm.Connections TO erp_query;
DENY SELECT ON OBJECT::base.UserStates TO erp_query;
GO

PRINT N'فرایندساز آماده شد.';
GO
