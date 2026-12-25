using Erp.Forms.Domain;
using MudBlazor;
using FieldType = Erp.Forms.Domain.FieldType;

namespace Erp.Api.Components.Pages.Forms;

/// <summary>نام، نشان و توضیح هر نوع فیلد در جعبه ابزار فرم‌ساز.</summary>
public sealed record FieldTypeInfo(FieldType Type, string Group, string Title, string Icon, string Hint)
{
    public static readonly IReadOnlyList<FieldTypeInfo> All =
    [
        new(FieldType.Text, "ساده", "متن کوتاه", Icons.Material.Outlined.ShortText, "یک سطر متن"),
        new(FieldType.LongText, "ساده", "متن بلند", Icons.Material.Outlined.Notes, "چند سطر توضیح"),
        new(FieldType.Number, "ساده", "عدد", Icons.Material.Outlined.Numbers, "مقدار، تعداد، ساعت"),
        new(FieldType.Amount, "ساده", "مبلغ", Icons.Material.Outlined.Payments, "ریال با جداکننده هزارگان"),
        new(FieldType.Date, "ساده", "تاریخ", Icons.Material.Outlined.CalendarMonth, "تاریخ شمسی با تقویم"),
        new(FieldType.YesNo, "ساده", "بله / خیر", Icons.Material.Outlined.ToggleOn, "کلید روشن و خاموش"),
        new(FieldType.Choice, "ساده", "انتخاب از گزینه‌ها", Icons.Material.Outlined.List, "گزینه‌ها را خودتان می‌نویسید"),
        new(FieldType.Person, "از داده‌های برنامه", "شخص / شرکت", Icons.Material.Outlined.Person, "مشتری، تأمین‌کننده و بقیه اشخاص"),
        new(FieldType.Employee, "از داده‌های برنامه", "کارمند", Icons.Material.Outlined.Badge, "از پرونده‌های پرسنلی"),
        new(FieldType.Item, "از داده‌های برنامه", "کالا / خدمت", Icons.Material.Outlined.Inventory2, "از فهرست کالا و خدمات"),
        new(FieldType.CostCenter, "از داده‌های برنامه", "مرکز هزینه", Icons.Material.Outlined.Hub, "از مراکز هزینه"),
        new(FieldType.OrgUnit, "از داده‌های برنامه", "واحد سازمانی", Icons.Material.Outlined.AccountTree, "از چارت سازمانی"),
        new(FieldType.Lookup, "از داده‌های برنامه", "جدول پایه", Icons.Material.Outlined.TableRows, "شهر، نوع واحد یا هر فهرست «جدول‌های پایه»"),
        new(FieldType.AppDocument, "از داده‌های برنامه", "فرم برنامه", Icons.Material.Outlined.Description, "پیوند به فاکتور، پرداخت، سند، ... با شماره"),
        new(FieldType.CustomForm, "از داده‌های برنامه", "فرم شرکت", Icons.Material.Outlined.DynamicForm, "پیوند به رکورد یکی دیگر از فرم‌های خودتان"),
        new(FieldType.Computed, "ساختار", "محاسبه", Icons.Material.Outlined.Functions, "نتیجه یک فرمول از فیلدهای دیگر"),
        new(FieldType.Table, "ساختار", "جدول ردیف‌ها", Icons.Material.Outlined.TableChart, "چند ردیف، مثل اقلام درخواست"),
        new(FieldType.Heading, "ساختار", "عنوان بخش", Icons.Material.Outlined.Title, "جدا کردن بخش‌های فرم"),
        new(FieldType.Button, "ساختار", "دکمه", Icons.Material.Outlined.SmartButton, "با زدنش کاری انجام می‌شود: آوردن موجودی، پر کردن جدول، ساخت فرم دیگر، ..."),
    ];

    public static FieldTypeInfo Of(FieldType type) => All.First(t => t.Type == type);

    /// <summary>فرم‌های برنامه که می‌شود به آن‌ها پیوند داد؛ کلید = موجودیت در RecordAccess.</summary>
    public static readonly IReadOnlyList<(string Entity, string Title)> Documents =
    [
        ("Quote", "پیش‌فاکتور"), ("SalesOrder", "سفارش فروش"), ("PurchaseRequest", "درخواست خرید"), ("PurchaseInquiry", "استعلام قیمت"), ("PurchaseOrder", "سفارش خرید"),
        ("SalesInvoice", "فاکتور فروش"), ("SalesReturn", "برگشت از فروش"), ("PurchaseInvoice", "فاکتور خرید"), ("PurchaseReturn", "برگشت از خرید"),
        ("StockDoc", "رسید و حواله انبار"), ("Receipt", "دریافت"), ("Payment", "پرداخت"), ("ExpenseInvoice", "شناسایی هزینه"), ("ImprestSettlement", "صورت‌هزینه تنخواه"),
        ("Voucher", "سند حسابداری"), ("Asset", "دارایی ثابت"), ("WorkOrder", "دستور تولید"), ("Budget", "بودجه"), ("BudgetChange", "اصلاحیه بودجه"), ("ProductionReport", "گزارش تولید"),
    ];
}

/// <summary>رویداد یک فیلد در صفحه پر کردن فرم.</summary>
/// <param name="Row">شماره ردیف جدول از صفر؛ ‎-1 = سربرگ.</param>
public sealed record FormEvent(FormField Field, FormField? Table, int Row);
