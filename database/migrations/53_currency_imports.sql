/* =====================================================================
   53 - ارز، تسعیر و خرید خارجی (طرح docs/currency-design.md)

   - base.CurrencyRates: نرخ روز هر ارز؛ فقط پیشنهاد فرم‌ها و تسعیر است و روی سندهای ثبت‌شده اثری ندارد.
   - تفصیلی ارزی (fin.DetailAccounts.CurrencyId): هر ردیف سند با آن (صندوق و حساب بانکی ارزی) باید مبلغ همان ارز را داشته باشد.
   - تسعیر: fin.Accounts.FxRevaluation می‌گوید مانده ارزی معین تسعیر می‌شود و سود و زیانش عملیاتی است یا نه. ردیف تسعیر فقط ریال دارد:
     CurrencyAmount = 0، تا مانده ارزی عوض نشود ولی مانده ریالی همان ارز درست شود.
   - خزانه: صندوق و حساب ارزی، و معادل ارزی ردیف‌های دریافت، پرداخت و انتقال (خرید و فروش ارز).
   - pur.ImportFiles: پرونده خرید خارجی. فاکتور خارجی و هزینه‌ها در معین‌های سفارشات خارجی (تفصیلی = پرونده) جمع می‌شوند و با رسیدن کالا به بهای همان
     رسیدها می‌روند: یک فاکتور خرید با ImportFileId که بستانکارش معین‌های پرونده است، نه فروشنده.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

/* ---------------------------------------------------------------------
   ۱) ارز و نرخ روز
   --------------------------------------------------------------------- */
INSERT base.Currencies (Code, Title, DecimalPlaces)
SELECT x.Code, x.Title, 2 FROM (VALUES ('GBP', N'پوند انگلیس'), ('TRY', N'لیر ترکیه'), ('RUB', N'روبل روسیه'), ('INR', N'روپیه هند')) x (Code, Title)
WHERE NOT EXISTS (SELECT 1 FROM base.Currencies c WHERE c.Code = x.Code);
GO

CREATE TABLE base.CurrencyRates (
    Id         INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CurrencyRates PRIMARY KEY,
    CurrencyId SMALLINT      NOT NULL CONSTRAINT FK_CurrencyRates_Currency REFERENCES base.Currencies (Id),
    RateDate   DATE          NOT NULL,
    Rate       DECIMAL(19,6) NOT NULL CONSTRAINT CK_CurrencyRates_Rate CHECK (Rate > 0),   -- ریال برای یک واحد ارز
    Note       NVARCHAR(200) NULL,
    CONSTRAINT UQ_CurrencyRates UNIQUE (CurrencyId, RateDate)
);
GO

/* ---------------------------------------------------------------------
   ۲) تفصیلی ارزی و معین‌های قابل تسعیر
   --------------------------------------------------------------------- */
ALTER TABLE fin.DetailAccounts ADD CurrencyId SMALLINT NULL CONSTRAINT FK_DetailAccounts_Currency REFERENCES base.Currencies (Id);
ALTER TABLE fin.Accounts ADD FxRevaluation TINYINT NOT NULL CONSTRAINT DF_Accounts_FxRevaluation DEFAULT (0);   -- 0 ندارد، 1 عملیاتی (6402)، 2 غیرعملیاتی (6510)
GO
ALTER TABLE fin.Accounts ADD CONSTRAINT CK_Accounts_FxRevaluation CHECK (FxRevaluation = 0 OR (FxRevaluation IN (1, 2) AND [Level] = 3));
GO

-- وجوه نقد ارزی صندوق: معین جدا مثل «موجودی ارزی نزد بانک‌ها»
IF NOT EXISTS (SELECT 1 FROM fin.Accounts WHERE Code = '2802')
BEGIN
    INSERT fin.Accounts (ParentId, [Level], Code, Title, Nature, AccountType, IsStandard)
    SELECT Id, 3, '2802', N'وجوه ارزی نزد صندوق', 1, 1, 1 FROM fin.Accounts WHERE Code = '28' AND [Level] = 2;
    INSERT fin.AccountDetailLevels (AccountId, LevelNo, IsRequired)
    SELECT n.Id, l.LevelNo, l.IsRequired FROM fin.AccountDetailLevels l JOIN fin.Accounts a ON a.Id = l.AccountId AND a.Code = '2801' CROSS JOIN fin.Accounts n WHERE n.Code = '2802';
    INSERT fin.AccountDetailLevelTypes (AccountId, LevelNo, DetailTypeId)
    SELECT n.Id, l.LevelNo, l.DetailTypeId FROM fin.AccountDetailLevelTypes l JOIN fin.Accounts a ON a.Id = l.AccountId AND a.Code = '2801' CROSS JOIN fin.Accounts n WHERE n.Code = '2802';
END;

UPDATE fin.Accounts SET FxRevaluation = 1 WHERE [Level] = 3 AND Code IN ('2411', '2511', '5011', '5111', '4011', '4012');
UPDATE fin.Accounts SET FxRevaluation = 2 WHERE [Level] = 3 AND Code IN ('2802', '2812', '4111');
GO

ALTER TABLE fin.VoucherLines DROP CONSTRAINT CK_VoucherLines_Currency;
ALTER TABLE fin.VoucherLines ADD CONSTRAINT CK_VoucherLines_Currency CHECK ((CurrencyId IS NULL AND ExchangeRate IS NULL AND CurrencyAmount IS NULL)
                                                                         OR (CurrencyId IS NOT NULL AND ExchangeRate > 0 AND CurrencyAmount >= 0));
CREATE INDEX IX_VoucherLines_Currency ON fin.VoucherLines (CurrencyId, AccountId) INCLUDE (VoucherId, Debit, Credit, CurrencyAmount) WHERE CurrencyId IS NOT NULL;
GO

-- بستن سال، اختتامیه و افتتاحیه بعدی مانده ریالی را می‌برند و ارز ندارند
CREATE TRIGGER fin.trg_VoucherLines_Currency ON fin.VoucherLines AFTER INSERT, UPDATE AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i
               CROSS APPLY (VALUES (i.Detail1Id), (i.Detail2Id), (i.Detail3Id), (i.Detail4Id), (i.Detail5Id), (i.Detail6Id)) d (DetailId)
               JOIN fin.DetailAccounts da ON da.Id = d.DetailId AND da.CurrencyId IS NOT NULL
               JOIN fin.Vouchers v ON v.Id = i.VoucherId
               WHERE ISNULL(i.CurrencyId, 0) <> da.CurrencyId AND v.VoucherType NOT IN (3, 4) AND NOT (v.VoucherType = 1 AND ISNULL(v.SourceModule, '') = 'accounting'))
        THROW 50530, N'این صندوق یا حساب ارزی است و ردیفش باید مبلغ همان ارز را داشته باشد.', 1;
END;
GO

/* ---------------------------------------------------------------------
   ۳) تسعیر
   --------------------------------------------------------------------- */
CREATE TABLE fin.Revaluations (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Revaluations PRIMARY KEY,
    DocNo         INT           NOT NULL CONSTRAINT UQ_Revaluations_No UNIQUE,
    RunDate       DATE          NOT NULL,
    [Description] NVARCHAR(500) NULL,
    CreatedBy     INT           NOT NULL,
    CreatedAt     DATETIME2(0)  NOT NULL
);
CREATE TABLE fin.RevaluationRates (
    RevaluationId INT           NOT NULL CONSTRAINT FK_RevaluationRates_Run REFERENCES fin.Revaluations (Id) ON DELETE CASCADE,
    CurrencyId    SMALLINT      NOT NULL CONSTRAINT FK_RevaluationRates_Currency REFERENCES base.Currencies (Id),
    Rate          DECIMAL(19,6) NOT NULL CONSTRAINT CK_RevaluationRates_Rate CHECK (Rate > 0),
    CONSTRAINT PK_RevaluationRates PRIMARY KEY (RevaluationId, CurrencyId)
);
GO

/* ---------------------------------------------------------------------
   ۴) خزانه‌داری ارزی
   --------------------------------------------------------------------- */
ALTER TABLE trs.CashBoxes ADD CurrencyId SMALLINT NULL CONSTRAINT FK_CashBoxes_Currency REFERENCES base.Currencies (Id);       -- خالی = ریالی
ALTER TABLE trs.BankAccounts ADD CurrencyId SMALLINT NULL CONSTRAINT FK_BankAccounts_Currency REFERENCES base.Currencies (Id);
ALTER TABLE trs.Receipts ADD PartyInCurrency BIT NOT NULL CONSTRAINT DF_Receipts_PartyInCurrency DEFAULT (0);                  -- حساب طرف مقابل هم با ارز ثبت شود
ALTER TABLE trs.Payments ADD PartyInCurrency BIT NOT NULL CONSTRAINT DF_Payments_PartyInCurrency DEFAULT (0);
ALTER TABLE trs.ReceiptLines ADD CurrencyId SMALLINT NULL CONSTRAINT FK_RL_Currency REFERENCES base.Currencies (Id), CurrencyAmount DECIMAL(24,4) NULL, ExchangeRate DECIMAL(19,6) NULL;
ALTER TABLE trs.PaymentLines ADD CurrencyId SMALLINT NULL CONSTRAINT FK_PL_Currency REFERENCES base.Currencies (Id), CurrencyAmount DECIMAL(24,4) NULL, ExchangeRate DECIMAL(19,6) NULL;
ALTER TABLE trs.Transfers ADD CurrencyId SMALLINT NULL CONSTRAINT FK_Transfers_Currency REFERENCES base.Currencies (Id), CurrencyAmount DECIMAL(24,4) NULL, ExchangeRate DECIMAL(19,6) NULL,
    CurrencyFee DECIMAL(24,4) NOT NULL CONSTRAINT DF_Transfers_CurrencyFee DEFAULT (0);                                        -- کارمزد به ارز مبدأ
GO
ALTER TABLE trs.ReceiptLines ADD CONSTRAINT CK_RL_Currency CHECK ((CurrencyId IS NULL AND CurrencyAmount IS NULL AND ExchangeRate IS NULL) OR (CurrencyId IS NOT NULL AND CurrencyAmount > 0 AND ExchangeRate > 0 AND Instrument IN (1, 2)));
ALTER TABLE trs.PaymentLines ADD CONSTRAINT CK_PL_Currency CHECK ((CurrencyId IS NULL AND CurrencyAmount IS NULL AND ExchangeRate IS NULL) OR (CurrencyId IS NOT NULL AND CurrencyAmount > 0 AND ExchangeRate > 0 AND Instrument IN (1, 2)));
ALTER TABLE trs.Transfers ADD CONSTRAINT CK_Transfers_Currency CHECK ((CurrencyId IS NULL AND CurrencyAmount IS NULL AND ExchangeRate IS NULL AND CurrencyFee = 0) OR (CurrencyId IS NOT NULL AND CurrencyAmount > 0 AND ExchangeRate > 0 AND CurrencyFee >= 0));
GO

/* ---------------------------------------------------------------------
   ۵) خرید خارجی
   --------------------------------------------------------------------- */
ALTER TABLE pur.Orders ADD CurrencyId SMALLINT NULL CONSTRAINT FK_PurchaseOrders_Currency REFERENCES base.Currencies (Id), ExchangeRate DECIMAL(19,6) NULL;
GO
ALTER TABLE pur.Orders ADD CONSTRAINT CK_PurchaseOrders_Currency CHECK ((CurrencyId IS NULL AND ExchangeRate IS NULL) OR (CurrencyId IS NOT NULL AND ExchangeRate > 0));
GO

-- فی و تخفیف به ریال (سفارش ارزی با نرخ خودش)، برای پیشنهاد فی فاکتور
ALTER VIEW pur.vOrderProgress AS
SELECT x.LineId, x.OrderId, x.DocNo, x.DocDate, x.PartyId, x.WarehouseId, x.[Status], x.DeliveryDate, x.RowNo, x.ItemId, x.Quantity, x.Done,
       CASE WHEN x.[Status] = 1 AND x.Quantity > x.Done THEN x.Quantity - x.Done ELSE 0 END AS Remaining, x.UnitPrice, x.Discount, x.RequestLineId
FROM (SELECT l.Id AS LineId, o.Id AS OrderId, o.DocNo, o.DocDate, o.SupplierId AS PartyId, o.WarehouseId, o.[Status], o.DeliveryDate, l.RowNo, l.ItemId, l.Quantity,
             CAST(l.UnitPrice * ISNULL(o.ExchangeRate, 1) AS DECIMAL(24,4)) AS UnitPrice, CAST(l.Discount * ISNULL(o.ExchangeRate, 1) AS DECIMAL(24,4)) AS Discount, l.RequestLineId,
             ISNULL((SELECT SUM(s.Quantity) FROM inv.StockDocLines s WHERE s.PurchaseOrderLineId = l.Id), 0) AS Done
      FROM pur.OrderLines l JOIN pur.Orders o ON o.Id = l.OrderId) x;
GO

CREATE TABLE pur.ImportFiles (
    Id             BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ImportFiles PRIMARY KEY,
    DocNo          INT           NOT NULL CONSTRAINT UQ_ImportFiles_No UNIQUE,
    DocDate        DATE          NOT NULL,
    SupplierId     INT           NOT NULL CONSTRAINT FK_ImportFiles_Supplier REFERENCES base.Persons (Id),
    CurrencyId     SMALLINT      NOT NULL CONSTRAINT FK_ImportFiles_Currency REFERENCES base.Currencies (Id),
    OrderId        BIGINT        NULL CONSTRAINT FK_ImportFiles_Order REFERENCES pur.Orders (Id),
    RegistrationNo NVARCHAR(50)  NULL,                       -- شماره ثبت سفارش
    Incoterm       NVARCHAR(20)  NULL,                       -- شرایط تحویل (FOB، CIF، ...)
    InvoiceNo      NVARCHAR(50)  NULL,                       -- شماره فاکتور فروشنده خارجی
    InvoiceDate    DATE          NULL,                       -- تاریخ انتقال مالکیت؛ با آن سند فاکتور خارجی صادر می‌شود
    ExchangeRate   DECIMAL(19,6) NULL,
    Amount         DECIMAL(24,4) NOT NULL,                   -- جمع ارزی کالاها
    [Description]  NVARCHAR(500) NULL,
    CreatedBy      INT           NOT NULL,
    CreatedAt      DATETIME2(0)  NOT NULL,
    UpdatedAt      DATETIME2(0)  NULL,
    CONSTRAINT CK_ImportFiles_Invoice CHECK ((InvoiceDate IS NULL AND ExchangeRate IS NULL) OR (InvoiceDate IS NOT NULL AND ExchangeRate > 0)),
    CONSTRAINT CK_ImportFiles_Amount CHECK (Amount >= 0)
);
CREATE INDEX IX_ImportFiles_Date ON pur.ImportFiles (DocDate);
CREATE INDEX IX_ImportFiles_Supplier ON pur.ImportFiles (SupplierId, DocDate);
GO

CREATE TABLE pur.ImportLines (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ImportLines PRIMARY KEY,
    FileId        BIGINT        NOT NULL CONSTRAINT FK_ImportLines_File REFERENCES pur.ImportFiles (Id) ON DELETE CASCADE,
    RowNo         SMALLINT      NOT NULL,
    ItemId        INT           NOT NULL CONSTRAINT FK_ImportLines_Item REFERENCES inv.Items (Id),
    Quantity      DECIMAL(24,6) NOT NULL,
    UnitPrice     DECIMAL(24,6) NOT NULL,                    -- به ارز پرونده
    Amount        DECIMAL(24,4) NOT NULL,
    [Weight]      DECIMAL(24,6) NULL,                        -- وزن کل ردیف، برای هزینه‌هایی که با وزن سرشکن می‌شوند
    [Description] NVARCHAR(500) NULL,
    CONSTRAINT CK_ImportLines_Values CHECK (Quantity > 0 AND UnitPrice > 0 AND Amount > 0 AND ([Weight] IS NULL OR [Weight] > 0))
);
CREATE INDEX IX_ImportLines_File ON pur.ImportLines (FileId, RowNo);
CREATE INDEX IX_ImportLines_Item ON pur.ImportLines (ItemId);
GO

CREATE TABLE pur.ImportCostTypes (
    Id        SMALLINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ImportCostTypes PRIMARY KEY,
    Title     NVARCHAR(100) NOT NULL CONSTRAINT UQ_ImportCostTypes_Title UNIQUE,
    AccountId INT           NOT NULL CONSTRAINT FK_ImportCostTypes_Account REFERENCES fin.Accounts (Id),   -- معین سفارشات خارجی با تفصیلی پرونده
    Basis     TINYINT       NOT NULL CONSTRAINT CK_ImportCostTypes_Basis CHECK (Basis IN (1, 2, 3)),        -- مبنای سرشکن: 1 ارزش، 2 مقدار، 3 وزن
    IsActive  BIT           NOT NULL CONSTRAINT DF_ImportCostTypes_Active DEFAULT (1)
);
INSERT pur.ImportCostTypes (Title, AccountId, Basis)
SELECT x.Title, a.Id, x.Basis
FROM (VALUES (N'ثبت سفارش و مجوز', '2101', 1), (N'بیمه حمل', '2102', 1), (N'کارمزد خرید و حواله ارز', '2103', 1), (N'حمل خارجی', '2104', 3), (N'حمل داخلی', '2104', 3),
             (N'حقوق و عوارض گمرکی', '2105', 1), (N'ترخیص و انبارداری گمرک', '2106', 1), (N'بازرسی', '2107', 1), (N'سایر هزینه‌های سفارش', '2108', 1)) x (Title, Code, Basis)
JOIN fin.Accounts a ON a.Code = x.Code AND a.[Level] = 3;
GO

CREATE TABLE pur.ImportCosts (
    Id             BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ImportCosts PRIMARY KEY,
    DocNo          INT           NOT NULL CONSTRAINT UQ_ImportCosts_No UNIQUE,
    FileId         BIGINT        NOT NULL CONSTRAINT FK_ImportCosts_File REFERENCES pur.ImportFiles (Id),
    DocDate        DATE          NOT NULL,
    TypeId         SMALLINT      NOT NULL CONSTRAINT FK_ImportCosts_Type REFERENCES pur.ImportCostTypes (Id),
    SupplierId     INT           NOT NULL CONSTRAINT FK_ImportCosts_Supplier REFERENCES base.Persons (Id),  -- گمرک، بیمه، شرکت حمل، صرافی
    PayableKind    TINYINT       NOT NULL CONSTRAINT CK_ImportCosts_Payable CHECK (PayableKind IN (1, 2)),
    InvoiceNo      NVARCHAR(50)  NULL,
    CurrencyId     SMALLINT      NULL CONSTRAINT FK_ImportCosts_Currency REFERENCES base.Currencies (Id),
    CurrencyAmount DECIMAL(24,4) NULL,
    ExchangeRate   DECIMAL(19,6) NULL,
    Amount         DECIMAL(24,4) NOT NULL,                   -- ریال، بدون ارزش افزوده
    VatAmount      DECIMAL(24,4) NOT NULL,                   -- قابل استرداد؛ در بهای کالا نمی‌آید
    Basis          TINYINT       NOT NULL CONSTRAINT CK_ImportCosts_Basis CHECK (Basis IN (1, 2, 3)),
    [Description]  NVARCHAR(500) NULL,
    CreatedBy      INT           NOT NULL,
    CreatedAt      DATETIME2(0)  NOT NULL,
    UpdatedAt      DATETIME2(0)  NULL,
    CONSTRAINT CK_ImportCosts_Amounts CHECK (Amount >= 0 AND VatAmount >= 0 AND Amount + VatAmount > 0),
    CONSTRAINT CK_ImportCosts_Currency CHECK ((CurrencyId IS NULL AND CurrencyAmount IS NULL AND ExchangeRate IS NULL) OR (CurrencyId IS NOT NULL AND CurrencyAmount > 0 AND ExchangeRate > 0 AND VatAmount = 0))
);
CREATE INDEX IX_ImportCosts_File ON pur.ImportCosts (FileId);
CREATE INDEX IX_ImportCosts_Supplier ON pur.ImportCosts (SupplierId, DocDate);
GO

-- فاکتور خریدی که از پرونده خارجی ساخته شده (بها = فاکتور خارجی + سهم هزینه‌ها)
ALTER TABLE pur.PurchaseInvoices ADD ImportFileId BIGINT NULL CONSTRAINT FK_PurchaseInvoices_Import REFERENCES pur.ImportFiles (Id);
GO
CREATE UNIQUE INDEX UX_PurchaseInvoices_Import ON pur.PurchaseInvoices (ImportFileId) WHERE ImportFileId IS NOT NULL;
GO

/* ---------------------------------------------------------------------
   ۶) الگوهای سند
   --------------------------------------------------------------------- */
DECLARE @T INT, @CashFx INT, @BankFx INT, @Transit INT, @VatIn INT, @Trade INT, @Other INT, @Operating INT, @NonOperating INT;
SELECT @CashFx = MAX(CASE Code WHEN '2802' THEN Id END), @BankFx = MAX(CASE Code WHEN '2812' THEN Id END), @Transit = MAX(CASE Code WHEN '2250' THEN Id END),
       @VatIn = MAX(CASE Code WHEN '2541' THEN Id END), @Trade = MAX(CASE Code WHEN '5011' THEN Id END), @Other = MAX(CASE Code WHEN '5111' THEN Id END),
       @Operating = MAX(CASE Code WHEN '6402' THEN Id END), @NonOperating = MAX(CASE Code WHEN '6510' THEN Id END)
FROM fin.Accounts WHERE [Level] = 3;
IF @CashFx IS NULL OR @BankFx IS NULL OR @Transit IS NULL OR @VatIn IS NULL OR @Trade IS NULL OR @Other IS NULL OR @Operating IS NULL OR @NonOperating IS NULL
    THROW 50531, N'یکی از معین‌های 2802، 2812، 2250، 2541، 5011، 5111، 6402 یا 6510 پیدا نشد.', 1;

INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder)
SELECT t.Id, x.LineKey, x.Title, CASE t.SourceDocType WHEN 'trs_payment' THEN 2 ELSE 1 END, CASE x.LineKey WHEN 'cash_fx' THEN @CashFx ELSE @BankFx END, NULL, x.Hint, x.Sort
FROM fin.PostingTemplates t CROSS JOIN (VALUES ('cash_fx', N'صندوق ارزی', N'صندوق', 8), ('bank_fx', N'حساب بانکی ارزی', N'حساب بانکی', 9)) x (LineKey, Title, Hint, Sort)
WHERE t.SourceDocType IN ('trs_receipt', 'trs_payment', 'trs_transfer');

INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder)
SELECT Id, 'import', N'بستانکار: معین‌های پرونده خرید خارجی', 2, NULL, 'source', N'پرونده خرید خارجی', 9 FROM fin.PostingTemplates WHERE SourceDocType = 'pur_invoice';

INSERT fin.PostingTemplates (SourceDocType, Title, SourceModule) VALUES ('fx_revaluation', N'تسعیر ارز', 'currency');
SET @T = SCOPE_IDENTITY();
INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder) VALUES
    (@T, 'operating',     N'سود (زیان) تسعیر عملیاتی',    2, @Operating,    NULL, NULL, 1),
    (@T, 'nonoperating',  N'سود (زیان) تسعیر غیرعملیاتی', 2, @NonOperating, NULL, NULL, 2);

INSERT fin.PostingTemplates (SourceDocType, Title, SourceModule) VALUES ('pur_import', N'فاکتور خرید خارجی', 'purchases');
SET @T = SCOPE_IDENTITY();
INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder) VALUES
    (@T, 'goods',   N'کالای در راه',                1, @Transit, NULL, N'پرونده خرید خارجی', 1),
    (@T, 'payable', N'بستانکار: فروشنده خارجی',     2, @Trade,   NULL, N'فروشنده',           2);

INSERT fin.PostingTemplates (SourceDocType, Title, SourceModule) VALUES ('pur_import_cost', N'هزینه خرید خارجی', 'purchases');
SET @T = SCOPE_IDENTITY();
INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder) VALUES
    (@T, 'cost',          N'هزینه سفارش (معین نوع هزینه)',   1, NULL,   'source', N'پرونده خرید خارجی', 1),
    (@T, 'vat',           N'مالیات و عوارض ارزش افزوده',     1, @VatIn, NULL,     NULL,                 2),
    (@T, 'payable_trade', N'بستانکار: پرداختنی تجاری',       2, @Trade, NULL,     N'طرف حساب',          3),
    (@T, 'payable_other', N'بستانکار: سایر پرداختنی‌ها',      2, @Other, NULL,     N'طرف حساب',          4);
GO

/* ---------------------------------------------------------------------
   ۷) فاکتورهای باز: بدهی خرید خارجی ارزی است و با مانده ارزی دنبال می‌شود؛ هزینه‌های ریالی پرونده مثل فاکتور تسویه می‌شوند (نوع ۶)
   --------------------------------------------------------------------- */
ALTER TABLE trs.InvoiceSettlements DROP CONSTRAINT CK_InvoiceSettlements_Kinds;
ALTER TABLE trs.InvoiceSettlements ADD CONSTRAINT CK_InvoiceSettlements_Kinds
    CHECK ((SourceKind = 1 AND InvoiceKind IN (1, 5)) OR (SourceKind = 2 AND InvoiceKind IN (2, 3, 4, 6)));
GO

ALTER VIEW trs.vInvoices AS
WITH acc AS (
    SELECT t.SourceDocType, l.LineKey, l.AccountId
    FROM fin.PostingTemplates t JOIN fin.PostingTemplateLines l ON l.TemplateId = t.Id
    WHERE t.SourceDocType IN ('sls_invoice', 'pur_invoice', 'expense_invoice', 'ast_acquire', 'ast_out', 'pur_import_cost')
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
    FROM pur.PurchaseInvoices i WHERE i.ImportFileId IS NULL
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
    UNION ALL
    SELECT CAST(6 AS TINYINT), c.Id, c.DocNo, c.DocDate, NULL, c.SupplierId, CONCAT(N'پرونده ', RIGHT(CONCAT('000000', f.DocNo), 6), CASE WHEN c.InvoiceNo IS NULL THEN N'' ELSE CONCAT(N'، ', c.InvoiceNo) END),
           (SELECT a.AccountId FROM acc a WHERE a.SourceDocType = 'pur_import_cost' AND a.LineKey = CASE c.PayableKind WHEN 1 THEN 'payable_trade' ELSE 'payable_other' END),
           c.Amount + c.VatAmount, 0
    FROM pur.ImportCosts c JOIN pur.ImportFiles f ON f.Id = c.FileId WHERE c.CurrencyId IS NULL
) x;
GO

-- دریافت و پرداختی که حساب طرف مقابلش ارزی ثبت شده، بدهی ارزی را می‌بندد و برای تسویه فاکتور ریالی به کار نمی‌آید
ALTER VIEW trs.vSettlementSources AS
SELECT x.Kind, x.Id, x.DocNo, x.DocDate, x.PersonId, x.AccountId, x.TypeTitle, x.Total, x.Voided,
       ISNULL((SELECT SUM(s.Amount) FROM trs.InvoiceSettlements s WHERE s.SourceKind = x.Kind AND s.SourceId = x.Id), 0) AS Settled
FROM (
    SELECT CAST(1 AS TINYINT) AS Kind, r.Id, r.DocNo, r.DocDate, r.PersonId, t.AccountId, t.Title AS TypeTitle,
           ISNULL((SELECT SUM(l.Amount) FROM trs.ReceiptLines l WHERE l.ReceiptId = r.Id AND (r.PartyInCurrency = 0 OR l.CurrencyId IS NULL)), 0) AS Total,
           ISNULL((SELECT SUM(c.Amount) FROM trs.ReceivedCheques c JOIN trs.ReceiptLines l ON l.Id = c.ReceiptLineId
                   WHERE l.ReceiptId = r.Id AND c.[Status] = 6), 0) AS Voided
    FROM trs.Receipts r JOIN trs.TransactionTypes t ON t.Id = r.TypeId
    WHERE r.IsOpening = 0
    UNION ALL
    SELECT CAST(2 AS TINYINT), p.Id, p.DocNo, p.DocDate, p.PersonId, t.AccountId, t.Title,
           ISNULL((SELECT SUM(l.Amount) FROM trs.PaymentLines l WHERE l.PaymentId = p.Id AND (p.PartyInCurrency = 0 OR l.CurrencyId IS NULL)), 0),
           ISNULL((SELECT SUM(c.Amount) FROM trs.IssuedCheques c JOIN trs.PaymentLines l ON l.Id = c.PaymentLineId
                   WHERE l.PaymentId = p.Id AND c.[Status] = 3), 0)
    FROM trs.Payments p JOIN trs.TransactionTypes t ON t.Id = p.TypeId
    WHERE p.IsOpening = 0
) x;
GO

PRINT N'ارز، تسعیر و خرید خارجی آماده شد.';
GO
