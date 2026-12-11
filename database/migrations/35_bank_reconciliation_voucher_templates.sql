/* =====================================================================
   35 - صورت مغایرت بانکی و سند الگو

   مغایرت بانکی (trs):
   - BankStatements: صورتحساب بانک یک حساب بانکی برای بازه (مانده اول و آخر طبق بانک)؛ ردیف‌ها در BankStatementLines
     (واریز و برداشت از دید بانک، شماره پیگیری/چک). وضعیت ۱ باز، ۲ بسته (تطبیق‌هایش دیگر تغییر نمی‌کند).
   - BankMatches: تطبیق ردیف‌های صورتحساب با ردیف‌های سند (معین بانک با تفصیلی همان حساب)؛ هر گروه (MatchNo) یک یا چند ردیف
     از هر طرف با جمع برابر. هر ردیف صورتحساب و هر ردیف سند فقط یک بار تطبیق می‌شود.
   سند الگو (fin):
   - VoucherTemplates / VoucherTemplateLines: ردیف‌های آماده (معین، تفصیلی‌ها، شرح، مبلغ اختیاری) برای ساختن سند تکراری.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TABLE trs.BankStatements (
    Id             INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BankStatements PRIMARY KEY,
    BankAccountId  INT           NOT NULL CONSTRAINT FK_BankStatements_Account REFERENCES trs.BankAccounts (Id),
    FromDate       DATE          NOT NULL,
    ToDate         DATE          NOT NULL,
    OpeningBalance DECIMAL(18,0) NOT NULL,
    ClosingBalance DECIMAL(18,0) NOT NULL,
    [Status]       TINYINT       NOT NULL CONSTRAINT DF_BankStatements_Status DEFAULT (1)
                                 CONSTRAINT CK_BankStatements_Status CHECK ([Status] IN (1, 2)),
    Notes          NVARCHAR(500) NULL,
    CreatedBy      INT           NOT NULL,
    CreatedAt      DATETIME2(0)  NOT NULL,
    CONSTRAINT CK_BankStatements_Dates CHECK (FromDate <= ToDate)
);
CREATE INDEX IX_BankStatements_Account ON trs.BankStatements (BankAccountId, ToDate);
GO

CREATE TABLE trs.BankStatementLines (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BankStatementLines PRIMARY KEY,
    StatementId INT           NOT NULL CONSTRAINT FK_BSL_Statement REFERENCES trs.BankStatements (Id) ON DELETE CASCADE,
    RowNo       INT           NOT NULL,
    LineDate    DATE          NOT NULL,
    Description NVARCHAR(300) NULL,
    Reference   NVARCHAR(50)  NULL,
    Deposit     DECIMAL(18,0) NOT NULL CONSTRAINT DF_BSL_Deposit DEFAULT (0),
    Withdrawal  DECIMAL(18,0) NOT NULL CONSTRAINT DF_BSL_Withdrawal DEFAULT (0),
    CONSTRAINT UQ_BSL_Row UNIQUE (StatementId, RowNo),
    CONSTRAINT CK_BSL_Amount CHECK (Deposit >= 0 AND Withdrawal >= 0 AND (Deposit = 0 OR Withdrawal = 0) AND Deposit + Withdrawal > 0)
);
GO

CREATE TABLE trs.BankMatches (
    Id              BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BankMatches PRIMARY KEY,
    BankAccountId   INT          NOT NULL CONSTRAINT FK_BankMatches_Account REFERENCES trs.BankAccounts (Id),
    MatchNo         INT          NOT NULL,
    StatementLineId BIGINT       NULL CONSTRAINT FK_BankMatches_Line REFERENCES trs.BankStatementLines (Id) ON DELETE CASCADE,
    VoucherLineId   BIGINT       NULL CONSTRAINT FK_BankMatches_VoucherLine REFERENCES fin.VoucherLines (Id) ON DELETE CASCADE,
    IsAuto          BIT          NOT NULL CONSTRAINT DF_BankMatches_Auto DEFAULT (0),
    CreatedBy       INT          NOT NULL,
    CreatedAt       DATETIME2(0) NOT NULL,
    CONSTRAINT CK_BankMatches_Side CHECK ((StatementLineId IS NULL AND VoucherLineId IS NOT NULL) OR (StatementLineId IS NOT NULL AND VoucherLineId IS NULL))
);
CREATE UNIQUE INDEX UX_BankMatches_Line ON trs.BankMatches (StatementLineId) WHERE StatementLineId IS NOT NULL;
CREATE UNIQUE INDEX UX_BankMatches_VoucherLine ON trs.BankMatches (VoucherLineId) WHERE VoucherLineId IS NOT NULL;
CREATE INDEX IX_BankMatches_No ON trs.BankMatches (BankAccountId, MatchNo);
GO

/* ---------------- سند الگو ---------------- */
CREATE TABLE fin.VoucherTemplates (
    Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_VoucherTemplates PRIMARY KEY,
    Title       NVARCHAR(150) NOT NULL CONSTRAINT UQ_VoucherTemplates_Title UNIQUE,
    Description NVARCHAR(500) NULL,
    IsActive    BIT           NOT NULL CONSTRAINT DF_VoucherTemplates_Active DEFAULT (1),
    CreatedBy   INT           NOT NULL,
    CreatedAt   DATETIME2(0)  NOT NULL
);
GO

CREATE TABLE fin.VoucherTemplateLines (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_VoucherTemplateLines PRIMARY KEY,
    TemplateId  INT           NOT NULL CONSTRAINT FK_VTL_Template REFERENCES fin.VoucherTemplates (Id) ON DELETE CASCADE,
    RowNo       SMALLINT      NOT NULL,
    AccountId   INT           NOT NULL CONSTRAINT FK_VTL_Account REFERENCES fin.Accounts (Id),
    Detail1Id   INT           NULL CONSTRAINT FK_VTL_D1 REFERENCES fin.DetailAccounts (Id),
    Detail2Id   INT           NULL CONSTRAINT FK_VTL_D2 REFERENCES fin.DetailAccounts (Id),
    Detail3Id   INT           NULL CONSTRAINT FK_VTL_D3 REFERENCES fin.DetailAccounts (Id),
    Detail4Id   INT           NULL CONSTRAINT FK_VTL_D4 REFERENCES fin.DetailAccounts (Id),
    Detail5Id   INT           NULL CONSTRAINT FK_VTL_D5 REFERENCES fin.DetailAccounts (Id),
    Detail6Id   INT           NULL CONSTRAINT FK_VTL_D6 REFERENCES fin.DetailAccounts (Id),
    Description NVARCHAR(500) NULL,
    Debit       DECIMAL(18,0) NOT NULL CONSTRAINT DF_VTL_Debit DEFAULT (0),
    Credit      DECIMAL(18,0) NOT NULL CONSTRAINT DF_VTL_Credit DEFAULT (0),
    CONSTRAINT UQ_VTL_Row UNIQUE (TemplateId, RowNo),
    CONSTRAINT CK_VTL_Amount CHECK (Debit >= 0 AND Credit >= 0 AND (Debit = 0 OR Credit = 0))
);
GO
