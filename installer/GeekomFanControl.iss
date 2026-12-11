; GEEKOM FAN Control - installer (Inno Setup 6)
; Build with installer\build-installer.ps1 (publishes the app, then runs ISCC).
; ISCC defines: SourceDir = published app folder, AppVersion = e.g. 2.0.0

#define AppName "GEEKOM FAN Control"
#define AppExe "FanControl.exe"
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif
#ifndef AppVersion
  #define AppVersion GetVersionNumbersString(AddBackslash(SourceDir) + AppExe)
#endif

[Setup]
; keep this AppId for every release: it is how updates and uninstall find the installation
AppId={{4CC6F7C4-2CE1-483F-853A-F79185DBD652}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=hanadiru
AppCopyright=Copyright (c) 2026 hanadiru
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup

; Program Files only (admin-writable): the app can register an elevated logon task, so its
; folder must not be writable by normal users. Hence no folder page and admin rights.
DefaultDirName={autopf}\GeekomFanControl
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

LicenseFile={#SourceDir}\LICENSE
SetupIconFile=..\assets\FanControl.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
; ask for the language only when Windows' UI language is neither Japanese nor English
ShowLanguageDialog=auto
Compression=lzma2
SolidCompression=yes
OutputDir=Output
OutputBaseFilename=GeekomFanControl-{#AppVersion}-setup

; the app is asked to exit with "--exit" first (see PrepareToInstall); this is only a fallback
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
japanese.NeedRuntime=このアプリの実行には .NET 10 デスクトップ ランタイム（x64）が必要ですが、見つかりませんでした。%n%nダウンロード ページを開きますか？（インストールはこのまま続けます。アプリを起動する前にランタイムを入れてください）
english.NeedRuntime=This app needs the .NET 10 Desktop Runtime (x64), which was not found.%n%nOpen the download page? (Setup will continue; install the runtime before starting the app.)
japanese.RemoveSettings=設定ファイル（%APPDATA%\GeekomFanControl）も削除しますか？
english.RemoveSettings=Also delete the settings (%APPDATA%\GeekomFanControl)?
japanese.RemoveDriver=inpoutx64 ドライバも削除しますか？%n%nメーカーの EC ツールなど、ほかのソフトが inpoutx64 を使っている場合は「いいえ」を選んでください。
english.RemoveDriver=Also remove the inpoutx64 driver?%n%nChoose No if other software (such as the vendor's EC tool) uses inpoutx64.
japanese.DriverReboot=ドライバの登録は削除しました。ドライバ ファイルは PC の再起動後に削除できます:%n%1
english.DriverReboot=The driver registration was removed. The driver file can be deleted after a restart:%n%1

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\FanControl.exe";               DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\FanControl.dll";               DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\FanControl.deps.json";         DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\FanControl.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\inpoutx64.dll";                DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\inpoutx64-LICENSE.txt";        DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\README.md";                    DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\README.en.md";                 DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\docs\images\*.png";            DestDir: "{app}\docs\images"; Flags: ignoreversion
Source: "{#SourceDir}\LICENSE";                      DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; runascurrentuser: start elevated (the app needs admin rights for the EC)
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runascurrentuser

[UninstallRun]
; exit normally first: fans go back to EC automatic control
Filename: "{app}\{#AppExe}"; Parameters: "--exit"; Flags: runhidden waituntilterminated; RunOnceId: "ExitApp"
; the "start at sign-in" task the app may have registered
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN GeekomFanControl /F"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteLogonTask"

[UninstallDelete]
; activity logs written next to the exe
Type: filesandordirs; Name: "{app}\logs"

[Code]
const
  RuntimeUrl = 'https://dotnet.microsoft.com/download/dotnet/10.0';

function IsDesktopRuntime10Installed: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec) then
  try
    repeat
      if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
      begin
        Result := True;
        Exit;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

function InitializeSetup: Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;
  if not IsDesktopRuntime10Installed then
    if SuppressibleMsgBox(CustomMessage('NeedRuntime'), mbConfirmation, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', RuntimeUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

{ Updating: ask the installed app to exit normally (fans back to EC auto) before files are replaced. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Exe: String;
  ResultCode: Integer;
begin
  Result := '';
  Exe := ExpandConstant('{app}\{#AppExe}');
  if FileExists(Exe) then
    Exec(Exe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  SysFile: String;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  if SuppressibleMsgBox(CustomMessage('RemoveSettings'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
    DelTree(ExpandConstant('{userappdata}\GeekomFanControl'), True, True, True);

  if SuppressibleMsgBox(CustomMessage('RemoveDriver'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop inpoutx64', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec(ExpandConstant('{sys}\sc.exe'), 'delete inpoutx64', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    SysFile := ExpandConstant('{sys}\drivers\inpoutx64.sys');
    if FileExists(SysFile) and not DeleteFile(SysFile) then
      SuppressibleMsgBox(FmtMessage(CustomMessage('DriverReboot'), [SysFile]), mbInformation, MB_OK, IDOK);
  end;
end;
