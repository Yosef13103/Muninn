# Filesystem-only legacy protocol and transaction qualification.
# Never run the legacy worker entry point or real Inno setup on the owner account.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$WorkspaceRoot,
      [Parameter(Mandatory)][ValidatePattern('^migration-bridge-[a-z0-9-]+$')][string]$FixtureId)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3
$root = (Resolve-Path -LiteralPath $WorkspaceRoot).Path
# Read only the exact historical Git object; never execute from the retired checkout.
$legacyGit = Join-Path $root '1. Production\.git'
$legacyCommit = 'aa1d67604f02ccd07080226b33490b736a08f586'
$expectedBlob = '66cb94adf6844c4f5fe7370c3cd5aa5b4c34808d'
$expectedRaw = 'F5DA00BD2D12CD9518948D290AF270522C076FFE3A87ADBB56D89FBC9FEE9FA3'
$expectedWorker = '190B54342F902B07C6DF8696CB832A47042ECBAE2ED810A08F983FD7F5E4C614'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$hostUserPath = [Environment]::GetEnvironmentVariable('Path','User')
if ($hostUserPath.Length -ge 8192 -or $hostUserPath -match '(?i)(?:QuickClip|Muninn|\\Temp\\)[^;]*\\\.dotnet\\tools(?:;|$)') { throw 'Unsafe persistent user PATH.' }
$fixtureParent = Join-Path $root '5. Data\Fixtures'
$locks = Join-Path $root '4. Shared\Locks'
$fixture = Join-Path $fixtureParent $FixtureId
foreach ($path in @($root,$fixtureParent,$locks,$legacyGit)) {
    for ($entry = $path; $entry; $entry = [IO.Path]::GetDirectoryName($entry)) {
        if ((Get-Item -LiteralPath $entry -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Redirected fixture or donor location.'
        }
    }
}
if (Test-Path -LiteralPath $fixture) { throw 'Choose a new fixture ID.' }
# The synthetic process names deliberately match the old contract; exclude all other runtime users.
$lease = [IO.File]::Open((Join-Path $locks 'native-preview-runtime.lock'),'Open','ReadWrite','None')
try {
    if (Get-Process QuickClip,Muninn -ErrorAction SilentlyContinue) { throw 'Application runtime is occupied.' }
    $null = New-Item -ItemType Directory -Path $fixture
    $env:TEMP = $env:TMP = (New-Item -ItemType Directory -Path (Join-Path $fixture 'temp')).FullName
    $object = & git "--git-dir=$legacyGit" rev-parse "${legacyCommit}:src/QuickClip/Updates/PersonalInstall.ps1"
    if ($LASTEXITCODE -ne 0 -or $object -cne $expectedBlob) { throw 'Legacy donor blob differs.' }
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = (Get-Command git.exe -ErrorAction Stop).Source
    $start.Arguments = '--git-dir="' + $legacyGit + '" cat-file blob ' + $expectedBlob
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.CreateNoWindow = $true
    $process = [Diagnostics.Process]::Start($start)
    $memory = [IO.MemoryStream]::new()
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $process.StandardOutput.BaseStream.CopyTo($memory)
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw 'Historical Git blob read failed.' }
        $raw = $memory.ToArray()
        if ([BitConverter]::ToString($sha.ComputeHash($raw)).Replace('-','') -cne $expectedRaw) { throw 'Historical raw donor SHA differs.' }
        $utf = [Text.UTF8Encoding]::new($false,$true)
        $content = [regex]::Replace($utf.GetString($raw),'\r?\n',([string][char]13+[char]10))
        $bytes = $utf.GetBytes($content)
        if ([BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') -cne $expectedWorker) { throw 'Historical worker SHA differs.' }
        $worker = Join-Path $fixture 'pinned-legacy-worker.ps1'
        [IO.File]::WriteAllBytes($worker,$bytes)
    } finally {
        $sha.Dispose()
        $memory.Dispose()
        $process.Dispose()
    }
    $env:MUNINN_MIGRATION_FIXTURE = $fixture
    $marker = Join-Path $fixture 'fixture-authorization'
    $id = [Guid]::NewGuid().ToString('N')
    [IO.File]::WriteAllText($marker,$id)
    $app = (New-Item -ItemType Directory -Path (Join-Path $fixture 'legacy app')).FullName
    $payload = (New-Item -ItemType Directory -Path (Join-Path $fixture 'bridge payload')).FullName
    $work = (New-Item -ItemType Directory -Path (Join-Path $fixture 'worker')).FullName
    $exe = Join-Path $app 'QuickClip.exe'
    $package = Join-Path $work 'QuickClip-Personal-1.3.3-setup.exe'
    $pending = Join-Path $work 'pending'
    $ready = Join-Path $work 'ready'
    $commit = Join-Path $work 'commit'
    $sentinel = Join-Path $fixture 'immutable-library-media.bin'
    [IO.File]::WriteAllBytes($sentinel,[byte[]](0..255))
    $sentinelHash = (Get-FileHash -LiteralPath $sentinel).Hash
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'Windows framework fixture compiler missing.' }
    $quotedFixture = $fixture.Replace('"','""')
    function Compile-Fixture([string]$Output,[string]$Version,[string]$Title,[string]$Body) {
        $source = Join-Path $fixture ([Guid]::NewGuid().ToString('N')+'.cs')
        @"
using System;
using System.IO;
using System.Reflection;
using System.Threading;
[assembly: AssemblyProduct("QuickClip Personal")]
[assembly: AssemblyTitle("$Title")]
[assembly: AssemblyFileVersion("$Version.0")]
public static class Fixture {
    public static int Main(string[] args) {
        const string root = @"$quotedFixture";
        if (Environment.GetEnvironmentVariable("MUNINN_MIGRATION_FIXTURE") != root ||
            File.ReadAllText(Path.Combine(root,"fixture-authorization")) != "$id") return 90;
        $Body
    }
}
"@ | Set-Content -LiteralPath $source -Encoding utf8
        & $compiler /nologo /noconfig /target:winexe "/out:$Output" $source
        if ($LASTEXITCODE) { throw 'Synthetic executable compilation failed.' }
    }
    Compile-Fixture $exe '1.2.2' 'QuickClip Personal' @'
string ready = Path.Combine(root,"worker","ready");
for (int i=0; i<600; i++) {
    if (File.Exists(ready)) {
        File.WriteAllText(Path.Combine(root,"worker","commit"),"");
        return 0;
    }
    Thread.Sleep(50);
}
return 91;
'@
    Compile-Fixture (Join-Path $payload 'QuickClip.exe') '1.3.3' 'QuickClip Personal' @'
File.WriteAllText(Path.Combine(root,"bridge-restarted"),"1.3.3");
return 0;
'@
    Compile-Fixture $package '1.3.3' 'QuickClip Personal setup (in-place update v1)' @'
string app = Path.Combine(root,"legacy app");
if (Array.IndexOf(args,"/QCUPDATE=1.2.2") < 0 ||
    Array.IndexOf(args,"/DIR="+app) < 0 ||
    !File.Exists(Path.Combine(root,"worker","pending"))) return 92;
File.Copy(Path.Combine(root,"bridge payload","QuickClip.exe"),Path.Combine(app,"QuickClip.exe"),true);
File.WriteAllText(Path.Combine(app,"runtime.dll"),"new runtime");
if (Environment.GetEnvironmentVariable("MUNINN_MIGRATION_FAIL_SETUP") == "1") return 42;
File.WriteAllLines(Path.Combine(app,"quickclip-install-files.txt"),new[]{"QuickClip.exe","runtime.dll"});
return 0;
'@
    [IO.File]::WriteAllText((Join-Path $app 'unins000.exe'),'inert synthetic uninstaller')
    [IO.File]::WriteAllText((Join-Path $app 'runtime.dll'),'old runtime')
    [IO.File]::WriteAllText((Join-Path $app 'old-only.dll'),'obsolete owned runtime')
    [IO.File]::WriteAllLines((Join-Path $app 'quickclip-install-files.txt'),@('QuickClip.exe','runtime.dll','old-only.dll'))
    # Dot-source exact reviewed donor: only pure filesystem/process functions below are invoked.
    # Invoke-PersonalInstall and registry functions are deliberately NEVER called.
    . $worker
    Assert-Version $exe '1.2.2' 'QuickClip Personal'
    Assert-Version $package '1.3.3' 'QuickClip Personal setup (in-place update v1)'
    $owned = @(Read-OwnedFiles $app)
    $initial = @{}
    foreach ($name in $owned) { $initial[$name] = (Get-FileHash -LiteralPath (Join-Path $app $name)).Hash }
    $packageHash = (Get-FileHash -LiteralPath $package).Hash
    $packageSize = (Get-Item -LiteralPath $package).Length
    try { Confirm-ApprovedExit 0 $commit; throw 'Unapproved exit accepted.' }
    catch { if ($_.Exception.Message -notlike '*approved shutdown*') { throw } }
    $parent = Start-Process -FilePath $exe -PassThru
    try {
        $exitCode = Wait-ForQuickClipExit $parent.Id $parent.StartTime.ToFileTimeUtc() $exe $ready 30000
        Confirm-ApprovedExit $exitCode $commit
        if (!$parent.HasExited) { throw 'Old fixture is still running.' }
    } finally {
        if (!$parent.HasExited) { $parent.Kill(); $parent.WaitForExit() }
        $parent.Dispose()
    }
    function Invoke-SyntheticSetup {
        $packageLock = [IO.File]::Open($package,'Open','Read','Read')
        try {
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $actual = [BitConverter]::ToString($sha.ComputeHash($packageLock)).Replace('-','') }
            finally { $sha.Dispose() }
            if ($packageLock.Length -ne $packageSize -or $actual -cne $packageHash) { throw 'Package pin changed.' }
            $arguments = '/SP- /SILENT /SUPPRESSMSGBOXES /NOCANCEL /NORESTART /RESTARTEXITCODE=20 /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS /QCUPDATE=1.2.2 /DIR="{0}" /LOG="{1}"' -f $app,(Join-Path $work 'setup.log')
            $start = New-Object Diagnostics.ProcessStartInfo
            $start.FileName = $package
            $start.Arguments = $arguments
            $start.WorkingDirectory = $work
            $start.UseShellExecute = $false
            $start.CreateNoWindow = $true
            $process = [Diagnostics.Process]::Start($start)
            try {
                if (!$process.WaitForExit(30000)) { $process.Kill(); $process.WaitForExit(); throw 'Synthetic setup timed out.' }
                if ($process.ExitCode -ne 0) { throw "Synthetic setup returned $($process.ExitCode)." }
            } finally { $process.Dispose() }
        } finally { $packageLock.Dispose() }
    }
    $env:MUNINN_MIGRATION_FAIL_SETUP = '1'
    $rollbackBackup = Join-Path $work 'rollback-backup'
    $script:rollbackCallback = $false
    try {
        Invoke-InstallTransaction $app $rollbackBackup $pending $id '1.2.2' '1.3.3' {
            Invoke-SyntheticSetup
        } { $script:rollbackCallback = $true } # synthetic registration callback; no registry access
        throw 'Injected failure was accepted.'
    } catch {
        if ($_.Exception.Message -notlike 'Synthetic setup returned 42.*previous installation was restored*') { throw }
    }
    if (!$script:rollbackCallback -or (Test-Path -LiteralPath $pending)) { throw 'Rollback callback or pending marker incorrect.' }
    foreach ($name in $owned) {
        if ((Get-FileHash -LiteralPath (Join-Path $app $name)).Hash -cne $initial[$name]) { throw 'Legacy rollback bytes differ.' }
    }
    Assert-Version $exe '1.2.2' 'QuickClip Personal'
    $env:MUNINN_MIGRATION_FAIL_SETUP = '0'
    $successBackup = Join-Path $work 'success-backup'
    Invoke-InstallTransaction $app $successBackup $pending $id '1.2.2' '1.3.3' {
        Invoke-SyntheticSetup
    } { throw 'Unexpected rollback of successful fixture.' }
    Assert-Version $exe '1.3.3' 'QuickClip Personal'
    $null = Read-OwnedFiles $app
    if ((Test-Path -LiteralPath (Join-Path $app 'old-only.dll')) -or (Test-Path -LiteralPath $pending) -or
        (Get-FileHash -LiteralPath $exe).Hash -cne (Get-FileHash -LiteralPath (Join-Path $payload 'QuickClip.exe')).Hash -or
        [IO.File]::ReadAllText((Join-Path $app 'runtime.dll')) -cne 'new runtime') { throw 'Synthetic upgrade content differs.' }
    $restarted = Start-Process -FilePath $exe -PassThru
    try {
        if (!$restarted.WaitForExit(30000)) { $restarted.Kill(); $restarted.WaitForExit(); throw 'Synthetic bridge restart timed out.' }
        if ($restarted.ExitCode -ne 0 -or [IO.File]::ReadAllText((Join-Path $fixture 'bridge-restarted')) -cne '1.3.3') {
            throw 'Synthetic bridge restart failed.'
        }
    } finally { $restarted.Dispose() }
    if ((Get-FileHash -LiteralPath $sentinel).Hash -cne $sentinelHash) { throw 'External media sentinel changed.' }
    $report = [ordered]@{
        scope = 'Synthetic PE execution and exact legacy worker filesystem functions; no Inno or registry'
        donorCommit = 'aa1d67604f02ccd07080226b33490b736a08f586'; donorWorkerSha256 = $expectedWorker; donorBlob = $expectedBlob; donorRawSha256 = $expectedRaw
        fixture = $fixture; packageSha256 = $packageHash; packageBytes = $packageSize
        oldProcessApprovedExit = $true; failureRollbackByteExact = $true; pendingCleared = $true
        successfulUpgrade = $true; syntheticBridgeRestart = $true; mediaSentinelSha256 = $sentinelHash
        realInstallerQualified = $false; registryQualified = $false
    }
    $report | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $fixture 'result.json') -Encoding UTF8
    $report | ConvertTo-Json
} finally {
    $lease.Dispose()
    if ([Environment]::GetEnvironmentVariable('Path','User') -cne $hostUserPath) { throw 'Persistent user PATH drift.' }
}
