<#
.SYNOPSIS
    Builds an installer and portable zip for the explicitly selected profile: QuickClip into .\publish
    (-Upstream) or Muninn into .\publish-personal (-Personal). The profile's version comes from
    src\Muninn\Muninn.csproj. The Muninn installer step is currently blocked in
    installer\Muninn.Personal.iss, so local -Personal requires -PortableOnly until the identity gate is resolved.

.DESCRIPTION
    The app is published self-contained, so neither needs .NET installed. Needs the tools from
    scripts\get-deps.ps1 (FFmpeg, libmpv, Inno Setup) and Visual Studio's C++ tools for the recording engine.
.PARAMETER LocalPortableRun
    Existing checkout-local evidence run under .quickclip-local/agent. A new portable directory holds the output.
#>
param([switch]$Upstream, [switch]$Personal, [string]$FixtureVersion, [string]$ObsRuntimeSource, [switch]$PortableOnly,
      [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z')][string]$LocalPortableRun)

# Keep SDK first-run initialization from modifying the Windows user PATH.
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$hostUserPath = [Environment]::GetEnvironmentVariable('Path', 'User')
if ($hostUserPath.Length -ge 8192 -or $hostUserPath -match '(?i)(?:QuickClip|Muninn|\\Temp\\)[^;]*\\\.dotnet\\tools(?:;|$)') {
    throw 'Unsafe persistent user PATH; stop and report environment drift before running .NET.'
}

$ErrorActionPreference = 'Stop'
if ($PortableOnly -and !$Personal) { throw 'PortableOnly requires the Personal profile.' }
if ($Upstream -eq $Personal) {
    throw 'Select exactly one packaging profile with -Upstream or -Personal.'
}
$root = (Get-Item -LiteralPath (Split-Path -Parent $PSScriptRoot)).FullName
. (Join-Path $PSScriptRoot 'package-payload.ps1')
$parent = Split-Path -Parent $root
$workspace = $null
for ($ancestor = $root; $ancestor; $ancestor = [IO.Path]::GetDirectoryName($ancestor)) {
    if (Test-Path -LiteralPath (Join-Path $ancestor 'WORKSPACE.md') -PathType Leaf) {
        $workspace = $ancestor
        break
    }
}
$local = $null -ne $workspace
if ($PSBoundParameters.ContainsKey('LocalPortableRun') -and
    (!$local -or !$Personal -or !$PortableOnly -or $env:GITHUB_ACTIONS -eq 'true' -or $FixtureVersion)) {
    throw 'LocalPortableRun requires local Personal PortableOnly packaging.'
}
$lease = $null
$previous = @{}
$environmentNames = @('DOTNET_ROOT','DOTNET_CLI_HOME','NUGET_PACKAGES','DOTNET_CLI_TELEMETRY_OPTOUT','MSBUILDDISABLENODEREUSE','DOTNET_CLI_USE_MSBUILD_SERVER','TEMP','TMP')
foreach ($variable in $environmentNames) { $previous[$variable] = [Environment]::GetEnvironmentVariable($variable,'Process') }
$dotnet = 'dotnet'
try {
if ($local) {
    $dev = Join-Path $workspace '2. Development'
    $branches = Join-Path $workspace '3. Branches'
    $shared = Join-Path $workspace '4. Shared'
    if ($root -ine $dev -and (Split-Path -Parent $root) -ine $branches) {
        throw 'Packaging requires the canonical dev checkout or an active registered development worktree.'
    }
    foreach ($entry in @($root,$parent,$workspace,$shared)) {
        if ((Get-Item -LiteralPath $entry -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Redirected packaging checkout or workspace.'
        }
    }
    $top = git -C $root rev-parse --show-toplevel
    if ($LASTEXITCODE -ne 0 -or $top.Replace('/','\') -ine $root) { throw 'Invalid packaging checkout.' }
    $common = git -C $root rev-parse --path-format=absolute --git-common-dir
    if ($LASTEXITCODE -ne 0 -or $common.Replace('/','\') -ine (Join-Path $dev '.git')) { throw 'Packaging checkout is not in the canonical development repository.' }
    $registered = @(git -C $dev -c core.quotePath=false worktree list --porcelain)
    if ($LASTEXITCODE -ne 0 -or $registered -notcontains ('worktree ' + $root.Replace('\','/'))) {
        throw 'Packaging checkout is not registered in the canonical development repository.'
    }
    if ($Personal -and !$PortableOnly) { throw 'Muninn installer identity remains release-gated. Use -Personal -PortableOnly for a DEV candidate.' }
    $hash = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($root.ToUpperInvariant()))).Replace('-','')
    $lease = [IO.File]::Open((Join-Path $shared "Locks\$hash.lock"),'OpenOrCreate','ReadWrite','None')
    if ($LocalPortableRun) {
        $run = $root
        foreach ($part in @('.quickclip-local','agent',$LocalPortableRun)) {
            $run = Join-Path $run $part
            $dir = Get-Item -LiteralPath $run -Force -ErrorAction Stop
            if (!$dir.PSIsContainer -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'Local portable evidence requires existing, unredirected directories.'
            }
        }
        $localOutput = Join-Path $run 'portable'
        git -C $root check-ignore -q -- "$localOutput/"
        if ($LASTEXITCODE -ne 0) { throw 'Local portable output must be ignored by Git.' }
        New-Item -ItemType Directory -Path $localOutput -ErrorAction Stop | Out-Null
    }
    $active = @(Get-Process -Name QuickClip,Muninn,Muninn.ObsHost -ErrorAction SilentlyContinue | Where-Object {$_.Path -and $_.Path.StartsWith($root+'\', [StringComparison]::OrdinalIgnoreCase)})
    if ($active) { throw 'Close the running checkout build normally before packaging.' }
    $recipe = (Get-FileHash -LiteralPath (Join-Path $root 'scripts\get-deps.ps1')).Hash
    $expectedRecipe = (Get-Content -LiteralPath (Join-Path $shared 'dependency-recipe.sha256') -Raw).Trim()
    if ($recipe -cne $expectedRecipe) { throw 'Dependency recipe differs from shared pinned inputs.' }
    $deps = Join-Path $shared 'Dependencies'
    foreach ($name in @('ffmpeg\ffmpeg.exe','ffmpeg\ffprobe.exe','ffmpeg-dev\lib\avcodec.lib','ffmpeg-dev\include\libavcodec\avcodec.h','libmpv-2.dll','innosetup\ISCC.exe')) {
        if (!(Test-Path -LiteralPath (Join-Path $deps $name) -PathType Leaf)) { throw "Missing pinned dependency: $name" }
    }
    $link = Join-Path $root 'deps'
    if (Test-Path -LiteralPath $link) {
        $item = Get-Item -LiteralPath $link -Force
        if ($item.LinkType -ne 'Junction' -or @($item.Target).Count -ne 1 -or ([IO.Path]::GetFullPath([string]$item.Target)).TrimEnd('\') -ine $deps.TrimEnd('\')) {
            throw 'Existing deps is not the verified workspace junction.'
        }
    } else { New-Item -ItemType Junction -Path $link -Target $deps | Out-Null }
    $dotnet = Join-Path $shared 'SDK\dotnet.exe'
    if (!(Test-Path -LiteralPath $dotnet -PathType Leaf)) { throw 'Pinned SDK unavailable.' }
    $scratch = Join-Path $workspace ('7. Evidence\package-run-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $scratch | Out-Null
    $env:TEMP = $env:TMP = (New-Item -ItemType Directory -Path (Join-Path $scratch 'tmp')).FullName
    $env:DOTNET_CLI_HOME = (New-Item -ItemType Directory -Path (Join-Path $scratch 'cli')).FullName
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
    $env:NUGET_PACKAGES = Join-Path $shared 'NuGet'
    if ($Personal -and !$ObsRuntimeSource) { $ObsRuntimeSource = Join-Path $deps 'obs-33.0.3' }
    if ($ObsRuntimeSource) {
        $ObsRuntimeSource = (Get-Item -LiteralPath $ObsRuntimeSource -ErrorAction Stop).FullName
        if (!$ObsRuntimeSource.StartsWith($workspace+'\', [StringComparison]::OrdinalIgnoreCase)) { throw 'OBS runtime source outside the workspace.' }
        for ($entry = $ObsRuntimeSource; $entry; $entry = [IO.Path]::GetDirectoryName($entry)) {
            if ((Get-Item -LiteralPath $entry -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected OBS runtime source.' }
        }
    }
}
$csproj = Join-Path $root 'src\Muninn\Muninn.csproj'
$iscc = Join-Path $root 'deps\innosetup\ISCC.exe'

$versionMatch = if ($Personal) { "== 'Personal'" } else { "!= 'Personal'" }
$version = (Select-Xml -Path $csproj -XPath "//Version[contains(@Condition, `"$versionMatch`")]").Node.InnerText
if ($FixtureVersion) {
    if (!$Personal -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $FixtureVersion -notmatch '^\d+\.\d+\.\d+$' -or [version]$FixtureVersion -le [version]'1.2.0') {
        throw 'Fixture version overrides are restricted to a disposable hosted Personal upgrade test.'
    }
    $version = $FixtureVersion
}
if ($version -notmatch '^(\d+)\.(\d+)\.(\d+)(?:-(.+))?$') { throw "Unexpected version '$version' in Muninn.csproj" }
$numeric = "$($Matches[1]).$($Matches[2]).$($Matches[3]).0"
$display = "$($Matches[1]).$($Matches[2])" + $(if ([int]$Matches[3] -gt 0) { ".$($Matches[3])" } else { '' }) +
    $(if ($Matches[4]) { ' ' + $Matches[4].Replace('.', ' ') } else { '' })

if ($PortableOnly -and !(Test-Path (Join-Path $root 'deps\ffmpeg\ffmpeg.exe'))) { throw 'Prepare the pinned dependencies before packaging.' }
if (!$PortableOnly -and (-not (Test-Path $iscc) -or -not (Test-Path (Join-Path $root 'deps\ffmpeg\ffmpeg.exe')))) {
    if ($local) { throw 'Pinned shared dependencies are incomplete; no automatic download in the local workspace.' }
    & (Join-Path $PSScriptRoot 'get-deps.ps1')
}

$profile = if ($Personal) { 'Personal' } else { 'Upstream' }
$name = if ($Personal) { 'Muninn' } else { 'QuickClip' }
$installer = if ($Personal) { 'Muninn.Personal.iss' } else { 'Muninn.iss' }
$out = if ($LocalPortableRun) { $localOutput } elseif ($Personal) { Join-Path $root 'publish-personal' } else { Join-Path $root 'publish' }
if (!$LocalPortableRun -and (Test-Path -LiteralPath $out)) {
    throw "Packaging output already exists: $out. Move it before rebuilding."
}
$app = Join-Path $out $name

if ($Personal) {
    if (!$ObsRuntimeSource) { $ObsRuntimeSource = Join-Path $root 'deps\obs-33.0.3' }
    if (!(Test-Path -LiteralPath $ObsRuntimeSource -PathType Container)) {
        throw 'Personal packaging requires the official pinned OBS 33.0.3 payload. Supply -ObsRuntimeSource.'
    }
}

Write-Host "Building $name $version ($display)..."
$restore = @()
if ($local) {
    & $dotnet restore $csproj -r win-x64 --source $env:NUGET_PACKAGES "-p:MuninnProfile=$profile" "-p:Version=$version" -p:SelfContained=true
    if ($LASTEXITCODE -ne 0) { throw 'Pinned offline app restore failed.' }
    $restore = @('--no-restore')
}
& $dotnet publish $csproj -c Release -r win-x64 --self-contained true -o $app @restore "-p:MuninnProfile=$profile" "-p:Version=$version" -p:RequireCaptureEngine=true -p:DebugType=none -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
foreach ($required in ($name + '.exe'), 'MuninnCapture.dll', 'libmpv-2.dll', 'ffmpeg\ffmpeg.exe') {
    if (-not (Test-Path (Join-Path $app $required))) { throw "The build is missing $required." }
}

if ($Personal) {
    # Omit SDK reference docs and linker inputs before creating the install manifest.
    foreach ($extra in 'onnxruntime.lib','onnxruntime_providers_shared.lib','Microsoft.Web.WebView2.Core.xml','Microsoft.Web.WebView2.WinForms.xml','Microsoft.Web.WebView2.Wpf.xml') {
        $path = Join-Path $app $extra
        if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -ErrorAction Stop }
    }
    $obs = Join-Path $app 'obs-trial'
    & (Join-Path $PSScriptRoot 'stage-obs-runtime.ps1') -Source $ObsRuntimeSource -Destination (Join-Path $obs 'runtime')
    $obsProject = Join-Path $root 'src\Muninn.ObsHost\Muninn.ObsHost.csproj'
    $obsHost = Join-Path $obs 'host'
    if ($local) {
        & $dotnet restore $obsProject -r win-x64 --source $env:NUGET_PACKAGES -p:SelfContained=true
        if ($LASTEXITCODE -ne 0) { throw 'Pinned offline OBS host restore failed.' }
    }
    & $dotnet publish $obsProject -c Release -r win-x64 --self-contained true -o $obsHost @restore -p:DebugType=none -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Bundled OBS host build failed.' }
    & (Join-Path $obsHost 'Muninn.ObsHost.exe') --bundled-obs-preflight
    if ($LASTEXITCODE -ne 0) { throw 'Bundled OBS host rejected the staged payload.' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'obs-runtime-33.0.3.json') -Destination $obs
    Copy-Item -LiteralPath (Join-Path $root 'licenses\obs-bundled-runtime.md') -Destination $obs
    Copy-Item -LiteralPath (Join-Path $root 'licenses\OBS-33.0.3-COPYING.txt') -Destination $obs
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
        'Muninn portable edition',
        'Extract the entire archive into a writable folder, then run Launch-Muninn-Portable.cmd.',
        'The launcher keeps settings, cache and recordings in the Data folder beside the application.',
        'Do not launch Muninn.exe directly to use portable storage.',
        'No installer or automatic migration is included. Do not overwrite an installed copy.'
    ) | Set-Content -LiteralPath (Join-Path $app 'PORTABLE-README.txt') -Encoding UTF8
}
if ($Personal) { Write-PersonalInstallInventory $app }
$pins = @(Get-PackagePayloadPins $app)
$zip = Join-Path $out "$name-$version-win-x64.zip"
Write-Host 'Packing the portable zip...'
tar -a -c -f $zip -C $out $name
if ($LASTEXITCODE -ne 0) { throw 'Creating the zip failed.' }
Assert-PortableArchive $zip $name $pins
$head = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Could not pin package source HEAD.' }
$manifest = [ordered]@{
    schema = 1
    profile = $profile
    version = $version
    sourceHead = $head.Trim()
    packagingRecipeSha256 = (Get-FileHash -LiteralPath $PSCommandPath).Hash.ToLowerInvariant()
    packagePayloadRecipeSha256 = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'package-payload.ps1')).Hash.ToLowerInvariant()
    dependencyRecipeSha256 = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'get-deps.ps1')).Hash.ToLowerInvariant()
    portable = [ordered]@{ name = (Split-Path -Leaf $zip); bytes = (Get-Item -LiteralPath $zip).Length; sha256 = (Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant() }
    files = $pins
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $out 'payload-manifest.json') -Encoding UTF8

if ($PortableOnly) {
    if ([Environment]::GetEnvironmentVariable('Path', 'User') -cne $hostUserPath) {
        throw 'Persistent user PATH changed during packaging; do not distribute this build.'
    }
    Write-Host ("Portable package SHA256: " + (Get-FileHash -LiteralPath $zip).Hash)
    return
}

Write-Host 'Building the installer...'
& $iscc /Q "/DAppVersion=$version" "/DNumericVersion=$numeric" "/DDisplayVersion=$display" "/DSourceDir=$app" "/DOutputDir=$out" (Join-Path (Join-Path $root 'installer') $installer)
if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed.' }

Get-ChildItem $out -File | ForEach-Object {
    '{0}  {1,8:N1} MB  sha256 {2}' -f $_.Name, ($_.Length / 1MB), (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}

} finally {
    foreach ($variable in $environmentNames) { [Environment]::SetEnvironmentVariable($variable,$previous[$variable],'Process') }
    if ($lease) { $lease.Dispose() }
    if ([Environment]::GetEnvironmentVariable('Path','User') -cne $hostUserPath) {
        throw 'Persistent user PATH changed during packaging; stop and report drift. Do not distribute this build.'
    }
}
