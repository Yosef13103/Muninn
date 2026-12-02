# Explicit owner-authorized generated HWND only. Does not grant a quiet-host claim.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ExpectedHead,
    [Parameter(Mandatory=$true)][string]$ExpectedNativeSha256,
    [Parameter(Mandatory=$true)][string]$Evidence,
    [switch]$AuthorizeGeneratedWindowCapture,
    [switch]$BuildOnly
)
$ErrorActionPreference='Stop'
$root='F:\Projects\Codes\Muninn'
$w=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$e=[IO.Path]::GetFullPath($Evidence)
if(!$w.StartsWith((Join-Path $root '3. Branches')+'\',[StringComparison]::OrdinalIgnoreCase) -or
   !$e.StartsWith((Join-Path $root '7. Evidence')+'\',[StringComparison]::OrdinalIgnoreCase) -or
   (Test-Path $e)){throw 'Fresh contained worktree/evidence required'}
if(!$BuildOnly -and !$AuthorizeGeneratedWindowCapture){throw 'Explicit synthetic window authorization required'}
if($ExpectedHead -notmatch '^[0-9a-fA-F]{40}$' -or $ExpectedNativeSha256 -notmatch '^[0-9a-fA-F]{64}$'){throw 'Exact source and native artifact pins required'}
if((git -C $w rev-parse HEAD) -ne $ExpectedHead -or @(git -C $w status --porcelain).Count){throw 'Source drift or dirty checkout'}
for($p=Get-Item (Split-Path $e -Parent);$p;$p=$p.Parent){if($p.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Reparse point in evidence ancestry'}}
New-Item -ItemType Directory $e|Out-Null
$locks=Join-Path $root '4. Shared\Locks'
$admit=$null;$runtime=$null;$checkout=$null
function Assert-NoCompetingWork {
    $busy=@(Get-Process -Name Muninn,QuickClip,QuickClip.ObsHost,Muninn.ObsHost,testhost,ffmpeg,dotnet,MSBuild,VBCSCompiler,cl,link,ninja,cmake -ErrorAction SilentlyContinue)
    if($busy.Count){$busy|Select-Object Id,ProcessName|ConvertTo-Json|Set-Content "$e\busy.json" -Encoding UTF8;throw 'Competing application/build/test/media process; no capture admitted'}
}
try {
    $admit=[IO.File]::Open((Join-Path $locks 'native-preview-admission.lock'),'Open','ReadWrite','None')
    $runtime=[IO.File]::Open((Join-Path $locks 'native-preview-runtime.lock'),'Open','ReadWrite','None')
    $admit.Dispose();$admit=$null
    Assert-NoCompetingWork
    $temp=Join-Path $e 'temp';New-Item -ItemType Directory $temp|Out-Null
    $env:TEMP=$env:TMP=$temp
    $env:DOTNET_ROOT=Join-Path $root '4. Shared\SDK';$sdk=Join-Path $env:DOTNET_ROOT 'dotnet.exe'
    $env:NUGET_PACKAGES=Join-Path $root '4. Shared\NuGet';$env:DOTNET_CLI_HOME=Join-Path $e 'dotnet-home';$env:NUGET_HTTP_CACHE_PATH=Join-Path $e 'nuget-http'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1';$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1';$env:MSBUILDDISABLENODEREUSE='1'
    $env:QUICKCLIP_TEST_CAPTURE='0';$env:QUICKCLIP_TEST_RECYCLE_BIN='0';$env:QUICKCLIP_TEST_DISCOVERY_SYMLINK='0';$env:QUICKCLIP_TEST_OBS_GAME_BRIDGE='0';$env:QUICKCLIP_OBS_TRIAL='0';$env:QUICKCLIP_TEST_OWNED_WINDOW='0';$env:QUICKCLIP_TEST_OWNED_CAPTURE_PERF='0';$env:QUICKCLIP_TEST_PROCESS_LOOPBACK='0'
    $env:QUICKCLIP_DEV_DIAGNOSTICS='0';$env:QUICKCLIP_REPLAY_MEMORY_DIAGNOSTICS='0';$env:MUNINN_DATA_DIR=$null
    $env:QUICKCLIP_PERSONAL_DATA_DIR=Join-Path $temp 'profile';$env:QUICKCLIP_CI='1'
    $ErrorActionPreference='Continue'
    & powershell.exe -NoProfile -NonInteractive -File (Join-Path $w 'scripts\workspace.ps1') -Action Build -Checkout (Split-Path $w -Leaf) -WorkspaceRoot $root -Profile Personal *> "$e\build.log"
    $code=$LASTEXITCODE;$ErrorActionPreference='Stop';$code|Set-Content "$e\build-exit.txt"
    if($code){throw 'Build failed'}
    $test=Join-Path $w 'tests\QuickClip.Tests\bin\Release\net10.0-windows\QuickClip.Tests.dll'
    $native=Join-Path (Split-Path $test) 'QuickClipCapture.dll'
    $ff=Join-Path (Split-Path $test) 'ffmpeg\ffmpeg.exe';$probe=Join-Path (Split-Path $test) 'ffmpeg\ffprobe.exe'
    $hash=(Get-FileHash $native).Hash
    if($hash -ne $ExpectedNativeSha256){throw 'Native artifact differs from approved baseline'}
    if((git -C $w rev-parse HEAD) -ne $ExpectedHead -or @(git -C $w status --porcelain).Count){throw 'Source changed during build'}
    $key=[BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($w.ToUpperInvariant()))).Replace('-','')
    $checkout=[IO.File]::Open((Join-Path $locks ($key+'.lock')),'OpenOrCreate','ReadWrite','None')
    [ordered]@{head=$ExpectedHead;nativeSha256=$hash;testSha256=(Get-FileHash $test).Hash;ffmpegSha256=(Get-FileHash $ff).Hash;ffprobeSha256=(Get-FileHash $probe).Hash;quietAttested=$false;scope='owned generated HWND only, testhost includes source and instrumentation'}|ConvertTo-Json|Set-Content "$e\pin.json" -Encoding UTF8
    if($BuildOnly){return}
    Assert-NoCompetingWork
    $data=Join-Path $e 'capture';New-Item -ItemType Directory $data|Out-Null
    $env:QUICKCLIP_CI='0';$env:QUICKCLIP_TEST_OWNED_CAPTURE_PERF='1'
    $env:MUNINN_CAPTURE_PERF_NATIVE_SHA256=$hash;$env:MUNINN_CAPTURE_PERF_OUTPUT=$data
    # Child acquires and holds its own runtime lease before window creation.
    # Another cooperating job winning this gap causes a fail-closed test failure.
    $runtime.Dispose();$runtime=$null
    $ErrorActionPreference='Continue'
    & $sdk test $test --filter 'FullyQualifiedName=QuickClip.Tests.OwnedCapturePerformanceTests.Owned_wgc_hevc_nvenc_bounded_resource_and_pacing' --logger 'console;verbosity=detailed' --logger 'trx;LogFileName=capture-perf.trx' --results-directory $e --blame-hang-timeout 4m *> "$e\capture-test.log"
    $code=$LASTEXITCODE;$ErrorActionPreference='Stop';$code|Set-Content "$e\capture-exit.txt"
    if($code){throw 'Capture test failed; preserve evidence'}
    if(!(Test-Path "$data\capture-resources.jsonl") -or !(Test-Path "$data\capture-ffprobe.json")){throw 'Missing measurement; test did not execute'}
    [xml]$trx=Get-Content "$e\capture-perf.trx" -Raw
    if($trx.TestRun.ResultSummary.Counters.passed -ne '1' -or $trx.TestRun.ResultSummary.Counters.total -ne '1'){throw 'Expected one actual passing measurement'}
    $last=Get-Content "$data\capture-resources.jsonl" -Tail 1|ConvertFrom-Json
    if($last.kind -ne 'complete'){throw 'Incomplete measurement'}
    Write-Output "Owned capture measurement complete: $e"
}finally{
    if($checkout){$checkout.Dispose()}
    if($runtime){$runtime.Dispose()}
    if($admit){$admit.Dispose()}
}
