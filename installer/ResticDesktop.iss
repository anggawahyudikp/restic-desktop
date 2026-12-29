; Inno Setup Script for Restic Desktop (Windows x64)
; Complies with PRD ADR-004: Pinning, Windows Service, and Preserve User Data on Uninstall

#define MyAppName "Restic Desktop"
#ifndef MyAppVersion
  #define MyAppVersion "1.2.1"
#endif
#ifndef PublishRoot
  #error Specify the verified publish directory with /DPublishRoot=<path>.
#endif
#define MyAppPublisher "Restic Desktop Project"
#define MyAppExeName "ResticDesktop.UI.exe"
#define MyWorkerExeName "ResticDesktop.Worker.exe"

[Setup]
AppId={{D82E06A5-927A-4B6A-913A-3B6717548C91}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\ResticDesktop
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
OutputDir=..\dist
OutputBaseFilename=ResticDesktop_Setup_v{#MyAppVersion}_x64
Compression=lzma2/max
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
CloseApplications=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
WizardStyle=modern dynamic
WizardSizePercent=110
WizardImageStretch=yes
WizardImageFile=assets\wizard-sidebar-light.png
WizardImageFileDynamicDark=assets\wizard-sidebar-dark.png
WizardSmallImageFile=assets\wizard-small-light.png
WizardSmallImageFileDynamicDark=assets\wizard-small-dark.png
InfoBeforeFile=WHATS_NEW.txt
SetupIconFile=..\src\ResticDesktop.UI\Assets\ResticDesktop.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel1=Install {#MyAppName}
WelcomeLabel2=Version {#MyAppVersion} · Backup and restore for Windows.%n%nClick Next to continue, or Cancel to exit.
WizardInfoBefore=What's new
InfoBeforeLabel=Review the changes included in version {#MyAppVersion}.
InfoBeforeClickLabel=Click Next when you are ready to continue.
FinishedHeadingLabel={#MyAppName} is ready
FinishedLabelNoIcons={#MyAppName} {#MyAppVersion} has been installed on your computer.
FinishedLabel={#MyAppName} {#MyAppVersion} has been installed on your computer.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; UI and dependencies (Self-Contained x64)
Source: "{#PublishRoot}\ui\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Worker Service and dependencies (Self-Contained x64)
Source: "{#PublishRoot}\worker\*"; DestDir: "{app}\service"; Flags: ignoreversion recursesubdirs createallsubdirs
; Pinned Official Restic Binary
Source: "{#PublishRoot}\engine\restic.exe"; DestDir: "{app}\engine"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Register and start Windows Service automatically
; Pass literal quotes inside the binPath argument so SCM stores a quoted executable path.
Filename: "{sys}\sc.exe"; Parameters: "create ResticDesktopWorker binPath= ""\""{app}\service\{#MyWorkerExeName}\"""" start= auto DisplayName= ""Restic Desktop Worker Service"""; Flags: runhidden
Filename: "{sys}\sc.exe"; Parameters: "start ResticDesktopWorker"; Flags: runhidden
; Run UI after installation
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Stop and remove Windows Service safely
Filename: "{sys}\sc.exe"; Parameters: "stop ResticDesktopWorker"; Flags: runhidden; RunOnceId: "StopResticWorkerService"
Filename: "{sys}\sc.exe"; Parameters: "delete ResticDesktopWorker"; Flags: runhidden; RunOnceId: "DeleteResticWorkerService"

; Inno Setup removes the files it installed. Preserve other files in {app}.

[Code]
var
  InstalledVersion: String;
  IsUpgradeInstall: Boolean;

function DetectInstalledVersion(): String;
var
  KeyPath: String;
  Ver: String;
begin
  Result := '';
  KeyPath := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{D82E06A5-927A-4B6A-913A-3B6717548C91}_is1';
  if RegQueryStringValue(HKLM64, KeyPath, 'DisplayVersion', Ver) then
    Result := Ver
  else if RegQueryStringValue(HKLM32, KeyPath, 'DisplayVersion', Ver) then
    Result := Ver;
end;

procedure InitializeWizard();
begin
  InstalledVersion := DetectInstalledVersion();
  IsUpgradeInstall := (InstalledVersion <> '');

  if IsUpgradeInstall then
  begin
    WizardForm.WelcomeLabel1.Caption := 'Update {#MyAppName}';
    WizardForm.WelcomeLabel2.Caption :=
      'Version ' + InstalledVersion + ' is currently installed.' + #13#10 +
      'Setup will update it to version {#MyAppVersion}.' + #13#10#13#10 +
      'Your backup tasks, encrypted credentials, and history will be preserved.';
    WizardForm.FinishedHeadingLabel.Caption := 'Update complete';
    WizardForm.FinishedLabel.Caption :=
      '{#MyAppName} has been updated from ' + InstalledVersion + ' to {#MyAppVersion}.';
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  // Show the What's New page when upgrading an existing installation; keep fresh installs fast.
  if (PageID = wpInfoBefore) and (not IsUpgradeInstall) then
    Result := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';
  // Stop any running worker service cleanly so in-place upgrades replace service binaries without reboot.
  if Exec(ExpandConstant('{sys}\sc.exe'), 'stop ResticDesktopWorker', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    Sleep(2000);
  end;
end;
