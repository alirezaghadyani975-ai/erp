using System.Text;
using Erp.Forms.Domain;
using Erp.SharedKernel.Security;
using static Erp.Forms.Domain.FieldType;

namespace Erp.Forms.Application;

/// <summary>منبع آماده گزارش‌ساز: یک SELECT ثابت که ویزارد رویش شرط و جمع می‌گذارد.</summary>
/// <param name="Permissions">سازنده گزارش باید همه این مجوزها را داشته باشد (بیننده فقط مجوز خود گزارش را لازم دارد).</param>
/// <param name="Sql">بدون ORDER BY؛ نام ستون‌ها همان <see cref="ReportSourceField.Name"/>.</param>
/// <param name="DateField">تاریخی که معمولاً گزارش با آن محدود می‌شود.</param>
public sealed record ReportDataset(string Key, string Title, string Group, string Description, string[] Permissions, IReadOnlyList<ReportSourceField> Fields, string Sql, string? DateField = "date")
{
    public bool IsOpen(IAccessControl access) => Permissions.All(access.Has);
}

/// <summary>منابع آماده برنامه. منبع تازه = یک مورد در همین فهرست (تست همه را اجرا می‌کند)؛ نام فیلدها در گزارش‌ها ذخیره می‌شود و عوض نشود.</summary>
public static class ReportDatasets
{
    private static ReportSourceField F(string name, string title, FieldType type, string? titleColumn = null, bool pick = false) => new(name, title, type, titleColumn, pick);

    private static readonly ReportSourceField[] ItemFields =
        [F("item", "کالا", Item, "item_title"), F("item_code", "کد کالا", Text), F("item_group", "گروه کالا", Text, pick: true), F("item_category", "نوع کالا", Text, pick: true), F("unit", "واحد", Text, pick: true)];

    private const string ItemColumns = "x.ItemId AS item, i.Title AS item_title, i.Code AS item_code, g.Title AS item_group, k.Title AS item_category, u.Title AS unit";
    private const string ItemJoins = "JOIN inv.Items i ON i.Id = x.ItemId LEFT JOIN inv.ItemGroups g ON g.Id = i.GroupId LEFT JOIN inv.ItemCategories k ON k.Id = i.CategoryId LEFT JOIN base.Units u ON u.Id = i.UnitId";

    private const string StockTypes = """
        CASE d.DocType WHEN 1 THEN N'اول دوره' WHEN 2 THEN N'رسید خرید' WHEN 3 THEN N'برگشت از فروش' WHEN 4 THEN N'رسید تولید' WHEN 5 THEN N'رسید انتقال' WHEN 6 THEN N'اضافی انبارگردانی'
                       WHEN 11 THEN N'حواله فروش' WHEN 12 THEN N'برگشت از خرید' WHEN 13 THEN N'مصرف' WHEN 14 THEN N'مصرف تولید' WHEN 15 THEN N'حواله انتقال' WHEN 16 THEN N'کسری انبارگردانی' WHEN 17 THEN N'تحویل دارایی' END
        """;

    private const string Instruments = "CASE l.Instrument WHEN 1 THEN N'نقد' WHEN 2 THEN N'بانکی' WHEN 3 THEN N'چک' WHEN 4 THEN N'خرج چک' END";

    public static readonly IReadOnlyList<ReportDataset> All =
    [
        new("sales", "فروش و برگشت از فروش", "فروش", "هر ردیف فاکتور فروش و برگشت؛ برگشت با علامت منفی می‌آید، پس جمع‌ها خالص‌اند.", ["sls.report.view"],
            [F("kind", "نوع", Text, pick: true), F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("customer", "مشتری", Person, "customer_name"), .. ItemFields,
                F("quantity", "مقدار", Number), F("price", "فی", Amount), F("gross", "ناخالص", Amount), F("discount", "تخفیف", Amount), F("amount", "مبلغ خالص", Amount), F("vat", "ارزش افزوده", Amount),
                F("total", "مبلغ با ارزش افزوده", Amount), F("cost", "بهای تمام‌شده", Amount), F("profit", "سود ناخالص", Amount), F("due", "سررسید", Date), F("description", "شرح", Text)],
            $"""
            SELECT x.kind, x.doc_no, x.[date], x.customer, p.DisplayName AS customer_name, {ItemColumns}, x.quantity, x.price, x.gross, x.discount, x.amount, x.vat, x.amount + x.vat AS total,
                   x.cost, x.amount - x.cost AS profit, x.due, x.[description]
            FROM (SELECT N'فروش' AS kind, v.DocNo AS doc_no, v.DocDate AS [date], v.CustomerId AS customer, l.ItemId, l.Quantity AS quantity, l.UnitPrice AS price, l.Amount + l.Discount AS gross, l.Discount AS discount,
                         l.Amount AS amount, l.VatAmount AS vat, s.Amount AS cost, v.DueDate AS due, v.[Description] AS [description]
                  FROM sls.SalesInvoiceLines l JOIN sls.SalesInvoices v ON v.Id = l.InvoiceId LEFT JOIN inv.StockDocLines s ON s.Id = l.IssueLineId
                  UNION ALL
                  SELECT N'برگشت', r.DocNo, r.DocDate, v.CustomerId, il.ItemId, -l.Quantity, il.UnitPrice, -l.GrossAmount, -l.Discount, -l.Amount, -l.VatAmount, -s.Amount, NULL, r.[Description]
                  FROM sls.SalesReturnLines l JOIN sls.SalesReturns r ON r.Id = l.ReturnId JOIN sls.SalesInvoiceLines il ON il.Id = l.InvoiceLineId JOIN sls.SalesInvoices v ON v.Id = r.InvoiceId
                       LEFT JOIN inv.StockDocLines s ON s.Id = l.ReceiptLineId) x
                 JOIN base.Persons p ON p.Id = x.customer {ItemJoins}
            """),
        new("quotes", "پیش‌فاکتورها", "فروش", "هر ردیف پیش‌فاکتور با پاسخ مشتری و اینکه فاکتور شده یا نه.", ["sls.quote.view"],
            [F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("valid_until", "اعتبار تا", Date), F("customer", "مشتری", Person, "customer_name"), F("status", "وضعیت", Text, pick: true), F("invoiced", "فاکتور شده", YesNo), .. ItemFields,
                F("quantity", "مقدار", Number), F("price", "فی", Amount), F("discount", "تخفیف", Amount), F("amount", "مبلغ خالص", Amount), F("vat", "ارزش افزوده", Amount)],
            $"""
            SELECT q.DocNo AS doc_no, q.DocDate AS [date], q.ValidUntil AS valid_until, q.CustomerId AS customer, p.DisplayName AS customer_name,
                   CASE q.[Status] WHEN 1 THEN N'منتظر پاسخ' WHEN 2 THEN N'تأیید مشتری' ELSE N'ردشده' END AS [status], CAST(CASE WHEN EXISTS (SELECT 1 FROM sls.SalesInvoices v WHERE v.QuoteId = q.Id) THEN 1 ELSE 0 END AS BIT) AS invoiced,
                   {ItemColumns}, x.Quantity AS quantity, x.UnitPrice AS price, x.Discount AS discount, x.Amount AS amount, x.VatAmount AS vat
            FROM sls.QuoteLines x JOIN sls.Quotes q ON q.Id = x.QuoteId JOIN base.Persons p ON p.Id = q.CustomerId {ItemJoins}
            """),
        new("sales_orders", "سفارش‌های فروش", "فروش", "هر ردیف سفارش فروش با مقدار تحویل‌شده و مانده؛ مانده سفارش بسته صفر است.", ["sls.order.view"],
            [F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("delivery_date", "موعد تحویل", Date), F("customer", "مشتری", Person, "customer_name"), F("warehouse", "انبار", Text, pick: true), F("status", "وضعیت", Text, pick: true), .. ItemFields,
                F("quantity", "مقدار", Number), F("done", "تحویل‌شده", Number), F("remaining", "مانده", Number), F("price", "فی", Amount), F("discount", "تخفیف", Amount), F("amount", "مبلغ خالص", Amount), F("remaining_amount", "مبلغ مانده", Amount),
                F("customer_ref", "سفارش مشتری", Text), F("description", "شرح", Text)],
            $"""
            SELECT o.DocNo AS doc_no, o.DocDate AS [date], o.DeliveryDate AS delivery_date, o.CustomerId AS customer, p.DisplayName AS customer_name, w.Title AS warehouse,
                   CASE WHEN r.Done >= x.Quantity THEN N'کامل' WHEN o.[Status] = 2 THEN N'بسته' WHEN r.Done > 0 THEN N'بخشی' ELSE N'تحویل‌نشده' END AS [status],
                   {ItemColumns}, x.Quantity AS quantity, r.Done AS done, r.Remaining AS remaining, x.UnitPrice AS price, x.Discount AS discount, x.Amount AS amount, ROUND(x.Amount * r.Remaining / x.Quantity, 0) AS remaining_amount,
                   o.CustomerRef AS customer_ref, o.[Description] AS [description]
            FROM sls.OrderLines x JOIN sls.Orders o ON o.Id = x.OrderId JOIN sls.vOrderProgress r ON r.LineId = x.Id JOIN base.Persons p ON p.Id = o.CustomerId LEFT JOIN inv.Warehouses w ON w.Id = o.WarehouseId {ItemJoins}
            """),
        new("purchase_requests", "درخواست‌های خرید", "خرید", "هر ردیف درخواست خرید با مقدار سفارش‌شده و مانده.", ["pur.request.view"],
            [F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("needed_by", "تاریخ نیاز", Date), F("requester", "درخواست‌کننده", Text, pick: true), F("center", "مرکز هزینه", Text, pick: true), .. ItemFields,
                F("quantity", "مقدار", Number), F("ordered", "سفارش‌شده", Number), F("remaining", "مانده", Number), F("description", "شرح", Text)],
            $"""
            SELECT o.DocNo AS doc_no, o.DocDate AS [date], o.NeededBy AS needed_by, p.DisplayName AS requester, c.Title AS center, {ItemColumns}, x.Quantity AS quantity, r.Ordered AS ordered, r.Remaining AS remaining, o.[Description] AS [description]
            FROM pur.RequestLines x JOIN pur.Requests o ON o.Id = x.RequestId JOIN pur.vRequestProgress r ON r.LineId = x.Id LEFT JOIN hr.Employees e ON e.Id = o.RequesterId LEFT JOIN base.Persons p ON p.Id = e.PersonId
                 LEFT JOIN cost.CostCenters c ON c.Id = o.CenterId {ItemJoins}
            """),
        new("purchase_orders", "سفارش‌های خرید", "خرید", "هر ردیف سفارش خرید با مقدار رسیده و مانده؛ مانده سفارش بسته صفر است. مبلغ سفارش ارزی با نرخ همان سفارش به ریال می‌آید.", ["pur.order.view"],
            [F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("delivery_date", "موعد تحویل", Date), F("supplier", "فروشنده", Person, "supplier_name"), F("warehouse", "انبار", Text, pick: true), F("status", "وضعیت", Text, pick: true), .. ItemFields,
                F("quantity", "مقدار", Number), F("done", "رسیده", Number), F("remaining", "مانده", Number), F("currency", "ارز", Text, pick: true), F("currency_amount", "مبلغ ارزی", Number), F("price", "فی", Amount), F("discount", "تخفیف", Amount), F("amount", "مبلغ خالص", Amount), F("remaining_amount", "مبلغ مانده", Amount), F("description", "شرح", Text)],
            $"""
            SELECT o.DocNo AS doc_no, o.DocDate AS [date], o.DeliveryDate AS delivery_date, o.SupplierId AS supplier, p.DisplayName AS supplier_name, w.Title AS warehouse,
                   CASE WHEN r.Done >= x.Quantity THEN N'کامل' WHEN o.[Status] = 2 THEN N'بسته' WHEN r.Done > 0 THEN N'بخشی' ELSE N'نرسیده' END AS [status],
                   {ItemColumns}, x.Quantity AS quantity, r.Done AS done, r.Remaining AS remaining, ISNULL(cu.Title, N'ریال') AS currency, CASE WHEN o.CurrencyId IS NULL THEN NULL ELSE x.Amount END AS currency_amount, x.UnitPrice * ISNULL(o.ExchangeRate, 1) AS price, ROUND(x.Discount * ISNULL(o.ExchangeRate, 1), 0) AS discount,
                   ROUND(x.Amount * ISNULL(o.ExchangeRate, 1), 0) AS amount, ROUND(x.Amount * ISNULL(o.ExchangeRate, 1) * r.Remaining / x.Quantity, 0) AS remaining_amount, o.[Description] AS [description]
            FROM pur.OrderLines x JOIN pur.Orders o ON o.Id = x.OrderId JOIN pur.vOrderProgress r ON r.LineId = x.Id JOIN base.Persons p ON p.Id = o.SupplierId JOIN inv.Warehouses w ON w.Id = o.WarehouseId LEFT JOIN base.Currencies cu ON cu.Id = o.CurrencyId {ItemJoins}
            """),
        new("import_costs", "خرید خارجی (فاکتور و هزینه‌ها)", "خرید", "برای هر پرونده یک ردیف فاکتور خارجی و یک ردیف برای هر هزینه؛ جمع مبلغ ریالی بهای تمام‌شده محموله است.", ["pur.import.view"],
            [F("file_no", "شماره پرونده", Number), F("file_date", "تاریخ پرونده", Date), F("supplier", "فروشنده", Person, "supplier_name"), F("registration_no", "ثبت سفارش", Text), F("invoice_no", "فاکتور خارجی", Text), F("received", "وارد انبار شده", YesNo),
                F("kind", "ردیف", Text, pick: true), F("date", "تاریخ", Date), F("party", "طرف حساب", Person, "party_name"), F("currency", "ارز", Text, pick: true), F("currency_amount", "مبلغ ارزی", Number), F("rate", "نرخ", Amount), F("amount", "مبلغ (ریال)", Amount), F("vat", "ارزش افزوده", Amount), F("description", "شرح", Text)],
            """
            SELECT f.DocNo AS file_no, f.DocDate AS file_date, f.SupplierId AS supplier, p.DisplayName AS supplier_name, f.RegistrationNo AS registration_no, f.InvoiceNo AS invoice_no,
                   CAST(CASE WHEN EXISTS (SELECT 1 FROM pur.PurchaseInvoices i WHERE i.ImportFileId = f.Id) THEN 1 ELSE 0 END AS BIT) AS received,
                   x.kind, x.[date], x.party, q.DisplayName AS party_name, ISNULL(c.Title, N'ریال') AS currency, x.currency_amount, x.rate, x.amount, x.vat, x.[description]
            FROM (SELECT f.Id AS FileId, N'فاکتور خارجی' AS kind, f.InvoiceDate AS [date], f.SupplierId AS party, f.CurrencyId, f.Amount AS currency_amount, f.ExchangeRate AS rate, ROUND(f.Amount * ISNULL(f.ExchangeRate, 0), 0) AS amount, CAST(0 AS DECIMAL(19, 4)) AS vat, f.[Description] AS [description]
                  FROM pur.ImportFiles f
                  UNION ALL
                  SELECT k.FileId, t.Title, k.DocDate, k.SupplierId, k.CurrencyId, k.CurrencyAmount, k.ExchangeRate, k.Amount, k.VatAmount, k.[Description]
                  FROM pur.ImportCosts k JOIN pur.ImportCostTypes t ON t.Id = k.TypeId) x
                 JOIN pur.ImportFiles f ON f.Id = x.FileId JOIN base.Persons p ON p.Id = f.SupplierId JOIN base.Persons q ON q.Id = x.party LEFT JOIN base.Currencies c ON c.Id = x.CurrencyId
            """),
        new("purchases", "خرید و برگشت از خرید", "خرید", "هر ردیف فاکتور خرید و برگشت؛ برگشت با علامت منفی می‌آید.", ["pur.report.view"],
            [F("kind", "نوع", Text, pick: true), F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("supplier", "فروشنده", Person, "supplier_name"), F("invoice_no", "شماره فاکتور فروشنده", Text), .. ItemFields,
                F("quantity", "مقدار", Number), F("price", "فی", Amount), F("discount", "تخفیف", Amount), F("amount", "مبلغ خالص", Amount), F("vat", "ارزش افزوده", Amount), F("total", "مبلغ با ارزش افزوده", Amount), F("description", "شرح", Text)],
            $"""
            SELECT x.kind, x.doc_no, x.[date], x.supplier, p.DisplayName AS supplier_name, x.invoice_no, {ItemColumns}, x.quantity, x.price, x.discount, x.amount, x.vat, x.amount + x.vat AS total, x.[description]
            FROM (SELECT N'خرید' AS kind, v.DocNo AS doc_no, v.DocDate AS [date], v.SupplierId AS supplier, v.InvoiceNo AS invoice_no, l.ItemId, l.Quantity AS quantity, l.UnitPrice AS price, l.Discount AS discount,
                         l.Amount AS amount, l.VatAmount AS vat, v.[Description] AS [description]
                  FROM pur.PurchaseInvoiceLines l JOIN pur.PurchaseInvoices v ON v.Id = l.InvoiceId
                  UNION ALL
                  SELECT N'برگشت', r.DocNo, r.DocDate, v.SupplierId, v.InvoiceNo, il.ItemId, -l.Quantity, il.UnitPrice, 0, -l.Amount, -l.VatAmount, r.[Description]
                  FROM pur.PurchaseReturnLines l JOIN pur.PurchaseReturns r ON r.Id = l.ReturnId JOIN pur.PurchaseInvoiceLines il ON il.Id = l.InvoiceLineId JOIN pur.PurchaseInvoices v ON v.Id = r.InvoiceId) x
                 JOIN base.Persons p ON p.Id = x.supplier {ItemJoins}
            """),
        new("stock", "گردش انبار", "انبار", "هر ردیف رسید و حواله؛ «ورود» و «خروج» جدا و «خالص» با علامت.", ["inv.report.view"],
            [F("kind", "نوع سند", Text, pick: true), F("is_in", "ورود است", YesNo), F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("warehouse", "انبار", Text, pick: true), .. ItemFields,
                F("quantity_in", "ورود", Number), F("quantity_out", "خروج", Number), F("quantity", "خالص", Number), F("party", "طرف حساب", Person, "party_name"), F("center", "مرکز هزینه", CostCenter, "center_title"),
                F("factor", "عامل هزینه", Text, pick: true), F("description", "شرح", Text)],
            $"""
            SELECT {StockTypes} AS kind, CAST(CASE WHEN d.DocType < 10 THEN 1 ELSE 0 END AS BIT) AS is_in, d.DocNo AS doc_no, d.DocDate AS [date], w.Title AS warehouse, {ItemColumns},
                   CASE WHEN d.DocType < 10 THEN x.Quantity END AS quantity_in, CASE WHEN d.DocType >= 10 THEN x.Quantity END AS quantity_out, CASE WHEN d.DocType < 10 THEN x.Quantity ELSE -x.Quantity END AS quantity,
                   d.PartyId AS party, p.DisplayName AS party_name, x.CostCenterId AS center, c.Title AS center_title, f.Title AS factor, d.[Description] AS [description]
            FROM inv.StockDocLines x JOIN inv.StockDocs d ON d.Id = x.DocId JOIN inv.Warehouses w ON w.Id = d.WarehouseId {ItemJoins}
                 LEFT JOIN base.Persons p ON p.Id = d.PartyId LEFT JOIN cost.CostCenters c ON c.Id = x.CostCenterId LEFT JOIN cost.CostFactors f ON f.Id = x.CostFactorId
            """),
        new("stock_balance", "موجودی انبارها", "انبار", "موجودی امروز هر کالا در هر انبار.", ["inv.kardex.view"],
            [F("warehouse", "انبار", Text, pick: true), .. ItemFields, F("quantity", "موجودی", Number), F("min_stock", "نقطه سفارش", Number), F("sales_price", "قیمت فروش", Amount), F("last_move", "آخرین گردش", Date)],
            $"""
            SELECT w.Title AS warehouse, {ItemColumns}, x.Quantity AS quantity, i.MinStock AS min_stock, i.SalesPrice AS sales_price, x.LastMove AS last_move
            FROM (SELECT d.WarehouseId, l.ItemId, SUM(CASE WHEN d.DocType < 10 THEN l.Quantity ELSE -l.Quantity END) AS Quantity, MAX(d.DocDate) AS LastMove
                  FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId GROUP BY d.WarehouseId, l.ItemId) x JOIN inv.Warehouses w ON w.Id = x.WarehouseId {ItemJoins}
            """, null),
        new("budget_months", "بودجه، ماه به ماه", "مالی", "رقم نهایی هر ردیف بودجه در هر ماه (اولیه و اصلاحیه‌های تأییدشده جدا).", ["acc.budget.view"],
            [F("budget", "بودجه", Text, pick: true), F("status", "وضعیت", Text, pick: true), F("year", "سال مالی", Text, pick: true), F("period_no", "شماره ماه", Number), F("period", "ماه", Text, pick: true),
                F("account_code", "کد حساب", Text), F("account", "حساب", Text), F("center", "مرکز هزینه", Text, pick: true), F("factor", "عامل هزینه", Text, pick: true), F("original", "اولیه", Number), F("changes", "اصلاحیه", Number), F("final", "نهایی", Number)],
            """
            SELECT b.Title AS budget, CASE b.[Status] WHEN 1 THEN N'پیش‌نویس' WHEN 2 THEN N'مصوب' ELSE N'بایگانی' END AS [status], y.Title AS [year], p.PeriodNo AS period_no, p.Title AS period, a.Code AS account_code, a.Title AS account,
                   c.Title AS center, f.Title AS factor, m.Amount AS original, x.Amount AS changes, m.Amount + x.Amount AS final
            FROM fin.BudgetLines l JOIN fin.Budgets b ON b.Id = l.BudgetId JOIN fin.FiscalYears y ON y.Id = b.FiscalYearId
                 CROSS APPLY (VALUES (1, l.M1), (2, l.M2), (3, l.M3), (4, l.M4), (5, l.M5), (6, l.M6), (7, l.M7), (8, l.M8), (9, l.M9), (10, l.M10), (11, l.M11), (12, l.M12)) m (PeriodNo, Amount)
                 JOIN fin.FiscalPeriods p ON p.FiscalYearId = b.FiscalYearId AND p.PeriodNo = m.PeriodNo
                 CROSS APPLY (SELECT ISNULL(SUM(k.Amount), 0) AS Amount FROM fin.BudgetChangeLines k JOIN fin.BudgetChanges h ON h.Id = k.ChangeId AND h.[Status] = 2 WHERE k.BudgetLineId = l.Id AND k.PeriodNo = m.PeriodNo) x
                 LEFT JOIN fin.Accounts a ON a.Id = l.AccountId LEFT JOIN fin.DetailAccounts c ON c.Id = l.CenterId LEFT JOIN fin.DetailAccounts f ON f.Id = l.FactorId
            """, null),
        new("work_orders", "دستورهای تولید", "تولید", "هر دستور تولید با مقدار تولیدشده و مانده؛ مانده دستور بسته صفر است.", ["prd.order.view"],
            [F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("start_date", "شروع", Date), F("due_date", "موعد", Date), F("status", "وضعیت", Text, pick: true), F("warehouse", "انبار محصول", Text, pick: true), .. ItemFields,
                F("quantity", "مقدار", Number), F("done", "تولیدشده", Number), F("remaining", "مانده", Number), F("sales_order", "سفارش فروش", Number), F("description", "شرح", Text)],
            $"""
            SELECT o.DocNo AS doc_no, o.DocDate AS [date], o.StartDate AS start_date, o.DueDate AS due_date,
                   CASE WHEN x.Done >= x.Quantity THEN N'کامل' WHEN x.[Status] = 3 THEN N'بسته' WHEN x.Done > 0 THEN N'در حال تولید' WHEN x.[Status] = 2 THEN N'آزادشده' ELSE N'در برنامه' END AS [status],
                   w.Title AS warehouse, {ItemColumns}, x.Quantity AS quantity, x.Done AS done, x.Remaining AS remaining, so.DocNo AS sales_order, o.[Description] AS [description]
            FROM prd.vWorkOrderProgress x JOIN prd.WorkOrders o ON o.Id = x.OrderId JOIN inv.Warehouses w ON w.Id = x.WarehouseId
                 LEFT JOIN sls.OrderLines sl ON sl.Id = x.SalesOrderLineId LEFT JOIN sls.Orders so ON so.Id = sl.OrderId {ItemJoins}
            """),
        new("lots", "سری‌های ساخت و انقضا", "انبار", "موجودی امروز هر سری در هر انبار با تاریخ انقضا و وضعیت.", ["inv.lot.view"],
            [F("warehouse", "انبار", Text, pick: true), .. ItemFields, F("lot_no", "سری ساخت", Text), F("production_date", "تاریخ تولید", Date), F("expiry_date", "تاریخ انقضا", Date), F("days_left", "روز مانده", Number),
                F("status", "وضعیت", Text, pick: true), F("quantity", "موجودی", Number), F("note", "توضیح", Text)],
            $"""
            SELECT w.Title AS warehouse, {ItemColumns}, x.LotNo AS lot_no, x.ProductionDate AS production_date, x.ExpiryDate AS expiry_date, DATEDIFF(DAY, CAST(GETDATE() AS DATE), x.ExpiryDate) AS days_left,
                   CASE WHEN x.[Status] = 3 THEN N'مسدود' WHEN x.[Status] = 2 THEN N'قرنطینه' WHEN x.ExpiryDate < CAST(GETDATE() AS DATE) THEN N'منقضی' ELSE N'آزاد' END AS [status], x.Quantity AS quantity, x.Note AS note
            FROM (SELECT o.ItemId, o.LotNo, o.ProductionDate, o.ExpiryDate, o.[Status], o.Note, m.WarehouseId, SUM(m.Quantity) AS Quantity
                  FROM inv.vLotMoves m JOIN inv.Lots o ON o.Id = m.LotId GROUP BY o.Id, o.ItemId, o.LotNo, o.ProductionDate, o.ExpiryDate, o.[Status], o.Note, m.WarehouseId HAVING SUM(m.Quantity) <> 0) x
                 JOIN inv.Warehouses w ON w.Id = x.WarehouseId {ItemJoins}
            """, null),
        new("ledger", "گردش حساب‌ها", "مالی", "هر ردیف سند موقت و دائم، با کل، معین، تفصیلی، شخص و مرکز هزینه. سند اختتامیه نمی‌آید تا مانده آخر سال صفر نشود.", ["acc.report.ledger"],
            [F("year", "سال مالی", Text, pick: true), F("date", "تاریخ", Date), F("temp_no", "شماره موقت", Number), F("voucher_no", "شماره سند", Number), F("status", "وضعیت", Text, pick: true), F("type", "نوع سند", Text, pick: true),
                F("group_title", "گروه", Text, pick: true), F("kol", "کل", Text), F("moein", "معین", Text), F("moein_code", "کد معین", Text), F("detail1", "تفصیلی ۱", Text), F("detail2", "تفصیلی ۲", Text), F("detail3", "تفصیلی ۳", Text),
                F("person", "شخص", Person, "person_name"), F("center", "مرکز هزینه", CostCenter, "center_title"), F("debit", "بدهکار", Amount), F("credit", "بستانکار", Amount), F("balance", "مانده", Amount), F("description", "شرح", Text)],
            """
            SELECT y.Title AS [year], l.VoucherDate AS [date], l.TempNo AS temp_no, l.VoucherNo AS voucher_no, CASE l.VoucherStatus WHEN 2 THEN N'موقت' ELSE N'دائم' END AS [status],
                   CASE l.VoucherType WHEN 1 THEN N'افتتاحیه' WHEN 2 THEN N'عادی' ELSE N'بستن حساب‌های موقت' END AS [type],
                   l.GroupTitle AS group_title, CONCAT(l.KolCode, N' ', l.KolTitle) AS kol, CONCAT(l.MoeinCode, N' ', l.MoeinTitle) AS moein, l.MoeinCode AS moein_code,
                   CONCAT(d1.Code, N' ' + d1.Title) AS detail1, CONCAT(d2.Code, N' ' + d2.Title) AS detail2, CONCAT(d3.Code, N' ' + d3.Title) AS detail3,
                   pd.PersonId AS person, p.DisplayName AS person_name, cd.CenterId AS center, c.Title AS center_title, l.Debit AS debit, l.Credit AS credit, l.Debit - l.Credit AS balance, l.[Description] AS [description]
            FROM fin.vLedger l JOIN fin.FiscalYears y ON y.Id = l.FiscalYearId
                 LEFT JOIN fin.DetailAccounts d1 ON d1.Id = l.Detail1Id LEFT JOIN fin.DetailAccounts d2 ON d2.Id = l.Detail2Id LEFT JOIN fin.DetailAccounts d3 ON d3.Id = l.Detail3Id
                 OUTER APPLY (SELECT TOP (1) a.PersonId FROM fin.DetailAccounts a WHERE a.PersonId IS NOT NULL AND a.Id IN (l.Detail1Id, l.Detail2Id, l.Detail3Id, l.Detail4Id, l.Detail5Id, l.Detail6Id) ORDER BY a.Id) pd
                 OUTER APPLY (SELECT TOP (1) a.SourceEntityId AS CenterId FROM fin.DetailAccounts a JOIN fin.DetailTypes t ON t.Id = a.DetailTypeId
                              WHERE t.OwnerModule = 'cost_centers' AND a.Id IN (l.Detail1Id, l.Detail2Id, l.Detail3Id, l.Detail4Id, l.Detail5Id, l.Detail6Id) ORDER BY a.Id) cd
                 LEFT JOIN base.Persons p ON p.Id = pd.PersonId LEFT JOIN cost.CostCenters c ON c.Id = cd.CenterId
            WHERE l.VoucherStatus IN (2, 3) AND l.VoucherType <> 4
            """),
        new("open_invoices", "فاکتورها و مانده‌شان", "مالی", "فاکتورهای فروش، خرید، هزینه و دارایی با تسویه‌شده و مانده.", ["trs.settle.view"],
            [F("kind", "نوع", Text, pick: true), F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("due", "سررسید", Date), F("person", "طرف حساب", Person, "person_name"), F("total", "مبلغ", Amount), F("returned", "برگشتی", Amount),
                F("settled", "تسویه‌شده", Amount), F("remaining", "مانده", Amount), F("overdue_days", "روز گذشته از سررسید", Number), F("is_open", "باز است", YesNo)],
            """
            SELECT CASE v.Kind WHEN 1 THEN N'فروش' WHEN 2 THEN N'خرید' WHEN 3 THEN N'هزینه' WHEN 4 THEN N'خرید دارایی' ELSE N'فروش دارایی' END AS kind, v.DocNo AS doc_no, v.DocDate AS [date], v.DueDate AS due, v.PersonId AS person,
                   p.DisplayName AS person_name, v.Total AS total, v.Returned AS returned, v.Settled AS settled, v.Total - v.Returned - v.Settled AS remaining,
                   CASE WHEN v.Total - v.Returned - v.Settled > 0 AND ISNULL(v.DueDate, v.DocDate) < CAST(GETDATE() AS DATE) THEN DATEDIFF(DAY, ISNULL(v.DueDate, v.DocDate), GETDATE()) END AS overdue_days,
                   CAST(CASE WHEN v.Total - v.Returned - v.Settled > 0 THEN 1 ELSE 0 END AS BIT) AS is_open
            FROM trs.vInvoices v LEFT JOIN base.Persons p ON p.Id = v.PersonId
            """),
        new("expenses", "هزینه‌ها", "مالی", "هر ردیف شناسایی هزینه با عامل و مرکز.", ["exp.invoice.view"],
            [F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("supplier", "فروشنده", Person, "supplier_name"), F("factor", "عامل هزینه", Text, pick: true), F("center", "مرکز هزینه", CostCenter, "center_title"),
                F("amount", "مبلغ", Amount), F("vat", "ارزش افزوده", Amount), F("description", "شرح", Text)],
            """
            SELECT v.DocNo AS doc_no, v.DocDate AS [date], v.SupplierId AS supplier, p.DisplayName AS supplier_name, f.Title AS factor, l.CostCenterId AS center, c.Title AS center_title, l.Amount AS amount, l.VatAmount AS vat,
                   ISNULL(l.[Description], v.[Description]) AS [description]
            FROM exp.ExpenseInvoiceLines l JOIN exp.ExpenseInvoices v ON v.Id = l.InvoiceId JOIN base.Persons p ON p.Id = v.SupplierId LEFT JOIN cost.CostFactors f ON f.Id = l.CostFactorId LEFT JOIN cost.CostCenters c ON c.Id = l.CostCenterId
            """),
        new("receipts", "دریافت‌ها", "خزانه‌داری", "هر ردیف دریافت: نقد، بانکی یا چک.", ["trs.receipt.view"],
            [F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("person", "دریافت از", Person, "person_name"), F("type", "نوع دریافت", Text, pick: true), F("instrument", "ابزار", Text, pick: true), F("place", "صندوق یا بانک", Text, pick: true),
                F("amount", "مبلغ", Amount), F("ref_no", "شماره پیگیری", Text), F("description", "شرح", Text)],
            $"""
            SELECT v.DocNo AS doc_no, v.DocDate AS [date], v.PersonId AS person, p.DisplayName AS person_name, t.Title AS [type], {Instruments} AS instrument, ISNULL(cb.Title, ba.Title) AS place, l.Amount AS amount, l.RefNo AS ref_no,
                   ISNULL(l.[Description], v.[Description]) AS [description]
            FROM trs.ReceiptLines l JOIN trs.Receipts v ON v.Id = l.ReceiptId LEFT JOIN base.Persons p ON p.Id = v.PersonId LEFT JOIN trs.TransactionTypes t ON t.Id = v.TypeId
                 LEFT JOIN trs.CashBoxes cb ON cb.Id = l.CashBoxId LEFT JOIN trs.BankAccounts ba ON ba.Id = l.BankAccountId
            """),
        new("payments", "پرداخت‌ها", "خزانه‌داری", "هر ردیف پرداخت: نقد، بانکی، چک یا خرج چک.", ["trs.payment.view"],
            [F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("person", "پرداخت به", Person, "person_name"), F("type", "نوع پرداخت", Text, pick: true), F("instrument", "ابزار", Text, pick: true), F("place", "صندوق یا بانک", Text, pick: true),
                F("amount", "مبلغ", Amount), F("ref_no", "شماره پیگیری", Text), F("description", "شرح", Text)],
            $"""
            SELECT v.DocNo AS doc_no, v.DocDate AS [date], v.PersonId AS person, p.DisplayName AS person_name, t.Title AS [type], {Instruments} AS instrument, ISNULL(cb.Title, ba.Title) AS place, l.Amount AS amount, l.RefNo AS ref_no,
                   ISNULL(l.[Description], v.[Description]) AS [description]
            FROM trs.PaymentLines l JOIN trs.Payments v ON v.Id = l.PaymentId LEFT JOIN base.Persons p ON p.Id = v.PersonId LEFT JOIN trs.TransactionTypes t ON t.Id = v.TypeId
                 LEFT JOIN trs.CashBoxes cb ON cb.Id = l.CashBoxId LEFT JOIN trs.BankAccounts ba ON ba.Id = l.BankAccountId
            """),
        new("cheques_in", "چک‌های دریافتی", "خزانه‌داری", "هر چک دریافتی با سررسید و وضعیت امروز.", ["trs.chequein.view"],
            [F("serial", "شماره چک", Text), F("sayad", "شناسه صیاد", Text), F("due", "سررسید", Date), F("person", "از", Person, "person_name"), F("drawer", "صاحب چک", Text), F("bank", "بانک", Text, pick: true), F("status", "وضعیت", Text, pick: true), F("amount", "مبلغ", Amount)],
            """
            SELECT q.SerialNo AS serial, q.SayadId AS sayad, q.DueDate AS due, q.PersonId AS person, p.DisplayName AS person_name, q.DrawerName AS drawer, b.Title AS bank,
                   CASE q.[Status] WHEN 1 THEN N'در صندوق' WHEN 2 THEN N'در جریان وصول' WHEN 3 THEN N'وصول‌شده' WHEN 4 THEN N'برگشتی' WHEN 5 THEN N'حقوقی' WHEN 6 THEN N'عودت‌شده' ELSE N'خرج‌شده' END AS [status], q.Amount AS amount
            FROM trs.ReceivedCheques q LEFT JOIN base.Persons p ON p.Id = q.PersonId LEFT JOIN base.Banks b ON b.Id = q.BankId
            """, "due"),
        new("cheques_out", "چک‌های صادره", "خزانه‌داری", "هر چک صادره با سررسید و وضعیت امروز.", ["trs.chequeout.view"],
            [F("serial", "شماره چک", Text), F("sayad", "شناسه صیاد", Text), F("due", "سررسید", Date), F("person", "به", Person, "person_name"), F("account", "حساب بانکی", Text, pick: true), F("status", "وضعیت", Text, pick: true), F("amount", "مبلغ", Amount)],
            """
            SELECT q.SerialNo AS serial, q.SayadId AS sayad, q.DueDate AS due, q.PersonId AS person, p.DisplayName AS person_name, a.Title AS account,
                   CASE q.[Status] WHEN 1 THEN N'پاس‌نشده' WHEN 2 THEN N'پاس‌شده' ELSE N'باطل یا عودت' END AS [status], q.Amount AS amount
            FROM trs.IssuedCheques q LEFT JOIN base.Persons p ON p.Id = q.PersonId LEFT JOIN trs.BankAccounts a ON a.Id = q.BankAccountId
            """, "due"),
        new("production", "تولید", "تولید", "هر گزارش تولید با محصول، مقدار و زمان مراکز.", ["prd.analysis.view"],
            [F("doc_no", "شماره", Number), F("date", "تاریخ", Date), .. ItemFields, F("bom", "فرمول ساخت", Text), F("quantity", "مقدار تولید", Number), F("std_hours", "نفرساعت استاندارد", Number), F("hours", "نفرساعت واقعی", Number),
                F("machine_hours", "ساعت ماشین", Number), F("description", "شرح", Text)],
            $"""
            SELECT x.DocNo AS doc_no, x.ReportDate AS [date], {ItemColumns}, b.Title AS bom, x.Quantity AS quantity, o.StdHours AS std_hours, o.[Hours] AS [hours], o.MachineHours AS machine_hours, x.[Description] AS [description]
            FROM (SELECT r.*, r.ProductId AS ItemId FROM prd.ProductionReports r) x JOIN prd.Boms b ON b.Id = x.BomId {ItemJoins}
                 OUTER APPLY (SELECT SUM(q.StdManSeconds) / 3600.0 AS StdHours, SUM(q.ActualManSeconds) / 3600.0 AS [Hours], SUM(q.ActualMachineSeconds) / 3600.0 AS MachineHours FROM prd.ProductionOperations q WHERE q.ReportId = x.Id) o
            """),
        new("production_materials", "مصرف مواد تولید", "تولید", "هر ماده مصرف‌شده در برابر استاندارد فرمول ساخت.", ["prd.analysis.view"],
            [F("doc_no", "شماره", Number), F("date", "تاریخ", Date), F("product", "محصول", Item, "product_title"), .. ItemFields, F("warehouse", "انبار", Text, pick: true), F("standard", "مصرف استاندارد", Number), F("actual", "مصرف واقعی", Number), F("variance", "انحراف مصرف", Number)],
            $"""
            SELECT r.DocNo AS doc_no, r.ReportDate AS [date], r.ProductId AS product, pi.Title AS product_title, {ItemColumns}, w.Title AS warehouse, x.StandardQty AS [standard], x.ActualQty AS actual, x.ActualQty - x.StandardQty AS variance
            FROM prd.ProductionMaterials x JOIN prd.ProductionReports r ON r.Id = x.ReportId JOIN inv.Items pi ON pi.Id = r.ProductId LEFT JOIN inv.Warehouses w ON w.Id = x.WarehouseId {ItemJoins}
            """),
        new("payroll", "حقوق ماهانه", "منابع انسانی", "هر قلم فیش هر کارمند در هر ماه؛ برای یک عدد مشخص، قلم را فیلتر یا ستون کنید.", ["pay.report.view"],
            [F("year", "سال", Number), F("month", "ماه", Date), F("employee", "کارمند", Employee, "employee_name"), F("personnel_no", "شماره پرسنلی", Text), F("workshop", "کارگاه", Text, pick: true), F("center", "مرکز هزینه", CostCenter, "center_title"),
                F("pay_item", "قلم حقوق", Text, pick: true), F("item_kind", "نوع قلم", Text, pick: true), F("amount", "مبلغ", Amount), F("final", "قطعی شده", YesNo)],
            """
            SELECT r.[Year] AS [year], k.[Date] AS [month], l.EmployeeId AS employee, p.DisplayName AS employee_name, e.PersonnelNo AS personnel_no, w.Title AS workshop, e.CostCenterId AS center, c.Title AS center_title, i.Title AS pay_item,
                   CASE i.Kind WHEN 1 THEN N'مزایا' WHEN 2 THEN N'کسور' WHEN 3 THEN N'سهم کارفرما' WHEN 4 THEN N'ذخیره' ELSE N'اطلاعاتی' END AS item_kind, l.Amount AS amount, CAST(CASE WHEN r.[Status] = 3 THEN 1 ELSE 0 END AS BIT) AS [final]
            FROM pay.RunLines l JOIN pay.Runs r ON r.Id = l.RunId JOIN hr.Employees e ON e.Id = l.EmployeeId JOIN base.Persons p ON p.Id = e.PersonId JOIN pay.PayItems i ON i.Id = l.PayItemId
                 LEFT JOIN hr.Workshops w ON w.Id = r.WorkshopId LEFT JOIN cost.CostCenters c ON c.Id = e.CostCenterId LEFT JOIN base.Calendar k ON k.PersianYear = r.[Year] AND k.PersianMonth = r.[Month] AND k.PersianDay = 1
            """, "month"),
        new("employees", "کارکنان", "منابع انسانی", "هر پرونده پرسنلی با شغل، پست و واحد امروز.", ["hr.employee.view"],
            [F("employee", "کارمند", Employee, "employee_name"), F("personnel_no", "شماره پرسنلی", Text), F("status", "وضعیت", Text, pick: true), F("job", "شغل", Text, pick: true), F("position", "پست", Text), F("org_unit", "واحد سازمانی", OrgUnit, "org_unit_title"),
                F("workshop", "کارگاه", Text, pick: true), F("center", "مرکز هزینه", CostCenter, "center_title"), F("hire_date", "تاریخ استخدام", Date), F("leave_date", "تاریخ ترک کار", Date), F("birth_date", "تاریخ تولد", Date), F("service_years", "سابقه (سال)", Number), F("children", "تعداد فرزند", Number)],
            """
            SELECT e.Id AS employee, p.DisplayName AS employee_name, e.PersonnelNo AS personnel_no, CASE e.[Status] WHEN 1 THEN N'فعال' WHEN 2 THEN N'تعلیق' ELSE N'ترک کار' END AS [status], j.Title AS job, x.Title AS position,
                   x.OrgUnitId AS org_unit, x.UnitTitle AS org_unit_title, w.Title AS workshop, e.CostCenterId AS center, c.Title AS center_title, e.HireDate AS hire_date, e.LeaveDate AS leave_date, p.BirthDate AS birth_date,
                   ROUND(DATEDIFF(DAY, e.HireDate, ISNULL(e.LeaveDate, GETDATE())) / 365.25, 1) AS service_years, e.ChildrenCount AS children
            FROM hr.Employees e JOIN base.Persons p ON p.Id = e.PersonId LEFT JOIN hr.Jobs j ON j.Id = e.JobId LEFT JOIN hr.Workshops w ON w.Id = e.WorkshopId LEFT JOIN cost.CostCenters c ON c.Id = e.CostCenterId
                 OUTER APPLY (SELECT TOP (1) s.Title, s.OrgUnitId, us.Title AS UnitTitle FROM hr.Assignments a
                              CROSS APPLY (SELECT TOP (1) ps.Title, ps.OrgUnitId FROM hr.PositionStates ps WHERE ps.PositionId = a.PositionId AND ps.FromDate <= CAST(GETDATE() AS DATE) ORDER BY ps.FromDate DESC) s
                              CROSS APPLY (SELECT TOP (1) q.Title FROM hr.OrgUnitStates q WHERE q.OrgUnitId = s.OrgUnitId AND q.FromDate <= CAST(GETDATE() AS DATE) ORDER BY q.FromDate DESC) us
                              WHERE a.EmployeeId = e.Id AND a.StartDate <= CAST(GETDATE() AS DATE) AND (a.EndDate IS NULL OR a.EndDate >= CAST(GETDATE() AS DATE)) ORDER BY a.Kind) x
            """, null),
        new("assets", "دارایی‌های ثابت", "دارایی ثابت", "هر دارایی با بهای تمام‌شده، استهلاک انباشته و ارزش دفتری امروز.", ["ast.report.view"],
            [F("code", "پلاک", Text), F("title", "دارایی", Text), F("type", "نوع", Text, pick: true), F("status", "وضعیت", Text, pick: true), F("center", "مرکز هزینه", CostCenter, "center_title"), F("custodian", "تحویل‌گیرنده", Employee, "custodian_name"),
                F("service_date", "تاریخ بهره‌برداری", Date), F("cost", "بهای تمام‌شده", Amount), F("accumulated", "استهلاک انباشته", Amount), F("book", "ارزش دفتری", Amount)],
            """
            SELECT a.Code AS code, a.Title AS title, g.Title AS [type], CASE a.[Status] WHEN 1 THEN N'در حال استفاده' WHEN 2 THEN N'خارج‌شده' ELSE N'در انبار' END AS [status], a.CenterId AS center, c.Title AS center_title,
                   a.CustodianId AS custodian, p.DisplayName AS custodian_name, a.ServiceDate AS service_date, x.Cost AS cost, x.Accumulated AS accumulated, x.Cost - x.Accumulated AS book
            FROM ast.Assets a JOIN ast.AssetGroups g ON g.Id = a.GroupId LEFT JOIN cost.CostCenters c ON c.Id = a.CenterId LEFT JOIN hr.Employees e ON e.Id = a.CustodianId LEFT JOIN base.Persons p ON p.Id = e.PersonId
                 CROSS APPLY (SELECT CASE WHEN a.[Status] = 2 THEN 0 ELSE ISNULL((SELECT SUM(d.Amount) FROM ast.AssetDocs d WHERE d.AssetId = a.Id AND d.Kind IN (1, 2)), 0) END AS Cost,
                                     CASE WHEN a.[Status] = 2 THEN 0 ELSE ISNULL(a.OpeningAccumulated, 0) + ISNULL((SELECT SUM(l.Amount) FROM ast.DepreciationLines l WHERE l.AssetId = a.Id), 0) END AS Accumulated) x
            """, null),
        new("persons", "اشخاص", "اطلاعات پایه", "هر شخص با نوع، گروه، نقش‌ها و شهر.", ["base.person.view"],
            [F("person", "شخص", Person, "person_name"), F("kind", "نوع", Text, pick: true), F("person_group", "گروه", Text, pick: true), F("roles", "نقش‌ها", Text), F("city", "شهر", Text, pick: true), F("mobile", "موبایل", Text), F("phone", "تلفن", Text), F("is_active", "فعال", YesNo),
                F("created", "تاریخ تعریف", Date)],
            """
            SELECT p.Id AS person, p.DisplayName AS person_name, CASE p.PersonKind WHEN 1 THEN N'حقیقی' ELSE N'حقوقی' END AS kind, g.Title AS person_group,
                   (SELECT STRING_AGG(t.Title, N'، ') FROM base.PersonRoles r JOIN base.PersonRoleTypes t ON t.Id = r.RoleId WHERE r.PersonId = p.Id) AS roles, a.City AS city, p.Mobile AS mobile, p.Phone AS phone, p.IsActive AS is_active,
                   CAST(p.CreatedAt AS DATE) AS created
            FROM base.Persons p LEFT JOIN base.LookupItems g ON g.Id = p.PersonGroupId
                 OUTER APPLY (SELECT TOP (1) c.Title AS City FROM base.PersonAddresses x LEFT JOIN base.LookupItems c ON c.Id = x.CityId WHERE x.PersonId = p.Id ORDER BY x.IsDefault DESC, x.Id) a
            """, null),
        new("process_tasks", "کارهای فرایندها", "فرم‌های شرکت", "هر کار کارتابل: چه کسی، کی گرفته، کی انجام داده و چه تصمیمی گرفته است.", [FormsPermissions.Monitor],
            [F("process", "فرایند", Text, pick: true), F("record", "فرم", Text), F("step", "مرحله", Text, pick: true), F("requester", "درخواست‌کننده", Text), F("done_by", "انجام‌دهنده", Text), F("status", "وضعیت", Text, pick: true), F("outcome", "تصمیم", Text, pick: true),
                F("date", "تاریخ رسیدن", Date), F("done", "تاریخ انجام", Date), F("hours", "ساعت تا انجام", Number), F("late", "دیرتر از مهلت", YesNo)],
            """
            SELECT p.Title AS process, i.Title AS record, t.Title AS step, i.StartedByName AS requester, t.DoneByName AS done_by, CASE t.[Status] WHEN 0 THEN N'منتظر نوبت' WHEN 1 THEN N'باز' WHEN 2 THEN N'انجام‌شده' ELSE N'لغوشده' END AS [status],
                   t.OutcomeTitle AS outcome, CAST(DATEADD(MINUTE, 210, t.OpenedAt) AS DATE) AS [date], CAST(DATEADD(MINUTE, 210, t.DoneAt) AS DATE) AS done, ROUND(DATEDIFF(MINUTE, t.OpenedAt, t.DoneAt) / 60.0, 1) AS [hours],
                   CAST(CASE WHEN t.DueAt < ISNULL(t.DoneAt, SYSUTCDATETIME()) AND t.[Status] IN (1, 2) THEN 1 ELSE 0 END AS BIT) AS late
            FROM wf.Tasks t JOIN wf.Instances i ON i.Id = t.InstanceId JOIN wf.Processes p ON p.Id = i.ProcessId
            """),
    ];

    public static ReportDataset? Find(string? key) => All.FirstOrDefault(d => d.Key == key);

    // ---------- فرم‌های شرکت ----------

    public const string FormPrefix = "form:";

    /// <summary>منبع‌های یک فرم شرکت: خود فرم‌ها، و هر جدولش با ردیف‌ها (همراه فیلدهای سربرگ).</summary>
    public static IEnumerable<ReportDataset> OfForm(string code, string title, FormDefinition def)
    {
        const string group = "فرم‌های شرکت";
        string[] permissions = [FormPermission.Of(code, "view")];
        var header = Usable(def.Fields).ToList();
        ReportSourceField[] common = [F("record_no", "شماره فرم", Number), F("record_date", "تاریخ فرم", Date), F("created_by", "ثبت‌کننده", Text, pick: true), F("process_status", "وضعیت فرایند", Text, pick: true)];
        yield return new ReportDataset($"{FormPrefix}{code}", title, group, $"هر «{title}» یک ردیف، با همه فیلدهایش.", permissions, [.. common, .. header.Select(Source)], Sql(null), "record_date");
        foreach (var table in def.Fields.Where(f => f.IsTable && QueryShape.IsName(f.Key)))
            yield return new ReportDataset($"{FormPrefix}{code}:{table.Key}", $"{title}، ردیف‌های {table.Title}", group, $"هر ردیف «{table.Title}» با فیلدهای سربرگ «{title}».", permissions,
                [.. common, .. Usable(table.Columns).Select(Source), .. header.Select(Source)], Sql(table), "record_date");

        static IEnumerable<FormField> Usable(IEnumerable<FormField> fields) => fields.Where(f => !f.Type.IsVisual() && !f.IsTable && QueryShape.IsName(f.Key));
        static ReportSourceField Source(FormField f) => new(f.Key, f.Title, f.Type switch { LongText => Text, Choice => Text, Computed => Number, var t => t }, f.Type.IsReference() ? $"{f.Key}_T" : null, f.Type == Choice);

        // نام کلیدها از خود طرح است (F1، F2، ...) و کد فرم فقط حرف و رقم؛ متن کاربر وارد SQL نمی‌شود
        string Sql(FormField? table)
        {
            var sql = new StringBuilder("SELECT r.RecordNo AS record_no, r.RecordDate AS record_date, r.CreatedByName AS created_by,\n       CASE w.[Status] WHEN 1 THEN N'در جریان' WHEN 2 THEN ISNULL(w.ResultTitle, N'تمام‌شده') WHEN 3 THEN N'لغوشده' ELSE N'بدون فرایند' END AS process_status");
            foreach (var f in table is null ? [] : Usable(table.Columns)) Columns("t", f);
            foreach (var f in header) Columns("h", f);
            sql.Append($"\nFROM frm.Records r JOIN frm.Forms f ON f.Id = r.FormId AND f.Code = '{code}'\n");
            if (table is not null) sql.Append($"JOIN (SELECT x.RecordId, x.RowNo{string.Concat(Usable(table.Columns).Select(Cell))}\n      FROM frm.RecordValues x WHERE x.TableKey = '{table.Key}' GROUP BY x.RecordId, x.RowNo) t ON t.RecordId = r.Id\n");
            if (header.Count > 0) sql.Append($"OUTER APPLY (SELECT 1 AS One{string.Concat(header.Select(Cell))}\n             FROM frm.RecordValues x WHERE x.RecordId = r.Id AND x.TableKey IS NULL) h\n");
            sql.Append("OUTER APPLY (SELECT TOP (1) q.[Status], q.ResultTitle FROM wf.Instances q WHERE q.EntityName = 'FormRecord' AND q.EntityId = r.Id ORDER BY q.Id DESC) w");
            return sql.ToString();

            void Columns(string alias, FormField f)
            {
                // «خیر» در فرم ذخیره نمی‌شود
                sql.Append(f.Type == YesNo ? $", ISNULL({alias}.{f.Key}, 0) AS {f.Key}" : $", {alias}.{f.Key}");
                if (f.Type.IsReference()) sql.Append($", {alias}.{f.Key}_T");
            }

            static string Cell(FormField f)
            {
                var column = f.Type.IsNumeric() || f.Type == YesNo ? "NumberValue" : f.Type == Date ? "DateValue" : f.Type.IsReference() ? "RefId" : "TextValue";
                var value = $", MAX(CASE WHEN x.FieldKey = '{f.Key}' THEN x.{column} END) AS {f.Key}";
                return f.Type.IsReference() ? $"{value}, MAX(CASE WHEN x.FieldKey = '{f.Key}' THEN x.RefTitle END) AS {f.Key}_T" : value;
            }
        }
    }
}
