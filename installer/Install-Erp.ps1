<#
  نصب یا به‌روزرسانی Erp روی IIS (Setup.exe آن را با دسترسی Administrator اجرا می‌کند؛ دستی هم قابل اجراست).

  1) SQL Server با نمونه ERP: اگر نیست، از redist\SQLEXPR*.exe نصب می‌شود (Express، احراز هویت ویندوز، مدیر = Administrators).
  2) IIS با WebSocket (برای Blazor) و ASP.NET Core Hosting Bundle (redist\dotnet-hosting-*.exe).
  3) appsettings.Production.json (فقط نصب تازه): رشته اتصال دیتابیس مرکزی و شرکت، پوشه کلیدهای ورود.
  4) Application Pool «Erp» (بدون Managed Code) و سایت «Erp» روی پورت داده‌شده، و HTTPS با گواهی خودامضا روی HttpsPort (0 = بدون HTTPS).
  5) Erp.Api.exe --setup: ساخت یا به‌روزرسانی دیتابیس‌ها، کاربر admin، دسترسی IIS APPPOOL\Erp، حافظه SQL Server.
  6) دسترسی پوشه‌های logs و App_Data و قاعده فایروال.
  گزارش کامل در install-log.txt کنار برنامه.
#>
param(
    [Parameter(Mandatory)] [string] $AppDir,
    [string] $RedistDir = "",
    [int] $Port = 80,
    [int] $HttpsPort = 443,
    [switch] $RequireHttps,
    [string] $CompanyDb = "ErpCompany_Main",
    [string] $PasswordFile = "",
    [switch] $Upgrade
)

$ErrorActionPreference = "Stop"
$Instance = "ERP"
$Sql = ".\$Instance"
$Log = Join-Path $AppDir "install-log.txt"
function Write-Log([string] $text) {
    $line = "[{0:yyyy-MM-dd HH:mm:ss}] {1}" -f (Get-Date), $text
    Add-Content -Path $Log -Value $line -Encoding UTF8
    Write-Host $line
}
function Fail([string] $text) { Write-Log "خطا: $text"; exit 1 }
# هر خطای پیش‌بینی‌نشده هم با علتش در گزارش می‌آید
trap { Write-Log "خطا: $($_.Exception.Message) (سطر $($_.InvocationInfo.ScriptLineNumber))"; exit 1 }
# برنامه خارجی: در PowerShell 5.1 متن خطای برنامه (stderr) با ErrorActionPreference = Stop خود اسکریپت را قطع می‌کند
function Invoke-Native([scriptblock] $command) {
    $ErrorActionPreference = "Continue"
    & $command 2>&1 | ForEach-Object { "$_" }
}
# نصبی که یک بار تا آخر رفته (سطر آدرس برنامه فقط در پایان موفق نوشته می‌شود)
$installed = (Test-Path $Log) -and [bool](Select-String -Path $Log -SimpleMatch "http://localhost:" -Quiet)

Write-Log "----- شروع $(if ($Upgrade) { 'به‌روزرسانی' } else { 'نصب' }) در $AppDir -----"

# ---------- 1) SQL Server نمونه ERP ----------
$instances = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL" -ErrorAction SilentlyContinue)
if (-not ($instances -and $instances.PSObject.Properties.Name -contains $Instance)) {
    $sqlSetup = if ($RedistDir) { Get-ChildItem $RedistDir -Filter "SQLEXPR*.exe" -ErrorAction SilentlyContinue | Select-Object -First 1 }
    if (-not $sqlSetup) { Fail "SQL Server با نمونه ERP نصب نیست و فایل نصب SQL Server Express (SQLEXPR_x64_ENU.exe) در پوشه redist نیست." }
    Write-Log "نصب SQL Server Express با نمونه $Instance (چند دقیقه طول می‌کشد) ..."
    $sqlArgs = "/Q /IACCEPTSQLSERVERLICENSETERMS /ACTION=Install /FEATURES=SQLEngine /INSTANCENAME=$Instance " +
               "/SQLSYSADMINACCOUNTS=`"BUILTIN\Administrators`" /TCPENABLED=1 /UPDATEENABLED=0 /SQLCOLLATION=Persian_100_CI_AI"
    $p = Start-Process -FilePath $sqlSetup.FullName -ArgumentList $sqlArgs -Wait -PassThru
    if ($p.ExitCode -ne 0 -and $p.ExitCode -ne 3010) { Fail "نصب SQL Server با کد $($p.ExitCode) تمام شد (گزارش: %ProgramFiles%\Microsoft SQL Server\*\Setup Bootstrap\Log)." }
    Write-Log "SQL Server نصب شد."
} else { Write-Log "SQL Server با نمونه $Instance از قبل نصب است." }
Start-Service "MSSQL`$$Instance" -ErrorAction SilentlyContinue

# ---------- 2) IIS و Hosting Bundle ----------
$isServer = (Get-CimInstance Win32_OperatingSystem).ProductType -ne 1
Write-Log "فعال کردن IIS با WebSocket ..."
if ($isServer) {
    Install-WindowsFeature Web-Server, Web-WebSockets, Web-Mgmt-Console, Web-Static-Content, Web-Default-Doc, Web-Http-Errors | Out-Null
} else {
    $features = "IIS-WebServerRole", "IIS-WebServer", "IIS-CommonHttpFeatures", "IIS-StaticContent", "IIS-DefaultDocument",
                "IIS-HttpErrors", "IIS-WebSockets", "IIS-ManagementConsole", "IIS-RequestFiltering"
    Enable-WindowsOptionalFeature -Online -FeatureName $features -All -NoRestart | Out-Null
}
$ancm = Test-Path "$env:ProgramFiles\IIS\Asp.Net Core Module\V2\aspnetcorev2.dll"
if (-not $ancm) {
    $bundle = if ($RedistDir) { Get-ChildItem $RedistDir -Filter "dotnet-hosting-*.exe" -ErrorAction SilentlyContinue | Select-Object -First 1 }
    if (-not $bundle) { Fail "ASP.NET Core Hosting Bundle نصب نیست و فایلش (dotnet-hosting-10.*-win.exe) در پوشه redist نیست." }
    Write-Log "نصب ASP.NET Core Hosting Bundle ..."
    $p = Start-Process -FilePath $bundle.FullName -ArgumentList "/install /quiet /norestart" -Wait -PassThru
    if ($p.ExitCode -ne 0 -and $p.ExitCode -ne 3010) { Fail "نصب Hosting Bundle با کد $($p.ExitCode) تمام شد." }
    & "$env:windir\system32\iisreset.exe" /restart | Out-Null
} else { Write-Log "ASP.NET Core Module از قبل نصب است." }

# ---------- 3) تنظیمات (نصب تازه، یا دوباره بعد از نصب نیمه‌کاره) ----------
$settings = Join-Path $AppDir "appsettings.Production.json"
if (-not (Test-Path $settings) -or -not ($Upgrade -or $installed)) {
    $keys = (Join-Path $AppDir "App_Data\keys") -replace '\\', '\\'
    $json = @"
{
  "ConnectionStrings": {
    "Central": "Server=.\\$Instance;Database=ErpCentral;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=False"
  },
  "Companies": {
    "Default": "Server=.\\$Instance;Database=$CompanyDb;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=False"
  },
  "DataProtection": { "KeysPath": "$keys" },
  "Security": { "RequireHttps": $($RequireHttps.IsPresent.ToString().ToLowerInvariant()), "HttpsPort": $HttpsPort }
}
"@
    [System.IO.File]::WriteAllText($settings, $json, (New-Object System.Text.UTF8Encoding $false))
    Write-Log "تنظیمات نوشته شد: دیتابیس شرکت $CompanyDb روی $Sql."
} else { Write-Log "تنظیمات موجود نگه داشته شد." }
New-Item -ItemType Directory -Force -Path (Join-Path $AppDir "logs"), (Join-Path $AppDir "App_Data\keys") | Out-Null

# ---------- 4) Application Pool و سایت ----------
$appcmd = "$env:windir\system32\inetsrv\appcmd.exe"
if (-not (Invoke-Native { & $appcmd list apppool /name:Erp })) {
    & $appcmd add apppool /name:Erp /managedRuntimeVersion:"" /startMode:AlwaysRunning | Out-Null
    & $appcmd set apppool Erp /processModel.loadUserProfile:true /processModel.idleTimeout:00:00:00 /recycling.periodicRestart.time:00:00:00 | Out-Null
    Write-Log "Application Pool «Erp» ساخته شد."
}
if (-not (Invoke-Native { & $appcmd list site /name:Erp })) {
    & $appcmd add site /name:Erp /physicalPath:"$AppDir" /bindings:"http/*:${Port}:" | Out-Null
    & $appcmd set app "Erp/" /applicationPool:Erp | Out-Null
    & $appcmd set config "Erp" /section:webSocket /enabled:true /commit:apphost | Out-Null
    Write-Log "سایت «Erp» روی پورت $Port ساخته شد."
}

# HTTPS با گواهی خودامضا به نام همین سرور؛ گواهی خود شرکت را بعداً در IIS روی همین binding بگذارید.
# فایل erp-certificate.cer را روی رایانه کاربران در Trusted Root نصب کنید تا مرورگر هشدار ندهد.
if ($HttpsPort -gt 0 -and -not (Invoke-Native { & $appcmd list site /name:Erp } | Select-String -SimpleMatch "https/" -Quiet)) {
    $busy = Invoke-Native { & $appcmd list site } | Select-String -SimpleMatch "https/*:${HttpsPort}:" -Quiet
    if ($busy) { Write-Log "پورت $HttpsPort برای سایت دیگری است؛ HTTPS ساخته نشد (بعداً در IIS اضافه کنید)." }
    else {
        $cert = New-SelfSignedCertificate -DnsName $env:COMPUTERNAME, "localhost" -CertStoreLocation "Cert:\LocalMachine\My" `
            -FriendlyName "Erp" -NotAfter (Get-Date).AddYears(5)
        Export-Certificate -Cert $cert -FilePath (Join-Path $AppDir "erp-certificate.cer") | Out-Null
        & $appcmd set site Erp "/+bindings.[protocol='https',bindingInformation='*:${HttpsPort}:']" | Out-Null
        Invoke-Native { & netsh http delete sslcert ipport=0.0.0.0:$HttpsPort } | Out-Null
        Invoke-Native { & netsh http add sslcert ipport=0.0.0.0:$HttpsPort certhash=$($cert.Thumbprint) "appid={4dc3e181-e14b-4a21-b022-59fc669b0914}" certstorename=MY } | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Log "گواهی HTTPS روی پورت $HttpsPort ننشست؛ در IIS دستی انتخابش کنید." }
        else { Write-Log "HTTPS روی پورت $HttpsPort با گواهی خودامضا ساخته شد (erp-certificate.cer)." }
    }
}

# ---------- 5) دیتابیس‌ها ----------
$identity = "IIS APPPOOL\Erp"
$password = if ($PasswordFile -and (Test-Path $PasswordFile)) { (Get-Content $PasswordFile -Raw -Encoding UTF8).Trim() } else { "" }
$ramMb = [int]((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1MB)
$maxMb = [Math]::Max(1024, [Math]::Min($ramMb - 3072, [int]($ramMb * 0.6)))
Write-Log "ساخت یا به‌روزرسانی دیتابیس‌ها (حافظه SQL Server حداکثر $maxMb مگابایت از $ramMb) ..."
$setupArgs = @("--setup", "--grant", $identity, "--sql-max-memory-mb", "$maxMb")
# رمز با متغیر محیطی می‌رود: در فهرست پردازه‌ها دیده نمی‌شود و نویسه‌هایی مثل " در آن مشکل نمی‌سازد
if ($password) { $env:Security__InitialAdminPassword = $password }
$env:ASPNETCORE_ENVIRONMENT = "Production"
Push-Location $AppDir
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$output = Invoke-Native { & (Join-Path $AppDir "Erp.Api.exe") @setupArgs }
$code = $LASTEXITCODE
Pop-Location
$env:Security__InitialAdminPassword = $null
if ($PasswordFile) { Remove-Item $PasswordFile -Force -ErrorAction SilentlyContinue }
$output | ForEach-Object { Write-Log "  $_" }
if ($code -ne 0) { Fail "ساخت دیتابیس‌ها ناموفق بود (جزئیات بالا و پوشه logs)." }

# ---------- 6) دسترسی پوشه‌ها، فایروال و شروع ----------
foreach ($dir in "logs", "App_Data") { & icacls (Join-Path $AppDir $dir) /grant "${identity}:(OI)(CI)M" /T /Q | Out-Null }
& icacls $AppDir /grant "${identity}:(OI)(CI)RX" /Q | Out-Null
if (-not (Get-NetFirewallRule -DisplayName "Erp (HTTP $Port)" -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName "Erp (HTTP $Port)" -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow | Out-Null
}
if ($HttpsPort -gt 0 -and -not (Get-NetFirewallRule -DisplayName "Erp (HTTPS $HttpsPort)" -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName "Erp (HTTPS $HttpsPort)" -Direction Inbound -Protocol TCP -LocalPort $HttpsPort -Action Allow | Out-Null
}
Invoke-Native { & $appcmd start apppool Erp } | Out-Null
Invoke-Native { & $appcmd start site Erp } | Out-Null
Write-Log "پایان موفق: برنامه در http://localhost:$Port/ (از شبکه: http://$env:COMPUTERNAME`:$Port/). کاربر admin."
exit 0
