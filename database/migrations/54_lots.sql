/* =====================================================================
   54 - سری ساخت و تاریخ انقضا

   - inv.Items.LotTracking: 0 ندارد، 1 سری ساخت، 2 سری ساخت با تاریخ انقضا. عمر مفید (روز) تاریخ انقضا را از تاریخ تولید پیشنهاد می‌دهد؛
     LotQuarantine: سری تازه رسید خرید و رسید تولید در قرنطینه می‌ماند تا آزاد شود.
   - inv.Lots: سری هر کالا با تاریخ تولید، انقضا و وضعیت (1 آزاد، 2 قرنطینه، 3 مسدود). IsLegacy: موجودی پیش از روشن شدن رهگیری.
   - inv.StockLineLots: سهم هر سری از یک ردیف سند انبار؛ جمعش همان مقدار ردیف است (سرویس). بها و سند حسابداری به سری ربط ندارد
     و همان میانگین کالا × انبار است.
   - مانده هیچ سری در هیچ انبار و هیچ تاریخی منفی نمی‌شود.
   - inv.StockCountLines.LotId: کالای سری‌دار در انبارگردانی سری به سری شمرده می‌شود.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

ALTER TABLE inv.Items ADD
    LotTracking   TINYINT NOT NULL CONSTRAINT DF_Items_LotTracking DEFAULT (0),
    ShelfLifeDays INT     NULL,                                               -- عمر مفید؛ انقضای پیشنهادی = تولید + همین
    ExpiryAlertDays INT   NULL,                                               -- چند روز مانده به انقضا یادآوری شود (خالی = 30)
    LotQuarantine BIT     NOT NULL CONSTRAINT DF_Items_LotQuarantine DEFAULT (0);
GO
ALTER TABLE inv.Items ADD
    CONSTRAINT CK_Items_LotTracking CHECK (LotTracking IN (0, 1, 2) AND (LotTracking = 0 OR (Kind = 1 AND CategoryId NOT IN (4, 7)))),   -- ضایعات و دارایی ثابت سری ندارند
    CONSTRAINT CK_Items_LotDays CHECK (ShelfLifeDays BETWEEN 1 AND 36500 AND ExpiryAlertDays BETWEEN 1 AND 3650);
GO

CREATE TABLE inv.Lots (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Lots PRIMARY KEY,
    ItemId         INT           NOT NULL CONSTRAINT FK_Lots_Item REFERENCES inv.Items (Id),
    LotNo          NVARCHAR(50)  NOT NULL,
    ProductionDate DATE          NULL,
    ExpiryDate     DATE          NULL,
    [Status]       TINYINT       NOT NULL CONSTRAINT CK_Lots_Status CHECK ([Status] IN (1, 2, 3)),
    IsLegacy       BIT           NOT NULL CONSTRAINT DF_Lots_Legacy DEFAULT (0),
    Note           NVARCHAR(200) NULL,
    CreatedBy      INT           NOT NULL,
    CreatedAt      DATETIME2(0)  NOT NULL,
    CONSTRAINT UQ_Lots_No UNIQUE (ItemId, LotNo),
    CONSTRAINT CK_Lots_Dates CHECK (ExpiryDate >= ProductionDate)
);
CREATE INDEX IX_Lots_Expiry ON inv.Lots (ExpiryDate) WHERE ExpiryDate IS NOT NULL;
GO

CREATE TABLE inv.StockLineLots (
    LineId   BIGINT        NOT NULL CONSTRAINT FK_StockLineLots_Line REFERENCES inv.StockDocLines (Id) ON DELETE CASCADE,
    LotId    INT           NOT NULL CONSTRAINT FK_StockLineLots_Lot REFERENCES inv.Lots (Id),
    Quantity DECIMAL(24,6) NOT NULL CONSTRAINT CK_StockLineLots_Qty CHECK (Quantity > 0),
    CONSTRAINT PK_StockLineLots PRIMARY KEY (LineId, LotId)
);
CREATE INDEX IX_StockLineLots_Lot ON inv.StockLineLots (LotId) INCLUDE (Quantity);
GO

-- پشتیبان قاعده‌های سری: کنترل اصلی در StockLots
CREATE TRIGGER inv.trg_StockLineLots_Check ON inv.StockLineLots AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted i JOIN inv.StockDocLines l ON l.Id = i.LineId JOIN inv.Lots o ON o.Id = i.LotId WHERE o.ItemId <> l.ItemId)
        THROW 50540, N'سری ساخت مال کالای این ردیف نیست.', 1;

    IF EXISTS (SELECT 1 FROM (SELECT DISTINCT LineId FROM inserted) x JOIN inv.StockDocLines l ON l.Id = x.LineId
               WHERE (SELECT SUM(k.Quantity) FROM inv.StockLineLots k WHERE k.LineId = x.LineId) > l.Quantity)
        THROW 50541, N'جمع مقدار سری‌ها از مقدار ردیف سند انبار بیشتر است.', 1;

    IF EXISTS (
        SELECT 1
        FROM (SELECT SUM(daily.Qty) OVER (PARTITION BY daily.LotId, daily.WarehouseId ORDER BY daily.DocDate ROWS UNBOUNDED PRECEDING) AS Balance
              FROM (SELECT k.LotId, d.WarehouseId, d.DocDate, SUM(CASE WHEN d.DocType < 10 THEN k.Quantity ELSE -k.Quantity END) AS Qty
                    FROM inv.StockLineLots k
                    JOIN inv.StockDocLines l ON l.Id = k.LineId
                    JOIN inv.StockDocs d ON d.Id = l.DocId
                    JOIN (SELECT DISTINCT i.LotId, d2.WarehouseId FROM inserted i JOIN inv.StockDocLines l2 ON l2.Id = i.LineId JOIN inv.StockDocs d2 ON d2.Id = l2.DocId) x
                      ON x.LotId = k.LotId AND x.WarehouseId = d.WarehouseId
                    GROUP BY k.LotId, d.WarehouseId, d.DocDate) daily) r
        WHERE r.Balance < 0)
        THROW 50542, N'موجودی یکی از سری‌های ساخت در انبار منفی می‌شود.', 1;
END;
GO

-- انبارگردانی: یک ردیف برای هر سری
ALTER TABLE inv.StockCountLines ADD LotId INT NULL CONSTRAINT FK_StockCountLines_Lot REFERENCES inv.Lots (Id);
GO
ALTER TABLE inv.StockCountLines DROP CONSTRAINT UQ_StockCountLines_Item;
ALTER TABLE inv.StockCountLines ADD CONSTRAINT UQ_StockCountLines_Item UNIQUE (CountId, ItemId, LotId);
GO

-- گردش سری‌ها
CREATE VIEW inv.vLotMoves AS
SELECT k.LineId, k.LotId, o.ItemId, o.LotNo, o.ExpiryDate, o.[Status], d.Id AS DocId, d.DocType, d.DocNo, d.DocDate, d.WarehouseId, d.PartyId, d.SourceModule, d.SourceId,
       CASE WHEN d.DocType < 10 THEN k.Quantity ELSE -k.Quantity END AS Quantity
FROM inv.StockLineLots k
JOIN inv.StockDocLines l ON l.Id = k.LineId
JOIN inv.StockDocs d ON d.Id = l.DocId
JOIN inv.Lots o ON o.Id = k.LotId;
GO

-- پیشنهاد خرید: موجودی منقضی و مسدود به کار سفارش‌ها نمی‌آید (قرنطینه معمولاً آزاد می‌شود و می‌ماند)
ALTER VIEW inv.vItemSupply AS
SELECT i.Id AS ItemId,
       ISNULL((SELECT SUM(CASE WHEN d.DocType < 10 THEN l.Quantity ELSE -l.Quantity END) FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId WHERE l.ItemId = i.Id), 0)
         - CASE WHEN i.LotTracking = 0 THEN 0 ELSE ISNULL((SELECT SUM(m.Quantity) FROM inv.vLotMoves m WHERE m.ItemId = i.Id AND (m.[Status] = 3 OR m.ExpiryDate < CAST(GETDATE() AS DATE))), 0) END AS OnHand,
       ISNULL((SELECT SUM(p.Remaining) FROM sls.vOrderProgress p WHERE p.ItemId = i.Id), 0) AS Demand,           -- همه سفارش‌های باز فروش، رزرو یا نه
       ISNULL((SELECT SUM(p.Remaining) FROM pur.vOrderProgress p WHERE p.ItemId = i.Id), 0) AS OnOrder,
       ISNULL((SELECT SUM(p.Remaining) FROM pur.vRequestProgress p WHERE p.ItemId = i.Id), 0) AS Requested,
       ISNULL(i.MinStock, 0) AS MinStock
FROM inv.Items i WHERE i.Kind = 1;
GO

PRINT N'سری ساخت و تاریخ انقضا آماده شد.';
GO
