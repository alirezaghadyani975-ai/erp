# راهنمای پروژه برای Claude

نرم‌افزار ERP تجاری برای بازار ایران. مالک: علیرضا (حسابداری مدیریت، مشاور ERP، مسلط به SQL).
زبان گفتگو و همه پیام‌های کاربرپسند (خطاها، توضیحات کد): **فارسی**.

## وضعیت
- ماژول اول: هسته مالی (کدینگ، تفصیلی شناور ۶سطحی، اشخاص، سال/دوره مالی، سند). API و دیتابیس آماده و تست‌شده.
- طراحی مرجع: سند «طراحی هسته مالی» در claude.ai و فایل‌های `database/`. تصمیم‌ها در README.md.
- رابط کاربری Blazor + MudBlazor (RTL، وزیرمتن): اسناد، ثبت سند، کدینگ و قواعد تفصیلی، اشخاص، سال/دوره مالی.
- ماژول **اطلاعات پایه** (`src/Modules/BaseData`، schema `base`): اشخاص، نقش‌ها، جدول‌های پایه (کشور/استان/شهر/...)، بانک‌ها.
  حسابداری از طریق `IPersonLinks` (در `Erp.BaseData.Contracts`) تفصیلی اشخاص را می‌سازد؛ دو DbContext با `CompanyConnection` یک تراکنش مشترک دارند.
- اشخاص کامل با نقش‌ها و تفصیلی مشترک (کارمند جدا)، رابط‌ها، مدارک، هشدار تکراری؛ گروه‌های تفصیلی با طول کد و مدیریت تفصیلی‌ها؛
  کنترل صحت شناسه‌های ایرانی (`IranianIds`). حذف امن (با تأیید) برای شخص، گروه/حساب تفصیلی، نقش، قلم پایه، حساب اختصاصی، سند پیش‌نویس، سال بدون سند.
- **کارگزینی پایه** (`src/Modules/Personnel`، schema `hr`) و **حقوق و دستمزد** (`src/Modules/Payroll`، schema `pay`؛ طرح: `docs/payroll-design.md`):
  کارگاه بیمه (نرخ‌ها)، شغل (کد بیمه)، پرونده پرسنلی فقط برای شخص حقیقی با نقش کارمند و مرکز هزینه پیش‌فرض. حقوق فقط از
  `Erp.Personnel.Contracts` (`EmployeeRef`) می‌خواند. اقلام حقوق با فرمول (`Formula`: + - * /، مقایسه، MIN/MAX/ROUND/IF؛ متغیرها: `PayVariables`،
  پارامترهای سال `pay.YearParams` و کد اقلام)، اقلام قانونی `IsSystem`؛ حکم مقدار اقلام «حکمی» را از تاریخ اجرا می‌دهد.
  مالیات حقوق را سامانه مالیاتی حساب می‌کند (منبع `TaxOffice`: فایل می‌رود، اکسل نتیجه وارد می‌شود). اجرای ماهانه `PayRunService` (کارکرد، `PayCalculator`، ورود مالیات بعد از محاسبه) ساخته شد؛ فایل‌های قانونی با `PayrollFilesService` (لیست بیمه DBF با کدگذاری `IranSystem` و فایل مالیات WP/WH)؛ وام و مساعده (`LoanService`، قسط در محاسبه)، قطعی و سند `pay_run` (`PayRunService.FinalizeAsync`) ساخته شد؛ پرداخت گروهی (`SalaryPaymentService`)، تسویه حساب (`PayRunService.SettleAsync`، عیدی ماه ۱۲ و تسویه از محل ذخیره، سنوات و مرخصی فقط در تسویه) و فیش چاپی هم ساخته شد؛ گزارش‌ها با `PayrollReportService` و قالب `ReportTableView` (نمایش، چاپ، اکسل).
  **الگوی محاسبه** (اسکریپت ۲۹، طرح `docs/payroll-templates-design.md`، `PayTemplateService`، `/payroll/groups|templates|templates/assign`):
  گروه استخدامی پارامترهای سال (BONUS_DAYS، SEVERANCE_DAYS، LEAVE_DAYS، OT_RATE، ...) و نرخ بیمه را جایگزین می‌کند؛ الگو = گروه + اقلام + فرمول
  جایگزین؛ اتصال تاریخ‌دار کارمند (تکی/گروهی)؛ `PayPlans.LoadAsync` طرح هر کارمند را می‌سازد و `Attendance.TemplateId` ثبت می‌شود.
  بدون اتصال = الگوی DEFAULT. **فرمول‌ساز** (`FormulaBuilder`، `PayFormulaService`، `FormulaText`): نمایش فارسی، ماشین‌حساب،
  انتخاب پارامتر با نام فارسی، ویرایش متنی، آزمایش با مقدار آخرین حقوق کارمند؛ `Formula.Split` همان قاعده تجزیه است.
- کدینگ استاندارد (۰۸ از سپیدار، ۰۹ ترتیب استاندارد سخت به نقد): ۱ دارایی غیرجاری، ۲ جاری، ۳ حقوق مالکانه، ۴ بدهی غیرجاری،
  ۵ جاری، ۶ درآمد، ۷ بهای تمام‌شده، ۸ هزینه‌ها، ۹ انتظامی. کد معین با کد کلش شروع می‌شود (صندوق 2801).
- ماژول **بهای تمام‌شده** (`src/Modules/Costing`، schema `cost`): عوامل هزینه (با گروه و رفتار)، انواع و مراکز هزینه با تسهیم/جذب.
  گروه ۸: کل = ماهیت (`CostNature`: حقوق، کارکنان، استهلاک، سایر عملیاتی، مالی)، معین = وظیفه (`CostFunction`)؛ تفصیلی ۱ عامل، تفصیلی ۲ مرکز.
  حسابداری با `ICostDetailLinks` (در `Erp.Costing.Contracts`) تفصیلی عامل/مرکز را می‌سازد و ناسازگاری ماهیت/وظیفه را در سند رد می‌کند.
  «نوع هزینه» جدا نداریم؛ عامل مستقیم گروه دارد. معین‌های «مواد مصرفی» تفصیلی ندارند.
- همه معین‌ها قاعده تفصیلی پیش‌فرض دارند و **همه سطح‌ها اجباری‌اند**؛ گروه‌های تفصیلی ۶ رقمی با پیشوند گروه
  (اشخاص حقیقی 600001، حقوقی 800001، ماه سررسید 150001–150012، ...).
- **موتور سند خودکار** (`IVoucherPosting` در `Erp.Accounting.Contracts`، پیاده‌سازی `PostingService`): الگو در `fin.PostingTemplates`
  (ردیف: کلید، طرف، معین ثابت یا قاعده `cost`)؛ تفصیلی‌ها با تطبیق نوع پر می‌شوند. زیرسیستم فرم و سند را در یک تراکنش
  ثبت/بازنویسی/حذف می‌کند؛ سند خودکار از فرم سند دستی تغییر نمی‌کند. زیرسیستم جدید: کلید الگو + `SourceLinks` در رابط کاربری.
- ماژول **هزینه‌ها** (`src/Modules/Expenses`، schema `exp`): شناسایی هزینه (فاکتور خدماتی) با ردیف عامل + مرکز.
- ماژول **خزانه‌داری** (`src/Modules/Treasury`، schema `trs`): تعاریف (صندوق، بانک، تنخواه، انواع دریافت/پرداخت)، دریافت، پرداخت،
  انتقال وجه، صورت‌هزینه تنخواه، عملیات چک دریافتنی/پرداختنی، اسناد تضمینی و گزارش‌ها؛ همه روی موتور سند.
  تفصیلی صندوق/بانک/تنخواه فقط از خزانه (`ITreasuryDetailLinks`، `DetailSystemKeys.IsTreasuryManaged`).
  قاعده معین `source` = معین از خود ردیف (مثلاً معین نوع دریافت).
- شماره سیستمی هر نوع فرم از 000001 (`Format.No`). نرخ ارزش افزوده سالانه `base.VatRates`؛ ارزش افزوده **در ردیف** است
  (`LineVat` با `VatRateCache`)، سربرگ = جمع ردیف‌ها.
- اسناد پرداختنی از قبل تعریف می‌شوند (`InstrumentService`): دسته‌چک/دفتر سفته با برگ (سفید/استفاده/باطل) و ضمانت‌نامه بانکی؛
  چک صادره و سند تضمینی پرداختی فقط از آن‌ها.
- فرم‌های ثبت: `FormWithList` (فهرست کنار فرم، با `Editing` تأیید خروج) + `FormToolbar` (جدید، اصلاح، حذف، ذخیره، انصراف،
  مشاهده سند؛ میانبر Ctrl+S/F2/Esc/Alt+N با `Shortcuts`). رکورد موجود در حالت نمایش باز می‌شود (`_editing`/`ReadOnly`).
  منوی «جدید» جدا نداریم. جمع‌ها با `TotalsBar` (به حروف با `PersianWords`).
- صفحه نخست (تب ثابت، `TabService.HomeKey`) با `DashboardService`؛ جستجوی سراسری Ctrl+K (`GlobalSearch`، فهرست فرم‌ها در `AppForms`).
- رابط کاربری تب‌دار: هر فرم یک تب و با جابه‌جایی زنده می‌ماند (`Shared/Tabs`). صفحه‌ها برای رفتن در همان تب `TabService.Go`
  و بعد از حذف `CloseCurrentAndGo` را صدا می‌زنند؛ عنوان تب با `<TabTitle Text="..." />` (به‌جای PageTitle).
- گزارش‌ها: تراز آزمایشی ۴/۶ ستونی، دفتر معین/تفصیلی و مرور حساب‌ها (`ReportService.ReviewAsync`، سطح قابل چرخش)،
  ترازنامه و سود و زیان (`StatementService`، از روی گروه‌های کدینگ)، دفاتر روزنامه و کل (`LegalBookService`، فقط اسناد دائم).
- اکسل: `Shared/Excel` (`ExcelExport`، `ExcelButton` با مجوز `sys.export.excel` و لاگ امنیتی، `ExcelImport` با پیدا کردن سرستون
  بر اساس نام، `ImportTemplates`). ورود سند (`/vouchers/import`، `VoucherService.CheckAsync`) و اشخاص (`PersonService.ImportAsync`).
  چاپ سند: `VoucherPrintService` و `/vouchers/print`.
- افتتاحیه: یکی در سال، روز اول (کد + ایندکس). دریافت/پرداخت `IsOpening` = چک اول دوره بدون سند.
- بستن سال: `ClosingService` (صدور موقت ← برگشت یا قطعی)، معین‌های 3801 و 3701، اسناد با `SourceModule = accounting`.
  ترتیب شماره: `VoucherNumberingService` (دائم گروهی، شماره‌گذاری مجدد؛ تریگر فقط تغییر VoucherNo سند دائم را می‌پذیرد).
- **دیتابیس مرکزی و امنیت** (`src/Modules/Security`، دیتابیس `ErpCentral`، اسکریپت‌های `database/central`): کاربران (رمز فقط هش
  PBKDF2-SHA512 با salt؛ `PasswordHasher`)، نقش‌ها (مجموعه مجوز، برای هر شرکت جدا به کاربر)، کاتالوگ شرکت‌ها، محدوده داده
  (صندوق/بانک/تنخواه/سال مالی + «فقط اسناد خودش»)، لاگ امنیتی، تنظیمات (قفل حساب، خروج خودکار). ورود با کوکی؛ صفحه‌های
  `Components/Pages/Account` بدون اتصال تعاملی (`ExcludeFromInteractiveRouting`).
- نشست: `AppSession` (Host/Infrastructure) همزمان `ICurrentUser`، `ICompanyContext`، `IAccessControl` و `IClientInfo` است؛
  `Backend.Run` نشست اتصال را به scope عملیات کپی می‌کند. رشته اتصال شرکت از کاتالوگ مرکزی می‌آید.
- **مجوزها**: هر ماژول `XxxPermissions` (کلید `module.form.action`) دارد و در DI با `AddSingleton(XxxPermissions.List)` ثبت می‌کند.
  هر متد عمومی سرویس که کاری انجام می‌دهد اول `access.Demand(...)` می‌کند؛ محدوده داده با `access.DemandScope`/`CanUse`/`DemandOwner`.
  جستجو/فهرست‌های پایه‌ای که فرم‌های دیگر لازم دارند آزادند. سرویس‌های داخلی بین ماژول‌ها (`*DetailLinks`، `PostingService`) مجوز نمی‌خواهند.
  رابط کاربری: `AppMenu` (منو + مجوز هر آدرس)، `FormToolbar Permission="trs.payment" AuditEntity="Payment" AuditId="Id"`، `IfAllowed`.
  تست‌ها: `TestAccess.As(new Restricted(...))`. هر کار روی یک فرم «مشاهده» همان فرم را هم می‌خواهد
  (`PermissionCatalog.WithImplied`؛ در ذخیره نقش خودکار اضافه می‌شود).
- **لاگ تغییرات**: `AuditInterceptor` (Erp.Database) روی همه DbContextهای شرکت (`UseCompanyDatabase`) هر تغییر را در `audit.ChangeLog`
  می‌نویسد (داده و لاگ در یک تراکنش)؛ نمایش با `AuditLogService` و `AuditTimeline`. «تاریخچه» فقط برای فرمی که کاربر اجازه
  دیدنش را دارد (`RecordAccess.LoadAsync`: فرم جدیدِ دارای تاریخچه را آنجا اضافه کن). خطای فنی در `logs/erp-*.log` با کد پیگیری (`ErrorCode`).
- فرهنگ برنامه ثابت (Invariant) است؛ به تنظیمات منطقه‌ای ویندوز تکیه نکن. ورود ناموفق به ازای IP محدود است (`LoginThrottle`).
- **`run-test.bat` را هم‌زمان دو بار اجرا نکن** (هر دو روی `ErpCompany_Test` کار می‌کنند و اجرای دوم برنامه را می‌بندد).
- **کالا، خرید و فروش** (ماژول‌های `Inventory` schema `inv`، `Purchases` schema `pur`، `Sales` schema `sls`؛ طرح: `docs/sales-purchase-design.md`):
  گروه کالا معین فروش/برگشت/خرید را تعیین می‌کند (قاعده `source` موتور سند)؛ کالا نوع (کالا/خدمت)، واحد، شناسه مودیان، معاف/مشمول.
  فاکتور خرید داخلی (فقط کالا؛ خرید خدمت = شناسایی هزینه) و فروش با تخفیف و ارزش افزوده ردیفی، مبالغ به ریال گرد (`TradeMath`)؛
  برگشت همیشه با ارجاع به ردیف فاکتور و سهم نسبی (آخرین برگشت باقی مبلغ را می‌گیرد). فاکتور دارای برگشت اصلاح/حذف نمی‌شود.
  فروش: ناخالص به معین فروش، تخفیف به 6301، `TaxStatus` برای مودیان. بهای تمام‌شده تا آمدن انبار ثبت نمی‌شود (ادواری).
  ردیف‌های فاکتور با `Shared/Inputs/TradeLines` (جمع والد با `Changed`)؛ ارزش افزوده ردیف تازه کالای غیرمعاف با `LineVat.DefaultSubject` مشمول است.
- **انبار مرحله ۱** (اسکریپت ۱۸، طرح: `docs/inventory-design.md`): انبارها، رسید و حواله (`StockDocService`؛ اول دوره، رسید خرید،
  رسید برگشت از فروش، حواله فروش، حواله برگشت از خرید، مصرف با عامل و مرکز هزینه)، کاردکس تعدادی و موجودی (`StockReportService`).
  **همیشه اول سند انبار، بعد فاکتور**: هر ردیف فاکتور/برگشت کالا دقیقاً یک ردیف سند انبار را با همان کالا و مقدار فاکتور می‌کند
  (`ReceiptLineId`/`IssueLineId`؛ خرید و فروش با `StockLineRef` فقط‌خواندنی). برگشت انباری فقط از ردیف فاکتورشده.
  موجودی منفی در هیچ تاریخی مجاز نیست (در یک روز رسید قبل از حواله؛ سرویس + تریگر). سند انبار فاکتورشده یا برگشت‌خورده قفل است.
  رسید و حواله سند حسابداری ندارند؛ **محاسبه بهای تمام‌شده ماهانه** (اسکریپت ۱۹، `StockCostingService.RunUpToAsync`): میانگین متحرک
  کالا × انبار، بها در `UnitCost/Amount` و `inv.StockLineCosts` (عنصر بها؛ فعلاً مواد)، مانده ماه `inv.CostBalances`، سند ماه با الگوی `inv_cost`
  (فروش: 7001 گروه ← موجودی؛ مصرف: قاعده `cost`؛ برگشت از فروش برعکس). تغییر سند انبار یا فاکتور خرید با تریگر اجرای ماه را «نیازمند محاسبه دوباره»
  می‌کند؛ ماهی که سندش دائم شده سند انبار تازه نمی‌پذیرد. **هیچ بهایی از فی قبلی یا تقریبی نیست**: اطلاعات ناقص (رسید بدون فاکتور، مبدأ بی‌بها)
  صفر لحاظ و بعد از محاسبه گزارش می‌شود (`CostRunResultDto.Warnings`).
  فاکتور خرید دیررسِ ماه بسته (اسکریپت ۳۶، `inv.CostAdjustments`، `CostAdjustment.Split`): اختلاف در اولین ماه باز روی موجودی مانده و بهای تمام‌شده. منو: فروش، خرید، انبار، تولید، بهای تمام‌شده، مالی.
- **نوع کالا** (اسکریپت ۲۶، `inv.ItemCategories`، اجباری): مواد/نیم‌ساخته/محصول/ضایعات/بازرگانی/مصرفی؛ معین موجودی و مجاز بودن
  خرید/فروش/مصرف/ورود و خروج تولید را تعیین می‌کند (سرویس + تریگر 50320).
- **تولید مرحله ۱** (`src/Modules/Production`، schema `prd`، اسکریپت ۲۷، طرح `docs/production-design.md`): فرمول ساخت (`BomService`) و
  گزارش تولید تک‌مرحله‌ای بدون دستور تولید (`ProductionReportService`)؛ سندهای انبار تولید (رسید ۴، حواله ۱۴) فقط از `IProductionStock`
  با `SourceModule`. جذب، بها و سند تولید = مرحله ۲. زمان و اپراتور فقط روی مراکز تولیدی (`CenterRef.IsProduction`).
  گزارش‌های تحلیلی تولید: `ProductionAnalysisService` (`/production/analysis`، مجوز `prd.analysis.view`، ۱۱ گزارش با سطح دوم).
- **جذب دستمزد و سربار** (اسکریپت ۳۰، طرح `docs/absorption-design.md`، `src/Modules/Costing/.../Absorption`): `LaborRateService`
  (`/costing/labor-rates`) سه نرخ ساعتی هر کارمند تولیدی در ماه (حقوقی، حضور از `Attendance.PresenceHours`، زمان تولید) + نرخ انتخابی ماه؛
  `ServiceBaseService` مبنای تسهیم تاریخ‌دار مراکز خدماتی؛ `AllocationService` (`/costing/allocation`) جدول تسهیم یک‌طرفه بازه
  (`StepDownAllocation`) و `OverheadRates` ماه؛ مبنای جذب مرکز تولیدی = قلم پایه `labor_hour`/`machine_hour`/`output_qty`.
  `IProductionAbsorption` (Costing.Contracts) را `StockCostingService` صدا می‌زند: رسید تولید = مواد حواله‌ها + دستمزد + سربار − ضایعات
  تقریبی؛ سند ۷۶۰۲/۷۶۰۳. Costing داده حقوق، تولید و سند را با ToSqlQuery فقط می‌خواند. تغییر نرخ = ماه «نیازمند محاسبه دوباره».
- **گزارش جدولی مشترک**: `Erp.SharedKernel.Reports` (`ReportTable`/`ReportRow` با `Children` برای سطح دوم) و `Shared/ReportTableView`
  (نمایش، باز/بسته کردن سطح دوم، چاپ، اکسل با ستون «سطح»). گزارش تازه هر ماژول همین را برگرداند؛ گروه‌بندی دوسطحی با `ReportBuilder.TwoLevel`.
  گزارش‌ها: انبار (`InventoryReportService`)، فروش و خرید (`SalesReportService`، `PurchaseReportService`)، تراز مقایسه‌ای و تحلیل سنی (`AccountAnalysisService`).
- **انتقال بین انبارها** (اسکریپت ۲۸، `StockTransferService`): جفت حواله ۱۵ و رسید ۵ با SourceModule `transfer`؛ بهای مقصد = میانگین مبدأ.
  **محدوده داده انبار** نوع ۵ (`ScopeKind.Warehouse`، اسکریپت مرکزی ۰۲). سند: کپی و معکوس (`VoucherService.CopyAsync`).
- **سیستم طراحی** (۱۴۰۵/۱۰/۰۲): رنگ‌ها فقط در `Components/Layout/AppTheme.cs` (روشن و تیره؛ کوکی `erp-theme`) و ظاهر مشترک در
  `wwwroot/css/design.css`؛ در صفحه‌ها رنگ ثابت و `text-align:left` ننویس. `Color.Secondary` = متن کم‌رنگ. برچسب فیلد همیشه بالای کادر است.
  عدد با کلاس `num` (رقم یکان زیر هم؛ سرستون `<MudTh Class="num">`)، کد و تاریخ با `code`. متن راهنمای بالای صفحه با `<PageHelp>`، سند حسابداری فرم
  با `<VoucherChip>`، منو `SideNav` (از `AppMenu`). هر فرم ثبت: `FormToolbar` + `<fieldset class="plain-fieldset view-mode" disabled>` با
  `<MudForm ReadOnly>`؛ دکمه‌های فقط ویرایش با کلاس `edit-only`. هر صفحه یک دکمه پر (`Variant.Filled` + `Color.Primary`).
  ردیف کلیک‌شدنی `RowStyle="cursor:pointer"` خودش با صفحه‌کلید کار می‌کند (اسکریپت `App.razor`).
- **کار ذخیره‌نشده و ترجیح کاربر** (اسکریپت ۳۷، `base.UserStates`، `UserStateService` فقط ردیف‌های خود کاربر، بیرون از لاگ تغییرات):
  هر فرم ثبت تازه `<FormDraft Owner="this" Title=... Fields="@([nameof(_date), ...])" Restored="() => _editing = true" />` بگیرد (همه فیلدهای
  ورودی، نه فهرست‌های مرجع): هر ۵ ثانیه پیش‌نویس، پیشنهاد «ادامه همان فرم» بعد از قطع ارتباط، پاک شدن با ذخیره/انصراف/بستن تب (`FormDrafts`).
  «ذخیره‌نشده» را `erpDirty` در `App.razor` از `FormToolbar` در حال ویرایش می‌فهمد؛ صفحه بدون `FormToolbar` خودش `Tabs.MarkDirty`/`MarkClean` بزند
  (`PayRunEditor`). محتوای بی‌ربط به فرم: `data-no-draft`. فیلتر گزارش با `UserPrefs` می‌ماند (بازه آماده، نه تاریخ ثابت؛ مقدار حتماً شیء JSON)،
  بازه‌ها با `<DateRangePicks>`، سرستون فهرست تازه با `MudTableSortLabel` و `<MudTable SortLabel="مرتب‌سازی">`. راهنمای شرکت تازه: `SetupGuide`.
- **ورود ردیف** (جدول‌های `table.voucher-grid`): صفحه‌کلید در `wwwroot/js/grid.js` (Enter خانه بعد و در آخر ردیف تازه، ↑↓، Insert، Ctrl+Delete، Ctrl+D،
  `=` با دکمه `data-balance`)؛ دکمه «ردیف جدید» هر جدول `data-add-line` بگیرد و هر `<tr>` ردیف `@key="line"` (وگرنه وضعیت `LineVat` روی ردیف دیگر می‌ماند).
  چسباندن از اکسل با `<PasteLines TLine Columns Parse OnAdd>` کنار همان دکمه (`PasteText`، `PasteLookup`؛ خطای ردیف = `FormatException` فارسی).
  انتخاب کالا فقط با `ItemPicker` (کالای تازه = `QuickItem`)؛ در `PersonPicker` با `NewRole="customer|supplier"` شخص تازه (`QuickPerson`) ساخته می‌شود، در فیلتر گزارش نه.
- **پیوست فرم‌ها** (اسکریپت ۳۸، `base.Attachments` با محتوای جدا، `RecordAttachmentService`): دکمه‌اش را `FormToolbar` از `AuditEntity`/`AuditId`
  (یا `AttachEntity`/`AttachId`) می‌سازد. مجوز و قفل هر فرم در `RecordAccess` (Host، برای تاریخچه هم)؛ فرم تازه را آنجا اضافه کن.
  با حذف فرم در همان تراکنش پاک می‌شود (`AuditInterceptor`)؛ سند خودکار پیوست نمی‌گیرد. مدارک شخص جداست.
- **راهنمای F1** (`Shared/Help`، `HelpPanel` کنار صفحه): هر صفحه تازه یک `HelpTopic` بگیرد (متن در `HelpTopics.*.cs` کنار ماژولش؛ صفحه یک رکورد = `.../new`)
  و با عوض شدن قاعده یک فرم، متنش هم عوض شود. متن فقط چیزی بگوید که کد واقعاً انجام می‌دهد.
- **یادآوری‌ها** (`IReminderSource` در `Erp.SharedKernel.Reminders`، هر ماژول در DI؛ `ReminderCenter` و زنگ `ReminderBell`): زنده از داده ساخته می‌شوند و جدول ندارند؛
  متن چیزی که هر روز عوض می‌شود نداشته باشد («دیده‌شده» با متن سنجیده می‌شود)؛ منبع خودش `access.Has` و محدوده داده را رعایت می‌کند و خطا نمی‌دهد.
- **ستون‌ها**: در سربرگ فهرست تازه `<ColumnPicks />` (بعد از `MudSpacer`؛ `js/columns.js`، سرستون یک‌طبقه)؛ `ReportTableView` خودش دارد و در صفحه چندگزارشی `Kind="@_type"` بگیرد.
  چاپ همان صفحه است، اکسل همیشه همه ستون‌ها.
- **نمودار**: `TrendChart` (HTML/CSS، راست به چپ)؛ گزارش ماهانه با `ReportTable.Chart`؛ ماه بی‌گردش با `MonthSeries.Fill` صفر می‌آید. رنگ‌ها فقط `--chart-1/2`.
- **چاپ فرم‌ها** (اسکریپت ۳۹): `FormPrintService` (Host) از سرویس خود فرم یک `PrintDoc` می‌سازد و `/print/{Entity}/{Id}` با قالب مشترک نشان می‌دهد؛
  فرم تازه = یک شاخه در `LoadAsync` و نامش در `Entities` (دکمه چاپ `FormToolbar` خودش می‌آید). سربرگ از `base.CompanyProfile` (`/base/company`،
  `CompanyProfileService`؛ نشان در `base.CompanyLogo`). رسید و حواله بدون مبلغ چاپ می‌شود.
- **جستجوی شماره** در Ctrl+K: `FormSearchService` با شماره دقیق پیدا و با `IRecordAccess` کنترل می‌کند (فرم تازه را اضافه کن). آخرین فرم‌ها: `RecentForms` (از عنوان تب).
- **نقطه سفارش** `inv.Items.MinStock` در برابر جمع موجودی همه انبارها (گزارش `reorder`)؛ کاربر محدود به چند انبار آن را نمی‌بیند.
- **پشتیبان‌گیری** (اسکریپت مرکزی ۰۳، `BackupService`، `BackupWorker`، `/admin/backup`، مجوز `sec.backup.manage`): مرکزی + شرکت‌های فعال با COPY_ONLY و CHECKSUM؛
  خودکار پیش‌فرض خاموش، هفت فایل روز هفته و یک فایل هر ماه. بازگردانی در برنامه نیست.
- **کار هم‌زمان چند کاربر**: «شماره/کد بعدی» همیشه داخل تراکنش و بعد از `uow.LockAsync("no:Entity")` (`sp_getapplock`؛ ترتیب: فرم، سند انبار، آخر سند حسابداری
  `VoucherLocks`)؛ حلقه تلاش دوباره ننویس. بازنویسی بی‌صدا: نسخه رکورد = آخرین ردیفش در `audit.ChangeLog` (`RecordVersions`)؛ فرم تازه پیش از `GetAsync`
  `_version = await Backend.VersionAsync("Entity", id)` بگیرد، به `Backend.Run(..., _version)` ذخیره و حذف بدهد، در `Fields` پیش‌نویس و در `FormToolbar Version` بیاورد.
  تعریف‌هایی که از روی ردیف فهرست باز می‌شوند: `OpenAsync(id)` اول فهرست را تازه می‌کند. کارکرد ماهانه فقط ردیف‌های همان کارمند را می‌سنجد.
- **هشدار با تأیید کاربر**: سرویس `Confirmations.Demand(key, message)` را داخل تراکنش صدا می‌زند؛ `Backend.Run` می‌پرسد و با «بله» همان عملیات را دوباره
  اجرا می‌کند (بیرون از رابط کاربری هشدار بی‌اثر است). نمونه: `FundGuard` (اسکریپت ۴۱، `NegativePolicy` صندوق/بانک/تنخواه: آزاد، هشدار، ممنوع)
  در موتور سند و موقت کردن سند دستی.
- **ورود از اکسل**: صفحه تازه با `ExcelImportView` (Parse هر سطر، Save با commit؛ همه یا هیچ) و نمونه در `ImportTemplates`. کارکنان: `EmployeeImportService` (Host).
- **HTTPS و دسترسی SQL**: `Security:RequireHttps`/`HttpsPort`؛ حساب IIS فقط داده و پشتیبان (`InstallSetup.GrantScript`)، پس در زمان اجرا DDL ننویس؛ ساختار فقط با `--setup`.
- **فهرست و گزارش بلند**: هر `MudTable` فهرست `RowsPerPage="ListPager.PageSize"` و `<PagerContent><ListPager Count=... /></PagerContent>` (تازه‌ترین در صفحه اول)؛
  گزارش بی‌مرتب‌سازی با `PageSlice` + `<PageBar>` و چاپ با `_page.PrintAsync`. فهرست کنار فرم پرتعداد: `FormWithList Find=` (۲۰۰ مورد اول، جستجو در همه).
  سقف تعداد هیچ فهرستی بی‌پیام نباشد.
- **چرخه فروش** (اسکریپت ۴۲): تسویه فاکتور در `trs.InvoiceSettlements` (`SettlementService`، صفحه `/treasury/settlements`، جزء `SettlementBox` در فرم دریافت/پرداخت)
  سند ندارد؛ فقط دریافتی که معین نوعش با معین فاکتور یکی است. فروش، خرید و هزینه با `IInvoiceSettlements` (`Erp.Treasury.Contracts`: `Fit` بعد از ذخیره،
  `Remove` در حذف) تسویه اضافی را آزاد می‌کنند؛ زیرسیستم فاکتوری تازه همین را صدا بزند و به ویوی `trs.vInvoices` اضافه شود. تسویه `null` در درخواست = دست نزن.
  سقف اعتبار (`CustomerTermsService`، ویوی `sls.vCustomerExposure`) در ثبت فاکتور با `Confirmations`؛ فی پیشنهادی: پیش‌فاکتور، لیست مشتری، لیست پیش‌فرض، قیمت کالا.
  پیش‌فاکتور (`QuoteService`) سند و اثر انباری ندارد. فرمی که با پارامتر آدرس پر می‌شود (`?quote=`، `?invoice=`) با `_loadedFor` فقط یک بار بخواند (تب عوض شدن دوباره صدا می‌زند).
- **انبارگردانی** (اسکریپت ۴۳، `StockCountService`، `/inventory/counts`): تا سه شمارش (`StockCountLine.FinalOf`)؛ تا «بستن» اثری ندارد، بستن اختلاف را با
  رسید اضافی ۶ و حواله کسری ۱۶ (SourceModule `count`، هر سند تا ۵۰۰ ردیف) می‌زند و «باز کردن دوباره» همان‌ها را حذف می‌کند. سند انبارِ کالای شمرده‌شده تا تاریخ شمارش قفل است
  (`EnsureNotCountedAsync` + تریگر 50346). بها در محاسبه ماه: میانگین همان انبار (اضافی بی‌میانگین: فی واردشده)، در برابر معین 6407.
- **دارایی ثابت** (ماژول `Assets`، schema `ast`، اسکریپت ۴۴، `/assets`): نوع دارایی (`AssetGroup`، `/assets/types`: معین‌ها، عامل و معین هزینه اختیاری، روش/عمر/نرخ پیشنهادی)، دارایی (پلاک) و رویدادهایش `AssetDocs`
  (تحصیل، مخارج، جابه‌جایی، فروش، کنارگذاری) با سند `ast_acquire`/`ast_out`. استهلاک ماهانه `DepreciationService` (سند `ast_depr`)، قاعده فقط در `DepreciationCalculator`:
  از ماه بعد از بهره‌برداری (روز اول ماه: همان ماه)، ماه خروج حساب نمی‌شود، ماه‌های عقب‌افتاده یا دوره بسته در اولین ماه باز؛ فقط آخرین محاسبه حذف یا تکرار می‌شود.
  روش «زیر حد نصاب» (اسکریپت ۴۵): همه بها در همان ماه بهره‌برداری؛ حد سال در `ast.SmallAssetLimits` (درصدی از نصاب معاملات کوچک؛ صفحه «تنظیمات سالانه» `/base/year-settings` کنار نرخ ارزش افزوده)، کارت دارایی پیشنهادش می‌دهد و
  انتخابش برای بهای بالاتر با `Confirmations` پرسیده می‌شود. پیشنهاد نوع فقط برای دارایی تازه است و همیشه قابل تغییر.
  **خرید از راه انبار** (اسکریپت ۴۶): کالای نوع ۷ «دارایی ثابت» (`Item.AssetTypeId`، معینش از نوع دارایی) فقط با رسید خرید و عدد صحیح؛ فاکتور خرید با `IAssetCards`
  (`Erp.Assets.Contracts`) برای هر عدد کارت با وضعیت `InStock` می‌سازد (کلید: ردیف رسید + `UnitNo`)، برگشت از خرید رویداد ۶ می‌زند. تحویل (`AssetDeliveryService`) حواله ۱۷ را با
  `IAssetStock` می‌زند و استهلاک از همان تاریخ است؛ بها و نوع این کارت فقط از فاکتور عوض می‌شود. این ردیف‌ها در سند بهای تمام‌شده ماه و انبارگردانی نمی‌آیند.
  معین‌های دارایی تفصیلی ندارند و ریزشان همین جدول‌هاست (گزارش «کنترل با دفتر»). خرید و فروش نسیه در فاکتورهای باز خزانه می‌آید (`InvoiceKind` ۴ و ۵).
- **چارت سازمانی** (اسکریپت ۴۷، طرح و مسیر فرایندساز: `docs/org-chart-design.md`، `/hr/org`): واحد (`OrgUnit`) و پست (`Position`) با «وضعیت تاریخ‌دار» (`OrgUnitState`/`PositionState`؛
  «اصلاح» = `Correct`، «تغییر از یک تاریخ» = `ChangeFrom` تا چارت گذشته بماند). همه قاعده‌های بین‌رکوردی در `OrgChart`/`OrgDay` (حلقه، دو رئیس، ظرفیت، یک انتصاب اصلی در روز)؛
  سرویس کل چارت را زیر قفل `hr:org` می‌خواند و بعد از تغییر `EnsureStructure`/`EnsureAssignments` می‌زند. پست بالاتر خودکار است (رئیس واحد، بعد رئیس واحد بالاتر) و `ParentPositionId` فقط استثناست.
  `OrgDay.ApprovalPath` تنها قاعده «چه کسی تأیید می‌کند» است (شاغل، سرپرست، جانشین، وگرنه پله بعد؛ نه خود درخواست‌دهنده) و فرایندساز باید همین را به کار ببرد.
  انتصاب پرونده و حقوق را عوض نمی‌کند (گزارش `mismatch`). انتخاب کارمند با `EmployeePicker`؛ کاربر برنامه ← کارمند: `Employee.UserId` (`/hr/org/users`).
- **فرم‌ساز** (ماژول `Forms`، schema `frm`، اسکریپت ۴۸، طرح `docs/custom-forms-design.md`): فرم‌هایی که خود شرکت می‌سازد (`/forms`، ویزارد `/forms/{id}/design`، اجرا `/f/{code}`).
  طرح = `FormDefinition` (JSON)، نسخه منتشرشده تغییرناپذیر و رکورد با نسخه خودش باز می‌شود؛ مقدارها ردیفی در `frm.RecordValues`. همه محاسبه و کنترل در `FormEngine` (صفحه و سرویس هر دو).
  نوع فیلد تازه: `FieldType` (شماره عوض نشود)، `FieldTypeInfo`، `FieldInput`، `FormEngine.Copy`، `FormRecordList.Show`. مجوز هر فرم `FormPermission.Of(code, action)` = `ff.<code>.<action>` در کاتالوگ ثابت نیست.
  تاریخچه، پیوست و چاپ با موجودیت `FormRecord`. موتور فرمول مشترک: `Erp.SharedKernel.Formulas.Formula`. ستونی که نباید در لاگ تغییرات بیاید: `HasAnnotation(AuditInterceptor.NoAudit, true)`.
- **فرایندساز، کارتابل و کارهای خودکار** (اسکریپت ۴۹، schema `wf`، همان ماژول `Forms`، طرح `docs/process-design.md`؛ `/tasks`، `/processes`، `/processes/monitor`، `/forms/queries`، `/forms/connections`):
  `ProcessEngine` (بدون دیتابیس) مرحله‌ها را می‌برد و `ProcessRuntime` می‌خواند و می‌نویسد؛ کار خودکار دکمه، فیلد و مرحله = `ActionStep` با `ActionRunner`. SQL طراح فقط با `IQueryRunner` (کاربر بسته `erp_query`).
  مجوز آنچه طرح می‌کند هنگام انتشار از طراح خواسته می‌شود (`ActionRunner.DemandAsync`). فرم خود برنامه در فرایند: `BuiltInSubject`؛ قفل و شروع خودکارش از `AuditInterceptor` ← `IChangeGuard`،
  کار بعدی‌اش با `IProcessGate`. کاری که باید درست پیش از پایان تراکنش مشترک انجام شود: `CompanyConnection.BeforeCommit`. مقدار آبشاری (CascadingValue) به داخل `MudDialog` نمی‌رسد.
- **گزارش‌ساز** (اسکریپت ۵۱، `frm.Reports`، همان ماژول `Forms`، طرح `docs/report-builder-design.md`؛ `/report-builder`، اجرا `/r/{code}`): منبع آماده با ویزارد (`ReportDatasets`، فرم‌های شرکت هم)،
  متن SELECT، یا روال schema `rep`؛ همه با کاربر `erp_query` (`IQueryRunner.RunReportAsync`، روال در تراکنش برگشتی) و یک سازنده جدول (`ReportComposer`). مجوز دیدن هر گزارش `rr.<code>.view`
  (`FormPermission.OfReport`)؛ مجوز داده را سازنده لازم دارد نه بیننده، و محدوده داده اعمال نمی‌شود. گزارش جدولی با جمع آماده: `ReportTable.Totals`.
- **تقویم کاری** (اسکریپت ۵۰، `/base/calendar`، طرح `docs/work-calendar-design.md`): `IWorkCalendar`/`WorkCalendar`؛ سالی که تعریف نشده تعطیلی ندارد. مهلت و انتظار فرایند و فرمول‌های `WORKDAYS`/`ADDWORKDAYS`
  با آن حساب می‌شود؛ هر جا طرح فرم خوانده و محاسبه می‌شود `.With(await calendar.GetAsync(ct))`. مدت «روز کاری» تازه در هر ماژول هم از همین.
- **سفارش فروش و خرید، رزرو و واحد فرعی** (اسکریپت ۵۲، طرح `docs/orders-design.md`): `sls.Orders` (`/sales/orders`)، `pur.Requests` ← `pur.Inquiries` ← `pur.Orders` (`/purchases/requests|inquiries|orders|suggestions`)؛
  بی سند حسابداری. مانده هر ردیف از ویوها (`SalesOrderLineRef`/`PurchaseOrderLineRef` در `Erp.Inventory.Contracts`): کالا با ردیف حواله/رسید (`OrderLineId` در `StockLineRequest`)، خدمت با ردیف فاکتور فروش.
  ردیف سفارش با شناسه سر جا به‌روز می‌شود (`TradeOrder.SetLines`). رزرو = مانده سفارش‌های باز با `Reserve` (عدد ذخیره نمی‌شود)؛ خروج بیش از «قابل فروش» مجوز `inv.reserve.override` و تأیید می‌خواهد.
  مقدار همه فرم‌ها به واحد اصلی است و `Pack` فقط نوشته کاربر (`IItemPacks.DemandAsync` در هر سرویس تازه؛ در صفحه `<QtyCell>`)؛ واحدها در `/inventory/units`. قفل فرایند: `IProcessGate` با `SalesOrder`، `PurchaseRequest`، `PurchaseInquiry`، `PurchaseOrder`.
  `PersonPicker` نام را خودش از شناسه می‌خواند.
- **ارز، خرید خارجی و تسعیر** (اسکریپت ۵۳، طرح `docs/currency-design.md`): نرخ روز `base.CurrencyRates` (`/base/currencies`) فقط پیشنهاد است. صندوق و حساب ارزی: ارز روی تفصیلی (`DetailAccount.CurrencyId`)
  و هر ردیف سندش باید همان ارز را داشته باشد (دامنه + تریگر 50530)؛ ردیف‌های الگو `cash_fx`/`bank_fx`، ارز ردیف سند خودکار با `PostingLine.Currency`. مانده ارزی از ردیف‌های ارزی همه سال‌ها (`CurrencyLines`).
  دریافت/پرداخت با `PartyInCurrency` بدهی ارزی طرف را می‌بندد و تسویه فاکتور ندارد. پرونده خرید خارجی `pur.ImportFiles` (`ImportFileService`، `/purchases/imports`): فاکتور ارزی، هزینه‌ها با مبنای تقسیم (`LandedCost`) و
  «ورود به انبار» که یک فاکتور خرید با `ImportFileId` می‌سازد (فقط از پرونده عوض می‌شود). تسعیر `RevaluationService` با ردیف ارزی صفر، ماژول `currency`، معین‌ها با `Account.FxRevaluation`.
  در صفحه‌ها: `CurrencyData` + `CurrencySelect`، `TradeLines Decimals/NoVat`، `TotalsBar Currency`، تبدیل فقط با `CurrencyMath.Rials`. قفل فرایند: `IProcessGate` با `ImportFile`.
- **سری ساخت و انقضا** (اسکریپت ۵۴، طرح `docs/lots-design.md`، `/inventory/lots`): `Item.LotTracking`؛ سری‌های هر ردیف سند انبار در `inv.StockLineLots` (ردیف و فاکتور یکی می‌ماند، بها به سری ربط ندارد). همه قاعده‌ها در `StockLots`:
  ورود با `LotInput` (شماره و تاریخ، سری تازه خودکار)، خروج بی‌انتخاب = نزدیک‌ترین انقضا، مانده هیچ سری منفی نمی‌شود (تریگر 50542). سند انباری که ماژول دیگری برای کالای سری‌دار می‌سازد باید در ورود `Lots` بدهد.
  گردش از ویوی `inv.vLotMoves` (`LotMoveRef`؛ `AsNoTracking` آن کل پرس‌وجو را بی‌ردیابی می‌کند). در صفحه‌ها `LotRows` + `LotModel`، گزینه‌ها با `LotService.OptionsAsync`؛ ردیابی و فراخوان `TraceAsync`. وضعیت قرنطینه/مسدود و مجوز `inv.lot.expired`.
- **دستور تولید و برنامه‌ریزی مواد** (اسکریپت ۵۵، طرح `docs/work-orders-design.md`، `/production/orders|plan|load`): `WorkOrder` اختیاری و بی سند است؛ تولیدشده، مانده و مواد لازم از ویوهای `prd.vWorkOrderProgress`/`vWorkOrderNeeds`
  (فرمول امروز) حساب می‌شود، نه ذخیره. گزارش تولید فقط از دستور آزادشده با همان محصول (تریگر 50550). MRP در `MaterialPlanner` (بدون دیتابیس) و `PlanningService`؛ مدت تأمین، کمترین مقدار و مضرب روی `Item` (`SetPlanning`).
  دستور باز در «در راه» و `inv.vItemSupply.Demand` هم هست. مدت‌ها روز کاری. قفل فرایند: `IProcessGate` با `WorkOrder`.
- **بودجه** (اسکریپت ۵۶، طرح `docs/budget-design.md`، `/budgets`، حسابداری `Budgets/`): چند پیش‌نویس و یک مصوب در سال؛ کلید ردیف = حساب (کل/معین)، مرکز، عامل (خالی = همه) و M1..M12. هر گردش فقط به دقیق‌ترین ردیف
  می‌رسد (`BudgetMath.Match`: مرکز، عامل، معین، کل). رقم مصوب فقط با `BudgetChange` (متمم، جابه‌جایی) عوض می‌شود (تریگر 50560). عملکرد از `fin.vBudgetMoves`؛ جای ردیف در سود و زیان `BudgetSide` (رقم همیشه مثبت، کاهنده‌ها جدا).
  کنترل هنگام ثبت: `BudgetGuard` در `PostingService` و موقت کردن سند دستی (سند محاسبه‌ای تازه را به `IsCalculated` اضافه کن)؛ «ممنوع» فقط با `acc.budget.override`. قفل فرایند: `Budget`، `BudgetChange`.
- **پیش‌بینی نقدینگی** (اسکریپت ۵۷، طرح `docs/cash-forecast-design.md`، `/treasury/forecast`، خزانه `Forecast/`): ذخیره نمی‌شود؛ `CashForecastSource` چک، فاکتور، سفارش فاکتورنشده (`trs.vForecastOrders`)، بدهی ارزی، حقوق
  (`trs.vForecastPayroll`) و دریافت و پرداخت ثابت (`CashPlan`) را جمع می‌کند و تاریخ‌ها فقط در `ForecastRules` است. تاریخ دستی هر قلم `CashDate`؛ پول تسویه‌نشده از قدیمی‌ترین فاکتور کم می‌شود. سند پولی تازه = یک `ForecastKind`.
- `MudTable` با انتخاب چندتایی: `Items` را هر بار تازه نساز و در `SelectedItemsChanged` همان مجموعه را نگه دار، وگرنه صفحه بی‌پایان نقاشی می‌شود و مرورگر قفل می‌کند.
- موجودیت ذخیره‌نشده با هیچ‌چیز برابر نیست، حتی خودش (`Entity.Equals`)؛ `List.Remove` رویش کار نمی‌کند، `RemoveAll(x => ReferenceEquals(...))`.
- پارامتر آدرس (`SupplyParameterFromQuery`) از نوع short و byte پشتیبانی نمی‌شود و صفحه بی‌صدا باز نمی‌شود؛ int یا string بگذار.
- **دوره قفل** برای سند انبار هم هست (اسکریپت ۴۰، `StockDocService.EnsurePeriodOpenAsync`؛ تریگر 50345). نوشتن بها آزاد است.
- **تحلیل سنی** از سال‌های وصل‌شده با «بستن سال» می‌گذرد (`AgingLinesAsync`).
- صفحه نخست شخصی: `HomeLayout` (ترجیح `/home/layout`) و `HomeSettings`؛ شاخص یا بخش تازه را در `Parts` بیاور.
- پارامتر string کامپوننت را همیشه با `@` بده (`Value="@_date"`)؛ بدون `@` خود متن «_date» فرستاده می‌شود.
- **بسته نصب** (`installer/`، راهنما `installer/README.md`): `build.ps1` (publish + Inno Setup 6) ← `ErpSetup-x.exe`؛ IIS، SQL نمونه ERP،
  `Erp.Api.exe --setup` (`InstallSetup`: دیتابیس‌ها، admin، `--grant` هویت IIS، حافظه SQL). کلیدهای ورود در `App_Data\keys`.
  فایل‌های Persian `.ps1`/`.iss` با UTF-8 BOM ذخیره شوند (PowerShell 5.1).
- مخزن: گیت‌هاب خصوصی `alirezaghadyani975-ai/erp`؛ push فقط با دستور ساده `git push` از همین پوشه. وضعیت روز و قدم بعدی: `docs/HANDOFF.md`.
- بعدی: اتصال مستقیم سامانه مودیان (کلید، شماره مالیاتی، صف ارسال)،
  گزارش‌های فروش و خرید، سقف مبلغ و گردش تأیید.

## قواعد مهم
1. **ساختار دیتابیس فقط با اسکریپت‌های `database/migrations`** (نه EF Migrations). اسکریپت اجراشده را
   هرگز ویرایش نکن؛ تغییر جدید = فایل جدید با شماره بعدی (`58_...sql`؛ دیتابیس مرکزی: `database/central/04_...sql`).
   EF فقط به جدول‌ها نگاشت می‌شود.
2. جدول‌های دارای تریگر باید در EF با `HasTrigger` معرفی شوند.
3. قواعد کسب‌وکار در Domain (C#) و پشتیبانش در تریگر/constraint دیتابیس. خطای دامنه = `DomainException` با پیام فارسی.
4. تاریخ‌ها در دیتابیس میلادی (DATE)؛ API ورودی/خروجی شمسی `1405/07/21` (`PersianDate`).
5. همه متن‌های ورودی و عبارت‌های جستجو از `PersianText.Normalize` بگذرند (ي/ك عربی، ارقام فارسی).
6. سند با کد حساب و کد تفصیلی ثبت می‌شود؛ کد تفصیلی رشته هم‌طول است و در کل سیستم یکتاست (`600001`).
   هر شخص یک تفصیلی مشترک (گروه با مالک persons) و در صورت نقش کارمند یک تفصیلی کارکنان (payroll) دارد؛
   تفصیلی اشخاص فقط از PersonService ساخته می‌شود. شناسه‌ها (کد ملی، شبا، ...) فقط با `IranianIds` کنترل شوند.
7. Modular Monolith: ماژول جدید = `src/Modules/<Name>/` با Domain/Application/Infrastructure و schema جدا.
   ماژول‌ها به Domain/Application هم ارجاع نمی‌دهند؛ فقط به پروژه Contracts (مثل `Erp.BaseData.Contracts`).
   اطلاعاتی که قابل گزارش‌گیری است (شهر، بانک، گروه، ...) متن آزاد نیست؛ جدول پایه است.
8. رابط کاربری: صفحه‌ها در `src/Host/Erp.Api/Components`؛ سرویس‌ها را فقط از طریق `Backend.Run` صدا بزن
   (scope جدا برای هر عملیات). متن‌ها فارسی، اعداد با `Format.Amount`، کدها با کلاس `code`.
9. قبل از تحویل: `dotnet build` و `dotnet test` (تست‌های SQL با متغیر `ERP_TEST_SQL`؛ `tools\run-test.bat` تنظیمش می‌کند) و در صورت تغییر دیتابیس `database/tests/04_smoke_test.sql`.

## محیط
- Windows، .NET 10، SQL Server 2025 نمونه `.\ERP` (سپیدار روی نمونه `SEPIDAR` است؛ به آن دست نزن).
- دیتابیس توسعه: `ErpCompany_Default` (برنامه در Development خودش می‌سازد/به‌روز می‌کند) و دیتابیس مرکزی `ErpCentral`.
- ورود: کاربر `admin` (رمز اولیه `admin`، در اولین ورود عوض می‌شود). `run-test.bat` با `ERP_USER`/`ERP_PASS` به API وارد می‌شود.
- اجرا: `dotnet run --project src/Host/Erp.Api` ← رابط کاربری `http://localhost:5227/` و API در `/scalar`
- تست کامل: `tools\run-test.bat` (نتیجه در `tools\test-log.txt`).
- `tools\run-test.bat nobuild` فقط برنامه و smoke test را اجرا می‌کند. `tools\reset-vouchers.bat` از دیتابیس توسعه بکاپ (`D:\Backup\ERP`) می‌گیرد و همه سندها را پاک می‌کند.
- sqlcmd همیشه با `-I` (QUOTED_IDENTIFIER).
- درایو C کم‌جاست؛ چیزی روی C ذخیره نکن.
