/* =====================================================================
   40 - سند انبار در دوره مالی بسته یا قفل

   قاعده: سند انبار هم مثل سند حسابداری فقط در سال و ماه مالی باز ثبت، اصلاح یا حذف می‌شود. کنترل اصلی در StockDocService
   است و این دو تریگر پشتیبان آن‌اند. نوشتن بها (UnitCost و Amount) از محاسبه بهای تمام‌شده شامل این قاعده نیست.
   سندهایی که پیش از این در دوره قفل ثبت شده‌اند دست نمی‌خورند.
   ===================================================================== */
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
GO

CREATE TRIGGER inv.trg_StockDocs_Period ON inv.StockDocs AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted)
       AND NOT (UPDATE(DocDate) OR UPDATE(WarehouseId) OR UPDATE(PartyId))
        RETURN;

    IF EXISTS (SELECT 1
               FROM (SELECT DocDate FROM inserted UNION SELECT DocDate FROM deleted) x
               JOIN fin.FiscalYears y ON x.DocDate BETWEEN y.StartDate AND y.EndDate
               LEFT JOIN fin.FiscalPeriods p ON p.FiscalYearId = y.Id AND x.DocDate BETWEEN p.StartDate AND p.EndDate
               WHERE y.[Status] <> 1 OR p.[Status] <> 1)
        THROW 50345, N'سال یا دوره مالی تاریخ سند انبار باز نیست.', 1;
END;
GO

CREATE TRIGGER inv.trg_StockDocLines_Period ON inv.StockDocLines AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM inserted)
       AND NOT (UPDATE(DocId) OR UPDATE(ItemId) OR UPDATE(Quantity) OR UPDATE(SourceLineId) OR UPDATE(CostFactorId)
                OR UPDATE(CostCenterId) OR UPDATE(EnteredPrice))
        RETURN;  -- فقط نوشتن بها

    -- حذف کامل سند: سربرگ دیگر نیست و تریگر سربرگ رسیدگی می‌کند
    IF EXISTS (SELECT 1
               FROM (SELECT DocId FROM inserted UNION SELECT DocId FROM deleted) x
               JOIN inv.StockDocs d ON d.Id = x.DocId
               JOIN fin.FiscalYears y ON d.DocDate BETWEEN y.StartDate AND y.EndDate
               LEFT JOIN fin.FiscalPeriods p ON p.FiscalYearId = y.Id AND d.DocDate BETWEEN p.StartDate AND p.EndDate
               WHERE y.[Status] <> 1 OR p.[Status] <> 1)
        THROW 50345, N'سال یا دوره مالی تاریخ سند انبار باز نیست.', 1;
END;
GO
