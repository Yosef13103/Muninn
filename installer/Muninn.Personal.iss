#ifndef AppVersion
  #error Build the installer with scripts\package.ps1 -Personal
#endif
; The Muninn installer stays blocked until its identity has been accepted.
; Release packaging does not pass this define. The disposable hosted fixture
; requires the caller's explicit acceptance of the exact AppId before compiling.
#ifndef MuninnInstallerAccepted
  #error The Muninn installer is blocked pending acceptance of its product identity.
#endif

[Setup]
; Muninn's own product identity. Never reuse the upstream or earlier personal install's AppId: Setup would upgrade it in place.
AppId={{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}
AppName=Muninn
AppPublisher=Yosef 'Yothef' Ahmed (Brentnutso)
AppPublisherURL=https://github.com/Yosef13103/Muninn
VersionInfoCompany=Yosef 'Yothef' Ahmed
VersionInfoCopyright=Copyright (c) 2026 Yosef 'Yothef' Ahmed (Brentnutso)
AppVersion={#AppVersion}
AppVerName=Muninn {#DisplayVersion}
VersionInfoVersion={#NumericVersion}
; Must equal PersonalInstaller.Protocol, and differ from the earlier install's so its updater rejects this setup.
VersionInfoDescription=Muninn setup (in-place update v1)
DefaultDirName={localappdata}\Programs\Muninn
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
DisableDirPage=no
AllowRootDirectory=no
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=Muninn-{#AppVersion}-setup
SetupIconFile=..\src\Muninn\Assets\Muninn.ico
UninstallDisplayIcon={app}\Muninn.exe
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19045
CloseApplications=yes
RestartApplications=no
SetupMutex=Local\Muninn.Setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked; Check: ShouldOfferDesktopShortcut

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Muninn"; Filename: "{app}\Muninn.exe"

Name: "{userdesktop}\Muninn"; Filename: "{app}\Muninn.exe"; Tasks: desktopicon; Check: ShouldOfferDesktopShortcut

[Run]
Filename: "{app}\Muninn.exe"; Description: "Open Muninn"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\Muninn.exe"; Parameters: "--quit"; Flags: runhidden waituntilterminated; RunOnceId: "QuitMuninn"

[Code]
const
  InstallKey = 'Software\Muninn\Install';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'Muninn';
  StartupArgument = ' --windows-startup';

  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}_is1';

var
  ExistingInstall: Boolean;

function InitializeSetup(): Boolean;
begin
  { Read before Setup can create or update its own registration. Both current
    and legacy registered installs keep their desktop choices on upgrade. }
  ExistingInstall := (ExpandConstant('{param:QCUPDATE|}') <> '') or
    RegValueExists(HKCU, InstallKey, 'Executable') or
    RegKeyExists(HKCU, UninstallKey);
  Result := True;
end;

function ShouldOfferDesktopShortcut(): Boolean;
begin
  { Never rewrite a .lnk, even if a fresh Setup was explicitly given TASKS.
    An unchecked task still requires an explicit choice on fresh install. }
  Result := not ExistingInstall and
    not FileExists(ExpandConstant('{userdesktop}\Muninn.lnk')) and
    not DirExists(ExpandConstant('{userdesktop}\Muninn.lnk'));
end;

function StartupCommand(Exe: String): String;
begin
  Result := '"' + Exe + '"' + StartupArgument;
end;

{ Check the selected folder (or nearest existing parent) before extracting
  application files. Never change ACLs or elevate to bypass folder permissions. }
function DestinationError(Destination: String): String;
var
  Parent, Probe, ProbeFile, NextParent: String;
  I: Integer;
begin
  Result := '';
  { Never install over a legacy QuickClip or unregistered Muninn executable. }
  if FileExists(AddBackslash(Destination) + 'QuickClip.exe') then
  begin
    Result := 'The selected folder contains a legacy recorder installation. Choose a different folder:' + #13#10 + Destination;
    Log(Result);
    exit;
  end;
  ProbeFile := AddBackslash(Destination) + 'Muninn.exe';
  if FileExists(ProbeFile) then
  begin
    if not RegQueryStringValue(HKCU, InstallKey, 'Executable', NextParent) then NextParent := '';
    if CompareText(NextParent, ProbeFile) <> 0 then
    begin
      Result := 'The selected folder already contains another recorder installation or an unregistered copy of Muninn. ' +
        'Choose a different folder:' + #13#10 + Destination;
      Log(Result);
      exit;
    end;
  end;
  Parent := Destination;
  while not DirExists(Parent) do
  begin
    if FileExists(Parent) then
    begin
      Result := 'A file already exists at the selected installation path: ' + Parent;
      exit;
    end;
    NextParent := ExtractFileDir(Parent);
    if (NextParent = '') or (CompareText(NextParent, Parent) = 0) then
    begin
      Result := 'The selected drive or folder is unavailable: ' + Destination;
      exit;
    end;
    Parent := NextParent;
  end;
  Probe := '';
  for I := 1 to 10 do
  begin
    Probe := AddBackslash(Parent) + '.muninn-write-test-' +
      GetDateTimeString('yyyymmddhhnnss', '-', '-') + '-' + IntToStr(I);
    if not DirExists(Probe) and not FileExists(Probe) then break;
    Probe := '';
  end;
  if Probe <> '' then
    if CreateDir(Probe) then
    begin
      ProbeFile := AddBackslash(Probe) + 'probe.txt';
      if SaveStringToFile(ProbeFile, 'Muninn destination test', False) then
        if DeleteFile(ProbeFile) then
          if RemoveDir(Probe) then exit;
      { Only clean up the temporary test folder that this run created. }
      if FileExists(ProbeFile) then DeleteFile(ProbeFile);
      RemoveDir(Probe);
    end;
  Result := 'Muninn cannot write to the selected installation folder or its parent:' + #13#10 +
    Destination + #13#10#13#10 +
    'Choose a folder owned by your Windows account on any local drive (for example F:\Games\Muninn), ' +
    'or use the default location. If access is denied, ask the folder owner or administrator for write permission. ' +
    'Muninn installs for your current account and does not change drive permissions.';
  Log(Result);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ErrorText: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    ErrorText := DestinationError(WizardDirValue);
    if ErrorText <> '' then
    begin
      SuppressibleMsgBox(ErrorText, mbError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Previous, Exe, FileVersion: String;
begin
  Previous := ExpandConstant('{param:QCUPDATE|}');
  if Previous <> '' then
  begin
    Result := 'The existing Muninn installation has changed. Use the manual setup.';
    if not RegQueryStringValue(HKCU, InstallKey, 'Executable', Exe) then exit;
    if CompareText(AddBackslash(WizardDirValue) + 'Muninn.exe', Exe) <> 0 then exit;
    if not FileExists(AddBackslash(WizardDirValue) + 'quickclip-install-files.txt') then exit;
    if not GetVersionNumbersString(Exe, FileVersion) then exit;
    if FileVersion <> Previous + '.0' then exit;
    if CheckForMutexes('Local\Muninn.Instance') then
    begin
      Result := 'Muninn is still running. Close it before installing the update.';
      exit;
    end;
  end;
  Result := DestinationError(WizardDirValue);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  OldExe, NewExe, OldCommand, NewCommand: String;
begin
  if CurStep <> ssPostInstall then exit;
  NewExe := ExpandConstant('{app}\Muninn.exe');
  if not RegQueryStringValue(HKCU, InstallKey, 'Executable', OldExe) then OldExe := '';
  if not RegWriteStringValue(HKCU, InstallKey, 'Executable', NewExe) then
    RaiseException('Could not register the Muninn installation.');

  if (OldExe <> '') and (CompareText(OldExe, NewExe) <> 0) and
     RegQueryStringValue(HKCU, RunKey, RunValue, OldCommand) and
     (CompareText(OldCommand, StartupCommand(OldExe)) = 0) then
  begin
    NewCommand := StartupCommand(NewExe);
    if Length(NewCommand) > 260 then
    begin
      if not RegDeleteValue(HKCU, RunKey, RunValue) then
        RaiseException('Could not remove the previous Windows startup entry.');
    end
    else if not RegWriteStringValue(HKCU, RunKey, RunValue, NewCommand) then
      RaiseException('Could not move the Windows startup entry.');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Exe, InstalledExe, Command: String;
begin
  if CurUninstallStep <> usUninstall then exit;
  Exe := ExpandConstant('{app}\Muninn.exe');
  if RegQueryStringValue(HKCU, RunKey, RunValue, Command) and
     (CompareText(Command, StartupCommand(Exe)) = 0) then
    RegDeleteValue(HKCU, RunKey, RunValue);
  if RegQueryStringValue(HKCU, InstallKey, 'Executable', InstalledExe) and (CompareText(InstalledExe, Exe) = 0) then
  begin
    RegDeleteValue(HKCU, InstallKey, 'Executable');
    RegDeleteKeyIfEmpty(HKCU, InstallKey);
  end;
end;
