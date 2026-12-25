using Erp.Accounting.Domain.Details;
using Erp.BaseData.Contracts;
using Erp.BaseData.Domain.Persons;
using Erp.Costing.Contracts;

namespace Erp.Api.Components.Shared;

/// <summary>عنوان فارسی مقادیر enum و ثابت‌ها برای نمایش در فرم‌ها.</summary>
public static class Titles
{
    private static readonly Dictionary<Enum, string> Map = new()
    {
        [PersonKind.Natural] = "حقیقی", [PersonKind.Legal] = "حقوقی",
        [Gender.Male] = "مرد", [Gender.Female] = "زن",
        [MaritalStatus.Single] = "مجرد", [MaritalStatus.Married] = "متأهل",
        [LegalType.PrivateJointStock] = "سهامی خاص", [LegalType.PublicJointStock] = "سهامی عام",
        [LegalType.LimitedLiability] = "با مسئولیت محدود", [LegalType.Partnership] = "تضامنی",
        [LegalType.Cooperative] = "تعاونی", [LegalType.Government] = "دولتی",
        [LegalType.NonCommercial] = "مؤسسه غیرتجاری", [LegalType.Other] = "سایر",
        [TaxPayerType.Natural] = "حقیقی", [TaxPayerType.Legal] = "حقوقی",
        [TaxPayerType.CivilPartnership] = "مشارکت مدنی", [TaxPayerType.Foreign] = "اتباع غیرایرانی",
        [TaxPayerType.FinalConsumer] = "مصرف‌کننده نهایی",
        [Erp.Treasury.Domain.CashDirection.In] = "دریافت", [Erp.Treasury.Domain.CashDirection.Out] = "پرداخت",
        [Erp.Treasury.Domain.CashPlanRepeat.Once] = "یک‌بار", [Erp.Treasury.Domain.CashPlanRepeat.Weekly] = "هر هفته", [Erp.Treasury.Domain.CashPlanRepeat.Monthly] = "هر ماه",
        [Erp.Treasury.Domain.CashPlanRepeat.Quarterly] = "هر سه ماه", [Erp.Treasury.Domain.CashPlanRepeat.HalfYearly] = "هر شش ماه", [Erp.Treasury.Domain.CashPlanRepeat.Yearly] = "هر سال",
        [CostNature.Payroll] = "حقوق و دستمزد", [CostNature.Depreciation] = "استهلاک",
        [CostNature.Personnel] = "هزینه کارکنان",
        [CostNature.OtherOperating] = "سایر هزینه‌های عملیاتی", [CostNature.Finance] = "هزینه‌های مالی (تأمین مالی)",
        [CostFunction.Production] = "تولیدی", [CostFunction.Service] = "خدماتی (پشتیبانی تولید)",
        [CostFunction.Admin] = "اداری", [CostFunction.Selling] = "فروش و توزیع",
        [CostBehavior.Fixed] = "ثابت", [CostBehavior.Variable] = "متغیر", [CostBehavior.Mixed] = "نیمه‌متغیر",
        [Erp.Purchases.Domain.AllocationBasis.Value] = "ارزش (مبلغ کالا)", [Erp.Purchases.Domain.AllocationBasis.Quantity] = "مقدار",
        [Erp.Purchases.Domain.AllocationBasis.Weight] = "وزن",
        [Erp.Purchases.Application.ImportStage.Open] = "فاکتور نشده", [Erp.Purchases.Application.ImportStage.Invoiced] = "در راه",
        [Erp.Purchases.Application.ImportStage.Received] = "وارد انبار شده",
        [Erp.Inventory.Contracts.LotTracking.None] = "ندارد", [Erp.Inventory.Contracts.LotTracking.Lot] = "سری ساخت", [Erp.Inventory.Contracts.LotTracking.LotExpiry] = "سری ساخت و تاریخ انقضا",
        [Erp.Inventory.Contracts.LotStatus.Free] = "آزاد", [Erp.Inventory.Contracts.LotStatus.Quarantine] = "قرنطینه", [Erp.Inventory.Contracts.LotStatus.Blocked] = "مسدود",
        [Erp.Inventory.Contracts.ItemKind.Goods] = "کالا", [Erp.Inventory.Contracts.ItemKind.Service] = "خدمت",
        [Erp.Sales.Domain.SettlementMethod.Cash] = "نقد", [Erp.Sales.Domain.SettlementMethod.Credit] = "نسیه",
        [Erp.Sales.Domain.SettlementMethod.Mixed] = "نقد و نسیه",
        [Erp.Personnel.Contracts.ContractType.Permanent] = "دائم", [Erp.Personnel.Contracts.ContractType.Temporary] = "موقت",
        [Erp.Personnel.Contracts.ContractType.PartTime] = "ساعتی / پاره‌وقت", [Erp.Personnel.Contracts.ContractType.Project] = "پیمانی",
        [Erp.Personnel.Contracts.InsuranceStatus.Insured] = "مشمول بیمه", [Erp.Personnel.Contracts.InsuranceStatus.RetiredWorking] = "بازنشسته شاغل",
        [Erp.Personnel.Contracts.InsuranceStatus.NotInsured] = "بدون بیمه",
        [Erp.Personnel.Contracts.EmployeeStatus.Active] = "فعال", [Erp.Personnel.Contracts.EmployeeStatus.Suspended] = "تعلیق",
        [Erp.Personnel.Contracts.EmployeeStatus.Left] = "ترک کار",
        [Erp.Payroll.Domain.PayItemKind.Earning] = "مزایا", [Erp.Payroll.Domain.PayItemKind.Deduction] = "کسور",
        [Erp.Payroll.Domain.PayItemKind.EmployerShare] = "سهم کارفرما", [Erp.Payroll.Domain.PayItemKind.Provision] = "ذخیره",
        [Erp.Payroll.Domain.PayItemKind.Info] = "اطلاعاتی",
        [Erp.Payroll.Domain.PayItemSource.Decree] = "حکم", [Erp.Payroll.Domain.PayItemSource.Formula] = "فرمول",
        [Erp.Payroll.Domain.PayItemSource.MonthlyInput] = "ورود ماهانه", [Erp.Payroll.Domain.PayItemSource.Loan] = "وام و مساعده",
        [Erp.Payroll.Domain.PayItemSource.TaxOffice] = "سامانه مالیات",
        [Erp.Payroll.Domain.DecreeType.Hire] = "استخدام", [Erp.Payroll.Domain.DecreeType.AnnualRaise] = "افزایش سالانه",
        [Erp.Payroll.Domain.DecreeType.Change] = "ترفیع / تغییر", [Erp.Payroll.Domain.DecreeType.Other] = "سایر",
        [Erp.Payroll.Domain.PayRunStatus.Draft] = "نیازمند محاسبه", [Erp.Payroll.Domain.PayRunStatus.Calculated] = "محاسبه‌شده",
        [Erp.Payroll.Domain.PayRunStatus.Final] = "قطعی",
        [Erp.Payroll.Domain.LoanKind.Loan] = "وام", [Erp.Payroll.Domain.LoanKind.Advance] = "مساعده",
        [Erp.Payroll.Domain.MonthDaysMode.Thirty] ="همیشه ۳۰ روز", [Erp.Payroll.Domain.MonthDaysMode.Actual] = "روز واقعی ماه (۲۹ تا ۳۱)",
        [Erp.Sales.Domain.QuoteStatus.Open] = "منتظر پاسخ مشتری", [Erp.Sales.Domain.QuoteStatus.Accepted] = "تأیید مشتری",
        [Erp.Sales.Domain.QuoteStatus.Rejected] = "ردشده",
        [Erp.Assets.Domain.DepreciationMethod.None] = "بدون استهلاک", [Erp.Assets.Domain.DepreciationMethod.StraightLine] = "خط مستقیم", [Erp.Assets.Domain.DepreciationMethod.Declining] = "نزولی", [Erp.Assets.Domain.DepreciationMethod.Immediate] = "زیر حد نصاب (یک‌جا در همان ماه)",
        [Erp.Assets.Domain.AssetFunding.Opening] = "اول دوره", [Erp.Assets.Domain.AssetFunding.Supplier] = "نسیه از فروشنده", [Erp.Assets.Domain.AssetFunding.InProgress] = "از دارایی در جریان تکمیل",
        [Erp.Assets.Domain.AssetFunding.Manual] = "سندش دستی ثبت شده", [Erp.Assets.Domain.AssetStatus.InUse] = "در اختیار", [Erp.Assets.Domain.AssetStatus.Out] = "خارج‌شده", [Erp.Assets.Domain.AssetStatus.InStock] = "در انبار", [Erp.Assets.Domain.AssetFunding.PurchaseInvoice] = "رسید انبار و فاکتور خرید",
        [Erp.Inventory.Domain.StockCountStatus.Counting] = "در حال شمارش", [Erp.Inventory.Domain.StockCountStatus.Closed] = "بسته",
        [Erp.Sales.Domain.TaxInvoiceType.WithBuyer] = "نوع اول (با مشخصات خریدار)",
        [Erp.Sales.Domain.TaxInvoiceType.WithoutBuyer] = "نوع دوم (بدون مشخصات خریدار)",
        [Erp.Sales.Domain.TaxStatus.NotSent] = "ارسال‌نشده به مودیان",
    };

    public static string Of<TEnum>(TEnum? value) where TEnum : struct, Enum =>
        value is { } v ? Map.GetValueOrDefault(v, v.ToString()) : "—";

    public static string Of<TEnum>(TEnum value) where TEnum : struct, Enum => Map.GetValueOrDefault(value, value.ToString());

    public static string Owner(string ownerModule) => ownerModule switch
    {
        OwnerModules.Persons => "اشخاص (طرف‌حساب‌ها)",
        OwnerModules.Payroll => "کارکنان (حقوق و دستمزد)",
        OwnerModules.Treasury => "خزانه‌داری (صندوق، بانک، تسهیلات)",
        OwnerModules.Assets => "دارایی‌های ثابت",
        OwnerModules.Manual => "دستی (پروژه، قرارداد، ...)",
        OwnerModules.CostFactors => "عوامل هزینه (بهای تمام‌شده)",
        OwnerModules.Inventory => "انبارها (انبار و کالا)",
        OwnerModules.CostCenters => "مراکز هزینه (بهای تمام‌شده)",
        _ => ownerModule
    };

    public static string OwnerHint(string ownerModule) => ownerModule switch
    {
        OwnerModules.Persons => "تفصیلی خودکار از فرم اشخاص ساخته می‌شود؛ هر شخص یک کد مشترک برای همه نقش‌ها می‌گیرد. برای هر نوع شخص فقط یک گروه فعال.",
        OwnerModules.Payroll => "تفصیلی کارمند خودکار با افزودن نقش «کارمند» به شخص ساخته می‌شود.",
        OwnerModules.Treasury => "صندوق‌ها، حساب‌های بانکی، اعتبارات اسنادی و تسهیلات؛ بعداً از ماژول خزانه ساخته می‌شوند.",
        OwnerModules.Assets => "معین‌های دارایی ثابت تفصیلی نمی‌خواهند؛ ریز دارایی‌ها در «دارایی ثابت» است.",
        OwnerModules.CostFactors => "تفصیلی خودکار از تعریف عامل هزینه ساخته می‌شود (بهای تمام‌شده ← عوامل هزینه).",
        OwnerModules.Inventory => "انبارها؛ فعلاً دستی، بعداً از ماژول انبار ساخته می‌شوند.",
        OwnerModules.CostCenters => "تفصیلی خودکار از تعریف مرکز هزینه ساخته می‌شود (بهای تمام‌شده ← مراکز هزینه).",
        _ => "تفصیلی‌ها دستی در همین برنامه تعریف می‌شوند (پروژه، قرارداد، ...)."
    };
}
