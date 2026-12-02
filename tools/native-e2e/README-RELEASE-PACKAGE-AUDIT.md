# QA04: offline Personal release evidence consistency gate

This is separate from package_candidate.py / package_containment.py (preview
packages with test fixtures). Do not use those preview packages as release
payloads. This tool does not build, copy, extract, install, fetch, sign or publish.
It does not create manifests or license documents. Main remains the sole
integration writer; PUB-01 through PUB-09 remain open independently.

## Inputs and invocation

Only use a quiescent, independently reviewed, owner-authorized disposable
bundle beneath Muninn/7. Evidence or Muninn/5. Data/Fixtures. Do not point at a
live installation, owner profile or active build. No implicit latest package.
Copy/prepare inputs separately under the existing containment rules.

- manifest.json: strict UTF-8 JSON, independently reviewed and SHA-256 pinned.
- payload/: exact staged self-contained Personal application files.
- portable.zip: exact produced ZIP, with Muninn/ top-level directory.
- installer.exe: exact produced installer (never executed here).
- installer-payload/: independently extracted application payload, without
  installation, generated uninstaller, shortcuts, registry or user data.
- evidence/: reviewed dependency archives, recipes, source/notice provenance
  records and exact build/extraction logs referenced by the manifest.

From the owned checkout, with an actual reviewed lowercase 64-hex manifest hash:

    py -3.12 -B tools/native-e2e/release_package_audit.py --bundle "<owned-bundle>" --manifest-sha256 "<reviewed-sha256>"

Exit 0 means evidence_consistent, not release readiness or legal clearance.
Exit 1 means rejected; only bounded reason codes are printed. No arbitrary
untrusted values/paths are echoed in rejection output. Every result keeps all
nine publication blockers open. No production policy override in the CLI.

## Manifest schema 1

Unknown, missing or duplicate keys are rejected. All paths are slash-separated,
relative, canonical ASCII Windows-safe names. Hashes are lowercase hex SHA-256.
All file references have exactly path, bytes (positive integer), sha256.
Payload file entries have those fields plus component (bytes may be zero).
The manifest is not generated or blessed by this tool.

Top-level keys:

- schema: integer 1; profile: Personal; head: 40-character lowercase Git commit;
  version: exact SemVer-shaped release identity (not owner version approval).
- recipe, packagingRecipe, installerRecipe: file references inside evidence/.
  recipe bytes must match the current shared get-deps.ps1 pin. Packaging and
  installer recipe bytes must be independently reviewed and pinned via manifest;
  future fixes to those recipes are expected, not silently constrained to the
  known old package.ps1.
- archives: exactly ffmpeg, libmpv, innosetup, each a file reference inside
  evidence/; actual archive bytes must match hardcoded local recipe pins. A
  recorded digest or cached extracted DLL alone is insufficient.
- files: complete staged payload list. No inferred component ownership or
  missing/extra bytes. Required payload file/owner pairs and component identities
  are explicit in REQUIRED_FILES and REQUIRED_COMPONENTS. Additional reviewed
  components/files are allowed. Every component owns files; every file has one
  component. All ffmpeg/ and web/ files have their designated component.
- components: list of records with id, version, licenses, notices, provenance,
  correspondingSource, buildRecipe. License and notice arrays name nonempty
  packaged text files owned by that component; blank or binary notices are rejected.\n  Distinct roles are required.
  Specific FFmpeg, libmpv and ONNX license/notice paths are required. Native
  components muninn, ffmpeg and libmpv must supply separate nonempty corresponding
  source and build-recipe evidence file references; other components may use
  null only where independent review establishes no corresponding obligation.
  All components must provide a distinct provenance JSON file reference in
  evidence/ with exactly component, version, payloadDigest and
  inputArchiveSha256 (the appropriate recipe pin for ffmpeg/libmpv, null otherwise).
- buildLog, extractionLog: exact, nonempty file references in evidence/.
- buildReceipt: JSON file reference in evidence/. Keys: head, profile, version,
  recipeSha256, packagingRecipeSha256, installerRecipeSha256, buildLogSha256,
  archiveSha256 (object mapping the three names to pins), payloadDigest.
- installerReceipt: JSON file reference in evidence/. Keys: installerSha256,
  payloadDigest, extractionLogSha256, method (nonempty reviewed extraction
  description). Binds the claimed extracted directory to the exact installer.
- portable and installer: file references to portable.zip and installer.exe
  respectively, relative to the bundle, not evidence/.

payloadDigest is SHA-256 over ASCII JSON of lexicographically sorted
[path, byteCount, sha256] rows using separators (comma, colon), no whitespace.
Component provenance uses only that component's rows. Build and installer
receipts use all rows. This avoids circular self-hashing of manifest/receipts.

quickclip-install-files.txt must enumerate the complete payload except itself,
using canonical slash or Windows backslash paths and no duplicate entries.
Both packaged forms must include that file. Existing package.ps1 archives the
portable before writing it; the actual recipe needs correction by Main.

## Fail-closed scope

Checks exact file/hash parity across the staged payload, ZIP contents (streamed
without extraction) and independently extracted installer payload. Rejects
malformed/duplicate JSON, case-colliding paths, traversal, reserved device names,
ADS, reparse points, hardlinks, special/encrypted/duplicate ZIP entries, size
mismatches, stale models, common private/media/credential paths and debug
artifacts. Entry and byte budgets are deliberately conservative. No extension
filter can prove privacy or absence of credentials. The separately approved
manifest is the allowlist, not a self-generated listing.

The current dependency policy is tied to the exact CRLF get-deps.ps1 bytes
matching the shared recipe hash, and its three archive hashes. A reviewed future
recipe/version change requires an explicit reviewed policy update. The current
native cache is missing required redistribution evidence; the tool deliberately
cannot clear it from cached DLLs. The self-contained runtime anchors are required
even though normal strict framework-dependent build output may not include them.
Actual new publish layout must be reviewed rather than weakening these checks.

## Limits and manual prerequisites

This validates consistency and presence of evidence, not its legal sufficiency,
truthfulness, authenticity or completeness. It does not prove archive extraction
lineage (especially opaque 7z), source-to-binary correspondence, completeness of
component decomposition/SBOM, matching source and license terms, provenance
rights for owner-supplied assets, correct build logs, actual installer extraction,
Authenticode signatures, installer behavior, vulnerability status or application
acceptance. Receipts are reviewer assertions bound to bytes, not signed
attestations. A knowingly fabricated but internally consistent manifest can pass
the structure; independent evidence review is mandatory. No external license or
vulnerability research is performed. Inputs must remain quiescent; path checks
and before/after hashes are not a sandbox against a racing malicious writer.
All nine PUB findings and owner-only publication gate remain active.

## Synthetic tests

    py -3.12 -B tools/native-e2e/test_release_package_audit.py

Tests create and clean only their uniquely named synthetic fixture directories
under Muninn/5. Data/Fixtures. Their fake archives, license placeholders and
receipts are explicitly synthetic, never actual dependency evidence. A test-only
in-process policy injection exercises the positive structural path; the
production CLI rejects synthetic recipe/archive pins. No license fabrication or
real package clearance is implied.
