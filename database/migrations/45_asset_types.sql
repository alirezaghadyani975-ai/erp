/* =====================================================================
   45 - انواع دارایی: روش «زیر حد نصاب»، معین هزینه انتخابی و عمر پیشنهادی

   - روش 3 «زیر حد نصاب»: همه بها در همان ماه بهره‌برداری مستهلک می‌شود.
   - ast.SmallAssetLimits: نصاب معاملات کوچک هر سال و درصدی از آن که دارایی ارزان‌تر از آن زیر حد نصاب است (پیش‌فرض ۱۰٪،
     ماده ۱۲ ضوابط اجرایی استهلاک). مبلغ نصاب را شرکت هر سال وارد می‌کند.
   - نوع دارایی می‌تواند معین هزینه استهلاک خودش را داشته باشد؛ خالی = معین استهلاک وظیفه مرکز هزینه دارایی (قاعده cost).
   - عمر پیشنهادی از جدول استهلاکات ماده ۱۴۹ (با اصلاحیه بخشنامه ۲۰۰/۹۶/۱۷۴)؛ فقط برای نوع‌هایی که عمرشان خالی مانده و فقط پیشنهاد
     برای دارایی تازه. RateNote مبنای پیشنهاد را به کاربر می‌گوید.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

ALTER TABLE ast.AssetGroups DROP CONSTRAINT CK_AssetGroups_Method;
ALTER TABLE ast.AssetGroups ADD
    ExpenseAccountId INT           NULL CONSTRAINT FK_AssetGroups_Expense REFERENCES fin.Accounts (Id),
    RateNote         NVARCHAR(300) NULL,
    CONSTRAINT CK_AssetGroups_Method CHECK (Method IN (0, 1, 2, 3));
ALTER TABLE ast.Assets DROP CONSTRAINT CK_Assets_Method;
ALTER TABLE ast.Assets ADD CONSTRAINT CK_Assets_Method
    CHECK (Method IN (0, 3) OR (Method = 1 AND LifeMonths BETWEEN 1 AND 1200) OR (Method = 2 AND AnnualRate > 0 AND AnnualRate <= 100));
GO

CREATE TABLE ast.SmallAssetLimits (
    PersianYear SMALLINT      NOT NULL CONSTRAINT PK_SmallAssetLimits PRIMARY KEY,
    TradeLimit  DECIMAL(24,4) NOT NULL,                                                   -- نصاب معاملات کوچک سال
    [Percent]   DECIMAL(5,2)  NOT NULL CONSTRAINT DF_SmallAssetLimits_Percent DEFAULT (10),
    CONSTRAINT CK_SmallAssetLimits CHECK (PersianYear BETWEEN 1300 AND 1500 AND TradeLimit > 0 AND [Percent] > 0 AND [Percent] <= 100)
);
GO

/* ---------------- سند استهلاک با معین انتخابی؛ متن الگوها ---------------- */
DECLARE @T INT = (SELECT Id FROM fin.PostingTemplates WHERE SourceDocType = 'ast_depr');
IF @T IS NULL THROW 50372, N'الگوی سند استهلاک پیدا نشد.', 1;
INSERT fin.PostingTemplateLines (TemplateId, LineKey, Title, Side, AccountId, AccountRule, DetailHint, SortOrder)
VALUES (@T, 'expense_account', N'هزینه استهلاک (معین انتخابی نوع دارایی)', 1, NULL, 'source', NULL, 3);
UPDATE l SET Title = REPLACE(l.Title, N'گروه دارایی', N'نوع دارایی')
FROM fin.PostingTemplateLines l JOIN fin.PostingTemplates t ON t.Id = l.TemplateId WHERE t.SourceModule = 'assets';
UPDATE fin.PostingTemplateLines SET DetailHint = N'عامل استهلاک نوع دارایی و مرکز دارایی' WHERE TemplateId = @T AND LineKey = 'expense';
GO

/* ---------------- عمر پیشنهادی نوع‌های آماده ---------------- */
UPDATE g SET LifeMonths = x.Life, RateNote = x.Note
FROM ast.AssetGroups g
JOIN (VALUES (N'ساختمان',                    300, N'جدول ماده ۱۴۹: ساختمان بتنی و اسکلت فلزی ۲۵ سال'),
             (N'ماشین‌آلات و تجهیزات تولید', 120, N'جدول ماده ۱۴۹: بیشتر صنایع ۱۰ سال؛ عمر صنعت خودتان را ببینید (مثلاً نساجی و شیشه ۸، سایر ۶)'),
             (N'وسایط نقلیه',                 72, N'جدول ماده ۱۴۹: خودرو، موتورسیکلت و لیفتراک ۶ سال'),
             (N'ابزار و تجهیزات',             72, N'جدول ماده ۱۴۹: تجهیزات پیش‌بینی‌نشده ۶ سال؛ ابزار و لوازم کار نوع جدا دارد'),
             (N'اثاثه و منصوبات',             60, N'جدول ماده ۱۴۹: اثاثه ادارات و مؤسسات ۵ سال'),
             (N'رایانه و تجهیزات اداری',      36, N'جدول ماده ۱۴۹: رایانه و سخت‌افزار ۳ سال'),
             (N'نرم‌افزار',                   36, N'جدول ماده ۱۴۹: نرم‌افزار ۳ سال')) x (Title, Life, Note) ON x.Title = g.Title
WHERE g.Method = 1 AND g.LifeMonths IS NULL;
GO

INSERT ast.AssetGroups (Title, AssetAccountId, AccumulatedAccountId, CostFactorId, IsIntangible, Method, LifeMonths, RateNote)
SELECT x.Title, b.AssetAccountId, b.AccumulatedAccountId, b.CostFactorId, 0, x.Method, x.Life, x.Note
FROM (VALUES (N'ساختمان آجری و پیش‌ساخته', N'ساختمان',         1, 180,  N'جدول ماده ۱۴۹: ساختمان آجری و پیش‌ساخته ۱۵ سال؛ کانکس ۱۰ سال', 1),
             (N'وانت‌بار و تاکسی',          N'وسایط نقلیه',     1, 48,   N'جدول ماده ۱۴۹: تاکسی و وانت‌بار ۴ سال', 2),
             (N'ماشین‌های اداری',           N'اثاثه و منصوبات', 1, 60,   N'جدول ماده ۱۴۹: ماشین‌های اداری ۵ سال', 3),
             (N'ابزار و لوازم کار',         N'ابزار و تجهیزات', 3, NULL, N'جدول ماده ۱۴۹: ابزار و لوازم کار در سال استفاده هزینه می‌شود', 4)) x (Title, Base, Method, Life, Note, Ord)
JOIN ast.AssetGroups b ON b.Title = x.Base
WHERE NOT EXISTS (SELECT 1 FROM ast.AssetGroups g WHERE g.Title = x.Title)
ORDER BY x.Ord;
GO

PRINT N'انواع دارایی و حد نصاب آماده شد.';
GO
