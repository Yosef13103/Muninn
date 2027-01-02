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
AppPublisher=Yosef13103
AppPublisherURL=https://github.com/Yosef13103/Muninn
VersionInfoCompany=Yosef13103
VersionInfoCopyright=Copyright (c) 2026 Yosef13103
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
; Dark wizard in the brand colors. The custom screens in [Code] sit over the standard
; pages; silent installs and high-contrast themes never build them.
WizardStyle=modern dark hidebevels
WizardBackColor=#171420
SetupLogging=yes
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19045
CloseApplications=yes
; The capture hook is loaded by games. Never ask to close them: it is moved aside instead.
CloseApplicationsFilterExcludes=graphics-hook*.dll
RestartApplications=no
SetupMutex=Local\Muninn.Setup
#ifdef HrimthurTest
; Never carry an earlier certificate choice into another interactive setup.
UsePreviousTasks=no
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
#ifdef HrimthurTest
Name: "hrimthur"; Description: "Hrimthur - trust a self-signed certificate on this PC for borderless capture (administrator approval)"; GroupDescription: "Optional Windows 11 add-on"; Flags: unchecked; Check: OfferHrimthur
#endif
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked; Check: ShouldOfferDesktopShortcut

[Files]
Source: "..\src\Muninn\Updates\PersonalInstall.ps1"; Flags: dontcopy
Source: "Art\*.png"; Flags: dontcopy
Source: "..\LICENSE"; DestName: "LICENSE.txt"; Flags: dontcopy
#ifdef HrimthurTest
Source: "{#HrimthurHost}"; Flags: dontcopy
Source: "{#HrimthurHost}"; DestDir: "{app}"; DestName: "Muninn.exe"; Flags: ignoreversion; Check: CanUseHrimthur
Source: "{#SourceDir}\Muninn.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: not CanUseHrimthur
Source: "{#SourceDir}\Hrimthur\*"; DestDir: "{app}\Hrimthur"; Flags: ignoreversion; Check: CanUseHrimthur
Source: "{#SourceDir}\Hrimthur\Muninn.Hrimthur.Cleanup.exe"; DestDir: "{localappdata}"; Flags: ignoreversion; Check: CanUseHrimthur
Source: "{#SourceDir}\quickclip-install-files.txt"; DestDir: "{app}"; Flags: ignoreversion; Check: CanUseHrimthur
Source: "{#OutputDir}\standard-install-files.txt"; DestDir: "{app}"; DestName: "quickclip-install-files.txt"; Flags: ignoreversion; Check: not CanUseHrimthur
Source: "{#SourceDir}\Muninn*.dll"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
; Keep frequently rebuilt binaries out of the dependency stream so a patch can reuse its compressed bytes.
Source: "{#SourceDir}\*"; Excludes: "\Muninn.exe,\Muninn*.dll,\Hrimthur,\Hrimthur\*,\quickclip-install-files.txt"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs solidbreak; BeforeInstall: MoveLockedFileAside
#else
Source: "{#SourceDir}\Muninn.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Muninn*.dll"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#SourceDir}\*"; Excludes: "\Muninn.exe,\Muninn*.dll"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs solidbreak; BeforeInstall: MoveLockedFileAside
#endif

[InstallDelete]
; Files moved aside by an earlier Setup. Any still loaded stay until the next one.
Type: filesandordirs; Name: "{localappdata}\Muninn\updates\locked"

[Icons]
Name: "{autoprograms}\Muninn"; Filename: "{app}\Muninn.exe"

Name: "{userdesktop}\Muninn"; Filename: "{app}\Muninn.exe"; Tasks: desktopicon; Check: ShouldOfferDesktopShortcut

[Run]
Filename: "{app}\Muninn.exe"; Description: "Open Muninn"; Flags: nowait postinstall skipifsilent

#ifndef HrimthurTest
[UninstallRun]
Filename: "{app}\Muninn.exe"; Parameters: "--quit"; Flags: runhidden waituntilterminated; RunOnceId: "QuitMuninn"
#endif

[Code]
const
  InstallKey = 'Software\Muninn\Install';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'Muninn';
  StartupArgument = ' --windows-startup';

  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}_is1';

var
  ExistingInstall: Boolean;
#ifdef HrimthurTest
  CompatibleHost: Boolean;
  HostError: Integer;

{ Ask Windows to parse the optional launcher's manifest without running it.
  Windows 10 rejects the unsigned test publisher before managed code starts.
  Windows 11 can also reject the manifest before package registration. }
type
  TActivationContext = record
    Size, Flags: Cardinal;
    Source: String;
    Architecture, Language: Word;
    AssemblyDirectory, ResourceName, ApplicationName, Module: Cardinal;
  end;

function CreateContext(var Context: TActivationContext): Integer;
  external 'CreateActCtxW@kernel32.dll stdcall setuponly';
procedure ReleaseContext(Handle: Integer);
  external 'ReleaseActCtx@kernel32.dll stdcall setuponly';

function ProbeHrimthurHost(): Boolean;
var
  Context: TActivationContext;
  Handle: Integer;
begin
  Result := False;
  if GetWindowsVersion < $0A0055F0 then exit;
  ExtractTemporaryFile('HrimthurHost.exe');
  Context.Size := SizeOf(Context);
  Context.Flags := 8; { ACTCTX_FLAG_RESOURCE_NAME_VALID }
  Context.Source := ExpandConstant('{tmp}\HrimthurHost.exe');
  Context.ResourceName := 1;
  Handle := CreateContext(Context);
  if Handle = -1 then
  begin
    HostError := DLLGetLastError;
    Log(Format('Optional activation context rejected (%d).', [HostError]));
    exit;
  end;
  ReleaseContext(Handle);
  Result := True;
end;

function HrimthurUnavailableNote(): String;
begin
  if HostError = 14001 then
    Result := 'Windows could not load the Hrimthur launcher manifest (14001).'
  else if HostError <> 0 then
    Result := Format('Windows could not load the Hrimthur launcher (error %d).', [HostError])
  else if GetWindowsVersion < $0A0055F0 then
    Result := 'Hrimthur requires Windows 11.'
  else
    Result := 'Windows could not load the Hrimthur launcher.';
  Result := Result + ' Setup will install standard Muninn without Hrimthur. No border permission was requested.';
end;

function CanUseHrimthur(): Boolean;
begin
  Result := CompatibleHost;
end;
#endif

function InitializeSetup(): Boolean;
begin
#ifdef HrimthurTest
  CompatibleHost := ProbeHrimthurHost();
  if not CompatibleHost then Log(HrimthurUnavailableNote());
#endif
  { Read before Setup can create or update its own registration. Both current
    and legacy registered installs keep their desktop choices on upgrade. }
  ExistingInstall := (ExpandConstant('{param:QCUPDATE|}') <> '') or
    RegValueExists(HKCU, InstallKey, 'Executable') or
    RegKeyExists(HKCU, UninstallKey);
  Result := True;
end;

#ifdef HrimthurTest
function OfferHrimthur(): Boolean;
begin
  Result := CompatibleHost and not WizardSilent and
    not RegValueExists(HKLM64, 'SOFTWARE\Muninn\Hrimthur', 'OwnerAndHash') and
    (ExpandConstant('{param:QCUPDATE|}') = '');
end;

procedure AddReadyNote(CurPageID: Integer);
var
  Note: String;
begin
  if (CurPageID <> wpReady) or WizardSilent then exit;
  if not CompatibleHost then
    Note := HrimthurUnavailableNote()
  else if OfferHrimthur() and WizardIsTaskSelected('hrimthur') then
    Note := 'Hrimthur will ask before adding its self-signed certificate to Trusted People for all users. Windows asks separately about the capture border.'
  else
    Note := 'Manage Hrimthur later in Settings > Capture & displays.';
  WizardForm.ReadyMemo.Lines.Add('');
  WizardForm.ReadyMemo.Lines.Add(Note);
end;
#endif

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

{ ---- Custom screens -------------------------------------------------------------------
  One panel per screen covers the wizard. The standard pages still run underneath and
  are advanced through their own buttons, so every check and event behaves as before.
  Any page without a screen of its own (such as closing applications) shows normally. }
const
  Card = $201417;
  Track = $39292D;
  Violet = $F5729B;
  Ink = $FCF7F8;
  Soft = $B8A5AA;
  Faint = $9E8A8F;
  Accent = $F79DB5;

type
  THighContrast = record
    Size, Flags: Cardinal;
    Scheme: Cardinal;
  end;

function HighContrastInfo(Action, Param: Cardinal; var Data: THighContrast; Update: Cardinal): Integer;
  external 'SystemParametersInfoW@user32.dll stdcall';
function AnimationInfo(Action, Param: Cardinal; var Data: Integer; Update: Cardinal): Integer;
  external 'SystemParametersInfoW@user32.dll stdcall';
function SetTimer(Wnd: HWND; Id, Elapse: Cardinal; Callback: Longword): Longword;
  external 'SetTimer@user32.dll stdcall';
function KillTimer(Wnd: HWND; Id: Longword): BOOL;
  external 'KillTimer@user32.dll stdcall';

var
  CustomUi, Motion: Boolean;
  HomeScreen, OptionsScreen, InstallScreen, DoneScreen, ErrorScreen: TPanel;
  InstallMark, DoneMark: TBitmapImage;
  InstallButton, OptionsInstallButton, OpenButton, RetryButton: TBitmapButton;
  FolderBox: TNewEdit;
  DesktopBox, HrimthurBox: TNewCheckBox;
  ErrorLabel: TNewStaticText;
  StatusText: TLabel;
  BarFill: TPanel;
  FrameTimer: Longword;
  Frame: Integer;
  Hopping: Boolean;
  PrepareError: String;

{ Extracted up front: taking a file out of the archive while Setup is installing from it fails. }
function Art(Name: String): String;
begin
  Result := ExpandConstant('{tmp}\') + Name;
end;

function NewScreen(): TPanel;
begin
  Result := TPanel.Create(WizardForm);
  Result.Parent := WizardForm;
  Result.SetBounds(0, 0, WizardForm.ClientWidth, WizardForm.ClientHeight);
  Result.Anchors := [akLeft, akTop, akRight, akBottom];
  Result.BevelOuter := bvNone;
  Result.StyleElements := [];
  Result.ParentBackground := False;
  Result.Color := Card;
  Result.Visible := False;
end;

function NewText(Screen: TPanel; Text: String; Top, Height, Size: Integer; Color: TColor; Bold: Boolean): TLabel;
begin
  Result := TLabel.Create(WizardForm);
  Result.Parent := Screen;
  Result.StyleElements := [];
  Result.AutoSize := False;
  Result.WordWrap := True;
  Result.Alignment := taCenter;
  Result.Transparent := True;
  Result.SetBounds(ScaleX(50), ScaleY(Top), ScaleX(360), ScaleY(Height));
  Result.Font.Color := Color;
  Result.Font.Size := Size;
  if Bold then Result.Font.Style := [fsBold];
  Result.Caption := Text;
end;

function NewButton(Screen: TPanel; Caption, Image: String; Top: Integer; OnClick: TNotifyEvent): TBitmapButton;
begin
  Result := TBitmapButton.Create(WizardForm);
  Result.Parent := Screen;
  Result.SetBounds(ScaleX(115), ScaleY(Top), ScaleX(230), ScaleY(44));
  Result.BackColor := Card;
  Result.Stretch := True;
  Result.PngImage.LoadFromFile(Art(Image));
  Result.Caption := Caption;
  Result.Cursor := crHand;
  Result.OnClick := OnClick;
end;

function NewPicture(Screen: TPanel; Image: String; Left, Top, Width, Height: Integer): TBitmapImage;
begin
  Result := TBitmapImage.Create(WizardForm);
  Result.Parent := Screen;
  Result.SetBounds(ScaleX(Left), ScaleY(Top), ScaleX(Width), ScaleY(Height));
  Result.BackColor := clNone;
  Result.Stretch := True;
  Result.PngImage.LoadFromFile(Art(Image));
end;

{ A link is a small focusable button, so Tab, Space and Enter reach it. }
function NewLink(Screen: TPanel; Caption, Image: String; Left, Top: Integer; OnClick: TNotifyEvent): TBitmapButton;
begin
  Result := NewButton(Screen, Caption, Image, Top, OnClick);
  Result.SetBounds(ScaleX(Left), ScaleY(Top), ScaleX(60), ScaleY(20));
end;

procedure StopFrames();
begin
  if FrameTimer <> 0 then KillTimer(0, FrameTimer);
  FrameTimer := 0;
end;

procedure NextFrame(Wnd: HWND; Msg: Cardinal; Id: Longword; Time: Cardinal);
begin
  Frame := Frame + 1;
  if Hopping then
  begin
    if Frame > 6 then StopFrames()
    else DoneMark.PngImage.LoadFromFile(Art(Format('hop%d.png', [Frame])));
  end
  else
    InstallMark.PngImage.LoadFromFile(Art(Format('spin%.2d.png', [Frame mod 24])));
end;

procedure StartFrames(Hop: Boolean; Interval: Integer);
begin
  StopFrames();
  Hopping := Hop;
  Frame := 0;
  if Motion then FrameTimer := SetTimer(0, 0, Interval, CreateCallback(@NextFrame));
end;

procedure ShowScreen(Screen: TPanel);
var
  Standard: Boolean;
begin
  HomeScreen.Visible := Screen = HomeScreen;
  OptionsScreen.Visible := Screen = OptionsScreen;
  InstallScreen.Visible := Screen = InstallScreen;
  DoneScreen.Visible := Screen = DoneScreen;
  ErrorScreen.Visible := Screen = ErrorScreen;
  Standard := Screen = nil;
  WizardForm.OuterNotebook.Visible := Standard;
  if Standard then
  begin
    WizardForm.CancelButton.TabStop := True;
    exit;
  end;
  WizardForm.NextButton.Visible := False;
  WizardForm.BackButton.Visible := False;
  { Cancel stays, covered by the panel: without it Setup ignores the title bar's close
    button and Escape. It only leaves the Tab order. }
  WizardForm.CancelButton.TabStop := False;
  Screen.BringToFront;
end;

procedure StartInstall(Sender: TObject);
begin
  WizardForm.DirEdit.Text := FolderBox.Text;
  WizardForm.NextButton.OnClick(WizardForm.NextButton);
end;

procedure OpenOptions(Sender: TObject);
begin
  ShowScreen(OptionsScreen);
  FolderBox.SelStart := 0;
  WizardForm.ActiveControl := OptionsInstallButton;
end;

procedure CloseOptions(Sender: TObject);
begin
  ShowScreen(HomeScreen);
  WizardForm.ActiveControl := InstallButton;
end;

procedure ShowLicense(Sender: TObject);
var
  ExitCode: Integer;
begin
  ExtractTemporaryFile('LICENSE.txt');
  Exec(ExpandConstant('{sys}\notepad.exe'), ExpandConstant('"{tmp}\LICENSE.txt"'), '', SW_SHOWNORMAL, ewNoWait, ExitCode);
end;

procedure ChooseFolder(Sender: TObject);
var
  Folder: String;
begin
  Folder := FolderBox.Text;
  if BrowseForFolder('Choose the folder to install Muninn into.', Folder, True) then
  begin
    if CompareText(ExtractFileName(Folder), 'Muninn') <> 0 then Folder := AddBackslash(Folder) + 'Muninn';
    FolderBox.Text := Folder;
  end;
end;

{ Back lands on the tasks page, which moves forward again by itself; without tasks it
  lands on the first page and installation is started from there. }
procedure TryAgain(Sender: TObject);
begin
  WizardForm.BackButton.OnClick(WizardForm.BackButton);
  if WizardForm.CurPageID = wpSelectDir then StartInstall(Sender);
end;

procedure ShowLog(Sender: TObject);
var
  ExitCode: Integer;
begin
  Exec(ExpandConstant('{sys}\notepad.exe'), '"' + ExpandConstant('{log}') + '"', '', SW_SHOWNORMAL, ewNoWait, ExitCode);
end;

procedure CancelSetup(Sender: TObject);
begin
  WizardForm.Close;
end;

procedure FinishSetup(Open: Boolean);
begin
  if WizardForm.RunList.Items.Count > 0 then WizardForm.RunList.Checked[0] := Open;
  WizardForm.NextButton.OnClick(WizardForm.NextButton);
end;

procedure OpenMuninn(Sender: TObject);
begin
  FinishSetup(True);
end;

procedure FinishWithoutOpening(Sender: TObject);
begin
  FinishSetup(False);
end;

function NewPlainButton(Screen: TPanel; Caption: String; Left, Top, Width: Integer; OnClick: TNotifyEvent): TNewButton;
begin
  Result := TNewButton.Create(WizardForm);
  Result.Parent := Screen;
  Result.SetBounds(ScaleX(Left), ScaleY(Top), ScaleX(Width), ScaleY(28));
  Result.Caption := Caption;
  Result.OnClick := OnClick;
end;

procedure BuildScreens();
var
  Note: TLabel;
  TrackPanel: TPanel;
begin
  ExtractTemporaryFiles('{tmp}\*.png');
  WizardForm.ClientWidth := ScaleX(460);
  WizardForm.ClientHeight := ScaleY(420);

  HomeScreen := NewScreen();
  NewPicture(HomeScreen, 'wordmark.png', 80, 92, 300, 89);
  InstallButton := NewButton(HomeScreen, 'Install Muninn', 'btn-install.png', 232, @StartInstall);
  NewLink(HomeScreen, 'Options', 'link-options.png', 200, 290, @OpenOptions);
  Note := NewText(HomeScreen, 'Installs for you only, no admin needed  -', 388, 20, 8, Faint, False);
  Note.Alignment := taRightJustify;
  Note.SetBounds(ScaleX(40), ScaleY(389), ScaleX(264), ScaleY(18));
  NewLink(HomeScreen, 'License', 'link-license.png', 304, 387, @ShowLicense);

  OptionsScreen := NewScreen();
  NewText(OptionsScreen, 'Options', 34, 30, 14, Ink, True);
  Note := NewText(OptionsScreen, 'Install to', 86, 18, 8, Faint, False);
  Note.Alignment := taLeftJustify;
  FolderBox := TNewEdit.Create(WizardForm);
  FolderBox.Parent := OptionsScreen;
  FolderBox.SetBounds(ScaleX(50), ScaleY(106), ScaleX(280), ScaleY(24));
  FolderBox.Text := WizardForm.DirEdit.Text;
  NewPlainButton(OptionsScreen, 'Change', 338, 104, 72, @ChooseFolder);
  if ShouldOfferDesktopShortcut() then
  begin
    DesktopBox := TNewCheckBox.Create(WizardForm);
    DesktopBox.Parent := OptionsScreen;
    DesktopBox.SetBounds(ScaleX(50), ScaleY(148), ScaleX(360), ScaleY(22));
    DesktopBox.Caption := 'Desktop shortcut';
    DesktopBox.Checked := Pos('desktopicon', Lowercase(ExpandConstant('{param:TASKS|}'))) > 0;
  end;
#ifdef HrimthurTest
  if OfferHrimthur() then
  begin
    HrimthurBox := TNewCheckBox.Create(WizardForm);
    HrimthurBox.Parent := OptionsScreen;
    HrimthurBox.SetBounds(ScaleX(50), ScaleY(180), ScaleX(360), ScaleY(22));
    HrimthurBox.Caption := 'No yellow capture border (Windows 11)';
    Note := NewText(OptionsScreen, 'Adds Hrimthur: trusts a self-signed certificate on this PC for all users. ' +
      'Asks for administrator approval; Windows asks separately about the border.', 204, 48, 8, Faint, False);
    Note.Alignment := taLeftJustify;
    Note.SetBounds(ScaleX(68), ScaleY(204), ScaleX(342), ScaleY(48));
  end
  else if not CompatibleHost then
  begin
    Note := NewText(OptionsScreen, HrimthurUnavailableNote(), 184, 72, 8, Faint, False);
    Note.Alignment := taLeftJustify;
  end;
#endif
  OptionsInstallButton := NewButton(OptionsScreen, 'Install Muninn', 'btn-install.png', 296, @StartInstall);
  NewLink(OptionsScreen, 'Back', 'link-back.png', 200, 354, @CloseOptions);

  InstallScreen := NewScreen();
  InstallMark := NewPicture(InstallScreen, 'spin00.png', 178, 76, 104, 104);
  NewText(InstallScreen, 'Installing', 198, 30, 14, Ink, True);
  StatusText := NewText(InstallScreen, '', 232, 20, 9, Soft, False);
  TrackPanel := NewScreen();
  TrackPanel.Parent := InstallScreen;
  TrackPanel.Anchors := [akLeft, akTop];
  TrackPanel.SetBounds(ScaleX(135), ScaleY(264), ScaleX(190), ScaleY(4));
  TrackPanel.Color := Track;
  TrackPanel.Visible := True;
  BarFill := NewScreen();
  BarFill.Parent := TrackPanel;
  BarFill.Anchors := [akLeft, akTop];
  BarFill.SetBounds(0, 0, 0, ScaleY(4));
  BarFill.Color := Violet;
  BarFill.Visible := True;

  DoneScreen := NewScreen();
  DoneMark := NewPicture(DoneScreen, 'hop0.png', 178, 72, 104, 104);
  NewText(DoneScreen, 'Muninn is ready', 194, 30, 14, Ink, True);
  if ExistingInstall then
    NewText(DoneScreen, 'Your clips and settings are as you left them.', 230, 40, 9, Soft, False)
  else
    NewText(DoneScreen, 'It lives in your tray. Alt+F10 saves the last moments.', 230, 40, 9, Soft, False);
  OpenButton := NewButton(DoneScreen, 'Open Muninn', 'btn-open.png', 288, @OpenMuninn);
  NewLink(DoneScreen, 'Close', 'link-close.png', 200, 346, @FinishWithoutOpening);

  ErrorScreen := NewScreen();
  NewPicture(ErrorScreen, 'failed.png', 178, 40, 104, 104);
  NewText(ErrorScreen, 'Couldn''t install', 160, 30, 14, Ink, True);
  ErrorLabel := TNewStaticText.Create(WizardForm);
  ErrorLabel.Parent := ErrorScreen;
  ErrorLabel.StyleElements := [];
  ErrorLabel.AutoSize := False;
  ErrorLabel.WordWrap := True;
  ErrorLabel.Font.Color := Soft;
  ErrorLabel.Color := Card;
  ErrorLabel.SetBounds(ScaleX(50), ScaleY(194), ScaleX(360), ScaleY(92));
  RetryButton := NewButton(ErrorScreen, 'Try again', 'btn-retry.png', 296, @TryAgain);
  NewPlainButton(ErrorScreen, 'Show log', 135, 358, 90, @ShowLog);
  NewPlainButton(ErrorScreen, 'Cancel', 235, 358, 90, @CancelSetup);
end;

procedure InitializeWizard();
var
  Contrast: THighContrast;
  Animations: Integer;
begin
  if WizardSilent then exit;
  Contrast.Size := SizeOf(Contrast);
  if (HighContrastInfo($42, Contrast.Size, Contrast, 0) <> 0) and ((Contrast.Flags and 1) <> 0) then exit;
  Motion := (AnimationInfo($1042, 0, Animations, 0) = 0) or (Animations <> 0);
  BuildScreens();
  CustomUi := True;
end;

procedure DeinitializeSetup();
begin
  StopFrames();
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
begin
  if not CustomUi or (MaxProgress <= 0) then exit;
  StatusText.Caption := WizardForm.StatusLabel.Caption;
  { Both values can be large; divide first so the product stays in range. }
  BarFill.Width := (CurProgress div ((MaxProgress div 1000) + 1)) * ScaleX(190) div (MaxProgress div ((MaxProgress div 1000) + 1));
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := CustomUi and ((PageID = wpLicense) or (PageID = wpReady));
end;

procedure CurPageChanged(CurPageID: Integer);
begin
#ifdef HrimthurTest
  AddReadyNote(CurPageID);
#endif
  if not CustomUi then exit;
  StopFrames();
  if CurPageID = wpSelectTasks then
  begin
    { The task list is only filled once this page is visited, so the options screen's
      choices are applied here and the page is left again without being shown. }
    if (DesktopBox <> nil) and DesktopBox.Checked then WizardSelectTasks('desktopicon')
    else if DesktopBox <> nil then WizardSelectTasks('!desktopicon');
#ifdef HrimthurTest
    if (HrimthurBox <> nil) and HrimthurBox.Checked then WizardSelectTasks('hrimthur')
    else if HrimthurBox <> nil then WizardSelectTasks('!hrimthur');
#endif
    WizardForm.NextButton.OnClick(WizardForm.NextButton);
  end
  else if CurPageID = wpSelectDir then
  begin
    ShowScreen(HomeScreen);
    WizardForm.ActiveControl := InstallButton;
  end
  else if CurPageID = wpInstalling then
  begin
    ShowScreen(InstallScreen);
    StartFrames(False, 83);
  end
  else if (CurPageID = wpPreparing) and (PrepareError <> '') then
  begin
    ErrorLabel.Caption := PrepareError;
    ShowScreen(ErrorScreen);
    WizardForm.ActiveControl := RetryButton;
  end
  else if (CurPageID = wpFinished) and not WizardForm.YesRadio.Visible then
  begin
    ShowScreen(DoneScreen);
    WizardForm.ActiveControl := OpenButton;
    StartFrames(True, 60);
  end
  else
    ShowScreen(nil);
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

{ The capture hook stays loaded in a game after Muninn has closed. Windows will not
  overwrite a loaded file but will move it, so move it out of the installation first.
  Nothing is left inside the folder, which older update workers would reject. }
procedure MoveLockedFileAside;
var
  Target, Folder, Name: String;
begin
  Target := ExpandConstant(CurrentFileName);
  if not FileExists(Target) or DeleteFile(Target) then exit;
  Folder := ExpandConstant('{localappdata}\Muninn\updates\locked');
  ForceDirectories(Folder);
  Name := GetDateTimeString('yyyymmddhhnnss', #0, #0) + '-' + IntToStr(Random(1000000)) + '-' + ExtractFileName(Target);
  { Across drives Windows copies instead, reports success and leaves the loaded file behind. }
  if RenameFile(Target, Folder + '\' + Name) and not FileExists(Target) then exit;
  { Installed on another drive: park it beside the installation folder instead. }
  if not RenameFile(Target, ExtractFileDir(RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) + '\Muninn-locked-' + Name) then
    Log('Could not move a loaded file aside: ' + Target);
end;

function InstallBlock(): String;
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

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  PrepareError := InstallBlock();
  Result := PrepareError;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  OldExe, NewExe, OldCommand, NewCommand: String;
  RepairExit: Integer;
#ifdef HrimthurTest
  AddOnResult: Integer;
#endif
begin
  if CurStep <> ssPostInstall then exit;
  NewExe := ExpandConstant('{app}\Muninn.exe');
  if not RegQueryStringValue(HKCU, InstallKey, 'Executable', OldExe) then OldExe := '';
  if not RegWriteStringValue(HKCU, InstallKey, 'Executable', NewExe) then
    RaiseException('Could not register the Muninn installation.');
#ifdef HrimthurTest
  if OfferHrimthur() and WizardIsTaskSelected('hrimthur') then
    if not Exec(NewExe, '--install-hrimthur', ExpandConstant('{app}'), SW_SHOWNORMAL, ewWaitUntilTerminated, AddOnResult) then
      MsgBox('Muninn is installed. To retry Hrimthur, open Capture & displays in Settings.', mbInformation, MB_OK);
#endif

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
  { A manual repair verifies the new installation before the Finish page
    can launch it. The OTA worker owns its own pending marker. }
  if (ExpandConstant('{param:QCUPDATE|}') = '') and
     FileExists(ExpandConstant('{localappdata}\Muninn\updates\pending')) then
  begin
    ExtractTemporaryFile('PersonalInstall.ps1');
    if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      ExpandConstant('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{tmp}\PersonalInstall.ps1" -ConfirmVersion {#AppVersion}'),
      ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, RepairExit) or (RepairExit <> 0) then
      Log('The interrupted update could not be verified. Recovery files were retained.');
  end;
end;

#ifdef HrimthurTest
{ Setup evaluates [UninstallRun] checks while saving the uninstall log.
  Only the running uninstaller knows its silent mode. Keep registration
  until the installed app has checked whether Hrimthur is present. }
function RemoveOwnedHrimthur(Exe: String): Boolean;
var
  Receipt, Owner, OwnerExe, Helper: String;
  ExitCode, Separator: Integer;
  Locked: TFileStream;
begin
  Result := True;
  if not RegValueExists(HKLM64, 'SOFTWARE\Muninn\Hrimthur', 'OwnerAndHash') then exit;
  Result := False;
  if not RegQueryStringValue(HKLM64, 'SOFTWARE\Muninn\Hrimthur', 'OwnerAndHash', Receipt) then exit;
  Separator := Pos('/', Receipt);
  if (Separator < 5) or (Length(Receipt) <> Separator + 64) then exit;
  Owner := Copy(Receipt, 1, Separator - 1);
  { An installation in another Windows account must keep its package and trust. }
  if not RegQueryStringValue(HKU64, Owner + '\' + InstallKey, 'Executable', OwnerExe) or
     (CompareText(OwnerExe, Exe) <> 0) then
  begin
    Result := True;
    exit;
  end;
  Helper := ExpandConstant('{app}\Hrimthur\Muninn.Hrimthur.exe');
  if not FileExists(Helper) then exit;
  try
    Locked := TFileStream.Create(Helper, fmOpenRead or fmShareDenyWrite);
    try
      if CompareText(GetSHA256OfFile(Helper), '{#GetSHA256OfFile(SourceDir + "\Hrimthur\Muninn.Hrimthur.exe")}') <> 0 then exit;
      if not ShellExec('runas', Helper, '--remove ' + Owner + ' 0', ExpandConstant('{sys}'),
                       SW_SHOWNORMAL, ewWaitUntilTerminated, ExitCode) then exit;
      Result := (ExitCode = 0) and not RegValueExists(HKLM64, 'SOFTWARE\Muninn\Hrimthur', 'OwnerAndHash');
    finally
      Locked.Free;
    end;
  except
    Log('Hrimthur cleanup failed: ' + GetExceptionMessage());
  end;
end;
#endif

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Exe, InstalledExe, Command: String;
#ifdef HrimthurTest
  ExitCode: Integer;
#endif
begin
  if CurUninstallStep <> usUninstall then exit;
  Exe := ExpandConstant('{app}\Muninn.exe');
  if RegQueryStringValue(HKCU, InstallKey, 'Executable', InstalledExe) and (CompareText(InstalledExe, Exe) = 0) then
  begin
#ifdef HrimthurTest
    if FileExists(Exe) then
      Exec(Exe, '--quit', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ExitCode);
    if not RemoveOwnedHrimthur(Exe) then
    begin
      Log('Uninstall stopped. Hrimthur cleanup was not confirmed.');
      if not UninstallSilent then
        MsgBox('Muninn was kept because Hrimthur removal could not be confirmed. Retry with administrator approval from the original Windows account. If files are missing, reinstall Muninn first.', mbError, MB_OK);
      Abort;
    end;
    if RegQueryStringValue(HKCU, RunKey, 'Muninn Hrimthur Cleanup', Command) and
       (CompareText(Command, ExpandConstant('"{localappdata}\Muninn.Hrimthur.Cleanup.exe" --check')) = 0) then
      RegDeleteValue(HKCU, RunKey, 'Muninn Hrimthur Cleanup');
#endif
    RegDeleteValue(HKCU, InstallKey, 'Executable');
    RegDeleteKeyIfEmpty(HKCU, InstallKey);
  end;
  if RegQueryStringValue(HKCU, RunKey, RunValue, Command) and
     (CompareText(Command, StartupCommand(Exe)) = 0) then
    RegDeleteValue(HKCU, RunKey, RunValue);
end;
