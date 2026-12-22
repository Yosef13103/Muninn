# Windows SDK and C++ build tools are only required on the build machine.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDir)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$out=(Get-Item -LiteralPath $OutputDir).FullName
$source="$root\installer\Hrimthur"
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs=& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$env:Path="$(Split-Path $vswhere);$env:Path"
if(!$vs){throw 'Visual Studio C++ tools missing'}
$version=[version](& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationVersion)
$flags=if($version.Major -lt 17){'/await /std:c++17'}else{'/std:c++20'}
$cert=(Get-AuthenticodeSignature -LiteralPath "$out\Muninn.Hrimthur.msix").SignerCertificate
if ($cert.Subject -ne 'CN=Muninn Hrimthur' -or $cert.Issuer -ne $cert.Subject -or $cert.HasPrivateKey -or
    $cert.NotAfter -lt (Get-Date) -or $cert.NotBefore -gt (Get-Date)) {throw 'Unexpected package signer'}
$usage=@($cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' })
$constraints=@($cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.19' })
if ($constraints.Count -ne 1 -or $constraints[0].CertificateAuthority -ne $false -or
    $usage.Count -ne 1 -or $usage[0].EnhancedKeyUsages.Count -ne 1 -or
    $usage[0].EnhancedKeyUsages[0].Value -ne '1.3.6.1.5.5.7.3.3') {throw 'Unexpected certificate purpose'}
[IO.File]::WriteAllBytes("$out\Hrimthur.cer",$cert.RawData)
Copy-Item -LiteralPath "$root\src\Muninn\Assets\Muninn.ico" -Destination "$out\Muninn.ico"
Push-Location $out
try {
    $cmd='call "'+$vs+'\VC\Auxiliary\Build\vcvars64.bat" >nul && rc /nologo /fo Helper.res "'+$source+'\Helper.rc" && cl /nologo /O2 /W4 /EHsc /MT /DUNICODE /D_UNICODE /DNOMINMAX '+$flags+' "'+$source+'\Helper.cpp" Helper.res /link /OUT:Muninn.Hrimthur.exe /SUBSYSTEM:WINDOWS /DEPENDENTLOADFLAG:0x800 /MANIFEST:EMBED /MANIFESTUAC:"level=''requireAdministrator'' uiAccess=''false''" windowsapp.lib ole32.lib user32.lib shell32.lib shlwapi.lib advapi32.lib crypt32.lib'
    & cmd.exe /d /c $cmd
    if($LASTEXITCODE){throw 'Hrimthur helper build failed'}
    $cleanup = $cmd.Replace('rc /nologo','rc /nologo /d HRIMTHUR_CLEANUP').Replace('cl /nologo','cl /nologo /DHRIMTHUR_CLEANUP').Replace('Helper.res','Cleanup.res').Replace('requireAdministrator','asInvoker').Replace('/OUT:Muninn.Hrimthur.exe','/OUT:Muninn.Hrimthur.Cleanup.exe')
    & cmd.exe /d /c ($cleanup + ' uuid.lib')
    if($LASTEXITCODE){throw 'Hrimthur cleanup build failed'}
} finally {Pop-Location}
