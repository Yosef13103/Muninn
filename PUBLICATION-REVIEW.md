# Publication checklist ? draft, not approval

- Preserve the existing GPL-3.0 LICENSE and all copyright notices. Preserve upstream attribution in a dedicated credits/notice file even if the product README no longer markets the predecessor.
- Audit exact FFmpeg configuration/license and corresponding source obligations, libmpv, OBS, ONNX, Kairos, installer dependencies, fonts, icons, sounds and store logos. Do not redistribute unresolved openWakeWord models.
- Audit Git history, staged source, secrets, local paths, recordings, generated binaries and release workflow triggers. Publish only a reviewed dev ref to the verified private Muninn repository; no release/tag/production push.
- Prepare real rights-cleared screenshots using generated or approved gameplay. Never present prototype screenshots as actual runtime.
- Add a prominent direct download link once an approved release exists. Add community/support links only after the owner chooses and configures them. No invented download counts or badges.
- Keep the old update endpoint available until the migration bridge and rollback are verified.
