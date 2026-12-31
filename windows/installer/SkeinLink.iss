#ifndef WebInstaller
  #define WebInstaller "bootstrap.exe"
#endif
#if WebInstaller == "bootstrap.exe"
  #define Standard
#endif
#ifndef MyAppVersion
  #define MyAppVersion "0.2.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\dist\publish\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist\installer"
#endif
#ifndef OutputBaseName
  #define OutputBaseName "Skein-Link-Windows-x64"
#endif

#define MyAppName "Skein Link"
#define MyAppExeName "SkeinLink.App.exe"
#define MyAppId "{{9F7C5D90-6C65-696E-6C69-6E6B00000001}"

[Setup]
LicenseFile={#TermsFile}
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher=Skein Link
AppPublisherURL=https://github.com/Freed3310/skein-link-releases
AppSupportURL=https://github.com/Freed3310/skein-link-releases
AppUpdatesURL=https://github.com/Freed3310/skein-link-releases/releases
DefaultDirName={autopf}\Skein Link
DefaultGroupName=Skein Link
DisableProgramGroupPage=yes
AllowNoIcons=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.18362
PrivilegesRequired=admin
UsePreviousAppDir=yes
UsePreviousTasks=no
SetupIconFile=..\src\SkeinLink.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
WizardSmallImageFile=..\src\SkeinLink.App\Assets\AppIcon.png
WizardImageFile=..\src\SkeinLink.App\Assets\AppIcon.png
WizardImageStretch=yes
CloseApplications=no
RestartApplications=no
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
russian.SetupWindowTitle=Установка %1
russian.UninstallAppFullTitle=Удаление %1
russian.WelcomeLabel1=Установка [name]
russian.WelcomeLabel2=Нажмите «Далее», чтобы начать.
russian.WizardSelectDir=Где установить [name]?
russian.SelectDirDesc=Выберите папку
russian.SelectDirLabel3=[name] появится в этой папке.
russian.SelectDirBrowseLabel=Оставьте эту папку или нажмите «Обзор», чтобы выбрать другую.
russian.WizardSelectTasks=Настройте [name]
russian.SelectTasksDesc=Что ещё вам нужно?
russian.SelectTasksLabel2=Отметьте нужные пункты и нажмите «Далее». Можно ничего не выбирать.
russian.WizardReady=Всё готово
russian.ReadyLabel1=Можно установить [name].
russian.ReadyLabel2a=Нажмите «Установить». Чтобы изменить выбор, нажмите «Назад».
russian.ReadyLabel2b=Нажмите «Установить».
russian.ReadyMemoTasks=Ваш выбор:
russian.InstallingLabel=Устанавливаем [name]. Это займёт несколько минут.
russian.StatusExtractFiles=Копируем файлы {#MyAppName}...
russian.StatusSavingUninstall=Сохраняем настройки...
russian.StatusRunProgram=Завершаем установку...
russian.FinishedHeadingLabel=[name] установлен
russian.FinishedLabel=Теперь можно открыть [name].
russian.FinishedLabelNoIcons=Теперь можно открыть [name].
russian.FinishedRestartLabel=Чтобы закончить установку, перезагрузите компьютер. Сделать это сейчас?

[CustomMessages]
russian.Network=Настраиваем подключение по Wi-Fi...
english.Network=Setting up Wi-Fi connections...
russian.Usb=Настраиваем подключение по USB...
english.Usb=Setting up USB connections...
russian.Driver=В окне VB-CABLE нажмите Install Driver. Затем вернитесь сюда.
english.Driver=Click Install Driver in VB-CABLE, then return here.
russian.Components=Устанавливаем компоненты Windows...
english.Components=Installing Windows components...
#ifdef Standard
russian.WebFailed=Не удалось установить Microsoft Edge WebView2. Проверьте подключение к интернету и повторите установку.
english.WebFailed=Could not install Microsoft Edge WebView2. Check your internet connection and try again.
#endif
english.TaskAutostart=Launch Skein Link automatically when signing in
russian.TaskAutostart=Запускать Skein Link автоматически при входе в Windows
english.TaskDesktop=Create a &desktop shortcut
russian.TaskDesktop=Создать ярлык на &рабочем столе
english.StopFailed=Could not close the running copy of Skein Link gracefully. Please exit it from the system tray and try again.
russian.StopFailed=Закройте Skein Link через значок рядом с часами и попробуйте снова.
english.CleanupFailed=Some Windows profile settings could not be removed. See the uninstall log.
russian.CleanupFailed=Не удалось удалить часть настроек профилей Windows. Подробности в журнале удаления.
english.ProfileFailed=Could not identify your Windows profile. Start Setup from your desktop.
russian.ProfileFailed=Не удалось определить ваш профиль Windows. Запустите установщик со своего рабочего стола.
english.CallAudioFailed=Call audio is unavailable. Windows could not install the Bluetooth calling component (code %1).
russian.CallAudioFailed=Windows не удалось установить компонент Bluetooth для звонков (код %1). Звук останется на телефоне.
english.FirewallFailed=Could not configure Windows Defender Firewall rules (exit code %1).
russian.FirewallFailed=Windows не разрешила подключение по сети (код %1).
english.AoaHelperFailed=Could not configure the protected USB WinUSB helper (exit code %1).
russian.AoaHelperFailed=Не удалось настроить подключение по USB (код %1).

english.TaskCable=Install VB-CABLE for the Android microphone (VB-Audio, www.vb-cable.com). VB-CABLE is donationware. Contributions are welcome. Windows may change audio defaults and require a restart.
russian.TaskCable=Использовать телефон как микрофон. Установим VB-CABLE от VB-Audio (donationware). Windows может сменить динамики или попросить перезагрузку. Поддержать автора можно на www.vb-cable.com.

english.TaskVC=Download Visual C++ v14 (x64) from Microsoft and open its installer
russian.TaskVC=Скачать Visual C++ v14 (x64) с сайта Microsoft и запустить установщик
english.VCRequired=Visual C++ v14 x64 is required. Go back and select the download or install it from https://aka.ms/vc14/vc_redist.x64.exe
russian.VCRequired=Нужен Visual C++ v14 x64. Вернитесь назад и отметьте загрузку или установите пакет с https://aka.ms/vc14/vc_redist.x64.exe
english.VCFailed=Download, signature verification or installation failed. Install manually from https://aka.ms/vc14/vc_redist.x64.exe
russian.VCFailed=Не удалось скачать, проверить подпись или установить пакет. Установите вручную с https://aka.ms/vc14/vc_redist.x64.exe
english.VCRestart=Restart Windows and run setup again.
russian.VCRestart=Перезагрузите Windows и повторите установку.

english.OldAdb=Windows could not remove the old ADB files. Close ADB and run setup again.
russian.OldAdb=Не удалось удалить старые файлы ADB. Закройте ADB и повторите установку.

[Tasks]
Name: "vcredist"; Description: "{cm:TaskVC}"; Flags: unchecked; Check: NeedVC
Name: "vbcable"; Description: "{cm:TaskCable}"; Flags: unchecked; Check: OfferCable
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; Flags: unchecked
Name: "autostart"; Description: "{cm:TaskAutostart}"; Flags: unchecked; Check: not IsUpgrade

[Registry]
Root: HKLM64; Subkey: "SOFTWARE\Skein Link"; ValueType: string; ValueName: "InstallerLanguage"; ValueData: "{language}"; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKLM64; Subkey: "SOFTWARE\Classes\CLSID\{{B290B375-A7FB-4821-B7A6-50267E23A84E}"; ValueType: string; ValueData: "Skein Link"; Flags: uninsdeletekey
Root: HKLM64; Subkey: "SOFTWARE\Classes\CLSID\{{B290B375-A7FB-4821-B7A6-50267E23A84E}\InprocServer32"; ValueType: string; ValueData: "{commonpf64}\Skein Link\Unlock\SkeinLink.Unlock.dll"
Root: HKLM64; Subkey: "SOFTWARE\Classes\CLSID\{{B290B375-A7FB-4821-B7A6-50267E23A84E}\InprocServer32"; ValueType: string; ValueName: "ThreadingModel"; ValueData: "Apartment"
Root: HKLM64; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{{B290B375-A7FB-4821-B7A6-50267E23A84E}"; ValueType: string; ValueData: "Skein Link"; Flags: uninsdeletekey

[Files]
Source: "Remove-LegacyAdb.ps1"; Flags: dontcopy
Source: "Verify-VCRuntime.ps1"; Flags: dontcopy
#ifdef Standard
Source: "{#RuntimeDir}\{#WebInstaller}"; DestName: "MicrosoftEdgeWebview2Setup.exe"; Flags: dontcopy
#else
Source: "{#RuntimeDir}\web.exe"; DestDir: "{tmp}"; DestName: "SkeinLink-WebView.exe"; Flags: deleteafterinstall; Check: NeedWebView
#endif
Source: "..\dist\unlock\SkeinLink.Unlock.dll"; DestDir: "{commonpf64}\Skein Link\Unlock"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "{#CableDir}\*"; DestDir: "{tmp}\VB-CABLE"; Flags: ignoreversion recursesubdirs createallsubdirs deleteafterinstall; Tasks: vbcable; Check: OfferCable
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "Install-AoaSwitch.ps1"; DestDir: "{app}\Setup"; Flags: ignoreversion
Source: "AoaSwitch.cs"; DestDir: "{app}\Setup"; Flags: ignoreversion
Source: "Manage-Firewall.ps1"; DestDir: "{app}\Setup"; Flags: ignoreversion
Source: "..\dist\SkeinLink.CallAudio.msix"; DestDir: "{app}\Setup"; Flags: ignoreversion; MinVersion: 10.0.22000
Source: "Manage-CallAudio.ps1"; DestDir: "{app}\Setup"; Flags: ignoreversion; MinVersion: 10.0.22000
Source: "Remove-Profiles.ps1"; DestDir: "{app}\Setup"; Flags: ignoreversion
Source: "Unregister-Explorer.ps1"; DestDir: "{app}\Setup"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
#ifndef Standard
Filename: "{tmp}\SkeinLink-WebView.exe"; Parameters: "/silent /install"; StatusMsg: "{cm:Components}"; Flags: waituntilterminated; Check: NeedWebView
#endif
Filename: "{tmp}\VB-CABLE\VBCABLE_Setup_x64.exe"; WorkingDir: "{tmp}\VB-CABLE"; StatusMsg: "{cm:Driver}"; Flags: waituntilterminated skipifsilent runascurrentuser; Tasks: vbcable; Check: OfferCable
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
const
  UsersKey = 'SOFTWARE\Skein Link\InstallerUsers';
  RunSubKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValueName = 'SkeinLink';
  ExplorerSubKey = 'Software\Classes\*\shell\SkeinLink.Send';
  ExplorerCmdSubKey = 'Software\Classes\*\shell\SkeinLink.Send\command';
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{9F7C5D90-6C65-696E-6C69-6E6B00000001}_is1';

var
  GUserSid: String;
  GIsUpgrade: Boolean;
  GHadAutostart: Boolean;
  GHadExplorerMenu: Boolean;
  GPrevInstallDir: String;

  VCPage: TDownloadWizardPage;

function NeedVC: Boolean;
var
  Key: String;
  Installed, Major, Minor, Build: Cardinal;
begin
  Key := 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64';
  Result := True;
  if not RegQueryDWordValue(HKLM64, Key, 'Installed', Installed) or (Installed <> 1) then Exit;
  if not RegQueryDWordValue(HKLM64, Key, 'Major', Major) then Exit;
  if not RegQueryDWordValue(HKLM64, Key, 'Minor', Minor) then Exit;
  if not RegQueryDWordValue(HKLM64, Key, 'Bld', Build) then Exit;
  Result := (Major <> 14) or (Minor < 44) or ((Minor = 44) and (Build < 35207))
    or not FileExists(ExpandConstant('{sys}\vcruntime140.dll'))
    or not FileExists(ExpandConstant('{sys}\vcruntime140_1.dll'))
    or not FileExists(ExpandConstant('{sys}\msvcp140.dll'));
end;

function EnsureVC(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  FileName, Params: String;
begin
  Result := '';
  if not NeedVC then Exit;
  Result := CustomMessage('VCRequired');
  if WizardSilent or not WizardIsTaskSelected('vcredist') then Exit;
  Result := CustomMessage('VCFailed');
  FileName := ExpandConstant('{tmp}\vc_redist.x64.exe');
  try
    DeleteFile(FileName);
    VCPage.Clear;
    VCPage.Add('https://aka.ms/vc14/vc_redist.x64.exe', 'vc_redist.x64.exe', '');
    VCPage.Show;
    try
      VCPage.Download;
    finally
      VCPage.Hide;
    end;
    ExtractTemporaryFile('Verify-VCRuntime.ps1');
    Params := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
      ExpandConstant('{tmp}\Verify-VCRuntime.ps1') + '"';
    if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      Params, '', SW_HIDE, ewWaitUntilTerminated, Code) then Exit;
    if Code <> 0 then Exit;
    if not Exec(FileName, '/install /norestart', '', SW_SHOW, ewWaitUntilTerminated, Code) then Exit;
    if (Code = 3010) or (Code = 1641) then
    begin
      NeedsRestart := True;
      Result := CustomMessage('VCRestart');
    end
    else if ((Code = 0) or (Code = 1638)) and not NeedVC then
      Result := '';
  except
    Log(GetExceptionMessage);
  end;
end;

function HasWebView(Root: Integer; const Prefix: String): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(Root, Prefix + 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version)
    and (Version <> '') and (Version <> '0.0.0.0');
end;

function NeedWebView: Boolean;
begin
  Result := not (HasWebView(HKLM32, '') or HasWebView(HKU, GUserSid + '\'));
end;

#ifdef Standard
function EnsureWebView: Boolean;
var
  Code: Integer;
begin
  Result := True;
  if not NeedWebView then Exit;
  ExtractTemporaryFile('MicrosoftEdgeWebview2Setup.exe');
  Result := Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'), '/silent /install', '',
    SW_HIDE, ewWaitUntilTerminated, Code);
  Log(Format('WebView2 bootstrapper result: %d', [Code]));
  Result := Result and not NeedWebView;
end;
#endif

procedure LayoutOuterPage(Image: TBitmapImage; Heading, Body: TNewStaticText);
begin
  Image.Anchors := [akTop, akRight];
  Image.Width := WizardForm.WizardSmallBitmapImage.Width;
  Image.Height := Image.Width;
  Image.Left := WizardForm.WizardSmallBitmapImage.Left;
  Image.Top := WizardForm.WizardSmallBitmapImage.Top;
  Heading.Left := ScaleX(22);
  Heading.Width := Image.Left - Heading.Left - ScaleX(12);
  Body.Left := Heading.Left;
  Body.Width := WizardForm.ClientWidth - 2 * Body.Left;
end;

procedure InitializeWizard;
var
  CheckOffset: Integer;
begin
  VCPage := CreateDownloadPage('Microsoft Visual C++', CustomMessage('TaskVC'), nil);
  { Windows scales the check mark, but the list reserves a fixed 13 pixels. }
  CheckOffset := ScaleX(13) - 13 + 4;
  WizardForm.TasksList.Offset := CheckOffset;
  WizardForm.RunList.Offset := CheckOffset;
  with WizardForm.WizardSmallBitmapImage do
  begin
    Left := Left + Width - ScaleX(44) - ScaleX(6);
    Top := (Height - ScaleY(44)) div 2 + Top;
    Width := ScaleX(44);
    Height := ScaleY(44);
  end;
  LayoutOuterPage(WizardForm.WizardBitmapImage, WizardForm.WelcomeLabel1, WizardForm.WelcomeLabel2);
  LayoutOuterPage(WizardForm.WizardBitmapImage2, WizardForm.FinishedHeadingLabel, WizardForm.FinishedLabel);
  WizardForm.RunList.Left := WizardForm.FinishedLabel.Left;
  WizardForm.RunList.Width := WizardForm.FinishedLabel.Width;
  WizardForm.YesRadio.Left := WizardForm.RunList.Left;
  WizardForm.NoRadio.Left := WizardForm.RunList.Left;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpInstalling then
  begin
    WizardForm.ProgressGauge.Visible := True;
    WizardForm.ProgressGauge.Height := ScaleY(22);
    WizardForm.FilenameLabel.Visible := False;
  end;
end;

function OfferCable: Boolean;
begin
  Result := not WizardSilent and
    not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\VBAudioVACMME') and
    not RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VB:VBCABLE {87459874-1236-4469}');
end;

function IsUpgrade: Boolean;
begin
  Result := GIsUpgrade;
end;

function EndsWithExeName(const Cmd: String): Boolean;
begin
  Result := Pos(Lowercase('SkeinLink.App.exe'), Lowercase(Cmd)) > 0;
end;

function IsProfileSid(const Sid: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  if (Pos('S-1-5-21-', Sid) <> 1) and (Pos('S-1-12-1-', Sid) <> 1) then Exit;
  for I := 3 to Length(Sid) do
    if Pos(Copy(Sid, I, 1), '0123456789-') = 0 then Exit;
  Result := True;
end;

function GetOriginalUserSid: String;
var
  Profiles: TArrayOfString;
  I, Code: Integer;
  Params: String;
begin
  Result := '';
  if not RegGetSubkeyNames(HKU, '', Profiles) then Exit;
  for I := 0 to GetArrayLength(Profiles) - 1 do
    if IsProfileSid(Profiles[I]) then
    begin
      Params := '-NoProfile -NonInteractive -Command "if ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -eq ''' +
        Profiles[I] + ''') { exit 0 } else { exit 1 }"';
      if ExecAsOriginalUser(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
        Params, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
      begin
        Result := Profiles[I];
        Exit;
      end;
    end;
end;

function IsExeProcessRunning(const ExePath: String): Boolean;
var
  OutFile, PsCmd: String;
  Lines: TArrayOfString;
  ResultCode: Integer;
begin
  Result := False;
  OutFile := ExpandConstant('{tmp}\slw_proc.txt');
  DeleteFile(OutFile);
  PsCmd := '-NoProfile -Command "Get-Process -Name ''SkeinLink.App'' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and [string]::Equals($_.Path, ''' + ExePath + ''', [StringComparison]::OrdinalIgnoreCase) } | Select-Object -ExpandProperty Id | Set-Content -LiteralPath ''' + OutFile + '''"';
  if Exec('powershell.exe', PsCmd, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    if FileExists(OutFile) and LoadStringsFromFile(OutFile, Lines) and (GetArrayLength(Lines) > 0) then
      Result := Trim(Lines[0]) <> '';
  end;
  DeleteFile(OutFile);
end;

function GracefulStopApp(const ExePath: String): Boolean;
var
  ResultCode, I: Integer;
begin
  Result := True;
  if not FileExists(ExePath) then Exit;
  if not IsExeProcessRunning(ExePath) then Exit;

  if not ExecAsOriginalUser(ExePath, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Exec(ExePath, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  for I := 1 to 20 do
  begin
    if not IsExeProcessRunning(ExePath) then Exit;
    Sleep(400);
  end;
  Result := False;
end;

function InitializeSetup: Boolean;
var
  PrevDir: String;
begin
  Result := True;
  GIsUpgrade := RegQueryStringValue(HKLM, UninstallKey, 'InstallLocation', PrevDir);
  if GIsUpgrade then
    GPrevInstallDir := RemoveBackslashUnlessRoot(PrevDir)
  else
    GPrevInstallDir := '';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  TargetExe, PrevExe, RunVal, ExpVal: String;
begin
  GUserSid := GetOriginalUserSid;
  if GUserSid = '' then
  begin
    Result := CustomMessage('ProfileFailed');
    Exit;
  end;
  GHadAutostart := RegQueryStringValue(HKU, GUserSid + '\' + RunSubKey, RunValueName, RunVal) and EndsWithExeName(RunVal);
  GHadExplorerMenu := RegQueryStringValue(HKU, GUserSid + '\' + ExplorerCmdSubKey, '', ExpVal) and EndsWithExeName(ExpVal);
  Result := EnsureVC(NeedsRestart);
  if Result <> '' then Exit;
#ifdef Standard
  if not EnsureWebView then
  begin
    Result := CustomMessage('WebFailed');
    Exit;
  end;
#endif
  TargetExe := ExpandConstant('{app}\{#MyAppExeName}');
  if GPrevInstallDir <> '' then
  begin
    PrevExe := GPrevInstallDir + '\{#MyAppExeName}';
    if (CompareText(PrevExe, TargetExe) <> 0) and (not GracefulStopApp(PrevExe)) then
    begin
      Result := CustomMessage('StopFailed');
      Exit;
    end;
  end;
  if not GracefulStopApp(TargetExe) then
  begin
    Result := CustomMessage('StopFailed');
    Exit;
  end;
end;

procedure RunPowerShellStep(const ScriptPath, Args, ErrorMessageKey: String);
var
  ResultCode: Integer;
  FullArgs: String;
begin
  FullArgs := '-NoProfile -ExecutionPolicy Bypass -File "' + ScriptPath + '" ' + Args;
  if not Exec('powershell.exe', FullArgs, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
  begin
    Log('PowerShell step failed: ' + ScriptPath + ' exit=' + IntToStr(ResultCode));
    RaiseException(FmtMessage(CustomMessage(ErrorMessageKey), [IntToStr(ResultCode)]));
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  AppExe, UserSid, PreviousSid, FwScript, AoaScript: String;
  ShouldAutostart: Boolean;
  ResultCode: Integer;
begin
  if CurStep <> ssPostInstall then Exit;

  if GIsUpgrade and (CompareText(GPrevInstallDir, ExpandConstant('{app}')) = 0)
     and DirExists(ExpandConstant('{app}\ADB')) then
  begin
    ExtractTemporaryFile('Remove-LegacyAdb.ps1');
    if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      ExpandConstant('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{tmp}\Remove-LegacyAdb.ps1" -InstallDir "{app}"'),
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
      SuppressibleMsgBox(CustomMessage('OldAdb'), mbInformation, MB_OK, IDOK);
  end;

  AppExe := ExpandConstant('{app}\{#MyAppExeName}');
  UserSid := GUserSid;
  if RegQueryStringValue(HKLM64, 'SOFTWARE\Skein Link', 'InstallerUserSid', PreviousSid)
     and IsProfileSid(PreviousSid) then
  begin
    if not RegWriteStringValue(HKLM64, UsersKey, PreviousSid, GPrevInstallDir) then
      RaiseException(CustomMessage('ProfileFailed'));
    RegDeleteValue(HKLM64, 'SOFTWARE\Skein Link', 'InstallerUserSid');
  end;
  if not RegWriteStringValue(HKLM64, UsersKey, UserSid, ExpandConstant('{app}')) then
    RaiseException(CustomMessage('ProfileFailed'));
  FwScript := ExpandConstant('{app}\Setup\Manage-Firewall.ps1');
  AoaScript := ExpandConstant('{app}\Setup\Install-AoaSwitch.ps1');

  WizardForm.StatusLabel.Caption := CustomMessage('Network');
  RunPowerShellStep(FwScript, '-Action Install -AppPath "' + AppExe + '"', 'FirewallFailed');
  WizardForm.StatusLabel.Caption := CustomMessage('Usb');
  try
    RunPowerShellStep(AoaScript, '-Mode Upgrade -UserSid "' + UserSid + '"', 'AoaHelperFailed');
  except
    if not GIsUpgrade then
      Exec('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File "' + FwScript + '" -Action Uninstall', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    RaiseException(GetExceptionMessage);
  end;

  if FileExists(ExpandConstant('{app}\Setup\Manage-CallAudio.ps1')) then
  begin
    try
      RunPowerShellStep(ExpandConstant('{app}\Setup\Manage-CallAudio.ps1'), '-Stage', 'CallAudioFailed');
      if not ExecAsOriginalUser(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
        '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
        ExpandConstant('{app}\Setup\Manage-CallAudio.ps1') + '" -Register -UserSid "' + UserSid + '"',
        '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
        RaiseException(FmtMessage(CustomMessage('CallAudioFailed'), [IntToStr(ResultCode)]));
    except
      Log(GetExceptionMessage);
      if not WizardSilent then MsgBox(GetExceptionMessage, mbInformation, MB_OK);
    end;
  end;

  ShouldAutostart := (GIsUpgrade and GHadAutostart) or ((not GIsUpgrade) and WizardIsTaskSelected('autostart'));
  if ShouldAutostart then
    RegWriteStringValue(HKU, GUserSid + '\' + RunSubKey, RunValueName, '"' + AppExe + '" --autostart');

  if GHadExplorerMenu then
  begin
    RegWriteStringValue(HKU, GUserSid + '\' + ExplorerSubKey, 'Icon', '"' + AppExe + '",0');
    RegWriteStringValue(HKU, GUserSid + '\' + ExplorerCmdSubKey, '', '"' + AppExe + '" --share "%1"');
  end;
end;

function InitializeUninstall: Boolean;
var
  AppExe: String;
begin
  AppExe := ExpandConstant('{app}\{#MyAppExeName}');
  Result := GracefulStopApp(AppExe);
  if not Result then
    SuppressibleMsgBox(CustomMessage('StopFailed'), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  FwScript, AoaScript, CleanupScript: String;
  ResultCode: Integer;
begin
  if CurUninstallStep <> usUninstall then Exit;
  CleanupScript := ExpandConstant('{app}\Setup\Remove-Profiles.ps1');
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + CleanupScript + '"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
  begin
    Log(Format('Profile cleanup failed (%d)', [ResultCode]));
    SuppressibleMsgBox(CustomMessage('CleanupFailed'), mbError, MB_OK, IDOK);
  end;

  FwScript := ExpandConstant('{app}\Setup\Manage-Firewall.ps1');
  if FileExists(FwScript) then
    Exec('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File "' + FwScript + '" -Action Uninstall', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  AoaScript := ExpandConstant('{app}\Setup\Install-AoaSwitch.ps1');
  if FileExists(AoaScript) then
    Exec('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File "' + AoaScript + '" -Mode Uninstall', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;
