/* =====================================================================
   44 - دارایی ثابت و استهلاک (schema ast)

   - گروه دارایی: معین دارایی، معین استهلاک انباشته، عامل هزینه استهلاک، روش (۱ خط مستقیم، ۲ نزولی) و عمر یا نرخ پیشنهادی.
     عمر و نرخ خالی است؛ شرکت از جدول استهلاکات ماده ۱۴۹ قانون مالیات‌های مستقیم پر می‌کند.
   - دارایی (پلاک) و رویدادهایش (ast.AssetDocs): 1 تحصیل، 2 مخارج بعدی، 3 جابه‌جایی، 4 فروش، 5 کنارگذاری (اسقاط).
     تحصیل و مخارج نسیه، فروش و کنارگذاری سند خودکار دارند.
   - محاسبه استهلاک ماهانه: ast.DepreciationRuns و DepreciationLines؛ سند ماه با قاعده cost (عامل استهلاک + مرکز دارایی).
     ماهی که دارایی در آن آماده شده حساب نمی‌شود (مگر روز اول ماه) و ماه خروج هم.
   - فاکتورهای باز خزانه‌داری: خرید دارایی (4) با پرداخت و فروش دارایی (5) با دریافت تسویه می‌شود.
   - دفتر معین ریز دارایی همین جدول‌هاست؛ معین‌های دارایی تفصیلی ندارند و گزارش «کنترل با دفتر» هر دو را مقایسه می‌کند.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE SCHEMA ast;
GO

INSERT base.LookupCategories (Code, Title, IsTree, [Description], SortOrder)
VALUES ('asset_location', N'محل استقرار دارایی', 1, N'ساختمان، طبقه، اتاق یا سالنی که دارایی ثابت در آن است', 8);
GO

CREATE TABLE ast.AssetGroups (
    Id                   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AssetGroups PRIMARY KEY,
    Title                NVARCHAR(100) NOT NULL CONSTRAINT UQ_AssetGroups_Title UNIQUE,
    AssetAccountId       INT           NOT NULL CONSTRAINT FK_AssetGroups_Asset REFERENCES fin.Accounts (Id),
    AccumulatedAccountId INT           NULL CONSTRAINT FK_AssetGroups_Accumulated REFERENCES fin.Accounts (Id),  -- خالی = استهلاک‌ناپذیر (زمین)
    CostFactorId         INT           NULL CONSTRAINT FK_AssetGroups_Factor REFERENCES cost.CostFactors (Id),
    IsIntangible         BIT           NOT NULL CONSTRAINT DF_AssetGroups_Intangible DEFAULT (0),
    Method               TINYINT       NOT NULL,                 -- 0 بدون استهلاک، 1 خط مستقیم، 2 نزولی
    LifeMonths           INT           NULL,
    AnnualRate           DECIMAL(9,4)  NULL,                     -- درصد سالانه نزولی
    IsActive             BIT           NOT NULL CONSTRAINT DF_AssetGroups_Active DEFAULT (1),
    CONSTRAINT CK_AssetGroups_Method CHECK (Method IN (0, 1, 2)),
    CONSTRAINT CK_AssetGroups_Life   CHECK (LifeMonths BETWEEN 1 AND 1200),
    CONSTRAINT CK_AssetGroups_Rate   CHECK (AnnualRate > 0 AND AnnualRate <= 100),
    CONSTRAINT CK_AssetGroups_Depr   CHECK (Method = 0 OR (AccumulatedAccountId IS NOT NULL AND CostFactorId IS NOT NULL))
);
GO

CREATE TABLE ast.Assets (
    Id                 INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Assets PRIMARY KEY,
    Code               NVARCHAR(20)  NOT NULL CONSTRAINT UQ_Assets_Code UNIQUE,         -- شماره پلاک
    Title              NVARCHAR(200) NOT NULL,
    GroupId            INT           NOT NULL CONSTRAINT FK_Assets_Group REFERENCES ast.AssetGroups (Id),
    Method             TINYINT       NOT NULL,
    LifeMonths         INT           NULL,
    AnnualRate         DECIMAL(9,4)  NULL,
    SalvageValue       DECIMAL(24,4) NOT NULL CONSTRAINT DF_Assets_Salvage DEFAULT (0),
    ServiceDate        DATE          NULL,                                              -- آماده بهره‌برداری
    OpeningDate        DATE          NULL,                                              -- اول دوره: استهلاک انباشته تا پیش از این روز
    OpeningAccumulated DECIMAL(24,4) NOT NULL CONSTRAINT DF_Assets_Opening DEFAULT (0),
    SerialNo           NVARCHAR(50)  NULL,
    Notes              NVARCHAR(500) NULL,
    CenterId           INT           NULL CONSTRAINT FK_Assets_Center REFERENCES cost.CostCenters (Id),        -- آخرین محل
    LocationId         INT           NULL CONSTRAINT FK_Assets_Location REFERENCES base.LookupItems (Id),
    CustodianId        INT           NULL CONSTRAINT FK_Assets_Custodian REFERENCES base.Persons (Id),
    [Status]           TINYINT       NOT NULL CONSTRAINT DF_Assets_Status DEFAULT (1),  -- 1 در اختیار، 2 خارج‌شده
    CreatedBy          INT           NOT NULL,
    CreatedAt          DATETIME2(0)  NOT NULL,
    UpdatedAt          DATETIME2(0)  NULL,
    RowVer             ROWVERSION    NOT NULL,
    CONSTRAINT CK_Assets_Method  CHECK (Method = 0 OR (Method = 1 AND LifeMonths BETWEEN 1 AND 1200) OR (Method = 2 AND AnnualRate > 0 AND AnnualRate <= 100)),
    CONSTRAINT CK_Assets_Service CHECK (Method = 0 OR ServiceDate IS NOT NULL),
    CONSTRAINT CK_Assets_Values  CHECK (SalvageValue >= 0 AND OpeningAccumulated >= 0),
    CONSTRAINT CK_Assets_Opening CHECK (OpeningAccumulated = 0 OR OpeningDate IS NOT NULL),
    CONSTRAINT CK_Assets_Status  CHECK ([Status] IN (1, 2))
);
CREATE INDEX IX_Assets_Group ON ast.Assets (GroupId);
GO

CREATE TABLE ast.AssetDocs (
    Id             BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AssetDocs PRIMARY KEY,
    AssetId        INT           NOT NULL CONSTRAINT FK_AssetDocs_Asset REFERENCES ast.Assets (Id),
    DocNo          INT           NOT NULL CONSTRAINT UQ_AssetDocs_No UNIQUE,
    Kind           TINYINT       NOT NULL,   -- 1 تحصیل، 2 مخارج بعدی، 3 جابه‌جایی، 4 فروش، 5 کنارگذاری
    DocDate        DATE          NOT NULL,
    Funding        TINYINT       NULL,       -- تحصیل و مخارج: 1 اول دوره، 2 نسیه از فروشنده، 3 از دارایی در جریان تکمیل، 4 سند دستی
    Amount         DECIMAL(24,4) NOT NULL,   -- تحصیل و مخارج: بهای بدون ارزش افزوده؛ فروش: قیمت فروش
    VatAmount      DECIMAL(24,4) NOT NULL,
    PersonId       INT           NULL CONSTRAINT FK_AssetDocs_Person REFERENCES base.Persons (Id),   -- فروشنده یا خریدار
    InvoiceNo      NVARCHAR(50)  NULL,
    AddedMonths    INT           NULL,       -- مخارج بعدی: افزایش عمر مفید
    CenterId       INT           NULL CONSTRAINT FK_AssetDocs_Center REFERENCES cost.CostCenters (Id),        -- تحصیل و جابه‌جایی
    LocationId     INT           NULL CONSTRAINT FK_AssetDocs_Location REFERENCES base.LookupItems (Id),
    CustodianId    INT           NULL CONSTRAINT FK_AssetDocs_Custodian REFERENCES base.Persons (Id),
    OutCost        DECIMAL(24,4) NULL,       -- فروش و کنارگذاری: بها و استهلاک انباشته هنگام خروج
    OutAccumulated DECIMAL(24,4) NULL,
    [Description]  NVARCHAR(500) NULL,
    CreatedBy      INT           NOT NULL,
    CreatedAt      DATETIME2(0)  NOT NULL,
    CONSTRAINT CK_AssetDocs_Kind    CHECK (Kind BETWEEN 1 AND 5),
    CONSTRAINT CK_AssetDocs_Funding CHECK ((Kind IN (1, 2) AND Funding BETWEEN 1 AND 4) OR (Kind > 2 AND Funding IS NULL)),
    CONSTRAINT CK_AssetDocs_Amounts CHECK (Amount >= 0 AND VatAmount >= 0 AND (Kind NOT IN (1, 2) OR Amount > 0) AND (Kind IN (1, 2, 4) OR Amount + VatAmount = 0)),
    CONSTRAINT CK_AssetDocs_Credit  CHECK (NOT (ISNULL(Funding, 0) = 2 OR Kind = 4) OR PersonId IS NOT NULL),
    CONSTRAINT CK_AssetDocs_Out     CHECK ((Kind IN (4, 5) AND OutCost IS NOT NULL AND OutAccumulated IS NOT NULL) OR (Kind < 4 AND OutCost IS NULL AND OutAccumulated IS NULL))
);
CREATE INDEX IX_AssetDocs_Asset ON ast.AssetDocs (AssetId, DocDate);
CREATE UNIQUE INDEX UX_AssetDocs_Acquire ON ast.AssetDocs (AssetId) WHERE Kind = 1;
CREATE UNIQUE INDEX UX_AssetDocs_Out     ON ast.AssetDocs (AssetId) WHERE Kind IN (4, 5);
GO

CREATE TABLE ast.DepreciationRuns (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DepreciationRuns PRIMARY KEY,
    FiscalPeriodId INT          NOT NULL CONSTRAINT UQ_DepreciationRuns_Period UNIQUE
                                CONSTRAINT FK_DepreciationRuns_Period REFERENCES fin.FiscalPeriods (Id),
    StartDate      DATE         NOT NULL,
    EndDate        DATE         NOT NULL,
    RunAt          DATETIME2(0) NOT NULL,
    RunBy          INT          NOT NULL
);
GO

CREATE TABLE ast.DepreciationLines (
    Id       BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DepreciationLines PRIMARY KEY,
    RunId    INT           NOT NULL CONSTRAINT FK_DepreciationLines_Run REFERENCES ast.DepreciationRuns (Id) ON DELETE CASCADE,
    AssetId  INT           NOT NULL CONSTRAINT FK_DepreciationLines_Asset REFERENCES ast.Assets (Id),
    [Months] SMALLINT      NOT NULL,   -- ۱ = همین ماه؛ بیشتر = با ماه‌های عقب‌افتاده (دارایی دیر ثبت‌شده یا دوره بسته)
    Amount   DECIMAL(24,4) NOT NULL,
    CenterId INT           NOT NULL CONSTRAINT FK_DepreciationLines_Center REFERENCES cost.CostCenters (Id),
    CONSTRAINT UQ_DepreciationLines UNIQUE (RunId, AssetId),
    CONSTRAINT CK_DepreciationLines CHECK (Amount > 0 AND [Months] > 0)
);
CREATE INDEX IX_DepreciationLines_Asset ON ast.DepreciationLines (AssetId) INCLUDE (Amount);
GO

-- پشتیبان: استهلاک انباشته از بهای دارایی بیشتر نمی‌شود
CREATE TRIGGER ast.trg_DepreciationLines_Check ON ast.DepreciationLines AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM (SELECT DISTINCT AssetId FROM inserted) i
               JOIN ast.Assets a ON a.Id = i.AssetId
               WHERE a.OpeningAccumulated + (SELECT SUM(l.Amount) FROM ast.DepreciationLines l WHERE l.AssetId = a.Id)
                     > (SELECT SUM(d.Amount) FROM ast.AssetDocs d WHERE d.AssetId = a.Id AND d.Kind IN (1, 2)))
        THROW 50370, N'استهلاک انباشته از بهای دارایی بیشتر می‌شود.', 1;
END;
GO

/* ---------------- گروه‌های پیش‌فرض (روی کدینگ استاندارد؛ عمر و نرخ خالی) ---------------- */
INSERT ast.AssetGroups (Title, AssetAccountId, AccumulatedAccountId, CostFactorId, IsIntangible, Method)
SELECT x.Title, a.Id, d.Id, f.Id, x.Intangible, CASE WHEN x.Factor IS NULL THEN 0 ELSE 1 END
FROM (VALUES (N'زمین',                       '1001', NULL,   NULL,                             0, 1),
             (N'ساختمان',                    '1002', '1102', N'استهلاک ساختمان',               0, 2),
             (N'تأسیسات',                    '1002', '1102', N'استهلاک تأسیسات',               0, 3),
             (N'ماشین‌آلات و تجهیزات تولید', '1003', '1103', N'استهلاک ماشین‌آلات و تجهیزات',   0, 4),
             (N'وسایط نقلیه',                '1004', '1104', N'استهلاک وسایل نقلیه',           0, 5),
             (N'ابزار و تجهیزات',            '1005', '1105', N'استهلاک ابزارآلات کارگاهی',     0, 6),
             (N'اثاثه و منصوبات',            '1006', '1106', N'استهلاک اثاثه و منصوبات',       0, 7),
             (N'رایانه و تجهیزات اداری',     '1006', '1106', N'استهلاک اثاثه و منصوبات',       0, 8),
             (N'نرم‌افزار',                  '1304', '1403', N'استهلاک نرم‌افزار',             1, 9)) x (Title, Asset, Accumulated, Factor, Intangible, Ord)
JOIN fin.Accounts a ON a.[Level] = 3 AND a.Code = x.Asset
LEFT JOIN fin.Accounts d ON d.[Level] = 3 AND d.Code = x.Accumulated
LEFT JOIN cost.CostFactors f ON f.Title = x.Factor AND f.Nature = 2
WHERE x.Factor IS NULL OR (d.Id IS NOT NULL AND f.Id IS NOT NULL)
ORDER BY x.Ord;
GO

/* ---------------- الگوی سندها ---------------- */
DECLARE @VatIn INT = (SELECT Id FROM fin.Accounts WHERE [Level] = 3 AND Code = '2541'), @VatOut INT = (SELECT Id FROM fin.Accounts WHERE [Level] = 3 AND Code = '5141'),
        @Payable INT = (SELECT Id FROM fin.Accounts WHERE [Level] = 3 AND Code = '5111'), @Receivable INT = (SELECT Id FROM fin.Accounts WHERE [Level] = 3 AND Code = '2511'),
        @Progress INT = (SELECT Id FROM fin.Accounts WHERE [Level] = 3 AND Code = '1051'), @Gain INT = (SELECT Id FROM fin.Accounts WHERE [Level] = 3 AND Code = '6501'),
        @GainInt INT = (SELECT Id FROM fin.Accounts WHERE [Level] = 3 AND Code = '6502'), @T INT;
IF @VatIn IS NULL OR @VatOut IS NULL OR @Payable IS NULL OR @Receivable IS NULL OR @Progress IS NULL OR @Gain IS NULL OR @GainInt IS NULL
    THROW 50371, N'یکی از معین‌های 2541، 5141، 5111، 2511، 1051، 6501 یا 6502 پیدا نشد.', 1;

INSERT fin.PostingTemplates (SourceDocType, Title, SourceModule) VALUES ('ast_acquire', N'خرید و مخارج دارایی ثابت', 'assets');
SET @T = SCOPE_IDENTITY();
INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder) VALUES
    (@T, 'asset',       N'دارایی (معین گروه دارایی)',        1, NULL,      'source', NULL,        1),
    (@T, 'vat',         N'مالیات و عوارض ارزش افزوده',       1, @VatIn,    NULL,     NULL,        2),
    (@T, 'payable',     N'بستانکار: فروشنده',                2, @Payable,  NULL,     N'فروشنده',  3),
    (@T, 'in_progress', N'بستانکار: دارایی در جریان تکمیل',  2, @Progress, NULL,     NULL,        4);

INSERT fin.PostingTemplates (SourceDocType, Title, SourceModule) VALUES ('ast_out', N'فروش و کنارگذاری دارایی ثابت', 'assets');
SET @T = SCOPE_IDENTITY();
INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder) VALUES
    (@T, 'accumulated',     N'استهلاک انباشته (معین گروه دارایی)',  1, NULL,        'source', NULL,       1),
    (@T, 'receivable',      N'بدهکار: خریدار',                      1, @Receivable, NULL,     N'خریدار',  2),
    (@T, 'asset',           N'بهای دارایی (معین گروه دارایی)',      2, NULL,        'source', NULL,       3),
    (@T, 'vat',             N'مالیات و عوارض ارزش افزوده',          2, @VatOut,     NULL,     NULL,       4),
    (@T, 'gain',            N'سود (زیان) دارایی مشهود',             2, @Gain,       NULL,     NULL,       5),
    (@T, 'gain_intangible', N'سود (زیان) دارایی نامشهود',           2, @GainInt,    NULL,     NULL,       6);

INSERT fin.PostingTemplates (SourceDocType, Title, SourceModule) VALUES ('ast_depr', N'استهلاک ماه', 'assets');
SET @T = SCOPE_IDENTITY();
INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder) VALUES
    (@T, 'expense',     N'هزینه استهلاک',                        1, NULL, 'cost',   N'عامل استهلاک گروه و مرکز دارایی', 1),
    (@T, 'accumulated', N'استهلاک انباشته (معین گروه دارایی)',   2, NULL, 'source', NULL,                                2);
GO

/* ---------------- تسویه خرید و فروش دارایی در خزانه‌داری ---------------- */
ALTER TABLE trs.InvoiceSettlements DROP CONSTRAINT CK_InvoiceSettlements_Kinds;
ALTER TABLE trs.InvoiceSettlements ADD CONSTRAINT CK_InvoiceSettlements_Kinds
    CHECK ((SourceKind = 1 AND InvoiceKind IN (1, 5)) OR (SourceKind = 2 AND InvoiceKind IN (2, 3, 4)));
GO

ALTER VIEW trs.vInvoices AS
WITH acc AS (
    SELECT t.SourceDocType, l.LineKey, l.AccountId
    FROM fin.PostingTemplates t JOIN fin.PostingTemplateLines l ON l.TemplateId = t.Id
    WHERE t.SourceDocType IN ('sls_invoice', 'pur_invoice', 'expense_invoice', 'ast_acquire', 'ast_out')
)
SELECT x.Kind, x.Id, x.DocNo, x.DocDate, x.DueDate, x.PersonId, x.Reference, x.AccountId, x.Total, x.Returned,
       ISNULL((SELECT SUM(s.Amount) FROM trs.InvoiceSettlements s WHERE s.InvoiceKind = x.Kind AND s.InvoiceId = x.Id), 0) AS Settled
FROM (
    SELECT CAST(1 AS TINYINT) AS Kind, i.Id, i.DocNo, i.DocDate, i.DueDate, i.CustomerId AS PersonId, CAST(NULL AS NVARCHAR(250)) AS Reference,
           (SELECT a.AccountId FROM acc a WHERE a.SourceDocType = 'sls_invoice' AND a.LineKey = 'receivable') AS AccountId,
           i.GrossAmount - i.DiscountAmount + i.VatAmount AS Total,
           ISNULL((SELECT SUM(r.GrossAmount - r.DiscountAmount + r.VatAmount) FROM sls.SalesReturns r WHERE r.InvoiceId = i.Id), 0) AS Returned
    FROM sls.SalesInvoices i
    UNION ALL
    SELECT CAST(2 AS TINYINT), i.Id, i.DocNo, i.DocDate, NULL, i.SupplierId, i.InvoiceNo,
           (SELECT a.AccountId FROM acc a WHERE a.SourceDocType = 'pur_invoice' AND a.LineKey = CASE i.PayableKind WHEN 1 THEN 'payable_trade' ELSE 'payable_other' END),
           i.GrossAmount - i.DiscountAmount + i.VatAmount,
           ISNULL((SELECT SUM(r.Amount + r.VatAmount) FROM pur.PurchaseReturns r WHERE r.InvoiceId = i.Id), 0)
    FROM pur.PurchaseInvoices i
    UNION ALL
    SELECT CAST(3 AS TINYINT), i.Id, i.DocNo, i.DocDate, NULL, i.SupplierId, i.InvoiceNo,
           (SELECT a.AccountId FROM acc a WHERE a.SourceDocType = 'expense_invoice' AND a.LineKey = CASE i.PayableKind WHEN 1 THEN 'payable_trade' ELSE 'payable_other' END),
           ISNULL((SELECT SUM(l.Amount) FROM exp.ExpenseInvoiceLines l WHERE l.InvoiceId = i.Id), 0) + i.VatAmount, 0
    FROM exp.ExpenseInvoices i
    UNION ALL
    SELECT CASE d.Kind WHEN 4 THEN CAST(5 AS TINYINT) ELSE CAST(4 AS TINYINT) END, d.Id, d.DocNo, d.DocDate, NULL, d.PersonId, s.Title,
           CASE d.Kind WHEN 4 THEN (SELECT a.AccountId FROM acc a WHERE a.SourceDocType = 'ast_out' AND a.LineKey = 'receivable')
                       ELSE (SELECT a.AccountId FROM acc a WHERE a.SourceDocType = 'ast_acquire' AND a.LineKey = 'payable') END,
           d.Amount + d.VatAmount, 0
    FROM ast.AssetDocs d JOIN ast.Assets s ON s.Id = d.AssetId
    WHERE d.Kind = 4 OR (d.Kind IN (1, 2) AND d.Funding = 2)
) x;
GO

PRINT N'دارایی ثابت و استهلاک آماده شد.';
GO
