# Compile the offline Muninn installer with optional Hrimthur from a clean Personal publish.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishedApp,
    [Parameter(Mandatory)][string]$OutputDir,
    [Parameter(Mandatory)][string]$Iscc,
    [Parameter(Mandatory)][string]$Mt
)
$ErrorActionPreference='Stop'
$app=(Get-Item -LiteralPath $PublishedApp).FullName
$out=(Get-Item -LiteralPath $OutputDir).FullName
$root=Split-Path $PSScriptRoot
$version = (Select-Xml -Path "$root\src\Muninn\Muninn.csproj" -XPath "//Version[contains(@Condition, `"== 'Personal'`")]").Node.InnerText
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a stable Muninn version.' }
if(Test-Path -LiteralPath "$out\Muninn-$version-setup.exe"){ throw 'Choose an empty output location.' }
. "$PSScriptRoot\package-payload.ps1"
foreach($file in 'Muninn.exe','Muninn.dll','MuninnCapture.dll','libmpv-2.dll','ffmpeg\ffmpeg.exe',
    'Hrimthur\Muninn.Hrimthur.exe','Hrimthur\Muninn.Hrimthur.Cleanup.exe','ffmpeg\avcodec-63.dll','ffmpeg\avfilter-12.dll',
    'ffmpeg\avformat-63.dll','ffmpeg\avutil-61.dll','ffmpeg\swresample-7.dll','ffmpeg\swscale-10.dll',
    'obs-trial\host\Muninn.ObsHost.exe','obs-trial\obs-runtime-33.0.3.json','obs-trial\obs-bundled-runtime.md',
    'obs-trial\OBS-33.0.3-COPYING.txt','Hrimthur\Muninn.Hrimthur.msix','Hrimthur\app-48.png','Hrimthur\app-64.png'){
    if(!(Test-Path -LiteralPath "$app\$file" -PathType Leaf)){ throw "Missing $file" }
}
if((Get-Item -LiteralPath "$app\Muninn.exe").VersionInfo.FileVersion -ne "$version.0"){ throw 'Incorrect application version.' }
$manifest = "$out\HrimthurHelper.manifest"
& $Mt -nologo "-inputresource:$app\Hrimthur\Muninn.Hrimthur.exe;#1" "-out:$manifest"
if ($LASTEXITCODE) { throw 'Missing Hrimthur helper manifest.' }
$level = ([xml](Get-Content -LiteralPath $manifest -Raw)).assembly.trustInfo.security.requestedPrivileges.requestedExecutionLevel
if ($level.level -cne 'requireAdministrator' -or $level.uiAccess -cne 'false') { throw 'Incorrect Hrimthur helper execution level.' }
& $Mt -nologo "-inputresource:$app\Hrimthur\Muninn.Hrimthur.Cleanup.exe;#1" "-out:$out\Cleanup.manifest"
if ($LASTEXITCODE) { throw 'Missing Hrimthur cleanup manifest.' }
$cleanupLevel = ([xml](Get-Content "$out\Cleanup.manifest" -Raw)).assembly.trustInfo.security.requestedPrivileges.requestedExecutionLevel
if ($cleanupLevel.level -cne 'asInvoker' -or $cleanupLevel.uiAccess -cne 'false') { throw 'Incorrect cleanup execution level.' }
if([Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes("$app\Muninn.exe")).Contains('Muninn.Hrimthur')){
    throw 'The default launcher must use the regular application manifest.'
}
$privateHost = "$out\HrimthurHost.exe"
[IO.File]::Copy("$app\Muninn.exe", $privateHost, $false)
& $Mt -nologo -manifest "$out\Personal.manifest" "-outputresource:$privateHost;#1"
if($LASTEXITCODE -or ![Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($privateHost)).Contains('Muninn.Hrimthur')){
    throw 'Failed to embed the optional package identity.'
}
$pins=@(Get-PackagePayloadPins $app)
if($pins.path -match '^(web|Data|settings|clips|local|temp)/|\.(pfx|key|pdb|sqlite3|log)$|BorderLab'){ throw 'Unexpected payload.' }
Write-PersonalInstallInventory $app
Write-StandardInstallInventory $app "$out\standard-install-files.txt"
& $Iscc /Q /DMuninnInstallerAccepted=1 /DHrimthurTest=1 "/DHrimthurHost=$privateHost" "/DAppVersion=$version" "/DNumericVersion=$version.0" "/DDisplayVersion=$version" "/DSourceDir=$app" "/DOutputDir=$out" "$root\installer\Muninn.Personal.iss"
if($LASTEXITCODE){ throw "Installer build failed ($LASTEXITCODE)" }
Get-FileHash -LiteralPath "$out\Muninn-$version-setup.exe"
