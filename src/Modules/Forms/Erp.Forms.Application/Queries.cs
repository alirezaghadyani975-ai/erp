using System.Text;
using Erp.Forms.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Forms.Application;

/// <summary>نتیجه خام یک پرس‌وجو.</summary>
/// <param name="More">ردیف‌های بیشتری بود که نیامد.</param>
public sealed record QueryResult(List<QueryField> Columns, List<object?[]> Rows, bool More);

/// <summary>
/// اجرای SQL با کاربر بسته erp_query روی اتصال جدا: فقط خواندن همین دیتابیس، با مهلت و سقف ردیف. متن کاربر هیچ‌وقت با حساب برنامه اجرا نمی‌شود.
/// </summary>
public interface IQueryRunner
{
    Task<QueryResult> RunAsync(string sql, IReadOnlyList<QueryField> inputs, IReadOnlyDictionary<string, FieldValue> values, int maxRows, CancellationToken ct);

    /// <summary>اجرای گزارش: مهلت بیشتر و نام آزاد ستون‌ها.</summary>
    /// <param name="procedure"><paramref name="text"/> نام روالی در schema rep است؛ هر تغییری که روال بدهد برگردانده می‌شود.</param>
    Task<QueryResult> RunReportAsync(string text, bool procedure, IReadOnlyList<QueryField> inputs, IReadOnlyDictionary<string, FieldValue> values, int maxRows, CancellationToken ct);

    /// <summary>روال‌های schema rep با ورودی‌هایشان.</summary>
    Task<List<ProcedureInfo>> ProceduresAsync(CancellationToken ct);
}

/// <summary>پرس‌وجویی که طراح فرم و فرایند انتخاب می‌کند.</summary>
/// <param name="Key">std.* آماده، q.کد دلخواه.</param>
/// <param name="IsTable">برای پر کردن جدول ساخته شده (چند ردیف).</param>
public sealed record QueryInfoDto(string Key, string Title, string Group, string? Description, QueryShape Shape, bool IsTable);

public sealed record QueryListItemDto(int Id, string Code, string Title, string? Description, bool IsActive, int Inputs, List<string> UsedIn);

public sealed record QueryDto(int Id, string Code, string Title, string? Description, string Sql, QueryShape Shape, bool IsActive);

public sealed record SaveQueryRequest(string Title, string? Description, string Sql, QueryShape Shape, bool IsActive = true);

/// <summary>پرس‌وجوهای آماده برنامه. ورودی‌ها با همان نام پارامتر SQL‌اند؛ ستون مرجع همراه ستون عنوانش می‌آید.</summary>
public static class ReadyQueries
{
    /// <param name="Permission">طراح باید مجوز دیدن همین اطلاعات را داشته باشد تا بتواند آن را در فرمی بگذارد.</param>
    public sealed record Ready(string Key, string Title, string Group, string? Description, string Permission, QueryShape Shape, string Sql, bool IsTable = false);

    private static QueryField In(string name, string title, FieldType type, bool optional = false) => new() { Name = name, Title = title, Type = type, Optional = optional };
    private static QueryField Out(string name, string title, FieldType type, string? titleColumn = null) => new() { Name = name, Title = title, Type = type, TitleColumn = titleColumn };
    private static QueryShape Shape(QueryField[] inputs, QueryField[] outputs) => new() { Inputs = [.. inputs], Outputs = [.. outputs] };

    private static readonly QueryField Item = In("item", "کالا", FieldType.Item), Person = In("person", "شخص", FieldType.Person);

    public static readonly IReadOnlyList<Ready> All =
    [
        new("std.stock", "موجودی کالا", "انبار", "موجودی همه انبارها، یا فقط انباری که نام یا کدش داده شود.", "inv.kardex.view",
            Shape([Item, In("warehouse", "نام یا کد انبار", FieldType.Text, true)],
                [Out("quantity", "موجودی", FieldType.Number), Out("unit", "واحد", FieldType.Text), Out("min_stock", "نقطه سفارش", FieldType.Number), Out("code", "کد کالا", FieldType.Text)]),
            """
            SELECT ISNULL((SELECT SUM(CASE WHEN d.DocType < 10 THEN l.Quantity ELSE -l.Quantity END)
                           FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId JOIN inv.Warehouses w ON w.Id = d.WarehouseId
                           WHERE l.ItemId = i.Id AND (@warehouse IS NULL OR w.Title = @warehouse OR w.Code = @warehouse)), 0) AS quantity,
                   u.Title AS unit, i.MinStock AS min_stock, i.Code AS code
            FROM inv.Items i LEFT JOIN base.Units u ON u.Id = i.UnitId WHERE i.Id = @item
            """),
        new("std.stock_all", "موجودی کالا به تفکیک انبار", "انبار", null, "inv.kardex.view",
            Shape([Item], [Out("warehouse", "انبار", FieldType.Text), Out("quantity", "موجودی", FieldType.Number)]),
            """
            SELECT w.Title AS warehouse, SUM(CASE WHEN d.DocType < 10 THEN l.Quantity ELSE -l.Quantity END) AS quantity
            FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId JOIN inv.Warehouses w ON w.Id = d.WarehouseId
            WHERE l.ItemId = @item GROUP BY w.Title HAVING SUM(CASE WHEN d.DocType < 10 THEN l.Quantity ELSE -l.Quantity END) <> 0 ORDER BY w.Title
            """, true),
        new("std.reorder", "کالاهای زیر نقطه سفارش", "انبار", "کالاهایی که موجودی همه انبارهایشان از نقطه سفارش کمتر است.", "inv.kardex.view",
            Shape([], [Out("item", "کالا", FieldType.Item, "item_title"), Out("quantity", "موجودی", FieldType.Number), Out("min_stock", "نقطه سفارش", FieldType.Number), Out("shortage", "کسری", FieldType.Number)]),
            """
            SELECT x.Id AS item, x.Title AS item_title, x.Quantity AS quantity, x.MinStock AS min_stock, x.MinStock - x.Quantity AS shortage
            FROM (SELECT i.Id, i.Title, i.MinStock, ISNULL((SELECT SUM(CASE WHEN d.DocType < 10 THEN l.Quantity ELSE -l.Quantity END)
                         FROM inv.StockDocLines l JOIN inv.StockDocs d ON d.Id = l.DocId WHERE l.ItemId = i.Id), 0) AS Quantity
                  FROM inv.Items i WHERE i.IsActive = 1 AND i.MinStock IS NOT NULL) x
            WHERE x.Quantity < x.MinStock ORDER BY x.Title
            """, true),
        new("std.item", "مشخصات کالا", "انبار", null, "inv.item.view",
            Shape([Item], [Out("code", "کد کالا", FieldType.Text), Out("unit", "واحد", FieldType.Text), Out("group_title", "گروه", FieldType.Text), Out("sales_price", "قیمت فروش", FieldType.Amount), Out("barcode", "بارکد", FieldType.Text)]),
            """
            SELECT i.Code AS code, u.Title AS unit, g.Title AS group_title, i.SalesPrice AS sales_price, i.Barcode AS barcode
            FROM inv.Items i LEFT JOIN base.Units u ON u.Id = i.UnitId LEFT JOIN inv.ItemGroups g ON g.Id = i.GroupId WHERE i.Id = @item
            """),
        new("std.last_purchase", "آخرین خرید کالا", "خرید", null, "pur.invoice.view",
            Shape([Item], [Out("price", "فی", FieldType.Amount), Out("date", "تاریخ", FieldType.Date), Out("supplier", "فروشنده", FieldType.Person, "supplier_name"), Out("quantity", "مقدار", FieldType.Number), Out("invoice", "شماره فاکتور", FieldType.Number)]),
            """
            SELECT TOP (1) l.UnitPrice AS price, v.DocDate AS date, v.SupplierId AS supplier, p.DisplayName AS supplier_name, l.Quantity AS quantity, v.DocNo AS invoice
            FROM pur.PurchaseInvoiceLines l JOIN pur.PurchaseInvoices v ON v.Id = l.InvoiceId JOIN base.Persons p ON p.Id = v.SupplierId
            WHERE l.ItemId = @item ORDER BY v.DocDate DESC, v.Id DESC
            """),
        new("std.last_sale", "آخرین فروش کالا", "فروش", "به همین مشتری، یا اگر مشتری داده نشود به هر کس.", "sls.invoice.view",
            Shape([Item, In("customer", "مشتری", FieldType.Person, true)], [Out("price", "فی", FieldType.Amount), Out("date", "تاریخ", FieldType.Date), Out("customer_name", "مشتری", FieldType.Text), Out("quantity", "مقدار", FieldType.Number)]),
            """
            SELECT TOP (1) l.UnitPrice AS price, v.DocDate AS date, p.DisplayName AS customer_name, l.Quantity AS quantity
            FROM sls.SalesInvoiceLines l JOIN sls.SalesInvoices v ON v.Id = l.InvoiceId JOIN base.Persons p ON p.Id = v.CustomerId
            WHERE l.ItemId = @item AND (@customer IS NULL OR v.CustomerId = @customer) ORDER BY v.DocDate DESC, v.Id DESC
            """),
        new("std.quote_lines", "ردیف‌های پیش‌فاکتور", "فروش", null, "sls.quote.view",
            Shape([In("quote", "پیش‌فاکتور", FieldType.AppDocument)], [Out("item", "کالا", FieldType.Item, "item_title"), Out("quantity", "مقدار", FieldType.Number), Out("price", "فی", FieldType.Amount), Out("discount", "تخفیف", FieldType.Amount), Out("amount", "مبلغ", FieldType.Amount)]),
            """
            SELECT l.ItemId AS item, i.Title AS item_title, l.Quantity AS quantity, l.UnitPrice AS price, l.Discount AS discount, l.Amount AS amount
            FROM sls.QuoteLines l JOIN inv.Items i ON i.Id = l.ItemId WHERE l.QuoteId = @quote ORDER BY l.RowNo
            """, true),
        new("std.sales_invoice_lines", "ردیف‌های فاکتور فروش", "فروش", null, "sls.invoice.view",
            Shape([In("invoice", "فاکتور فروش", FieldType.AppDocument)], [Out("item", "کالا", FieldType.Item, "item_title"), Out("quantity", "مقدار", FieldType.Number), Out("price", "فی", FieldType.Amount), Out("amount", "مبلغ", FieldType.Amount)]),
            """
            SELECT l.ItemId AS item, i.Title AS item_title, l.Quantity AS quantity, l.UnitPrice AS price, l.Amount AS amount
            FROM sls.SalesInvoiceLines l JOIN inv.Items i ON i.Id = l.ItemId WHERE l.InvoiceId = @invoice ORDER BY l.RowNo
            """, true),
        new("std.purchase_invoice_lines", "ردیف‌های فاکتور خرید", "خرید", null, "pur.invoice.view",
            Shape([In("invoice", "فاکتور خرید", FieldType.AppDocument)], [Out("item", "کالا", FieldType.Item, "item_title"), Out("quantity", "مقدار", FieldType.Number), Out("price", "فی", FieldType.Amount), Out("amount", "مبلغ", FieldType.Amount)]),
            """
            SELECT l.ItemId AS item, i.Title AS item_title, l.Quantity AS quantity, l.UnitPrice AS price, l.Amount AS amount
            FROM pur.PurchaseInvoiceLines l JOIN inv.Items i ON i.Id = l.ItemId WHERE l.InvoiceId = @invoice ORDER BY l.RowNo
            """, true),
        new("std.customer_credit", "اعتبار مشتری", "فروش", "بدهی، چک‌های وصول‌نشده و جای خالی تا سقف اعتبار.", "sls.customer.view",
            Shape([Person], [Out("balance", "بدهی", FieldType.Amount), Out("open_cheques", "چک وصول‌نشده", FieldType.Amount), Out("bounced", "چک برگشتی", FieldType.Amount), Out("credit_limit", "سقف اعتبار", FieldType.Amount), Out("room", "جای خالی تا سقف", FieldType.Amount)]),
            """
            SELECT x.Balance AS balance, x.OpenCheques AS open_cheques, x.BouncedCheques AS bounced, t.CreditLimit AS credit_limit,
                   t.CreditLimit - x.Balance - x.OpenCheques - x.BouncedCheques AS room
            FROM sls.vCustomerExposure x LEFT JOIN sls.CustomerTerms t ON t.PersonId = x.PersonId WHERE x.PersonId = @person
            """),
        new("std.open_invoices", "فاکتورهای باز شخص", "مالی", "فاکتورهای فروش، خرید و هزینه که هنوز کامل تسویه نشده‌اند.", "acc.report.ledger",
            Shape([Person], [Out("kind", "نوع", FieldType.Text), Out("doc_no", "شماره", FieldType.Number), Out("date", "تاریخ", FieldType.Date), Out("due", "سررسید", FieldType.Date), Out("total", "مبلغ", FieldType.Amount), Out("remaining", "مانده", FieldType.Amount)]),
            """
            SELECT CASE v.Kind WHEN 1 THEN N'فروش' WHEN 2 THEN N'خرید' WHEN 3 THEN N'هزینه' WHEN 4 THEN N'خرید دارایی' ELSE N'فروش دارایی' END AS kind,
                   v.DocNo AS doc_no, v.DocDate AS date, v.DueDate AS due, v.Total AS total, v.Total - v.Returned - v.Settled AS remaining
            FROM trs.vInvoices v WHERE v.PersonId = @person AND v.Total - v.Returned - v.Settled > 0 ORDER BY v.DocDate
            """, true),
        new("std.person_balance", "مانده حساب شخص", "مالی", "جمع همه معین‌ها از سندهای موقت و دائم سال جاری؛ مثبت = بدهکار.", "acc.report.ledger",
            Shape([Person], [Out("balance", "مانده", FieldType.Amount), Out("last_date", "آخرین گردش", FieldType.Date)]),
            """
            DECLARE @year SMALLINT = (SELECT TOP (1) Id FROM fin.FiscalYears WHERE StartDate <= CAST(GETDATE() AS DATE) ORDER BY StartDate DESC);
            SELECT ISNULL(SUM(l.Debit - l.Credit), 0) AS balance, MAX(v.VoucherDate) AS last_date
            FROM fin.VoucherLines l JOIN fin.Vouchers v ON v.Id = l.VoucherId
            WHERE v.FiscalYearId = @year AND v.[Status] IN (2, 3) AND v.VoucherType <> 4
              AND EXISTS (SELECT 1 FROM fin.DetailAccounts d WHERE d.PersonId = @person AND d.Id IN (l.Detail1Id, l.Detail2Id, l.Detail3Id, l.Detail4Id, l.Detail5Id, l.Detail6Id))
            """),
        new("std.account_balance", "مانده معین", "مالی", "مانده یک معین در سال جاری؛ مثبت = بدهکار.", "acc.report.ledger",
            Shape([In("account", "کد معین", FieldType.Text)], [Out("balance", "مانده", FieldType.Amount), Out("title", "عنوان معین", FieldType.Text)]),
            """
            DECLARE @year SMALLINT = (SELECT TOP (1) Id FROM fin.FiscalYears WHERE StartDate <= CAST(GETDATE() AS DATE) ORDER BY StartDate DESC);
            SELECT ISNULL((SELECT SUM(l.Debit - l.Credit) FROM fin.VoucherLines l JOIN fin.Vouchers v ON v.Id = l.VoucherId
                           WHERE l.AccountId = a.Id AND v.FiscalYearId = @year AND v.[Status] IN (2, 3) AND v.VoucherType <> 4), 0) AS balance, a.Title AS title
            FROM fin.Accounts a WHERE a.Code = @account
            """),
        new("std.center_cost", "هزینه یک مرکز در بازه", "مالی", "جمع هزینه‌های ثبت‌شده برای یک مرکز هزینه؛ برای مقایسه با بودجه.", "acc.report.ledger",
            Shape([In("center", "مرکز هزینه", FieldType.CostCenter), In("from", "از تاریخ", FieldType.Date, true), In("to", "تا تاریخ", FieldType.Date, true)], [Out("amount", "جمع هزینه", FieldType.Amount)]),
            """
            SELECT ISNULL(SUM(l.Debit - l.Credit), 0) AS amount
            FROM fin.VoucherLines l JOIN fin.Vouchers v ON v.Id = l.VoucherId JOIN fin.Accounts a ON a.Id = l.AccountId
            WHERE a.CostNature IS NOT NULL AND v.[Status] IN (2, 3) AND v.VoucherType NOT IN (4) AND (@from IS NULL OR v.VoucherDate >= @from) AND (@to IS NULL OR v.VoucherDate <= @to)
              AND EXISTS (SELECT 1 FROM fin.DetailAccounts d JOIN fin.DetailTypes t ON t.Id = d.DetailTypeId
                          WHERE t.OwnerModule = 'cost_centers' AND d.SourceEntityId = @center AND d.Id IN (l.Detail1Id, l.Detail2Id, l.Detail3Id, l.Detail4Id, l.Detail5Id, l.Detail6Id))
            """),
        new("std.employee", "مشخصات کارمند", "کارکنان", "پست، واحد و مدیر از چارت سازمانی امروز.", "hr.employee.view",
            Shape([In("employee", "کارمند", FieldType.Employee)], [Out("personnel_no", "شماره پرسنلی", FieldType.Text), Out("position", "پست", FieldType.Text), Out("unit", "واحد", FieldType.OrgUnit, "unit_title"),
                Out("center", "مرکز هزینه", FieldType.CostCenter, "center_title"), Out("hire_date", "تاریخ استخدام", FieldType.Date), Out("mobile", "موبایل", FieldType.Text)]),
            """
            SELECT e.PersonnelNo AS personnel_no, x.Title AS position, x.OrgUnitId AS unit, x.UnitTitle AS unit_title, e.CostCenterId AS center, c.Title AS center_title,
                   e.HireDate AS hire_date, p.Mobile AS mobile
            FROM hr.Employees e JOIN base.Persons p ON p.Id = e.PersonId LEFT JOIN cost.CostCenters c ON c.Id = e.CostCenterId
            OUTER APPLY (SELECT TOP (1) s.Title, s.OrgUnitId, us.Title AS UnitTitle
                         FROM hr.Assignments a
                         CROSS APPLY (SELECT TOP (1) ps.Title, ps.OrgUnitId FROM hr.PositionStates ps WHERE ps.PositionId = a.PositionId AND ps.FromDate <= CAST(GETDATE() AS DATE) ORDER BY ps.FromDate DESC) s
                         CROSS APPLY (SELECT TOP (1) u.Title FROM hr.OrgUnitStates u WHERE u.OrgUnitId = s.OrgUnitId AND u.FromDate <= CAST(GETDATE() AS DATE) ORDER BY u.FromDate DESC) us
                         WHERE a.EmployeeId = e.Id AND a.StartDate <= CAST(GETDATE() AS DATE) AND (a.EndDate IS NULL OR a.EndDate >= CAST(GETDATE() AS DATE)) ORDER BY a.Kind) x
            WHERE e.Id = @employee
            """),
    ];

    public static Ready? Find(string? key) => All.FirstOrDefault(q => q.Key == key);
}

/// <summary>پرس‌وجوها: فهرست برای طراح، ساخت و آزمایش پرس‌وجوی دلخواه، و اجرا در کارهای خودکار.</summary>
public class QueryService(IFormsDbContext db, IQueryRunner runner, IAccessControl access, ICurrentUser user, TimeProvider clock)
{
    public const int MaxRows = 500;

    /// <summary>همه پرس‌وجوهایی که طراح می‌تواند انتخاب کند: آماده‌هایی که مجوز دیدنشان را دارد و دلخواه‌های فعال.</summary>
    public async Task<List<QueryInfoDto>> CatalogAsync(CancellationToken ct)
    {
        access.DemandAny(FormsPermissions.Design, FormsPermissions.Process, FormsPermissions.Query);
        var own = await db.Queries.AsNoTracking().Where(q => q.IsActive).OrderBy(q => q.Title).ToListAsync(ct);
        return [.. own.Select(q => new QueryInfoDto($"q.{q.Code}", q.Title, "پرس‌وجوهای شرکت", q.Description, q.Shape, false)),
            .. ReadyQueries.All.Where(q => access.Has(q.Permission)).Select(q => new QueryInfoDto(q.Key, q.Title, q.Group, q.Description, q.Shape, q.IsTable))];
    }

    public async Task<List<QueryListItemDto>> ListAsync(CancellationToken ct)
    {
        access.Demand(FormsPermissions.Query);
        var queries = await db.Queries.AsNoTracking().OrderBy(q => q.Title).ToListAsync(ct);
        var forms = await db.Forms.AsNoTracking().Select(f => new { f.Title, f.DraftJson }).ToListAsync(ct);
        var processes = await db.Processes.AsNoTracking().Select(p => new { p.Title, p.DraftJson }).ToListAsync(ct);
        return queries.Select(q => new QueryListItemDto(q.Id, q.Code, q.Title, q.Description, q.IsActive, q.Shape.Inputs.Count,
            [.. forms.Where(f => Uses(f.DraftJson, q.Code)).Select(f => $"فرم {f.Title}"), .. processes.Where(p => Uses(p.DraftJson, q.Code)).Select(p => $"فرایند {p.Title}")])).ToList();
    }

    private static bool Uses(string json, string code) => json.Contains($"\"q.{code}\"", StringComparison.Ordinal);

    public async Task<QueryDto> GetAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Query);
        var q = await db.Queries.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("پرس‌وجو پیدا نشد.");
        return new QueryDto(q.Id, q.Code, q.Title, q.Description, q.SqlText, q.Shape, q.IsActive);
    }

    /// <summary>متن و شکل یک پرس‌وجوی آماده برای شروع نوشتن.</summary>
    public SaveQueryRequest CopyOf(string key)
    {
        access.Demand(FormsPermissions.Query);
        var q = ReadyQueries.Find(key) ?? throw new NotFoundException("پرس‌وجو پیدا نشد.");
        return new SaveQueryRequest($"{q.Title} (کپی)", q.Description, q.Sql, FormJson.Read<QueryShape>(FormJson.Write(q.Shape)));
    }

    public async Task<int> SaveAsync(int? id, SaveQueryRequest r, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Query);
        FormQuery q;
        if (id is int existing) q = await db.Queries.FirstOrDefaultAsync(x => x.Id == existing, ct) ?? throw new NotFoundException("پرس‌وجو پیدا نشد.");
        else db.Add(q = new FormQuery("q" + Convert.ToHexStringLower(Guid.NewGuid().ToByteArray())[..8], user.UserId, clock.GetUtcNow().UtcDateTime));
        if (r.Shape.Outputs.Count == 0) throw new DomainException("ستون‌های خروجی هنوز معلوم نیست؛ اول «اجرای آزمایشی» را بزنید.");
        q.Update(r.Title, r.Description, r.Sql, r.Shape, r.IsActive);
        if (await db.Queries.AnyAsync(x => x.Id != q.Id && x.Title == q.Title, ct)) throw new DomainException($"پرس‌وجوی «{q.Title}» قبلاً ساخته شده است.");
        await db.SaveChangesAsync(ct);
        return q.Id;
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Query);
        var used = (await ListAsync(ct)).FirstOrDefault(q => q.Id == id) ?? throw new NotFoundException("پرس‌وجو پیدا نشد.");
        if (used.UsedIn.Count > 0) throw new DomainException($"این پرس‌وجو در {string.Join("، ", used.UsedIn)} به کار رفته و حذف نمی‌شود.");
        // نسخه‌های منتشرشده قبلی هم ممکن است هنوز صدایش بزنند
        var key = $"\"q.{used.Code}\"";
        if (await db.Versions.AnyAsync(v => v.DefinitionJson.Contains(key), ct) || await db.ProcessVersions.AnyAsync(v => v.DefinitionJson.Contains(key), ct))
            throw new DomainException("یک نسخه منتشرشده هنوز این پرس‌وجو را صدا می‌زند؛ به‌جای حذف، غیرفعالش کنید.");
        db.Remove(await db.Queries.FirstAsync(x => x.Id == id, ct));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>اجرای آزمایشی متن ذخیره‌نشده؛ ستون‌های خروجی هم از همین پیدا می‌شود.</summary>
    public Task<QueryResult> TestAsync(string sql, List<QueryField> inputs, Dictionary<string, FieldValue> values, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Query);
        return runner.RunAsync(sql, inputs, values, 50, ct);
    }

    /// <summary>اجرا از یک کار خودکار؛ مجوز را طراح هنگام انتشار داشته است.</summary>
    internal async Task<(QueryShape Shape, List<Dictionary<string, FieldValue>> Rows)> ExecuteAsync(string key, IReadOnlyDictionary<string, FieldValue> args, CancellationToken ct)
    {
        string sql, title;
        QueryShape shape;
        if (ReadyQueries.Find(key) is { } ready) (sql, shape, title) = (ready.Sql, ready.Shape, ready.Title);
        else
        {
            var code = key.StartsWith("q.", StringComparison.Ordinal) ? key[2..] : key;
            var q = await db.Queries.AsNoTracking().FirstOrDefaultAsync(x => x.Code == code, ct) ?? throw new DomainException("پرس‌وجویی که این کار لازم دارد حذف شده است.");
            if (!q.IsActive) throw new DomainException($"پرس‌وجوی «{q.Title}» غیرفعال است.");
            (sql, shape, title) = (q.SqlText, q.Shape, q.Title);
        }
        foreach (var input in shape.Inputs.Where(i => !i.Optional))
            if (!args.TryGetValue(input.Name, out var v) || v.IsEmpty(input.Type)) throw new DomainException($"برای «{title}» اول «{input.Title}» را پر کنید.");
        var result = await runner.RunAsync(sql, shape.Inputs, args, MaxRows, ct);
        var index = result.Columns.Select((c, i) => (c.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.OrdinalIgnoreCase);
        return (shape, result.Rows.Select(row => shape.Outputs.Where(o => index.ContainsKey(o.Name)).ToDictionary(o => o.Name, o => ToValue(o, row, index))).ToList());
    }

    private static FieldValue ToValue(QueryField o, object?[] row, Dictionary<string, int> index)
    {
        var raw = row[index[o.Name]];
        if (raw is null) return new();
        if (o.Type.IsReference())
        {
            var title = o.TitleColumn is not null && index.TryGetValue(o.TitleColumn, out var t) ? row[t]?.ToString() : null;
            try { return new() { RefId = Convert.ToInt64(raw, System.Globalization.CultureInfo.InvariantCulture), Title = title ?? raw.ToString() }; }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { throw new DomainException($"ستون «{o.Title}» پرس‌وجو باید شناسه (عدد) باشد."); }
        }
        return raw switch
        {
            DateOnly d => new() { Date = d, Text = Erp.SharedKernel.Calendar.PersianDate.ToPersian(d) },
            DateTime d => new() { Date = DateOnly.FromDateTime(d), Text = Erp.SharedKernel.Calendar.PersianDate.ToPersian(DateOnly.FromDateTime(d)) },
            bool b => new() { Number = b ? 1 : 0, Text = b ? "بله" : "خیر" },
            string s => FormText.Parse(o.Type, s),
            IConvertible n => Numeric(n),
            _ => new() { Text = raw.ToString() },
        };
        static FieldValue Numeric(IConvertible n)
        {
            var d = n.ToDecimal(System.Globalization.CultureInfo.InvariantCulture);
            return new() { Number = d, Text = d.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) };
        }
    }

    /// <summary>پرس‌وجوهایی که در این کارها آمده هنوز هستند و طراح مجوز دیدن اطلاعاتشان را دارد؟ (هنگام انتشار)</summary>
    internal async Task DemandAsync(IEnumerable<ActionStep> steps, CancellationToken ct)
    {
        foreach (var key in steps.Where(s => s.Kind == StepKind.Query).Select(s => s.Query).OfType<string>().Distinct())
        {
            if (ReadyQueries.Find(key) is { } ready)
            {
                if (!access.Has(ready.Permission)) throw new ForbiddenException($"برای گذاشتن «{ready.Title}» در فرم، خودتان باید مجوز دیدن همین اطلاعات را داشته باشید.");
            }
            else if (!key.StartsWith("q.", StringComparison.Ordinal) || !await db.Queries.AnyAsync(q => q.Code == key.Substring(2) && q.IsActive, ct))
                throw new DomainException("یکی از کارها پرس‌وجویی را صدا می‌زند که حذف یا غیرفعال شده است.");
        }
    }
}

/// <summary>
/// کمک هوش مصنوعی بدون وصل کردن برنامه به بیرون: برنامه یک متن کامل (قاعده‌ها، ساختار و خواسته کاربر) می‌سازد، کاربر آن را به هر
/// هوش مصنوعی‌ای که دارد می‌دهد و جواب را می‌چسباند. داده شرکت در متن نیست، فقط ساختار و عنوان‌ها؛ جواب هم مثل طرح دستی کنترل می‌شود.
/// </summary>
public class AiAssistService(IFormsDbContext db, IAccessControl access)
{
    private const string Values = """
        ValueExpr (a value): {"Mode":"Field","Field":"F1"} | {"Mode":"Formula","Formula":"F2 * F3"} | {"Mode":"Text","Text":"متن {F1}"} | {"Mode":"Today"} | {"Mode":"Me"} (current employee) | {"Mode":"Empty"} | {"Mode":"Fixed","Value":{"Text":"فوری"}} (Value has one of Text, Number, Date "yyyy-MM-dd"; YesNo is Number 1/0)
        Formula: numbers, field keys, + - * / ( ), comparisons < <= > >= = <> (result 1/0), MIN MAX ROUND(x,n) FLOOR CEILING ABS IF(cond,a,b), WORKDAYS(from,to) = working days between two dates inclusive (holidays excluded), ADDWORKDAYS(date,n) = date n working days later. Dates are day numbers. SUM_F5 = sum of table column F5, COUNT_F4 = rows of table F4. Text fields cannot be in formulas.
        Condition: {"Any":false,"Clauses":[{"Key":"F2","Op":"Greater","Value":{"Number":1000}}]} — Op: Equal NotEqual Less LessOrEqual Greater GreaterOrEqual Contains Empty NotEmpty; compare with another field by "Other":"F3" instead of Value; or {"Formula":"F2 > 2 * F3"}.
        """;

    private const string Steps = """
        ActionStep: {"Kind":..., "When":Condition(optional), "EachRow":"F4"(optional: repeat for every row of table F4), ...}
          SetField: Target (field key), Value (ValueExpr)
          Query: Query (key from the list below), Args {input name: ValueExpr}, Outputs {output column: field key}; to fill a table with all rows add "FillTable":"F4" and map outputs to its columns, "Append":true keeps old rows
          Message / Confirm / Stop: Text (may contain {F1}); Message has Level Info|Success|Warning
          CreateRecord: Form (form code), Map {target field key: ValueExpr}, RowsFrom (table here), RowsTo (table there), RowMap {target column: ValueExpr}, Target (optional CustomForm field that receives the link), Open
          UpdateRecord: Target (CustomForm field), Map {target field key: ValueExpr}
          OpenPage: Page (path starting with "/", may contain {F1})
          ClearRows: Target (table key)
        """;

    private async Task<string> ContextAsync(CancellationToken ct)
    {
        var text = new StringBuilder("Queries (key: title | inputs -> outputs):\n");
        foreach (var q in ReadyQueries.All.Where(q => access.Has(q.Permission))) text.AppendLine($"  {q.Key}: {q.Title} | {Names(q.Shape.Inputs)} -> {Names(q.Shape.Outputs)}{(q.IsTable ? " (many rows)" : "")}");
        foreach (var q in await db.Queries.AsNoTracking().Where(q => q.IsActive).ToListAsync(ct)) text.AppendLine($"  q.{q.Code}: {q.Title} | {Names(q.Shape.Inputs)} -> {Names(q.Shape.Outputs)}");
        text.AppendLine("Company forms (code: title | fields):");
        foreach (var f in await db.Forms.AsNoTracking().Include(f => f.Versions).Where(f => f.CurrentVersion != null).ToListAsync(ct))
            text.AppendLine($"  {f.Code}: {f.Title} | {Fields(FormDefinition.Parse(f.Published!.DefinitionJson))}");
        return text.ToString();
        static string Names(IEnumerable<QueryField> fields) => string.Join(", ", fields.Select(f => $"{f.Name} {f.Type} «{f.Title}»{(f.Optional ? " optional" : "")}"));
    }

    private static string Fields(FormDefinition def) =>
        string.Join(", ", def.Fields.Where(f => f.Type != FieldType.Heading).Select(f => $"{f.Key} {f.Type} «{f.Title}»{(f.Options.Count > 0 ? $" [{string.Join("|", f.Options)}]" : "")}{(f.IsTable ? $" ({string.Join(", ", f.Columns.Select(c => $"{c.Key} {c.Type} «{c.Title}»"))})" : "")}"));

    /// <summary>درخواست طراحی یا تغییر یک فرم.</summary>
    public async Task<string> FormPromptAsync(string request, FormDefinition current, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Design);
        return $$"""
            You design a form for a Persian (RTL) ERP. Answer with ONE JSON object only, no explanation. All titles, help texts and messages must be Persian.
            {"Fields":[Field...],"Rules":[{"Formula":"F3 >= F2","Message":"..."}],"OnNew":[ActionStep...],"BeforeSave":[ActionStep...],"AfterCreate":[ActionStep...],"LastKey":N}
            Field: {"Key":"F1","Type":...,"Title":"...","Help":"...","Required":true,"InList":true,"Width":6,...}
              Keys are F1, F2, ... unique also across table columns; LastKey = the biggest number used. Keep keys of existing fields unchanged.
              Type: Text LongText Number Amount Date YesNo Choice Person Employee Item CostCenter OrgUnit Lookup AppDocument CustomForm Computed Table Heading Button
              Width: 12 full, 6 half, 4 third. InList: column of the list page (about 3 fields). Number has Decimals, Min, Max. Choice has Options [..] (2 or more).
              Default: text, number, option, "1" for yes; "today" for Date; "me" for Employee.
              Lookup has Source (one of: city, province, country, person_group, org_rank, org_unit_type). CustomForm has Source (form code). AppDocument has Source (Quote SalesInvoice PurchaseInvoice Payment Receipt ExpenseInvoice StockDoc Voucher).
              Computed has Formula (and Decimals). Table has Columns [Field...] (no Table, Heading or LongText inside); numeric columns may have "Total":true.
              ShowIf {"Key":"F2","Value":"1"} : visible only when YesNo is "1"/"0" or Choice equals the option; the source field must not have its own ShowIf.
              Button has Steps [ActionStep...] that run on click; on any other input field Steps run when the user changes it. In a table column, Steps work on that row.
              Locked true: user cannot type in it (filled by steps).
            Rules must be true to save. BeforeSave may only contain SetField, Query, Message, Stop, ClearRows.
            {{Values}}
            {{Steps}}
            {{await ContextAsync(ct)}}
            {{(current.Fields.Count == 0 ? "The form is empty; design it completely." : $"Current form (change only what is asked, return the whole form):\n{FormJson.Export(current)}")}}

            Request (Persian): {{request}}
            """;
    }

    /// <summary>درخواست طراحی یا تغییر یک فرایند.</summary>
    public async Task<string> ProcessPromptAsync(string request, ProcessDefinition current, FormDefinition subject, string subjectTitle, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Process);
        return $$"""
            You design an approval / business process for a Persian (RTL) ERP. Answer with ONE JSON object only, no explanation. All titles must be Persian.
            {"Start":"Manual"|"OnCreate","StartTitle":"ارسال برای تأیید","StartWhen":Condition,"First":"N1","Nodes":[Node...],"LastKey":N,"Form":{"Fields":[...],"LastKey":N},"Gate":true|false}
            Node: {"Key":"N1","Kind":...,"Title":"...","Next":"N2",...} ; Next missing = this path ends.
              Task (people decide): "Assignee":Assignee, "Mode":"Any"|"All"|"Sequence"|"Majority", "Outcomes":[{"Key":"O1","Title":"تأیید","Style":"Approve"|"Reject"|"Return"|"Other","Next":"N2","NoteRequired":false}], "Help":"what to do", "Fields":{"F5":"Edit"|"Required"|"Hidden"}, "EditAll":true (for returning to requester), "DueHours":48 (holidays are skipped; "CalendarDays":true counts them), "OnDue":"Remind"|"Escalate"|"Decide", "DueOutcome":"O1", "SkipIfNobody":true, "SkipIfRepeated":true
              Condition: "Branches":[{"Title":"بیش از سقف","When":Condition,"Next":"N3"}] checked in order, otherwise Next
              Action: "Steps":[ActionStep...] (no Confirm, OpenPage)  ; Fork: "Branches":[{"Title":"...","Next":"N4"},...] run together ; Join: waits for all ; Wait: "Wait":"Duration","WaitHours":24 | "UntilDate","WaitField":"F3" | "UntilTrue","Until":Condition
              SubProcess: "Steps":[one CreateRecord], Next when approved, "NextRejected" ; End: "Result":"Approve"|"Reject"|"Other"
              Assignee: {"Kind":"Manager","Levels":1} | {"Kind":"ManagerChain","Levels":3} | {"Kind":"Requester"} | {"Kind":"Field","Field":"F1"} (Employee field) | {"Kind":"UnitHead","Field":"F2"} (OrgUnit field) | {"Kind":"Actor","Field":"N1"} (who did step N1). For a specific position, role or user use {"Kind":"Position"} | {"Kind":"Role"} | {"Kind":"User"} with no Refs; the user will choose it.
              Notify step: {"Kind":"Notify","To":Assignee,"Text":"..."}
            Form.Fields: extra inputs collected during the process, same as form fields but keys are PF1, PF2, ... (no Table, Computed or Button). Every path must finish at an End node. A reject usually needs NoteRequired.
            {{Values}}
            {{Steps}}
            {{await ContextAsync(ct)}}
            The process runs on «{{subjectTitle}}» with fields: {{Fields(subject)}}
            {{(current.Nodes.Count == 0 ? "The process is empty; design it completely." : $"Current process (change only what is asked, return the whole process):\n{FormJson.Export(current)}")}}

            Request (Persian): {{request}}
            """;
    }

    /// <summary>درخواست نوشتن یک پرس‌وجو، با ساختار جدول‌های برنامه.</summary>
    public async Task<string> QueryPromptAsync(string request, string? sql, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Query);
        return $$"""
            Write one read-only T-SQL query for Microsoft SQL Server (database of a Persian ERP). Answer with ONE JSON object only:
            {"Sql":"SELECT ...","Inputs":[{"Name":"item","Title":"کالا","Type":"Item","Optional":false}],"Outputs":[{"Name":"quantity","Title":"موجودی","Type":"Number"}]}
            Inputs are used as parameters (@item). Types: Text Number Amount Date YesNo Person Employee Item CostCenter OrgUnit AppDocument (the last six are ids; an output id column needs "TitleColumn":"name of the column that has its title").
            Column aliases are Latin; Titles are Persian. Only SELECT (DECLARE and CTE allowed); no writes, no procedures, no other databases.
            Dates in the database are Gregorian DATE. Notes: fin.Vouchers.Status 1 draft 2 temporary 3 permanent 9 void; VoucherType 4 closing. inv.StockDocs.DocType < 10 receipts, otherwise issues. Document totals = GrossAmount - DiscountAmount + VatAmount. frm.RecordValues holds company form values (RowNo 0 = header).
            Tables:
            {{await db.DescribeTablesAsync(ct)}}
            {{(string.IsNullOrWhiteSpace(sql) ? "" : $"Current query:\n{sql}\n")}}
            Request (Persian): {{PersianText.Normalize(request)}}
            """;
    }

    /// <summary>درخواست ساختن یا تغییر یک گزارش؛ SELECT فقط برای کسی که مجوزش را دارد.</summary>
    public async Task<string> ReportPromptAsync(string request, ReportDefinition current, List<DatasetInfoDto> datasets, CancellationToken ct)
    {
        access.Demand(FormsPermissions.Report);
        var sql = access.Has(FormsPermissions.Query);
        var text = new StringBuilder("""
            You design a report for a Persian (RTL) ERP. Answer with ONE JSON object only, no explanation. All titles must be Persian.
            {"Source":"Dataset","Dataset":"sales","Groups":[{"Field":"date","Unit":"Month","Title":"ماه"}],"Flat":false,"Pivot":{"Field":"customer"},"Columns":[Column...],"Filters":[Filter...],"SortBy":"C1","SortDesc":true,"Top":20,"Chart":["C1"],"Landscape":true,"Note":"..."}
            Groups: up to 6 row groupings; empty = detail list (one row per source row, columns without Agg). Exactly 2 groups = second level opens under the first, unless "Flat":true. Pivot (optional): its values become columns (at most 36 values).
            Unit is only for Date fields: Day, Month, Season, Year, MonthOfYear, WeekDay. SortBy is a column key or G1 (first group). Chart: one or two numeric column keys.
            Column: {"Key":"C1","Field":"amount","Title":"فروش","Agg":"Sum"} — Agg: Sum Count CountDistinct Average Min Max Share (percent of total); Count has no Field. With Groups or Pivot every column needs an Agg or a Formula.
              Formula column: {"Key":"C3","Title":"درصد سود","Formula":"C2 / C1 * 100","Kind":"Percent"} uses other column keys after aggregation (+ - * / ( ) MIN MAX ROUND IF); Kind: Text Code Number Amount Percent. "Hidden":true = only used in formulas. "Header":"..." groups columns under one heading.
            Filter: {"Key":"P1","Field":"date","Ask":true,"Default":"year"} asks the user when running (dates and numbers become a from/to range; Default for dates: today month last-month season year last-year; "Required":true; "Locked":true with Default "me" on an Employee field = only the current user's rows).
              Fixed filter: {"Key":"P2","Field":"amount","Op":"Greater","Value":{"Number":1000}} — Op: Equal NotEqual Less LessOrEqual Greater GreaterOrEqual Contains Empty NotEmpty; Value has one of Text, Number (YesNo is 1/0), Date "yyyy-MM-dd"; list of texts: "Values":["الف","ب"].
            "LastKey" = the biggest number used in C and P keys.

            Datasets (key: title | field type «title»):

            """);
        foreach (var d in datasets) text.AppendLine($"  {d.Key}: {d.Title}. {d.Description} | {string.Join(", ", d.Fields.Select(f => $"{f.Name} {f.Type} «{f.Title}»"))}");
        if (sql)
            text.AppendLine($$"""

                If no dataset fits, write T-SQL instead: {"Source":"Sql","Sql":"SELECT ...","Inputs":[{"Name":"from","Title":"از تاریخ","Type":"Date","Default":"year"}],"Outputs":[{"Name":"amount","Title":"مبلغ","Type":"Amount"}],"Columns":[...same as above, Field = output name...],"Groups":[...]}
                SELECT only (temp tables and variables are allowed), at most 20000 rows. Inputs are used as @from; an empty input is NULL so write (@from IS NULL OR v.DocDate >= @from). Types: Text Number Amount Date YesNo Person Employee Item CostCenter OrgUnit; references are ids and their Output has "TitleColumn" = the column that holds the name.
                Dates are Gregorian DATE; base.Calendar(Date, PersianYear, PersianMonth, PersianDay, PersianDate) converts to Persian. Posted vouchers have fin.Vouchers.Status IN (2,3). Stock documents with DocType < 10 are receipts, others are issues. Tables:
                {{await db.DescribeTablesAsync(ct)}}
                """);
        if (current.Columns.Count > 0) text.AppendLine().AppendLine("Current report, change it instead of starting over:").AppendLine(FormJson.Export(current));
        return text.AppendLine().Append($"Request (Persian): {request}").ToString();
    }
}

/// <summary>جواب هوش مصنوعی برای پرس‌وجو.</summary>
public sealed class QueryDraft
{
    public string Sql { get; set; } = "";
    public List<QueryField> Inputs { get; set; } = [];
    public List<QueryField> Outputs { get; set; } = [];
}
