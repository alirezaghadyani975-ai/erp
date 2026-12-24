/* =====================================================================
   47 - چارت سازمانی (schema hr؛ طرح docs/org-chart-design.md)

   - اطلاعات پایه: نوع واحد (org_unit_type) و رده سازمانی (org_rank، ترتیب = بالا به پایین) در جدول پایه عمومی؛ شغل همان hr.Jobs.
   - واحد و پست «وضعیت تاریخ‌دار» دارند (OrgUnitStates و PositionStates): هر وضعیت از FromDate تا وضعیت بعدی یا EndDate خود واحد/پست
     معتبر است، پس چارت هر تاریخ گذشته همان می‌ماند.
   - پست بالاتر (ParentId) فقط وقتی پر می‌شود که با قاعده فرق دارد؛ قاعده: رئیس همان واحد، و برای رئیس واحد، رئیس نزدیک‌ترین واحد بالاتر.
   - انتصاب: 1 اصلی، 2 هم‌زمان (پست دوم)، 3 سرپرست موقت (در ظرفیت پست حساب نمی‌شود). هر کارمند در هر روز یک انتصاب اصلی.
   - جانشین: در بازه‌اش کارمند «نیست» و کارهایش به جانشین می‌رود.
   - اتصال کاربر برنامه (دیتابیس مرکزی) به کارمند: hr.Employees.UserId.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

/* ---------------- اطلاعات پایه ---------------- */
INSERT base.LookupCategories (Code, Title, IsTree, [Description], SortOrder) VALUES
    ('org_unit_type', N'نوع واحد سازمانی', 0, N'نوع واحدهای چارت سازمانی (معاونت، مدیریت، اداره، بخش، ...)', 9),
    ('org_rank',      N'رده سازمانی',      0, N'رده پست‌های چارت سازمانی؛ ترتیب از بالا به پایین است (مدیرعامل = ۱)', 10);

INSERT base.LookupItems (CategoryId, Title, SortOrder)
SELECT c.Id, v.Title, v.Sort
FROM base.LookupCategories c
JOIN (VALUES ('org_unit_type', N'شرکت', 1), ('org_unit_type', N'معاونت', 2), ('org_unit_type', N'مدیریت', 3), ('org_unit_type', N'اداره', 4),
             ('org_unit_type', N'بخش', 5), ('org_unit_type', N'شعبه', 6),
             ('org_rank', N'مدیرعامل', 1), ('org_rank', N'معاون', 2), ('org_rank', N'مدیر', 3), ('org_rank', N'رئیس', 4), ('org_rank', N'سرپرست', 5),
             ('org_rank', N'کارشناس', 6), ('org_rank', N'کارمند', 7), ('org_rank', N'کارگر', 8)) v (Code, Title, Sort) ON v.Code = c.Code;
GO

/* ---------------- واحد سازمانی ---------------- */
CREATE TABLE hr.OrgUnits (
    Id      INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_OrgUnits PRIMARY KEY,
    Code    NVARCHAR(20)  NOT NULL CONSTRAINT UQ_OrgUnits_Code UNIQUE,
    EndDate DATE          NULL,                                   -- آخرین روز فعالیت؛ خالی = ادامه دارد
    Notes   NVARCHAR(500) NULL
);

CREATE TABLE hr.OrgUnitStates (
    Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_OrgUnitStates PRIMARY KEY,
    OrgUnitId    INT           NOT NULL CONSTRAINT FK_OrgUnitStates_Unit REFERENCES hr.OrgUnits (Id) ON DELETE CASCADE,
    FromDate     DATE          NOT NULL,
    Title        NVARCHAR(150) NOT NULL,
    UnitTypeId   INT           NULL CONSTRAINT FK_OrgUnitStates_Type REFERENCES base.LookupItems (Id),
    ParentUnitId INT           NULL CONSTRAINT FK_OrgUnitStates_Parent REFERENCES hr.OrgUnits (Id),
    CostCenterId INT           NULL CONSTRAINT FK_OrgUnitStates_Center REFERENCES cost.CostCenters (Id),
    CONSTRAINT UQ_OrgUnitStates_From UNIQUE (OrgUnitId, FromDate),
    CONSTRAINT CK_OrgUnitStates_Self CHECK (ParentUnitId IS NULL OR ParentUnitId <> OrgUnitId)
);
CREATE INDEX IX_OrgUnitStates_Parent ON hr.OrgUnitStates (ParentUnitId);
GO

/* ---------------- پست سازمانی ---------------- */
CREATE TABLE hr.Positions (
    Id      INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Positions PRIMARY KEY,
    Code    NVARCHAR(20)   NOT NULL CONSTRAINT UQ_Positions_Code UNIQUE,
    EndDate DATE           NULL,
    Duties  NVARCHAR(2000) NULL                                   -- شرح وظایف
);

CREATE TABLE hr.PositionStates (
    Id               INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PositionStates PRIMARY KEY,
    PositionId       INT           NOT NULL CONSTRAINT FK_PositionStates_Position REFERENCES hr.Positions (Id) ON DELETE CASCADE,
    FromDate         DATE          NOT NULL,
    Title            NVARCHAR(150) NOT NULL,
    OrgUnitId        INT           NOT NULL CONSTRAINT FK_PositionStates_Unit REFERENCES hr.OrgUnits (Id),
    JobId            INT           NULL CONSTRAINT FK_PositionStates_Job REFERENCES hr.Jobs (Id),
    RankId           INT           NULL CONSTRAINT FK_PositionStates_Rank REFERENCES base.LookupItems (Id),
    ParentPositionId INT           NULL CONSTRAINT FK_PositionStates_Parent REFERENCES hr.Positions (Id),
    IsHead           BIT           NOT NULL CONSTRAINT DF_PositionStates_Head DEFAULT (0),   -- رئیس همان واحد
    Headcount        INT           NOT NULL CONSTRAINT DF_PositionStates_Count DEFAULT (1),  -- ظرفیت مصوب
    CONSTRAINT UQ_PositionStates_From UNIQUE (PositionId, FromDate),
    CONSTRAINT CK_PositionStates_Self CHECK (ParentPositionId IS NULL OR ParentPositionId <> PositionId),
    CONSTRAINT CK_PositionStates_Count CHECK (Headcount BETWEEN 1 AND 10000 AND (IsHead = 0 OR Headcount = 1))
);
CREATE INDEX IX_PositionStates_Unit ON hr.PositionStates (OrgUnitId);
CREATE INDEX IX_PositionStates_Parent ON hr.PositionStates (ParentPositionId);
GO

/* ---------------- انتصاب و جانشین ---------------- */
CREATE TABLE hr.Assignments (
    Id         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Assignments PRIMARY KEY,
    PositionId INT           NOT NULL CONSTRAINT FK_Assignments_Position REFERENCES hr.Positions (Id),
    EmployeeId INT           NOT NULL CONSTRAINT FK_Assignments_Employee REFERENCES hr.Employees (Id),
    Kind       TINYINT       NOT NULL CONSTRAINT CK_Assignments_Kind CHECK (Kind BETWEEN 1 AND 3),
    StartDate  DATE          NOT NULL,
    EndDate    DATE          NULL,                                -- آخرین روز؛ خالی = ادامه دارد
    Notes      NVARCHAR(300) NULL,
    CONSTRAINT CK_Assignments_Dates CHECK (EndDate IS NULL OR EndDate >= StartDate)
);
CREATE INDEX IX_Assignments_Position ON hr.Assignments (PositionId);
CREATE INDEX IX_Assignments_Employee ON hr.Assignments (EmployeeId);

CREATE TABLE hr.Substitutes (
    Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Substitutes PRIMARY KEY,
    EmployeeId   INT           NOT NULL CONSTRAINT FK_Substitutes_Employee REFERENCES hr.Employees (Id),
    SubstituteId INT           NOT NULL CONSTRAINT FK_Substitutes_Substitute REFERENCES hr.Employees (Id),
    StartDate    DATE          NOT NULL,
    EndDate      DATE          NULL,
    Reason       NVARCHAR(200) NULL,
    CONSTRAINT CK_Substitutes_Self  CHECK (EmployeeId <> SubstituteId),
    CONSTRAINT CK_Substitutes_Dates CHECK (EndDate IS NULL OR EndDate >= StartDate)
);
CREATE INDEX IX_Substitutes_Employee ON hr.Substitutes (EmployeeId);
GO

-- هر کارمند در هر روز فقط یک انتصاب اصلی
CREATE TRIGGER hr.trg_Assignments_Main ON hr.Assignments AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i JOIN hr.Assignments a ON a.EmployeeId = i.EmployeeId AND a.Id <> i.Id AND a.Kind = 1
               WHERE i.Kind = 1 AND a.StartDate <= ISNULL(i.EndDate, '99991231') AND i.StartDate <= ISNULL(a.EndDate, '99991231'))
        THROW 50480, N'این کارمند در همین بازه انتصاب اصلی دیگری دارد.', 1;
END;
GO

-- هر کارمند در هر روز فقط یک جانشین
CREATE TRIGGER hr.trg_Substitutes_Overlap ON hr.Substitutes AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i JOIN hr.Substitutes s ON s.EmployeeId = i.EmployeeId AND s.Id <> i.Id
               WHERE s.StartDate <= ISNULL(i.EndDate, '99991231') AND i.StartDate <= ISNULL(s.EndDate, '99991231'))
        THROW 50481, N'برای این کارمند در همین بازه جانشین دیگری تعیین شده است.', 1;
END;
GO

/* ---------------- کاربر برنامه ← کارمند ---------------- */
ALTER TABLE hr.Employees ADD UserId INT NULL;                     -- شناسه کاربر در دیتابیس مرکزی (sec.Users)
GO
CREATE UNIQUE INDEX UX_Employees_User ON hr.Employees (UserId) WHERE UserId IS NOT NULL;
GO

PRINT N'چارت سازمانی آماده شد.';
GO
