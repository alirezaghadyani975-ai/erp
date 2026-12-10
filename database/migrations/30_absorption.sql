/* =====================================================================
   30 - جذب دستمزد و سربار تولید (docs/absorption-design.md)

   - pay.Attendance.PresenceHours: ساعت حضور فیزیکی ماه هر کارمند (ورود ماهانه در کارکرد حقوق).
   - cost.LaborRateRuns / LaborRates: سه نرخ ساعتی دستمزد مستقیم هر کارمند در هر ماه (حقوقی، حضور، زمان تولید)
     و نرخ انتخابی ماه (Basis) که محاسبه بهای تمام‌شده با آن جذب می‌کند.
   - cost.ServiceBases / ServiceBaseLines: مبنای تسهیم مراکز خدماتی؛ مقدار مبنا برای هر مرکز گیرنده از تاریخ اثر.
   - cost.AllocationSheets (+ Centers، Flows): جدول تسهیم یک‌طرفه برای یک بازه (یک یا چند ماه)، ذخیره‌شده.
   - cost.OverheadRates: نرخ جذب سربار هر مرکز تولیدی در هر ماه (از یک جدول تسهیم) که محاسبه بها با آن جذب می‌کند.
   - تغییر نرخ‌ها اجرای بهای تمام‌شده همان ماه و بعد را «نیازمند محاسبه دوباره» می‌کند (ماه دائم‌شده تغییر نمی‌پذیرد).
   - الگوی inv_cost: رسید تولید (بدهکار موجودی محصول/ضایعات)، جذب دستمزد ۷۶۰۲ و جذب سربار ۷۶۰۳ (بستانکار).
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

ALTER TABLE pay.Attendance ADD PresenceHours DECIMAL(9,2) NULL
    CONSTRAINT CK_Attendance_Presence CHECK (PresenceHours IS NULL OR PresenceHours >= 0);
GO

/* ---------------- نرخ ساعتی دستمزد مستقیم ---------------- */
CREATE TABLE cost.LaborRateRuns (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_LaborRateRuns PRIMARY KEY,
    FiscalPeriodId INT           NOT NULL CONSTRAINT UQ_LaborRateRuns_Period UNIQUE
                                 CONSTRAINT FK_LaborRateRuns_Period REFERENCES fin.FiscalPeriods (Id),
    Basis          TINYINT       NOT NULL CONSTRAINT DF_LaborRateRuns_Basis DEFAULT (3)
                                 CONSTRAINT CK_LaborRateRuns_Basis CHECK (Basis BETWEEN 1 AND 3), -- ۱ حقوقی، ۲ حضور، ۳ زمان تولید
    ComputedBy     INT           NOT NULL,
    ComputedAt     DATETIME2(0)  NOT NULL,
    Notes          NVARCHAR(500) NULL
);
GO

CREATE TABLE cost.LaborRates (
    RunId           INT           NOT NULL CONSTRAINT FK_LaborRates_Run REFERENCES cost.LaborRateRuns (Id) ON DELETE CASCADE,
    EmployeeId      INT           NOT NULL CONSTRAINT FK_LaborRates_Employee REFERENCES hr.Employees (Id),
    ProductionShare DECIMAL(5,2)  NOT NULL,   -- درصد سهم مراکز تولیدی در تقسیم کارکرد
    Cost            DECIMAL(18,0) NOT NULL,
    PayrollHours    DECIMAL(12,2) NOT NULL,
    PresenceHours   DECIMAL(12,2) NULL,
    ProductionHours DECIMAL(12,2) NOT NULL,
    PayrollRate     DECIMAL(18,2) NULL,
    PresenceRate    DECIMAL(18,2) NULL,
    ProductionRate  DECIMAL(18,2) NULL,
    CONSTRAINT PK_LaborRates PRIMARY KEY (RunId, EmployeeId)
);
GO

/* ---------------- مبنای تسهیم مراکز خدماتی ---------------- */
CREATE TABLE cost.ServiceBases (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ServiceBases PRIMARY KEY,
    CenterId      INT           NOT NULL CONSTRAINT FK_ServiceBases_Center REFERENCES cost.CostCenters (Id),
    EffectiveDate DATE          NOT NULL,
    BaseId        INT           NULL CONSTRAINT FK_ServiceBases_Base REFERENCES base.LookupItems (Id),
    Notes         NVARCHAR(500) NULL,
    CONSTRAINT UQ_ServiceBases UNIQUE (CenterId, EffectiveDate)
);
GO

CREATE TABLE cost.ServiceBaseLines (
    ServiceBaseId  INT           NOT NULL CONSTRAINT FK_ServiceBaseLines_Base REFERENCES cost.ServiceBases (Id) ON DELETE CASCADE,
    TargetCenterId INT           NOT NULL CONSTRAINT FK_ServiceBaseLines_Target REFERENCES cost.CostCenters (Id),
    Quantity       DECIMAL(18,4) NOT NULL CONSTRAINT CK_ServiceBaseLines_Qty CHECK (Quantity > 0),
    CONSTRAINT PK_ServiceBaseLines PRIMARY KEY (ServiceBaseId, TargetCenterId)
);
GO

/* ---------------- جدول تسهیم ---------------- */
CREATE TABLE cost.AllocationSheets (
    Id         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AllocationSheets PRIMARY KEY,
    Title      NVARCHAR(200) NOT NULL,
    FromDate   DATE          NOT NULL,
    ToDate     DATE          NOT NULL,
    ComputedBy INT           NOT NULL,
    ComputedAt DATETIME2(0)  NOT NULL,
    Notes      NVARCHAR(500) NULL,
    CONSTRAINT CK_AllocationSheets_Dates CHECK (FromDate <= ToDate)
);
GO

CREATE TABLE cost.AllocationSheetCenters (
    SheetId         INT           NOT NULL CONSTRAINT FK_ASC_Sheet REFERENCES cost.AllocationSheets (Id) ON DELETE CASCADE,
    CenterId        INT           NOT NULL CONSTRAINT FK_ASC_Center REFERENCES cost.CostCenters (Id),
    [Function]      TINYINT       NOT NULL,
    AllocationOrder SMALLINT      NULL,
    DirectCost      DECIMAL(18,0) NOT NULL,
    ReceivedCost    DECIMAL(18,0) NOT NULL,
    AllocatedCost   DECIMAL(18,0) NOT NULL,   -- تسهیم‌شده به مراکز دیگر
    Basis           TINYINT       NULL,       -- مبنای جذب مرکز تولیدی: ۱ نفر-ساعت، ۲ ماشین-ساعت، ۳ مقدار تولید
    BaseQuantity    DECIMAL(18,4) NULL,
    Rate            DECIMAL(18,4) NULL,
    CONSTRAINT PK_AllocationSheetCenters PRIMARY KEY (SheetId, CenterId)
);
GO

CREATE TABLE cost.AllocationSheetFlows (
    SheetId      INT           NOT NULL CONSTRAINT FK_ASF_Sheet REFERENCES cost.AllocationSheets (Id) ON DELETE CASCADE,
    FromCenterId INT           NOT NULL CONSTRAINT FK_ASF_From REFERENCES cost.CostCenters (Id),
    ToCenterId   INT           NOT NULL CONSTRAINT FK_ASF_To REFERENCES cost.CostCenters (Id),
    SharePercent DECIMAL(9,4)  NOT NULL,
    Amount       DECIMAL(18,0) NOT NULL,
    CONSTRAINT PK_AllocationSheetFlows PRIMARY KEY (SheetId, FromCenterId, ToCenterId)
);
GO

/* ---------------- نرخ جذب سربار ماه ---------------- */
CREATE TABLE cost.OverheadRates (
    FiscalPeriodId INT           NOT NULL CONSTRAINT FK_OverheadRates_Period REFERENCES fin.FiscalPeriods (Id),
    CenterId       INT           NOT NULL CONSTRAINT FK_OverheadRates_Center REFERENCES cost.CostCenters (Id),
    Basis          TINYINT       NOT NULL CONSTRAINT CK_OverheadRates_Basis CHECK (Basis BETWEEN 1 AND 3),
    Rate           DECIMAL(18,4) NOT NULL CONSTRAINT CK_OverheadRates_Rate CHECK (Rate >= 0),
    SheetId        INT           NULL CONSTRAINT FK_OverheadRates_Sheet REFERENCES cost.AllocationSheets (Id),
    SetBy          INT           NOT NULL,
    SetAt          DATETIME2(0)  NOT NULL,
    CONSTRAINT PK_OverheadRates PRIMARY KEY (FiscalPeriodId, CenterId)
);
GO

/* ---------------- تغییر نرخ ← نیازمند محاسبه دوباره ---------------- */
CREATE OR ALTER PROCEDURE cost.usp_MarkCostRunsStale @From DATE AS
BEGIN
    SET NOCOUNT ON;
    IF @From IS NULL RETURN;
    IF EXISTS (SELECT 1 FROM inv.CostRuns r
               JOIN fin.Vouchers v ON v.SourceModule = 'inventory' AND v.SourceDocType = 'inv_cost' AND v.SourceDocumentId = r.Id
               WHERE r.EndDate >= @From AND v.[Status] = 3)
        THROW 50340, N'سند بهای تمام‌شده این ماه یا ماه‌های بعد دائم شده است؛ نرخ جذب این ماه تغییر نمی‌کند.', 1;
    UPDATE inv.CostRuns SET [Status] = 2 WHERE EndDate >= @From AND [Status] = 1;
END
GO

CREATE TRIGGER cost.trg_LaborRateRuns_CostRuns ON cost.LaborRateRuns AFTER INSERT, UPDATE, DELETE AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @From DATE = (SELECT MIN(p.StartDate) FROM fin.FiscalPeriods p
                          WHERE p.Id IN (SELECT FiscalPeriodId FROM inserted UNION SELECT FiscalPeriodId FROM deleted));
    EXEC cost.usp_MarkCostRunsStale @From;
END
GO

CREATE TRIGGER cost.trg_LaborRates_CostRuns ON cost.LaborRates AFTER INSERT, UPDATE, DELETE AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @From DATE = (SELECT MIN(p.StartDate) FROM cost.LaborRateRuns r JOIN fin.FiscalPeriods p ON p.Id = r.FiscalPeriodId
                          WHERE r.Id IN (SELECT RunId FROM inserted UNION SELECT RunId FROM deleted));
    EXEC cost.usp_MarkCostRunsStale @From;
END
GO

CREATE TRIGGER cost.trg_OverheadRates_CostRuns ON cost.OverheadRates AFTER INSERT, UPDATE, DELETE AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @From DATE = (SELECT MIN(p.StartDate) FROM fin.FiscalPeriods p
                          WHERE p.Id IN (SELECT FiscalPeriodId FROM inserted UNION SELECT FiscalPeriodId FROM deleted));
    EXEC cost.usp_MarkCostRunsStale @From;
END
GO

/* ---------------- الگوی سند بهای تمام‌شده: تولید ---------------- */
DECLARE @T INT = (SELECT Id FROM fin.PostingTemplates WHERE SourceDocType = 'inv_cost');
DECLARE @Labor INT = (SELECT Id FROM fin.Accounts WHERE Code = '7602');
DECLARE @Overhead INT = (SELECT Id FROM fin.Accounts WHERE Code = '7603');
INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder) VALUES
    (@T, 'production_in',     N'رسید تولید (موجودی محصول و ضایعات)', 1, NULL,      'source', NULL, 6),
    (@T, 'labor_absorbed',    N'جذب دستمزد مستقیم',                 2, @Labor,    NULL,     NULL, 7),
    (@T, 'overhead_absorbed', N'جذب سربار',                         2, @Overhead, NULL,     NULL, 8);
GO

PRINT N'جذب دستمزد و سربار تولید آماده شد.';
GO
