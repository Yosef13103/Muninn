# Third-party notices

Muninn is licensed under GPL-3.0 (see LICENSE). It incorporates work from [swiiftex/QuickClip](https://github.com/swiiftex/QuickClip) and the independently maintained QuickClip Personal development history. Original copyright, license and attribution notices remain applicable. Components below retain their own licenses. See [store logo notices](docs/store-logo-notices.md). FFmpeg, libmpv, Inno Setup, and other dependencies have separate terms; binary redistribution and corresponding-source obligations require the release audit. Source-only development publication does not approve redistribution of the dependency binaries or voice models.

## Offline voice clipping (`src/QuickClip/Recording/Voice/`)

- **Kairos 1.1.2** (commit `2df7237c`), GPL-2.0-or-later. Phrase matching, segmentation, resampling,
  enrollment and trigger code is copied or adapted from `src/Kairos/Engine/Voice/` and used here under
  GPL-3.0. Each file states what changed.
- **ONNX Runtime 1.30.0** (`Microsoft.ML.OnnxRuntime` NuGet package), MIT License,
  Copyright (c) Microsoft Corporation. Every build output carries its license and third-party notices
  as `licenses\ONNX-Runtime-LICENSE.txt` and `licenses\ONNX-Runtime-ThirdPartyNotices.txt`, copied
  unchanged from the restored package.
- **openWakeWord v0.5.1** `melspectrogram.onnx` and `embedding_model.onnx`. Kairos 1.1.2 ships them as
  Apache License 2.0 (the embedding is a re-implementation of Google's speech_embedding model, Apache-2.0).
  **Unresolved:** openWakeWord's README states that its code is Apache-2.0 but that "all of the included
  pre-trained models" are CC BY-NC-SA 4.0, and upstream has not said whether these two feature models
  are covered. CC BY-NC-SA 4.0 is non-commercial and not GPL-compatible. QuickClip therefore does not
  redistribute them.
- **Silero VAD** `silero_vad.onnx` (byte-identical to snakers4/silero-vad v4.0 `files/silero_vad.onnx`,
  as also packaged by openWakeWord v0.5.1), MIT License, Copyright (c) 2020-present Silero Team.

The model files are not part of this repository or of any published package. They are accepted only with
the exact sizes and SHA-256 hashes pinned in `SpeechModels.cs`. A local build may copy them from an existing
local folder (`-p:QuickClipVoiceModelsDir`, hash-checked) into `models\voice\` together with
`licenses\Apache-2.0.txt` and `licenses\Silero-VAD-LICENSE.txt`; publishing such a build is refused until the
openWakeWord license question is settled.

`tests/QuickClip.Tests/VoiceFixtureTests.cs` is adapted from Kairos 1.1.2's voice tests (GPL-2.0-or-later,
used under GPL-3.0). Its opt-in fixtures, Kairos's synthetic Windows text-to-speech WAVs, are not in this
repository; they are read from a local folder and accepted only with the sizes and SHA-256 hashes pinned there.

### QRCoder
Local QR encoding uses QRCoder 1.9.0 (MIT); see licenses/QRCoder-LICENSE.txt. No external QR service.

## Bundled OBS runtime candidate

OBS Studio 33.0.3 (GPL-2.0-or-later), official Windows x64 release. Exact upstream license: licenses/OBS-33.0.3-COPYING.txt in the source tree; obs-trial/OBS-33.0.3-COPYING.txt in the portable bundle. Release and source: https://github.com/obsproject/obs-studio/releases/tag/33.0.3. The full dependency notice and corresponding-source audit remains a separate distribution gate; this candidate is not approved for publication.
