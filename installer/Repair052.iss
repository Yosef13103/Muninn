; One-time offline rescue for installs blocked by the original 0.5.2 updater.
; No new installation identity, scheduled task, privilege elevation or download.
#ifndef OfficialSetup
  #error Supply the original Muninn-0.5.2-setup.exe from GitHub
#endif
#if LowerCase(GetSHA256OfFile(OfficialSetup)) != "65c5307d9e8b216d6ce00faeb88cc5c59aaeeb561f49249f00d09391d181d3bc"
  #error Unexpected Muninn 0.5.2 installer
#endif
[Setup]
AppName=Muninn Update Repair
AppVersion=0.5.2
AppPublisher=Yosef13103
SetupIconFile=..\src\Muninn\Assets\Muninn.ico
OutputDir={#OutputDir}
OutputBaseFilename=Muninn-0.5.2-repair
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19045
SetupMutex=Local\Muninn.Repair052
CreateAppDir=no
Uninstallable=no
CloseApplications=no
RestartApplications=no
Compression=none
WizardStyle=modern
DisableWelcomePage=no
DisableReadyPage=yes

[Messages]
WelcomeLabel1=Repair an interrupted Muninn update
WelcomeLabel2=Close Muninn and any other Muninn Setup windows first.%n%nThis tool reruns the original 0.5.2 installer for the current Windows account and checks the installation before clearing the interruption. It keeps the backup, settings and clips. It does not install certificate trust.%n%nChoose Next to repair.
FinishedHeadingLabel=Muninn 0.5.2 repaired
FinishedLabel=Open Muninn from the Start menu. Your previous installation backup has been kept.

[Files]
Source: "..\src\Muninn\Updates\PersonalInstall.ps1"; Flags: dontcopy
Source: "{#OfficialSetup}"; DestName: "Muninn-0.5.2-setup.exe"; Flags: dontcopy

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := 'Close Muninn and Setup before trying again.';
  if CheckForMutexes('Local\Muninn.Setup,Local\Muninn.Instance') then exit;
  Result := 'Repair could not finish. Keep the backup and update files. Send the error message to Muninn support.';
  ExtractTemporaryFile('PersonalInstall.ps1');
  ExtractTemporaryFile('Muninn-0.5.2-setup.exe');
  if Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    ExpandConstant('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{tmp}\PersonalInstall.ps1" -ConfirmVersion 0.5.2 -RepairSetup "{tmp}\Muninn-0.5.2-setup.exe"'),
    ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
    Result := '';
end;
