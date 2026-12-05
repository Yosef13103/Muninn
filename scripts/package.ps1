<#
.SYNOPSIS
    Builds an installer and portable zip for the explicitly selected profile: QuickClip into .\publish
    (-Upstream) or Muninn into .\publish-personal (-Personal). The profile's version comes from
    src\QuickClip\QuickClip.csproj. The Muninn installer step is currently blocked in
    installer\QuickClip.Personal.iss, so -Personal fails there after writing the portable zip.

.DESCRIPTION
    The app is published self-contained, so neither needs .NET installed. Needs the tools from
    scripts\get-deps.ps1 (FFmpeg, libmpv, Inno Setup) and Visual Studio's C++ tools for the recording engine.
#>
param([switch]$Upstream, [switch]$Personal, [string]$FixtureVersion, [string]$ObsRuntimeSource, [switch]$PortableOnly)

# Keep SDK first-run initialization from modifying the Windows user PATH.
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$hostUserPath = [Environment]::GetEnvironmentVariable('Path', 'User')
if ($hostUserPath.Length -ge 8192 -or $hostUserPath -match '(?i)(?:QuickClip|Muninn|\\Temp\\)[^;]*\\\.dotnet\\tools(?:;|$)') {
    throw 'Unsafe persistent user PATH; stop and report environment drift before running .NET.'
}

$ErrorActionPreference = 'Stop'
if ($PortableOnly -and !$Personal) { throw 'PortableOnly requires the Personal profile.' } 
if ($Upstream -eq $Personal) {
    throw 'Select exactly one packaging profile with -Upstream or -Personal.'
}
$root = Split-Path -Parent $PSScriptRoot
$csproj = Join-Path $root 'src\QuickClip\QuickClip.csproj'
$iscc = Join-Path $root 'deps\innosetup\ISCC.exe'

$versionMatch = if ($Personal) { "== 'Personal'" } else { "!= 'Personal'" }
$version = (Select-Xml -Path $csproj -XPath "//Version[contains(@Condition, `"$versionMatch`")]").Node.InnerText
if ($FixtureVersion) {
    if (!$Personal -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $FixtureVersion -notmatch '^\d+\.\d+\.\d+$' -or [version]$FixtureVersion -le [version]'1.2.0') {
        throw 'Fixture version overrides are restricted to a disposable hosted Personal upgrade test.'
    }
    $version = $FixtureVersion
}
if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)(?:-(.+))?$') { throw "Unexpected version '$version' in QuickClip.csproj" }
$numeric = "$($Matches[1]).$($Matches[2]).$($Matches[3]).0"
$display = "$($Matches[1]).$($Matches[2])" + $(if ([int]$Matches[3] -gt 0) { ".$($Matches[3])" } else { '' }) +
    $(if ($Matches[4]) { ' ' + $Matches[4].Replace('.', ' ') } else { '' })

if ($PortableOnly -and !(Test-Path (Join-Path $root 'deps\ffmpeg\ffmpeg.exe'))) { throw 'Prepare the pinned dependencies before packaging.' }
if (!$PortableOnly -and (-not (Test-Path $iscc) -or -not (Test-Path (Join-Path $root 'deps\ffmpeg\ffmpeg.exe')))) {
    & (Join-Path $PSScriptRoot 'get-deps.ps1')
}

$profile = if ($Personal) { 'Personal' } else { 'Upstream' }
$name = if ($Personal) { 'Muninn' } else { 'QuickClip' }
$installer = if ($Personal) { 'QuickClip.Personal.iss' } else { 'QuickClip.iss' }
$out = if ($Personal) { Join-Path $root 'publish-personal' } else { Join-Path $root 'publish' }
if (Test-Path -LiteralPath $out) {
    throw "Packaging output already exists: $out. Move it before rebuilding."
}
$app = Join-Path $out $name

if ($Personal) {
    if (!$ObsRuntimeSource) { $ObsRuntimeSource = Join-Path $root 'deps\obs-32.2.2' }
    if (!(Test-Path -LiteralPath $ObsRuntimeSource -PathType Container)) {
        throw 'Personal packaging requires the official pinned OBS 32.2.2 payload. Supply -ObsRuntimeSource.'
    }
}

Write-Host "Building $name $version ($display)..."
dotnet publish $csproj -c Release -r win-x64 --self-contained true -o $app "-p:QuickClipProfile=$profile" "-p:Version=$version" -p:RequireCaptureEngine=true -p:DebugType=none -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
foreach ($required in ($name + '.exe'), 'QuickClipCapture.dll', 'libmpv-2.dll', 'ffmpeg\ffmpeg.exe') {
    if (-not (Test-Path (Join-Path $app $required))) { throw "The build is missing $required." }
}

if ($Personal) {
    $obs = Join-Path $app 'obs-trial'
    & (Join-Path $PSScriptRoot 'stage-obs-runtime.ps1') -Source $ObsRuntimeSource -Destination (Join-Path $obs 'runtime')
    $obsProject = Join-Path $root 'src\QuickClip.ObsHost\QuickClip.ObsHost.csproj'
    $obsHost = Join-Path $obs 'host'
    dotnet publish $obsProject -c Release -r win-x64 --self-contained true -o $obsHost -p:DebugType=none -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Bundled OBS host build failed.' }
    & (Join-Path $obsHost 'Muninn.ObsHost.exe') --bundled-obs-preflight
    if ($LASTEXITCODE -ne 0) { throw 'Bundled OBS host rejected the staged payload.' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'obs-runtime-32.2.2.json') -Destination $obs
    Copy-Item -LiteralPath (Join-Path $root 'docs\obs-bundled-runtime.md') -Destination $obs
}

if ($Personal -and $PortableOnly) {
    @(
        '@echo off',
        'setlocal',
        'set "MUNINN_DATA_DIR=%~dp0Data"',
        'set "QUICKCLIP_PERSONAL_DATA_DIR="',
        'set "QUICKCLIP_CI=0"',
        'set "QUICKCLIP_OBS_TRIAL=0"',
        '"%~dp0Muninn.exe" --native-ui'
    ) | Set-Content -LiteralPath (Join-Path $app 'Launch-Muninn-Portable.cmd') -Encoding ASCII
    @(
        'Muninn portable test package',
        'Extract the entire archive into a writable folder, then run Launch-Muninn-Portable.cmd.',
        'The launcher keeps settings, cache and recordings in the Data folder beside the application.',
        'Do not launch Muninn.exe directly for an isolated portable test.',
        'No installer or automatic migration is included. Do not overwrite an installed copy.'
    ) | Set-Content -LiteralPath (Join-Path $app 'PORTABLE-README.txt') -Encoding UTF8
}
$zip = Join-Path $out "$name-$version-win-x64.zip"
Write-Host 'Packing the portable zip...'
tar -a -c -f $zip -C $out $name
if ($LASTEXITCODE -ne 0) { throw 'Creating the zip failed.' }

if ($PortableOnly) {
    if ([Environment]::GetEnvironmentVariable('Path', 'User') -cne $hostUserPath) {
        throw 'Persistent user PATH changed during packaging; do not distribute this build.'
    }
    Write-Host ("Portable package SHA256: " + (Get-FileHash -LiteralPath $zip).Hash)
    return
}

if ($Personal) {
    # This inventory lets a subsequent updater back up the installed application files
    # without walking unrelated directories or including portable user data.
    Get-ChildItem -LiteralPath $app -File -Recurse | ForEach-Object {
        $_.FullName.Substring($app.Length + 1)
    } | Sort-Object | Set-Content -LiteralPath (Join-Path $app 'quickclip-install-files.txt') -Encoding utf8
}

Write-Host 'Building the installer...'
& $iscc /Q "/DAppVersion=$version" "/DNumericVersion=$numeric" "/DDisplayVersion=$display" "/DSourceDir=$app" "/DOutputDir=$out" (Join-Path (Join-Path $root 'installer') $installer)
if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed.' }

Get-ChildItem $out -File | ForEach-Object {
    '{0}  {1,8:N1} MB  sha256 {2}' -f $_.Name, ($_.Length / 1MB), (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
