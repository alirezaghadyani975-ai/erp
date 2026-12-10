/* =====================================================================
   33 - اصلاح فرمول ساختی که در گزارش تولید آمده

   ردیف مواد گزارش تولید به ردیف مواد فرمول وصل است (برای گزینه‌های جایگزین). اگر ردیفی از فرمول حذف شود،
   ردیف‌های گزارش‌ها «خارج از فرمول» می‌شوند (BomMaterialId = NULL) به‌جای اینکه ذخیره فرمول رد شود.
   حذف خود فرمولی که در گزارش آمده همچنان ممنوع است (FK_ProductionReports_Bom).
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

ALTER TABLE prd.ProductionMaterials DROP CONSTRAINT FK_ProductionMaterials_BomMat;
ALTER TABLE prd.ProductionMaterials ADD CONSTRAINT FK_ProductionMaterials_BomMat
    FOREIGN KEY (BomMaterialId) REFERENCES prd.BomMaterials (Id) ON DELETE SET NULL;
GO
