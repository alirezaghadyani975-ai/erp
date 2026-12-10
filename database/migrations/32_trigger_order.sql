/* =====================================================================
   32 - ترتیب ثابت تریگرهای برگشت‌ها

   دو تریگر AFTER روی ردیف برگشت (کنترل مقدار فاکتور و کنترل ردیف انبار) ترتیب نداشتند و SQL Server گاهی
   اول کنترل انبار (50312) را اجرا می‌کرد؛ پیام خطا به کاربر به این بستگی داشت. حالا کنترل مقدار همیشه اول است.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

EXEC sp_settriggerorder @triggername = 'pur.trg_PurchaseReturnLines_Quantity', @order = 'First', @stmttype = 'INSERT';
EXEC sp_settriggerorder @triggername = 'pur.trg_PurchaseReturnLines_Quantity', @order = 'First', @stmttype = 'UPDATE';
GO

EXEC sp_settriggerorder @triggername = 'sls.trg_SalesReturnLines_Quantity', @order = 'First', @stmttype = 'INSERT';
EXEC sp_settriggerorder @triggername = 'sls.trg_SalesReturnLines_Quantity', @order = 'First', @stmttype = 'UPDATE';
GO
