<#
  ساخت ErpSetup-<نسخه>.exe:
    1) dotnet publish برنامه (Release، win-x64، وابسته به ASP.NET Core Runtime که Hosting Bundle نصب می‌کند) در out\app
    2) کامپایل setup.iss با Inno Setup 6 (ISCC.exe) ← out\ErpSetup-<نسخه>.exe
  فایل‌های redist (اختیاری؛ اگر باشند داخل Setup.exe می‌روند و روی سرور بی‌اینترنت هم نصب می‌شود):
    redist\SQLEXPR_x64_ENU.exe        نصب‌کننده آفلاین SQL Server Express
    redist\dotnet-hosting-10.*-win.exe ASP.NET Core 10 Hosting Bundle
  اجرا: powershell -ExecutionPolicy Bypass -File installer\build.ps1 [-Version 1.0.1] [-Iscc <مسیر ISCC.exe>]
  روی دستگاه توسعه Inno Setup در D:\Tools\InnoSetup6 نصب است.
#>
param([string] $Version = "1.0.0", [string] $Iscc = "")

$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$root = Split-Path $here -Parent
$out = Join-Path $here "out"
$app = Join-Path $out "app"

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
Write-Host "انتشار برنامه در $app ..."
& dotnet publish (Join-Path $root "src\Host\Erp.Api\Erp.Api.csproj") -c Release -r win-x64 --self-contained false `
    -p:Version=$Version -o $app
if ($LASTEXITCODE -ne 0) { throw "dotnet publish ناموفق بود." }
# تنظیمات توسعه در بسته نمی‌رود؛ تنظیمات سرور را نصب‌کننده می‌نویسد
Remove-Item (Join-Path $app "appsettings.Development.json") -ErrorAction SilentlyContinue

$redist = Join-Path $here "redist"
foreach ($pattern in "SQLEXPR*.exe", "dotnet-hosting-*.exe") {
    if (-not (Get-ChildItem $redist -Filter $pattern -ErrorAction SilentlyContinue)) {
        Write-Warning "redist\$pattern نیست: Setup.exe روی سروری که آن را ندارد نصب را با پیام خطا متوقف می‌کند."
    }
}

$iscc = @($Iscc, "D:\Tools\InnoSetup6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
          "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 نصب نیست (https://jrsoftware.org/isdl.php). خروجی منتشرشده در $app آماده است." }
& $iscc "/DAppVersion=$Version" (Join-Path $here "setup.iss")
if ($LASTEXITCODE -ne 0) { throw "کامپایل Inno Setup ناموفق بود." }
Write-Host "آماده: $(Join-Path $out "ErpSetup-$Version.exe")"
