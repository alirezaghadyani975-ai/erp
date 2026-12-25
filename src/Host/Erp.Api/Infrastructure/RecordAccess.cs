using Erp.Accounting.Domain.Vouchers;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;

namespace Erp.Api.Infrastructure;

/// <summary>
/// دسترسی به رکورد با نام موجودیت: خود فرم از سرویسش خوانده می‌شود تا مجوز مشاهده، محدوده داده (صندوق/بانک/انبار/سال مالی)
/// و «فقط اسناد خودش» همان‌جا کنترل شود. فرم تازه‌ای که تاریخچه یا پیوست دارد به <see cref="LoadAsync"/> اضافه شود.
/// </summary>
public sealed class RecordAccess(IAccessControl access, IServiceProvider services) : IRecordAccess
{
    public async Task DemandAsync(string entity, long id, RecordAction action, CancellationToken ct)
    {
        var (prefix, locked) = await LoadAsync(entity, id, ct);
        if (action == RecordAction.View) return;

        var allowed = action == RecordAction.Attach
            ? access.Has($"{prefix}.create") || access.Has($"{prefix}.edit")
            : access.Has($"{prefix}.edit");
        // عملیات چک مجوز ایجاد و اصلاح ندارد؛ حذف عملیات ملاک است
        if (entity == "ChequeOperation") allowed = access.Has($"{prefix}.delete");
        if (!allowed && !access.IsSystemAdmin)
            throw new ForbiddenException(action == RecordAction.Attach ? "برای پیوست فایل، مجوز ثبت یا اصلاح همین فرم لازم است." : "برای حذف پیوست، مجوز اصلاح همین فرم لازم است.");
        if (locked is not null && (action == RecordAction.Detach || locked.Value.AlsoAttach)) throw new DomainException(locked.Value.Reason);
    }

    /// <summary>پیشوند مجوز فرم و علت قفل بودن پیوست‌هایش (اگر هست).</summary>
    private async Task<(string Prefix, (string Reason, bool AlsoAttach)? Locked)> LoadAsync(string entity, long id, CancellationToken ct)
    {
        T S<T>() where T : notnull => services.GetRequiredService<T>();
        switch (entity)
        {
            case "Voucher":
                var v = await S<Erp.Accounting.Application.Vouchers.VoucherService>().GetAsync(id, ct);
                return ("acc.voucher", v.SourceDocType is not null ? ("این سند خودکار است؛ فایل را به فرم مبدأ آن پیوست کنید.", true)
                    : v.Status is VoucherStatus.Permanent or VoucherStatus.Void ? ("پیوست سند دائم یا باطل حذف نمی‌شود.", false) : null);
            case "Receipt": await S<Erp.Treasury.Application.ReceiptService>().GetAsync(id, ct); return ("trs.receipt", null);
            case "Payment": await S<Erp.Treasury.Application.PaymentService>().GetAsync(id, ct); return ("trs.payment", null);
            case "Transfer": await S<Erp.Treasury.Application.TransferService>().GetAsync(id, ct); return ("trs.transfer", null);
            case "ImprestSettlement": await S<Erp.Treasury.Application.ImprestSettlementService>().GetAsync(id, ct); return ("trs.imprest", null);
            case "ChequeOperation":
                var c = await S<Erp.Treasury.Application.ChequeOperationService>().GetAsync(id, ct);
                return (c.Side == Erp.Treasury.Domain.ChequeSide.Receivable ? "trs.chequein" : "trs.chequeout", null);
            case "Guarantee": await S<Erp.Treasury.Application.GuaranteeService>().GetAsync(id, ct); return ("trs.guarantee", null);
            case "ExpenseInvoice": await S<Erp.Expenses.Application.ExpenseInvoiceService>().GetAsync(id, ct); return ("exp.invoice", null);
            case "SalesInvoice": await S<Erp.Sales.Application.SalesInvoiceService>().GetAsync(id, ct); return ("sls.invoice", null);
            case "Quote": await S<Erp.Sales.Application.QuoteService>().GetAsync(id, ct); return ("sls.quote", null);
            case "SalesOrder": access.Demand(Erp.Sales.Application.SalesPermissions.OrderView); await S<Erp.Sales.Application.SalesOrderService>().GetAsync(id, ct); return ("sls.order", null);
            case "PurchaseRequest": await S<Erp.Purchases.Application.PurchaseRequestService>().GetAsync(id, ct); return ("pur.request", null);
            case "PurchaseInquiry": access.Demand(Erp.Purchases.Application.PurchasePermissions.InquiryView); await S<Erp.Purchases.Application.PurchaseInquiryService>().GetAsync(id, ct); return ("pur.inquiry", null);
            case "PurchaseOrder": await S<Erp.Purchases.Application.PurchaseOrderService>().GetAsync(id, ct); return ("pur.order", null);
            case "ImportFile": await S<Erp.Purchases.Application.ImportFileService>().GetAsync(id, ct); return ("pur.import", null);
            case "PriceList": await S<Erp.Sales.Application.PriceListService>().GetAsync((int)id, ct); return ("sls.pricelist", null);
            case "SalesReturn": await S<Erp.Sales.Application.SalesReturnService>().GetAsync(id, ct); return ("sls.return", null);
            case "PurchaseInvoice": await S<Erp.Purchases.Application.PurchaseInvoiceService>().GetAsync(id, ct); return ("pur.invoice", null);
            case "PurchaseReturn": await S<Erp.Purchases.Application.PurchaseReturnService>().GetAsync(id, ct); return ("pur.return", null);
            case "StockDoc":
                var d = await S<Erp.Inventory.Application.StockDocService>().GetAsync(id, ct);
                return (Erp.Inventory.Application.InventoryPermissions.Prefix(d.Type), null);
            case "Lot": access.Demand(Erp.Inventory.Application.InventoryPermissions.LotView); return ("inv.lot", null);
            case "StockCount":
                var count = await S<Erp.Inventory.Application.StockCountService>().GetAsync(id, ct);
                return ("inv.count", count.Status == Erp.Inventory.Domain.StockCountStatus.Closed ? ("پیوست انبارگردانی بسته‌شده حذف نمی‌شود.", false) : null);
            case "Asset": await S<Erp.Assets.Application.AssetService>().GetAsync((int)id, ct); return ("ast.asset", null);
            case "Bom": await S<Erp.Production.Application.BomService>().GetAsync((int)id, ct); return ("prd.bom", null);
            case "Budget": await S<Erp.Accounting.Application.Budgets.BudgetService>().GetAsync((int)id, ct); return ("acc.budget", null);
            case "BudgetChange":
                var change = await S<Erp.Accounting.Application.Budgets.BudgetChangeService>().GetAsync((int)id, ct);
                return ("acc.budget", change.Status == Erp.Accounting.Domain.Budgets.BudgetChangeStatus.Approved ? ("پیوست اصلاحیه تأییدشده حذف نمی‌شود.", false) : null);
            case "WorkOrder": await S<Erp.Production.Application.WorkOrderService>().GetAsync(id, ct); return ("prd.order", null);
            case "ProductionReport": await S<Erp.Production.Application.ProductionReportService>().GetAsync(id, ct); return ("prd.report", null);
            case "Employee": await S<Erp.Personnel.Application.EmployeeService>().GetAsync((int)id, ct); return ("hr.employee", null);
            case "OrgUnit" or "Position" or "Assignment" or "Substitute": access.Demand(Erp.Personnel.Application.PersonnelPermissions.OrgView); return ("hr.org", null);
            case "FormRecord": return ($"ff.{(await S<Erp.Forms.Application.FormRecordService>().GetAsync(id, ct)).Form.Code}", null);
            case "CustomForm": access.Demand(Erp.Forms.Application.FormsPermissions.Design); return ("frm.design", null);
            case "Decree": await S<Erp.Payroll.Application.DecreeService>().GetAsync((int)id, ct); return ("pay.decree", null);
            case "PayRun": await S<Erp.Payroll.Application.PayRunService>().GetAsync((int)id, ct); return ("pay.run", null);
            case "Person": await S<Erp.BaseData.Application.Persons.PersonService>().GetAsync((int)id, ct); return ("base.person", null);
            case "CostCenter": await S<Erp.Costing.Application.Centers.CostCenterService>().GetAsync((int)id, ct); return ("cost.center", null);
            default: throw new ForbiddenException("این مورد فقط از گزارش «لاگ تغییرات» دیده می‌شود.");
        }
    }
}
