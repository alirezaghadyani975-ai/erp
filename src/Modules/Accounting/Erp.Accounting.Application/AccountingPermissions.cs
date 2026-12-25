using Erp.SharedKernel.Security;

namespace Erp.Accounting.Application;

/// <summary>مجوزهای ماژول حسابداری (کلیدها در دیتابیس مرکزی ذخیره می‌شوند؛ تغییرشان ندهید).</summary>
public static class AccountingPermissions
{
    public const string VoucherView = "acc.voucher.view";
    public const string VoucherCreate = "acc.voucher.create";
    public const string VoucherEdit = "acc.voucher.edit";
    public const string VoucherDelete = "acc.voucher.delete";
    public const string VoucherTemporary = "acc.voucher.temporary";
    public const string VoucherPermanent = "acc.voucher.permanent";
    public const string VoucherDraft = "acc.voucher.draft";
    public const string VoucherVoid = "acc.voucher.void";
    public const string VoucherPrint = "acc.voucher.print";
    public const string VoucherRenumber = "acc.voucher.renumber";

    public const string AccountView = "acc.account.view";
    public const string AccountCreate = "acc.account.create";
    public const string AccountEdit = "acc.account.edit";
    public const string AccountDelete = "acc.account.delete";

    public const string DetailView = "acc.detail.view";
    public const string DetailCreate = "acc.detail.create";
    public const string DetailEdit = "acc.detail.edit";
    public const string DetailDelete = "acc.detail.delete";

    public const string FiscalView = "acc.fiscal.view";
    public const string FiscalCreate = "acc.fiscal.create";
    public const string FiscalDelete = "acc.fiscal.delete";
    public const string FiscalPeriod = "acc.fiscal.period";
    public const string FiscalClose = "acc.fiscal.close";

    public const string TemplateView = "acc.template.view";
    public const string TemplateEdit = "acc.template.edit";
    public const string VoucherTemplateEdit = "acc.vtemplate.edit";

    public const string CurrencyView = "acc.currency.view";
    public const string CurrencyEdit = "acc.currency.edit";
    public const string Revalue = "acc.currency.revalue";
    public const string CurrencyReport = "acc.report.currency";

    public const string BudgetView = "acc.budget.view";
    public const string BudgetCreate = "acc.budget.create";
    public const string BudgetEdit = "acc.budget.edit";
    public const string BudgetDelete = "acc.budget.delete";
    /// <summary>تصویب بودجه و اصلاحیه، برگشت آن‌ها، و تغییر شیوه کنترل بودجه مصوب.</summary>
    public const string BudgetApprove = "acc.budget.approve";
    /// <summary>ثبت سندی که از بودجه «ممنوع» رد می‌شود، با تأیید.</summary>
    public const string BudgetOverride = "acc.budget.override";
    public const string BudgetReport = "acc.report.budget";

    public const string TrialBalance = "acc.report.trial";
    public const string Ledger = "acc.report.ledger";
    public const string Review = "acc.report.review";
    public const string Statements = "acc.report.statements";
    public const string Books = "acc.report.books";
    public const string Dashboard = "acc.dashboard.view";

    public static IPermissionSource List { get; } = new PermissionList("حسابداری")
        .Add("acc.voucher", "اسناد حسابداری", ("view", "مشاهده"), ("create", "ایجاد"), ("edit", "اصلاح"), ("delete", "حذف"),
            ("temporary", "موقت کردن"), ("permanent", "دائم کردن"), ("draft", "برگشت به پیش‌نویس"), ("void", "ابطال"),
            ("print", "چاپ"), ("renumber", "شماره‌گذاری مجدد اسناد دائم"))
        .Crud("acc.account", "کدینگ حساب‌ها")
        .Crud("acc.detail", "گروه‌ها و حساب‌های تفصیلی")
        .Add("acc.fiscal", "سال و دوره مالی", ("view", "مشاهده"), ("create", "ایجاد"), ("delete", "حذف"), ("period", "باز و بسته کردن دوره"),
            ("close", "بستن سال مالی"))
        .Add("acc.template", "الگوهای صدور سند", ("view", "مشاهده"), ("edit", "اصلاح"))
        .Add("acc.vtemplate", "سندهای الگو", ("edit", "تعریف و اصلاح"))
        .Add("acc.currency", "ارز", ("view", "مشاهده ارزها و نرخ روز"), ("edit", "تعریف ارز و ثبت نرخ"), ("revalue", "تسعیر ارز"))
        .Crud("acc.budget", "بودجه")
        .Add("acc.budget", "بودجه", ("approve", "تصویب بودجه و تأیید اصلاحیه"), ("override", "خرج بیش از بودجه"))
        .Add("acc.report", "گزارش‌های حسابداری", ("trial", "تراز آزمایشی"), ("ledger", "دفتر معین و تفصیلی"),
            ("review", "مرور حساب‌ها"), ("statements", "ترازنامه و سود و زیان"),
            ("books", "دفاتر قانونی (روزنامه و کل)"), ("currency", "مانده و گردش ارزی"), ("budget", "بودجه و عملکرد"))
        .Add("acc.dashboard", "صفحه نخست", ("view", "خلاصه مالی"));
}
