# Building Muninn

Muninn targets Windows x64 with .NET 10, WPF, native C++, D3D11, FFmpeg, libmpv and SQLite. Install the Visual Studio C++ Build Tools with the Windows SDK. The dependency script uses `tar` for archives. For libmpv's `.7z` file, use a compatible Windows 11 tar or install 7-Zip at `%ProgramFiles%\7-Zip\7z.exe`.

## Optional smaller update downloads

Keep both full packages on every release. To offer smaller downloads, use Python 3.10 or later with the exact previous release assets and the final target files after any signing. For example, to prepare updates from 0.7.0 to 0.7.1, run

```powershell
python scripts/make-update-delta.py previous/Muninn-0.7.0-setup.exe dist/Muninn-0.7.1-setup.exe
python scripts/make-update-delta.py previous/Muninn-0.7.0-win-x64.zip dist/Muninn-0.7.1-win-x64.zip
```

The script writes each optional `.from-0.7.0.delta` beside its target and skips savings below 5%. Attach generated files to the same release as their full packages. Repeat for other supported source versions. The updater needs a matching cached package. It verifies the reconstructed package against the full asset's size and SHA-256 and falls back to a full download when necessary.

## Windows build

Extract the x64 .NET 10 SDK into `.muninn-local\dotnet` in the checkout. This is the first SDK location checked by `scripts\dev.ps1`. Use a fresh PowerShell session at the checkout root. Inspect the dependency script before downloading its pinned assets. Keep these variables process-local.

```powershell
$ErrorActionPreference = 'Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$userPath = [string][Environment]::GetEnvironmentVariable('Path', 'User')
$toolPaths = $userPath.Split(';') | Where-Object {
    $folder = [Environment]::ExpandEnvironmentVariables($_).TrimEnd('\')
    $folder -match '\\\.dotnet\\tools$' -and $folder -ne "$env:USERPROFILE\.dotnet\tools"
}
if ($userPath.Length -ge 8192 -or $toolPaths) {
    throw 'Unsafe persistent user PATH. Stop before running the SDK.'
}
if ($env:MUNINN_DATA_DIR) {
    throw 'Use a fresh session without a profile override.'
}
$env:DOTNET_ROOT = (Resolve-Path .\.muninn-local\dotnet).Path
$sdk = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
$priorCI = $env:MUNINN_CI
try {
    & .\scripts\get-deps.ps1
    & .\scripts\dev.ps1 -BuildOnly
    $env:MUNINN_CI = '1'
    $env:MUNINN_DATA_DIR = Join-Path $env:TEMP ('muninn-tests-' + [guid]::NewGuid().ToString('N'))
    & $sdk test Muninn.slnx -c Release -p:MuninnProfile=Personal -p:RequireCaptureEngine=true
    if ($LASTEXITCODE) { throw 'Personal tests failed.' }
}
finally {
    $env:MUNINN_CI = $priorCI
    Remove-Item Env:MUNINN_DATA_DIR -ErrorAction SilentlyContinue
    if ([string][Environment]::GetEnvironmentVariable('Path', 'User') -cne $userPath) { throw 'Persistent user PATH changed.' }
}
```

The default startup test uses an in-memory store. The Windows adapter test writes a disposable HKCU key and requires explicit opt-in with `MUNINN_TEST_STARTUP_REGISTRY=1` in an isolated environment authorized for registry changes. Hardware and interactive checks require separate qualification.

To launch, run `.\scripts\dev.ps1 -NoDevelopmentDiagnostics` in the same session. It builds and starts `bin\muninn-personal\dev\Muninn.exe` with a persistent development profile under `bin\muninn-personal\profile\Muninn`. Launching the executable directly without the profile variables selects the normal user profile. Close that development instance before rebuilding.
