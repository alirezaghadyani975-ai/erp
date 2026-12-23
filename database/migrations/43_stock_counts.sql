/* =====================================================================
   43 - انبارگردانی

   - inv.StockCounts: شمارش یک انبار در پایان یک روز؛ هر کالا تا سه شمارش دارد. شمارش نهایی: سوم اگر هست، وگرنه اول
     (وقتی دومی نیست یا با اولی یکی است).
   - «بستن» انبارگردانی موجودی سیستم را در همان تاریخ ثابت می‌کند و اختلاف را با دو نوع سند انبار تازه می‌زند:
     6 رسید اضافی انبارگردانی، 16 حواله کسری انبارگردانی (SourceModule = 'count' و SourceId = شناسه انبارگردانی).
   - بها در محاسبه ماهانه: کسری با میانگین همان انبار؛ اضافی با میانگین همان انبار یا فی واردشده.
     سند: معین «خالص کسری و اضافی انبار» (6407) در برابر موجودی، در همان سند بهای تمام‌شده ماه.
   - کالای شمرده‌شده: سند انباری با تاریخ تا روز شمارش دیگر تغییر نمی‌کند (اول انبارگردانی باز شود).
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE inv.StockCounts (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_StockCounts PRIMARY KEY,
    DocNo         INT           NOT NULL CONSTRAINT UQ_StockCounts_No UNIQUE,
    DocDate       DATE          NOT NULL,                    -- موجودی پایان این روز شمرده شده
    WarehouseId   INT           NOT NULL CONSTRAINT FK_StockCounts_Warehouse REFERENCES inv.Warehouses (Id),
    [Status]      TINYINT       NOT NULL,                    -- 1 در حال شمارش، 2 بسته (اختلاف ثبت شده)
    [Description] NVARCHAR(500) NULL,
    CreatedBy     INT           NOT NULL,
    CreatedAt     DATETIME2(0)  NOT NULL,
    UpdatedAt     DATETIME2(0)  NULL,
    ClosedBy      INT           NULL,
    ClosedAt      DATETIME2(0)  NULL,
    RowVer        ROWVERSION    NOT NULL,
    CONSTRAINT CK_StockCounts_Status CHECK ([Status] IN (1, 2)),
    CONSTRAINT CK_StockCounts_Closed CHECK (([Status] = 2 AND ClosedAt IS NOT NULL) OR ([Status] = 1 AND ClosedAt IS NULL))
);
CREATE INDEX IX_StockCounts_Warehouse ON inv.StockCounts (WarehouseId, DocDate);
GO

CREATE TABLE inv.StockCountLines (
    Id           BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_StockCountLines PRIMARY KEY,
    CountId      BIGINT        NOT NULL CONSTRAINT FK_StockCountLines_Count REFERENCES inv.StockCounts (Id) ON DELETE CASCADE,
    [RowNo]      INT           NOT NULL,
    ItemId       INT           NOT NULL CONSTRAINT FK_StockCountLines_Item REFERENCES inv.Items (Id),
    Count1       DECIMAL(24,6) NULL,
    Count2       DECIMAL(24,6) NULL,
    Count3       DECIMAL(24,6) NULL,
    SurplusPrice DECIMAL(24,4) NULL,                         -- فی اضافی کالایی که در انبار میانگین ندارد
    BookQuantity DECIMAL(24,6) NULL,                         -- موجودی سیستم هنگام بستن
    Note         NVARCHAR(200) NULL,
    CONSTRAINT UQ_StockCountLines_Item   UNIQUE (CountId, ItemId),
    CONSTRAINT CK_StockCountLines_Values CHECK (Count1 >= 0 AND Count2 >= 0 AND Count3 >= 0 AND SurplusPrice >= 0)
);
CREATE INDEX IX_StockCountLines_Item ON inv.StockCountLines (ItemId);
GO

-- نوع‌های سند انبار
ALTER TABLE inv.StockDocs DROP CONSTRAINT CK_StockDocs_Type;
ALTER TABLE inv.StockDocs DROP CONSTRAINT CK_StockDocs_Party;
ALTER TABLE inv.StockDocs DROP CONSTRAINT CK_StockDocs_Source;
GO
ALTER TABLE inv.StockDocs ADD
    CONSTRAINT CK_StockDocs_Type CHECK (DocType IN (1, 2, 3, 4, 5, 6, 11, 12, 13, 14, 15, 16)),
    CONSTRAINT CK_StockDocs_Party CHECK ((DocType IN (2, 3, 11, 12) AND PartyId IS NOT NULL) OR (DocType IN (1, 4, 5, 6, 13, 14, 15, 16) AND PartyId IS NULL)),
    CONSTRAINT CK_StockDocs_Source CHECK (DocType NOT IN (4, 5, 6, 14, 15, 16) OR SourceModule IS NOT NULL);
GO

-- همان کنترل ردیف‌های اسکریپت ۱۹؛ فی برای رسید اضافی انبارگردانی هم مجاز است
ALTER TRIGGER inv.trg_StockDocLines_Check ON inv.StockDocLines AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT (UPDATE(DocId) OR UPDATE(ItemId) OR UPDATE(Quantity) OR UPDATE(SourceLineId) OR UPDATE(CostFactorId)
            OR UPDATE(CostCenterId) OR UPDATE(EnteredPrice))
        RETURN;

    IF EXISTS (SELECT 1 FROM inserted i JOIN inv.Items it ON it.Id = i.ItemId WHERE it.Kind <> 1)
        THROW 50301, N'در رسید و حواله انبار فقط «کالا» می‌آید، نه خدمت.', 1;

    IF EXISTS (SELECT 1 FROM inserted i JOIN inv.StockDocs d ON d.Id = i.DocId
               WHERE (d.DocType IN (3, 12) AND i.SourceLineId IS NULL)
                  OR (d.DocType NOT IN (3, 12) AND i.SourceLineId IS NOT NULL)
                  OR (d.DocType = 13 AND i.CostFactorId IS NULL)
                  OR (d.DocType <> 13 AND (i.CostFactorId IS NOT NULL OR i.CostCenterId IS NOT NULL))
                  OR (d.DocType = 1 AND i.EnteredPrice IS NULL)
                  OR (d.DocType NOT IN (1, 2, 6) AND i.EnteredPrice IS NOT NULL))
        THROW 50302, N'ردیف با نوع سند انبار سازگار نیست (ارجاع برگشت، عامل و مرکز هزینه مصرف یا فی).', 1;

    IF EXISTS (SELECT 1 FROM inserted i
               JOIN inv.StockDocs d ON d.Id = i.DocId
               JOIN inv.StockDocLines s ON s.Id = i.SourceLineId
               JOIN inv.StockDocs sd ON sd.Id = s.DocId
               WHERE s.ItemId <> i.ItemId OR sd.PartyId <> d.PartyId OR sd.DocDate > d.DocDate
                  OR (d.DocType = 3 AND sd.DocType <> 11) OR (d.DocType = 12 AND sd.DocType <> 2))
        THROW 50303, N'ردیف برگشت با ردیف مبدأ (کالا، طرف حساب، نوع یا تاریخ) سازگار نیست.', 1;

    IF EXISTS (SELECT 1
               FROM (SELECT DISTINCT SourceLineId FROM inserted WHERE SourceLineId IS NOT NULL) x
               JOIN inv.StockDocLines s ON s.Id = x.SourceLineId
               WHERE (SELECT SUM(r.Quantity) FROM inv.StockDocLines r WHERE r.SourceLineId = x.SourceLineId) > s.Quantity)
        THROW 50304, N'مقدار برگشتی از مقدار ردیف مبدأ بیشتر است.', 1;

    IF EXISTS (
        SELECT 1
        FROM (SELECT SUM(daily.Qty) OVER (PARTITION BY daily.ItemId, daily.WarehouseId ORDER BY daily.DocDate
                                          ROWS UNBOUNDED PRECEDING) AS Balance
              FROM (SELECT l.ItemId, d.WarehouseId, d.DocDate,
                           SUM(CASE WHEN d.DocType < 10 THEN l.Quantity ELSE -l.Quantity END) AS Qty
                    FROM inv.StockDocLines l
                    JOIN inv.StockDocs d ON d.Id = l.DocId
                    JOIN (SELECT DISTINCT i.ItemId, d2.WarehouseId
                          FROM inserted i JOIN inv.StockDocs d2 ON d2.Id = i.DocId) k
                      ON k.ItemId = l.ItemId AND k.WarehouseId = d.WarehouseId
                    GROUP BY l.ItemId, d.WarehouseId, d.DocDate) daily) r
        WHERE r.Balance < 0)
        THROW 50305, N'موجودی کالا در انبار منفی می‌شود.', 1;
END;
GO

-- پشتیبان قاعده «کالای شمرده‌شده»: کنترل اصلی در StockDocService
CREATE TRIGGER inv.trg_StockDocLines_Counted ON inv.StockDocLines AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted)
       AND NOT (UPDATE(DocId) OR UPDATE(ItemId) OR UPDATE(Quantity))
        RETURN;

    IF EXISTS (SELECT 1
               FROM (SELECT DocId, ItemId FROM inserted UNION SELECT DocId, ItemId FROM deleted) x
               JOIN inv.StockDocs d ON d.Id = x.DocId
               JOIN inv.StockCounts c ON c.WarehouseId = d.WarehouseId AND c.[Status] = 2 AND c.DocDate >= d.DocDate
               JOIN inv.StockCountLines l ON l.CountId = c.Id AND l.ItemId = x.ItemId AND l.BookQuantity IS NOT NULL
               WHERE NOT (ISNULL(d.SourceModule, '') = 'count' AND d.SourceId = c.Id))
        THROW 50346, N'این کالا در انبارگردانی بسته‌شده شمرده شده است؛ سند انبار تا تاریخ شمارش تغییر نمی‌کند.', 1;
END;
GO

-- سند ماه: کسری و اضافی در برابر موجودی (معین موجودی از نوع کالا)
DECLARE @T INT = (SELECT Id FROM fin.PostingTemplates WHERE SourceDocType = 'inv_cost');
DECLARE @A INT = (SELECT Id FROM fin.Accounts WHERE [Level] = 3 AND Code = '6407');
IF @T IS NULL THROW 50347, N'الگوی سند بهای تمام‌شده پیدا نشد.', 1;
-- معین پیش‌فرض است؛ کاربر در «الگوی سندها» عوضش می‌کند
IF @A IS NULL SET @A = (SELECT TOP (1) Id FROM fin.Accounts WHERE [Level] = 3 AND IsActive = 1 AND Title LIKE N'%کسری%انبار%' ORDER BY Code);
IF @A IS NULL THROW 50348, N'معین «خالص کسری و اضافی انبار» (6407) پیدا نشد؛ اول آن را در کدینگ بسازید.', 1;
DECLARE @S INT = (SELECT MAX(SortOrder) FROM fin.PostingTemplateLines WHERE TemplateId = @T);
INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder) VALUES
    (@T, 'count_shortage', N'کسری انبارگردانی',                  1, @A,   NULL,     NULL, @S + 1),
    (@T, 'count_in',       N'افزایش موجودی (اضافی انبارگردانی)', 1, NULL, 'source', NULL, @S + 2),
    (@T, 'count_out',      N'کاهش موجودی (کسری انبارگردانی)',    2, NULL, 'source', NULL, @S + 3),
    (@T, 'count_surplus',  N'اضافی انبارگردانی',                 2, @A,   NULL,     NULL, @S + 4);
GO

PRINT N'انبارگردانی آماده شد.';
GO
