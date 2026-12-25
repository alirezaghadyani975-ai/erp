using Erp.Accounting.Application;
using Erp.Accounting.Application.Abstractions;
using Erp.Expenses.Application;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Production.Application;
using Erp.Purchases.Application;
using Erp.Sales.Application;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.Treasury.Application;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Infrastructure;

/// <param name="Entity">نام موجودیت در <see cref="RecordAccess"/>.</param>
public sealed record FormHit(string Title, string Subtitle, string Url, string Entity, long Id);

/// <summary>
/// پیدا کردن فرم با شماره‌اش (جستجوی سراسری): شماره سیستمی همه فرم‌ها، شماره موقت و قطعی سند، شماره فاکتور فروشنده،
/// و سریال یا شناسه صیاد چک. نامزدها با شماره دقیق پیدا و بعد با <see cref="IRecordAccess"/> یکی‌یکی کنترل می‌شوند تا محدوده داده
/// و «فقط اسناد خودش» همان قاعده خود فرم باشد.
/// </summary>
public sealed class FormSearchService(IServiceProvider services, IAccessControl access, IRecordAccess records)
{
    private const int PerForm = 3;

    private T S<T>() where T : notnull => services.GetRequiredService<T>();

    /// <param name="term">یکسان‌شده با PersianText.Normalize.</param>
    public async Task<List<FormHit>> FindAsync(string term, CancellationToken ct)
    {
        var hits = new List<FormHit>();
        void Add(string title, DateOnly date, string? party, string url, string entity, long id) =>
            hits.Add(new FormHit(title, $"{PersianDate.ToPersian(date)}{(party is null ? "" : $" · {party}")}", $"{url}/{id}", entity, id));
        static string No(int n) => n.ToString("000000");

        if (int.TryParse(term, out var n) && n > 0)
        {
            if (access.Has("acc.voucher.view"))
                foreach (var v in await S<IAccountingDbContext>().Vouchers.AsNoTracking().Where(v => v.TempNo == n || v.VoucherNo == n)
                             .OrderByDescending(v => v.VoucherDate).Take(PerForm).Select(v => new { v.Id, v.TempNo, v.VoucherNo, v.VoucherDate, v.Description }).ToListAsync(ct))
                    Add($"سند {v.TempNo}{(v.VoucherNo is int no ? $" (قطعی {no})" : "")}", v.VoucherDate, v.Description, "/vouchers", "Voucher", v.Id);

            var sales = S<ISalesDbContext>();
            if (access.Has(SalesPermissions.InvoiceView))
                foreach (var f in await sales.SalesInvoices.AsNoTracking().Where(f => f.DocNo == n)
                             .Select(f => new { f.Id, f.DocDate, Party = sales.Customers.Where(c => c.Id == f.CustomerId).Select(c => c.DisplayName).FirstOrDefault() }).ToListAsync(ct))
                    Add($"فاکتور فروش {No(n)}", f.DocDate, f.Party, "/sales", "SalesInvoice", f.Id);
            if (access.Has(SalesPermissions.QuoteView))
                foreach (var f in await sales.Quotes.AsNoTracking().Where(f => f.DocNo == n)
                             .Select(f => new { f.Id, f.DocDate, Party = sales.Customers.Where(c => c.Id == f.CustomerId).Select(c => c.DisplayName).FirstOrDefault() }).ToListAsync(ct))
                    Add($"پیش‌فاکتور {No(n)}", f.DocDate, f.Party, "/sales/quotes", "Quote", f.Id);
            if (access.Has(SalesPermissions.OrderView))
                foreach (var f in await sales.Orders.AsNoTracking().Where(f => f.DocNo == n)
                             .Select(f => new { f.Id, f.DocDate, Party = sales.Customers.Where(c => c.Id == f.CustomerId).Select(c => c.DisplayName).FirstOrDefault() }).ToListAsync(ct))
                    Add($"سفارش فروش {No(n)}", f.DocDate, f.Party, "/sales/orders", "SalesOrder", f.Id);
            var buying = S<IPurchasesDbContext>();
            if (access.Has(PurchasePermissions.OrderView))
                foreach (var f in await buying.Orders.AsNoTracking().Where(f => f.DocNo == n)
                             .Select(f => new { f.Id, f.DocDate, Party = buying.Parties.Where(c => c.Id == f.SupplierId).Select(c => c.DisplayName).FirstOrDefault() }).ToListAsync(ct))
                    Add($"سفارش خرید {No(n)}", f.DocDate, f.Party, "/purchases/orders", "PurchaseOrder", f.Id);
            if (access.Has(PurchasePermissions.ImportView))
                foreach (var f in await buying.ImportFiles.AsNoTracking().Where(f => f.DocNo == n)
                             .Select(f => new { f.Id, f.DocDate, Party = buying.Parties.Where(c => c.Id == f.SupplierId).Select(c => c.DisplayName).FirstOrDefault() }).ToListAsync(ct))
                    Add($"پرونده خرید خارجی {No(n)}", f.DocDate, f.Party, "/purchases/imports", "ImportFile", f.Id);
            if (access.Has(PurchasePermissions.RequestView))
                foreach (var f in await buying.Requests.AsNoTracking().Where(f => f.DocNo == n)
                             .Select(f => new { f.Id, f.DocDate, Party = buying.Employees.Where(e => e.Id == f.RequesterId).Select(e => e.Title).FirstOrDefault() }).ToListAsync(ct))
                    Add($"درخواست خرید {No(n)}", f.DocDate, f.Party, "/purchases/requests", "PurchaseRequest", f.Id);
            if (access.Has(PurchasePermissions.InquiryView))
                foreach (var f in await buying.Inquiries.AsNoTracking().Where(f => f.DocNo == n).Select(f => new { f.Id, f.DocDate, f.Description }).ToListAsync(ct))
                    Add($"استعلام قیمت {No(n)}", f.DocDate, f.Description, "/purchases/inquiries", "PurchaseInquiry", f.Id);
            if (access.Has(SalesPermissions.ReturnView))
                foreach (var f in await sales.SalesReturns.AsNoTracking().Where(f => f.DocNo == n).Select(f => new { f.Id, f.DocDate }).ToListAsync(ct))
                    Add($"برگشت از فروش {No(n)}", f.DocDate, null, "/sales/returns", "SalesReturn", f.Id);
            if (access.Has(PurchasePermissions.ReturnView))
                foreach (var f in await S<IPurchasesDbContext>().PurchaseReturns.AsNoTracking().Where(f => f.DocNo == n).Select(f => new { f.Id, f.DocDate }).ToListAsync(ct))
                    Add($"برگشت از خرید {No(n)}", f.DocDate, null, "/purchases/returns", "PurchaseReturn", f.Id);

            var stock = S<IInventoryDbContext>();
            if (access.Has(InventoryPermissions.ReceiptView) || access.Has(InventoryPermissions.IssueView))
                foreach (var d in await stock.StockDocs.AsNoTracking().Where(d => d.DocNo == n)
                             .Select(d => new { d.Id, d.DocDate, d.DocType, Party = stock.Parties.Where(p => p.Id == d.PartyId).Select(p => p.DisplayName).FirstOrDefault() })
                             .OrderByDescending(d => d.DocDate).ToListAsync(ct))
                    Add($"{d.DocType.Title()} {No(n)}", d.DocDate, d.Party, d.DocType.IsReceipt() ? "/inventory/receipts" : "/inventory/issues", "StockDoc", d.Id);
            if (access.Has(InventoryPermissions.CountView))
                foreach (var f in await stock.StockCounts.AsNoTracking().Where(f => f.DocNo == n)
                             .Select(f => new { f.Id, f.DocDate, Warehouse = stock.Warehouses.Where(w => w.Id == f.WarehouseId).Select(w => w.Title).FirstOrDefault() }).ToListAsync(ct))
                    Add($"انبارگردانی {No(n)}", f.DocDate, f.Warehouse, "/inventory/counts", "StockCount", f.Id);

            var cash = S<ITreasuryDbContext>();
            if (access.Has(TreasuryPermissions.ReceiptView))
                foreach (var f in await cash.Receipts.AsNoTracking().Where(f => f.DocNo == n)
                             .Select(f => new { f.Id, f.DocDate, Party = cash.Persons.Where(p => p.Id == f.PersonId).Select(p => p.DisplayName).FirstOrDefault() }).ToListAsync(ct))
                    Add($"دریافت {No(n)}", f.DocDate, f.Party, "/treasury/receipts", "Receipt", f.Id);
            if (access.Has(TreasuryPermissions.PaymentView))
                foreach (var f in await cash.Payments.AsNoTracking().Where(f => f.DocNo == n)
                             .Select(f => new { f.Id, f.DocDate, Party = cash.Persons.Where(p => p.Id == f.PersonId).Select(p => p.DisplayName).FirstOrDefault() }).ToListAsync(ct))
                    Add($"پرداخت {No(n)}", f.DocDate, f.Party, "/treasury/payments", "Payment", f.Id);
            if (access.Has(TreasuryPermissions.TransferView))
                foreach (var f in await cash.Transfers.AsNoTracking().Where(f => f.DocNo == n).Select(f => new { f.Id, f.DocDate }).ToListAsync(ct))
                    Add($"انتقال وجه {No(n)}", f.DocDate, null, "/treasury/transfers", "Transfer", f.Id);
            if (access.Has(TreasuryPermissions.ImprestView))
                foreach (var f in await cash.ImprestSettlements.AsNoTracking().Where(f => f.DocNo == n).Select(f => new { f.Id, f.DocDate }).ToListAsync(ct))
                    Add($"صورت‌هزینه تنخواه {No(n)}", f.DocDate, null, "/treasury/imprest", "ImprestSettlement", f.Id);
            if (access.Has(AccountingPermissions.BudgetView))
                foreach (var f in await S<IAccountingDbContext>().BudgetChanges.AsNoTracking().Where(f => f.DocNo == n).Select(f => new { f.Id, f.DocDate, Budget = S<IAccountingDbContext>().Budgets.Where(b => b.Id == f.BudgetId).Select(b => b.Title).FirstOrDefault() }).ToListAsync(ct))
                    Add($"اصلاحیه بودجه {No(n)}", f.DocDate, f.Budget, "/budgets/changes", "BudgetChange", f.Id);
            if (access.Has(ProductionPermissions.OrderView))
                foreach (var f in await S<IProductionDbContext>().WorkOrders.AsNoTracking().Where(f => f.DocNo == n).Select(f => new { f.Id, f.DocDate }).ToListAsync(ct))
                    Add($"دستور تولید {No(n)}", f.DocDate, null, "/production/orders", "WorkOrder", f.Id);
            if (access.Has(ProductionPermissions.ReportView))
                foreach (var f in await S<IProductionDbContext>().Reports.AsNoTracking().Where(f => f.DocNo == n).Select(f => new { f.Id, f.ReportDate }).ToListAsync(ct))
                    Add($"گزارش تولید {No(n)}", f.ReportDate, null, "/production/reports", "ProductionReport", f.Id);

            var custom = S<Erp.Forms.Application.IFormsDbContext>();
            foreach (var f in await (from r in custom.Records.AsNoTracking() join d in custom.Forms on r.FormId equals d.Id where r.RecordNo == n orderby r.RecordDate descending
                                     select new { r.Id, r.RecordDate, r.CreatedByName, d.Code, d.Title }).Take(20).ToListAsync(ct))
                if (access.Has(FormPermission.Of(f.Code, "view"))) Add($"{f.Title} {No(n)}", f.RecordDate, f.CreatedByName, $"/f/{f.Code}", "FormRecord", f.Id);
        }

        // شماره فاکتور فروشنده متن است و می‌تواند حرف هم داشته باشد
        var purchases = S<IPurchasesDbContext>();
        if (access.Has(PurchasePermissions.InvoiceView))
            foreach (var f in await purchases.PurchaseInvoices.AsNoTracking().Where(f => f.DocNo == n || f.InvoiceNo == term).OrderByDescending(f => f.DocDate).Take(PerForm)
                         .Select(f => new { f.Id, f.DocNo, f.DocDate, f.InvoiceNo, Party = purchases.Parties.Where(p => p.Id == f.SupplierId).Select(p => p.DisplayName).FirstOrDefault() }).ToListAsync(ct))
                Add($"فاکتور خرید {No(f.DocNo)}{(f.InvoiceNo is null ? "" : $" (فروشنده {f.InvoiceNo})")}", f.DocDate, f.Party, "/purchases", "PurchaseInvoice", f.Id);
        if (access.Has(InventoryPermissions.LotView))
        {
            var inventory = S<IInventoryDbContext>();
            foreach (var l in await inventory.Lots.AsNoTracking().Where(l => l.LotNo == term && !l.IsLegacy).OrderByDescending(l => l.Id).Take(PerForm)
                         .Select(l => new { l.Id, l.LotNo, l.CreatedAt, Item = inventory.Items.Where(i => i.Id == l.ItemId).Select(i => i.Title).FirstOrDefault() }).ToListAsync(ct))
                Add($"سری {l.LotNo}", DateOnly.FromDateTime(l.CreatedAt.ToLocalTime()), l.Item, "/inventory/lots", "Lot", l.Id);
        }
        var assets = S<Erp.Assets.Application.IAssetsDbContext>();
        if (access.Has(Erp.Assets.Application.AssetPermissions.View))
            foreach (var a in await assets.Assets.AsNoTracking().Where(a => a.Code == term || a.SerialNo == term).Take(PerForm)
                         .Select(a => new { a.Id, a.Code, a.Title, Date = assets.Docs.Where(d => d.AssetId == a.Id && d.Kind == Erp.Assets.Domain.AssetDocKind.Acquire).Select(d => d.DocDate).FirstOrDefault() }).ToListAsync(ct))
                Add($"دارایی {a.Code}", a.Date, a.Title, "/assets", "Asset", a.Id);
        var expenses = S<IExpensesDbContext>();
        if (access.Has(ExpensePermissions.View))
            foreach (var f in await expenses.ExpenseInvoices.AsNoTracking().Where(f => f.DocNo == n || f.InvoiceNo == term).OrderByDescending(f => f.DocDate).Take(PerForm)
                         .Select(f => new { f.Id, f.DocNo, f.DocDate, f.InvoiceNo, Party = expenses.Suppliers.Where(p => p.Id == f.SupplierId).Select(p => p.DisplayName).FirstOrDefault() }).ToListAsync(ct))
                Add($"شناسایی هزینه {No(f.DocNo)}{(f.InvoiceNo is null ? "" : $" (فروشنده {f.InvoiceNo})")}", f.DocDate, f.Party, "/expenses", "ExpenseInvoice", f.Id);

        if (term.Length >= 3) await ChequesAsync(term, Add, ct);

        var allowed = new List<FormHit>();
        foreach (var hit in hits)
        {
            try { await records.DemandAsync(hit.Entity, hit.Id, RecordAction.View, ct); allowed.Add(hit); }
            catch (Exception ex) when (ex is ForbiddenException or NotFoundException) { }
        }
        return allowed;
    }

    /// <summary>چک با سریال یا شناسه صیاد؛ فرم دریافت یا پرداختش باز می‌شود.</summary>
    private async Task ChequesAsync(string term, Action<string, DateOnly, string?, string, string, long> add, CancellationToken ct)
    {
        var db = S<ITreasuryDbContext>();
        if (access.Has(TreasuryPermissions.ReceiptView))
            foreach (var c in await (from q in db.ReceivedCheques.AsNoTracking()
                                     join l in db.ReceiptLines on q.ReceiptLineId equals l.Id
                                     where q.SerialNo == term || q.SayadId == term
                                     orderby q.DueDate descending
                                     select new { l.ReceiptId, q.SerialNo, q.DueDate, Party = db.Persons.Where(p => p.Id == q.PersonId).Select(p => p.DisplayName).FirstOrDefault() })
                         .Take(PerForm).ToListAsync(ct))
                add($"چک دریافتنی {c.SerialNo}", c.DueDate, c.Party, "/treasury/receipts", "Receipt", c.ReceiptId);
        if (access.Has(TreasuryPermissions.PaymentView))
            foreach (var c in await (from q in db.IssuedCheques.AsNoTracking()
                                     join l in db.PaymentLines on q.PaymentLineId equals l.Id
                                     where q.SerialNo == term || q.SayadId == term
                                     orderby q.DueDate descending
                                     select new { l.PaymentId, q.SerialNo, q.DueDate, Party = db.Persons.Where(p => p.Id == q.PersonId).Select(p => p.DisplayName).FirstOrDefault() })
                         .Take(PerForm).ToListAsync(ct))
                add($"چک پرداختنی {c.SerialNo}", c.DueDate, c.Party, "/treasury/payments", "Payment", c.PaymentId);
    }
}
