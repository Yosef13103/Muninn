# Hosted-only packaging: ZIP and installer share one compiled payload.
param([Parameter(Mandatory)][string]$AcceptedInstallerAppId)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $AcceptedInstallerAppId -cne '{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}') {
    throw 'Requires a disposable hosted runner and accepted Muninn installer identity.'
}
$root = Split-Path -Parent $PSScriptRoot
$head = (git -C $root rev-parse HEAD).Trim()
if ($LASTEXITCODE -or $head -cne $env:GITHUB_SHA) { throw 'Source does not match workflow commit.' }
if (git -C $root status --porcelain --untracked-files=no) { throw 'Tracked inputs changed.' }
$obsManifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'obs-runtime-33.0.3.json') -Raw | ConvertFrom-Json
$obsSource = Join-Path $root ('deps\obs-' + $obsManifest.version)
$obsArchive = Join-Path $env:RUNNER_TEMP $obsManifest.archive
if (Test-Path -LiteralPath $obsSource) { throw 'Expected fresh OBS inputs.' }
$url = 'https://github.com/obsproject/obs-studio/releases/download/{0}/{1}' -f $obsManifest.version,$obsManifest.archive
$ProgressPreference = 'SilentlyContinue'
Invoke-WebRequest -Uri $url -OutFile $obsArchive -UseBasicParsing
if ((Get-FileHash -LiteralPath $obsArchive).Hash -ine $obsManifest.archiveSha256) { throw 'OBS archive hash mismatch.' }
New-Item -ItemType Directory -Path $obsSource | Out-Null
tar.exe -xf $obsArchive -C $obsSource
if ($LASTEXITCODE) { throw 'OBS extraction failed.' }
Remove-Item -LiteralPath $obsArchive
& (Join-Path $PSScriptRoot 'package.ps1') -Personal -PortableOnly -ObsRuntimeSource $obsSource
$out = Join-Path $root 'publish-personal'
$manifest = Get-Content -LiteralPath (Join-Path $out 'payload-manifest.json') -Raw | ConvertFrom-Json
if ($manifest.sourceHead -cne $head -or $manifest.version -notmatch '^\d+\.\d+\.\d+$') { throw 'Package source/version mismatch.' }
$version = $manifest.version
$zip = Join-Path $out "Muninn-$version-win-x64.zip"
if ((Get-FileHash -LiteralPath $zip).Hash -ine $manifest.portable.sha256) { throw 'ZIP digest mismatch.' }
# Preserve the verified portable ZIP and its manifest. The installed app
# does not contain portable launch instructions or its launcher.
$payload = Join-Path $out 'installer-payload'
Copy-Item -LiteralPath (Join-Path $out 'Muninn') -Destination $payload -Recurse
foreach ($name in 'Launch-Muninn-Portable.cmd','PORTABLE-README.txt','quickclip-install-files.txt') {
    Remove-Item -LiteralPath (Join-Path $payload $name) -ErrorAction Stop
}
. (Join-Path $PSScriptRoot 'package-payload.ps1')
Write-PersonalInstallInventory $payload
$display = $version -replace '\.0$',''
& (Join-Path $root 'deps\innosetup\ISCC.exe') /Q /DMuninnInstallerAccepted "/DAppVersion=$version" "/DNumericVersion=$version.0" "/DDisplayVersion=$display" "/DSourceDir=$payload" "/DOutputDir=$out" (Join-Path $root 'installer\Muninn.Personal.iss')
if ($LASTEXITCODE) { throw 'Installer compilation failed.' }
$setup = Join-Path $out "Muninn-$version-setup.exe"
if ((Get-Item -LiteralPath $setup).VersionInfo.FileVersion -ne "$version.0" -or
    (Get-Item -LiteralPath (Join-Path $payload 'Muninn.exe')).VersionInfo.FileVersion -ne "$version.0") {
    throw 'Installer/app version mismatch.'
}
$runtime = Start-Process -FilePath (Join-Path $payload 'Muninn.exe') -ArgumentList '--check-personal-runtime' -PassThru -Wait
if ($runtime.ExitCode -ne 0) { throw 'Self-contained runtime check failed.' }
$assets = @($setup,$zip)
$checksums = foreach ($asset in $assets) {
    '{0}  {1}' -f (Get-FileHash -LiteralPath $asset).Hash.ToLowerInvariant(),(Split-Path -Leaf $asset)
}
$checksums | Set-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Encoding ascii
[ordered]@{
    schema = 1
    source = $head
    version = $version
    signing = 'unsigned'
    files = @(foreach ($asset in $assets) {
        [ordered]@{ name = (Split-Path -Leaf $asset); size = (Get-Item -LiteralPath $asset).Length; sha256 = (Get-FileHash -LiteralPath $asset).Hash.ToLowerInvariant() }
    })
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $out 'build-provenance.json') -Encoding utf8
Write-Host "Verified unsigned Muninn $version setup and portable ZIP from $head"
