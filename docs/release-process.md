# Hosted Windows builds and releases

GitHub Actions uses a disposable standard Windows runner, with the pinned x64
.NET SDK and existing SHA-256-checked native dependencies. Pull requests and
main pushes run Windows tests, exercise the update worker with disposable
fixtures, package the real installer and portable ZIP, and smoke-test setup.
The artifacts and TRX files are downloadable from the workflow run.

The build verifies the source SHA and produces candidate assets, SHA256SUMS.txt,
the portable payload manifest and build provenance. No automatic release or
tag change occurs on push or pull request.

## Prepare a new release

1. Change the Personal version in src/Muninn/Muninn.csproj and add
   docs/releases/v<version>.md. Merge reviewed source into main.
2. In Actions, run **Windows build and release candidate** on main. Select
   **prepare_release** and supply the exact new version.
3. The workflow verifies same-run assets, rejects existing tags/releases and
   prepares a **draft** with matching checksums. It does not go public or trigger
   OTA, and never clobbers existing assets.
4. Review the draft and perform real capture, playback, clipboard, physical
   Windows and exact installed upgrade acceptance. The maintainer publishes
   after those pass.

SignPath enrollment/signing is pending. Current artifacts are unsigned. Integrate
verified signing before checksums and publication. Hosted build/test gates are
not real-game/hardware acceptance.
