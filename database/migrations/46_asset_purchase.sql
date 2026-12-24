/* =====================================================================
   46 - خرید دارایی ثابت از راه رسید انبار و فاکتور خرید

   - نوع کالای تازه 7 «دارایی ثابت»: فقط خریدنی؛ هر کالایش یک «نوع دارایی» دارد و معینش از همان می‌آید (نه از نوع کالا).
   - رسید خرید ← فاکتور خرید (معین دارایی بدهکار) ← برای هر عدد یک کارت اموال با وضعیت 3 «در انبار» و روش تأمین 5 «فاکتور خرید».
     کارت سند جدا ندارد؛ سندش همان سند فاکتور خرید است.
   - تحویل و بهره‌برداری: حواله تحویل دارایی (17، SourceModule = 'assets' و SourceId = شناسه دارایی)؛ استهلاک از همین تاریخ.
     رسید و حواله دارایی در سند بهای تمام‌شده ماه نمی‌آید (بها در معین دارایی است، نه موجودی).
   - برگشت از خرید: رویداد 6 «برگشت به فروشنده» روی کارتِ تحویل‌نشده.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

/* ---------------- نوع کالا و کالا ---------------- */
INSERT inv.ItemCategories (Id, Title, InventoryAccountId, CanPurchase, CanSell, CanConsume, CanProductionInput, CanProductionOutput, IsScrap, SortOrder)
VALUES (7, N'دارایی ثابت', NULL, 1, 0, 0, 0, 0, 0, 7);

ALTER TABLE inv.Items ADD AssetTypeId INT NULL CONSTRAINT FK_Items_AssetType REFERENCES ast.AssetGroups (Id);
GO
ALTER TABLE inv.Items ADD CONSTRAINT CK_Items_AssetType
    CHECK ((CategoryId = 7 AND AssetTypeId IS NOT NULL) OR (ISNULL(CategoryId, 0) <> 7 AND AssetTypeId IS NULL));
GO

-- گروه کالای آماده؛ معین‌های فروشش به کار نمی‌آید چون دارایی از فاکتور فروش فروخته نمی‌شود
INSERT inv.ItemGroups (Title, Kind, SalesAccountId, SalesReturnAccountId, PurchaseAccountId, CostAccountId, IsActive)
SELECT TOP (1) N'دارایی‌های ثابت', g.Kind, g.SalesAccountId, g.SalesReturnAccountId, g.PurchaseAccountId, g.CostAccountId, 1
FROM inv.ItemGroups g
WHERE g.Kind = 1 AND NOT EXISTS (SELECT 1 FROM inv.ItemGroups x WHERE x.Title = N'دارایی‌های ثابت')
ORDER BY CASE WHEN g.Title = N'کالای بازرگانی' THEN 0 ELSE 1 END, g.Id;
GO

/* ---------------- سند انبار ---------------- */
ALTER TABLE inv.StockDocs DROP CONSTRAINT CK_StockDocs_Type;
ALTER TABLE inv.StockDocs DROP CONSTRAINT CK_StockDocs_Party;
ALTER TABLE inv.StockDocs DROP CONSTRAINT CK_StockDocs_Source;
GO
ALTER TABLE inv.StockDocs ADD
    CONSTRAINT CK_StockDocs_Type CHECK (DocType IN (1, 2, 3, 4, 5, 6, 11, 12, 13, 14, 15, 16, 17)),
    CONSTRAINT CK_StockDocs_Party CHECK ((DocType IN (2, 3, 11, 12) AND PartyId IS NOT NULL) OR (DocType IN (1, 4, 5, 6, 13, 14, 15, 16, 17) AND PartyId IS NULL)),
    CONSTRAINT CK_StockDocs_Source CHECK (DocType NOT IN (4, 5, 6, 14, 15, 16, 17) OR SourceModule IS NOT NULL);
GO

ALTER TRIGGER inv.trg_StockDocLines_Category ON inv.StockDocLines AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @msg NVARCHAR(300);
    SELECT TOP (1) @msg = CONCAT(N'کالای «', i.Title, N'» از نوع «', c.Title, N'» است و ',
        CASE WHEN c.Id = 7 AND l.Quantity <> FLOOR(l.Quantity) THEN N'مقدارش باید عدد صحیح باشد.'
             ELSE CASE d.DocType WHEN 2 THEN N'خریدنی نیست (فقط تولید می‌شود).' WHEN 11 THEN N'فروختنی نیست.'
                       WHEN 14 THEN N'در تولید مصرف نمی‌شود.' WHEN 4 THEN N'محصول یا ضایعات تولید نیست.' WHEN 13 THEN N'در حواله مصرف نمی‌آید.'
                       WHEN 17 THEN N'حواله تحویل دارایی ندارد.' ELSE N'در این سند انبار نمی‌آید.' END END)
    FROM inserted l
    JOIN inv.StockDocs d ON d.Id = l.DocId
    JOIN inv.Items i ON i.Id = l.ItemId
    JOIN inv.ItemCategories c ON c.Id = i.CategoryId
    WHERE (d.DocType = 2 AND c.CanPurchase = 0) OR (d.DocType = 11 AND c.CanSell = 0) OR (d.DocType = 13 AND c.CanConsume = 0)
       OR (d.DocType = 14 AND c.CanProductionInput = 0) OR (d.DocType = 4 AND c.CanProductionOutput = 0 AND c.IsScrap = 0)
       OR (c.Id = 7 AND (d.DocType NOT IN (2, 5, 12, 15, 17) OR l.Quantity <> FLOOR(l.Quantity))) OR (c.Id <> 7 AND d.DocType = 17);
    IF @msg IS NOT NULL THROW 50320, @msg, 1;
END;
GO

/* ---------------- کارت اموال ---------------- */
ALTER TABLE ast.Assets DROP CONSTRAINT CK_Assets_Method;
ALTER TABLE ast.Assets DROP CONSTRAINT CK_Assets_Service;
ALTER TABLE ast.Assets DROP CONSTRAINT CK_Assets_Status;
ALTER TABLE ast.Assets ADD
    PurchaseInvoiceId BIGINT NULL CONSTRAINT FK_Assets_PurchaseInvoice REFERENCES pur.PurchaseInvoices (Id),
    ReceiptLineId     BIGINT NULL CONSTRAINT FK_Assets_ReceiptLine REFERENCES inv.StockDocLines (Id),
    UnitNo            INT    NULL;                                                     -- چندمین عدد همان ردیف رسید
GO
-- کارت «در انبار» (3) هنوز تاریخ بهره‌برداری ندارد و عمرش ممکن است هنگام تحویل وارد شود
ALTER TABLE ast.Assets ADD
    CONSTRAINT CK_Assets_Status   CHECK ([Status] IN (1, 2, 3)),
    CONSTRAINT CK_Assets_Method   CHECK (Method IN (0, 3) OR (Method = 1 AND (LifeMonths BETWEEN 1 AND 1200 OR ServiceDate IS NULL)) OR (Method = 2 AND ((AnnualRate > 0 AND AnnualRate <= 100) OR ServiceDate IS NULL))),
    CONSTRAINT CK_Assets_Service  CHECK (Method = 0 OR ServiceDate IS NOT NULL OR PurchaseInvoiceId IS NOT NULL),
    CONSTRAINT CK_Assets_InStock  CHECK ([Status] <> 3 OR (PurchaseInvoiceId IS NOT NULL AND ServiceDate IS NULL)),
    CONSTRAINT CK_Assets_Purchase CHECK ((PurchaseInvoiceId IS NULL AND ReceiptLineId IS NULL AND UnitNo IS NULL) OR (PurchaseInvoiceId IS NOT NULL AND ReceiptLineId IS NOT NULL AND UnitNo IS NOT NULL));
CREATE UNIQUE INDEX UX_Assets_ReceiptUnit ON ast.Assets (ReceiptLineId, UnitNo) WHERE ReceiptLineId IS NOT NULL;
CREATE INDEX IX_Assets_PurchaseInvoice ON ast.Assets (PurchaseInvoiceId) WHERE PurchaseInvoiceId IS NOT NULL;
GO

DROP INDEX UX_AssetDocs_Out ON ast.AssetDocs;
ALTER TABLE ast.AssetDocs DROP CONSTRAINT CK_AssetDocs_Kind;
ALTER TABLE ast.AssetDocs DROP CONSTRAINT CK_AssetDocs_Funding;
ALTER TABLE ast.AssetDocs DROP CONSTRAINT CK_AssetDocs_Out;
ALTER TABLE ast.AssetDocs ADD
    PurchaseReturnId BIGINT NULL CONSTRAINT FK_AssetDocs_PurchaseReturn REFERENCES pur.PurchaseReturns (Id);
GO
ALTER TABLE ast.AssetDocs ADD
    CONSTRAINT CK_AssetDocs_Kind    CHECK (Kind BETWEEN 1 AND 6),
    CONSTRAINT CK_AssetDocs_Funding CHECK ((Kind = 1 AND Funding BETWEEN 1 AND 5) OR (Kind = 2 AND Funding BETWEEN 2 AND 4) OR (Kind > 2 AND Funding IS NULL)),
    CONSTRAINT CK_AssetDocs_Out     CHECK ((Kind IN (4, 5, 6) AND OutCost IS NOT NULL AND OutAccumulated IS NOT NULL) OR (Kind < 4 AND OutCost IS NULL AND OutAccumulated IS NULL)),
    CONSTRAINT CK_AssetDocs_Return  CHECK ((Kind = 6 AND PurchaseReturnId IS NOT NULL) OR (Kind <> 6 AND PurchaseReturnId IS NULL));
CREATE UNIQUE INDEX UX_AssetDocs_Out ON ast.AssetDocs (AssetId) WHERE Kind IN (4, 5, 6);
CREATE INDEX IX_AssetDocs_PurchaseReturn ON ast.AssetDocs (PurchaseReturnId) WHERE PurchaseReturnId IS NOT NULL;
GO

PRINT N'خرید دارایی ثابت از رسید انبار آماده شد.';
GO
