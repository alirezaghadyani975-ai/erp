/* =====================================================================
   42 - حلقه فروش: تسویه فاکتورها، اعتبار مشتری، لیست قیمت و پیش‌فاکتور

   - trs.InvoiceSettlements: چه مبلغی از هر دریافت (یا پرداخت) بابت کدام فاکتور است. سند حسابداری ندارد؛ فقط می‌گوید کدام فاکتور باز مانده.
     دریافت با نوعی که معینش همان معین طلب فاکتور است تسویه می‌کند (پیش‌دریافت با معین جدا نه)؛ فرم اول دوره هم نه.
   - trs.vInvoices و trs.vSettlementSources: مانده فاکتورها و مبلغ آزاد دریافت‌ها/پرداخت‌ها. چک عودت‌شده یا باطل‌شده از مبلغ منبع کم است،
     چون در دفتر هم طلب یا بدهی دوباره زنده می‌شود؛ چک برگشتی (معین اسناد برگشتی) تا عودت نشده تسویه را به هم نمی‌زند.
   - sls.CustomerTerms: سقف اعتبار، مهلت پرداخت و لیست قیمت هر مشتری.
   - sls.PriceLists: لیست قیمت تاریخ‌دار؛ قیمت فروش: لیست مشتری، بعد لیست پیش‌فرض، بعد قیمت خود کالا.
   - sls.Quotes: پیش‌فاکتور؛ سند ندارد. فاکتوری که از آن ساخته شود QuoteId دارد.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

/* ---------------------------------------------------------------------
   ۱) لیست قیمت و شرایط مشتری
   --------------------------------------------------------------------- */
CREATE TABLE sls.PriceLists (
    Id        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PriceLists PRIMARY KEY,
    Title     NVARCHAR(100) NOT NULL CONSTRAINT UQ_PriceLists_Title UNIQUE,
    StartDate DATE          NOT NULL,
    EndDate   DATE          NULL,                                                     -- خالی = بی‌پایان
    IsDefault BIT           NOT NULL CONSTRAINT DF_PriceLists_Default DEFAULT (0),    -- برای مشتری بدون لیست
    IsActive  BIT           NOT NULL CONSTRAINT DF_PriceLists_Active DEFAULT (1),
    Notes     NVARCHAR(500) NULL,
    CONSTRAINT CK_PriceLists_Dates CHECK (EndDate IS NULL OR EndDate >= StartDate)
);
GO

CREATE TABLE sls.PriceListItems (
    Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PriceListItems PRIMARY KEY,
    PriceListId INT           NOT NULL CONSTRAINT FK_PriceListItems_List REFERENCES sls.PriceLists (Id) ON DELETE CASCADE,
    ItemId      INT           NOT NULL CONSTRAINT FK_PriceListItems_Item REFERENCES inv.Items (Id),
    Price       DECIMAL(24,4) NOT NULL,
    CONSTRAINT UQ_PriceListItems UNIQUE (PriceListId, ItemId),
    CONSTRAINT CK_PriceListItems_Price CHECK (Price > 0)
);
CREATE INDEX IX_PriceListItems_Item ON sls.PriceListItems (ItemId);
GO

CREATE TABLE sls.CustomerTerms (
    PersonId     INT           NOT NULL CONSTRAINT PK_CustomerTerms PRIMARY KEY CONSTRAINT FK_CustomerTerms_Person REFERENCES base.Persons (Id) ON DELETE CASCADE,
    CreditLimit  DECIMAL(24,4) NULL,                                                  -- خالی = بدون سقف
    CreditPolicy TINYINT       NOT NULL CONSTRAINT DF_CustomerTerms_Policy DEFAULT (2), -- 2 هشدار، 3 ممنوع
    TermDays     SMALLINT      NULL,                                                  -- مهلت پرداخت فاکتور (روز)
    PriceListId  INT           NULL CONSTRAINT FK_CustomerTerms_List REFERENCES sls.PriceLists (Id),
    Notes        NVARCHAR(500) NULL,
    CONSTRAINT CK_CustomerTerms_Limit  CHECK (CreditLimit >= 0),
    CONSTRAINT CK_CustomerTerms_Policy CHECK (CreditPolicy IN (2, 3)),
    CONSTRAINT CK_CustomerTerms_Days   CHECK (TermDays BETWEEN 0 AND 1000)
);
GO

/* ---------------------------------------------------------------------
   ۲) پیش‌فاکتور
   --------------------------------------------------------------------- */
CREATE TABLE sls.Quotes (
    Id             BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Quotes PRIMARY KEY,
    DocNo          INT           NOT NULL CONSTRAINT UQ_Quotes_No UNIQUE,
    DocDate        DATE          NOT NULL,
    ValidUntil     DATE          NULL,
    CustomerId     INT           NOT NULL CONSTRAINT FK_Quotes_Customer REFERENCES base.Persons (Id),
    [Status]       TINYINT       NOT NULL CONSTRAINT DF_Quotes_Status DEFAULT (1),   -- 1 باز، 2 تأیید مشتری، 3 ردشده
    GrossAmount    DECIMAL(24,4) NOT NULL,
    DiscountAmount DECIMAL(24,4) NOT NULL,
    VatAmount      DECIMAL(24,4) NOT NULL,
    [Description]  NVARCHAR(500) NULL,
    Terms          NVARCHAR(1000) NULL,                                              -- شرایط پرداخت و تحویل (در چاپ)
    CreatedBy      INT           NOT NULL,
    CreatedAt      DATETIME2(0)  NOT NULL CONSTRAINT DF_Quotes_CreatedAt DEFAULT (SYSUTCDATETIME()),
    UpdatedAt      DATETIME2(0)  NULL,
    CONSTRAINT CK_Quotes_Status  CHECK ([Status] IN (1, 2, 3)),
    CONSTRAINT CK_Quotes_Valid   CHECK (ValidUntil IS NULL OR ValidUntil >= DocDate),
    CONSTRAINT CK_Quotes_Amounts CHECK (GrossAmount >= 0 AND DiscountAmount >= 0 AND VatAmount >= 0)
);
CREATE INDEX IX_Quotes_Date ON sls.Quotes (DocDate);
CREATE INDEX IX_Quotes_Customer ON sls.Quotes (CustomerId, DocDate);
GO

CREATE TABLE sls.QuoteLines (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_QuoteLines PRIMARY KEY,
    QuoteId       BIGINT        NOT NULL CONSTRAINT FK_QuoteLines_Quote REFERENCES sls.Quotes (Id) ON DELETE CASCADE,
    RowNo         SMALLINT      NOT NULL,
    ItemId        INT           NOT NULL CONSTRAINT FK_QuoteLines_Item REFERENCES inv.Items (Id),
    Quantity      DECIMAL(24,6) NOT NULL,
    UnitPrice     DECIMAL(24,4) NOT NULL,
    Discount      DECIMAL(24,4) NOT NULL,
    Amount        DECIMAL(24,4) NOT NULL,   -- پس از تخفیف
    VatAmount     DECIMAL(24,4) NOT NULL,
    [Description] NVARCHAR(500) NULL,
    CONSTRAINT UQ_QuoteLines_Row    UNIQUE (QuoteId, RowNo),
    CONSTRAINT CK_QuoteLines_Values CHECK (Quantity > 0 AND UnitPrice >= 0 AND Discount >= 0 AND Amount >= 0 AND VatAmount >= 0)
);
CREATE INDEX IX_QuoteLines_Item ON sls.QuoteLines (ItemId);
GO

ALTER TABLE sls.SalesInvoices ADD
    DueDate DATE   NULL,
    QuoteId BIGINT NULL CONSTRAINT FK_SalesInvoices_Quote REFERENCES sls.Quotes (Id);
GO
ALTER TABLE sls.SalesInvoices ADD CONSTRAINT CK_SalesInvoices_Due CHECK (DueDate IS NULL OR DueDate >= DocDate);
CREATE INDEX IX_SalesInvoices_Quote ON sls.SalesInvoices (QuoteId) WHERE QuoteId IS NOT NULL;
GO

/* ---------------------------------------------------------------------
   ۳) تسویه فاکتورها
   --------------------------------------------------------------------- */
CREATE TABLE trs.InvoiceSettlements (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_InvoiceSettlements PRIMARY KEY,
    SourceKind  TINYINT       NOT NULL,   -- 1 دریافت، 2 پرداخت
    SourceId    BIGINT        NOT NULL,
    InvoiceKind TINYINT       NOT NULL,   -- 1 فروش، 2 خرید، 3 شناسایی هزینه
    InvoiceId   BIGINT        NOT NULL,
    Amount      DECIMAL(24,4) NOT NULL,
    CreatedBy   INT           NOT NULL,
    CreatedAt   DATETIME2(0)  NOT NULL CONSTRAINT DF_InvoiceSettlements_At DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT UQ_InvoiceSettlements UNIQUE (SourceKind, SourceId, InvoiceKind, InvoiceId),
    CONSTRAINT CK_InvoiceSettlements_Amount CHECK (Amount > 0),
    CONSTRAINT CK_InvoiceSettlements_Kinds CHECK ((SourceKind = 1 AND InvoiceKind = 1) OR (SourceKind = 2 AND InvoiceKind IN (2, 3)))
);
CREATE INDEX IX_InvoiceSettlements_Invoice ON trs.InvoiceSettlements (InvoiceKind, InvoiceId) INCLUDE (Amount);
GO

CREATE VIEW trs.vInvoices AS
WITH acc AS (
    SELECT t.SourceDocType, l.LineKey, l.AccountId
    FROM fin.PostingTemplates t JOIN fin.PostingTemplateLines l ON l.TemplateId = t.Id
    WHERE t.SourceDocType IN ('sls_invoice', 'pur_invoice', 'expense_invoice')
)
SELECT x.Kind, x.Id, x.DocNo, x.DocDate, x.DueDate, x.PersonId, x.Reference, x.AccountId, x.Total, x.Returned,
       ISNULL((SELECT SUM(s.Amount) FROM trs.InvoiceSettlements s WHERE s.InvoiceKind = x.Kind AND s.InvoiceId = x.Id), 0) AS Settled
FROM (
    SELECT CAST(1 AS TINYINT) AS Kind, i.Id, i.DocNo, i.DocDate, i.DueDate, i.CustomerId AS PersonId, CAST(NULL AS NVARCHAR(50)) AS Reference,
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
) x;
GO

CREATE VIEW trs.vSettlementSources AS
SELECT x.Kind, x.Id, x.DocNo, x.DocDate, x.PersonId, x.AccountId, x.TypeTitle, x.Total, x.Voided,
       ISNULL((SELECT SUM(s.Amount) FROM trs.InvoiceSettlements s WHERE s.SourceKind = x.Kind AND s.SourceId = x.Id), 0) AS Settled
FROM (
    SELECT CAST(1 AS TINYINT) AS Kind, r.Id, r.DocNo, r.DocDate, r.PersonId, t.AccountId, t.Title AS TypeTitle,
           ISNULL((SELECT SUM(l.Amount) FROM trs.ReceiptLines l WHERE l.ReceiptId = r.Id), 0) AS Total,
           ISNULL((SELECT SUM(c.Amount) FROM trs.ReceivedCheques c JOIN trs.ReceiptLines l ON l.Id = c.ReceiptLineId
                   WHERE l.ReceiptId = r.Id AND c.[Status] = 6), 0) AS Voided
    FROM trs.Receipts r JOIN trs.TransactionTypes t ON t.Id = r.TypeId
    WHERE r.IsOpening = 0
    UNION ALL
    SELECT CAST(2 AS TINYINT), p.Id, p.DocNo, p.DocDate, p.PersonId, t.AccountId, t.Title,
           ISNULL((SELECT SUM(l.Amount) FROM trs.PaymentLines l WHERE l.PaymentId = p.Id), 0),
           ISNULL((SELECT SUM(c.Amount) FROM trs.IssuedCheques c JOIN trs.PaymentLines l ON l.Id = c.PaymentLineId
                   WHERE l.PaymentId = p.Id AND c.[Status] = 3), 0)
    FROM trs.Payments p JOIN trs.TransactionTypes t ON t.Id = p.TypeId
    WHERE p.IsOpening = 0
) x;
GO

CREATE TRIGGER trs.trg_InvoiceSettlements_Check ON trs.InvoiceSettlements AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted s
               LEFT JOIN trs.vInvoices i ON i.Kind = s.InvoiceKind AND i.Id = s.InvoiceId
               LEFT JOIN trs.vSettlementSources r ON r.Kind = s.SourceKind AND r.Id = s.SourceId
               WHERE i.Id IS NULL OR r.Id IS NULL OR i.PersonId <> r.PersonId OR i.AccountId <> r.AccountId)
        THROW 50360, N'فاکتور و دریافت/پرداخت باید برای یک طرف حساب و یک معین باشند.', 1;
    IF EXISTS (SELECT 1 FROM inserted s JOIN trs.vInvoices i ON i.Kind = s.InvoiceKind AND i.Id = s.InvoiceId WHERE i.Settled > i.Total - i.Returned)
        THROW 50361, N'جمع تسویه از مانده فاکتور بیشتر است.', 1;
    IF EXISTS (SELECT 1 FROM inserted s JOIN trs.vSettlementSources r ON r.Kind = s.SourceKind AND r.Id = s.SourceId WHERE r.Settled > r.Total - r.Voided)
        THROW 50362, N'جمع تسویه از مبلغ دریافت یا پرداخت بیشتر است.', 1;
END;
GO

/* ---------------------------------------------------------------------
   ۴) بدهی مشتری برای کنترل اعتبار: مانده معین طلب فاکتور فروش (بدون شمردن دوباره سال بسته‌شده)، چک‌های وصول‌نشده
      (در صندوق، در جریان وصول، یا خرج‌شده‌ای که هنوز سررسید نشده) و چک‌های برگشتی و حقوقی
   --------------------------------------------------------------------- */
CREATE VIEW sls.vCustomerExposure AS
SELECT p.Id AS PersonId,
       ISNULL((SELECT SUM(l.Debit - l.Credit)
               FROM fin.DetailAccounts d
               JOIN fin.VoucherLines l ON l.Detail1Id = d.Id
               JOIN fin.Vouchers v ON v.Id = l.VoucherId
               WHERE d.PersonId = p.Id AND v.[Status] IN (2, 3) AND v.VoucherType <> 4
                 AND NOT (v.VoucherType = 1 AND ISNULL(v.SourceModule, '') = 'accounting')
                 AND l.AccountId = (SELECT tl.AccountId FROM fin.PostingTemplates t JOIN fin.PostingTemplateLines tl ON tl.TemplateId = t.Id
                                    WHERE t.SourceDocType = 'sls_invoice' AND tl.LineKey = 'receivable')), 0) AS Balance,
       ISNULL((SELECT SUM(c.Amount) FROM trs.ReceivedCheques c
               WHERE c.PersonId = p.Id AND (c.[Status] IN (1, 2) OR (c.[Status] = 7 AND c.DueDate >= CAST(SYSDATETIME() AS DATE)))), 0) AS OpenCheques,
       ISNULL((SELECT SUM(c.Amount) FROM trs.ReceivedCheques c WHERE c.PersonId = p.Id AND c.[Status] IN (4, 5)), 0) AS BouncedCheques
FROM base.Persons p;
GO
