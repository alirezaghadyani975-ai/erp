/* =====================================================================
   55 - دستور تولید و برنامه‌ریزی مواد (docs/work-orders-design.md)

   - prd.WorkOrders: دستور تولید یک محصول یا نیم‌ساخته با فرمول، مقدار و موعد. نه سند انبار دارد نه سند حسابداری؛ اختیاری است و گزارش تولید
     بی دستور هم مثل قبل ثبت می‌شود. تولیدشده‌اش جمع گزارش‌های تولید وصل به آن است (ProductionReports.WorkOrderId).
   - prd.vWorkOrderNeeds: مواد لازم برای مانده هر دستور از روی فرمول فعلی‌اش (ذخیره نمی‌شود).
   - inv.Items: مدت تأمین (روز کاری)، کمترین مقدار و مضرب سفارش یا تولید برای برنامه‌ریزی.
   - prd.CenterCapacities: ظرفیت روزانه مراکز تولیدی برای گزارش بار مراکز.
   - پیشنهاد خرید (inv.vItemSupply): نیاز دستورهای تولید هم در «تعهد» می‌آید.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

ALTER TABLE inv.Items ADD
    LeadTimeDays     INT           NULL,      -- روز کاری از سفارش یا شروع تولید تا رسیدن
    MinOrderQuantity DECIMAL(24,6) NULL,
    OrderMultiple    DECIMAL(24,6) NULL;
GO
ALTER TABLE inv.Items ADD CONSTRAINT CK_Items_Planning CHECK (LeadTimeDays BETWEEN 0 AND 730 AND MinOrderQuantity > 0 AND OrderMultiple > 0);
GO

CREATE TABLE prd.WorkOrders (
    Id                BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_WorkOrders PRIMARY KEY,
    DocNo             INT           NOT NULL CONSTRAINT UQ_WorkOrders_No UNIQUE,
    DocDate           DATE          NOT NULL,
    BomId             INT           NOT NULL CONSTRAINT FK_WorkOrders_Bom REFERENCES prd.Boms (Id),
    ProductId         INT           NOT NULL CONSTRAINT FK_WorkOrders_Product REFERENCES inv.Items (Id),
    Quantity          DECIMAL(18,6) NOT NULL,
    StartDate         DATE          NULL,                 -- شروع برنامه‌ای؛ مواد تا این روز لازم است
    DueDate           DATE          NOT NULL,
    OutputWarehouseId INT           NOT NULL CONSTRAINT FK_WorkOrders_Wh REFERENCES inv.Warehouses (Id),
    SalesOrderLineId  BIGINT        NULL CONSTRAINT FK_WorkOrders_SalesLine REFERENCES sls.OrderLines (Id) ON DELETE SET NULL,
    [Status]          TINYINT       NOT NULL CONSTRAINT CK_WorkOrders_Status CHECK ([Status] IN (1, 2, 3)),   -- 1 برنامه، 2 آزاد برای تولید، 3 بسته
    ReleasedAt        DATETIME2(0)  NULL,
    CloseReason       NVARCHAR(300) NULL,
    [Description]     NVARCHAR(500) NULL,
    CreatedBy         INT           NOT NULL,
    CreatedAt         DATETIME2(0)  NOT NULL,
    UpdatedAt         DATETIME2(0)  NULL,
    CONSTRAINT CK_WorkOrders_Qty CHECK (Quantity > 0),
    CONSTRAINT CK_WorkOrders_Dates CHECK (StartDate IS NULL OR StartDate <= DueDate),
    CONSTRAINT CK_WorkOrders_Released CHECK ([Status] <> 2 OR ReleasedAt IS NOT NULL)
);
CREATE INDEX IX_WorkOrders_Due ON prd.WorkOrders ([Status], DueDate);
CREATE INDEX IX_WorkOrders_Product ON prd.WorkOrders (ProductId);
CREATE INDEX IX_WorkOrders_SalesLine ON prd.WorkOrders (SalesOrderLineId) WHERE SalesOrderLineId IS NOT NULL;
GO

ALTER TABLE prd.ProductionReports ADD WorkOrderId BIGINT NULL CONSTRAINT FK_ProductionReports_WorkOrder REFERENCES prd.WorkOrders (Id);
GO
CREATE INDEX IX_ProductionReports_WorkOrder ON prd.ProductionReports (WorkOrderId) WHERE WorkOrderId IS NOT NULL;
GO

CREATE TRIGGER prd.trg_ProductionReports_WorkOrder ON prd.ProductionReports AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted r JOIN prd.WorkOrders w ON w.Id = r.WorkOrderId WHERE w.ProductId <> r.ProductId)
        THROW 50550, N'محصول گزارش تولید با محصول دستور تولید یکی نیست.', 1;
END;
GO

CREATE TABLE prd.CenterCapacities (
    CostCenterId       INT           NOT NULL CONSTRAINT PK_CenterCapacities PRIMARY KEY CONSTRAINT FK_CenterCapacities_Center REFERENCES cost.CostCenters (Id),
    ManHoursPerDay     DECIMAL(10,2) NULL,
    MachineHoursPerDay DECIMAL(10,2) NULL,
    CONSTRAINT CK_CenterCapacities CHECK (ManHoursPerDay > 0 AND MachineHoursPerDay > 0)
);
GO

CREATE VIEW prd.vWorkOrderProgress AS
SELECT x.OrderId, x.DocNo, x.DocDate, x.BomId, x.ItemId, x.WarehouseId, x.[Status], x.StartDate, x.DueDate, x.SalesOrderLineId, x.Quantity, x.Done,
       CASE WHEN x.[Status] <> 3 AND x.Quantity > x.Done THEN x.Quantity - x.Done ELSE 0 END AS Remaining
FROM (SELECT w.Id AS OrderId, w.DocNo, w.DocDate, w.BomId, w.ProductId AS ItemId, w.OutputWarehouseId AS WarehouseId, w.[Status], w.StartDate, w.DueDate, w.SalesOrderLineId, w.Quantity,
             ISNULL((SELECT SUM(r.Quantity) FROM prd.ProductionReports r WHERE r.WorkOrderId = w.Id), 0) AS Done
      FROM prd.WorkOrders w) x;
GO

CREATE VIEW prd.vWorkOrderNeeds AS
SELECT p.OrderId, p.DocNo, m.Id AS BomMaterialId, m.ItemId, ISNULL(m.WarehouseId, b.IssueWarehouseId) AS WarehouseId, ISNULL(p.StartDate, p.DueDate) AS NeedDate,
       CAST(ROUND(p.Remaining * m.Quantity / b.BaseQuantity * (1 + m.LossPercent / 100), 6) AS DECIMAL(24,6)) AS Quantity
FROM prd.vWorkOrderProgress p JOIN prd.Boms b ON b.Id = p.BomId JOIN prd.BomMaterials m ON m.BomId = b.Id
WHERE p.Remaining > 0;
GO

ALTER VIEW inv.vItemSupply AS
SELECT i.Id AS ItemId,
       ISNULL((SELECT SUM(CASE WHEN d.DocType < 10 THEN l.Quantity ELSE -l.Quantity END) FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId WHERE l.ItemId = i.Id), 0)
         - CASE WHEN i.LotTracking = 0 THEN 0 ELSE ISNULL((SELECT SUM(m.Quantity) FROM inv.vLotMoves m WHERE m.ItemId = i.Id AND (m.[Status] = 3 OR m.ExpiryDate < CAST(GETDATE() AS DATE))), 0) END AS OnHand,
       ISNULL((SELECT SUM(p.Remaining) FROM sls.vOrderProgress p WHERE p.ItemId = i.Id), 0)                       -- همه سفارش‌های باز فروش، رزرو یا نه
         + ISNULL((SELECT SUM(n.Quantity) FROM prd.vWorkOrderNeeds n WHERE n.ItemId = i.Id), 0) AS Demand,        -- و مواد دستورهای تولید باز
       ISNULL((SELECT SUM(p.Remaining) FROM pur.vOrderProgress p WHERE p.ItemId = i.Id), 0) AS OnOrder,
       ISNULL((SELECT SUM(p.Remaining) FROM pur.vRequestProgress p WHERE p.ItemId = i.Id), 0) AS Requested,
       ISNULL(i.MinStock, 0) AS MinStock
FROM inv.Items i WHERE i.Kind = 1;
GO

PRINT N'دستور تولید و برنامه‌ریزی مواد آماده شد.';
GO
