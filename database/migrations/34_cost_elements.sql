/* =====================================================================
   34 - عنصرهای بها در مانده کالا (دستمزد و سربار)

   بهای نیم‌ساخته و محصول از مواد، دستمزد و سربار ساخته می‌شود. با این ستون‌ها سهم دستمزد و سربار در میانگین
   متحرک کالا × انبار از ماهی به ماه بعد می‌رود؛ نیم‌ساخته‌ای که در تولید بعدی مصرف شود دستمزد و سربارش را به
   محصول می‌برد (inv.StockLineCosts عنصر ۲ و ۳). مواد = مبلغ − دستمزد − سربار.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

ALTER TABLE inv.CostBalances ADD
    LaborAmount    DECIMAL(24,4) NOT NULL CONSTRAINT DF_CostBalances_Labor DEFAULT (0),
    OverheadAmount DECIMAL(24,4) NOT NULL CONSTRAINT DF_CostBalances_Overhead DEFAULT (0);
GO
