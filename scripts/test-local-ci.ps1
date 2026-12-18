<#
.SYNOPSIS
    Self-test of scripts\local-ci.ps1 against the real checkout (about 40 s, no dotnet build, no tests, no profile writes).
    Exercises: pass path, fingerprint stability, lock contention (75), missing required evidence (4), failing real
    command (1), unknown stage (2). Exit 0 only if every expectation holds.
#>
$ErrorActionPreference = 'Stop'
$ci = Join-Path $PSScriptRoot 'local-ci.ps1'
$work = Split-Path -Parent $PSScriptRoot
$root = Split-Path -Parent (Split-Path -Parent $work)
$out = Join-Path $root '7. Evidence\local-ci\self-test'
$tag = [DateTime]::UtcNow.ToString('yyyyMMddHHmmss')
$pwsh = (Get-Process -Id $PID).Path
$fails = [Collections.Generic.List[string]]::new()
function Run-Ci([string]$id, [string[]]$more) {
    & $pwsh -NoProfile -NonInteractive -File $ci @more -OutRoot $out -RunId "$tag-$id" *> $null
    [pscustomobject]@{ code = $LASTEXITCODE; report = Get-Content -Raw (Join-Path $out "$tag-$id\report.json") | ConvertFrom-Json }
}
function Expect([string]$name, $actual, $expected) {
    if ($actual -ne $expected) { $fails.Add("$name expected $expected got $actual"); Write-Host "FAIL $name (expected $expected, got $actual)" } else { Write-Host "ok   $name = $actual" }
}
$a = Run-Ci 'pass-a' @('-Preset', 'qualification', '-Only', 'scripts-parse'); Expect 'pass path exit' $a.code 0
$b = Run-Ci 'pass-b' @('-Preset', 'qualification', '-Only', 'scripts-parse')
Expect 'fingerprint stable across runs' $b.report.fingerprint.overlaySha256 $a.report.fingerprint.overlaySha256
Expect 'fingerprint unchanged within run' $a.report.fingerprint.overlaySha256End $a.report.fingerprint.overlaySha256
$hash = [BitConverter]::ToString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($work.ToUpperInvariant()))).Replace('-', '')
$held = [IO.File]::Open((Join-Path $root "4. Shared\Locks\local-ci-$hash.lock"), 'OpenOrCreate', 'ReadWrite', 'None')
try { $l = Run-Ci 'lock' @('-Preset', 'fast'); Expect 'lock contention exit' $l.code 75; Expect 'lock contention verdict' $l.report.verdict 'LOCK_BUSY' } finally { $held.Dispose() }
$n = Run-Ci 'nobundle' @('-Preset', 'package', '-Only', 'bundle-audit'); Expect 'missing required evidence exit' $n.code 4; Expect 'missing evidence verdict' $n.report.verdict 'INCOMPLETE'
$bad = Join-Path $out "$tag-bundle-input"; New-Item -ItemType Directory -Force $bad | Out-Null; '{}' | Set-Content (Join-Path $bad 'manifest.json')
$f = Run-Ci 'badbundle' @('-Preset', 'package', '-Only', 'bundle-audit', '-Bundle', $bad, '-ManifestSha256', ('0' * 64)); Expect 'failing real command exit' $f.code 1
Expect 'failing stage status' ($f.report.stages | Where-Object name -eq 'bundle-audit').status 'FAIL'
# -Reuse must replay only identical inputs: environment and gitignored inputs are part of the key.
$null = Run-Ci 'reuse-0' @('-Preset', 'qualification', '-Only', 'scripts-parse', '-Reuse')
$r1 = Run-Ci 'reuse-1' @('-Preset', 'qualification', '-Only', 'scripts-parse', '-Reuse')
Expect 'identical inputs are reused' ([bool]($r1.report.stages | Where-Object name -eq 'scripts-parse').reused) $true
$env:MUNINN_LOCAL_CI_SELFTEST_PROBE = '1'
try { $r2 = Run-Ci 'reuse-env' @('-Preset', 'qualification', '-Only', 'scripts-parse', '-Reuse') } finally { Remove-Item Env:MUNINN_LOCAL_CI_SELFTEST_PROBE }
Expect 'a changed MUNINN_* variable disables reuse' ([bool]($r2.report.stages | Where-Object name -eq 'scripts-parse').reused) $false
$probeDir = Join-Path $work '.ai\local'; $madeDir = !(Test-Path $probeDir); New-Item -ItemType Directory -Force $probeDir | Out-Null
$probe = Join-Path $probeDir "ci-selftest-$tag.txt"; Set-Content $probe 'x'
try { $r3 = Run-Ci 'reuse-ignored' @('-Preset', 'qualification', '-Only', 'scripts-parse', '-Reuse') } finally { Remove-Item $probe -Force; if ($madeDir) { Remove-Item $probeDir -Force -ErrorAction SilentlyContinue } }
Expect 'a changed gitignored input disables reuse' ([bool]($r3.report.stages | Where-Object name -eq 'scripts-parse').reused) $false
$q = Run-Ci 'e2e-needs-candidate' @('-Preset', 'qualification', '-Only', 'e2e-harness-verify')
Expect 'e2e verify without a candidate pin is BLOCKED, never PASS' ($q.report.stages | Where-Object name -eq 'e2e-harness-verify').status 'BLOCKED'
Expect 'e2e blocked run is INCOMPLETE (exit 4)' $q.code 4
$multi = Run-Ci 'multi' @('-Preset', 'qualification', '-Only', 'scripts-parse, e2e-harness-verify')
Expect 'multiple stages keep the blocked candidate gate' $multi.code 4
Expect 'trimmed comma list runs exactly the requested stages plus preflight' ($multi.report.stages.name -join ',') 'preflight,scripts-parse,e2e-harness-verify'
$empty = Run-Ci 'empty-stage' @('-Preset', 'qualification', '-Only', 'scripts-parse,')
Expect 'empty stage is rejected before running the subset' $empty.code 2
$u = Run-Ci 'unknown' @('-Preset', 'fast', '-Only', 'nonesuch'); Expect 'unknown stage exit' $u.code 2
if ($fails.Count) { Write-Host "local-ci self-test FAILED: $($fails.Count)"; exit 1 }
Write-Host 'local-ci self-test PASSED'
