/* =====================================================================
   36 - فاکتور خرید دیررس در بهای تمام‌شده، و سقف انتقال مرخصی به سال بعد

   ۱) فاکتور خریدی که بعد از دائم شدن سند بهای تمام‌شده ماهِ رسید برسد (یا اصلاح و حذف شود):
      - ماه بسته دیگر «نیازمند محاسبه دوباره» علامت نمی‌خورد (پیش از این محاسبه همه ماه‌های بعد را قفل می‌کرد).
      - اختلاف مبلغ فاکتور با بهای ثبت‌شده رسید در اولین ماه باز حساب می‌شود: سهم مقداری که هنوز در انبار است روی موجودی
        و سهم کالای خارج‌شده روی بهای تمام‌شده گروه کالا. هر سهم یک ردیف inv.CostAdjustments است.
   ۲) پارامتر LEAVE_CARRY_DAYS: حداکثر مرخصی مانده‌ای که از پایان سال به سال بعد می‌رود (ماده ۶۶ قانون کار: ۹ روز).
      اگر این پارامتر برای سالی تعریف نشده باشد، مانده بدون سقف منتقل می‌شود.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE inv.CostAdjustments (
    Id            INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CostAdjustments PRIMARY KEY,
    RunId         INT           NOT NULL CONSTRAINT FK_CostAdjustments_Run REFERENCES inv.CostRuns (Id) ON DELETE CASCADE,
    ReceiptLineId BIGINT        NOT NULL CONSTRAINT FK_CostAdjustments_Line REFERENCES inv.StockDocLines (Id),
    ItemId        INT           NOT NULL CONSTRAINT FK_CostAdjustments_Item REFERENCES inv.Items (Id),
    WarehouseId   INT           NULL     CONSTRAINT FK_CostAdjustments_Warehouse REFERENCES inv.Warehouses (Id), -- NULL = سهم کالای خارج‌شده (بهای تمام‌شده)
    Amount        DECIMAL(24,4) NOT NULL,
    CONSTRAINT UQ_CostAdjustments UNIQUE (RunId, ReceiptLineId, WarehouseId),
    CONSTRAINT CK_CostAdjustments_Amount CHECK (Amount <> 0)
);
CREATE INDEX IX_CostAdjustments_Line ON inv.CostAdjustments (ReceiptLineId);
CREATE INDEX IX_CostAdjustments_Item ON inv.CostAdjustments (ItemId);
GO

-- فاکتور خرید مسدود نمی‌شود؛ فقط ماه‌های بعد از آخرین سند دائم بهای تمام‌شده علامت می‌خورند
ALTER TRIGGER pur.trg_PurchaseInvoiceLines_CostRuns ON pur.PurchaseInvoiceLines AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @From DATE = (SELECT MIN(d.DocDate)
                          FROM (SELECT ReceiptLineId FROM inserted UNION SELECT ReceiptLineId FROM deleted) x
                          JOIN inv.StockDocLines l ON l.Id = x.ReceiptLineId
                          JOIN inv.StockDocs d ON d.Id = l.DocId);
    IF @From IS NULL RETURN;
    DECLARE @Closed DATE = (SELECT MAX(r.EndDate) FROM inv.CostRuns r
                            JOIN fin.Vouchers v ON v.SourceModule = 'inventory' AND v.SourceDocType = 'inv_cost' AND v.SourceDocumentId = r.Id
                            WHERE v.[Status] = 3);
    UPDATE inv.CostRuns SET [Status] = 2
    WHERE EndDate >= @From AND EndDate > ISNULL(@Closed, '0001-01-01') AND [Status] = 1;
END;
GO

-- ماه‌های بسته‌ای که با فاکتور دیررس علامت خورده و قفل شده بودند
UPDATE r SET [Status] = 1
FROM inv.CostRuns r
WHERE r.[Status] = 2
  AND r.EndDate <= (SELECT MAX(c.EndDate) FROM inv.CostRuns c
                    JOIN fin.Vouchers v ON v.SourceModule = 'inventory' AND v.SourceDocType = 'inv_cost' AND v.SourceDocumentId = c.Id
                    WHERE v.[Status] = 3);
GO

INSERT pay.YearParams ([Year], Code, Title, [Value])
SELECT [Year], 'LEAVE_CARRY_DAYS', N'سقف انتقال مرخصی مانده به سال بعد (روز)', 9
FROM (SELECT DISTINCT [Year] FROM pay.YearParams) y
WHERE NOT EXISTS (SELECT 1 FROM pay.YearParams p WHERE p.[Year] = y.[Year] AND p.Code = 'LEAVE_CARRY_DAYS');
GO
