/* =====================================================================
   52 - سفارش فروش و خرید، رزرو موجودی و واحد فرعی کالا (طرح docs/orders-design.md)

   - inv.ItemPacks: واحدهای فرعی هر کالا (کارتن = ۱۲ عدد). مقدار همه فرم‌ها همیشه به واحد اصلی است؛ PackUnitId و PackQuantity فقط یادشان
     می‌ماند که کاربر چه نوشته است (نمایش و چاپ).
   - sls.Orders: سفارش فروش؛ با Reserve، مانده تحویل‌نشده در انبار سفارش رزرو است. سند حسابداری ندارد.
   - pur.Requests ← pur.Inquiries ← pur.Orders: درخواست خرید، استعلام قیمت و سفارش خرید. هیچ‌کدام سند حسابداری ندارند.
   - تحویل و رسید: ردیف حواله فروش و رسید خرید به ردیف سفارش وصل می‌شود (SalesOrderLineId، PurchaseOrderLineId)؛ مانده سفارش از همین حساب می‌شود.
   - ویوهای vOrderProgress و vRequestProgress مانده هر ردیف، و inv.vItemSupply موجودی، رزرو و در راه هر کالا را می‌دهند.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

/* ---------------------------------------------------------------------
   ۱) واحد فرعی
   --------------------------------------------------------------------- */
CREATE TABLE inv.ItemPacks (
    Id     INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ItemPacks PRIMARY KEY,
    ItemId INT           NOT NULL CONSTRAINT FK_ItemPacks_Item REFERENCES inv.Items (Id) ON DELETE CASCADE,
    UnitId SMALLINT      NOT NULL CONSTRAINT FK_ItemPacks_Unit REFERENCES base.Units (Id),
    Factor DECIMAL(24,6) NOT NULL,                          -- هر واحد فرعی چند واحد اصلی است
    CONSTRAINT UQ_ItemPacks UNIQUE (ItemId, UnitId),
    CONSTRAINT CK_ItemPacks_Factor CHECK (Factor > 0)
);
GO

-- واحدهای رایج بسته‌بندی؛ بقیه از صفحه «واحدهای سنجش»
INSERT base.Units (Title) SELECT t.Title FROM (VALUES (N'کارتن'), (N'بسته'), (N'جعبه'), (N'کیسه'), (N'رول'), (N'شاخه'), (N'جفت'), (N'دستگاه')) t(Title)
WHERE NOT EXISTS (SELECT 1 FROM base.Units u WHERE u.Title = t.Title);
GO

ALTER TABLE sls.QuoteLines ADD
    PackUnitId   SMALLINT      NULL CONSTRAINT FK_QuoteLines_Pack REFERENCES base.Units (Id),
    PackQuantity DECIMAL(24,6) NULL;
GO
ALTER TABLE sls.QuoteLines ADD CONSTRAINT CK_QuoteLines_Pack CHECK ((PackUnitId IS NULL AND PackQuantity IS NULL) OR (PackUnitId IS NOT NULL AND PackQuantity > 0));
GO

/* ---------------------------------------------------------------------
   ۲) سفارش فروش
   --------------------------------------------------------------------- */
CREATE TABLE sls.Orders (
    Id             BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SalesOrders PRIMARY KEY,
    DocNo          INT           NOT NULL CONSTRAINT UQ_SalesOrders_No UNIQUE,
    DocDate        DATE          NOT NULL,
    CustomerId     INT           NOT NULL CONSTRAINT FK_SalesOrders_Customer REFERENCES base.Persons (Id),
    WarehouseId    INT           NULL CONSTRAINT FK_SalesOrders_Warehouse REFERENCES inv.Warehouses (Id),   -- خالی فقط برای سفارش بی‌کالا
    DeliveryDate   DATE          NULL,
    QuoteId        BIGINT        NULL CONSTRAINT FK_SalesOrders_Quote REFERENCES sls.Quotes (Id),
    CustomerRef    NVARCHAR(50)  NULL,                                              -- شماره سفارش خود مشتری
    Reserve        BIT           NOT NULL CONSTRAINT DF_SalesOrders_Reserve DEFAULT (1),
    [Status]       TINYINT       NOT NULL CONSTRAINT DF_SalesOrders_Status DEFAULT (1),   -- 1 باز، 2 بسته (باقی تحویل نمی‌شود)
    GrossAmount    DECIMAL(24,4) NOT NULL,
    DiscountAmount DECIMAL(24,4) NOT NULL,
    VatAmount      DECIMAL(24,4) NOT NULL,
    [Description]  NVARCHAR(500) NULL,
    Terms          NVARCHAR(1000) NULL,
    CloseReason    NVARCHAR(300) NULL,
    CreatedBy      INT           NOT NULL,
    CreatedAt      DATETIME2(0)  NOT NULL,
    UpdatedAt      DATETIME2(0)  NULL,
    CONSTRAINT CK_SalesOrders_Status  CHECK ([Status] IN (1, 2)),
    CONSTRAINT CK_SalesOrders_Dates   CHECK (DeliveryDate IS NULL OR DeliveryDate >= DocDate),
    CONSTRAINT CK_SalesOrders_Amounts CHECK (GrossAmount >= 0 AND DiscountAmount >= 0 AND VatAmount >= 0)
);
CREATE INDEX IX_SalesOrders_Date ON sls.Orders (DocDate);
CREATE INDEX IX_SalesOrders_Customer ON sls.Orders (CustomerId, DocDate);
CREATE INDEX IX_SalesOrders_Quote ON sls.Orders (QuoteId) WHERE QuoteId IS NOT NULL;
GO

CREATE TABLE sls.OrderLines (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SalesOrderLines PRIMARY KEY,
    OrderId       BIGINT        NOT NULL CONSTRAINT FK_SalesOrderLines_Order REFERENCES sls.Orders (Id) ON DELETE CASCADE,
    RowNo         SMALLINT      NOT NULL,
    ItemId        INT           NOT NULL CONSTRAINT FK_SalesOrderLines_Item REFERENCES inv.Items (Id),
    Quantity      DECIMAL(24,6) NOT NULL,
    PackUnitId    SMALLINT      NULL CONSTRAINT FK_SalesOrderLines_Pack REFERENCES base.Units (Id),
    PackQuantity  DECIMAL(24,6) NULL,
    UnitPrice     DECIMAL(24,4) NOT NULL,
    Discount      DECIMAL(24,4) NOT NULL,
    Amount        DECIMAL(24,4) NOT NULL,                  -- پس از تخفیف
    VatAmount     DECIMAL(24,4) NOT NULL,
    [Description] NVARCHAR(500) NULL,
    CONSTRAINT CK_SalesOrderLines_Values CHECK (Quantity > 0 AND UnitPrice >= 0 AND Discount >= 0 AND Amount >= 0 AND VatAmount >= 0),
    CONSTRAINT CK_SalesOrderLines_Pack CHECK ((PackUnitId IS NULL AND PackQuantity IS NULL) OR (PackUnitId IS NOT NULL AND PackQuantity > 0))
);
CREATE INDEX IX_SalesOrderLines_Order ON sls.OrderLines (OrderId, RowNo);
CREATE INDEX IX_SalesOrderLines_Item ON sls.OrderLines (ItemId);
GO

-- خدمت حواله ندارد؛ ردیف فاکتورش مستقیم به ردیف سفارش وصل می‌شود
ALTER TABLE sls.SalesInvoiceLines ADD OrderLineId BIGINT NULL CONSTRAINT FK_SalesInvoiceLines_Order REFERENCES sls.OrderLines (Id);
GO
CREATE INDEX IX_SalesInvoiceLines_Order ON sls.SalesInvoiceLines (OrderLineId) INCLUDE (Quantity) WHERE OrderLineId IS NOT NULL;
GO

/* ---------------------------------------------------------------------
   ۳) درخواست خرید، استعلام و سفارش خرید
   --------------------------------------------------------------------- */
CREATE TABLE pur.Requests (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PurchaseRequests PRIMARY KEY,
    DocNo         INT           NOT NULL CONSTRAINT UQ_PurchaseRequests_No UNIQUE,
    DocDate       DATE          NOT NULL,
    RequesterId   INT           NULL CONSTRAINT FK_PurchaseRequests_Employee REFERENCES hr.Employees (Id),
    CenterId      INT           NULL CONSTRAINT FK_PurchaseRequests_Center REFERENCES cost.CostCenters (Id),
    NeededBy      DATE          NULL,
    [Status]      TINYINT       NOT NULL CONSTRAINT DF_PurchaseRequests_Status DEFAULT (1),   -- 1 باز، 2 بسته
    [Description] NVARCHAR(500) NULL,
    CloseReason   NVARCHAR(300) NULL,
    CreatedBy     INT           NOT NULL,
    CreatedAt     DATETIME2(0)  NOT NULL,
    UpdatedAt     DATETIME2(0)  NULL,
    CONSTRAINT CK_PurchaseRequests_Status CHECK ([Status] IN (1, 2)),
    CONSTRAINT CK_PurchaseRequests_Dates CHECK (NeededBy IS NULL OR NeededBy >= DocDate)
);
CREATE INDEX IX_PurchaseRequests_Date ON pur.Requests (DocDate);
GO

CREATE TABLE pur.RequestLines (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PurchaseRequestLines PRIMARY KEY,
    RequestId     BIGINT        NOT NULL CONSTRAINT FK_PurchaseRequestLines_Request REFERENCES pur.Requests (Id) ON DELETE CASCADE,
    RowNo         SMALLINT      NOT NULL,
    ItemId        INT           NOT NULL CONSTRAINT FK_PurchaseRequestLines_Item REFERENCES inv.Items (Id),
    Quantity      DECIMAL(24,6) NOT NULL CONSTRAINT CK_PurchaseRequestLines_Quantity CHECK (Quantity > 0),
    PackUnitId    SMALLINT      NULL CONSTRAINT FK_PurchaseRequestLines_Pack REFERENCES base.Units (Id),
    PackQuantity  DECIMAL(24,6) NULL,
    [Description] NVARCHAR(500) NULL,
    CONSTRAINT CK_PurchaseRequestLines_Pack CHECK ((PackUnitId IS NULL AND PackQuantity IS NULL) OR (PackUnitId IS NOT NULL AND PackQuantity > 0))
);
CREATE INDEX IX_PurchaseRequestLines_Request ON pur.RequestLines (RequestId, RowNo);
CREATE INDEX IX_PurchaseRequestLines_Item ON pur.RequestLines (ItemId);
GO

CREATE TABLE pur.Inquiries (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Inquiries PRIMARY KEY,
    DocNo         INT           NOT NULL CONSTRAINT UQ_Inquiries_No UNIQUE,
    DocDate       DATE          NOT NULL,
    Deadline      DATE          NULL,                                               -- مهلت جواب فروشنده‌ها
    [Description] NVARCHAR(500) NULL,
    CreatedBy     INT           NOT NULL,
    CreatedAt     DATETIME2(0)  NOT NULL,
    UpdatedAt     DATETIME2(0)  NULL,
    CONSTRAINT CK_Inquiries_Dates CHECK (Deadline IS NULL OR Deadline >= DocDate)
);
CREATE INDEX IX_Inquiries_Date ON pur.Inquiries (DocDate);
GO

CREATE TABLE pur.InquiryOffers (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_InquiryOffers PRIMARY KEY,
    InquiryId     BIGINT        NOT NULL CONSTRAINT FK_InquiryOffers_Inquiry REFERENCES pur.Inquiries (Id) ON DELETE CASCADE,
    SupplierId    INT           NOT NULL CONSTRAINT FK_InquiryOffers_Supplier REFERENCES base.Persons (Id),
    DeliveryDays  SMALLINT      NULL CONSTRAINT CK_InquiryOffers_Days CHECK (DeliveryDays BETWEEN 0 AND 1000),
    PaymentTerms  NVARCHAR(200) NULL,
    [Description] NVARCHAR(500) NULL,
    CONSTRAINT UQ_InquiryOffers UNIQUE (InquiryId, SupplierId)
);
GO

CREATE TABLE pur.InquiryLines (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_InquiryLines PRIMARY KEY,
    InquiryId     BIGINT        NOT NULL CONSTRAINT FK_InquiryLines_Inquiry REFERENCES pur.Inquiries (Id) ON DELETE CASCADE,
    RowNo         SMALLINT      NOT NULL,
    ItemId        INT           NOT NULL CONSTRAINT FK_InquiryLines_Item REFERENCES inv.Items (Id),
    Quantity      DECIMAL(24,6) NOT NULL CONSTRAINT CK_InquiryLines_Quantity CHECK (Quantity > 0),
    RequestLineId BIGINT        NULL CONSTRAINT FK_InquiryLines_Request REFERENCES pur.RequestLines (Id),
    WinnerId      INT           NULL CONSTRAINT FK_InquiryLines_Winner REFERENCES base.Persons (Id),   -- فروشنده انتخاب‌شده
    [Description] NVARCHAR(500) NULL
);
CREATE INDEX IX_InquiryLines_Inquiry ON pur.InquiryLines (InquiryId, RowNo);
CREATE INDEX IX_InquiryLines_Request ON pur.InquiryLines (RequestLineId) WHERE RequestLineId IS NOT NULL;
GO

CREATE TABLE pur.InquiryPrices (
    Id        BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_InquiryPrices PRIMARY KEY,
    OfferId   BIGINT        NOT NULL CONSTRAINT FK_InquiryPrices_Offer REFERENCES pur.InquiryOffers (Id) ON DELETE CASCADE,
    LineRowNo SMALLINT      NOT NULL,                       -- ردیف استعلام
    UnitPrice DECIMAL(24,4) NOT NULL CONSTRAINT CK_InquiryPrices_Price CHECK (UnitPrice > 0),
    CONSTRAINT UQ_InquiryPrices UNIQUE (OfferId, LineRowNo)
);
GO

CREATE TABLE pur.Orders (
    Id             BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PurchaseOrders PRIMARY KEY,
    DocNo          INT           NOT NULL CONSTRAINT UQ_PurchaseOrders_No UNIQUE,
    DocDate        DATE          NOT NULL,
    SupplierId     INT           NOT NULL CONSTRAINT FK_PurchaseOrders_Supplier REFERENCES base.Persons (Id),
    WarehouseId    INT           NOT NULL CONSTRAINT FK_PurchaseOrders_Warehouse REFERENCES inv.Warehouses (Id),
    DeliveryDate   DATE          NULL,
    InquiryId      BIGINT        NULL CONSTRAINT FK_PurchaseOrders_Inquiry REFERENCES pur.Inquiries (Id),
    SupplierRef    NVARCHAR(50)  NULL,                                              -- شماره پیش‌فاکتور فروشنده
    [Status]       TINYINT       NOT NULL CONSTRAINT DF_PurchaseOrders_Status DEFAULT (1),
    GrossAmount    DECIMAL(24,4) NOT NULL,
    DiscountAmount DECIMAL(24,4) NOT NULL,
    VatAmount      DECIMAL(24,4) NOT NULL,
    [Description]  NVARCHAR(500) NULL,
    Terms          NVARCHAR(1000) NULL,
    CloseReason    NVARCHAR(300) NULL,
    CreatedBy      INT           NOT NULL,
    CreatedAt      DATETIME2(0)  NOT NULL,
    UpdatedAt      DATETIME2(0)  NULL,
    CONSTRAINT CK_PurchaseOrders_Status  CHECK ([Status] IN (1, 2)),
    CONSTRAINT CK_PurchaseOrders_Dates   CHECK (DeliveryDate IS NULL OR DeliveryDate >= DocDate),
    CONSTRAINT CK_PurchaseOrders_Amounts CHECK (GrossAmount >= 0 AND DiscountAmount >= 0 AND VatAmount >= 0)
);
CREATE INDEX IX_PurchaseOrders_Date ON pur.Orders (DocDate);
CREATE INDEX IX_PurchaseOrders_Supplier ON pur.Orders (SupplierId, DocDate);
CREATE INDEX IX_PurchaseOrders_Inquiry ON pur.Orders (InquiryId) WHERE InquiryId IS NOT NULL;
GO

CREATE TABLE pur.OrderLines (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_PurchaseOrderLines PRIMARY KEY,
    OrderId       BIGINT        NOT NULL CONSTRAINT FK_PurchaseOrderLines_Order REFERENCES pur.Orders (Id) ON DELETE CASCADE,
    RowNo         SMALLINT      NOT NULL,
    ItemId        INT           NOT NULL CONSTRAINT FK_PurchaseOrderLines_Item REFERENCES inv.Items (Id),
    Quantity      DECIMAL(24,6) NOT NULL,
    PackUnitId    SMALLINT      NULL CONSTRAINT FK_PurchaseOrderLines_Pack REFERENCES base.Units (Id),
    PackQuantity  DECIMAL(24,6) NULL,
    UnitPrice     DECIMAL(24,4) NOT NULL,
    Discount      DECIMAL(24,4) NOT NULL,
    Amount        DECIMAL(24,4) NOT NULL,
    VatAmount     DECIMAL(24,4) NOT NULL,
    RequestLineId BIGINT        NULL CONSTRAINT FK_PurchaseOrderLines_Request REFERENCES pur.RequestLines (Id),
    [Description] NVARCHAR(500) NULL,
    CONSTRAINT CK_PurchaseOrderLines_Values CHECK (Quantity > 0 AND UnitPrice >= 0 AND Discount >= 0 AND Amount >= 0 AND VatAmount >= 0),
    CONSTRAINT CK_PurchaseOrderLines_Pack CHECK ((PackUnitId IS NULL AND PackQuantity IS NULL) OR (PackUnitId IS NOT NULL AND PackQuantity > 0))
);
CREATE INDEX IX_PurchaseOrderLines_Order ON pur.OrderLines (OrderId, RowNo);
CREATE INDEX IX_PurchaseOrderLines_Item ON pur.OrderLines (ItemId);
CREATE INDEX IX_PurchaseOrderLines_Request ON pur.OrderLines (RequestLineId) WHERE RequestLineId IS NOT NULL;
GO

/* ---------------------------------------------------------------------
   ۴) اتصال سند انبار به سفارش
   --------------------------------------------------------------------- */
ALTER TABLE inv.StockDocLines ADD
    PackUnitId          SMALLINT      NULL CONSTRAINT FK_StockDocLines_Pack REFERENCES base.Units (Id),
    PackQuantity        DECIMAL(24,6) NULL,
    SalesOrderLineId    BIGINT        NULL CONSTRAINT FK_StockDocLines_SalesOrder REFERENCES sls.OrderLines (Id),
    PurchaseOrderLineId BIGINT        NULL CONSTRAINT FK_StockDocLines_PurchaseOrder REFERENCES pur.OrderLines (Id);
GO
ALTER TABLE inv.StockDocLines ADD CONSTRAINT CK_StockDocLines_Pack CHECK ((PackUnitId IS NULL AND PackQuantity IS NULL) OR (PackUnitId IS NOT NULL AND PackQuantity > 0));
ALTER TABLE inv.StockDocLines ADD CONSTRAINT CK_StockDocLines_Order CHECK (SalesOrderLineId IS NULL OR PurchaseOrderLineId IS NULL);
CREATE INDEX IX_StockDocLines_SalesOrder ON inv.StockDocLines (SalesOrderLineId) INCLUDE (Quantity) WHERE SalesOrderLineId IS NOT NULL;
CREATE INDEX IX_StockDocLines_PurchaseOrder ON inv.StockDocLines (PurchaseOrderLineId) INCLUDE (Quantity) WHERE PurchaseOrderLineId IS NOT NULL;
GO

CREATE TRIGGER inv.trg_StockDocLines_Order ON inv.StockDocLines AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM inserted WHERE SalesOrderLineId IS NOT NULL OR PurchaseOrderLineId IS NOT NULL) RETURN;
    IF EXISTS (SELECT 1 FROM inserted i JOIN inv.StockDocs d ON d.Id = i.DocId JOIN sls.OrderLines l ON l.Id = i.SalesOrderLineId JOIN sls.Orders o ON o.Id = l.OrderId
               WHERE d.DocType <> 11 OR l.ItemId <> i.ItemId OR o.CustomerId <> ISNULL(d.PartyId, 0))
        THROW 50520, N'ردیف حواله فروش باید همان کالا و مشتری سفارش فروش باشد.', 1;
    IF EXISTS (SELECT 1 FROM inserted i JOIN inv.StockDocs d ON d.Id = i.DocId JOIN pur.OrderLines l ON l.Id = i.PurchaseOrderLineId JOIN pur.Orders o ON o.Id = l.OrderId
               WHERE d.DocType <> 2 OR l.ItemId <> i.ItemId OR o.SupplierId <> ISNULL(d.PartyId, 0))
        THROW 50521, N'ردیف رسید خرید باید همان کالا و فروشنده سفارش خرید باشد.', 1;
END;
GO

/* ---------------------------------------------------------------------
   ۵) مانده سفارش‌ها و وضعیت تأمین کالا
   --------------------------------------------------------------------- */
CREATE VIEW sls.vOrderProgress AS
SELECT x.LineId, x.OrderId, x.DocNo, x.DocDate, x.PartyId, x.WarehouseId, x.[Status], x.Reserve, x.DeliveryDate, x.RowNo, x.ItemId, x.IsGoods, x.Quantity, x.Done,
       CASE WHEN x.[Status] = 1 AND x.Quantity > x.Done THEN x.Quantity - x.Done ELSE 0 END AS Remaining, x.UnitPrice, x.Discount
FROM (SELECT l.Id AS LineId, o.Id AS OrderId, o.DocNo, o.DocDate, o.CustomerId AS PartyId, o.WarehouseId, o.[Status], o.Reserve, o.DeliveryDate, l.RowNo, l.ItemId,
             CAST(CASE WHEN i.Kind = 1 THEN 1 ELSE 0 END AS BIT) AS IsGoods, l.Quantity, l.UnitPrice, l.Discount,
             -- کالا با حواله تحویل می‌شود و خدمت با فاکتور
             ISNULL(CASE WHEN i.Kind = 1 THEN (SELECT SUM(s.Quantity) FROM inv.StockDocLines s WHERE s.SalesOrderLineId = l.Id)
                         ELSE (SELECT SUM(v.Quantity) FROM sls.SalesInvoiceLines v WHERE v.OrderLineId = l.Id) END, 0) AS Done
      FROM sls.OrderLines l JOIN sls.Orders o ON o.Id = l.OrderId JOIN inv.Items i ON i.Id = l.ItemId) x;
GO

CREATE VIEW pur.vOrderProgress AS
SELECT x.LineId, x.OrderId, x.DocNo, x.DocDate, x.PartyId, x.WarehouseId, x.[Status], x.DeliveryDate, x.RowNo, x.ItemId, x.Quantity, x.Done,
       CASE WHEN x.[Status] = 1 AND x.Quantity > x.Done THEN x.Quantity - x.Done ELSE 0 END AS Remaining, x.UnitPrice, x.Discount, x.RequestLineId
FROM (SELECT l.Id AS LineId, o.Id AS OrderId, o.DocNo, o.DocDate, o.SupplierId AS PartyId, o.WarehouseId, o.[Status], o.DeliveryDate, l.RowNo, l.ItemId, l.Quantity, l.UnitPrice, l.Discount, l.RequestLineId,
             ISNULL((SELECT SUM(s.Quantity) FROM inv.StockDocLines s WHERE s.PurchaseOrderLineId = l.Id), 0) AS Done
      FROM pur.OrderLines l JOIN pur.Orders o ON o.Id = l.OrderId) x;
GO

-- سفارشی که نیمه‌کاره بسته شده فقط به اندازه رسیده‌اش درخواست را پر می‌کند
CREATE VIEW pur.vRequestProgress AS
SELECT x.LineId, x.RequestId, x.DocNo, x.DocDate, x.[Status], x.NeededBy, x.RowNo, x.ItemId, x.Quantity, x.Ordered,
       CASE WHEN x.[Status] = 1 AND x.Quantity > x.Ordered THEN x.Quantity - x.Ordered ELSE 0 END AS Remaining
FROM (SELECT l.Id AS LineId, r.Id AS RequestId, r.DocNo, r.DocDate, r.[Status], r.NeededBy, l.RowNo, l.ItemId, l.Quantity,
             ISNULL((SELECT SUM(CASE WHEN p.[Status] = 2 THEN p.Done ELSE p.Quantity END) FROM pur.vOrderProgress p WHERE p.RequestLineId = l.Id), 0) AS Ordered
      FROM pur.RequestLines l JOIN pur.Requests r ON r.Id = l.RequestId) x;
GO

CREATE VIEW inv.vItemSupply AS
SELECT i.Id AS ItemId,
       ISNULL((SELECT SUM(CASE WHEN d.DocType < 10 THEN l.Quantity ELSE -l.Quantity END) FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId WHERE l.ItemId = i.Id), 0) AS OnHand,
       ISNULL((SELECT SUM(p.Remaining) FROM sls.vOrderProgress p WHERE p.ItemId = i.Id), 0) AS Demand,           -- همه سفارش‌های باز فروش، رزرو یا نه
       ISNULL((SELECT SUM(p.Remaining) FROM pur.vOrderProgress p WHERE p.ItemId = i.Id), 0) AS OnOrder,
       ISNULL((SELECT SUM(p.Remaining) FROM pur.vRequestProgress p WHERE p.ItemId = i.Id), 0) AS Requested,
       ISNULL(i.MinStock, 0) AS MinStock
FROM inv.Items i WHERE i.Kind = 1;
GO

PRINT N'سفارش فروش و خرید، رزرو و واحد فرعی آماده شد.';
GO
