<#
.SYNOPSIS
    Installs the hash-pinned Python dependencies of tools/native-e2e into the shared project-local site dir.
.DESCRIPTION
    Uses `pip install --require-hashes --only-binary=:all: --no-deps --target` from scripts/python-e2e-requirements.txt, so a
    wheel whose sha256 differs from the pin is refused. Never touches the global or user site-packages and never edits PATH
    or settings. Needs official PyPI network access once. Refuses to replace an existing dir unless -Replace (then removes
    only <root>\4. Shared\Dependencies\python-e2e\site). Afterwards verifies the tree against scripts/local-ci-python-deps.json.
#>
[CmdletBinding()]
param([switch]$Replace)
$ErrorActionPreference = 'Stop'
$work = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$root = Split-Path -Parent (Split-Path -Parent $work)
. (Join-Path $PSScriptRoot 'local-ci-pydeps.ps1')
$site = Get-PyDepsDir $root
$expectedParent = Join-Path $root '4. Shared\Dependencies\python-e2e'
$lockFile = Join-Path $PSScriptRoot 'local-ci-python-deps.json'
if (Test-Path -LiteralPath $site) {
    if (!$Replace) { Write-Error "Dependency dir exists: $site. Pass -Replace to reinstall (removes only that dir)."; exit 2 }
    if ((Split-Path -Parent $site) -ne $expectedParent) { Write-Error 'Refusing to delete an unexpected path.'; exit 2 }
    Remove-Item -LiteralPath $site -Recurse -Force
}
$py = (Get-Command python.exe -ErrorAction Stop).Source
$env:PYTHONNOUSERSITE = '1'; $env:PIP_REQUIRE_VIRTUALENV = ''
& $py -I -m pip install --require-hashes --only-binary=:all: --no-deps --no-cache-dir --disable-pip-version-check --target $site -r (Join-Path $PSScriptRoot 'python-e2e-requirements.txt')
if ($LASTEXITCODE) { Write-Error "pip failed ($LASTEXITCODE)"; exit 1 }
$r = Test-PyDeps $root $lockFile
Write-Host "[python-e2e-deps] $($r.reason); ok=$($r.ok); tree=$($r.treeSha256)"
exit $(if ($r.ok) { 0 } else { 1 })
