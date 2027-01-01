# Build on a disposable runner only. This never uploads a release or installs certificate trust.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or $env:GITHUB_REPOSITORY -ne 'Yosef13103/Muninn') {
    throw 'Requires a disposable GitHub-hosted Windows runner.'
}
$root = Split-Path $PSScriptRoot
Set-Location $root
$lab = (New-Item -ItemType Directory "$root\verification").FullName
$env:RUNNER_TEMP = $env:TMP = $env:TEMP = $lab
$env:DOTNET_CLI_HOME = "$lab\cli"
$env:NUGET_PACKAGES = "$lab\nuget"
$previous = 'https://github.com/Yosef13103/Muninn/releases/download/v0.7.2'
function Get-PreviousAsset([string]$File, [string]$Hash) {
    Invoke-WebRequest "$previous/$File" -OutFile "$lab\$File" -MaximumRetryCount 2
    if ((Get-FileHash "$lab\$File").Hash -ne $Hash) { throw "Invalid pinned 0.7.2 asset $File" }
}
Get-PreviousAsset Muninn-0.7.2-setup.exe 700f5952e5ca8c90c74a65d718f40d62c3264aeef8bafae1eafc644d1ea48b00
Get-PreviousAsset Muninn-0.7.2-win-x64.zip 89614ea78b1e8c3fdfbef771a779910412552af0b8becbc280635ce8f55832ca
# Reuse only the previous OBS runtime. stage-obs-runtime.ps1 verifies every file independently.
tar -xf "$lab\Muninn-0.7.2-win-x64.zip" -C $lab Muninn/obs-trial/runtime
if ($LASTEXITCODE) { throw 'Could not extract pinned OBS files' }
& "$PSScriptRoot\get-deps.ps1"
& "$PSScriptRoot\test-personal-upgrade.ps1" -AcceptedInstallerAppId '{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}'
& "$PSScriptRoot\package.ps1" -Personal -PortableOnly -ObsRuntimeSource "$lab\Muninn\obs-trial\runtime"

$out = "$root\publish-personal"
$zip = "$out\Muninn-0.8.0-win-x64.zip"
$installer = "$out\Muninn-0.8.0-setup.exe"
if (!(Test-Path $zip) -or (Get-Item "$out\Muninn\Muninn.exe").VersionInfo.FileVersion -ne '0.8.0.0') {
    throw 'Wrong portable version'
}
$kit = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+\.0$' -and (Test-Path "$($_.FullName)\x64\makeappx.exe") } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$sdk = "$($kit.FullName)\x64"
$extras = "$lab\add-on"
powershell.exe -NoProfile -File "$PSScriptRoot\build-hrimthur.ps1" -OutputDir $extras -MakeAppx "$sdk\makeappx.exe"
if ($LASTEXITCODE) { throw 'Hrimthur build failed' }
$leaf = (Get-AuthenticodeSignature "$extras\Muninn.Hrimthur.msix").SignerCertificate
if (!$leaf -or $leaf.HasPrivateKey -or (Test-Path "Cert:\CurrentUser\My\$($leaf.Thumbprint)")) { throw 'Signing key cleanup failed' }
$app = "$lab\setup-payload"
dotnet publish src/Muninn/Muninn.csproj -r win-x64 -c Release -o $app --self-contained true -p:MuninnProfile=Personal -p:RequireCaptureEngine=true "-p:HrimthurDir=$extras" -p:DebugType=none -v q
if ($LASTEXITCODE) { throw 'Setup publish failed' }
foreach ($file in 'onnxruntime.lib','onnxruntime_providers_shared.lib','Microsoft.Web.WebView2.Core.xml','Microsoft.Web.WebView2.WinForms.xml','Microsoft.Web.WebView2.Wpf.xml') {
    if (Test-Path "$app\$file") { Remove-Item -LiteralPath "$app\$file" }
}
Copy-Item -LiteralPath "$out\Muninn\obs-trial" -Destination $app -Recurse
Copy-Item -LiteralPath "$extras\Personal.manifest" -Destination $out
& "$PSScriptRoot\build-hrimthur-setup.ps1" -PublishedApp $app -OutputDir $out -Iscc "$root\deps\innosetup\ISCC.exe" -Mt "$sdk\mt.exe"
if (!(Test-Path $installer)) { throw 'Missing candidate installer' }

# Test the released setup and the exact candidate in the same destination.
$place = "$lab\Previous Version\Muninn"
function Install-Checked([string]$File, [string]$Version, [string]$Update) {
    $arguments = "/SP- /VERYSILENT /NORESTART /SUPPRESSMSGBOXES $Update /DIR=""" + $place + """ /LOG=""" + $lab + "\$Version.log"""
    $proc = Start-Process -FilePath $File -ArgumentList $arguments -Wait -PassThru
    if ($proc.ExitCode) {
        Select-String -Path "$lab\$Version.log" -Pattern 'in use|DeleteFile|MoveFile|RestartManager|Defaulting|error|abort|could not|exception' -Context 4,1 | Select-Object -First 40 | ForEach-Object { $_.Context.PreContext; $_.Line; $_.Context.PostContext }
        Get-Content "$lab\$Version.log" -Tail 10
        throw "Installation failed ($($proc.ExitCode))"
    }
    $reg = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}_is1'
    if ((Get-Item "$place\Muninn.exe").VersionInfo.FileVersion -ne "$Version.0" -or
        (Get-ItemProperty 'HKCU:\Software\Muninn\Install').Executable -ne "$place\Muninn.exe" -or
        $reg.DisplayVersion -ne $Version -or $reg.InstallLocation.TrimEnd('\') -ne $place) {
        throw "Wrong installation or registration after $Version"
    }
}
Install-Checked "$lab\Muninn-0.7.2-setup.exe" '0.7.2' ''
$before = (Get-Acl $place).Sddl
$sentinel = "$place\preserve-this.txt"
Set-Content $sentinel 'untouched user file'
$hash = (Get-FileHash $sentinel).Hash
# A game keeps the capture hook loaded after Muninn closes. The update must still succeed.
Add-Type -Name Loader -Namespace Verify -MemberDefinition '[DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern IntPtr LoadLibrary(string path);'
$held = "$place\obs-trial\runtime\core\win-capture\data\graphics-hook64.dll"
if ([Verify.Loader]::LoadLibrary($held) -eq [IntPtr]::Zero) { throw 'Could not hold the capture hook' }
Install-Checked $installer '0.8.0' '/QCUPDATE=0.7.2'
if ((Get-FileHash $sentinel).Hash -ne $hash -or (Get-Acl $place).Sddl -ne $before) {
    throw 'In-place update changed the user file or folder ACL'
}
. "$PSScriptRoot\package-payload.ps1"
$hasAddon = Test-Path "$place\Hrimthur\Muninn.Hrimthur.msix"
if ([Environment]::OSVersion.Version.Build -lt 22000 -and $hasAddon) { throw 'Hrimthur requires Windows 11.' }
if (!$hasAddon -and (Test-Path "$place\Hrimthur")) { throw 'Unexpected optional directory on a standard install.' }
. "$root\src\Muninn\Updates\PersonalInstall.ps1"
$null = Read-OwnedFiles $place @('preserve-this.txt')
$pins = @(Get-PackagePayloadPins $app)
foreach ($pin in $pins) {
    if (!$hasAddon -and $pin.path.StartsWith('Hrimthur/')) { continue }
    $digest = if ($hasAddon -and $pin.path -eq 'Muninn.exe') { (Get-FileHash "$out\HrimthurHost.exe").Hash } else { $pin.sha256 }
    if (!$hasAddon -and $pin.path -eq 'quickclip-install-files.txt') { $digest = (Get-FileHash "$out\standard-install-files.txt").Hash }
    if ((Get-FileHash -LiteralPath (Join-Path $place $pin.path)).Hash -ne $digest) { throw "Installed payload mismatch $($pin.path)" }
}
Write-Host "PASS upgraded 0.7.2 to 0.8.0, registration, ACL, user file, inventory and payload hashes. Optional host supported = $hasAddon"
$remove = Start-Process "$place\unins000.exe" -ArgumentList '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES' -PassThru -Wait
if ($remove.ExitCode -or (Test-Path "$place\Muninn.exe") -or (Get-FileHash $sentinel).Hash -ne $hash) { throw 'Uninstall failed' }
& "$PSScriptRoot\test-personal-installer.ps1"
$receipt = [ordered]@{
    commit = $env:GITHUB_SHA
    version = '0.8.0'
    setup = (Get-FileHash $installer).Hash
    portable = (Get-FileHash $zip).Hash
    addonExpiryUtc = $leaf.NotAfter.ToUniversalTime().ToString('u')
    addonCertificateSha256 = $leaf.GetCertHashString('SHA256')
    installedOptionalHost = $hasAddon
    checks = @('portable inventory','worker fixture','0.7.2 to 0.8.0','uninstall','clean setup','update with loaded capture hook')
}
$receipt | ConvertTo-Json | Set-Content "$out\verification.json"
Get-Content "$out\verification.json"
