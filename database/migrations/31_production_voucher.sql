/* =====================================================================
   31 - سند بهای تمام‌شده تولید طبق الگوی مالک (نمونه سند آبان)

   - مواد اولیه مصرفی تولید از راه هزینه: بدهکار 8001 «مواد مصرفی تولید» / بستانکار موجودی مواد؛
     سپس بهای محصول با «بازیافت هزینه مواد» 7601 برمی‌گردد (بستانکار).
   - نیم‌ساخته مصرفی مستقیم از موجودی نیم‌ساخته به محصول می‌رود (بدون 8001 و 7601).
   - دستمزد و سربار: بازیافت 7602 و 7603 (عنوان ردیف‌ها مثل الگوی مالک).
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

DECLARE @T INT = (SELECT Id FROM fin.PostingTemplates WHERE SourceDocType = 'inv_cost');
DECLARE @Materials INT = (SELECT Id FROM fin.Accounts WHERE Code = '8001');
DECLARE @Recovery INT = (SELECT Id FROM fin.Accounts WHERE Code = '7601');
INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder) VALUES
    (@T, 'production_material', N'هزینه مواد اولیه مصرفی تولید داخل', 1, @Materials, NULL, NULL, 9),
    (@T, 'material_absorbed',   N'بازیافت هزینه مواد',                2, @Recovery,  NULL, NULL, 10),
    (@T, 'production_out',      N'حواله‌های مصرف تولید (موجودی مواد و نیم‌ساخته)', 2, NULL, 'source', NULL, 11);
UPDATE fin.PostingTemplateLines SET Title = N'بازیافت هزینه دستمزد' WHERE TemplateId = @T AND LineKey = 'labor_absorbed';
UPDATE fin.PostingTemplateLines SET Title = N'بازیافت هزینه سربار' WHERE TemplateId = @T AND LineKey = 'overhead_absorbed';
UPDATE fin.PostingTemplateLines SET Title = N'محصول تولیدشده و ضایعات' WHERE TemplateId = @T AND LineKey = 'production_in';
GO

PRINT N'الگوی سند تولید (مواد از راه هزینه و بازیافت) آماده شد.';
GO
