using System.Globalization;
using Erp.Forms.Domain;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Forms.Application;

/// <summary>یک رکورد که فرایند رویش اجرا می‌شود، با فیلدهایی که شرط‌ها و متن‌ها می‌بینند.</summary>
public sealed record SubjectData(string Entity, long Id, string Title, string Url, DateOnly Date, int No, int CreatedBy, string? CreatedByName, FormDefinition Definition, FormValues Values)
{
    public Dictionary<string, string?> Extra(string? user, string? requester, DateOnly today) => new()
    {
        ["NO"] = No.ToString("000000"), ["TITLE"] = Title, ["DATE"] = PersianDate.ToPersian(Date), ["USER"] = user, ["REQUESTER"] = requester ?? CreatedByName, ["TODAY"] = PersianDate.ToPersian(today),
    };
}

/// <summary>
/// فرم‌های خود برنامه که فرایند رویشان می‌نشیند. فیلدها فقط‌خواندنی و با یک SQL ثابت خوانده می‌شوند؛ کلیدها در طرح فرایندها ذخیره می‌شوند و عوض نشوند.
/// فرم تازه = یک مورد در همین فهرست.
/// </summary>
/// <param name="Gate">کاری که تا تأیید فرایند بسته می‌ماند (IProcessGate آن را صدا می‌زند)؛ خالی = ندارد.</param>
/// <param name="Permission">مجوز دیدن فرم.</param>
public sealed record BuiltInSubject(string Entity, string Title, string Url, string Permission, string? Gate, FormDefinition Definition, string Sql)
{
    private static FormDefinition Fields(params (int No, FieldType Type, string Title)[] fields)
    {
        var d = new FormDefinition { LastKey = fields.Max(f => f.No) };
        foreach (var (no, type, title) in fields) d.Fields.Add(new FormField { Key = $"F{no}", Type = type, Title = title, Decimals = type == FieldType.Number ? 2 : 0, InList = no <= 3, Width = type == FieldType.LongText ? 12 : 6 });
        return d;
    }

    // ستون‌ها: DocNo، DocDate، CreatedBy و F1، F2، ...؛ عنوان مرجع F1_T
    public static readonly IReadOnlyList<BuiltInSubject> All =
    [
        new("Quote", "پیش‌فاکتور", "/sales/quotes", "sls.quote.view", "صدور فاکتور فروش از روی پیش‌فاکتور",
            Fields((1, FieldType.Person, "مشتری"), (2, FieldType.Amount, "مبلغ کل"), (3, FieldType.Number, "درصد تخفیف"), (4, FieldType.Amount, "تخفیف"), (5, FieldType.Date, "اعتبار تا"),
                (6, FieldType.Number, "تعداد ردیف"), (7, FieldType.Amount, "بدهی فعلی مشتری"), (8, FieldType.YesNo, "فاکتور شده"), (9, FieldType.LongText, "شرح")),
            """
            SELECT q.DocNo, q.DocDate, q.CreatedBy, q.CustomerId AS F1, p.DisplayName AS F1_T, q.GrossAmount - q.DiscountAmount + q.VatAmount AS F2,
                   CASE WHEN q.GrossAmount = 0 THEN 0 ELSE ROUND(100 * q.DiscountAmount / q.GrossAmount, 2) END AS F3, q.DiscountAmount AS F4, q.ValidUntil AS F5,
                   (SELECT COUNT(*) FROM sls.QuoteLines l WHERE l.QuoteId = q.Id) AS F6, (SELECT x.Balance FROM sls.vCustomerExposure x WHERE x.PersonId = q.CustomerId) AS F7,
                   CASE WHEN EXISTS (SELECT 1 FROM sls.SalesInvoices i WHERE i.QuoteId = q.Id) THEN 1 ELSE 0 END AS F8, q.[Description] AS F9
            FROM sls.Quotes q JOIN base.Persons p ON p.Id = q.CustomerId WHERE q.Id = @id
            """),
        new("SalesOrder", "سفارش فروش", "/sales/orders", "sls.order.view", "حواله فروش و فاکتور از روی سفارش",
            Fields((1, FieldType.Person, "مشتری"), (2, FieldType.Amount, "مبلغ کل"), (3, FieldType.Number, "درصد تخفیف"), (4, FieldType.Date, "تاریخ تحویل"), (5, FieldType.Number, "تعداد ردیف"),
                (6, FieldType.Amount, "بدهی فعلی مشتری"), (7, FieldType.Number, "شماره پیش‌فاکتور"), (8, FieldType.LongText, "شرح")),
            """
            SELECT o.DocNo, o.DocDate, o.CreatedBy, o.CustomerId AS F1, p.DisplayName AS F1_T, o.GrossAmount - o.DiscountAmount + o.VatAmount AS F2,
                   CASE WHEN o.GrossAmount = 0 THEN 0 ELSE ROUND(100 * o.DiscountAmount / o.GrossAmount, 2) END AS F3, o.DeliveryDate AS F4, (SELECT COUNT(*) FROM sls.OrderLines l WHERE l.OrderId = o.Id) AS F5,
                   (SELECT x.Balance FROM sls.vCustomerExposure x WHERE x.PersonId = o.CustomerId) AS F6, (SELECT q.DocNo FROM sls.Quotes q WHERE q.Id = o.QuoteId) AS F7, o.[Description] AS F8
            FROM sls.Orders o JOIN base.Persons p ON p.Id = o.CustomerId WHERE o.Id = @id
            """),
        new("SalesInvoice", "فاکتور فروش", "/sales", "sls.invoice.view", null,
            Fields((1, FieldType.Person, "مشتری"), (2, FieldType.Amount, "مبلغ کل"), (3, FieldType.Number, "درصد تخفیف"), (4, FieldType.Amount, "تخفیف"), (5, FieldType.Date, "سررسید"),
                (6, FieldType.Amount, "وصول‌شده"), (7, FieldType.Amount, "مانده"), (8, FieldType.LongText, "شرح")),
            """
            SELECT i.DocNo, i.DocDate, i.CreatedBy, i.CustomerId AS F1, p.DisplayName AS F1_T, v.Total AS F2, CASE WHEN i.GrossAmount = 0 THEN 0 ELSE ROUND(100 * i.DiscountAmount / i.GrossAmount, 2) END AS F3,
                   i.DiscountAmount AS F4, i.DueDate AS F5, v.Settled AS F6, v.Total - v.Returned - v.Settled AS F7, i.[Description] AS F8
            FROM sls.SalesInvoices i JOIN base.Persons p ON p.Id = i.CustomerId JOIN trs.vInvoices v ON v.Kind = 1 AND v.Id = i.Id WHERE i.Id = @id
            """),
        new("SalesReturn", "برگشت از فروش", "/sales/returns", "sls.return.view", null,
            Fields((1, FieldType.Person, "مشتری"), (2, FieldType.Amount, "مبلغ"), (3, FieldType.Number, "شماره فاکتور"), (4, FieldType.LongText, "شرح")),
            """
            SELECT r.DocNo, r.DocDate, r.CreatedBy, i.CustomerId AS F1, p.DisplayName AS F1_T, r.GrossAmount - r.DiscountAmount + r.VatAmount AS F2, i.DocNo AS F3, r.[Description] AS F4
            FROM sls.SalesReturns r JOIN sls.SalesInvoices i ON i.Id = r.InvoiceId JOIN base.Persons p ON p.Id = i.CustomerId WHERE r.Id = @id
            """),
        new("PurchaseRequest", "درخواست خرید", "/purchases/requests", "pur.request.view", "استعلام و سفارش خرید از روی درخواست",
            Fields((1, FieldType.Text, "درخواست‌کننده"), (2, FieldType.CostCenter, "مرکز هزینه"), (3, FieldType.Date, "تاریخ نیاز"), (4, FieldType.Number, "تعداد ردیف"), (5, FieldType.Amount, "برآورد با آخرین فی خرید"), (6, FieldType.LongText, "شرح")),
            """
            SELECT r.DocNo, r.DocDate, r.CreatedBy, p.DisplayName AS F1, r.CenterId AS F2, c.Title AS F2_T, r.NeededBy AS F3, (SELECT COUNT(*) FROM pur.RequestLines l WHERE l.RequestId = r.Id) AS F4,
                   (SELECT ISNULL(SUM(ROUND(l.Quantity * x.UnitPrice, 0)), 0) FROM pur.RequestLines l
                    CROSS APPLY (SELECT TOP (1) v.UnitPrice FROM pur.PurchaseInvoiceLines v JOIN pur.PurchaseInvoices i ON i.Id = v.InvoiceId WHERE v.ItemId = l.ItemId ORDER BY i.DocDate DESC, i.DocNo DESC) x
                    WHERE l.RequestId = r.Id) AS F5, r.[Description] AS F6
            FROM pur.Requests r LEFT JOIN hr.Employees e ON e.Id = r.RequesterId LEFT JOIN base.Persons p ON p.Id = e.PersonId LEFT JOIN cost.CostCenters c ON c.Id = r.CenterId WHERE r.Id = @id
            """),
        new("PurchaseInquiry", "استعلام قیمت خرید", "/purchases/inquiries", "pur.inquiry.view", "سفارش خرید از روی استعلام",
            Fields((1, FieldType.Number, "تعداد ردیف"), (2, FieldType.Number, "تعداد فروشنده"), (3, FieldType.Amount, "جمع فروشنده‌های انتخاب‌شده"), (4, FieldType.Number, "ردیف‌های بی‌انتخاب"), (5, FieldType.LongText, "شرح")),
            """
            SELECT q.DocNo, q.DocDate, q.CreatedBy, (SELECT COUNT(*) FROM pur.InquiryLines l WHERE l.InquiryId = q.Id) AS F1, (SELECT COUNT(*) FROM pur.InquiryOffers o WHERE o.InquiryId = q.Id) AS F2,
                   (SELECT ISNULL(SUM(ROUND(l.Quantity * x.UnitPrice, 0)), 0) FROM pur.InquiryLines l JOIN pur.InquiryOffers o ON o.InquiryId = l.InquiryId AND o.SupplierId = l.WinnerId
                    JOIN pur.InquiryPrices x ON x.OfferId = o.Id AND x.LineRowNo = l.RowNo WHERE l.InquiryId = q.Id) AS F3,
                   (SELECT COUNT(*) FROM pur.InquiryLines l WHERE l.InquiryId = q.Id AND l.WinnerId IS NULL) AS F4, q.[Description] AS F5
            FROM pur.Inquiries q WHERE q.Id = @id
            """),
        new("PurchaseOrder", "سفارش خرید", "/purchases/orders", "pur.order.view", "رسید خرید از روی سفارش",
            Fields((1, FieldType.Person, "فروشنده"), (2, FieldType.Amount, "مبلغ کل"), (3, FieldType.Date, "تاریخ تحویل"), (4, FieldType.Number, "تعداد ردیف"), (5, FieldType.Text, "انبار"), (6, FieldType.LongText, "شرح")),
            """
            SELECT o.DocNo, o.DocDate, o.CreatedBy, o.SupplierId AS F1, p.DisplayName AS F1_T, ROUND((o.GrossAmount - o.DiscountAmount + o.VatAmount) * ISNULL(o.ExchangeRate, 1), 0) AS F2, o.DeliveryDate AS F3,
                   (SELECT COUNT(*) FROM pur.OrderLines l WHERE l.OrderId = o.Id) AS F4, w.Title AS F5, o.[Description] AS F6
            FROM pur.Orders o JOIN base.Persons p ON p.Id = o.SupplierId JOIN inv.Warehouses w ON w.Id = o.WarehouseId WHERE o.Id = @id
            """),
        new("ImportFile", "پرونده خرید خارجی", "/purchases/imports", "pur.import.view", "ورود کالا به انبار",
            Fields((1, FieldType.Person, "فروشنده"), (2, FieldType.Amount, "مبلغ فاکتور (ریال)"), (3, FieldType.Number, "مبلغ ارزی"), (4, FieldType.Text, "ارز"), (5, FieldType.Amount, "جمع هزینه‌ها"), (6, FieldType.Text, "ثبت سفارش"), (7, FieldType.LongText, "شرح")),
            """
            SELECT f.DocNo, f.DocDate, f.CreatedBy, f.SupplierId AS F1, p.DisplayName AS F1_T, ROUND(f.Amount * ISNULL(f.ExchangeRate, 0), 0) AS F2, f.Amount AS F3, c.Title AS F4,
                   (SELECT ISNULL(SUM(x.Amount), 0) FROM pur.ImportCosts x WHERE x.FileId = f.Id) AS F5, f.RegistrationNo AS F6, f.[Description] AS F7
            FROM pur.ImportFiles f JOIN base.Persons p ON p.Id = f.SupplierId JOIN base.Currencies c ON c.Id = f.CurrencyId WHERE f.Id = @id
            """),
        new("Budget", "بودجه", "/budgets", "acc.budget.view", "تصویب بودجه",
            Fields((1, FieldType.Text, "عنوان"), (2, FieldType.Text, "سال مالی"), (3, FieldType.Number, "جمع ردیف‌ها"), (4, FieldType.LongText, "شرح")),
            """
            SELECT b.Id, CAST(b.CreatedAt AS DATE), b.CreatedBy, b.Title AS F1, y.Title AS F2,
                   (SELECT SUM(l.M1 + l.M2 + l.M3 + l.M4 + l.M5 + l.M6 + l.M7 + l.M8 + l.M9 + l.M10 + l.M11 + l.M12) FROM fin.BudgetLines l WHERE l.BudgetId = b.Id) AS F3, b.[Description] AS F4
            FROM fin.Budgets b JOIN fin.FiscalYears y ON y.Id = b.FiscalYearId WHERE b.Id = @id
            """),
        new("BudgetChange", "اصلاحیه بودجه", "/budgets/changes", "acc.budget.view", "تأیید اصلاحیه بودجه",
            Fields((1, FieldType.Text, "بودجه"), (2, FieldType.Text, "نوع"), (3, FieldType.Number, "مبلغ"), (4, FieldType.LongText, "شرح")),
            """
            SELECT c.DocNo, c.DocDate, c.CreatedBy, b.Title AS F1, CASE c.Kind WHEN 1 THEN N'متمم' ELSE N'جابه‌جایی' END AS F2,
                   CASE c.Kind WHEN 1 THEN (SELECT SUM(l.Amount) FROM fin.BudgetChangeLines l WHERE l.ChangeId = c.Id) ELSE (SELECT SUM(l.Amount) FROM fin.BudgetChangeLines l WHERE l.ChangeId = c.Id AND l.Amount > 0) END AS F3, c.[Description] AS F4
            FROM fin.BudgetChanges c JOIN fin.Budgets b ON b.Id = c.BudgetId WHERE c.Id = @id
            """),
        new("WorkOrder", "دستور تولید", "/production/orders", "prd.order.view", "آزادسازی دستور تولید",
            Fields((1, FieldType.Text, "محصول"), (2, FieldType.Number, "مقدار"), (3, FieldType.Date, "شروع"), (4, FieldType.Date, "موعد"), (5, FieldType.Text, "انبار محصول"), (6, FieldType.LongText, "شرح")),
            """
            SELECT o.DocNo, o.DocDate, o.CreatedBy, CONCAT(i.Code, N' ', i.Title) AS F1, o.Quantity AS F2, o.StartDate AS F3, o.DueDate AS F4, w.Title AS F5, o.[Description] AS F6
            FROM prd.WorkOrders o JOIN inv.Items i ON i.Id = o.ProductId JOIN inv.Warehouses w ON w.Id = o.OutputWarehouseId WHERE o.Id = @id
            """),
        new("PurchaseInvoice", "فاکتور خرید", "/purchases", "pur.invoice.view", "تسویه و پرداخت فاکتور",
            Fields((1, FieldType.Person, "فروشنده"), (2, FieldType.Amount, "مبلغ کل"), (3, FieldType.Text, "شماره فاکتور فروشنده"), (4, FieldType.Amount, "پرداخت‌شده"), (5, FieldType.Amount, "مانده"), (6, FieldType.LongText, "شرح")),
            """
            SELECT i.DocNo, i.DocDate, i.CreatedBy, i.SupplierId AS F1, p.DisplayName AS F1_T, i.GrossAmount - i.DiscountAmount + i.VatAmount AS F2, i.InvoiceNo AS F3, ISNULL(v.Settled, 0) AS F4, ISNULL(v.Total - v.Returned - v.Settled, 0) AS F5, i.[Description] AS F6
            FROM pur.PurchaseInvoices i JOIN base.Persons p ON p.Id = i.SupplierId LEFT JOIN trs.vInvoices v ON v.Kind = 2 AND v.Id = i.Id WHERE i.Id = @id
            """),
        new("ExpenseInvoice", "شناسایی هزینه", "/expenses", "exp.invoice.view", "تسویه و پرداخت فاکتور هزینه",
            Fields((1, FieldType.Person, "فروشنده"), (2, FieldType.Amount, "مبلغ کل"), (3, FieldType.Text, "شماره فاکتور"), (4, FieldType.Amount, "پرداخت‌شده"), (5, FieldType.Amount, "مانده"), (6, FieldType.CostCenter, "مرکز هزینه (ردیف اول)"), (7, FieldType.LongText, "شرح")),
            """
            SELECT i.DocNo, i.DocDate, i.CreatedBy, i.SupplierId AS F1, p.DisplayName AS F1_T, v.Total AS F2, i.InvoiceNo AS F3, v.Settled AS F4, v.Total - v.Returned - v.Settled AS F5,
                   l.CostCenterId AS F6, c.Title AS F6_T, i.[Description] AS F7
            FROM exp.ExpenseInvoices i JOIN base.Persons p ON p.Id = i.SupplierId JOIN trs.vInvoices v ON v.Kind = 3 AND v.Id = i.Id
            OUTER APPLY (SELECT TOP (1) x.CostCenterId FROM exp.ExpenseInvoiceLines x WHERE x.InvoiceId = i.Id ORDER BY x.RowNo) l LEFT JOIN cost.CostCenters c ON c.Id = l.CostCenterId
            WHERE i.Id = @id
            """),
        new("Payment", "پرداخت", "/treasury/payments", "trs.payment.view", null,
            Fields((1, FieldType.Person, "پرداخت به"), (2, FieldType.Amount, "مبلغ"), (3, FieldType.Text, "نوع پرداخت"), (4, FieldType.LongText, "شرح")),
            """
            SELECT x.DocNo, x.DocDate, x.CreatedBy, x.PersonId AS F1, p.DisplayName AS F1_T, ISNULL((SELECT SUM(l.Amount) FROM trs.PaymentLines l WHERE l.PaymentId = x.Id), 0) AS F2, t.Title AS F3, x.[Description] AS F4
            FROM trs.Payments x LEFT JOIN base.Persons p ON p.Id = x.PersonId LEFT JOIN trs.TransactionTypes t ON t.Id = x.TypeId WHERE x.Id = @id
            """),
        new("Receipt", "دریافت", "/treasury/receipts", "trs.receipt.view", null,
            Fields((1, FieldType.Person, "دریافت از"), (2, FieldType.Amount, "مبلغ"), (3, FieldType.Text, "نوع دریافت"), (4, FieldType.LongText, "شرح")),
            """
            SELECT x.DocNo, x.DocDate, x.CreatedBy, x.PersonId AS F1, p.DisplayName AS F1_T, ISNULL((SELECT SUM(l.Amount) FROM trs.ReceiptLines l WHERE l.ReceiptId = x.Id), 0) AS F2, t.Title AS F3, x.[Description] AS F4
            FROM trs.Receipts x LEFT JOIN base.Persons p ON p.Id = x.PersonId LEFT JOIN trs.TransactionTypes t ON t.Id = x.TypeId WHERE x.Id = @id
            """),
        new("ImprestSettlement", "صورت‌هزینه تنخواه", "/treasury/imprest", "trs.imprest.view", null,
            Fields((1, FieldType.Text, "تنخواه"), (2, FieldType.Amount, "مبلغ"), (3, FieldType.Number, "تعداد ردیف"), (4, FieldType.LongText, "شرح")),
            """
            SELECT x.DocNo, x.DocDate, x.CreatedBy, f.Title AS F1, ISNULL((SELECT SUM(l.Amount + l.VatAmount) FROM trs.ImprestSettlementLines l WHERE l.SettlementId = x.Id), 0) AS F2,
                   (SELECT COUNT(*) FROM trs.ImprestSettlementLines l WHERE l.SettlementId = x.Id) AS F3, x.[Description] AS F4
            FROM trs.ImprestSettlements x JOIN trs.ImprestFunds f ON f.Id = x.ImprestFundId WHERE x.Id = @id
            """),
        new("StockDoc", "رسید و حواله انبار", "/inventory/docs", "inv.kardex.view", null,
            Fields((1, FieldType.YesNo, "رسید است"), (2, FieldType.Text, "انبار"), (3, FieldType.Person, "طرف حساب"), (4, FieldType.Number, "تعداد ردیف"), (5, FieldType.YesNo, "مصرف داخلی است"), (6, FieldType.LongText, "شرح")),
            """
            SELECT d.DocNo, d.DocDate, d.CreatedBy, CASE WHEN d.DocType < 10 THEN 1 ELSE 0 END AS F1, w.Title AS F2, d.PartyId AS F3, p.DisplayName AS F3_T,
                   (SELECT COUNT(*) FROM inv.StockDocLines l WHERE l.DocId = d.Id) AS F4, CASE WHEN d.DocType = 13 THEN 1 ELSE 0 END AS F5, d.[Description] AS F6
            FROM inv.StockDocs d JOIN inv.Warehouses w ON w.Id = d.WarehouseId LEFT JOIN base.Persons p ON p.Id = d.PartyId WHERE d.Id = @id
            """),
        new("Voucher", "سند حسابداری", "/vouchers", "acc.voucher.view", "دائم کردن سند",
            Fields((1, FieldType.Amount, "جمع بدهکار"), (2, FieldType.Number, "تعداد ردیف"), (3, FieldType.YesNo, "سند خودکار"), (4, FieldType.LongText, "شرح")),
            """
            SELECT v.TempNo AS DocNo, v.VoucherDate AS DocDate, v.CreatedBy, ISNULL((SELECT SUM(l.Debit) FROM fin.VoucherLines l WHERE l.VoucherId = v.Id), 0) AS F1,
                   (SELECT COUNT(*) FROM fin.VoucherLines l WHERE l.VoucherId = v.Id) AS F2, CASE WHEN v.SourceDocType IS NULL THEN 0 ELSE 1 END AS F3, v.[Description] AS F4
            FROM fin.Vouchers v WHERE v.Id = @id
            """),
    ];

    public static BuiltInSubject? Find(string? entity) => All.FirstOrDefault(s => s.Entity == entity);

    /// <summary>آدرس رکورد؛ رسید و حواله دو صفحه جدا دارند.</summary>
    public string UrlOf(long id, FormValues values) => Entity == "StockDoc" ? $"/inventory/{(values["F1"].Number == 1 ? "receipts" : "issues")}/{id}" : $"{Url}/{id}";
}

/// <summary>موضوع فرایند: فرم شرکت یا فرم خود برنامه، با یک شکل.</summary>
public class SubjectReader(IFormsDbContext db, IWorkCalendar calendar)
{
    public const string FormRecord = "FormRecord";

    public static string KeyOfForm(string code) => $"form:{code}";
    private static string? CodeOf(string subject) => subject.StartsWith("form:", StringComparison.Ordinal) ? subject[5..] : null;

    /// <summary>موجودیت رکوردهای این موضوع.</summary>
    public static string EntityOf(string subject) => CodeOf(subject) is null ? subject : FormRecord;

    /// <summary>عنوان و فیلدهای موضوع برای طراحی؛ فرم شرکت با آخرین نسخه منتشرشده.</summary>
    public async Task<(string Title, FormDefinition Definition, string? Gate)> DescribeAsync(string subject, CancellationToken ct)
    {
        if (CodeOf(subject) is not { } code)
            return BuiltInSubject.Find(subject) is { } b ? (b.Title, b.Definition.With(await calendar.GetAsync(ct)), b.Gate) : throw new DomainException("فرم این فرایند شناخته نیست.");
        var form = await db.Forms.AsNoTracking().Include(f => f.Versions).FirstOrDefaultAsync(f => f.Code == code, ct) ?? throw new DomainException("فرم این فرایند حذف شده است.");
        return (form.Title, FormDefinition.Parse(form.Published?.DefinitionJson ?? form.DraftJson).With(await calendar.GetAsync(ct)), null);
    }

    /// <summary>کلید موضوع یک رکورد (برای پیدا کردن فرایندهایش).</summary>
    public async Task<string?> SubjectOfAsync(string entity, long id, CancellationToken ct) =>
        entity != FormRecord ? BuiltInSubject.Find(entity)?.Entity
            : await (from r in db.Records join f in db.Forms on r.FormId equals f.Id where r.Id == id select f.Code).FirstOrDefaultAsync(ct) is { } code ? KeyOfForm(code) : null;

    public async Task<SubjectData?> LoadAsync(string entity, long id, CancellationToken ct)
    {
        if (entity == FormRecord)
        {
            var r = await db.Records.AsNoTracking().Include(x => x.Values).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (r is null) return null;
            var form = await db.Forms.AsNoTracking().Include(f => f.Versions).FirstAsync(f => f.Id == r.FormId, ct);
            var def = FormDefinition.Parse(form.Versions.First(v => v.VersionNo == r.VersionNo).DefinitionJson).With(await calendar.GetAsync(ct));
            return new SubjectData(entity, id, FormReferenceService.RecordTitle(form.Title, r.RecordNo), $"/f/{form.Code}/{id}", r.RecordDate, r.RecordNo, r.CreatedBy, r.CreatedByName, def, r.ToValues());
        }
        if (BuiltInSubject.Find(entity) is not { } s || await db.ReadRowAsync(s.Sql, id, ct) is not { } row) return null;
        var values = new FormValues();
        foreach (var f in s.Definition.Fields)
        {
            if (row.GetValueOrDefault(f.Key) is not { } raw) continue;
            var v = values[f.Key];
            if (f.Type.IsReference()) (v.RefId, v.Title) = (Convert.ToInt64(raw, CultureInfo.InvariantCulture), row.GetValueOrDefault($"{f.Key}_T")?.ToString());
            else if (f.Type == FieldType.Date) v.Date = raw is DateTime d ? DateOnly.FromDateTime(d) : (DateOnly)raw;
            else if (f.Type.IsNumeric() || f.Type == FieldType.YesNo) v.Number = Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
            else v.Text = raw.ToString();
        }
        var no = Convert.ToInt32(row["DocNo"], CultureInfo.InvariantCulture);
        var date = row["DocDate"] is DateTime dt ? DateOnly.FromDateTime(dt) : (DateOnly)row["DocDate"]!;
        return new SubjectData(entity, id, $"{s.Title} {no:000000}", s.UrlOf(id, values), date, no, Convert.ToInt32(row["CreatedBy"], CultureInfo.InvariantCulture), null, s.Definition.With(await calendar.GetAsync(ct)), values);
    }
}
