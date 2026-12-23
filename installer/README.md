# بسته نصب Erp (پایلوت)

خروجی: `installer\out\ErpSetup-<نسخه>.exe`، یک نصب‌کننده گرافیکی که روی ویندوز ۱۰/۱۱ یا Windows Server (۶۴ بیتی) و با دسترسی Administrator اجرا می‌شود.

## ساخت

1. Inno Setup 6 را روی دستگاه توسعه نصب کنید (https://jrsoftware.org/isdl.php).
2. اگر سرور مقصد اینترنت ندارد یا SQL Server روی آن نیست، این دو فایل را در `installer\redist` بگذارید (در گیت نمی‌روند):
   - `SQLEXPR_x64_ENU.exe`: نصب‌کننده آفلاین SQL Server Express. نصب‌کننده اینترنتی مایکروسافت (`SQL20xx-SSEI-Expr.exe`)
     با گزینه Download Media و نوع Express Core همین فایل را می‌دهد.
   - `dotnet-hosting-10.x.x-win.exe`: ASP.NET Core 10 Hosting Bundle (از dotnet.microsoft.com، بخش ASP.NET Core Runtime، Hosting Bundle).
3. اجرا:
   ```
   powershell -ExecutionPolicy Bypass -File installer\build.ps1 -Version 1.0.0
   ```
   برنامه با `dotnet publish` (Release، win-x64) در `out\app` منتشر و با ISCC کامپایل می‌شود.

## آنچه Setup.exe انجام می‌دهد

صفحه‌های نصب: پوشه (پیش‌فرض `C:\Program Files\Erp`)، نام دیتابیس شرکت (پیش‌فرض `ErpCompany_Main`) و پورت سایت (پیش‌فرض 80)، رمز اولیه `admin`
(دست‌کم ۶ نویسه؛ در اولین ورود عوض می‌شود). بعد `setup\Install-Erp.ps1` به ترتیب:

1. **SQL Server با نمونه ERP**: اگر نیست، Express با نمونه `ERP`، احراز هویت ویندوز، مدیر = Administrators، TCP روشن و collation `Persian_100_CI_AI`.
2. **IIS** با WebSocket (Blazor بدون آن کار نمی‌کند) و **Hosting Bundle** (اگر ASP.NET Core Module نصب نیست).
3. `appsettings.Production.json` (فقط نصب تازه): رشته اتصال `ErpCentral` و دیتابیس شرکت روی `.\ERP` و پوشه کلیدهای ورود `App_Data\keys`
   (با ری‌استارت سرور، کاربران از سیستم بیرون نمی‌افتند).
4. Application Pool «Erp» (بدون Managed Code، همیشه روشن، بدون idle timeout) و سایت «Erp».
5. `Erp.Api.exe --setup`: ساخت دیتابیس مرکزی و دیتابیس شرکت با همه اسکریپت‌ها (داده خام استاندارد: کدینگ ۲۷۸ حساب، گروه‌ها و تفصیلی‌های
   پایه، تقویم، جدول‌های پایه، بانک‌ها، اقلام و پارامترهای حقوق، گروه‌های کالا و یک انبار؛ بدون شخص، سال مالی یا سند)، کاربر `admin`،
   دسترسی `IIS APPPOOL\Erp` (فقط داده و پشتیبان‌گیری، نه ساختار) و حافظه SQL Server (حداکثر = کمترِ ۶۰٪ رم و رم منهای ۳ گیگ).
6. دسترسی نوشتن Application Pool روی `logs` و `App_Data`، قاعده فایروال پورت، روشن کردن سایت.

گزارش نصب در `install-log.txt` کنار برنامه و خطاهای برنامه در `logs\erp-*.log`.

## به‌روزرسانی

همان Setup.exe نسخه تازه را روی همان پوشه اجرا کنید: صفحه‌های دیتابیس و رمز رد می‌شوند، تنظیمات، `logs` و `App_Data` دست نمی‌خورند،
Application Pool پیش از کپی متوقف می‌شود و `--setup` فقط اسکریپت‌های تازه را روی دیتابیس‌ها اجرا می‌کند. **پیش از به‌روزرسانی از
دیتابیس‌ها پشتیبان بگیرید.**

حساب برنامه اجازه تغییر ساختار ندارد؛ برای شرکت تازه هم اول آن را در «مدیریت سیستم» ← «شرکت‌ها» ثبت کنید و بعد روی سرور با کاربر مدیر، در پوشه برنامه
`Erp.Api.exe --setup --grant "IIS APPPOOL\Erp"` را اجرا کنید (با `ASPNETCORE_ENVIRONMENT=Production`): دیتابیس همه شرکت‌ها ساخته یا به‌روز می‌شود.

## اگر نصب نیمه‌کاره ماند

علت در `install-log.txt` است. بعد از رفع آن همان Setup.exe را دوباره اجرا کنید: چون نصب تا آخر نرفته، نام دیتابیس و رمز دوباره پرسیده می‌شود و تا وقتی
کسی وارد برنامه نشده همان رمز تازه برای `admin` می‌نشیند. (از نسخه بعد از 1.0.0)

## بعد از نصب

- `http://<نام سرور>:<پورت>/` با `admin` و رمز اولیه؛ سال مالی، اشخاص و کاربران را از خود برنامه تعریف کنید.
- پشتیبان‌گیری روزانه: «مدیریت سیستم» ← «پشتیبان‌گیری» را روشن کنید و پوشه‌ای روی دیسک دیگر بدهید (سرویس SQL Server باید اجازه نوشتن در آن داشته باشد؛ پیش‌فرض خاموش است).
- «اطلاعات پایه» ← «مشخصات شرکت» را برای سربرگ فاکتور و فرم‌های چاپی پر کنید.
- Express سقف حجم هر دیتابیس و سقف پردازنده و حافظه دارد؛ برای اجرای اصلی Standard را جایگزین کنید (نام نمونه `ERP` بماند).
- **HTTPS**: نصب‌کننده سایت را روی پورت 443 با گواهی خودامضا هم بالا می‌آورد (`-HttpsPort 0` = بدون آن). `erp-certificate.cer` کنار برنامه را روی
  رایانه کاربران در «Trusted Root Certification Authorities» نصب کنید، یا گواهی خود شرکت را در IIS روی همان binding بگذارید. بعد از اطمینان، در
  `appsettings.Production.json` مقدار `Security:RequireHttps` را `true` کنید تا همه به آدرس امن بروند و کوکی ورود فقط روی HTTPS فرستاده شود.

## اجرای دستی بدون Setup.exe

```
powershell -ExecutionPolicy Bypass -File "C:\Program Files\Erp\setup\Install-Erp.ps1" -AppDir "C:\Program Files\Erp" -RedistDir D:\redist -Port 80 -CompanyDb ErpCompany_Main
```
(بدون `-PasswordFile` رمز اولیه `admin` همان `admin` است.)
