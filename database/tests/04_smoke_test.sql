/* =====================================================================
   04 - تست سریع بعد از نصب
   ساختار و قاعده‌های پشتیبان دیتابیس را امتحان می‌کند و در آخر داده‌های تست را پاک می‌کند.
   روی دیتابیس دمو اجرا کنید، نه روی دیتابیس واقعی یک شرکت.
   خروجی: جدول نتیجه؛ همه ردیف‌ها باید «قبول» باشند.
   برای تست از سال ۱۴۱۹ استفاده می‌شود تا با سال مالی واقعی تداخل نکند.
   ===================================================================== */
SET NOCOUNT ON;

DECLARE @R TABLE (Seq INT IDENTITY(1,1), Test NVARCHAR(200), Expected NVARCHAR(50), Got NVARCHAR(50));
DECLARE @err INT, @YearId SMALLINT, @PersonId INT, @CustType SMALLINT, @Cust INT,
        @AR INT, @Sales INT, @Kol23 INT, @V1 BIGINT, @V2 BIGINT, @L1 BIGINT,
        @D1 DATE, @D2 DATE, @Y0 DATE, @Y1 DATE;

SELECT @D1 = [Date] FROM base.Calendar WHERE PersianDate = '1419/01/12';
SELECT @D2 = [Date] FROM base.Calendar WHERE PersianDate = '1419/01/05';
SELECT @Y0 = MIN([Date]), @Y1 = MAX([Date]) FROM base.Calendar WHERE PersianYear = 1419;
SELECT @AR = Id FROM fin.Accounts WHERE Code = '2411';     -- حساب‌های دریافتنی تجاری
SELECT @Sales = Id FROM fin.Accounts WHERE Code = '6001';  -- فروش محصول
SELECT @Kol23 = Id FROM fin.Accounts WHERE Code = '24';    -- یک حساب کل (غیرمعین)
SELECT TOP (1) @CustType = Id FROM fin.DetailTypes WHERE OwnerModule = 'persons' AND PersonKind = 1 AND IsActive = 1;

-- کد آزاد بعدی در گروه اشخاص حقیقی (دیتابیس ممکن است اشخاص واقعی هم داشته باشد)
DECLARE @CustCode VARCHAR(10), @OutCode VARCHAR(10);
SELECT @CustCode = RIGHT(REPLICATE('0', LEN(t.CodeFrom))
                         + CAST(ISNULL(MAX(CAST(d.Code AS BIGINT)), CAST(t.CodeFrom AS BIGINT) - 1) + 1 AS VARCHAR(20)),
                         LEN(t.CodeFrom)),
       @OutCode = RIGHT(REPLICATE('0', LEN(t.CodeFrom)) + CAST(CAST(t.CodeTo AS BIGINT) + 1 AS VARCHAR(20)), LEN(t.CodeFrom))
FROM fin.DetailTypes t LEFT JOIN fin.DetailAccounts d ON d.DetailTypeId = t.Id
WHERE t.Id = @CustType
GROUP BY t.CodeFrom, t.CodeTo;

-- 1) ساخت سال مالی با ۱۲ دوره
EXEC fin.usp_CreateFiscalYear @PersianYear = 1419;
SELECT @YearId = Id FROM fin.FiscalYears WHERE Title = N'1419';
INSERT @R VALUES (N'سال مالی ۱۴۱۹ با ۱۲ دوره و تاریخ شروع و پایان درست', N'قبول',
    CASE WHEN (SELECT COUNT(*) FROM fin.FiscalPeriods WHERE FiscalYearId = @YearId) = 12
          AND EXISTS (SELECT 1 FROM fin.FiscalYears WHERE Id = @YearId AND StartDate = @Y0 AND EndDate = @Y1)
         THEN N'قبول' ELSE N'رد' END);

-- 2) شخص و تفصیلی مشتری
INSERT base.Persons (PersonKind, DisplayName) VALUES (1, N'مشتری تست');
SET @PersonId = SCOPE_IDENTITY();
INSERT fin.DetailAccounts (DetailTypeId, Code, Title, PersonId, SourceModule) VALUES (@CustType, @CustCode, N'مشتری تست', @PersonId, 'persons');
SET @Cust = SCOPE_IDENTITY();

BEGIN TRY
    INSERT fin.DetailAccounts (DetailTypeId, Code, Title) VALUES (@CustType, @OutCode, N'خارج از بازه');
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد کد تفصیلی خارج از بازه نوع', N'50002', CAST(@err AS NVARCHAR(50)));

-- 3) سند تراز: پیش‌نویس ← موقت ← دائم
INSERT fin.Vouchers (FiscalYearId, TempNo, VoucherDate, CreatedBy, [Description]) VALUES (@YearId, 1, @D1, 1, N'سند تست');
SET @V1 = SCOPE_IDENTITY();
INSERT fin.VoucherLines (VoucherId, RowNo, AccountId, Detail1Id, Debit) VALUES (@V1, 1, @AR, @Cust, 1000000);
SET @L1 = SCOPE_IDENTITY();
INSERT fin.VoucherLines (VoucherId, RowNo, AccountId, Credit) VALUES (@V1, 2, @Sales, 1000000);

BEGIN TRY
    INSERT fin.VoucherLines (VoucherId, RowNo, AccountId, Debit) VALUES (@V1, 3, @Kol23, 10);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد ثبت در حساب کل', N'50012', CAST(@err AS NVARCHAR(50)));

BEGIN TRY
    INSERT fin.VoucherLines (VoucherId, RowNo, AccountId, Debit, Credit) VALUES (@V1, 3, @Sales, 10, 10);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد ردیفی که هم بدهکار و هم بستانکار دارد', N'547', CAST(@err AS NVARCHAR(50)));

BEGIN TRY
    UPDATE fin.Vouchers SET [Status] = 2 WHERE Id = @V1;
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'موقت کردن سند تراز', N'0', CAST(@err AS NVARCHAR(50)));

-- 4) سند ناتراز نباید موقت شود
INSERT fin.Vouchers (FiscalYearId, TempNo, VoucherDate, CreatedBy) VALUES (@YearId, 2, @D1, 1);
SET @V2 = SCOPE_IDENTITY();
INSERT fin.VoucherLines (VoucherId, RowNo, AccountId, Debit) VALUES (@V2, 1, @AR, 500);
INSERT fin.VoucherLines (VoucherId, RowNo, AccountId, Credit) VALUES (@V2, 2, @Sales, 400);
BEGIN TRY
    UPDATE fin.Vouchers SET [Status] = 2 WHERE Id = @V2;
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد موقت کردن سند ناتراز', N'50013', CAST(@err AS NVARCHAR(50)));

-- 5) دائم کردن و قفل بودن سند دائم
BEGIN TRY
    UPDATE fin.Vouchers SET [Status] = 3, VoucherNo = 1, ApprovedBy = 1, ApprovedAt = SYSUTCDATETIME() WHERE Id = @V1;
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'دائم کردن سند موقت', N'0', CAST(@err AS NVARCHAR(50)));

BEGIN TRY
    UPDATE fin.Vouchers SET [Description] = N'تغییر' WHERE Id = @V1;
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد ویرایش سربرگ سند دائم', N'50010', CAST(@err AS NVARCHAR(50)));

BEGIN TRY
    UPDATE fin.VoucherLines SET Debit = 2000000 WHERE Id = @L1;
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد ویرایش ردیف سند دائم', N'50011', CAST(@err AS NVARCHAR(50)));

-- 6) تاریخ و دوره
BEGIN TRY
    INSERT fin.Vouchers (FiscalYearId, TempNo, VoucherDate, CreatedBy) VALUES (@YearId, 3, DATEADD(DAY, -1, @Y0), 1);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد تاریخ سند خارج از سال مالی', N'50014', CAST(@err AS NVARCHAR(50)));

UPDATE fin.FiscalPeriods SET [Status] = 2 WHERE FiscalYearId = @YearId AND PeriodNo = 1;
BEGIN TRY
    INSERT fin.Vouchers (FiscalYearId, TempNo, VoucherDate, CreatedBy) VALUES (@YearId, 4, @D2, 1);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد سند در دوره قفل', N'50016', CAST(@err AS NVARCHAR(50)));
UPDATE fin.FiscalPeriods SET [Status] = 1 WHERE FiscalYearId = @YearId AND PeriodNo = 1;

-- 7) نمای دفتر
INSERT @R VALUES (N'نمای دفتر: دو ردیف با تاریخ شمسی ۱۴۱۹/۰۱/۱۲', N'قبول',
    CASE WHEN (SELECT COUNT(*) FROM fin.vLedger WHERE VoucherId = @V1 AND PersianDate = '1419/01/12') = 2
         THEN N'قبول' ELSE N'رد' END);

-- 8) عامل هزینه فقط در کلِ ماهیت خودش (اسکریپت‌های ۰۷ و ۰۸)
DECLARE @V3 BIGINT, @Salary INT, @PayFactor INT, @DepFactor INT;
SELECT @Salary = Id FROM fin.Accounts WHERE Code = '8110';
SELECT TOP (1) @PayFactor = Id FROM fin.DetailAccounts WHERE SourceModule = 'costing' AND CostNature = 1;
SELECT TOP (1) @DepFactor = Id FROM fin.DetailAccounts WHERE SourceModule = 'costing' AND CostNature = 2;
INSERT fin.Vouchers (FiscalYearId, TempNo, VoucherDate, CreatedBy, [Description]) VALUES (@YearId, 3, @D1, 1, N'تست عامل هزینه');
SET @V3 = SCOPE_IDENTITY();
BEGIN TRY
    INSERT fin.VoucherLines (VoucherId, RowNo, AccountId, Detail1Id, Debit) VALUES (@V3, 1, @Salary, @PayFactor, 100);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'ثبت عامل حقوقی در معین حقوق تولیدی', N'0', CAST(@err AS NVARCHAR(50)));
BEGIN TRY
    INSERT fin.VoucherLines (VoucherId, RowNo, AccountId, Detail1Id, Debit) VALUES (@V3, 2, @Salary, @DepFactor, 100);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد عامل استهلاک در معین حقوق', N'50060', CAST(@err AS NVARCHAR(50)));

-- 9) هر سند منبع فقط یک سند حسابداری زنده (اسکریپت ۱۰)
INSERT fin.Vouchers (FiscalYearId, TempNo, VoucherDate, CreatedBy, SourceModule, SourceDocType, SourceDocumentId)
VALUES (@YearId, 5, @D1, 1, 'expenses', 'expense_invoice', -1);
BEGIN TRY
    INSERT fin.Vouchers (FiscalYearId, TempNo, VoucherDate, CreatedBy, SourceModule, SourceDocType, SourceDocumentId)
    VALUES (@YearId, 6, @D1, 1, 'expenses', 'expense_invoice', -1);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد سند دوم برای یک سند منبع', N'2601', CAST(@err AS NVARCHAR(50)));

-- 10) لاگ تغییرات فقط درج می‌شود (اسکریپت ۱۳)
BEGIN TRY
    UPDATE audit.ChangeLog SET Reason = Reason WHERE 1 = 0;
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد ویرایش لاگ تغییرات', N'50130', CAST(@err AS NVARCHAR(50)));

-- 11) نوع کالا همان نوع گروهش (اسکریپت ۱۶)
DECLARE @Unit SMALLINT = (SELECT TOP (1) Id FROM base.Units ORDER BY Id);
DECLARE @GoodsGroup INT = (SELECT TOP (1) Id FROM inv.ItemGroups WHERE Kind = 1 ORDER BY Id);
DECLARE @ServiceGroup INT = (SELECT TOP (1) Id FROM inv.ItemGroups WHERE Kind = 2 ORDER BY Id);
DECLARE @Item INT, @PInv BIGINT, @PLine BIGINT, @PRet BIGINT;
BEGIN TRY
    INSERT inv.Items (Code, Title, Kind, GroupId, UnitId, CategoryId) VALUES (N'SMOKE-X', N'تست نوع', 1, @ServiceGroup, @Unit, 5);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد کالا با نوع متفاوت از گروه', N'50201', CAST(@err AS NVARCHAR(50)));

-- 12) برگشت از خرید بیش از مقدار فاکتور (اسکریپت ۱۷)؛ فاکتور از روی رسید خرید (اسکریپت ۱۸)
INSERT inv.Items (Code, Title, Kind, GroupId, UnitId, CategoryId) VALUES (N'SMOKE-1', N'کالای تست', 1, @GoodsGroup, @Unit, 5);
SET @Item = SCOPE_IDENTITY();
DECLARE @Wh INT = (SELECT TOP (1) Id FROM inv.Warehouses ORDER BY Id), @SRec BIGINT, @SRecLine BIGINT, @SIss BIGINT;
INSERT inv.StockDocs (DocType, DocNo, DocDate, WarehouseId, PartyId, CreatedBy) VALUES (2, -1, @D1, @Wh, @PersonId, 1);
SET @SRec = SCOPE_IDENTITY();
INSERT inv.StockDocLines (DocId, RowNo, ItemId, Quantity) VALUES (@SRec, 1, @Item, 2);
SET @SRecLine = SCOPE_IDENTITY();
INSERT pur.PurchaseInvoices (DocNo, DocDate, SupplierId, GrossAmount, DiscountAmount, VatAmount, CreatedBy)
VALUES (-1, @D1, @PersonId, 200, 0, 0, 1);
SET @PInv = SCOPE_IDENTITY();
INSERT pur.PurchaseInvoiceLines (InvoiceId, RowNo, ItemId, Quantity, UnitPrice, Discount, Amount, VatAmount, ReceiptLineId)
VALUES (@PInv, 1, @Item, 2, 100, 0, 200, 0, @SRecLine);
SET @PLine = SCOPE_IDENTITY();
INSERT pur.PurchaseReturns (DocNo, DocDate, InvoiceId, Amount, VatAmount, CreatedBy) VALUES (-1, @D1, @PInv, 300, 0, 1);
SET @PRet = SCOPE_IDENTITY();
BEGIN TRY
    INSERT pur.PurchaseReturnLines (ReturnId, RowNo, InvoiceLineId, Quantity, Amount, VatAmount) VALUES (@PRet, 1, @PLine, 3, 300, 0);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد برگشت از خرید بیش از مقدار فاکتور', N'50210', CAST(@err AS NVARCHAR(50)));

-- 13) ردیف کالای فاکتور خرید بدون رسید (اسکریپت ۱۸)
BEGIN TRY
    INSERT pur.PurchaseInvoiceLines (InvoiceId, RowNo, ItemId, Quantity, UnitPrice, Discount, Amount, VatAmount)
    VALUES (@PInv, 2, @Item, 1, 100, 0, 100, 0);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد ردیف فاکتور خرید بدون رسید انبار', N'50310', CAST(@err AS NVARCHAR(50)));

-- 14) حواله بیش از موجودی (اسکریپت ۱۸)
INSERT inv.StockDocs (DocType, DocNo, DocDate, WarehouseId, PartyId, CreatedBy) VALUES (11, -1, @D1, @Wh, @PersonId, 1);
SET @SIss = SCOPE_IDENTITY();
BEGIN TRY
    INSERT inv.StockDocLines (DocId, RowNo, ItemId, Quantity) VALUES (@SIss, 1, @Item, 3);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد حواله‌ای که موجودی را منفی می‌کند', N'50305', CAST(@err AS NVARCHAR(50)));

-- 15) سند انبار تازه، محاسبه بهای تمام‌شده همان ماه را «نیازمند محاسبه دوباره» می‌کند (اسکریپت ۱۹)
INSERT inv.CostRuns (FiscalPeriodId, StartDate, EndDate, [Status], RunAt, RunBy)
SELECT TOP (1) Id, StartDate, EndDate, 1, SYSUTCDATETIME(), 1 FROM fin.FiscalPeriods WHERE @D1 BETWEEN StartDate AND EndDate AND FiscalYearId = @YearId;
INSERT inv.StockDocLines (DocId, RowNo, ItemId, Quantity) VALUES (@SRec, 2, @Item, 1);
INSERT @R VALUES (N'علامت «نیازمند محاسبه دوباره» بعد از تغییر سند انبار', N'2',
    (SELECT CAST(MAX([Status]) AS NVARCHAR(50)) FROM inv.CostRuns WHERE @D1 BETWEEN StartDate AND EndDate));

-- 16) پرونده پرسنلی فقط برای شخص با نقش کارمند؛ ردیف حکم فقط از اقلام حکمی (اسکریپت ۲۰)
DECLARE @Ws INT, @Ctr INT, @Emp INT, @Dec INT;
INSERT hr.Workshops (Code, Title) VALUES ('9999999999', N'کارگاه تست');
SET @Ws = SCOPE_IDENTITY();
INSERT cost.CostCenters (Title, CenterTypeId) SELECT TOP (1) N'مرکز تست حقوق', Id FROM cost.CostCenterTypes ORDER BY Id;
SET @Ctr = SCOPE_IDENTITY();
BEGIN TRY
    INSERT hr.Employees (PersonId, PersonnelNo, WorkshopId, HireDate, CostCenterId) VALUES (@PersonId, N'SMOKE1', @Ws, @D1, @Ctr);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد پرونده پرسنلی شخص بدون نقش کارمند', N'50401', CAST(@err AS NVARCHAR(50)));

INSERT base.PersonRoles (PersonId, RoleId) SELECT @PersonId, Id FROM base.PersonRoleTypes WHERE Code = 'employee';
INSERT hr.Employees (PersonId, PersonnelNo, WorkshopId, HireDate, CostCenterId) VALUES (@PersonId, N'SMOKE1', @Ws, @D1, @Ctr);
SET @Emp = SCOPE_IDENTITY();
INSERT pay.Decrees (EmployeeId, DocNo, EffectiveDate, DecreeType, CreatedBy) VALUES (@Emp, -1, @D1, 1, 1);
SET @Dec = SCOPE_IDENTITY();
BEGIN TRY
    INSERT pay.DecreeItems (DecreeId, PayItemId, Amount) SELECT @Dec, Id, 1 FROM pay.PayItems WHERE Code = 'BASE';
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد قلم فرمولی در ردیف حکم', N'50410', CAST(@err AS NVARCHAR(50)));

-- 17) اقلام قانونی حقوق با عامل هزینه و حساب درست
INSERT @R VALUES (N'۲۲ قلم قانونی حقوق با عامل هزینه و حساب', N'22', (SELECT CAST(COUNT(*) AS NVARCHAR(50)) FROM pay.PayItems
    WHERE IsSystem = 1 AND ((Kind = 2 AND AccountId IS NOT NULL) OR (Kind = 1 AND CostFactorId IS NOT NULL)
        OR (Kind IN (3, 4) AND CostFactorId IS NOT NULL AND AccountId IS NOT NULL) OR Kind = 5)));

-- 18) اجرای ماهانه حقوق (اسکریپت ۲۱)
DECLARE @Run INT, @Att INT, @Ws2 INT, @Run2 INT;
INSERT pay.Runs ([Year], [Month], WorkshopId, MonthDays, CreatedBy) VALUES (1419, 1, @Ws, 30, 1);
SET @Run = SCOPE_IDENTITY();
INSERT pay.Attendance (RunId, EmployeeId, WorkDays, InsuranceDays) VALUES (@Run, @Emp, 30, 31);
SET @Att = SCOPE_IDENTITY();
BEGIN TRY
    INSERT pay.AttendanceInputs (AttendanceId, PayItemId, Amount) SELECT @Att, Id, 1 FROM pay.PayItems WHERE Code = 'BASE';
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد ورودی ماه برای قلم فرمولی', N'50420', CAST(@err AS NVARCHAR(50)));

INSERT hr.Workshops (Code, Title) VALUES ('9999999998', N'کارگاه تست ۲');
SET @Ws2 = SCOPE_IDENTITY();
INSERT pay.Runs ([Year], [Month], WorkshopId, MonthDays, CreatedBy) VALUES (1419, 1, @Ws2, 30, 1);
SET @Run2 = SCOPE_IDENTITY();
BEGIN TRY
    INSERT pay.Attendance (RunId, EmployeeId, WorkDays, InsuranceDays) VALUES (@Run2, @Emp, 30, 31);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد کارکرد کارمند کارگاه دیگر', N'50423', CAST(@err AS NVARCHAR(50)));

-- 20) وام: کسر بیش از مبلغ و حذف وامِ قسط‌خورده (اسکریپت ۲۳)
DECLARE @Loan INT;
INSERT pay.Loans (EmployeeId, Kind, DocNo, LoanDate, Amount, Installments, InstallmentAmount, StartYear, StartMonth, CreatedBy)
VALUES (@Emp, 1, -1, @D1, 1000, 2, 500, 1419, 1, 1);
SET @Loan = SCOPE_IDENTITY();
BEGIN TRY
    INSERT pay.RunLoanDeductions (RunId, LoanId, Amount) VALUES (@Run, @Loan, 1500);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد کسر قسط بیش از مبلغ وام', N'50430', CAST(@err AS NVARCHAR(50)));
INSERT pay.RunLoanDeductions (RunId, LoanId, Amount) VALUES (@Run, @Loan, 500);
BEGIN TRY
    DELETE pay.Loans WHERE Id = @Loan;
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد حذف وامی که قسطش کسر شده', N'547', CAST(@err AS NVARCHAR(50)));

-- 21) پرداخت حقوق فقط بعد از قطعی (اسکریپت ۲۴)
DECLARE @BankAcc INT, @Pay INT;
INSERT trs.BankAccounts (Title) VALUES (N'بانک تست حقوق');
SET @BankAcc = SCOPE_IDENTITY();
INSERT pay.SalaryPayments (RunId, DocNo, PayDate, BankAccountId, CreatedBy) VALUES (@Run, -1, @D1, @BankAcc, 1);
SET @Pay = SCOPE_IDENTITY();
BEGIN TRY
    INSERT pay.SalaryPaymentLines (PaymentId, EmployeeId, Amount) VALUES (@Pay, @Emp, 1);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد پرداخت حقوق پیش از قطعی', N'50440', CAST(@err AS NVARCHAR(50)));
DELETE pay.SalaryPayments WHERE Id = @Pay;
DELETE trs.BankAccounts WHERE Id = @BankAcc;

-- 22) تسویه (اسکریپت ۲۵): روز مرخصی بیش از ماه رد؛ اقلام قانونی عیدی و سنوات از محل ذخیره
BEGIN TRY
    UPDATE pay.Attendance SET LeaveDays = 40 WHERE Id = @Att;
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد روز مرخصی بیش از ماه', N'547', CAST(@err AS NVARCHAR(50)));
INSERT @R VALUES (N'عیدی و سنوات از محل ذخیره (حساب روی قلم)', N'2',
    (SELECT CAST(COUNT(*) AS NVARCHAR(50)) FROM pay.PayItems WHERE Code IN ('BONUS_PAY', 'SEVERANCE_PAY') AND AccountId IS NOT NULL));

UPDATE pay.Runs SET [Status] = 3 WHERE Id = @Run;
BEGIN TRY
    UPDATE pay.Attendance SET WorkDays = 10 WHERE Id = @Att;
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد تغییر کارکرد اجرای قطعی', N'50421', CAST(@err AS NVARCHAR(50)));
BEGIN TRY
    INSERT pay.RunLines (RunId, EmployeeId, PayItemId, Amount) SELECT @Run, @Emp, Id, 1 FROM pay.PayItems WHERE Code = 'BASE';
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد تغییر نتیجه اجرای قطعی', N'50422', CAST(@err AS NVARCHAR(50)));

-- 19) لیست بیمه و فایل مالیات (اسکریپت ۲۲): بیمه بیکاری عامل هزینه جدا از سهم کارفرما؛ «دستمزد بیمه» فقط مزایای مشمول
INSERT @R VALUES (N'عامل هزینه بیمه بیکاری جدا از سهم کارفرما', N'1',
    (SELECT CAST(CASE WHEN u.CostFactorId IS NOT NULL AND u.CostFactorId <> e.CostFactorId THEN 1 ELSE 0 END AS NVARCHAR(50))
     FROM pay.PayItems u CROSS JOIN pay.PayItems e WHERE u.Code = 'INS_UNEMP' AND e.Code = 'INS_EMPLOYER'));
BEGIN TRY
    UPDATE pay.PayItems SET InsuranceWage = 1 WHERE Code = 'CHILD_PAY';   -- مشمول بیمه نیست
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد دستمزد بیمه برای قلم غیرمشمول', N'547', CAST(@err AS NVARCHAR(50)));

UPDATE pay.Runs SET [Status] = 1 WHERE Id = @Run;
DELETE pay.Runs WHERE Id IN (@Run, @Run2);
DELETE pay.Loans WHERE Id = @Loan;
DELETE hr.Workshops WHERE Id = @Ws2;

DELETE pay.Decrees WHERE Id = @Dec;
DELETE hr.Employees WHERE Id = @Emp;
DELETE base.PersonRoles WHERE PersonId = @PersonId;
DELETE hr.Workshops WHERE Id = @Ws;
DELETE cost.CostCenters WHERE Id = @Ctr;

-- 23) نوع کالا (اسکریپت ۲۶): محصول خریدنی نیست
DECLARE @Prod INT, @PDoc BIGINT;
INSERT inv.Items (Code, Title, Kind, GroupId, UnitId, CategoryId) VALUES (N'SMOKE-P', N'محصول تست', 1, @GoodsGroup, @Unit, 3);
SET @Prod = SCOPE_IDENTITY();
INSERT inv.StockDocs (DocType, DocNo, DocDate, WarehouseId, PartyId, CreatedBy) VALUES (2, -2, @D1, @Wh, @PersonId, 1);
SET @PDoc = SCOPE_IDENTITY();
BEGIN TRY
    INSERT inv.StockDocLines (DocId, RowNo, ItemId, Quantity) VALUES (@PDoc, 1, @Prod, 1);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد رسید خرید برای محصول (فقط تولید)', N'50320', CAST(@err AS NVARCHAR(50)));
DELETE inv.StockDocs WHERE Id = @PDoc;

-- 24) تولید (اسکریپت ۲۷): نوع محصول، مواد و ضایعات فرمول؛ سند تولید فقط با ماژول سازنده
DECLARE @Mat INT, @Bom INT;
INSERT inv.Items (Code, Title, Kind, GroupId, UnitId, CategoryId) VALUES (N'SMOKE-M', N'ماده تست', 1, @GoodsGroup, @Unit, 1);
SET @Mat = SCOPE_IDENTITY();
BEGIN TRY
    INSERT prd.Boms (Code, Title, ProductId, BaseQuantity, OutputWarehouseId, IssueWarehouseId) VALUES (N'SMOKE-B0', N'تست', @Item, 1, @Wh, @Wh);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد فرمول ساخت برای کالای بازرگانی', N'50500', CAST(@err AS NVARCHAR(50)));
INSERT prd.Boms (Code, Title, ProductId, BaseQuantity, OutputWarehouseId, IssueWarehouseId) VALUES (N'SMOKE-B1', N'تست', @Prod, 1, @Wh, @Wh);
SET @Bom = SCOPE_IDENTITY();
BEGIN TRY
    INSERT prd.BomMaterials (BomId, RowNo, ItemId, Quantity) VALUES (@Bom, 1, @Item, 1);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد کالای بازرگانی در مواد فرمول', N'50501', CAST(@err AS NVARCHAR(50)));
BEGIN TRY
    INSERT prd.BomScraps (BomId, RowNo, ItemId, Quantity, ScrapType) VALUES (@Bom, 1, @Mat, 1, 1);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد کالای غیرضایعات در ردیف ضایعات', N'50503', CAST(@err AS NVARCHAR(50)));
BEGIN TRY
    INSERT inv.StockDocs (DocType, DocNo, DocDate, WarehouseId, CreatedBy) VALUES (14, -3, @D1, @Wh, 1);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد حواله مصرف تولید بدون گزارش تولید', N'547', CAST(@err AS NVARCHAR(50)));

-- ۲۸: انتقال بین انبارها فقط با SourceModule؛ مبدأ و مقصد یکی نباشد
BEGIN TRY
    INSERT inv.StockDocs (DocType, DocNo, DocDate, WarehouseId, CreatedBy) VALUES (15, -4, @D1, @Wh, 1);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد حواله انتقال بدون فرم انتقال', N'547', CAST(@err AS NVARCHAR(50)));
DECLARE @TIss BIGINT;
INSERT inv.StockDocs (DocType, DocNo, DocDate, WarehouseId, CreatedBy, SourceModule, SourceId) VALUES (15, -5, @D1, @Wh, 1, 'transfer', 0);
SET @TIss = SCOPE_IDENTITY();
BEGIN TRY
    INSERT inv.StockDocs (DocType, DocNo, DocDate, WarehouseId, CreatedBy, SourceModule, SourceId) VALUES (5, -5, @D1, @Wh, 1, 'transfer', @TIss);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد انتقال به همان انبار', N'50330', CAST(@err AS NVARCHAR(50)));
DELETE inv.StockDocs WHERE Id = @TIss;

-- ۲۹: نرخ بیمه گروه استخدامی بین ۰ و ۱۰۰
BEGIN TRY
    INSERT pay.EmploymentGroups (Code, Title, EmployeeRate) VALUES (N'SMOKE-G', N'گروه دود', 150);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد نرخ بیمه بیش از ۱۰۰ در گروه استخدامی', N'547', CAST(@err AS NVARCHAR(50)));
DELETE pay.EmploymentGroups WHERE Code = N'SMOKE-G';

-- ۳۰: نرخ جذب سربار منفی رد؛ الگوی سند بهای تمام‌شده ردیف‌های تولید و جذب دارد
DECLARE @SmokePeriod INT = (SELECT TOP 1 Id FROM fin.FiscalPeriods WHERE FiscalYearId = @YearId ORDER BY StartDate);
DECLARE @SmokeCenter INT = (SELECT TOP 1 Id FROM cost.CostCenters);
BEGIN TRY
    INSERT cost.OverheadRates (FiscalPeriodId, CenterId, Basis, Rate, SetBy, SetAt) VALUES (@SmokePeriod, @SmokeCenter, 1, -5, 1, SYSUTCDATETIME());
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد نرخ سربار منفی', N'547', CAST(@err AS NVARCHAR(50)));
INSERT @R VALUES (N'ردیف‌های تولید و جذب در الگوی inv_cost', N'6',
    CAST((SELECT COUNT(*) FROM fin.PostingTemplateLines l JOIN fin.PostingTemplates t ON t.Id = l.TemplateId
          WHERE t.SourceDocType = 'inv_cost' AND l.LineKey IN ('production_in', 'labor_absorbed', 'overhead_absorbed',
                                                                   'production_material', 'material_absorbed', 'production_out')) AS NVARCHAR(50)));
-- ۳۵: ردیف صورتحساب بانک فقط واریز یا برداشت؛ ردیف سند الگو فقط بدهکار یا بستانکار
INSERT trs.BankAccounts (Title) VALUES (N'SMOKE-BANK');
DECLARE @SmokeBank INT = SCOPE_IDENTITY();
INSERT trs.BankStatements (BankAccountId, FromDate, ToDate, OpeningBalance, ClosingBalance, CreatedBy, CreatedAt)
VALUES (@SmokeBank, @D1, @D1, 0, 0, 1, SYSUTCDATETIME());
DECLARE @SmokeStatement INT = SCOPE_IDENTITY();
BEGIN TRY
    INSERT trs.BankStatementLines (StatementId, RowNo, LineDate, Deposit, Withdrawal) VALUES (@SmokeStatement, 1, @D1, 10, 10);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد ردیف صورتحساب با واریز و برداشت هم‌زمان', N'547', CAST(@err AS NVARCHAR(50)));
DELETE trs.BankStatements WHERE Id = @SmokeStatement;
DELETE trs.BankAccounts WHERE Id = @SmokeBank;
INSERT fin.VoucherTemplates (Title, CreatedBy, CreatedAt) VALUES (N'SMOKE-TPL', 1, SYSUTCDATETIME());
DECLARE @SmokeTpl INT = SCOPE_IDENTITY();
BEGIN TRY
    INSERT fin.VoucherTemplateLines (TemplateId, RowNo, AccountId, Debit, Credit)
    VALUES (@SmokeTpl, 1, (SELECT TOP 1 Id FROM fin.Accounts WHERE Level = 3), 5, 5);
    SET @err = 0;
END TRY BEGIN CATCH SET @err = ERROR_NUMBER(); END CATCH;
INSERT @R VALUES (N'رد ردیف سند الگو با بدهکار و بستانکار هم‌زمان', N'547', CAST(@err AS NVARCHAR(50)));
DELETE fin.VoucherTemplates WHERE Id = @SmokeTpl;
DELETE prd.Boms WHERE Id = @Bom;
DELETE inv.Items WHERE Id IN (@Prod, @Mat);

DELETE pur.PurchaseReturns WHERE Id = @PRet;
DELETE pur.PurchaseInvoices WHERE Id = @PInv;
DELETE inv.StockDocs WHERE Id IN (@SRec, @SIss);
DELETE inv.Items WHERE Code IN (N'SMOKE-1', N'SMOKE-X');

-- نتیجه
SELECT Seq, Test, Expected, Got, CASE WHEN Expected = Got THEN N'قبول' ELSE N'رد' END AS Result
FROM @R ORDER BY Seq;

-- پاک کردن داده‌های تست (برای سند دائم، محافظ موقتاً خاموش می‌شود)
DISABLE TRIGGER fin.trg_Vouchers_Protect ON fin.Vouchers;
UPDATE fin.Vouchers SET [Status] = 1, VoucherNo = NULL WHERE FiscalYearId = @YearId;
ENABLE TRIGGER fin.trg_Vouchers_Protect ON fin.Vouchers;
DELETE fin.VoucherLines WHERE VoucherId IN (SELECT Id FROM fin.Vouchers WHERE FiscalYearId = @YearId);
DELETE fin.Vouchers WHERE FiscalYearId = @YearId;
DELETE fin.DetailAccounts WHERE PersonId = @PersonId;
DELETE base.Persons WHERE Id = @PersonId;
DELETE inv.CostRuns WHERE FiscalPeriodId IN (SELECT Id FROM fin.FiscalPeriods WHERE FiscalYearId = @YearId);
DELETE fin.FiscalPeriods WHERE FiscalYearId = @YearId;
DELETE fin.FiscalYears WHERE Id = @YearId;
PRINT N'داده‌های تست پاک شد.';
