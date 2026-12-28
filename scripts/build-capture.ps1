<#
.SYNOPSIS
    Builds the native recording engine (MuninnCapture.dll) into src\Muninn.Capture\bin.

.DESCRIPTION
    Needs Visual Studio's C++ tools and the FFmpeg headers from scripts\get-deps.ps1 (deps\ffmpeg-dev).
    The Muninn project runs this automatically when the engine sources change.
#>
param([switch]$ReplayStopFixture)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$src = Join-Path $root 'src\Muninn.Capture'
$out = Join-Path $src 'bin'
$binary = 'MuninnCapture'
$fixtureFlags = ''
if ($ReplayStopFixture) {
    # Never place fixture objects, exports or DLLs in the application build or native cache.
    $out = Join-Path $root 'tests\Muninn.Tests\obj\ReplayStopFixture'
    $binary = 'ReplayStopFixture'
    $fixtureFlags = '/DQC_REPLAY_STOP_FIXTURE '
}
$ffdev = Join-Path $root 'deps\ffmpeg-dev'
if (-not (Test-Path (Join-Path $ffdev 'include\libavcodec\avcodec.h'))) { throw 'FFmpeg headers are missing; run scripts\get-deps.ps1.' }
New-Item -ItemType Directory -Force -Path $out | Out-Null

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = if (Test-Path $vswhere) { & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath }
if (-not $vs) { throw 'Visual Studio C++ build tools were not found (needed to build the recording engine).' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
$vsVersionText = if (Test-Path $vswhere) { & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationVersion }
$vsVersion = [version]::Parse($vsVersionText)
# The Windows SDK shipped with VS2019 requires the old C++/WinRT experimental
# coroutine header. VS2022+ uses standard C++20 coroutines; VS2026 rejects /await.
$groupCoroutineFlags = if ($vsVersion.Major -lt 17) { '/await /std:c++17' } else { '/std:c++20' }

$sources = (Get-ChildItem $src -Filter *.cpp | Where-Object Name -notin @('GroupCapture.cpp','CameraCapture.cpp') | ForEach-Object { "`"$($_.FullName)`"" }) -join ' '
$libs = 'avcodec.lib avformat.lib avfilter.lib avutil.lib swresample.lib swscale.lib dxgi.lib d3d11.lib d3dcompiler.lib runtimeobject.lib windowsapp.lib ole32.lib avrt.lib mmdevapi.lib winmm.lib user32.lib dwmapi.lib gdi32.lib mf.lib mfplat.lib mfuuid.lib delayimp.lib'
$optionalMediaFoundation = '/DELAYLOAD:MF.dll /DELAYLOAD:MFPlat.DLL'
$commands = @(
    "call `"$vcvars`" >nul 2>nul",
    "cl /nologo /O2 /EHsc $groupCoroutineFlags /MT /W4 /DUNICODE /D_UNICODE /external:I `"$ffdev\include`" /external:W0 ${fixtureFlags}/c /Fo`"$out\GroupCapture.obj`" `"$src\GroupCapture.cpp`"",
    "cl /nologo /O2 /EHsc $groupCoroutineFlags /MT /W4 /DUNICODE /D_UNICODE /external:I `"$ffdev\include`" /external:W0 ${fixtureFlags}/c /Fo`"$out\CameraCapture.obj`" `"$src\CameraCapture.cpp`"",
    "cl /nologo /O2 /EHsc /std:c++20 /MT /W4 /DUNICODE /D_UNICODE /external:I `"$ffdev\include`" /external:W0 /LD ${fixtureFlags}/Fo`"$out\\`" $sources `"$out\GroupCapture.obj`" `"$out\CameraCapture.obj`" /link /OUT:`"$out\$binary.dll`" /IMPLIB:`"$out\$binary.lib`" /LIBPATH:`"$ffdev\lib`" $optionalMediaFoundation $libs"
) -join ' && '
cmd /c $commands
if ($LASTEXITCODE -ne 0) { throw 'Building the recording engine failed.' }
