using Erp.Accounting.Application.Budgets;
using Erp.Accounting.Contracts;
using Erp.Accounting.Domain.Budgets;
using Erp.Api.Components.Shared;
using Erp.Api.Components.Shared.Inputs;
using Erp.BaseData.Application.Companies;
using Erp.Expenses.Application;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Production.Application;
using Erp.Purchases.Application;
using Erp.Sales.Application;
using Erp.Sales.Domain;
using Erp.SharedKernel.Domain;
using Erp.Treasury.Application;
using Erp.Treasury.Domain;

namespace Erp.Api.Infrastructure;

/// <param name="Css">num برای عدد، c برای وسط‌چین، code برای کد.</param>
/// <param name="Width">پهنا به درصد؛ 0 = باقی‌مانده.</param>
public sealed record PrintColumn(string Title, string? Css = null, int Width = 0);

/// <summary>یک فرم آماده چاپ در قالب مشترک (FormPrint.razor).</summary>
public sealed class PrintDoc
{
    public required string Title { get; init; }
    public required string No { get; init; }
    public required string Date { get; init; }
    public PrintParty Company { get; set; } = null!;
    public string? Logo { get; set; }
    /// <summary>صورتحساب فروش: مشخصات کامل فروشنده و خریدار در دو کادر.</summary>
    public bool Invoice { get; init; }
    public string? PartyTitle { get; init; }
    public PrintParty? Party { get; init; }
    /// <summary>مشخصات سربرگ (انبار، نوع پرداخت، فاکتور مرجع، ...)؛ مقدار خالی چاپ نمی‌شود.</summary>
    public List<(string Label, string? Value)> Info { get; init; } = [];
    public required List<PrintColumn> Columns { get; init; }
    public required List<string?[]> Rows { get; init; }
    /// <summary>ردیف جمع جدول، هم‌ستون با Columns؛ خانه اول «جمع».</summary>
    public string?[]? Footer { get; init; }
    public List<(string Label, decimal Amount)> Totals { get; init; } = [];
    /// <summary>مبلغی که به حروف هم نوشته می‌شود (فقط ریال).</summary>
    public decimal? Total { get; init; }
    public string? Description { get; init; }
    public string? Note { get; set; }
    public required string[] Signs { get; init; }
    public bool Landscape { get; init; }
    /// <summary>جدول‌های دیگر فرم با عنوان (فرم‌های شرکت چند جدول دارند).</summary>
    public List<PrintTable> Tables { get; init; } = [];
    /// <summary>متن‌های بلند با عنوان، بعد از جدول‌ها.</summary>
    public List<(string Label, string Value)> Texts { get; init; } = [];
}

public sealed record PrintTable(string Title, List<PrintColumn> Columns, List<string?[]> Rows, string?[]? Footer);

/// <summary>
/// ساخت نسخه چاپی فرم‌ها. خود فرم از سرویسش خوانده می‌شود، پس مجوز مشاهده و محدوده داده همان‌جا کنترل می‌شود؛
/// فرم تازه: یک شاخه در <see cref="LoadAsync"/> و نامش در <see cref="Entities"/> (دکمه چاپ نوار ابزار از همین می‌آید).
/// </summary>
public sealed class FormPrintService(IServiceProvider services, AppSession session)
{
    public static readonly IReadOnlySet<string> Entities = new HashSet<string>
    {
        "Quote", "SalesOrder", "PurchaseRequest", "PurchaseInquiry", "PurchaseOrder", "ImportFile", "SalesInvoice", "SalesReturn", "PurchaseInvoice", "PurchaseReturn", "StockDoc", "StockCount", "WorkOrder", "Budget", "BudgetChange", "Receipt", "Payment", "Transfer", "ImprestSettlement", "ExpenseInvoice", "Asset", "FormRecord",
    };

    private T S<T>() where T : notnull => services.GetRequiredService<T>();

    public async Task<PrintDoc> GetAsync(string entity, long id, CancellationToken ct)
    {
        var doc = await LoadAsync(entity, id, ct);
        var company = S<CompanyProfileService>();
        doc.Company = await company.SelfAsync(session.Info?.CompanyTitle ?? "", ct);
        if (await company.GetLogoAsync(ct) is { } logo) doc.Logo = $"data:{logo.ContentType};base64,{Convert.ToBase64String(logo.Content)}";
        if (entity == "SalesInvoice") doc.Note = (await company.GetAsync(ct))?.InvoiceNote;
        return doc;
    }

    private Task<PrintParty?> PartyAsync(int personId, CancellationToken ct) => S<CompanyProfileService>().PersonAsync(personId, ct);

    private static string Q(decimal v) => v.ToString("#,0.######", System.Globalization.CultureInfo.InvariantCulture);
    private static string M(decimal v) => Format.Amount(v);
    /// <summary>مبلغ؛ صفر خالی.</summary>
    private static string Z(decimal v) => v == 0 ? "" : M(v);

    private static readonly PrintColumn RowNo = new("ردیف", "c", 4);

    private async Task<PrintDoc> LoadAsync(string entity, long id, CancellationToken ct)
    {
        switch (entity)
        {
            case "SalesInvoice":
            {
                var f = await S<SalesInvoiceService>().GetAsync(id, ct);
                return new PrintDoc
                {
                    Title = "صورتحساب فروش کالا و خدمات", No = Format.No(f.DocNo), Date = f.Date, Invoice = true, Landscape = true,
                    PartyTitle = "خریدار", Party = await PartyAsync(f.CustomerId, ct),
                    Info = [("روش تسویه", f.Settlement == SettlementMethod.Mixed ? $"نقد {M(f.CashAmount ?? 0)} ریال و باقی نسیه" : Titles.Of(f.Settlement)), ("سررسید پرداخت", f.DueDate), ("پروژه", f.ProjectTitle)],
                    Columns = TradeColumns("شرح کالا یا خدمت"),
                    Rows = f.Lines.Select(l => TradeRow(l.RowNo, l.ItemCode, l.ItemTitle, l.Lots is null ? l.Description : $"{l.Description}{(l.Description is null ? "" : "، ")}سری {l.Lots}", l.Quantity, l.UnitTitle, l.UnitPrice, l.Discount, l.Amount, l.VatAmount)).ToList(),
                    Footer = TradeFooter(f.GrossAmount, f.DiscountAmount, f.NetAmount, f.VatAmount, f.Total),
                    Total = f.Total, Description = f.Description, Signs = ["مهر و امضای فروشنده", "مهر و امضای خریدار"],
                };
            }
            case "Quote":
            {
                var f = await S<QuoteService>().GetAsync(id, ct);
                return new PrintDoc
                {
                    Title = "پیش‌فاکتور", No = Format.No(f.DocNo), Date = f.Date, Invoice = true, Landscape = true, PartyTitle = "خریدار", Party = await PartyAsync(f.CustomerId, ct),
                    Info = [("اعتبار تا", f.ValidUntil)], Columns = TradeColumns("شرح کالا یا خدمت"),
                    Rows = f.Lines.Select(l => TradeRow(l.RowNo, l.ItemCode, l.ItemTitle, PackText(l.Pack, l.PackUnit, l.Description), l.Quantity, l.UnitTitle, l.UnitPrice, l.Discount, l.Amount, l.VatAmount)).ToList(),
                    Footer = TradeFooter(f.GrossAmount, f.DiscountAmount, f.GrossAmount - f.DiscountAmount, f.VatAmount, f.Total),
                    Total = f.Total, Description = f.Description, Note = f.Terms, Signs = ["مهر و امضای فروشنده", "تأیید خریدار"],
                };
            }
            case "SalesOrder":
            {
                var f = await S<SalesOrderService>().GetAsync(id, ct);
                return new PrintDoc
                {
                    Title = "سفارش فروش", No = Format.No(f.DocNo), Date = f.Date, Invoice = true, Landscape = true, PartyTitle = "خریدار", Party = await PartyAsync(f.CustomerId, ct),
                    Info = [("موعد تحویل", f.DeliveryDate), ("شماره سفارش مشتری", f.CustomerRef), ("انبار تحویل", f.Warehouse), ("پیش‌فاکتور", f.QuoteNo is int q ? Format.No(q) : null)], Columns = TradeColumns("شرح کالا یا خدمت"),
                    Rows = f.Lines.Select(l => TradeRow(l.RowNo, l.ItemCode, l.ItemTitle, PackText(l.Pack, l.PackUnit, l.Description), l.Quantity, l.UnitTitle, l.UnitPrice, l.Discount, l.Amount, l.VatAmount)).ToList(),
                    Footer = TradeFooter(f.GrossAmount, f.DiscountAmount, f.GrossAmount - f.DiscountAmount, f.VatAmount, f.Total),
                    Total = f.Total, Description = f.Description, Note = f.Terms, Signs = ["مهر و امضای فروشنده", "تأیید خریدار"],
                };
            }
            case "PurchaseOrder":
            {
                var f = await S<PurchaseOrderService>().GetAsync(id, ct);
                return new PrintDoc
                {
                    Title = "سفارش خرید", No = Format.No(f.DocNo), Date = f.Date, Landscape = true, PartyTitle = "فروشنده", Party = await PartyAsync(f.SupplierId, ct),
                    Info = [("موعد تحویل", f.DeliveryDate), ("محل تحویل", f.Warehouse), ("شماره پیش‌فاکتور فروشنده", f.SupplierRef), ("ارز", f.Currency)], Columns = TradeColumns("کالا", f.Currency ?? "ریال"),
                    Rows = f.Lines.Select(l => TradeRow(l.RowNo, l.ItemCode, l.ItemTitle, PackText(l.Pack, l.PackUnit, l.Description), l.Quantity, l.UnitTitle, l.UnitPrice, l.Discount, l.Amount, l.VatAmount)).ToList(),
                    Footer = TradeFooter(f.GrossAmount, f.DiscountAmount, f.GrossAmount - f.DiscountAmount, f.VatAmount, f.Total),
                    Total = f.CurrencyId is null ? f.Total : null, Description = f.Description, Note = f.Terms, Signs = ["مسئول خرید", "تأییدکننده", "تأیید فروشنده"],
                };
            }
            case "ImportFile":
            {
                var f = await S<ImportFileService>().GetAsync(id, ct);
                return new PrintDoc
                {
                    Title = "پرونده خرید خارجی", No = Format.No(f.DocNo), Date = f.Date, Landscape = true, PartyTitle = "فروشنده", Party = await PartyAsync(f.SupplierId, ct),
                    Info = [("ارز", f.Currency), ("ثبت سفارش", f.RegistrationNo), ("شرایط تحویل", f.Incoterm), ("فاکتور خارجی", f.InvoiceNo), ("تاریخ فاکتور", f.InvoiceDate), ("نرخ ارز (ریال)", f.ExchangeRate is { } r ? M(r) : null), ("سفارش خرید", f.OrderNo is int o ? Format.No(o) : null), ("وضعیت", Titles.Of(f.Stage))],
                    Columns = [RowNo, new("کد", "c code", 9), new("کالا"), new("مقدار", "num", 9), new("واحد", "c", 7), new($"فی ({f.Currency})", "num", 11), new($"مبلغ ({f.Currency})", "num", 13), new("وزن", "num", 8), new("بهای تمام‌شده (ریال)", "num", 15)],
                    Rows = f.Lines.Select(l => (string?[])[$"{l.RowNo}", l.ItemCode, l.Description is null ? l.ItemTitle : $"{l.ItemTitle} — {l.Description}", Q(l.Quantity), l.UnitTitle, M(l.UnitPrice), M(l.Amount), l.Weight is { } w ? Q(w) : null, l.Landed is { } x ? M(x) : null]).ToList(),
                    Footer = ["جمع", null, null, null, null, null, M(f.Amount), null, f.Lines.All(l => l.Landed is not null) ? M(f.Lines.Sum(l => l.Landed!.Value)) : null],
                    Tables = f.Costs.Count == 0 ? [] : [new PrintTable("هزینه‌ها", [RowNo, new("تاریخ", "c code", 10), new("نوع هزینه", null, 20), new("طرف حساب"), new("مبلغ ارزی", "num", 14), new("مبلغ (ریال)", "num", 14), new("ارزش افزوده", "num", 12)],
                        f.Costs.Select((c, i) => (string?[])[$"{i + 1}", c.Date, c.TypeTitle, c.SupplierName, c.CurrencyAmount is { } fx ? M(fx) : null, M(c.Amount), Z(c.VatAmount)]).ToList(), ["جمع", null, null, null, null, M(f.CostTotal), Z(f.Costs.Sum(c => c.VatAmount))])],
                    Description = f.Description, Signs = ["مسئول خرید", "بازرگانی خارجی", "تأیید مالی"],
                };
            }
            case "PurchaseRequest":
            {
                var f = await S<PurchaseRequestService>().GetAsync(id, ct);
                return new PrintDoc
                {
                    Title = "درخواست خرید", No = Format.No(f.DocNo), Date = f.Date, Info = [("درخواست‌کننده", f.Requester), ("مرکز هزینه", f.Center), ("تاریخ نیاز", f.NeededBy)],
                    Columns = [RowNo, new("کد کالا", "c code", 12), new("کالا"), new("مقدار", "num", 12), new("واحد", "c", 8), new("شرح", null, 26)],
                    Rows = f.Lines.Select(l => (string?[])[$"{l.RowNo}", l.ItemCode, l.ItemTitle, Q(l.Quantity), l.UnitTitle, PackText(l.Pack, l.PackUnit, l.Description)]).ToList(),
                    Description = f.Description, Signs = ["درخواست‌کننده", "انباردار", "تأییدکننده"],
                };
            }
            case "PurchaseInquiry":
            {
                var f = await S<PurchaseInquiryService>().GetAsync(id, ct);
                decimal Sum(InquiryOfferDto o) => f.Lines.Select((l, i) => TradeMath.Gross(l.Quantity, o.Prices[i] ?? 0)).Sum();
                return new PrintDoc
                {
                    Title = "استعلام و مقایسه قیمت", No = Format.No(f.DocNo), Date = f.Date, Landscape = true, Info = [("مهلت جواب", f.Deadline)],
                    Columns = [RowNo, new("کد کالا", "c code", 8), new("کالا"), new("مقدار", "num", 8), new("واحد", "c", 6), .. f.Offers.Select(o => new PrintColumn(o.Supplier, "num"))],
                    // ستاره = فروشنده انتخاب‌شده آن ردیف
                    Rows = [.. f.Lines.Select((l, i) => (string?[])[$"{l.RowNo}", l.ItemCode, l.ItemTitle, Q(l.Quantity), l.UnitTitle, .. f.Offers.Select(o => o.Prices[i] is { } p ? $"{(l.WinnerId == o.SupplierId ? "★ " : "")}{M(p)}" : null)]),
                        ["", "", "مدت تحویل (روز)", null, null, .. f.Offers.Select(o => o.DeliveryDays?.ToString())], ["", "", "شرایط پرداخت", null, null, .. f.Offers.Select(o => o.PaymentTerms)]],
                    Footer = ["جمع", null, null, null, null, .. f.Offers.Select(o => (string?)M(Sum(o)))],
                    Description = f.Description, Signs = ["مسئول خرید", "تأییدکننده"],
                };
            }
            case "PurchaseInvoice":
            {
                var f = await S<PurchaseInvoiceService>().GetAsync(id, ct);
                return new PrintDoc
                {
                    Title = "فاکتور خرید", No = Format.No(f.DocNo), Date = f.Date, Landscape = true, PartyTitle = "تأمین‌کننده", Party = await PartyAsync(f.SupplierId, ct),
                    Info = [("شماره فاکتور فروشنده", f.InvoiceNo), ("تاریخ فاکتور فروشنده", f.InvoiceDate), ("شماره مالیاتی", f.SellerTaxId)],
                    Columns = TradeColumns("کالا"),
                    Rows = f.Lines.Select(l => TradeRow(l.RowNo, l.ItemCode, l.ItemTitle, l.Description, l.Quantity, l.UnitTitle, l.UnitPrice, l.Discount, l.Amount, l.VatAmount)).ToList(),
                    Footer = TradeFooter(f.GrossAmount, f.DiscountAmount, f.NetAmount, f.VatAmount, f.Total),
                    Total = f.Total, Description = f.Description, Signs = ["تنظیم‌کننده", "مسئول خرید", "تأیید مالی"],
                };
            }
            case "SalesReturn":
            {
                var f = await S<SalesReturnService>().GetAsync(id, ct);
                return Return("برگشت از فروش", f.DocNo, f.Date, "خریدار", await PartyAsync(f.CustomerId, ct), $"{Format.No(f.InvoiceDocNo)} — {f.InvoiceDate}", f.Description,
                    f.Lines.Select(l => (l.RowNo, l.ItemCode, l.ItemTitle, l.Quantity, l.UnitTitle, l.Amount, l.VatAmount)).ToList(), f.Total);
            }
            case "PurchaseReturn":
            {
                var f = await S<PurchaseReturnService>().GetAsync(id, ct);
                return Return("برگشت از خرید", f.DocNo, f.Date, "تأمین‌کننده", await PartyAsync(f.SupplierId, ct), $"{Format.No(f.InvoiceDocNo)} — {f.InvoiceDate}", f.Description,
                    f.Lines.Select(l => (l.RowNo, l.ItemCode, l.ItemTitle, l.Quantity, l.UnitTitle, l.Amount, l.VatAmount)).ToList(), f.Total);
            }
            case "StockDoc":
            {
                // رسید و حواله تعدادی چاپ می‌شود؛ بها دست انباردار نمی‌رود
                var f = await S<StockDocService>().GetAsync(id, ct);
                var consumption = f.Type == StockDocType.Consumption;
                List<PrintColumn> columns = [RowNo, new("کد کالا", "c code", 12), new("کالا"), new("مقدار", "num", 12), new("واحد", "c", 8)];
                if (consumption) columns.AddRange([new("عامل هزینه", null, 16), new("مرکز هزینه", null, 16)]);
                var lots = f.Lines.Any(l => l.Lots.Count > 0);
                if (lots) columns.Add(new("سری ساخت و انقضا", null, 22));
                columns.Add(new("شرح", null, 20));
                return new PrintDoc
                {
                    Title = f.Type.Title(), No = Format.No(f.DocNo), Date = f.Date, PartyTitle = f.PartyId is null ? null : f.Type.PartyTitle(),
                    Party = f.PartyId is int p ? await PartyAsync(p, ct) : null, Info = [("انبار", f.Warehouse)],
                    Columns = columns,
                    Rows = f.Lines.Select(l => (string?[])[$"{l.RowNo}", l.ItemCode, l.ItemTitle, Q(l.Quantity), l.UnitTitle, .. consumption ? [l.CostFactor, l.CostCenter] : Array.Empty<string?>(), .. lots ? [string.Join("؛ ", l.Lots.Select(k => LotModel.Text(k) + (l.Lots.Count > 1 ? $" ({Q(k.Quantity)})" : "")))] : Array.Empty<string?>(), PackText(l.Pack, l.PackUnit, l.Description)]).ToList(),
                    Description = f.Description, Signs = f.Type.IsReceipt() ? ["تحویل‌دهنده", "انباردار", "تأییدکننده"] : ["درخواست‌کننده", "انباردار", "تحویل‌گیرنده"],
                };
            }
            case "Budget":
            {
                // ستون‌ها فصلی؛ دوازده ماه در صفحه جا نمی‌شود و در گزارش «ماه به ماه» هست
                var f = await S<BudgetService>().GetAsync((int)id, ct);
                static decimal Quarter(BudgetLineDto l, int q) => l.Final.Skip(q * 3).Take(3).Sum();
                string?[] Sum(string title, Func<BudgetSide, decimal, decimal> share) => [null, title, null, null, .. Enumerable.Range(0, 4).Select(q => M(f.Lines.Sum(l => share(l.Side, Quarter(l, q))))), M(f.Lines.Sum(l => share(l.Side, l.Final.Sum())))];
                var (income, cost) = (f.Lines.Sum(l => l.Side.Income(l.Final.Sum())), f.Lines.Sum(l => l.Side.Cost(l.Final.Sum())));
                return new PrintDoc
                {
                    Title = f.Title, No = f.Year, Date = f.ApprovedAt ?? "تصویب نشده", Landscape = true, Info = [("سال مالی", f.Year), ("وضعیت", Erp.Api.Components.Pages.Budgets.BudgetState.Text(f.Status)), ("اصلاحیه‌ها", f.ChangeCount > 0 ? "رقم‌ها با اصلاحیه‌های تأییدشده است" : null)],
                    Columns = [RowNo, new("حساب"), new("مرکز هزینه", null, 14), new("عامل هزینه", null, 14), new("سه‌ماهه اول", "num", 11), new("سه‌ماهه دوم", "num", 11), new("سه‌ماهه سوم", "num", 11), new("سه‌ماهه چهارم", "num", 11), new("سال", "num", 12)],
                    Rows = [.. f.Lines.Select((l, i) => (string?[])[$"{i + 1}", l.Account ?? l.Description, l.Center, l.Factor, .. Enumerable.Range(0, 4).Select(q => M(Quarter(l, q))), M(l.Final.Sum())]),
                        .. income != 0 ? [Sum("جمع درآمد (منهای برگشت و تخفیف)", BudgetSides.Income)] : Array.Empty<string?[]>(), .. cost != 0 ? [Sum("جمع هزینه‌ها", BudgetSides.Cost)] : Array.Empty<string?[]>()],
                    Totals = income != 0 && cost != 0 ? [("سود (زیان) بودجه", income - cost)] : [],
                    Description = f.Description, Signs = ["تهیه‌کننده", "مدیر مالی", "مدیرعامل"],
                };
            }
            case "BudgetChange":
            {
                var f = await S<BudgetChangeService>().GetAsync((int)id, ct);
                return new PrintDoc
                {
                    Title = f.Kind == BudgetChangeKind.Transfer ? "جابه‌جایی بودجه" : "متمم بودجه", No = Format.No(f.DocNo), Date = f.Date, Info = [("بودجه", f.Budget), ("تاریخ تأیید", f.ApprovedAt ?? "تأیید نشده")],
                    Columns = [RowNo, new("ردیف بودجه"), new("ماه", null, 14), new("کاهش (ریال)", "num", 18), new("افزایش (ریال)", "num", 18)],
                    Rows = f.Lines.Select((l, i) => (string?[])[$"{i + 1}", l.Line, l.Period, l.Amount < 0 ? M(-l.Amount) : null, l.Amount > 0 ? M(l.Amount) : null]).ToList(),
                    Footer = ["جمع", null, null, Z(-f.Lines.Where(l => l.Amount < 0).Sum(l => l.Amount)), Z(f.Lines.Where(l => l.Amount > 0).Sum(l => l.Amount))],
                    Description = f.Description, Signs = ["درخواست‌کننده", "مدیر مالی", "تأییدکننده"],
                };
            }
            case "WorkOrder":
            {
                var f = await S<WorkOrderService>().GetAsync(id, ct);
                return new PrintDoc
                {
                    Title = "دستور تولید", No = Format.No(f.DocNo), Date = f.Date,
                    Info = [("محصول", $"{f.ProductCode} {f.Product}"), ("مقدار", $"{Q(f.Quantity)} {f.Unit}"), ("مانده", f.Done > 0 && f.Remaining > 0 ? $"{Q(f.Remaining)} {f.Unit}" : null), ("فرمول", f.Bom), ("شروع", f.StartDate), ("موعد", f.DueDate), ("انبار محصول", f.Warehouse), ("سفارش فروش", f.SalesOrderNo is int s ? Format.No(s) : null)],
                    Columns = [RowNo, new("کد", "c code", 11), new("ماده"), new("انبار برداشت", null, 18), new("مقدار لازم", "num", 13), new("واحد", "c", 9), new("تحویل‌شده", "num", 13)],
                    Rows = f.Materials.Select((m, i) => (string?[])[$"{i + 1}", m.ItemCode, m.ItemTitle, m.Warehouse, Q(m.Required), m.Unit, null]).ToList(),
                    Tables = f.Operations.Count == 0 ? [] : [new PrintTable("مراکز", [RowNo, new("مرکز"), new("نفر-ساعت استاندارد", "num", 16), new("ماشین-ساعت استاندارد", "num", 16), new("شروع واقعی", null, 15), new("پایان واقعی", null, 15)],
                        f.Operations.Select((o, i) => (string?[])[$"{i + 1}", o.Center, Q(o.ManHours), Q(o.MachineHours), null, null]).ToList(), null)],
                    Description = f.Description, Signs = ["برنامه‌ریز", "سرپرست تولید", "انباردار"],
                };
            }
            case "StockCount":
            {
                // تا بسته نشده، برگه خالی شمارش است و موجودی سیستم در آن نمی‌آید تا شمارنده واقعاً بشمارد
                var f = await S<StockCountService>().GetAsync(id, ct);
                static string? N(decimal? v) => v is { } x ? Q(x) : null;
                if (f.Status == Erp.Inventory.Domain.StockCountStatus.Counting)
                    return new PrintDoc
                    {
                        Title = "برگه شمارش انبار", No = Format.No(f.DocNo), Date = f.Date, Info = [("انبار", f.Warehouse)],
                        Columns = [RowNo, new("کد کالا", "c code", 11), new("کالا"), new("واحد", "c", 8), new("شمارش اول", "num", 11), new("شمارش دوم", "num", 11), new("شمارش سوم", "num", 11), new("توضیح", null, 15)],
                        Rows = f.Lines.Select((l, i) => (string?[])[$"{i + 1}", l.ItemCode, l.Lot is { } k ? $"{l.ItemTitle} — {LotModel.Text(k)}" : l.ItemTitle, l.UnitTitle, N(l.Count1), N(l.Count2), N(l.Count3), l.Note]).ToList(),
                        Description = f.Description, Signs = ["شمارنده اول", "شمارنده دوم", "انباردار"],
                    };
                return new PrintDoc
                {
                    Title = "صورت انبارگردانی", No = Format.No(f.DocNo), Date = f.Date, Info = [("انبار", f.Warehouse), ("تاریخ بستن", f.ClosedAt)],
                    Columns = [RowNo, new("کد کالا", "c code", 11), new("کالا"), new("واحد", "c", 8), new("موجودی سیستم", "num", 12), new("شمارش نهایی", "num", 12), new("کسری", "num", 10), new("اضافی", "num", 10), new("توضیح", null, 15)],
                    Rows = f.Lines.Select((l, i) =>
                    {
                        var final = Erp.Inventory.Domain.StockCountLine.FinalOf(l.Count1, l.Count2, l.Count3);
                        var d = final - l.Book;
                        return (string?[])[$"{i + 1}", l.ItemCode, l.Lot is { } k ? $"{l.ItemTitle} — {LotModel.Text(k)}" : l.ItemTitle, l.UnitTitle, Q(l.Book), final is { } x ? Q(x) : "شمرده نشد", d < 0 ? Q(-d.Value) : null, d > 0 ? Q(d.Value) : null, l.Note];
                    }).ToList(),
                    Description = f.Description, Signs = ["انباردار", "نماینده مالی", "تأیید مدیریت"],
                };
            }
            case "FormRecord":
            {
                var f = await S<Erp.Forms.Application.FormRecordService>().GetAsync(id, ct);
                var fields = f.Form.Definition.Fields.Where(x => x.Type != Erp.Forms.Domain.FieldType.Button && Erp.Forms.Domain.FormEngine.IsVisible(x, f.Values)).ToList();
                string? Text(Erp.Forms.Domain.FormField x, Erp.Forms.Domain.FieldValue v) => Erp.Api.Components.Pages.Forms.FormRecordList.Show(x, v);
                IEnumerable<Erp.Forms.Domain.FormField> Cells(Erp.Forms.Domain.FormField t) => t.Columns.Where(c => c.Type != Erp.Forms.Domain.FieldType.Button);
                bool Number(Erp.Forms.Domain.FormField x) => Erp.Forms.Domain.FieldTypes.IsNumeric(x.Type);
                return new PrintDoc
                {
                    Title = f.Form.Title, No = Format.No(f.RecordNo), Date = f.Date, Columns = [], Rows = [],
                    Info = [.. fields.Where(x => !x.IsTable && x.Type is not (Erp.Forms.Domain.FieldType.Heading or Erp.Forms.Domain.FieldType.LongText)).Select(x => (x.Title, Text(x, f.Values[x.Key])))],
                    Texts = [.. fields.Where(x => x.Type == Erp.Forms.Domain.FieldType.LongText && !string.IsNullOrWhiteSpace(f.Values[x.Key].Text)).Select(x => (x.Title, f.Values[x.Key].Text!))],
                    Tables = [.. fields.Where(x => x.IsTable && f.Values.Rows(x.Key).Count > 0).Select(t => new PrintTable(t.Title, [RowNo, .. Cells(t).Select(c => new PrintColumn(c.Title, Number(c) ? "num" : null))],
                        [.. f.Values.Rows(t.Key).Select((r, i) => (string?[])[(i + 1).ToString(), .. Cells(t).Select(c => Text(c, r[c.Key]))])],
                        t.Columns.Any(c => c.Total)
                            ? ["جمع", .. Cells(t).Select(c => c.Total ? Q(f.Values.Rows(t.Key).Sum(r => r[c.Key].Number ?? 0)) : null)] : null))],
                    Landscape = fields.Any(x => x.Columns.Count > 6), Signs = ["ثبت‌کننده", "تأییدکننده"],
                };
            }
            case "Asset":
            {
                var f = await S<Erp.Assets.Application.AssetService>().GetAsync((int)id, ct);
                var q = f.Acquisition;
                return new PrintDoc
                {
                    Title = "شناسنامه دارایی ثابت", No = f.Code, Date = q.Date,
                    Info = [("عنوان", f.Title), ("گروه", f.Group), ("سریال", f.SerialNo), ("مرکز هزینه", f.Events.LastOrDefault(e => e.Center is not null)?.Center ?? q.Center), ("محل", f.Events.LastOrDefault(e => e.Kind == Erp.Assets.Domain.AssetDocKind.Move)?.Location ?? q.Location),
                        ("تحویل‌گیرنده", f.Custodian), ("تاریخ بهره‌برداری", f.ServiceDate), ("روش استهلاک", Titles.Of(f.Method) + (f.LifeMonths is int m ? $"، {m} ماه" : f.AnnualRate is { } r ? $"، {r:0.##}٪" : ""))],
                    Columns = [new("تاریخ", "c code", 14), new("رویداد", null, 16), new("طرف حساب", null, 20), new("شرح"), new("مبلغ (ریال)", "num", 18)],
                    Rows = new[] { q }.Concat(f.Events).Select(e => (string?[])[e.Date, Erp.Assets.Application.AssetTitles.Of(e.Kind), e.Person,
                        string.Join("، ", new[] { e.Center, e.Location, e.Custodian, e.InvoiceNo is null ? null : $"فاکتور {e.InvoiceNo}", e.Description }.Where(x => !string.IsNullOrWhiteSpace(x))), Z(e.Amount)]).ToList(),
                    Totals = [("بهای تمام‌شده", f.Cost), ("استهلاک انباشته", f.Accumulated), (f.Status == Erp.Assets.Domain.AssetStatus.Out ? "ارزش دفتری هنگام خروج" : "ارزش دفتری", f.Book)],
                    Description = f.Notes, Signs = ["تحویل‌گیرنده", "امین اموال", "تأیید مالی"],
                };
            }
            case "Receipt":
            {
                var f = await S<ReceiptService>().GetAsync(id, ct);
                return await CashAsync("رسید دریافت", f, "دریافت از", ["پرداخت‌کننده", "صندوق‌دار", "تأیید مالی"], ct);
            }
            case "Payment":
            {
                var f = await S<PaymentService>().GetAsync(id, ct);
                return await CashAsync("رسید پرداخت", f, "پرداخت به", ["تنظیم‌کننده", "تأیید مالی", "دریافت‌کننده"], ct);
            }
            case "Transfer":
            {
                var f = await S<TransferService>().GetAsync(id, ct);
                var currency = await CurrencyAsync(f.Currency, ct);
                return new PrintDoc
                {
                    Title = "انتقال وجه", No = Format.No(f.DocNo), Date = f.Date, Info = [("شماره پیگیری", f.RefNo), ("مبلغ ارزی", currency), ("کارمزد ارزی", f.CurrencyFee == 0 ? null : M(f.CurrencyFee))],
                    Columns = [new("از"), new("به"), new("مبلغ (ریال)", "num", 20), new("کارمزد (ریال)", "num", 18)],
                    Rows = [[f.FromTitle, f.ToTitle, M(f.Amount), Z(f.Fee)]],
                    Total = f.Amount, Description = f.Description, Signs = ["تنظیم‌کننده", "تأیید مالی"],
                };
            }
            case "ImprestSettlement":
            {
                var f = await S<ImprestSettlementService>().GetAsync(id, ct);
                return new PrintDoc
                {
                    Title = "صورت‌هزینه تنخواه", No = Format.No(f.DocNo), Date = f.Date, Info = [("تنخواه‌گردان", f.FundTitle)],
                    Columns = [RowNo, new("هزینه یا طرف حساب"), new("مرکز هزینه", null, 16), new("شرح", null, 24), new("مبلغ (ریال)", "num", 14), new("ارزش افزوده", "num", 12)],
                    Rows = f.Lines.Select(l => (string?[])[$"{l.RowNo}", l.FactorTitle ?? $"{l.TypeTitle}: {l.PersonName}", l.CenterTitle, l.Description, M(l.Amount), Z(l.VatAmount)]).ToList(),
                    Footer = ["جمع", null, null, null, M(f.LinesTotal), Z(f.VatAmount)],
                    Totals = f.VatAmount == 0 ? [] : [("جمع کل", f.Total)],
                    Total = f.Total, Description = f.Description, Signs = ["تنخواه‌دار", "رسیدگی‌کننده", "تأیید مالی"],
                };
            }
            case "ExpenseInvoice":
            {
                var f = await S<ExpenseInvoiceService>().GetAsync(id, ct);
                return new PrintDoc
                {
                    Title = "شناسایی هزینه", No = Format.No(f.DocNo), Date = f.Date, PartyTitle = "تأمین‌کننده", Party = await PartyAsync(f.SupplierId, ct),
                    Info = [("شماره فاکتور فروشنده", f.InvoiceNo), ("تاریخ فاکتور فروشنده", f.InvoiceDate)],
                    Columns = [RowNo, new("عامل هزینه"), new("مرکز هزینه", null, 18), new("شرح", null, 24), new("مبلغ (ریال)", "num", 14), new("ارزش افزوده", "num", 12)],
                    Rows = f.Lines.Select(l => (string?[])[$"{l.RowNo}", l.FactorTitle, l.CenterTitle, l.Description, M(l.Amount), Z(l.VatAmount)]).ToList(),
                    Footer = ["جمع", null, null, null, M(f.LinesTotal), Z(f.VatAmount)],
                    Totals = f.VatAmount == 0 ? [] : [("جمع کل", f.Total)],
                    Total = f.Total, Description = f.Description, Signs = ["تنظیم‌کننده", "رسیدگی‌کننده", "تأیید مالی"],
                };
            }
            default: throw new DomainException("این فرم نسخه چاپی ندارد.");
        }
    }

    // ---------------- قالب‌های مشترک ----------------

    /// <summary>مقدار با واحد فرعی پیش از شرح ردیف.</summary>
    private static string? PackText(PackInput? pack, string? unit, string? description) => pack is null ? description : $"{Q(pack.Quantity)} {unit}{(string.IsNullOrWhiteSpace(description) ? "" : $" — {description}")}";

    /// <summary>«۱٬۰۰۰ دلار با نرخ ...»؛ ریالی = null.</summary>
    private async Task<string?> CurrencyAsync(LineCurrencyInput? c, CancellationToken ct) =>
        c is null ? null : $"{M(c.Amount)} {(await S<ICurrencies>().DemandAsync(c.CurrencyId, true, ct)).Title} با نرخ {M(c.Rate)}";

    private static List<PrintColumn> TradeColumns(string item, string currency = "ریال") =>
    [
        RowNo, new("کد", "c code", 7), new(item), new("مقدار", "num", 7), new("واحد", "c", 6), new($"مبلغ واحد ({currency})", "num", 10), new($"مبلغ کل ({currency})", "num", 11),
        new("تخفیف", "num", 8), new("پس از تخفیف", "num", 11), new("مالیات و عوارض", "num", 9), new($"جمع ({currency})", "num", 11),
    ];

    private static string?[] TradeRow(short no, string code, string title, string? description, decimal qty, string unit, decimal price, decimal discount, decimal amount, decimal vat) =>
        [$"{no}", code, string.IsNullOrWhiteSpace(description) ? title : $"{title} — {description}", Q(qty), unit, M(price), M(amount + discount), Z(discount), M(amount), Z(vat), M(amount + vat)];

    private static string?[] TradeFooter(decimal gross, decimal discount, decimal net, decimal vat, decimal total) =>
        ["جمع", null, null, null, null, null, M(gross), Z(discount), M(net), Z(vat), M(total)];

    private static PrintDoc Return(string title, int no, string date, string partyTitle, PrintParty? party, string invoice, string? description,
        List<(short RowNo, string Code, string Title, decimal Qty, string Unit, decimal Amount, decimal Vat)> lines, decimal total) => new()
    {
        Title = title, No = Format.No(no), Date = date, PartyTitle = partyTitle, Party = party, Info = [("فاکتور مرجع", invoice)],
        Columns = [RowNo, new("کد کالا", "c code", 10), new("کالا"), new("مقدار", "num", 10), new("واحد", "c", 8), new("مبلغ (ریال)", "num", 14), new("مالیات و عوارض", "num", 12), new("جمع (ریال)", "num", 14)],
        Rows = lines.Select(l => (string?[])[$"{l.RowNo}", l.Code, l.Title, Q(l.Qty), l.Unit, M(l.Amount), Z(l.Vat), M(l.Amount + l.Vat)]).ToList(),
        Footer = ["جمع", null, null, null, null, M(lines.Sum(l => l.Amount)), Z(lines.Sum(l => l.Vat)), M(total)],
        Total = total, Description = description, Signs = ["تنظیم‌کننده", "تأیید مالی", partyTitle],
    };

    private async Task<PrintDoc> CashAsync(string title, ReceiptPaymentDto f, string partyTitle, string[] signs, CancellationToken ct)
    {
        var setup = S<TreasurySetupService>();
        var boxes = (await setup.GetCashBoxesAsync(true, ct)).ToDictionary(b => b.Id, b => b.Title);
        var banks = (await setup.GetBankAccountsAsync(true, ct)).ToDictionary(b => b.Id, b => b.Title);
        string Kind(Instrument i) => i switch
        {
            Instrument.Cash => "نقد", Instrument.Bank => "بانکی", Instrument.Cheque => "چک", Instrument.SpendCheque => "خرج چک دریافتی", _ => i.ToString()
        };
        string? Place(TreasuryLineDto l) => l.BankAccountId is int b ? banks.GetValueOrDefault(b) : l.CashBoxId is int c ? boxes.GetValueOrDefault(c) : null;
        string Detail(TreasuryLineDto l) => string.Join("، ", new[]
        {
            l.Cheque is { } q ? $"چک {q.SerialNo}{(q.BankTitle is null ? "" : $" {q.BankTitle}")}، سررسید {q.DueDate}{(q.SayadId is null ? "" : $"، صیاد {q.SayadId}")}" : null,
            l.RefNo is null ? null : $"پیگیری {l.RefNo}", l.Description,
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var currencies = new Dictionary<short, string?>();
        foreach (var l in f.Lines.Where(l => l.Currency is not null)) currencies[l.RowNo] = await CurrencyAsync(l.Currency, ct);
        return new PrintDoc
        {
            Title = title, No = Format.No(f.DocNo), Date = f.Date, PartyTitle = partyTitle, Party = await PartyAsync(f.PersonId, ct), Info = [("بابت", f.TypeTitle)],
            Columns = [RowNo, new("روش", "c", 14), new("صندوق یا بانک", null, 22), new("مشخصات"), new("مبلغ (ریال)", "num", 18)],
            Rows = f.Lines.Select(l => (string?[])[$"{l.RowNo}", Kind(l.Instrument), Place(l), string.Join("، ", new[] { currencies.GetValueOrDefault(l.RowNo), Detail(l) }.Where(x => !string.IsNullOrEmpty(x))), M(l.Amount)]).ToList(),
            Footer = ["جمع", null, null, null, M(f.Total)],
            Total = f.Total, Description = f.Description, Signs = signs,
        };
    }
}
