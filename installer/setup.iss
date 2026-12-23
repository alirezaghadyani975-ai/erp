; نصب‌کننده گرافیکی Erp (Inno Setup 6). ساخت با build.ps1 (برنامه منتشرشده در out\app).
; نصب تازه: صفحه شرکت (نام دیتابیس، پورت) و رمز اولیه admin؛ به‌روزرسانی: همان پوشه، بدون پرسش، دیتابیس‌ها به‌روز می‌شوند.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{6A2E1C9B-7F3D-4E25-9C41-3B8D5E0F1A27}
AppName=Erp
AppVersion={#AppVersion}
AppPublisher=Erp
DefaultDirName={autopf}\Erp
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=out
OutputBaseFilename=ErpSetup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UsePreviousAppDir=yes
CloseApplications=no
SetupLogging=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "out\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "appsettings.Production.json,logs\*,App_Data\*,install-log.txt"
Source: "Install-Erp.ps1"; DestDir: "{app}\setup"; Flags: ignoreversion
Source: "redist\*.exe"; DestDir: "{tmp}\redist"; Flags: skipifsourcedoesntexist deleteafterinstall nocompression

[Run]
Filename: "http://localhost:{code:GetPort}/"; Description: "Open Erp in browser / باز کردن برنامه"; Flags: postinstall shellexec nowait skipifsilent

[Code]
var
  CompanyPage: TInputQueryWizardPage;
  AdminPage: TInputQueryWizardPage;
  IsUpgrade: Boolean;

procedure InitializeWizard();
begin
  CompanyPage := CreateInputQueryPage(wpSelectDir,
    'Company database / دیتابیس شرکت',
    'SQL Server instance: .\ERP (installed automatically if missing)',
    'Database name for this company and the web site port. / نام دیتابیس شرکت و پورت سایت.');
  CompanyPage.Add('Company database name / نام دیتابیس:', False);
  CompanyPage.Add('Web site port / پورت سایت:', False);
  CompanyPage.Values[0] := GetPreviousData('CompanyDb', 'ErpCompany_Main');
  CompanyPage.Values[1] := GetPreviousData('Port', '80');

  AdminPage := CreateInputQueryPage(CompanyPage.ID,
    'Administrator password / رمز مدیر سیستم',
    'User name: admin',
    'Initial password for admin; it must be changed at first sign-in. / رمز اولیه admin؛ در اولین ورود عوض می‌شود.');
  AdminPage.Add('Password / رمز:', True);
  AdminPage.Add('Repeat password / تکرار رمز:', True);
end;

{ به‌روزرسانی = نصب قبلی تا آخر رفته: تنظیمات هست و گزارش نصب سطر پایان موفق (آدرس برنامه) را دارد.
  نصب نیمه‌کاره مثل نصب تازه است تا رمز admin و نام دیتابیس دوباره پرسیده شود. }
function UpgradeMode(): Boolean;
var
  Log: AnsiString;
begin
  Result := FileExists(AddBackslash(WizardDirValue) + 'appsettings.Production.json') and
            LoadStringFromFile(AddBackslash(WizardDirValue) + 'install-log.txt', Log) and
            (Pos('http://localhost:', Log) > 0);
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := UpgradeMode() and ((PageID = CompanyPage.ID) or (PageID = AdminPage.ID));
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  SetPreviousData(PreviousDataKey, 'CompanyDb', Trim(CompanyPage.Values[0]));
  SetPreviousData(PreviousDataKey, 'Port', Trim(CompanyPage.Values[1]));
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Port: Integer;
begin
  Result := True;
  if CurPageID = CompanyPage.ID then
  begin
    Port := StrToIntDef(Trim(CompanyPage.Values[1]), 0);
    if (Trim(CompanyPage.Values[0]) = '') or (Pos(' ', Trim(CompanyPage.Values[0])) > 0) or (Port <= 0) or (Port > 65535) then
    begin
      MsgBox('Enter a database name without spaces and a valid port. / نام دیتابیس بدون فاصله و پورت معتبر وارد کنید.', mbError, MB_OK);
      Result := False;
    end;
  end;
  if CurPageID = AdminPage.ID then
  begin
    if (Length(AdminPage.Values[0]) < 6) or (AdminPage.Values[0] <> AdminPage.Values[1]) then
    begin
      MsgBox('Password must be at least 6 characters and both entries must match. / رمز دست‌کم ۶ نویسه و دو بار یکسان.', mbError, MB_OK);
      Result := False;
    end;
  end;
end;

{ پیش از جایگزینی فایل‌ها برنامه در IIS متوقف می‌شود (فایل‌ها قفل نباشند) }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  IsUpgrade := UpgradeMode();
  if FileExists(ExpandConstant('{sys}\inetsrv\appcmd.exe')) then
    Exec(ExpandConstant('{sys}\inetsrv\appcmd.exe'), 'stop apppool Erp', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Params, PasswordFile: String;
  Lines: TArrayOfString;
begin
  if CurStep <> ssPostInstall then Exit;
  Params := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\setup\Install-Erp.ps1') + '"' +
            ' -AppDir "' + ExpandConstant('{app}') + '" -RedistDir "' + ExpandConstant('{tmp}\redist') + '"' +
            ' -Port ' + Trim(CompanyPage.Values[1]);
  if IsUpgrade then
    Params := Params + ' -Upgrade'
  else
  begin
    PasswordFile := ExpandConstant('{tmp}\admin.txt');
    SetArrayLength(Lines, 1);
    Lines[0] := AdminPage.Values[0];
    SaveStringsToUTF8File(PasswordFile, Lines, False);
    Params := Params + ' -CompanyDb "' + Trim(CompanyPage.Values[0]) + '" -PasswordFile "' + PasswordFile + '"';
  end;
  WizardForm.StatusLabel.Caption := 'Installing SQL Server, IIS and databases (may take several minutes)...';
  if not Exec('powershell.exe', Params, '', SW_SHOW, ewWaitUntilTerminated, Code) or (Code <> 0) then
    MsgBox('Installation step failed. See ' + ExpandConstant('{app}\install-log.txt') + #13#10 +
           'مرحله نصب ناموفق بود؛ فایل install-log.txt را ببینید.', mbError, MB_OK);
end;

function GetPort(Param: String): String;
begin
  Result := Trim(CompanyPage.Values[1]);
end;
