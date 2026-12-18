<#
.SYNOPSIS
    Local-only CI entrypoint for a Muninn checkout. No remote runner, hook, service or scheduled job.

.DESCRIPTION
    Presets: fast | full | qualification | package. Builds on the canonical Workspace.ps1 wrapper (its per-checkout
    lease, pinned SDK/dependencies, isolated profile). Writes report.json + summary.md + per-stage logs to
    <OutRoot>\<RunId>. Documentation: docs/local-ci.md.

    Exit codes: 0 PASS | 1 FAIL | 2 invalid environment/arguments | 3 inputs changed during run (stale)
                4 INCOMPLETE (a required stage is blocked or lacks evidence) | 75 lock busy | 130 interrupted
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('fast','full','qualification','package')][string]$Preset,
    [string]$Filter,                     # fast: replaces the default targeted filter
    [string]$Only,                       # comma list of stage names to run (preflight always runs)
    [switch]$Reuse,                      # reuse PASS stages with identical pinned inputs
    [switch]$RequireAll,                 # any SKIP / KNOWN-baseline / optional gap makes the verdict INCOMPLETE
    [string]$OutRoot,                    # default <root>\7. Evidence\local-ci\<checkout>
    [string]$RunId,
    [int]$LockWaitSeconds = 0,
    [int]$StageTimeoutSeconds = 0,       # 0 = per-stage default; >0 overrides every stage (used to test the kill path)
    [string]$BaselineFile,               # known-failing python contract ids (default scripts\local-ci-known-baseline.json)
    [string]$Bundle,                     # package: reviewed disposable bundle under 7. Evidence or 5. Data\Fixtures
    [string]$ManifestSha256,             # package: reviewed manifest sha256 (lowercase hex)
    [string]$Candidate,                  # qualification: reviewed candidate pin json
    [switch]$AllowPreviewWindow,         # qualification: permit the owned preview window (no owner app may run)
    [switch]$ContainedPhysical           # qualification: run contained same-volume physical archive facts (~10+ min)
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:PYTHONDONTWRITEBYTECODE = '1'
$work = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$checkout = Split-Path -Leaf $work
$branches = Split-Path -Parent $work
if ((Split-Path -Leaf $branches) -ne '3. Branches') { Write-Error 'local-ci.ps1 must live in a 3. Branches\<checkout>\scripts folder.'; exit 2 }
$root = Split-Path -Parent $branches
$sdk = Join-Path $root '4. Shared\SDK\dotnet.exe'
$locks = Join-Path $root '4. Shared\Locks'
. (Join-Path $PSScriptRoot 'local-ci-pydeps.ps1')
$pyDepsLock = Join-Path $PSScriptRoot 'local-ci-python-deps.json'
$wrapper = Join-Path $root 'Workspace.ps1'
$pwsh = (Get-Process -Id $PID).Path
if (!$RunId) { $RunId = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + $Preset }
if ($RunId -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') { Write-Error 'Bad RunId.'; exit 2 }
if (!$OutRoot) { $OutRoot = Join-Path $root "7. Evidence\local-ci\$checkout" }
$OutRoot = [IO.Path]::GetFullPath($OutRoot)
if (!$OutRoot.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { Write-Error 'OutRoot must stay inside the Muninn workspace.'; exit 2 }
$runDir = Join-Path $OutRoot $RunId
$cacheDir = Join-Path $OutRoot '_cache'
if (Test-Path -LiteralPath $runDir) { Write-Error "Run directory exists: $runDir"; exit 2 }
New-Item -ItemType Directory -Force $runDir, $cacheDir | Out-Null
$fx = Join-Path $root "5. Data\Fixtures\local-ci-$RunId"
$clock = [Diagnostics.Stopwatch]::StartNew()
$report = [ordered]@{
    schema = 'muninn-local-ci/1'; runId = $RunId; preset = $Preset; checkout = $checkout
    startedUtc = [DateTime]::UtcNow.ToString('o'); command = "local-ci.ps1 $($PSBoundParameters.GetEnumerator() | ForEach-Object { if ($_.Value -is [switch]) { "-$($_.Key)" } else { "-$($_.Key) '$($_.Value)'" } })"
    verdict = 'INTERRUPTED'; exitCode = 130; reason = 'run did not finish'
}
$stages = [Collections.Generic.List[object]]::new()
$skips = [Collections.Generic.List[object]]::new()
$script:child = $null
$script:leaseHeld = $null

function Hash-Bytes([byte[]]$b) { [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($b)) }
function Hash-Text([string]$s) { Hash-Bytes ([Text.Encoding]::UTF8.GetBytes($s)) }
function Hash-File([string]$p) {
    $s = [IO.File]::Open($p, 'Open', 'Read', 'ReadWrite')
    try { [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($s)) } finally { $s.Dispose() }
}
function Try-Hash([string]$p) { if (Test-Path -LiteralPath $p -PathType Leaf) { Hash-File $p } else { $null } }

function Get-SourceFingerprint {
    $head = (git -C $work rev-parse HEAD).Trim()
    $raw = (git -C $work -c core.quotePath=false status --porcelain=v1 -z --untracked-files=all) -join ''
    $tok = $raw.Split([char]0, [StringSplitOptions]::RemoveEmptyEntries)
    $items = [Collections.Generic.List[object]]::new()
    for ($i = 0; $i -lt $tok.Count; $i++) {
        $xy = $tok[$i].Substring(0, 2); $path = $tok[$i].Substring(3)
        if ($xy[0] -in 'R', 'C') { $i++ }
        $full = Join-Path $work $path
        $items.Add([pscustomobject]@{ path = $path; state = $xy.Trim(); sha256 = $(if (Test-Path -LiteralPath $full -PathType Leaf) { Hash-File $full } else { 'DELETED' }) })
    }
    $dict = [Collections.Generic.SortedDictionary[string, object]]::new([StringComparer]::Ordinal)
    foreach ($it in $items) { $dict[$it.path] = $it }
    $sorted = [object[]]@($dict.Values)
    $text = ($sorted | ForEach-Object { "$($_.path):$($_.sha256)`n" }) -join ''
    # The campaign overlay fingerprint excludes the CI tooling itself, so it stays comparable with pre-CI baselines.
    $ci = @('scripts/local-ci.ps1', 'scripts/local-ci-known-baseline.json', 'scripts/test-local-ci.ps1', 'docs/local-ci.md', 'scripts/local-ci-pydeps.ps1', 'scripts/local-ci-python-deps.json', 'scripts/get-python-e2e-deps.ps1', 'scripts/python-e2e-requirements.txt')
    $base = ($sorted | Where-Object { $_.path -notin $ci } | ForEach-Object { "$($_.path):$($_.sha256)`n" }) -join ''
    [pscustomobject]@{ head = $head; dirtyCount = $sorted.Count; overlaySha256 = (Hash-Text $text).ToLowerInvariant(); paths = $sorted
        overlaySha256ExcludingCiTooling = (Hash-Text $base).ToLowerInvariant(); dirtyCountExcludingCiTooling = @($sorted | Where-Object { $_.path -notin $ci }).Count }
}

function Get-UserPathInfo {
    $u = [Environment]::GetEnvironmentVariable('Path', 'User')
    [pscustomobject]@{ length = $u.Length; entries = @($u.Split(';', [StringSplitOptions]::RemoveEmptyEntries)).Count; sha256 = (Hash-Text $u).Substring(0, 16)
        unsafe = ($u.Length -ge 8192 -or $u -match '(?i)(?:QuickClip|Muninn|\\Temp\\)[^;]*\\\.dotnet\\tools(?:;|$)') }
}

function Open-Lock([string]$name, [int]$waitSec) {
    $deadline = [DateTime]::UtcNow.AddSeconds($waitSec)
    while ($true) {
        try { return [IO.File]::Open((Join-Path $locks $name), 'OpenOrCreate', 'ReadWrite', 'None') }
        catch [IO.IOException] { if ([DateTime]::UtcNow -ge $deadline) { return $null }; Start-Sleep -Milliseconds 500 }
    }
}
function Test-LeaseFree {
    # Same lease Workspace.ps1 takes (sha256 of the upper-cased checkout path); probed, never held across a stage.
    $l = Open-Lock ((Hash-Text $work.ToUpperInvariant()) + '.lock') $LockWaitSeconds
    if ($l) { $l.Dispose(); $true } else { $false }
}

function Stop-Child {
    if ($script:child -and !$script:child.HasExited) { & taskkill.exe /PID $script:child.Id /T /F 2>&1 | Out-Null }
}
function Quote([string]$a) { if ($a -match '[\s|&<>^"]|^$') { '"' + $a.Replace('"', '\"') + '"' } else { $a } }

function Invoke-Logged([string]$name, [string]$exe, [string[]]$argList, [int]$timeout, [hashtable]$env = @{}, [string]$cwd = $work) {
    $log = Join-Path $runDir "$name.log"; $err = "$log.err"
    $saved = @{}
    foreach ($k in $env.Keys) { $saved[$k] = [Environment]::GetEnvironmentVariable($k, 'Process'); [Environment]::SetEnvironmentVariable($k, [string]$env[$k], 'Process') }
    $sw = [Diagnostics.Stopwatch]::StartNew(); $timedOut = $false
    try {
        $p = Start-Process -FilePath $exe -ArgumentList (($argList | ForEach-Object { Quote $_ }) -join ' ') -WorkingDirectory $cwd `
            -RedirectStandardOutput $log -RedirectStandardError $err -NoNewWindow -PassThru
        $null = $p.Handle; $script:child = $p
        if ($StageTimeoutSeconds -gt 0) { $timeout = $StageTimeoutSeconds }
        if (!$p.WaitForExit($timeout * 1000)) { $timedOut = $true; Stop-Child; $null = $p.WaitForExit(15000) }
        $code = if ($timedOut) { -1 } else { $p.ExitCode }
    } finally {
        Stop-Child; $script:child = $null
        foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k], 'Process') }
    }
    if ((Test-Path $err) -and (Get-Item $err).Length -gt 0) { Add-Content -LiteralPath $log -Value "`n--- stderr ---"; Get-Content -LiteralPath $err | Add-Content -LiteralPath $log }
    Remove-Item -LiteralPath $err -Force -ErrorAction SilentlyContinue
    [pscustomobject]@{ exitCode = $code; timedOut = $timedOut; seconds = [math]::Round($sw.Elapsed.TotalSeconds, 1); log = $log
        command = "$exe $(($argList | ForEach-Object { Quote $_ }) -join ' ')" }
}

function Merge-Row($a, $b) { $r = [ordered]@{}; foreach ($k in $a.Keys) { $r[$k] = $a[$k] }; foreach ($k in $b.Keys) { $r[$k] = $b[$k] }; $r }
function Read-LogText([string]$log) { if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Raw } else { '' } }
function Parse-DotnetCounts([string]$text) {
    $m = [regex]::Matches($text, '(Passed|Failed)!\s+-\s+Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+),\s+Total:\s+(\d+)')
    $c = @{ failed = 0; passed = 0; skipped = 0; total = 0; assemblies = $m.Count }
    foreach ($x in $m) { $c.failed += [int]$x.Groups[2].Value; $c.passed += [int]$x.Groups[3].Value; $c.skipped += [int]$x.Groups[4].Value; $c.total += [int]$x.Groups[5].Value }
    $t = [regex]::Match($text, '(?m)^Total tests: (\d+)')
    if (!$m.Count -and $t.Success) {   # `dotnet test <dll>` summary form
        $g = { param($n) $x = [regex]::Match($text, "(?m)^\s+$n`: (\d+)"); if ($x.Success) { [int]$x.Groups[1].Value } else { 0 } }
        $c.total = [int]$t.Groups[1].Value; $c.passed = & $g 'Passed'; $c.failed = & $g 'Failed'; $c.skipped = & $g 'Skipped'; $c.assemblies = 1
    }
    $c
}
function Parse-FailedNames([string]$text) {
    @([regex]::Matches($text, '(?m)^\s+Failed (\S+)') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique -First 25)
}

# ---- reuse-key inputs --------------------------------------------------------------------------------------------
# -Reuse may only replay a PASS whose key covers everything the stage could depend on. Anything that cannot be bound
# (oversized ignored-input set, unreadable tool) disables reuse for the affected stages instead of guessing.
function Get-EnvDigest {
    $pat = '^(MUNINN_|QUICKCLIP_|DOTNET|NUGET_|MSBUILD|PYTHON|PIP_|COMPLUS|COREHOST|PATH$|PATHEXT$|TEMP$|TMP$|CI$)'
    $e = [Environment]::GetEnvironmentVariables('Process')
    $names = @($e.Keys | Where-Object { $_ -match $pat } | Sort-Object { $_.ToUpperInvariant() })
    [pscustomobject]@{ names = $names; sha256 = (Hash-Text (($names | ForEach-Object { "$($_.ToUpperInvariant())=$($e[$_])`n" }) -join '')).Substring(0, 24) }
}
function Get-IgnoredInputDigest {
    # gitignored, non-build inputs (deps\, publish-personal\, local state...): path|length|mtime. bin/obj/TestResults are outputs.
    $raw = (git -C $work -c core.quotePath=false ls-files --others --ignored --exclude-standard -z) -join ''
    $paths = @($raw.Split([char]0, [StringSplitOptions]::RemoveEmptyEntries) | Where-Object { $_ -notmatch '(^|/)(bin|obj|TestResults|\.vs)/' })
    if ($paths.Count -gt 20000) { return [pscustomobject]@{ count = $paths.Count; sha256 = $null } }
    $lines = foreach ($p in ($paths | Sort-Object { $_ } -CaseSensitive)) {
        $f = Get-Item -LiteralPath (Join-Path $work $p) -Force -ErrorAction SilentlyContinue
        if ($f -and !$f.PSIsContainer) { "$p|$($f.Length)|$($f.LastWriteTimeUtc.Ticks)`n" } else { "$p|?`n" }
    }
    [pscustomobject]@{ count = $paths.Count; sha256 = (Hash-Text ($lines -join '')).Substring(0, 24) }
}

# ---- stage plumbing -------------------------------------------------------------------------------------------
function New-Result([string]$status, [string]$reason, $run = $null, $counts = $null, $failed = @()) {
    [ordered]@{ status = $status; reason = $reason; exitCode = $(if ($run) { $run.exitCode } else { $null }); seconds = $(if ($run) { $run.seconds } else { 0 })
        log = $(if ($run) { $run.log } else { $null }); command = $(if ($run) { $run.command } else { $null }); counts = $counts; failedTests = @($failed) }
}
function Dotnet-Stage([string]$name, [string]$filterText, [int]$timeout) {
    if (!(Test-LeaseFree)) { return New-Result 'LOCK_BUSY' "per-checkout lease of Workspace.ps1 is held by another process (waited ${LockWaitSeconds}s)" }
    $a = @('-NoProfile', '-NonInteractive', '-File', $wrapper, '-Action', 'Test', '-Checkout', $checkout)
    if ($filterText) { $a += @('-Filter', $filterText) }
    $run = Invoke-Logged $name $pwsh $a $timeout
    $text = Read-LogText $run.log
    $c = Parse-DotnetCounts $text
    $failed = Parse-FailedNames $text
    if ($run.timedOut) { return New-Result 'FAIL' "timed out after $([int]$run.seconds)s; process tree killed" $run $c $failed }
    if ($text -match 'being used by another process' -and $c.total -eq 0) { return New-Result 'LOCK_BUSY' 'Workspace.ps1 lease/native-cache lock was taken during the run' $run $c }
    if ($run.exitCode -ne 0 -or $c.failed -gt 0) { return New-Result 'FAIL' "wrapper exit $($run.exitCode); failed tests: $($c.failed)" $run $c $failed }
    if ($c.total -eq 0) { return New-Result 'FAIL' 'no tests executed (filter matched nothing); missing evidence' $run $c }
    New-Result 'PASS' "$($c.passed) passed, $($c.skipped) skipped, $($c.total) total" $run $c
}
function Parse-Scripts-Stage {
    $files = @(Get-ChildItem -LiteralPath (Join-Path $work 'scripts') -Filter *.ps1 -File) + @(Get-Item -LiteralPath $wrapper)
    $bad = @()
    foreach ($f in $files) {
        $t = $null; $e = $null
        [void][Management.Automation.Language.Parser]::ParseFile($f.FullName, [ref]$t, [ref]$e)
        if ($e.Count) { $bad += "$($f.Name): $($e[0].Message)" }
    }
    $log = Join-Path $runDir 'scripts-parse.log'
    "parsed $($files.Count) PowerShell files; syntax errors: $($bad.Count)`n$($bad -join "`n")" | Set-Content -LiteralPath $log
    $run = [pscustomobject]@{ exitCode = [int]($bad.Count -gt 0); seconds = 0; log = $log; command = 'PowerShell Parser.ParseFile over scripts\*.ps1 + Workspace.ps1' }
    if ($bad.Count) { New-Result 'FAIL' "syntax errors: $($bad -join '; ')" $run } else { New-Result 'PASS' "$($files.Count) files parse cleanly" $run }
}
function Python-Stage([string]$name, [string]$pattern, [int]$timeout) {
    $py = Get-Command python.exe -ErrorAction SilentlyContinue
    if (!$py) { return New-Result 'BLOCKED' 'python not on PATH' }
    $run = Invoke-Logged $name $py.Source @('-s', '-B', '-m', 'unittest', 'discover', '-s', '.', '-p', $pattern) $timeout (Get-E2EEnv) (Join-Path $work 'tools\native-e2e')
    $text = Read-LogText $run.log
    $ran = [regex]::Match($text, '(?m)^Ran (\d+) tests?')
    if ($run.timedOut) { return New-Result 'FAIL' "timed out after $([int]$run.seconds)s; process tree killed" $run }
    if (!$ran.Success) { return New-Result 'FAIL' 'unittest produced no "Ran N tests" line' $run }
    $sk = [regex]::Match($text, 'skipped=(\d+)')
    $n = [int]$ran.Groups[1].Value
    $counts = @{ total = $n; skipped = $(if ($sk.Success) { [int]$sk.Groups[1].Value } else { 0 }); failed = 0; passed = 0 }
    $ids = @([regex]::Matches($text, '(?m)^(?:ERROR|FAIL): (\S+) \(([^)]+)\)') | ForEach-Object { if ($_.Groups[1].Value -in 'setUpClass', 'tearDownClass') { "$($_.Groups[2].Value).$($_.Groups[1].Value)" } else { $_.Groups[2].Value } } | Select-Object -Unique)
    $counts.failed = $ids.Count; $counts.passed = $n - $ids.Count - $counts.skipped
    if ($run.exitCode -eq 0 -and $ids.Count -eq 0) { return New-Result 'PASS' "$n ran, $($counts.skipped) skipped" $run $counts }
    $bf = if ($BaselineFile) { $BaselineFile } else { Join-Path $PSScriptRoot 'local-ci-known-baseline.json' }
    $known = if (Test-Path -LiteralPath $bf) { @((Get-Content -Raw -LiteralPath $bf | ConvertFrom-Json).knownFailures | ForEach-Object { $_.id }) } else { @() }
    $new = @($ids | Where-Object { $_ -notin $known }); $gone = @($known | Where-Object { $_ -notin $ids })
    if ($new.Count -or $ids.Count -eq 0) { return New-Result 'FAIL' "$($new.Count) new failing contract test(s) outside baseline (exit $($run.exitCode))" $run $counts $new }
    New-Result 'KNOWN_BASELINE' "$($ids.Count) failing tests are all listed in $(Split-Path -Leaf $bf) (pre-existing; $($gone.Count) baseline entries now pass)" $run $counts $ids
}

# ---- preflight --------------------------------------------------------------------------------------------------
function Preflight-Stage {
    $problems = [Collections.Generic.List[string]]::new()
    if ((Get-UserPathInfo).unsafe) { $problems.Add('unsafe persistent user PATH (>=8192 chars or isolated .dotnet tool home)') }
    if (!(Test-Path -LiteralPath $sdk -PathType Leaf)) { $problems.Add('shared SDK missing') }
    if (!(Test-Path -LiteralPath $wrapper -PathType Leaf)) { $problems.Add('root Workspace.ps1 missing') }
    $recipe = Try-Hash (Join-Path $work 'scripts\get-deps.ps1'); $pin = Join-Path $root '4. Shared\dependency-recipe.sha256'
    if (!$recipe -or !(Test-Path $pin) -or $recipe -cne (Get-Content -Raw $pin).Trim()) { $problems.Add('dependency recipe differs from the shared pin') }
    $busy = @(Get-Process -Name Muninn, QuickClip, testhost -ErrorAction SilentlyContinue | ForEach-Object { "$($_.ProcessName)#$($_.Id)" })
    if ($busy) { $problems.Add("competing runtime/test host: $($busy -join ',')") }
    $free = (Get-PSDrive -Name $root.Substring(0, 1)).Free / 1GB
    if ($free -lt 5) { $problems.Add("only $([math]::Round($free,1)) GiB free on the workspace drive") }
    if ($problems.Count) { return New-Result 'FAIL' ($problems -join '; ') }
    # run_e2e.py needs psutil from the hash-pinned project-local site (never the global/user site: -s drops it, -I is not used here).
    $py = Get-Command python.exe -ErrorAction SilentlyContinue
    $deps = Test-PyDeps $root $pyDepsLock
    $script:pyDepsReason = $deps.reason
    $script:psutilOk = $false
    if (!$py) { $script:pyDepsReason = 'no python.exe on PATH' }
    elseif ($deps.ok) {
        $probe = & { $env:PYTHONPATH = $deps.site; $env:PYTHONNOUSERSITE = '1'; & $py.Source -s -B -c 'import psutil,sys;print(psutil.__version__ + "|" + psutil.__file__)' 2>&1 | Out-String }
        $site = $deps.site.TrimEnd('\') + '\'
        if ($probe.Trim() -match '^5\.9\.8\|(.+)$' -and $Matches[1].StartsWith($site, 'OrdinalIgnoreCase')) { $script:psutilOk = $true }
        else { $script:pyDepsReason = "psutil import did not resolve to the pinned project-local copy: $($probe.Trim())" }
    }
    New-Result 'PASS' "SDK, dependency pin, user PATH, no competing process, $([math]::Round($free)) GiB free; psutil $(if($script:psutilOk){'pinned project-local (' + $deps.reason + ')'}else{'MISSING: ' + $script:pyDepsReason})"
}

function Get-E2EEnv { @{ PYTHONPATH = (Get-PyDepsDir $root); PYTHONNOUSERSITE = '1'; PYTHONHOME = ''; PYTHONSTARTUP = '' } }

# ---- stage tables ---------------------------------------------------------------------------------------------
$fastFilter = 'FullyQualifiedName~AutomaticRemuxAdmission|FullyQualifiedName~ClipFeedback|FullyQualifiedName~CombinedReplayName|FullyQualifiedName~LibraryMetadataIsolation|FullyQualifiedName~NativeNotificationRich|FullyQualifiedName~NativeRecorderSettingsWave2|FullyQualifiedName~ReplayAutoConsolidation|FullyQualifiedName~ReplayDiskAdmission|FullyQualifiedName~ReplayOverlapMedia|FullyQualifiedName~ReplayRuntime|FullyQualifiedName~SavedRecordingFolders|FullyQualifiedName~StandardReplayPublication|FullyQualifiedName~ReplayArchivePhysical|FullyQualifiedName~SaveFeedbackLifecycle'
$packageFilter = 'FullyQualifiedName~MenuPackageTests|FullyQualifiedName~SharedReplayManifestTests|FullyQualifiedName~UpdaterTests|FullyQualifiedName~ProfileTests'
$plan = [Collections.Generic.List[hashtable]]::new()
# noReuse: stage evidence is bound to one live run (UI/physical/bundle audit), so -Reuse never replays it.
function Add-Stage([string]$name, [bool]$required, [scriptblock]$body, [string]$keyExtra = '', [bool]$noReuse = $false) { $plan.Add(@{ name = $name; required = $required; body = $body; keyExtra = $keyExtra; noReuse = $noReuse }) }

Add-Stage 'scripts-parse' $true { Parse-Scripts-Stage }
switch ($Preset) {
    'fast' {
        $f = if ($Filter) { $Filter } else { $fastFilter }
        Add-Stage 'dotnet-fast-tests' $true { Dotnet-Stage 'dotnet-fast-tests' $f 1200 } $f
        $skips.Add(@{ label = 'full suite, native/UI/media, package audit'; category = 'not-in-preset'; reason = 'use -Preset full / qualification / package' })
    }
    'full' {
        Add-Stage 'dotnet-full-tests' $true { Dotnet-Stage 'dotnet-full-tests' '' 1800 }
        $skips.Add(@{ label = 'opt-in Windows side-effect, live-capture and physical archive facts'; category = 'opt-in/hardware'; reason = 'Workspace.ps1 forces QUICKCLIP_CI=1. Registry, capture and other side effects need separate authorization. -Preset qualification -ContainedPhysical covers the contained archive fixture only.' })
    }
    'package' {
        Add-Stage 'dotnet-package-tests' $true { Dotnet-Stage 'dotnet-package-tests' $packageFilter 1200 } $packageFilter
        Add-Stage 'python-package-contracts' $true { Python-Stage 'python-package-contracts' 'test_release_package_audit.py' 300 }
        Add-Stage 'bundle-audit' $true {
            if (!$Bundle -or !$ManifestSha256) { return New-Result 'BLOCKED' 'no reviewed disposable bundle + manifest sha256 supplied (-Bundle/-ManifestSha256); the audit never builds or picks a latest package' }
            $bp = [IO.Path]::GetFullPath($Bundle)
            if (!($bp.StartsWith((Join-Path $root '7. Evidence') + '\', 'OrdinalIgnoreCase') -or $bp.StartsWith((Join-Path $root '5. Data\Fixtures') + '\', 'OrdinalIgnoreCase'))) { return New-Result 'FAIL' 'bundle must live under 7. Evidence or 5. Data\Fixtures' }
            if ($ManifestSha256 -notmatch '^[0-9a-f]{64}$') { return New-Result 'FAIL' 'manifest sha256 must be 64 lowercase hex' }
            $run = Invoke-Logged 'bundle-audit' (Get-Command python.exe).Source @('-I', '-B', 'tools/native-e2e/release_package_audit.py', '--bundle', $bp, '--manifest-sha256', $ManifestSha256) 300
            if ($run.timedOut) { return New-Result 'FAIL' 'timed out; process tree killed' $run }
            if ($run.exitCode -eq 0) { New-Result 'PASS' 'evidence_consistent (not release readiness; PUB-01..09 stay open)' $run } else { New-Result 'FAIL' "audit rejected the bundle (exit $($run.exitCode)); see log for bounded reason codes" $run }
        } "$Bundle|$ManifestSha256" $true
        $skips.Add(@{ label = 'package build / installer / portable zip'; category = 'not-run'; reason = 'package.ps1 publishes into the checkout and needs a separate owner decision; the audit consumes an already reviewed bundle' })
    }
    'qualification' {
        Add-Stage 'python-qa-contracts' $true { Python-Stage 'python-qa-contracts' 'test_*.py' 600 }
        Add-Stage 'e2e-harness-verify' $true {
            if (!$script:psutilOk) { return New-Result 'BLOCKED' "pinned psutil unavailable: $script:pyDepsReason" }
            if (!$Candidate) { return New-Result 'BLOCKED' 'no reviewed -Candidate pin; run_e2e.py defaults to a historical pin whose package no longer exists (qa-e2e-20261129), so the harness check needs an explicit candidate' }
            $ev = Join-Path $runDir 'e2e-verify'
            $run = Invoke-Logged 'e2e-harness-verify' (Get-Command python.exe).Source @('-s', '-B', 'run_e2e.py', '--verify', '--candidate', $Candidate, '--evidence', $ev) 600 (Get-E2EEnv) (Join-Path $work 'tools\native-e2e')
            if ($run.exitCode -eq 0 -and !$run.timedOut) { New-Result 'PASS' 'run_e2e.py --verify' $run } else { New-Result 'FAIL' "run_e2e.py --verify exit $($run.exitCode)" $run }
        } "$Candidate" $true
        Add-Stage 'e2e-candidate-smoke' $false {
            if (!$Candidate) { return New-Result 'SKIPPED' 'opt-in: no reviewed -Candidate pin; native UI semantic smoke runs only against a pinned package' }
            if (!$AllowPreviewWindow) { return New-Result 'SKIPPED' 'opt-in: opens an owned preview window; pass -AllowPreviewWindow with no owner app running' }
            if (!$script:psutilOk) { return New-Result 'BLOCKED' "pinned psutil unavailable: $script:pyDepsReason" }
            $ev = Join-Path $runDir 'e2e-smoke'
            $run = Invoke-Logged 'e2e-candidate-smoke' (Get-Command python.exe).Source @('-s', '-B', 'run_e2e.py', '--candidate', $Candidate, '--owned', '--allow-preview-window', '--suite', 'smoke', '--evidence', $ev) 1800 (Get-E2EEnv) (Join-Path $work 'tools\native-e2e')
            if ($run.exitCode -eq 0 -and !$run.timedOut) { New-Result 'PASS' 'smoke suite' $run } else { New-Result 'FAIL' "smoke suite exit $($run.exitCode)" $run }
        } "$Candidate" $true
        Add-Stage 'contained-physical-archive' $false {
            if (!$ContainedPhysical) { return New-Result 'SKIPPED' 'opt-in (-ContainedPhysical): ~10+ min, writes ~1 GB under 5. Data\Fixtures; same-volume F:->F: is NOT an SSD->HDD measurement' }
            $b = Invoke-Logged 'contained-physical-build' $pwsh @('-NoProfile', '-NonInteractive', '-File', $wrapper, '-Action', 'Build', '-Checkout', $checkout) 1200
            if ($b.exitCode -ne 0) { return New-Result 'FAIL' "build exit $($b.exitCode)" $b }
            $lease = Open-Lock ((Hash-Text $work.ToUpperInvariant()) + '.lock') $LockWaitSeconds
            if (!$lease) { return New-Result 'LOCK_BUSY' 'per-checkout lease busy' }
            try {
                New-Item -ItemType Directory -Force "$fx\muninn-scratch-ci", "$fx\kill-state" | Out-Null
                $dll = Join-Path $work 'tests\QuickClip.Tests\bin\Release\net10.0-windows\QuickClip.Tests.dll'
                $run = Invoke-Logged 'contained-physical-archive' $sdk @('test', $dll, '--no-build', '--filter', 'FullyQualifiedName~Physical_saves_reach_the_gallery_only_after_exact_placement', '--logger', 'console;verbosity=normal') 1500 @{
                    DOTNET_ROOT = Split-Path -Parent $sdk; DOTNET_CLI_HOME = "$fx\cli"; TEMP = "$fx\tmp"; TMP = "$fx\tmp"; NUGET_PACKAGES = Join-Path $root '4. Shared\NuGet'
                    DOTNET_CLI_TELEMETRY_OPTOUT = '1'; MSBUILDDISABLENODEREUSE = '1'; DOTNET_CLI_USE_MSBUILD_SERVER = '0'; QUICKCLIP_PERSONAL_DATA_DIR = "$fx\profile"; MUNINN_DATA_DIR = ''
                    QUICKCLIP_CI = '0'; QUICKCLIP_TEST_CAPTURE = '0'; QUICKCLIP_TEST_RECYCLE_BIN = '0'; QUICKCLIP_TEST_DISCOVERY_SYMLINK = '0'; MUNINN_PHYSICAL_ARCHIVE_CONTAINED = '1'
                    MUNINN_PHYSICAL_ARCHIVE_ROOT = "$fx\muninn-scratch-ci"; MUNINN_PHYSICAL_ARCHIVE_STATE = "$fx\kill-state"; MUNINN_REPAIR_METRICS = Join-Path $runDir 'metrics'; MUNINN_TEST_PHYSICAL_ARCHIVE = '1' }
                $c = Parse-DotnetCounts (Read-LogText $run.log)
                if ($run.exitCode -eq 0 -and $c.total -gt 0) { New-Result 'PASS' "contained: $($c.passed) passed, $($c.skipped) skipped" $run $c } else { New-Result 'FAIL' "exit $($run.exitCode), total $($c.total)" $run $c (Parse-FailedNames (Read-LogText $run.log)) }
            } finally { $lease.Dispose() }
        } "$ContainedPhysical" $true
        $skips.Add(@{ label = 'real SSD->HDD physical archive, hotkey saves, packaged live saves'; category = 'blocked'; reason = 'needs explicit physical destination authorization and a leased capture desktop; not exercised by any preset' })
        $skips.Add(@{ label = 'pixel/visual parity, physical input, screenshots'; category = 'blocked'; reason = 'run_e2e.py is UIA semantic only; screenshots need a leased capture desktop' })
    }
}

# ---- run ----------------------------------------------------------------------------------------------------------
function Write-Reports {
    $report.elapsedSeconds = [math]::Round($clock.Elapsed.TotalSeconds, 1)
    $report.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $report.stages = @($stages); $report.skips = @($skips)
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $runDir 'report.json') -Encoding utf8
    $md = [Collections.Generic.List[string]]::new()
    $md.Add("# local-ci $Preset - $($report.verdict) (exit $($report.exitCode))"); $md.Add('')
    $md.Add("run $RunId, checkout $checkout, $($report.elapsedSeconds)s; $($report.reason)")
    if ($report.fingerprint) { $md.Add("HEAD $($report.fingerprint.head), dirty $($report.fingerprint.dirtyCount) ($($report.fingerprint.dirtyCountExcludingCiTooling) excluding CI tooling), overlay sha256 $($report.fingerprint.overlaySha256), excluding CI tooling $($report.fingerprint.overlaySha256ExcludingCiTooling)") }
    $md.Add(''); $md.Add('| stage | req | status | secs | tests (pass/fail/skip) | detail |'); $md.Add('|---|---|---|---|---|---|')
    foreach ($s in $stages) {
        $t = if ($s.counts) { "$($s.counts.passed)/$($s.counts.failed)/$($s.counts.skipped)" } else { '-' }
        $tag = if ($s.reused) { "$($s.status) (reused from $($s.reusedFrom))" } else { $s.status }
        $md.Add("| $($s.name) | $(if($s.required){'yes'}else{'no'}) | $tag | $($s.seconds) | $t | $($s.reason) |")
    }
    if ($skips.Count) { $md.Add(''); $md.Add('Labeled skips / gaps (not exercised, not passed):'); foreach ($k in $skips) { $md.Add("- [$($k.category)] $($k.label): $($k.reason)") } }
    $failedStages = @($stages | Where-Object { $_.status -in 'FAIL', 'BLOCKED', 'LOCK_BUSY' })
    if ($failedStages) { $md.Add(''); $md.Add('Rerun only the unfinished stages (same command plus):'); $md.Add("  -Only '$((($failedStages | ForEach-Object { $_.name }) -join ','))'") }
    $md | Set-Content -LiteralPath (Join-Path $runDir 'summary.md') -Encoding utf8
    return $md
}
function Finish([string]$verdict, [int]$code, [string]$reason) { $report.verdict = $verdict; $report.exitCode = $code; $report.reason = $reason }

$exit = 130
$pathBefore = Get-UserPathInfo
try {
    $report.pathBefore = $pathBefore
    $ciLock = Open-Lock ("local-ci-$(Hash-Text $work.ToUpperInvariant()).lock") $LockWaitSeconds
    if (!$ciLock) { Finish 'LOCK_BUSY' 75 "another local-ci run holds the checkout CI lock (waited ${LockWaitSeconds}s)"; $exit = 75; return }
    New-Item -ItemType Directory -Force "$fx\cli", "$fx\tmp", "$fx\profile" | Out-Null
    $envD = Get-EnvDigest   # inherited environment, taken before this script sets per-run DOTNET_* values below
    $fp = Get-SourceFingerprint
    $dllPins = { [ordered]@{
        'Muninn.dll' = Try-Hash (Join-Path $work 'src\QuickClip\bin\Release\net10.0-windows\Muninn.dll')
        'QuickClip.Tests.dll' = Try-Hash (Join-Path $work 'tests\QuickClip.Tests\bin\Release\net10.0-windows\QuickClip.Tests.dll')
        'QuickClipCapture.dll' = Try-Hash (Join-Path $work 'src\QuickClip.Capture\bin\QuickClipCapture.dll') } }
    $report.fingerprint = [ordered]@{ head = $fp.head; dirtyCount = $fp.dirtyCount; overlaySha256 = $fp.overlaySha256; dirtyCountExcludingCiTooling = $fp.dirtyCountExcludingCiTooling; overlaySha256ExcludingCiTooling = $fp.overlaySha256ExcludingCiTooling; paths = $(if ($fp.dirtyCount -le 200) { $fp.paths } else { 'omitted (>200)' }) }
    $sdkVer = (& { $env:DOTNET_ROOT = Split-Path -Parent $sdk; $env:DOTNET_CLI_HOME = "$fx\cli"; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; & $sdk --version 2>&1 | Select-Object -First 1 })
    $tools = [ordered]@{ sdk = "$sdkVer"; 'local-ci.ps1' = Hash-File $PSCommandPath; 'workspace.ps1(root)' = Hash-File $wrapper
        'workspace.ps1(checkout)' = Try-Hash (Join-Path $work 'scripts\workspace.ps1'); python = (& python.exe --version 2>&1 | Out-String).Trim() }
    $pyCmd = Get-Command python.exe -ErrorAction SilentlyContinue
    $tools.pythonSha256 = if ($pyCmd) { Try-Hash $pyCmd.Source } else { $null }
    $tools.pythonDeps = (Test-PyDeps $root $pyDepsLock).treeSha256
    $tools.pwsh = $PSVersionTable.PSVersion.ToString()
    $tools.dependencyRecipe = Try-Hash (Join-Path $root '4. Shared\dependency-recipe.sha256')
    $ign = Get-IgnoredInputDigest
    $report.reuseInputs = [ordered]@{ envDigest = $envD.sha256; envNames = $envD.names; ignoredInputCount = $ign.count; ignoredInputDigest = $ign.sha256 }
    $reuseExtra = "$($tools.python)|$($tools.pythonSha256)|$($tools.pythonDeps)|$($tools.pwsh)|$($tools.dependencyRecipe)|env:$($envD.sha256)|ignored:$($ign.sha256)"
    $report.tools = $tools; $report.artifactsBefore = & $dllPins

    $pre = Preflight-Stage
    $rec = Merge-Row ([ordered]@{ name = 'preflight'; required = $true }) $pre; $stages.Add([pscustomobject]$rec)
    if ($pre.status -ne 'PASS') { Finish 'INVALID_ENVIRONMENT' 2 $pre.reason; $exit = 2; return }

    # $Only is a typed string parameter. Keep the split names in a separate array.
    $selectedStages = @(if ($Only) { $Only.Split(',', [StringSplitOptions]::TrimEntries) })
    $unknown = @($selectedStages | Where-Object { $_ -notin $plan.name -and $_ -ne 'preflight' })
    if ($unknown.Count) { Finish 'INVALID_ENVIRONMENT' 2 "unknown stage(s): $($unknown -join ',')"; $exit = 2; return }
    $lockBusy = $false
    foreach ($st in $plan) {
        if ($selectedStages.Count -and $st.name -notin $selectedStages) { continue }
        $key = (Hash-Text ("$($st.name)|$($fp.head)|$($fp.overlaySha256)|$($tools.sdk)|$($tools.'local-ci.ps1')|$($tools.'workspace.ps1(root)')|$($tools.'workspace.ps1(checkout)')|$($st.keyExtra)|$StageTimeoutSeconds|$reuseExtra")).Substring(0, 24)
        $cacheFile = Join-Path $cacheDir "$($st.name)-$key.json"
        $res = $null
        $noReuseWhy = if ($st.noReuse) { 'stage evidence is bound to a live run' } elseif (!$ign.sha256) { "ignored-input set unbounded ($($ign.count) files)" } elseif (!$tools.pythonSha256 -and $st.name -like 'python-*') { 'python interpreter not hashable' } else { $null }
        if ($Reuse -and $noReuseWhy) { Write-Host "[local-ci] -Reuse disabled for $($st.name): $noReuseWhy" }
        if ($Reuse -and !$noReuseWhy -and (Test-Path -LiteralPath $cacheFile)) {
            $c = Get-Content -Raw -LiteralPath $cacheFile | ConvertFrom-Json
            if ($c.result.status -eq 'PASS' -and $c.logPath -and (Test-Path -LiteralPath $c.logPath) -and (Hash-File $c.logPath) -ceq $c.logSha256) {
                $res = [ordered]@{ status = 'PASS'; reason = $c.result.reason; exitCode = $c.result.exitCode; seconds = 0; log = $c.logPath; command = $c.result.command; counts = $c.result.counts; failedTests = @(); reused = $true; reusedFrom = $c.runId }
            }
        }
        if (!$res) {
            Write-Host "[local-ci] stage $($st.name) ..."
            try { $res = & $st.body } catch { $res = New-Result 'FAIL' "stage threw: $($_.Exception.Message)" }
            if ($res.status -eq 'PASS' -and $res.log -and !$noReuseWhy) {
                [ordered]@{ runId = $RunId; inputKey = $key; logPath = $res.log; logSha256 = (Hash-File $res.log); result = $res } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $cacheFile
            }
        }
        $row = Merge-Row ([ordered]@{ name = $st.name; required = $st.required; inputKey = $key; reuseDisabled = $noReuseWhy }) $res
        if ($row.log) { $row.logSha256 = Try-Hash $row.log }
        $stages.Add([pscustomobject]$row)
        Write-Host "[local-ci] stage $($st.name): $($res.status) - $($res.reason)"
        if ($res.status -eq 'LOCK_BUSY') { $lockBusy = $true; break }
    }
    $report.artifactsAfter = & $dllPins
    $fp2 = Get-SourceFingerprint
    $report.fingerprint.overlaySha256End = $fp2.overlaySha256; $report.fingerprint.headEnd = $fp2.head
    $pathAfter = Get-UserPathInfo; $report.pathAfter = $pathAfter

    $req = @($stages | Where-Object { $_.name -ne 'preflight' -and $_.required })
    $allRun = @($stages | Where-Object { $_.name -ne 'preflight' })
    if ($lockBusy) { Finish 'LOCK_BUSY' 75 'a required lock is held by another process; nothing was forced'; $exit = 75 }
    elseif ($fp2.head -ne $fp.head -or $fp2.overlaySha256 -ne $fp.overlaySha256) { Finish 'INPUT_CHANGED' 3 'checkout inputs changed during the run; results are stale'; $exit = 3 }
    elseif ($pathAfter.sha256 -ne $pathBefore.sha256) { Finish 'FAIL' 1 'persistent user PATH drifted during the run (blocker, not auto-repaired)'; $exit = 1 }
    elseif ($allRun | Where-Object { $_.status -eq 'FAIL' }) { $names = ($allRun | Where-Object status -eq 'FAIL' | ForEach-Object name) -join ','; Finish 'FAIL' 1 "failed stage(s): $names"; $exit = 1 }
    elseif ($req | Where-Object { $_.status -in 'BLOCKED', 'SKIPPED' }) { $names = ($req | Where-Object { $_.status -in 'BLOCKED', 'SKIPPED' } | ForEach-Object name) -join ','; Finish 'INCOMPLETE' 4 "required stage(s) blocked/without evidence: $names"; $exit = 4 }
    elseif ($RequireAll -and ($allRun | Where-Object { $_.status -in 'BLOCKED', 'SKIPPED', 'KNOWN_BASELINE' })) { Finish 'INCOMPLETE' 4 '-RequireAll: optional/known-baseline gaps remain'; $exit = 4 }
    else {
        $kb = @($allRun | Where-Object status -eq 'KNOWN_BASELINE').Count
        Finish 'PASS' 0 "all required stages passed$(if ($kb) { "; $kb stage(s) have only known-baseline failures (labeled)" })"; $exit = 0
    }
} catch {
    Finish 'FAIL' 1 "internal error: $($_.Exception.Message)"; $exit = 1
} finally {
    Stop-Child
    if ($ciLock) { $ciLock.Dispose() }
    if ($fx -and (Test-Path -LiteralPath $fx) -and $fx.StartsWith((Join-Path $root '5. Data\Fixtures') + '\local-ci-', 'OrdinalIgnoreCase')) { Remove-Item -LiteralPath $fx -Recurse -Force -ErrorAction SilentlyContinue }
    $lines = Write-Reports
    $lines | Select-Object -First 40 | ForEach-Object { Write-Host $_ }
    Write-Host "[local-ci] report: $(Join-Path $runDir 'report.json')"
    exit $exit
}
