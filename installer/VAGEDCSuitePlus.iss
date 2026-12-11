; VAGEDCSuite+ installer (Inno Setup 6 or 7). Built by installer\build-installer.ps1, locally and in the
; release workflow (.github/workflows/release.yml), from the files build.ps1 puts in bin\Release.
;
; Per-user install (%LOCALAPPDATA%\Programs\VAGEDCSuitePlus, no administrator rights), so that the
; in-app updater (GitHubUpdater.cs) can install a new release without a UAC prompt: it downloads
; the Setup exe of the latest GitHub release and runs it with
;   /SILENT /SUPPRESSMSGBOXES /NORESTART /SP- /UPDATE
; then exits. /UPDATE makes setup wait for the app to close (its mutex, Program.cs) and start the
; new version when done. User settings (HKCU\Software\VAGEDCSuitePlus) are kept on update and uninstall.

#ifndef AppVersion
  #define AppVersion "1.0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\bin\Release"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif
#ifndef OutputName
  #define OutputName "VAGEDCSuitePlus-Setup-v" + AppVersion
#endif

#define AppName "VAGEDCSuite+"
#define AppExe "VAGSuite.exe"
#define RepoUrl "https://github.com/guillaumepaulhe/VAGEDCSuitePlus"

[Setup]
; Never change AppId: it is how setup finds an existing installation to update.
AppId={{A89EDFA1-6FD3-4462-819B-BD4C56A481DD}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=VAGEDCSuite+ project
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup
PrivilegesRequired=lowest
DefaultDirName={autopf}\VAGEDCSuitePlus
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
SetupIconFile=..\src\logo.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir={#OutputDir}
OutputBaseFilename={#OutputName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
MinVersion=6.1sp1

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; The same files as the release zip (release.yml: bin\Release without *.log / *.xml).
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.log,*.xml,*.vshost*,*.part"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Update from the app: start the new version again (runs in silent mode too).
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: IsUpdate

[Code]
const
  AppMutexName = 'VAGEDCSuitePlus.AppMutex';

function IsUpdate: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/UPDATE') = 0 then
      Result := True;
end;

function AppIsRunning: Boolean;
begin
  Result := CheckForMutexes(AppMutexName);
end;

{ Asks to close every VAGEDCSuite+ window until none is left; False when the user cancels.
  MsgBox, not SuppressibleMsgBox: during a silent update this must still reach the user. }
function AskToCloseApp(const Action: String): Boolean;
begin
  Result := True;
  while AppIsRunning do
    if MsgBox('{#AppName} is running. Close all its windows, then click Retry to ' + Action + '.',
              mbError, MB_RETRYCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
end;

function InitializeSetup: Boolean;
var
  Waited: Integer;
begin
  if IsUpdate then
  begin
    { The app starts setup and then exits: give it time to close. }
    Waited := 0;
    while AppIsRunning and (Waited < 30000) do
    begin
      Sleep(250);
      Waited := Waited + 250;
    end;
  end;
  Result := AskToCloseApp('continue');
end;

function InitializeUninstall: Boolean;
begin
  Result := AskToCloseApp('uninstall it');
end;

function IsDotNet35Installed: Boolean;
var
  Install: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v3.5', 'Install', Install)
            and (Install = 1);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Fondue: String;
  ResultCode: Integer;
begin
  { VAGSuite.exe runs on .NET Framework 3.5, an optional Windows feature on Windows 10 / 11. }
  if (CurStep = ssPostInstall) and not WizardSilent and not IsDotNet35Installed then
  begin
    if MsgBox('{#AppName} needs the .NET Framework 3.5, which is not enabled on this PC.' + #13#10#13#10 +
              'Enable it now? Windows downloads it (administrator rights needed).',
              mbConfirmation, MB_YESNO) = IDYES then
    begin
      Fondue := ExpandConstant('{sysnative}\fondue.exe');
      if not FileExists(Fondue) then
        Fondue := ExpandConstant('{sys}\fondue.exe');
      if not ShellExec('open', Fondue, '/enable-feature:NetFx3', '', SW_SHOW, ewNoWait, ResultCode) then
        MsgBox('Could not start the Windows feature installer. Enable ".NET Framework 3.5" in ' +
               'Control Panel > Programs > Turn Windows features on or off.', mbInformation, MB_OK);
    end;
  end;
end;
