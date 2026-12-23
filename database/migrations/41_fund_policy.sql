/* =====================================================================
   41 - منفی شدن صندوق، حساب بانکی و تنخواه

   NegativePolicy: 1 آزاد، 2 هشدار (از کاربر پرسیده می‌شود)، 3 ممنوع. پیش‌فرض همه «هشدار» است؛ در تعاریف خزانه‌داری عوض می‌شود.
   کنترل در FundGuard روی مانده پایان هر روز است (سندهای موقت و دائم).
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

ALTER TABLE trs.CashBoxes ADD NegativePolicy TINYINT NOT NULL
    CONSTRAINT DF_CashBoxes_Negative DEFAULT (2) CONSTRAINT CK_CashBoxes_Negative CHECK (NegativePolicy IN (1, 2, 3));
ALTER TABLE trs.BankAccounts ADD NegativePolicy TINYINT NOT NULL
    CONSTRAINT DF_BankAccounts_Negative DEFAULT (2) CONSTRAINT CK_BankAccounts_Negative CHECK (NegativePolicy IN (1, 2, 3));
ALTER TABLE trs.ImprestFunds ADD NegativePolicy TINYINT NOT NULL
    CONSTRAINT DF_ImprestFunds_Negative DEFAULT (2) CONSTRAINT CK_ImprestFunds_Negative CHECK (NegativePolicy IN (1, 2, 3));
GO
