# Versioning

Use plain `0.y.z` versions for private development and preview builds. First integrated build: `0.1.0`. Increment minor for meaningful milestones; patch for bug fixes. `0.9.x` is a suggested stabilization phase, not a required sequence. `1.0.0` is the first stable public release, gated by owner acceptance, capture/replay correctness, Windows compatibility, performance, installer/update and licensing checks. No release or tag is created by this branding commit.

GitHub preview releases may be marked as prereleases without adding a suffix to the version. Alpha/beta/RC labels are optional communication labels, not the default numbering convention. After 1.0.0 use semantic versioning for compatibility-relevant changes. Track build identity with exact commit SHA.
