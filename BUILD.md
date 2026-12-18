# Building Muninn

Muninn targets Windows x64 with .NET 10, WPF, native C++, D3D11, FFmpeg, libmpv and SQLite. Install the Visual Studio C++ Build Tools with the Windows SDK. The dependency script uses `tar` for archives. For libmpv's `.7z` file, use a compatible Windows 11 tar or install 7-Zip at `%ProgramFiles%\7-Zip\7z.exe`.

## Standalone source preview

Extract the x64 .NET 10 SDK into `.quickclip-local\dotnet` in the checkout. This is the first SDK location checked by `scripts\dev.ps1`. Use a fresh PowerShell session at the checkout root. Inspect the dependency script before downloading its pinned assets. Keep these variables process-local.

```powershell
$ErrorActionPreference = 'Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$userPath = [string][Environment]::GetEnvironmentVariable('Path', 'User')
if ($userPath.Length -ge 8192 -or $userPath -match '(?i)(?:QuickClip|Muninn|\\Temp\\)[^;]*\.dotnet\\tools(?:;|$)') {
    throw 'Unsafe persistent user PATH. Stop before running the SDK.'
}
if ($env:MUNINN_DATA_DIR -or $env:QUICKCLIP_PERSONAL_DATA_DIR) {
    throw 'Use a fresh session without a profile override.'
}
$env:DOTNET_ROOT = (Resolve-Path .\.quickclip-local\dotnet).Path
$sdk = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
try {
    & .\scripts\get-deps.ps1
    & .\scripts\dev.ps1 -BuildOnly
    & $sdk test QuickClip.slnx -c Release -p:QuickClipProfile=Personal -p:RequireCaptureEngine=true
    if ($LASTEXITCODE) { throw 'Personal tests failed.' }
}
finally {
    if ([string][Environment]::GetEnvironmentVariable('Path', 'User') -cne $userPath) { throw 'Persistent user PATH changed.' }
}
```

The default startup test uses an in-memory store. The Windows adapter test writes a disposable HKCU key and requires explicit opt-in with `QUICKCLIP_TEST_STARTUP_REGISTRY=1` in an isolated environment authorized for registry changes. Hardware and interactive checks require separate qualification.

To launch, run `.\scripts\dev.ps1 -NoDevelopmentDiagnostics` in the same session. It builds and starts `bin\quickclip-personal\dev\Muninn.exe` with a persistent development profile under `bin\quickclip-personal\profile\Muninn`. Launching the executable directly without the profile variables selects the normal user profile. Close that development instance before rebuilding.

## Managed workspace

Use the workspace root's `Workspace.ps1` and the registered checkout's local CI wrapper. Follow [local workspace isolation and locking](docs/local-workspace.md). The workspace supplies its own SDK, shared dependencies, output directories and exclusive build lock. Keep standalone dependency downloads out of a shared checkout.

The solution and build parameters retain historical QuickClip names. Before distribution, review native dependencies, package contents, notices, signatures, update endpoints, migration and real hardware acceptance.
