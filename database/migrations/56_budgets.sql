/* =====================================================================
   56 - بودجه

   - fin.Budgets: بودجه هر سال مالی؛ چند پیش‌نویس (سناریو) می‌شود داشت ولی در هر سال فقط یکی «مصوب» است.
     Control: 0 فقط گزارش، 1 هشدار با تأیید، 2 ممنوع (مگر با مجوز). Basis: 1 تجمیعی تا پایان ماه، 2 کل سال.
   - fin.BudgetLines: کلید هر ردیف حساب (کل یا معین)، عامل و مرکز هزینه است و هر کدام می‌تواند خالی باشد، ولی نه همه. M1 تا M12 = دوره‌های سال مالی.
   - fin.BudgetChanges: متمم (1) و جابه‌جایی (2). بودجه مصوب فقط با همین عوض می‌شود تا رقم اولیه بماند.
   - fin.vBudgetMoves: گردش سندهای موقت و دائم (بی افتتاحیه و بستن سال) با دوره، حساب کل، عامل و مرکز. هر گردش در برنامه (BudgetMatcher) فقط به
     دقیق‌ترین ردیف بودجه می‌رسد.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE fin.Budgets (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Budgets PRIMARY KEY,
    FiscalYearId  SMALLINT      NOT NULL CONSTRAINT FK_Budgets_Year REFERENCES fin.FiscalYears (Id),
    Title         NVARCHAR(100) NOT NULL,
    [Status]      TINYINT       NOT NULL CONSTRAINT CK_Budgets_Status CHECK ([Status] IN (1, 2, 3)),      -- 1 پیش‌نویس، 2 مصوب، 3 بایگانی
    [Control]     TINYINT       NOT NULL CONSTRAINT CK_Budgets_Control CHECK ([Control] IN (0, 1, 2)),
    Basis         TINYINT       NOT NULL CONSTRAINT CK_Budgets_Basis CHECK (Basis IN (1, 2)),
    ControlUnbudgeted BIT       NOT NULL,                                                                 -- هزینه‌ای که ردیف بودجه ندارد هم کنترل شود
    [Description] NVARCHAR(500) NULL,
    ApprovedAt    DATETIME2(0)  NULL,
    ApprovedBy    INT           NULL,
    CreatedBy     INT           NOT NULL,
    CreatedAt     DATETIME2(0)  NOT NULL,
    UpdatedAt     DATETIME2(0)  NULL
);
CREATE UNIQUE INDEX UX_Budgets_Approved ON fin.Budgets (FiscalYearId) WHERE [Status] = 2;
GO

CREATE TABLE fin.BudgetLines (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BudgetLines PRIMARY KEY,
    BudgetId      INT           NOT NULL CONSTRAINT FK_BudgetLines_Budget REFERENCES fin.Budgets (Id) ON DELETE CASCADE,
    RowNo         INT           NOT NULL,
    AccountId     INT           NULL CONSTRAINT FK_BudgetLines_Account REFERENCES fin.Accounts (Id),
    FactorId      INT           NULL CONSTRAINT FK_BudgetLines_Factor REFERENCES fin.DetailAccounts (Id),
    CenterId      INT           NULL CONSTRAINT FK_BudgetLines_Center REFERENCES fin.DetailAccounts (Id),
    [Description] NVARCHAR(200) NULL,
    M1  DECIMAL(19,0) NOT NULL, M2  DECIMAL(19,0) NOT NULL, M3  DECIMAL(19,0) NOT NULL, M4  DECIMAL(19,0) NOT NULL,
    M5  DECIMAL(19,0) NOT NULL, M6  DECIMAL(19,0) NOT NULL, M7  DECIMAL(19,0) NOT NULL, M8  DECIMAL(19,0) NOT NULL,
    M9  DECIMAL(19,0) NOT NULL, M10 DECIMAL(19,0) NOT NULL, M11 DECIMAL(19,0) NOT NULL, M12 DECIMAL(19,0) NOT NULL,
    CONSTRAINT CK_BudgetLines_Key CHECK (AccountId IS NOT NULL OR FactorId IS NOT NULL OR CenterId IS NOT NULL),
    CONSTRAINT CK_BudgetLines_Months CHECK (M1 >= 0 AND M2 >= 0 AND M3 >= 0 AND M4 >= 0 AND M5 >= 0 AND M6 >= 0 AND M7 >= 0 AND M8 >= 0 AND M9 >= 0 AND M10 >= 0 AND M11 >= 0 AND M12 >= 0)
);
-- کلید تکراری در یک بودجه نه: تریگر پایین (NULLها هم برابر حساب می‌شوند)
CREATE INDEX IX_BudgetLines_Budget ON fin.BudgetLines (BudgetId) INCLUDE (AccountId, FactorId, CenterId);
CREATE INDEX IX_BudgetLines_Account ON fin.BudgetLines (AccountId) WHERE AccountId IS NOT NULL;
CREATE INDEX IX_BudgetLines_Factor ON fin.BudgetLines (FactorId) WHERE FactorId IS NOT NULL;
CREATE INDEX IX_BudgetLines_Center ON fin.BudgetLines (CenterId) WHERE CenterId IS NOT NULL;
GO

CREATE TABLE fin.BudgetChanges (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BudgetChanges PRIMARY KEY,
    BudgetId      INT           NOT NULL CONSTRAINT FK_BudgetChanges_Budget REFERENCES fin.Budgets (Id),
    DocNo         INT           NOT NULL CONSTRAINT UQ_BudgetChanges_No UNIQUE,
    DocDate       DATE          NOT NULL,
    Kind          TINYINT       NOT NULL CONSTRAINT CK_BudgetChanges_Kind CHECK (Kind IN (1, 2)),          -- 1 متمم، 2 جابه‌جایی
    [Status]      TINYINT       NOT NULL CONSTRAINT CK_BudgetChanges_Status CHECK ([Status] IN (1, 2)),    -- 1 پیش‌نویس، 2 تأییدشده
    [Description] NVARCHAR(500) NULL,
    ApprovedAt    DATETIME2(0)  NULL,
    ApprovedBy    INT           NULL,
    CreatedBy     INT           NOT NULL,
    CreatedAt     DATETIME2(0)  NOT NULL,
    UpdatedAt     DATETIME2(0)  NULL
);
CREATE INDEX IX_BudgetChanges_Budget ON fin.BudgetChanges (BudgetId, [Status]);
GO

CREATE TABLE fin.BudgetChangeLines (
    Id           INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BudgetChangeLines PRIMARY KEY,
    ChangeId     INT           NOT NULL CONSTRAINT FK_BudgetChangeLines_Change REFERENCES fin.BudgetChanges (Id) ON DELETE CASCADE,
    RowNo        INT           NOT NULL,
    BudgetLineId INT           NOT NULL CONSTRAINT FK_BudgetChangeLines_Line REFERENCES fin.BudgetLines (Id),
    PeriodNo     TINYINT       NOT NULL CONSTRAINT CK_BudgetChangeLines_Period CHECK (PeriodNo BETWEEN 1 AND 12),
    Amount       DECIMAL(19,0) NOT NULL CONSTRAINT CK_BudgetChangeLines_Amount CHECK (Amount <> 0)
);
CREATE INDEX IX_BudgetChangeLines_Line ON fin.BudgetChangeLines (BudgetLineId);
GO

-- پشتیبان: رقم بودجه مصوب فقط با اصلاحیه عوض می‌شود و ردیف تازه‌اش صفر است؛ کلید تکراری در یک بودجه نه
CREATE TRIGGER fin.trg_BudgetLines_Check ON fin.BudgetLines AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted d JOIN fin.Budgets b ON b.Id = d.BudgetId AND b.[Status] <> 1 LEFT JOIN inserted i ON i.Id = d.Id
               WHERE i.Id IS NULL OR EXISTS (SELECT i.AccountId, i.FactorId, i.CenterId, i.M1, i.M2, i.M3, i.M4, i.M5, i.M6, i.M7, i.M8, i.M9, i.M10, i.M11, i.M12
                                             EXCEPT SELECT d.AccountId, d.FactorId, d.CenterId, d.M1, d.M2, d.M3, d.M4, d.M5, d.M6, d.M7, d.M8, d.M9, d.M10, d.M11, d.M12))
       OR EXISTS (SELECT 1 FROM inserted i JOIN fin.Budgets b ON b.Id = i.BudgetId AND b.[Status] <> 1 WHERE NOT EXISTS (SELECT 1 FROM deleted d WHERE d.Id = i.Id)
                    AND i.M1 + i.M2 + i.M3 + i.M4 + i.M5 + i.M6 + i.M7 + i.M8 + i.M9 + i.M10 + i.M11 + i.M12 <> 0)
        THROW 50560, N'رقم بودجه مصوب فقط با اصلاحیه عوض می‌شود.', 1;
    IF EXISTS (SELECT 1 FROM fin.BudgetLines l WHERE l.BudgetId IN (SELECT BudgetId FROM inserted)
               GROUP BY l.BudgetId, l.AccountId, l.FactorId, l.CenterId HAVING COUNT(*) > 1)
        THROW 50561, N'در بودجه دو ردیف با همان حساب، مرکز و عامل هست.', 1;
END;
GO

CREATE VIEW fin.vBudgetMoves AS
SELECT l.Id AS LineId, v.Id AS VoucherId, v.FiscalYearId, p.PeriodNo, l.AccountId, a.ParentId AS GeneralId, g.ParentId AS GroupId, f.Id AS FactorId, c.Id AS CenterId, l.Debit - l.Credit AS Net
FROM fin.VoucherLines l
     JOIN fin.Vouchers v ON v.Id = l.VoucherId AND v.[Status] IN (2, 3) AND v.VoucherType = 2
     JOIN fin.FiscalPeriods p ON p.FiscalYearId = v.FiscalYearId AND v.VoucherDate BETWEEN p.StartDate AND p.EndDate
     JOIN fin.Accounts a ON a.Id = l.AccountId
     JOIN fin.Accounts g ON g.Id = a.ParentId
     OUTER APPLY (SELECT TOP (1) d.Id FROM fin.DetailAccounts d WHERE d.Id IN (l.Detail1Id, l.Detail2Id, l.Detail3Id, l.Detail4Id, l.Detail5Id, l.Detail6Id) AND d.CostNature IS NOT NULL) f
     OUTER APPLY (SELECT TOP (1) d.Id FROM fin.DetailAccounts d WHERE d.Id IN (l.Detail1Id, l.Detail2Id, l.Detail3Id, l.Detail4Id, l.Detail5Id, l.Detail6Id) AND d.CostFunction IS NOT NULL) c;
GO

PRINT N'بودجه آماده شد.';
GO
