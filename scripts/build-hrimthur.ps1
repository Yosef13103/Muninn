# Optional Windows 11 add-on. Signs one package, never installs trust.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDir, [Parameter(Mandatory)][string]$MakeAppx)
$ErrorActionPreference = 'Stop'
$signTool = Join-Path (Split-Path $MakeAppx) 'signtool.exe'
if (!(Test-Path -LiteralPath $signTool -PathType Leaf)) { throw 'Missing SDK SignTool.' }
$root = Split-Path $PSScriptRoot
$out = (New-Item -ItemType Directory -Path $OutputDir).FullName
$manifest = "$root\installer\Hrimthur\AppxManifest.xml"
[xml]$identity = Get-Content -LiteralPath $manifest -Raw
[xml]$exe = Get-Content -LiteralPath "$root\src\Muninn\Personal.manifest" -Raw
$element = $exe.CreateElement('msix','urn:schemas-microsoft-com:msix.v1')
$element.SetAttribute('publisher',$identity.Package.Identity.Publisher)
$element.SetAttribute('packageName',$identity.Package.Identity.Name)
$element.SetAttribute('applicationId',$identity.Package.Applications.Application.Id)
$null = $exe.DocumentElement.AppendChild($element)
$exe.Save("$out\Personal.manifest")
@('[Files]'
  '"{0}" "AppxManifest.xml"' -f $manifest
  '"{0}\src\Muninn\Assets\Brand\app-64.png" "Hrimthur\app-64.png"' -f $root
  '"{0}\src\Muninn\Assets\Brand\app-48.png" "Hrimthur\app-48.png"' -f $root
) | Set-Content -LiteralPath "$out\identity.map" -Encoding Unicode
# External executable intentionally lives outside this package.
& $MakeAppx pack /nv /f "$out\identity.map" /p "$out\Muninn.Hrimthur.msix"
if ($LASTEXITCODE) { throw "MakeAppx failed ($LASTEXITCODE)" }

# Short-lived signing key. Only the public leaf travels inside the MSIX.
$parameters = @{
    Type = 'Custom'
    Subject = $identity.Package.Identity.Publisher
    CertStoreLocation = 'Cert:\CurrentUser\My'
    Provider = 'Microsoft Software Key Storage Provider'
    KeyExportPolicy = 'NonExportable'
    KeyAlgorithm = 'RSA'
    KeyLength = 3072
    HashAlgorithm = 'SHA256'
    KeyUsage = 'DigitalSignature'
    TextExtension = @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    NotAfter = (Get-Date).AddMonths(3)
}
$leaf = New-SelfSignedCertificate @parameters
try {
    & $signTool sign /fd SHA256 /s My /sha1 $leaf.Thumbprint "$out\Muninn.Hrimthur.msix"
    if ($LASTEXITCODE) { throw "SignTool failed ($LASTEXITCODE)" }
    Write-Host "Hrimthur public leaf SHA256 $($leaf.GetCertHashString('SHA256'))"
} finally {
    $path = "Cert:\CurrentUser\My\$($leaf.Thumbprint)"
    Remove-Item -LiteralPath $path -DeleteKey -Force
    if (Test-Path -LiteralPath $path) { throw 'Signing certificate cleanup failed.' }
}
& "$PSScriptRoot\build-hrimthur-helper.ps1" -OutputDir $out
