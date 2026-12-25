using Erp.Assets.Application;
using ClosedXML.Excel;
using Erp.BaseData.Application.Lookups;
using Erp.Accounting.Application.ChartOfAccounts;
using Erp.Accounting.Application.Details;
using Erp.Costing.Application;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Personnel.Application;
using Erp.Personnel.Contracts;

namespace Erp.Api.Components.Shared.Excel;

/// <summary>فایل‌های نمونه ورود از اکسل (سرستون‌ها، دو سطر مثال و برگه راهنما).</summary>
public static class ImportTemplates
{
    public static readonly string[] VoucherHeaders =
        ["کد حساب", "تفصیلی 1", "تفصیلی 2", "تفصیلی 3", "تفصیلی 4", "تفصیلی 5", "تفصیلی 6", "بدهکار", "بستانکار", "شرح", "ارز", "مبلغ ارزی", "نرخ ارز"];

    public static readonly string[] PersonHeaders =
        ["نوع", "نام", "نام خانوادگی", "نام شرکت", "کد ملی یا شناسه ملی", "کد اقتصادی", "موبایل", "تلفن", "ایمیل", "نقش‌ها", "توضیحات"];

    public static readonly string[] AssetHeaders =
        ["پلاک", "عنوان", "نوع دارایی", "تاریخ تحصیل", "تاریخ بهره‌برداری", "بهای تحصیل", "تاریخ اول دوره", "استهلاک انباشته", "ارزش اسقاط", "روش استهلاک", "عمر مفید (ماه)", "نرخ نزولی (٪)", "مرکز هزینه", "شماره سریال", "توضیحات"];

    public static readonly string[] ItemHeaders =
        ["کد", "عنوان", "گروه", "نوع کالا", "واحد", "شناسه مودیان", "معاف از ارزش افزوده", "بارکد", "قیمت فروش", "نقطه سفارش", "توضیحات", "نوع دارایی", "رهگیری سری", "عمر مفید (روز)"];

    public static readonly string[] EmployeeHeaders =
    [
        "شماره پرسنلی", "نام", "نام خانوادگی", "کد ملی", "نام پدر", "موبایل", "کارگاه", "شغل", "مرکز هزینه", "تاریخ استخدام", "نوع قرارداد", "شماره بیمه",
        "وضعیت بیمه", "تعداد فرزند", "شبا"
    ];

    public static readonly string[] OrgHeaders =
        ["نوع ردیف", "کد", "عنوان", "کد واحد", "از تاریخ", "نوع واحد", "مرکز هزینه", "رده", "شغل", "رئیس واحد", "ظرفیت", "کد پست بالاتر", "شماره پرسنلی"];

    public static ExcelFile Voucher(List<AccountDto> accounts, List<DetailTypeDto> types)
    {
        using var book = NewBook();
        var sheet = Sheet(book, "سند", VoucherHeaders, [1, 2, 3, 4, 5, 6, 7]);
        sheet.Cell(2, 1).Value = "2411"; sheet.Cell(2, 2).Value = "600001"; sheet.Cell(2, 8).Value = 1500000; sheet.Cell(2, 10).Value = "مانده اول دوره مشتری";
        sheet.Cell(3, 1).Value = "3701"; sheet.Cell(3, 9).Value = 1500000; sheet.Cell(3, 10).Value = "سود انباشته";
        sheet.Range(2, 8, 500, 9).Style.NumberFormat.Format = "#,##0";

        var typeTitles = types.ToDictionary(t => t.Id, t => t.Title);
        var guide = book.Worksheets.Add("راهنمای حساب‌ها");
        guide.RightToLeft = true;
        string[] head = ["کد معین", "عنوان", "تفصیلی 1", "تفصیلی 2", "تفصیلی 3", "تفصیلی 4", "تفصیلی 5", "تفصیلی 6"];
        for (var c = 0; c < head.Length; c++) Header(guide.Cell(1, c + 1), head[c]);
        var r = 1;
        foreach (var a in accounts)
        {
            r++;
            guide.Cell(r, 1).SetValue(a.Code);
            guide.Cell(r, 2).Value = a.Title;
            foreach (var level in a.DetailLevels)
                guide.Cell(r, level.LevelNo + 2).Value =
                    string.Join("، ", level.DetailTypeIds.Select(id => typeTitles.GetValueOrDefault(id, "?"))) + (level.IsRequired ? "" : " (اختیاری)");
        }
        guide.Columns(1, 1).Width = 10;
        guide.Columns(2, 2).Width = 40;
        guide.Columns(3, 8).Width = 22;
        guide.SheetView.FreezeRows(1);

        var notes = book.Worksheets.Add("توضیحات");
        notes.RightToLeft = true;
        string[] lines =
        [
            "هر سطر برگه «سند» یک ردیف سند است. ترتیب ستون‌ها مهم نیست ولی نام سرستون‌ها باید همین باشد.",
            "کد حساب: کد معین. تفصیلی‌ها: کد تفصیلی در هر سطح طبق برگه «راهنمای حساب‌ها»؛ اگر کد و نام با هم باشد («600001 علی رضایی») فقط کد خوانده می‌شود.",
            "هر ردیف یا بدهکار دارد یا بستانکار. مبالغ به ریال و بدون اعشار.",
            "ارز، مبلغ ارزی و نرخ ارز فقط برای حساب‌های ارزی است (کد ارز مثل USD یا نام آن)؛ بدهکار و بستانکار همیشه ریال است و نرخ خالی از تقسیم به دست می‌آید.",
            "اشخاص، صندوق، بانک و سایر تفصیلی‌ها باید از قبل تعریف شده باشند (اشخاص را می‌شود از «ورود اشخاص از اکسل» وارد کرد).",
            "سند به‌صورت پیش‌نویس ثبت می‌شود؛ بعد از بررسی، از فرم سند موقت و دائمش کنید.",
        ];
        for (var i = 0; i < lines.Length; i++) notes.Cell(i + 1, 1).Value = lines[i];
        notes.Column(1).Width = 120;
        return Save(book, "نمونه ورود سند");
    }

    public static ExcelFile Persons(IEnumerable<string> roleTitles)
    {
        using var book = NewBook();
        var sheet = Sheet(book, "اشخاص", PersonHeaders, [5, 6, 7, 8]);
        object[] p1 = ["حقیقی", "علی", "رضایی", "", "0012345679", "", "09121234567", "", "", "مشتری", ""];
        object[] p2 = ["حقوقی", "", "", "شرکت نمونه", "10101234567", "411111111111", "", "02188888888", "", "مشتری، تأمین‌کننده", ""];
        for (var c = 0; c < p1.Length; c++)
        {
            sheet.Cell(2, c + 1).SetValue(p1[c]?.ToString());
            sheet.Cell(3, c + 1).SetValue(p2[c]?.ToString());
        }
        var notes = book.Worksheets.Add("توضیحات");
        notes.RightToLeft = true;
        string[] lines =
        [
            "نوع: «حقیقی» یا «حقوقی». برای حقیقی نام و نام خانوادگی، برای حقوقی نام شرکت لازم است.",
            "کد ملی (حقیقی) یا شناسه ملی (حقوقی) و کد اقتصادی کنترل صحت می‌شوند؛ شخص تکراری (کد ملی یا نام یکسان) ثبت نمی‌شود.",
            "نقش‌ها با «،» یا «,» جدا شوند. نقش‌های تعریف‌شده: " + string.Join("، ", roleTitles),
            "برای هر شخص تفصیلی مشترک خودکار ساخته می‌شود؛ کدش را بعداً در سند افتتاحیه استفاده کنید.",
        ];
        for (var i = 0; i < lines.Length; i++) notes.Cell(i + 1, 1).Value = lines[i];
        notes.Column(1).Width = 120;
        return Save(book, "نمونه ورود اشخاص");
    }

    public static ExcelFile Items(IEnumerable<ItemGroupDto> groups, IEnumerable<ItemUnitDto> units, IEnumerable<ItemCategoryDto> categories)
    {
        using var book = NewBook();
        var goods = groups.FirstOrDefault(x => x.Kind == ItemKind.Goods)?.Title;
        var unit = (units.FirstOrDefault(u => u.Title == "عدد") ?? units.FirstOrDefault())?.Title;
        var category = (categories.FirstOrDefault(c => c.CanPurchase && c.CanSell) ?? categories.FirstOrDefault())?.Title;
        var sheet = Sheet(book, "کالا", ItemHeaders, [1, 6, 8]);
        Row(sheet, 2, "", "پیچ شش‌گوش M8", goods, category, unit, "", "خیر", "", 25000, 500, "");
        Row(sheet, 3, "", "پیچ شش‌گوش M10", goods, category, unit, "", "خیر", "", 32000, 500, "");
        Lists(book, ("گروه", groups.Select(x => x.Title)), ("نوع کالا", categories.Select(c => c.Title)), ("واحد", units.Select(u => u.Title)));
        Notes(book,
            "عنوان، گروه و واحد برای همه لازم است و «نوع کالا» برای هر گروهی که خدمت نیست. گروه، نوع و واحد دقیقاً یکی از برگه «فهرست‌ها» باشد.",
            "کد خالی باشد خودکار داده می‌شود. کد، بارکد و عنوان تکراری ثبت نمی‌شود.",
            "معاف از ارزش افزوده: «بله» یا «خیر» (خالی = خیر). قیمت فروش و نقطه سفارش اختیاری‌اند.",
            "«نوع دارایی» فقط برای کالایی است که «نوع کالا»یش «دارایی ثابت» است و از «انواع دارایی» می‌آید.",
            "موجودی اول دوره را بعد از این، در فرم «موجودی اول دوره» از اکسل بچسبانید.");
        return Save(book, "نمونه ورود کالا");
    }

    public static ExcelFile Assets(IEnumerable<AssetGroupDto> groups, IEnumerable<CostCenterListItemDto> centers)
    {
        using var book = NewBook();
        var year = Format.Today()[..4];
        var sheet = Sheet(book, "دارایی", AssetHeaders, [1, 4, 5, 7, 14]);
        Row(sheet, 2, "", "میز کنفرانس", groups.FirstOrDefault(g => g.Title.Contains("اثاثه"))?.Title ?? groups.FirstOrDefault()?.Title, "1402/05/10", "1402/05/10", 120000000, $"{year}/01/01", 40000000, 0, "خط مستقیم", 60, "",
            centers.FirstOrDefault()?.Title, "", "");
        Lists(book, ("نوع دارایی", groups.Select(g => g.Title)), ("روش استهلاک", Enum.GetValues<Erp.Assets.Domain.DepreciationMethod>().Select(v => Titles.Of(v))), ("مرکز هزینه", centers.Select(c => c.Title)));
        Notes(book,
            "عنوان، نوع دارایی، تاریخ تحصیل (مثل 1402/05/10) و بهای تحصیل برای همه لازم است؛ مرکز هزینه برای هر دارایی استهلاک‌پذیر.",
            "تاریخ اول دوره: روز اول ماهی که استهلاک از برنامه حساب می‌شود (خالی = اول امسال). استهلاک انباشته، جمع استهلاک تا پیش از همان روز است.",
            "روش استهلاک خالی باشد از روی عمر یا نرخ و وگرنه از نوع دارایی می‌آید؛ عمر و نرخ خالی هم پیشنهاد نوع دارایی است. عمر، کل عمر از تاریخ بهره‌برداری است نه باقی‌مانده.",
            "پلاک خالی باشد خودکار داده می‌شود. برای هیچ سطری سند صادر نمی‌شود.");
        return Save(book, "نمونه ورود دارایی");
    }

    public static ExcelFile Employees(IEnumerable<WorkshopDto> workshops, IEnumerable<JobDto> jobs, IEnumerable<CostCenterListItemDto> centers)
    {
        using var book = NewBook();
        var sheet = Sheet(book, "کارکنان", EmployeeHeaders, [1, 4, 6, 10, 12, 15]);
        Row(sheet, 2, "", "رضا", "احمدی", "0012345679", "محمد", "09121234567", workshops.FirstOrDefault()?.Title, jobs.FirstOrDefault()?.Title,
            centers.FirstOrDefault()?.Title, "1405/01/01", "موقت", "", "مشمول بیمه", 1, "");
        Lists(book, ("کارگاه", workshops.Select(w => w.Title)), ("شغل", jobs.Select(j => j.Title)), ("مرکز هزینه", centers.Select(c => c.Title)),
            ("نوع قرارداد", Enum.GetValues<ContractType>().Select(v => Titles.Of(v))), ("وضعیت بیمه", Enum.GetValues<InsuranceStatus>().Select(v => Titles.Of(v))));
        Notes(book,
            "کد ملی، کارگاه، مرکز هزینه و تاریخ استخدام (مثل 1405/01/01) لازم است؛ نام و نام خانوادگی برای کسی که هنوز در «اشخاص» نیست.",
            "شماره پرسنلی خالی باشد خودکار داده می‌شود. نوع قرارداد خالی = موقت، وضعیت بیمه خالی = مشمول بیمه.",
            "کارگاه، شغل و مرکز هزینه دقیقاً یکی از برگه «فهرست‌ها» باشد (برای کارگاه و مرکز، کد هم قبول است).",
            "حکم حقوقی هر کارمند بعد از این در «احکام حقوقی» ثبت می‌شود.");
        return Save(book, "نمونه ورود کارکنان");
    }

    public static ExcelFile Org(IEnumerable<LookupItemDto> types, IEnumerable<LookupItemDto> ranks, IEnumerable<JobDto> jobs, IEnumerable<CostCenterListItemDto> centers)
    {
        using var book = NewBook();
        var sheet = Sheet(book, "چارت سازمانی", OrgHeaders, [2, 4, 5, 12, 13]);
        Row(sheet, 2, "واحد", "01", "شرکت نمونه", "", "1405/01/01", types.FirstOrDefault()?.Title);
        Row(sheet, 3, "پست", "1001", "مدیرعامل", "01", "1405/01/01", "", "", ranks.FirstOrDefault()?.Title, "", "بله");
        Row(sheet, 4, "واحد", "0101", "فروش", "01", "1405/01/01");
        Row(sheet, 5, "پست", "1002", "کارشناس فروش", "0101", "1405/01/01", "", "", "", "", "", 3);
        Lists(book, ("نوع واحد", types.Select(t => t.Title)), ("رده", ranks.Select(r => r.Title)), ("شغل", jobs.Select(j => j.Title)), ("مرکز هزینه", centers.Select(c => c.Title)));
        Notes(book,
            "هر سطر یک «واحد» یا یک «پست» است و به ترتیب سطرها ثبت می‌شود؛ واحد بالاتر پیش از زیرمجموعه‌اش بیاید.",
            "«کد واحد» در سطر واحد = کد واحد بالاتر (خالی = بالاترین سطح)؛ در سطر پست = کد واحد همان پست.",
            "«رئیس واحد» برای پست مدیر هر واحد «بله» باشد؛ هر واحد یک رئیس دارد.",
            "«کد پست بالاتر» فقط برای استثناست؛ خالی یعنی رئیس همان واحد و برای رئیس واحد، رئیس واحد بالاتر.",
            "«شماره پرسنلی» اختیاری است: شاغل‌های پست، با «،» جدا؛ انتصابشان از «از تاریخ» همان سطر ثبت می‌شود.");
        return Save(book, "نمونه ورود چارت سازمانی");
    }

    private static void Row(IXLWorksheet sheet, int row, params object?[] values)
    {
        for (var c = 0; c < values.Length; c++)
            if (values[c] is int n) sheet.Cell(row, c + 1).Value = n;
            else sheet.Cell(row, c + 1).SetValue(values[c]?.ToString());
    }

    /// <summary>برگه مقدارهای مجاز، هر فهرست در یک ستون.</summary>
    private static void Lists(XLWorkbook book, params (string Title, IEnumerable<string> Values)[] lists)
    {
        var sheet = book.Worksheets.Add("فهرست‌ها");
        sheet.RightToLeft = true;
        for (var c = 0; c < lists.Length; c++)
        {
            Header(sheet.Cell(1, c + 1), lists[c].Title);
            var r = 1;
            foreach (var v in lists[c].Values) sheet.Cell(++r, c + 1).SetValue(v);
            sheet.Column(c + 1).Width = 28;
        }
        sheet.SheetView.FreezeRows(1);
    }

    private static void Notes(XLWorkbook book, params string[] lines)
    {
        var notes = book.Worksheets.Add("توضیحات");
        notes.RightToLeft = true;
        for (var i = 0; i < lines.Length; i++) notes.Cell(i + 1, 1).Value = lines[i];
        notes.Column(1).Width = 120;
    }

    private static XLWorkbook NewBook()
    {
        var book = new XLWorkbook();
        book.Style.Font.FontName = "Tahoma";
        book.Style.Font.FontSize = 10;
        return book;
    }

    private static IXLWorksheet Sheet(XLWorkbook book, string name, string[] headers, int[] textColumns)
    {
        var sheet = book.Worksheets.Add(name);
        sheet.RightToLeft = true;
        for (var c = 0; c < headers.Length; c++)
        {
            Header(sheet.Cell(1, c + 1), headers[c]);
            sheet.Column(c + 1).Width = Math.Max(14, headers[c].Length + 4);
        }
        foreach (var c in textColumns) sheet.Range(2, c, 2000, c).Style.NumberFormat.Format = "@";
        sheet.SheetView.FreezeRows(1);
        return sheet;
    }

    private static void Header(IXLCell cell, string text)
    {
        cell.Value = text;
        cell.Style.Font.Bold = true;
        cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8ECF2");
        cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
    }

    private static ExcelFile Save(XLWorkbook book, string title)
    {
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return new ExcelFile(title + ".xlsx", stream.ToArray(), title);
    }
}
