# Building Muninn

The current Windows application uses .NET 10, WPF, native C++, D3D11, FFmpeg, libmpv and SQLite. Build prerequisites include the .NET 10 SDK, Visual Studio C++ Build Tools, the Windows SDK, and the extractor required by the dependency scripts.

From a reviewed checkout, inspect and use the pinned dependency and build scripts:

    powershell -NoProfile -File .\scripts\get-deps.ps1
    powershell -NoProfile -File .\scripts\dev.ps1 -BuildOnly
    dotnet test QuickClip.slnx -c Release -p:QuickClipProfile=Personal -p:RequireCaptureEngine=true

The existing solution and build parameter names remain historical internal identifiers. Use the workspace isolation and build locks documented in docs/local-workspace.md for local multi-worktree development.

A successful build does not constitute release approval. Review native dependencies, package contents, notices, signatures, update endpoints, migration, and real hardware acceptance before distribution.
