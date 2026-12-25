using Erp.Accounting.Application;
using Erp.BaseData.Application;
using Erp.Costing.Application;
using Erp.Expenses.Application;
using Erp.Forms.Application;
using Erp.Security.Application;
using Erp.SharedKernel.Security;
using Erp.Treasury.Application;
using Microsoft.AspNetCore.Components.Routing;
using MudBlazor;
using A = Erp.Accounting.Application.AccountingPermissions;
using B = Erp.BaseData.Application.BaseDataPermissions;
using C = Erp.Costing.Application.CostingPermissions;
using S = Erp.Security.Application.SecurityPermissions;
using T = Erp.Treasury.Application.TreasuryPermissions;
using I = Erp.Inventory.Application.InventoryPermissions;
using PU = Erp.Purchases.Application.PurchasePermissions;
using SL = Erp.Sales.Application.SalesPermissions;
using H = Erp.Personnel.Application.PersonnelPermissions;
using PY = Erp.Payroll.Application.PayrollPermissions;
using PR = Erp.Production.Application.ProductionPermissions;
using AS = Erp.Assets.Application.AssetPermissions;

namespace Erp.Api.Components.Shared;

/// <summary>
/// منوی اصلی و مجوز لازم برای هر صفحه. منو فقط صفحه‌هایی را نشان می‌دهد که کاربر مجوز مشاهده‌شان را دارد
/// و گروهی که چیزی در آن نمانده پنهان می‌شود. باز کردن مستقیم آدرس صفحه بدون مجوز هم پیام «دسترسی ندارید» می‌دهد.
/// (کنترل اصلی همچنان در سرویس‌هاست.)
/// </summary>
public static class AppMenu
{
    public sealed record Node(string Title, string Icon, string? Href = null, string[]? Permissions = null,
        NavLinkMatch Match = NavLinkMatch.Prefix, bool Expanded = true, Node[]? Children = null)
    {
        public bool IsVisible(IAccessControl access) =>
            Children is { } children
                ? children.Any(c => c.IsVisible(access))
                : Permissions is null || Permissions.Any(access.Has);
    }

    private const string FormsModule = "فرم‌های شرکت", ReportsModule = "گزارش‌های شرکت";

    private static string[] P(params string[] keys) => keys;

    /// <summary>منو با فرم‌ها و گزارش‌هایی که خود شرکت ساخته است: هم‌گروه‌ها کنار هم، بی‌گروه‌ها اول.</summary>
    public static Node[] WithForms(IReadOnlyList<MenuFormDto> forms, IReadOnlyList<MenuReportDto> reports)
    {
        if (forms.Count == 0 && reports.Count == 0) return Tree;
        static Node[] Grouped(IEnumerable<(string? Group, Node Node)> items) => [.. items.Where(i => i.Group is null).Select(i => i.Node),
            .. items.Where(i => i.Group is not null).GroupBy(i => i.Group!).Select(g => new Node(g.Key, Icons.Material.Outlined.Folder, Children: [.. g.Select(i => i.Node)]))];
        var ownForms = Grouped(forms.Select(f => (f.MenuGroup, new Node(f.Title, Icons.Material.Outlined.Description, $"/f/{f.Code}", P(FormPermission.Of(f.Code, "view"))))).ToList());
        // فهرست گزارش‌ها را سرویس فقط با آن‌هایی می‌دهد که کاربر می‌بیند (سازنده گزارش خودش را بی‌مجوز جدا می‌بیند)
        var ownReports = Grouped(reports.Select(r => (r.MenuGroup, new Node(r.Title, Icons.Material.Outlined.Assessment, $"/r/{r.Code}"))).ToList());
        return [.. Tree.Select(n => n.Title == FormsModule ? n with { Children = [.. ownForms, .. n.Children!] } : n.Title == ReportsModule ? n with { Children = [.. ownReports, .. n.Children!] } : n)];
    }

    public static readonly Node[] Tree =
    [
        new("صفحه نخست", Icons.Material.Outlined.Home, "/", Match: NavLinkMatch.All),
        new("کارتابل", Icons.Material.Outlined.Inbox, "/tasks"),
        // ترتیب بلندمدت: فروش و خرید (عملیات تجاری)، انبار، (تولید)، بهای تمام‌شده، مالی
        new("فروش", Icons.Material.Outlined.PointOfSale, Children:
        [
            new("پیش‌فاکتور", Icons.Material.Outlined.RequestQuote, "/sales/quotes", P(SL.QuoteView)),
            new("سفارش فروش", Icons.Material.Outlined.ShoppingCartCheckout, "/sales/orders", P(SL.OrderView)),
            new("فاکتور فروش", Icons.Material.Outlined.Receipt, "/sales", P(SL.InvoiceView), NavLinkMatch.All),
            new("برگشت از فروش", Icons.Material.Outlined.AssignmentReturn, "/sales/returns", P(SL.ReturnView)),
            new("گزارش‌های فروش", Icons.Material.Outlined.Assessment, "/sales/reports", P(SL.ReportView)),
            new("اعتبار مشتریان", Icons.Material.Outlined.CreditScore, "/sales/customers", P(SL.CustomerView)),
            new("لیست‌های قیمت", Icons.Material.Outlined.Sell, "/sales/price-lists", P(SL.PriceListView)),
        ]),
        new("خرید", Icons.Material.Outlined.ShoppingCart, Children:
        [
            new("درخواست خرید", Icons.Material.Outlined.Assignment, "/purchases/requests", P(PU.RequestView)),
            new("استعلام قیمت", Icons.Material.Outlined.Balance, "/purchases/inquiries", P(PU.InquiryView)),
            new("سفارش خرید", Icons.Material.Outlined.ShoppingCartCheckout, "/purchases/orders", P(PU.OrderView)),
            new("فاکتور خرید", Icons.Material.Outlined.ReceiptLong, "/purchases", P(PU.InvoiceView), NavLinkMatch.All),
            new("خرید خارجی", Icons.Material.Outlined.DirectionsBoat, "/purchases/imports", P(PU.ImportView)),
            new("برگشت از خرید", Icons.Material.Outlined.RemoveShoppingCart, "/purchases/returns", P(PU.ReturnView)),
            new("پیشنهاد خرید", Icons.Material.Outlined.Lightbulb, "/purchases/suggestions", P(PU.RequestCreate)),
            new("گزارش‌های خرید", Icons.Material.Outlined.Assessment, "/purchases/reports", P(PU.ReportView)),
        ]),
        new("انبار", Icons.Material.Outlined.Warehouse, Children:
        [
            new("رسیدهای انبار", Icons.Material.Outlined.MoveToInbox, "/inventory/receipts", P(I.ReceiptView)),
            new("حواله‌های انبار", Icons.Material.Outlined.Outbox, "/inventory/issues", P(I.IssueView)),
            new("انتقال بین انبارها", Icons.Material.Outlined.SyncAlt, "/inventory/transfers", P(I.TransferView)),
            new("انبارگردانی", Icons.Material.Outlined.FactCheck, "/inventory/counts", P(I.CountView)),
            new("گزارش‌های انبار", Icons.Material.Outlined.Assessment, Expanded: false, Children:
            [
                new("کاردکس کالا", Icons.Material.Outlined.ViewList, "/inventory/kardex", P(I.Kardex)),
                new("موجودی انبارها", Icons.Material.Outlined.Inventory, "/inventory/balances", P(I.Kardex)),
                new("سری‌های ساخت و انقضا", Icons.Material.Outlined.QrCode2, "/inventory/lots", P(I.LotView)),
                new("گردش، فاکتورنشده و کنترل", Icons.Material.Outlined.Assessment, "/inventory/reports", P(I.Reports)),
            ]),
            new("تعاریف انبار", Icons.Material.Outlined.Tune, Expanded: false, Children:
            [
                new("کالا و خدمات", Icons.Material.Outlined.Inventory2, "/inventory/items", P(I.ItemView)),
                new("گروه‌های کالا", Icons.Material.Outlined.Category, "/inventory/groups", P(I.Groups)),
                new("انبارها", Icons.Material.Outlined.Warehouse, "/inventory/warehouses", P(I.Warehouses)),
                new("واحدهای سنجش", Icons.Material.Outlined.Straighten, "/inventory/units", P(I.ItemView)),
                new("انواع کالا", Icons.Material.Outlined.Category, "/inventory/categories", P(I.ItemView)),
            ]),
        ]),
        new("تولید", Icons.Material.Outlined.PrecisionManufacturing, Children:
        [
            new("دستورهای تولید", Icons.Material.Outlined.PlaylistPlay, "/production/orders", P(PR.OrderView)),
            new("گزارش‌های تولید", Icons.Material.Outlined.Assignment, "/production/reports", P(PR.ReportView)),
            new("برنامه‌ریزی مواد", Icons.Material.Outlined.EventNote, "/production/plan", P(PR.Plan)),
            new("بار مراکز تولید", Icons.Material.Outlined.Speed, "/production/load", P(PR.Plan)),
            new("گزارش‌های تحلیلی تولید", Icons.Material.Outlined.Assessment, "/production/analysis", P(PR.AnalysisView)),
            new("فرمول‌های ساخت", Icons.Material.Outlined.AccountTree, "/production/boms", P(PR.BomView)),
        ]),
        new("بهای تمام‌شده", Icons.Material.Outlined.Factory, Children:
        [
            new("نرخ ساعتی دستمزد مستقیم", Icons.Material.Outlined.Engineering, "/costing/labor-rates", P(C.LaborRateView)),
            new("جدول تسهیم و نرخ سربار", Icons.Material.Outlined.TableChart, "/costing/allocation", P(C.AllocationView)),
            new("محاسبه بهای تمام‌شده", Icons.Material.Outlined.Calculate, "/inventory/costing", P(I.Costing)),
            new("جذب کمتر/بیشتر", Icons.Material.Outlined.Balance, "/costing/absorption-report", P(C.AllocationView)),
            new("تعاریف بهای تمام‌شده", Icons.Material.Outlined.Tune, Expanded: false, Children:
            [
                new("مراکز هزینه", Icons.Material.Outlined.Hub, "/costing/centers", P(C.CenterView)),
                new("عوامل هزینه", Icons.Material.Outlined.Category, "/costing/factors", P(C.FactorView)),
                new("انواع مرکز هزینه", Icons.Material.Outlined.Lan, "/costing/center-types", P(C.CenterTypes)),
                new("مبنای تسهیم مراکز خدماتی", Icons.Material.Outlined.CallSplit, "/costing/service-bases", P(C.ServiceBaseView)),
            ]),
        ]),
        new("منابع انسانی", Icons.Material.Outlined.Badge, Children:
        [
            new("پرونده‌های پرسنلی", Icons.Material.Outlined.Badge, "/hr/employees", P(H.EmployeeView)),
            new("چارت سازمانی", Icons.Material.Outlined.AccountTree, Expanded: false, Children:
            [
                new("چارت سازمانی", Icons.Material.Outlined.AccountTree, "/hr/org", P(H.OrgView), NavLinkMatch.All),
                new("انتصاب‌ها", Icons.Material.Outlined.AssignmentInd, "/hr/assignments", P(H.OrgView)),
                new("جانشین‌ها", Icons.Material.Outlined.SwapHoriz, "/hr/substitutes", P(H.OrgView)),
                new("کاربران و کارکنان", Icons.Material.Outlined.ManageAccounts, "/hr/org/users", P(H.OrgUsers)),
                new("گزارش‌های چارت", Icons.Material.Outlined.Assessment, "/hr/org/reports", P(H.OrgView)),
            ]),
            new("محاسبه حقوق", Icons.Material.Outlined.Calculate, "/payroll/runs", P(PY.RunView)),
            new("احکام حقوقی", Icons.Material.Outlined.HistoryEdu, "/payroll/decrees", P(PY.DecreeView)),
            new("وام و مساعده", Icons.Material.Outlined.Savings, "/payroll/loans", P(PY.LoanView)),
            new("تسویه حساب", Icons.Material.Outlined.Logout, "/payroll/settlement", P(PY.RunEdit)),
            new("گزارش‌های حقوق", Icons.Material.Outlined.Assessment, Expanded: false, Children:
            [
                new("لیست حقوق و دستمزد", Icons.Material.Outlined.TableChart, "/payroll/reports?type=register", P(PY.ReportView)),
                new("کارکرد ماهانه", Icons.Material.Outlined.EventNote, "/payroll/reports?type=attendance", P(PY.ReportView)),
                new("کاردکس مرخصی", Icons.Material.Outlined.BeachAccess, "/payroll/reports?type=leave", P(PY.ReportView)),
                new("خلاصه سالانه اقلام", Icons.Material.Outlined.CalendarViewMonth, "/payroll/reports?type=summary", P(PY.ReportView)),
                new("سوابق حقوق کارمند", Icons.Material.Outlined.PersonSearch, "/payroll/reports?type=history", P(PY.ReportView)),
                new("هزینه حقوق به تفکیک مرکز", Icons.Material.Outlined.Hub, "/payroll/reports?type=cost", P(PY.ReportView)),
                new("مانده ذخیره عیدی و سنوات", Icons.Material.Outlined.Savings, "/payroll/reports?type=provisions", P(PY.ReportView)),
            ]),
            new("تعاریف کارگزینی و حقوق", Icons.Material.Outlined.Tune, Expanded: false, Children:
            [
                new("اقلام حقوق", Icons.Material.Outlined.Functions, "/payroll/items", P(PY.Setup)),
                new("پارامترهای قانونی سال", Icons.Material.Outlined.Gavel, "/payroll/params", P(PY.Setup)),
                new("گروه‌های استخدامی", Icons.Material.Outlined.Groups, "/payroll/groups", P(PY.TemplateView)),
                new("الگوهای محاسبه", Icons.Material.Outlined.AccountTree, "/payroll/templates", P(PY.TemplateView)),
                new("کارگاه‌های بیمه", Icons.Material.Outlined.Business, "/hr/workshops", P(H.Setup)),
                new("مشاغل", Icons.Material.Outlined.Work, "/hr/jobs", P(H.Setup)),
            ]),
        ]),
        new("مالی", Icons.Material.Outlined.AccountBalanceWallet, Children:
        [
            new("حسابداری", Icons.Material.Outlined.Calculate, Expanded: false, Children:
            [
                new("اسناد حسابداری", Icons.Material.Outlined.ReceiptLong, "/vouchers", P(A.VoucherView), NavLinkMatch.All),
                new("ورود سند از اکسل", Icons.Material.Outlined.UploadFile, "/vouchers/import", P(A.VoucherCreate)),
                new("سندهای الگو", Icons.Material.Outlined.LibraryBooks, "/vouchers/templates", P(A.VoucherCreate)),
                new("ترتیب و دائم کردن اسناد", Icons.Material.Outlined.FormatListNumbered, "/vouchers/numbering", P(A.VoucherPermanent, A.VoucherRenumber)),
                new("تسعیر ارز", Icons.Material.Outlined.CurrencyExchange, "/accounting/revaluation", P(A.Revalue)),
                new("گزارش‌ها", Icons.Material.Outlined.Assessment, Expanded: false, Children:
                [
                    new("تراز آزمایشی", Icons.Material.Outlined.TableChart, "/reports/trial-balance", P(A.TrialBalance)),
                    new("مرور حساب‌ها", Icons.Material.Outlined.ManageSearch, "/reports/review", P(A.Review)),
                    new("تراز مقایسه‌ای", Icons.Material.Outlined.CompareArrows, "/reports/analysis", P(A.TrialBalance)),
                    new("تحلیل سنی", Icons.Material.Outlined.HourglassBottom, "/reports/analysis?type=aging", P(A.Ledger)),
                    new("ترازنامه و سود و زیان", Icons.Material.Outlined.Summarize, "/reports/statements", P(A.Statements)),
                    new("دفاتر قانونی", Icons.Material.Outlined.LibraryBooks, "/reports/books", P(A.Books)),
                    new("دفتر معین و تفصیلی", Icons.Material.Outlined.MenuBook, "/reports/ledger", P(A.Ledger)),
                    new("گزارش‌های ارزی", Icons.Material.Outlined.CurrencyExchange, "/reports/currency", P(A.CurrencyReport)),
                ]),
                new("تعاریف", Icons.Material.Outlined.Tune, Expanded: false, Children:
                [
                    new("کدینگ حساب‌ها", Icons.Material.Outlined.AccountTree, "/accounts", P(A.AccountView)),
                    new("گروه‌ها و حساب‌های تفصیلی", Icons.Material.Outlined.Category, "/detail-types", P(A.DetailView)),
                    new("سال و دوره مالی", Icons.Material.Outlined.CalendarMonth, "/fiscal-years", P(A.FiscalView)),
                    new("بستن سال مالی", Icons.Material.Outlined.EventBusy, "/fiscal-years/closing", P(A.FiscalClose)),
                    new("الگوهای صدور سند", Icons.Material.Outlined.AutoMode, "/posting-templates", P(A.TemplateView)),
                ]),
            ]),
            new("بودجه", Icons.Material.Outlined.Savings, Expanded: false, Children:
            [
                new("بودجه‌ها", Icons.Material.Outlined.Savings, "/budgets", P(A.BudgetView), NavLinkMatch.All),
                new("متمم و جابه‌جایی", Icons.Material.Outlined.SwapHoriz, "/budgets/changes", P(A.BudgetView)),
                new("بودجه و عملکرد", Icons.Material.Outlined.Assessment, "/budgets/report", P(A.BudgetReport)),
            ]),
            new("هزینه‌ها", Icons.Material.Outlined.RequestQuote, Expanded: false, Children:
            [
                new("شناسایی هزینه", Icons.Material.Outlined.Receipt, "/expenses", P(ExpensePermissions.View), NavLinkMatch.All),
            ]),
            new("دارایی ثابت", Icons.Material.Outlined.Domain, Expanded: false, Children:
            [
                new("دارایی‌ها", Icons.Material.Outlined.Domain, "/assets", P(AS.View), NavLinkMatch.All),
                new("استهلاک ماهانه", Icons.Material.Outlined.TrendingDown, "/assets/depreciation", P(AS.DepreciationView)),
                new("گزارش‌های دارایی", Icons.Material.Outlined.Assessment, "/assets/reports", P(AS.Reports)),
                new("انواع دارایی", Icons.Material.Outlined.Category, "/assets/types", P(AS.Groups)),
            ]),
            new("خزانه‌داری", Icons.Material.Outlined.Savings, Expanded: false, Children:
            [
                new("دریافت", Icons.Material.Outlined.CallReceived, "/treasury/receipts", P(T.ReceiptView)),
                new("پرداخت", Icons.Material.Outlined.CallMade, "/treasury/payments", P(T.PaymentView)),
                new("انتقال وجه", Icons.Material.Outlined.SwapHoriz, "/treasury/transfers", P(T.TransferView)),
                new("صورت‌هزینه تنخواه", Icons.Material.Outlined.Wallet, "/treasury/imprest", P(T.ImprestView)),
                new("عملیات اسناد دریافتنی", Icons.Material.Outlined.MoveDown, "/treasury/cheque-ops/in", P(T.ChequeInView)),
                new("عملیات اسناد پرداختنی", Icons.Material.Outlined.MoveUp, "/treasury/cheque-ops/out", P(T.ChequeOutView)),
                new("اسناد تضمینی", Icons.Material.Outlined.VerifiedUser, "/treasury/guarantees", P(T.GuaranteeView)),
                new("تسویه فاکتورها", Icons.Material.Outlined.PriceCheck, "/treasury/settlements", P(T.SettleView)),
                new("صورت مغایرت بانکی", Icons.Material.Outlined.Rule, "/treasury/reconciliation", P(T.ReconcileView)),
                new("پیش‌بینی نقدینگی", Icons.Material.Outlined.Timeline, Expanded: false, Children:
                [
                    new("پیش‌بینی نقدینگی", Icons.Material.Outlined.Timeline, "/treasury/forecast", P(T.ForecastView), NavLinkMatch.All),
                    new("تاریخ دریافت و پرداخت‌ها", Icons.Material.Outlined.EditCalendar, "/treasury/forecast/items", P(T.ForecastView)),
                    new("دریافت و پرداخت‌های ثابت", Icons.Material.Outlined.EventRepeat, "/treasury/forecast/plans", P(T.ForecastView)),
                ]),
                new("گزارش‌های خزانه", Icons.Material.Outlined.Assessment, Expanded: false, Children:
                [
                    new("چک‌های دریافتنی", Icons.Material.Outlined.FactCheck, "/treasury/reports/cheques-in", P(T.Reports)),
                    new("چک‌های پرداختنی", Icons.Material.Outlined.FactCheck, "/treasury/reports/cheques-out", P(T.Reports)),
                    new("سررسید ماهانه چک‌ها", Icons.Material.Outlined.EventNote, "/treasury/reports/due", P(T.Reports)),
                    new("موجودی صندوق و بانک", Icons.Material.Outlined.AccountBalance, "/treasury/reports/balances", P(T.Reports)),
                ]),
                new("دسته‌چک، سفته و ضمانت‌نامه", Icons.Material.Outlined.MenuBook, "/treasury/instruments", P(T.InstrumentView)),
                new("تعاریف خزانه‌داری", Icons.Material.Outlined.Tune, "/treasury/setup", P(T.Setup)),
            ]),
        ]),
        // فرم‌های منتشرشده خود شرکت با WithForms بالای این می‌آیند
        new(FormsModule, Icons.Material.Outlined.DynamicForm, Children:
        [
            new("پیگیری فرایندها", Icons.Material.Outlined.Radar, "/processes/monitor", P(FormsPermissions.Monitor)),
            new("ساختن فرم و فرایند", Icons.Material.Outlined.Handyman, Expanded: false, Children:
            [
                new("فرم‌ساز", Icons.Material.Outlined.DesignServices, "/forms", P(FormsPermissions.Design), NavLinkMatch.All),
                new("فرایندساز", Icons.Material.Outlined.AccountTree, "/processes", P(FormsPermissions.Process), NavLinkMatch.All),
                new("پرس‌وجوها", Icons.Material.Outlined.ManageSearch, "/forms/queries", P(FormsPermissions.Query)),
                new("وب‌سرویس‌ها", Icons.Material.Outlined.Cloud, "/forms/connections", P(FormsPermissions.Connection)),
            ]),
        ]),
        // گزارش‌های منتشرشده شرکت با WithForms بالای این می‌آیند
        new(ReportsModule, Icons.Material.Outlined.QueryStats, Children:
        [
            new("گزارش‌ساز", Icons.Material.Outlined.AutoGraph, "/report-builder", P(FormsPermissions.Report)),
        ]),
        new("اطلاعات پایه", Icons.Material.Outlined.Storage, Children:
        [
            new("مشخصات شرکت", Icons.Material.Outlined.Business, "/base/company", P(B.Company)),
            new("اشخاص", Icons.Material.Outlined.People, "/persons", P(B.PersonView)),
            new("نقش‌های اشخاص", Icons.Material.Outlined.Label, "/base/roles", P(B.PersonRoles)),
            new("جدول‌های پایه", Icons.Material.Outlined.ListAlt, "/base/lookups", P(B.Lookups)),
            new("بانک‌ها", Icons.Material.Outlined.AccountBalance, "/base/banks", P(B.Banks)),
            new("ارز و نرخ روز", Icons.Material.Outlined.CurrencyExchange, "/base/currencies", P(A.CurrencyView)),
            new("تنظیمات سالانه", Icons.Material.Outlined.EditCalendar, "/base/year-settings", P(B.VatRates, AS.Groups)),
            new("تقویم کاری", Icons.Material.Outlined.CalendarMonth, "/base/calendar", P(B.Calendar)),
        ]),
        new("مدیریت سیستم", Icons.Material.Outlined.AdminPanelSettings, Expanded: false, Children:
        [
            new("کاربران", Icons.Material.Outlined.ManageAccounts, "/admin/users", P(S.Users)),
            new("نقش‌ها و مجوزها", Icons.Material.Outlined.Key, "/admin/roles", P(S.Roles)),
            new("شرکت‌ها", Icons.Material.Outlined.Business, "/admin/companies", P(S.Companies)),
            new("پشتیبان‌گیری", Icons.Material.Outlined.Backup, "/admin/backup", P(S.Backup)),
            new("لاگ تغییرات", Icons.Material.Outlined.History, "/admin/audit", P(S.AuditReport)),
            new("لاگ امنیتی", Icons.Material.Outlined.Shield, "/admin/security-log", P(S.Log)),
            new("تنظیمات امنیتی", Icons.Material.Outlined.Settings, "/admin/settings", P(S.Settings)),
        ]),
    ];

    /// <summary>مجوز لازم برای باز کردن هر آدرس (طولانی‌ترین پیشوند منطبق). null = آزاد برای همه کاربران واردشده.</summary>
    private static readonly (string Prefix, string[] Permissions)[] Routes =
    [
        ("/vouchers/new", P(A.VoucherCreate)),
        ("/vouchers/print", P(A.VoucherPrint)),
        ("/vouchers/import", P(A.VoucherCreate)),
        ("/vouchers/templates", P(A.VoucherCreate)),
        ("/vouchers", P(A.VoucherView)),
        ("/reports/trial-balance", P(A.TrialBalance)),
        ("/reports/ledger", P(A.Ledger)),
        ("/reports/currency", P(A.CurrencyReport)),
        ("/accounting/revaluation", P(A.Revalue)),
        ("/base/currencies", P(A.CurrencyView)),
        ("/reports/review", P(A.Review)),
        ("/reports/analysis", P(A.TrialBalance)),
        ("/budgets/changes/new", P(A.BudgetCreate)),
        ("/budgets/changes", P(A.BudgetView)),
        ("/budgets/report", P(A.BudgetReport)),
        ("/budgets/new", P(A.BudgetCreate)),
        ("/budgets", P(A.BudgetView)),
        ("/reports/statements", P(A.Statements)),
        ("/reports/books", P(A.Books)),
        ("/vouchers/numbering", P(A.VoucherPermanent, A.VoucherRenumber)),
        ("/fiscal-years/closing", P(A.FiscalClose)),
        ("/accounts", P(A.AccountView)),
        ("/detail-types", P(A.DetailView)),
        ("/fiscal-years", P(A.FiscalView)),
        ("/posting-templates", P(A.TemplateView)),
        ("/sales/returns/new", P(SL.ReturnCreate)),
        ("/sales/reports", P(SL.ReportView)),
        ("/sales/returns", P(SL.ReturnView)),
        ("/sales/orders/new", P(SL.OrderCreate)),
        ("/sales/orders", P(SL.OrderView)),
        ("/sales/quotes/new", P(SL.QuoteCreate)),
        ("/sales/quotes", P(SL.QuoteView)),
        ("/sales/customers", P(SL.CustomerView)),
        ("/sales/price-lists/new", P(SL.PriceListEdit)),
        ("/sales/price-lists", P(SL.PriceListView)),
        ("/sales/new", P(SL.InvoiceCreate)),
        ("/sales", P(SL.InvoiceView)),
        ("/purchases/requests/new", P(PU.RequestCreate)),
        ("/purchases/requests", P(PU.RequestView)),
        ("/purchases/suggestions", P(PU.RequestCreate)),
        ("/purchases/inquiries/new", P(PU.InquiryCreate)),
        ("/purchases/inquiries", P(PU.InquiryView)),
        ("/purchases/orders/new", P(PU.OrderCreate)),
        ("/purchases/orders", P(PU.OrderView)),
        ("/purchases/imports/new", P(PU.ImportCreate)),
        ("/purchases/imports", P(PU.ImportView)),
        ("/purchases/returns/new", P(PU.ReturnCreate)),
        ("/purchases/reports", P(PU.ReportView)),
        ("/purchases/returns", P(PU.ReturnView)),
        ("/purchases/new", P(PU.InvoiceCreate)),
        ("/purchases", P(PU.InvoiceView)),
        ("/inventory/items/import", P(I.ItemCreate)),
        ("/inventory/items", P(I.ItemView)),
        ("/inventory/groups", P(I.Groups)),
        ("/inventory/warehouses", P(I.Warehouses)),
        ("/inventory/units", P(I.ItemView)),
        ("/inventory/categories", P(I.ItemView)),
        ("/inventory/receipts/new", P(I.ReceiptCreate)),
        ("/inventory/receipts", P(I.ReceiptView)),
        ("/inventory/transfers/new", P(I.TransferCreate)),
        ("/inventory/transfers", P(I.TransferView)),
        ("/inventory/counts/new", P(I.CountCreate)),
        ("/inventory/counts", P(I.CountView)),
        ("/inventory/issues/new", P(I.IssueCreate)),
        ("/inventory/issues", P(I.IssueView)),
        ("/inventory/kardex", P(I.Kardex)),
        ("/inventory/balances", P(I.Kardex)),
        ("/inventory/lots", P(I.LotView)),
        ("/inventory/reports", P(I.Reports)),
        ("/inventory/costing", P(I.Costing)),
        ("/costing/labor-rates", P(C.LaborRateView)),
        ("/costing/allocation", P(C.AllocationView)),
        ("/costing/absorption-report", P(C.AllocationView)),
        ("/costing/service-bases", P(C.ServiceBaseView)),
        ("/production/boms/new", P(PR.BomCreate)),
        ("/production/boms", P(PR.BomView)),
        ("/production/reports/new", P(PR.ReportCreate)),
        ("/production/reports", P(PR.ReportView)),
        ("/production/analysis", P(PR.AnalysisView)),
        ("/production/orders/new", P(PR.OrderCreate)),
        ("/production/orders", P(PR.OrderView)),
        ("/production/plan", P(PR.Plan)),
        ("/production/load", P(PR.Plan)),
        ("/expenses/new", P(ExpensePermissions.Create)),
        ("/assets/new", P(AS.Create)),
        ("/assets/import", P(AS.Create)),
        ("/assets/types", P(AS.Groups)),
        ("/assets/depreciation", P(AS.DepreciationView)),
        ("/assets/reports", P(AS.Reports)),
        ("/assets", P(AS.View)),
        ("/expenses", P(ExpensePermissions.View)),
        ("/treasury/receipts/new", P(T.ReceiptCreate)),
        ("/treasury/receipts", P(T.ReceiptView)),
        ("/treasury/payments/new", P(T.PaymentCreate)),
        ("/treasury/payments", P(T.PaymentView)),
        ("/treasury/transfers/new", P(T.TransferCreate)),
        ("/treasury/transfers", P(T.TransferView)),
        ("/treasury/imprest/new", P(T.ImprestCreate)),
        ("/treasury/imprest", P(T.ImprestView)),
        ("/treasury/cheque-ops/in", P(T.ChequeInView)),
        ("/treasury/cheque-ops/out", P(T.ChequeOutView)),
        ("/treasury/cheque-ops", P(T.ChequeInView, T.ChequeOutView)),
        ("/treasury/guarantees/new", P(T.GuaranteeCreate)),
        ("/treasury/guarantees", P(T.GuaranteeView)),
        ("/treasury/reports", P(T.Reports)),
        ("/treasury/settlements", P(T.SettleView)),
        ("/treasury/forecast", P(T.ForecastView)),
        ("/treasury/reconciliation", P(T.ReconcileView)),
        ("/treasury/instruments", P(T.InstrumentView)),
        ("/treasury/setup", P(T.Setup)),
        ("/costing/centers/new", P(C.CenterCreate)),
        ("/costing/centers", P(C.CenterView)),
        ("/costing/factors", P(C.FactorView)),
        ("/costing/center-types", P(C.CenterTypes)),
        ("/hr/employees/import", P(H.EmployeeCreate)),
        ("/hr/employees", P(H.EmployeeView)),
        ("/hr/workshops", P(H.Setup)),
        ("/hr/org/import", P(H.OrgEdit)),
        ("/hr/org/users", P(H.OrgUsers)),
        ("/hr/org/reports", P(H.OrgView)),
        ("/hr/org", P(H.OrgView)),
        ("/hr/assignments", P(H.OrgView)),
        ("/hr/substitutes", P(H.OrgView)),
        ("/hr/jobs", P(H.Setup)),
        ("/payroll/decrees", P(PY.DecreeView)),
        ("/payroll/runs", P(PY.RunView)),
        ("/payroll/loans", P(PY.LoanView)),
        ("/payroll/settlement", P(PY.RunEdit)),
        ("/payroll/reports", P(PY.ReportView)),
        ("/payroll/items", P(PY.Setup)),
        ("/payroll/params", P(PY.Setup)),
        ("/payroll/groups", P(PY.TemplateView)),
        ("/payroll/templates/assign", P(PY.TemplateAssign)),
        ("/payroll/templates/new", P(PY.TemplateCreate)),
        ("/payroll/templates", P(PY.TemplateView)),
        ("/persons/new", P(B.PersonCreate)),
        ("/persons/import", P(B.PersonCreate)),
        ("/persons", P(B.PersonView)),
        ("/base/roles", P(B.PersonRoles)),
        ("/base/lookups", P(B.Lookups)),
        ("/base/banks", P(B.Banks)),
        ("/base/year-settings", P(B.VatRates, AS.Groups)),
        ("/base/calendar", P(B.Calendar)),
        ("/base/company", P(B.Company)),
        ("/report-builder", P(FormsPermissions.Report)),
        ("/forms/queries", P(FormsPermissions.Query)),
        ("/forms/connections", P(FormsPermissions.Connection)),
        ("/forms", P(FormsPermissions.Design)),
        ("/processes/monitor", P(FormsPermissions.Monitor)),
        ("/processes/runs", []), // هر کس مسیر فرم خودش یا کاری را که داشته می‌بیند؛ سرویس کنترل می‌کند
        ("/processes", P(FormsPermissions.Process)),
        ("/admin/users", P(S.Users)),
        ("/admin/roles", P(S.Roles)),
        ("/admin/companies", P(S.Companies)),
        ("/admin/audit", P(S.AuditReport)),
        ("/admin/backup", P(S.Backup)),
        ("/admin/security-log", P(S.Log)),
        ("/admin/settings", P(S.Settings)),
    ];

    /// <summary>مجوزهایی که یکی‌شان برای باز کردن آدرس لازم است (null = نیازی نیست).</summary>
    public static string[]? Required(string path)
    {
        path = "/" + path.Split('?', '#')[0].Trim('/');
        return Routes.Where(r => path == r.Prefix || path.StartsWith(r.Prefix + "/", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Prefix.Length).Select(r => r.Permissions).FirstOrDefault() is { Length: > 0 } required ? required : null;
    }

    public static bool CanOpen(IAccessControl access, string path) =>
        Required(path) is not { } required || required.Any(access.Has);
}
