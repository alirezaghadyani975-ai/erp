using Erp.SharedKernel.Security;

namespace Erp.Costing.Application;

public static class CostingPermissions
{
    public const string CenterView = "cost.center.view";
    public const string CenterCreate = "cost.center.create";
    public const string CenterEdit = "cost.center.edit";
    public const string CenterDelete = "cost.center.delete";
    public const string FactorView = "cost.factor.view";
    public const string FactorCreate = "cost.factor.create";
    public const string FactorEdit = "cost.factor.edit";
    public const string FactorDelete = "cost.factor.delete";
    public const string CenterTypes = "cost.centertype.edit";
    public const string LaborRateView = "cost.laborrate.view";
    public const string LaborRateCompute = "cost.laborrate.compute";
    public const string ServiceBaseView = "cost.servicebase.view";
    public const string ServiceBaseCreate = "cost.servicebase.create";
    public const string ServiceBaseEdit = "cost.servicebase.edit";
    public const string ServiceBaseDelete = "cost.servicebase.delete";
    public const string AllocationView = "cost.allocation.view";
    public const string AllocationCompute = "cost.allocation.compute";
    public const string AllocationDelete = "cost.allocation.delete";
    public const string OverheadRateSet = "cost.allocation.rate";

    public static IPermissionSource List { get; } = new PermissionList("بهای تمام‌شده")
        .Crud("cost.center", "مراکز هزینه")
        .Crud("cost.factor", "عوامل هزینه")
        .Add("cost.centertype", "انواع مرکز هزینه", ("edit", "تعریف و اصلاح"))
        .Add("cost.laborrate", "نرخ ساعتی دستمزد مستقیم", ("view", "مشاهده"), ("compute", "محاسبه و انتخاب نرخ"))
        .Crud("cost.servicebase", "مبنای تسهیم مراکز خدماتی")
        .Add("cost.allocation", "جدول تسهیم و نرخ سربار", ("view", "مشاهده"), ("compute", "محاسبه"), ("delete", "حذف"),
            ("rate", "ثبت نرخ سربار ماه"));
}
