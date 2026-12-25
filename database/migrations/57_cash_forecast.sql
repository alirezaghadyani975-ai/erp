/* =====================================================================
   57 - پیش‌بینی نقدینگی

   - trs.CashPlans: دریافت و پرداخت‌های ثابت که فرمی در برنامه ندارند (اجاره، قسط وام بانکی، مالیات، ...): یک‌بار یا تکرارشونده.
     نوبت گذشته «انجام‌شده» فرض می‌شود؛ DoneThrough برای نوبتی است که زودتر انجام شده.
   - trs.CashDates: تاریخی که کاربر برای رسیدن یا دادن پول یک فاکتور، چک، سفارش یا حقوق انتظار دارد، یا «حساب نشود».
     SourceKind: 1 تا 6 = انواع فاکتور trs.vInvoices، 11 چک دریافتنی، 12 چک پرداختنی، 21 سفارش فروش، 22 سفارش خرید،
     31 حقوق، 32 بیمه حقوق، 33 مالیات حقوق (SourceId = pay.Runs)، 41 بدهی ارزی (SourceId = شخص * 1000 + ارز).
   - trs.CashForecastSettings: یک ردیف؛ حداقل موجودی و پیش‌فرض مهلت‌ها.
   - trs.vForecastOrders: باقی سفارش‌های باز که هنوز فاکتور نشده (تحویل‌شده بی‌فاکتور هم هست)، با ارزش افزوده و به ریال.
   - trs.vForecastPayroll: خالص، پرداخت‌شده، بیمه و مالیات هر اجرای قطعی حقوق.
   خود پیش‌بینی جایی ذخیره نمی‌شود و هر بار از داده زنده حساب می‌شود.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE trs.CashPlans (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CashPlans PRIMARY KEY,
    Title         NVARCHAR(150) NOT NULL,
    Direction     TINYINT       NOT NULL CONSTRAINT CK_CashPlans_Direction CHECK (Direction IN (1, 2)),   -- 1 دریافت، 2 پرداخت
    Amount        DECIMAL(24,4) NOT NULL CONSTRAINT CK_CashPlans_Amount CHECK (Amount > 0),               -- هر نوبت
    FirstDate     DATE          NOT NULL,
    Repeat        TINYINT       NOT NULL CONSTRAINT CK_CashPlans_Repeat CHECK (Repeat BETWEEN 0 AND 5),   -- 0 یک‌بار، 1 هفتگی، 2 ماهانه، 3 سه‌ماهه، 4 شش‌ماهه، 5 سالانه
    Occurrences   SMALLINT      NULL,                                                                     -- تعداد نوبت؛ خالی = ادامه دارد
    DoneThrough   DATE          NULL,
    PersonId      INT           NULL CONSTRAINT FK_CashPlans_Person REFERENCES base.Persons (Id),
    BankAccountId INT           NULL CONSTRAINT FK_CashPlans_Bank REFERENCES trs.BankAccounts (Id),
    IsActive      BIT           NOT NULL,
    [Description] NVARCHAR(500) NULL,
    CONSTRAINT CK_CashPlans_Occurrences CHECK (Occurrences IS NULL OR (Occurrences BETWEEN 1 AND 1000 AND Repeat <> 0))
);
CREATE INDEX IX_CashPlans_Person ON trs.CashPlans (PersonId) WHERE PersonId IS NOT NULL;
CREATE INDEX IX_CashPlans_Bank ON trs.CashPlans (BankAccountId) WHERE BankAccountId IS NOT NULL;
GO

CREATE TABLE trs.CashDates (
    Id           BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CashDates PRIMARY KEY,
    SourceKind   TINYINT       NOT NULL CONSTRAINT CK_CashDates_Kind CHECK (SourceKind IN (1, 2, 3, 4, 5, 6, 11, 12, 21, 22, 31, 32, 33, 41)),
    SourceId     BIGINT        NOT NULL,
    ExpectedDate DATE          NULL,
    Excluded     BIT           NOT NULL,
    Note         NVARCHAR(200) NULL,
    CONSTRAINT UQ_CashDates_Source UNIQUE (SourceKind, SourceId),
    CONSTRAINT CK_CashDates_Value CHECK ((Excluded = 1 AND ExpectedDate IS NULL) OR (Excluded = 0 AND ExpectedDate IS NOT NULL))
);
GO

CREATE TABLE trs.CashForecastSettings (
    Id             TINYINT       NOT NULL CONSTRAINT PK_CashForecastSettings PRIMARY KEY CONSTRAINT CK_CashForecastSettings_One CHECK (Id = 1),
    MinBalance     DECIMAL(24,4) NOT NULL CONSTRAINT CK_CashForecastSettings_Min CHECK (MinBalance >= 0),
    ReceivableDays SMALLINT      NOT NULL,   -- مهلت فاکتور فروش و سفارشی که سررسید و مهلت مشتری ندارد
    PayableDays    SMALLINT      NOT NULL,   -- مهلت خرید و هزینه‌ها (سررسید ندارند)
    CustomerDelay  SMALLINT      NOT NULL,   -- مشتری معمولاً چند روز بعد از سررسید می‌دهد
    OverdueDays    SMALLINT      NOT NULL,   -- طلب سررسیدگذشته چند روز دیگر می‌رسد
    DoubtfulDays   SMALLINT      NOT NULL,   -- طلبی که بیش از این گذشته حساب نمی‌شود
    CollectDays    TINYINT       NOT NULL,   -- وصول چک چند روز کاری بعد از سررسید به حساب می‌نشیند
    UseOrders      BIT           NOT NULL,
    UsePayroll     BIT           NOT NULL,
    PayDay         TINYINT       NOT NULL,   -- حقوق هر ماه، روز چندم ماه بعد
    CONSTRAINT CK_CashForecastSettings_Days CHECK (ReceivableDays BETWEEN 0 AND 1000 AND PayableDays BETWEEN 0 AND 1000 AND CustomerDelay BETWEEN 0 AND 365
        AND OverdueDays BETWEEN 0 AND 365 AND DoubtfulDays BETWEEN 1 AND 3000 AND CollectDays <= 10 AND PayDay BETWEEN 1 AND 31)
);
INSERT trs.CashForecastSettings (Id, MinBalance, ReceivableDays, PayableDays, CustomerDelay, OverdueDays, DoubtfulDays, CollectDays, UseOrders, UsePayroll, PayDay)
VALUES (1, 0, 30, 30, 0, 30, 180, 1, 1, 1, 5);
GO

-- باقی هر ردیف سفارش = مقدار سفارش (اگر بسته شده: مقدار تحویل‌شده) منهای فاکتورشده؛ مبلغ به همان نسبت
CREATE VIEW trs.vForecastOrders AS
SELECT x.Kind, x.Id, x.DocNo, x.DocDate, x.DeliveryDate, x.PersonId, CAST(SUM(x.Amount * (x.Due - x.Invoiced) / x.Quantity) AS DECIMAL(24,4)) AS Amount
FROM (
    SELECT CAST(21 AS TINYINT) AS Kind, o.Id, o.DocNo, o.DocDate, o.DeliveryDate, o.CustomerId AS PersonId, l.Amount + l.VatAmount AS Amount, l.Quantity,
           CASE WHEN o.[Status] = 1 AND p.Done < l.Quantity THEN l.Quantity ELSE p.Done END AS Due,
           ISNULL((SELECT SUM(v.Quantity) FROM sls.SalesInvoiceLines v JOIN inv.StockDocLines s ON s.Id = v.IssueLineId WHERE s.SalesOrderLineId = l.Id), 0)
         + ISNULL((SELECT SUM(v.Quantity) FROM sls.SalesInvoiceLines v WHERE v.OrderLineId = l.Id AND v.IssueLineId IS NULL), 0) AS Invoiced
    FROM sls.OrderLines l JOIN sls.Orders o ON o.Id = l.OrderId JOIN sls.vOrderProgress p ON p.LineId = l.Id
    UNION ALL
    -- سفارشی که فاکتور خارجی‌اش صادر شده، از آن پس بدهی ارزی است
    SELECT CAST(22 AS TINYINT), o.Id, o.DocNo, o.DocDate, o.DeliveryDate, o.SupplierId, (l.Amount + l.VatAmount) * ISNULL(o.ExchangeRate, 1), l.Quantity,
           CASE WHEN o.[Status] = 1 AND p.Done < l.Quantity THEN l.Quantity ELSE p.Done END,
           ISNULL((SELECT SUM(v.Quantity) FROM pur.PurchaseInvoiceLines v JOIN inv.StockDocLines s ON s.Id = v.ReceiptLineId WHERE s.PurchaseOrderLineId = l.Id), 0)
    FROM pur.OrderLines l JOIN pur.Orders o ON o.Id = l.OrderId JOIN pur.vOrderProgress p ON p.LineId = l.Id
    WHERE NOT EXISTS (SELECT 1 FROM pur.ImportFiles f WHERE f.OrderId = o.Id AND f.InvoiceDate IS NOT NULL)
) x
WHERE x.Due > x.Invoiced
GROUP BY x.Kind, x.Id, x.DocNo, x.DocDate, x.DeliveryDate, x.PersonId;
GO

CREATE VIEW trs.vForecastPayroll AS
SELECT r.Id, r.[Year], r.[Month], r.WorkshopId, w.Title AS Workshop,
       ISNULL(x.Net, 0) AS Net, ISNULL(x.Insurance, 0) AS Insurance, ISNULL(x.Tax, 0) AS Tax,
       ISNULL((SELECT SUM(pl.Amount) FROM pay.SalaryPayments p JOIN pay.SalaryPaymentLines pl ON pl.PaymentId = p.Id WHERE p.RunId = r.Id), 0) AS Paid
FROM pay.Runs r JOIN hr.Workshops w ON w.Id = r.WorkshopId
     OUTER APPLY (SELECT SUM(CASE i.Kind WHEN 1 THEN l.Amount WHEN 2 THEN -l.Amount ELSE 0 END) AS Net,
                         SUM(CASE WHEN i.Code IN ('INS_WORKER', 'INS_EMPLOYER', 'INS_UNEMP') THEN l.Amount ELSE 0 END) AS Insurance,
                         SUM(CASE WHEN i.Source = 5 THEN l.Amount ELSE 0 END) AS Tax
                  FROM pay.RunLines l JOIN pay.PayItems i ON i.Id = l.PayItemId WHERE l.RunId = r.Id) x
WHERE r.[Status] = 3;
GO

PRINT N'پیش‌بینی نقدینگی آماده شد.';
GO
