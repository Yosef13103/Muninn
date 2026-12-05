param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Destination
)

$ErrorActionPreference = 'Stop'
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'obs-runtime-32.2.2.json') -Raw | ConvertFrom-Json
if (Test-Path -LiteralPath $Destination) {
    throw "OBS runtime destination already exists: $Destination"
}
$sourceRoot = (Get-Item -LiteralPath $Source).FullName
foreach ($entry in $manifest.files) {
    $file = Get-Item -LiteralPath (Join-Path $sourceRoot $entry.path)
    if ($file.PSIsContainer -or $file.Length -ne $entry.bytes -or
        (Get-FileHash -LiteralPath $file.FullName).Hash -ne $entry.sha256) {
        throw "OBS $($manifest.version) runtime pin mismatch: $($entry.path)"
    }
}
foreach ($entry in $manifest.files) {
    $target = Join-Path $Destination $entry.path
    [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
    Copy-Item -LiteralPath (Join-Path $sourceRoot $entry.path) -Destination $target
    if ((Get-FileHash -LiteralPath $target).Hash -ne $entry.sha256) {
        throw "Staged OBS runtime pin mismatch: $($entry.path)"
    }
}
Write-Host "Staged OBS $($manifest.version) $($manifest.platform), $($manifest.files.Count) pinned files."
