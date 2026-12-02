# Contributing to Muninn

Discuss a bounded change before undertaking a broad rewrite. Use a separate branch, preserve existing behavior, add targeted regression tests and report skipped tests and hardware gaps. Do not commit recordings, generated caches, credentials, personal paths or raw diagnostic logs.

Bug reports should include the app version or commit, Windows version, relevant graphics/encoder configuration, expected and actual behavior, and safe reproduction steps. Use generated fixtures wherever possible. Never test capture on an unauthorized source.

Changes to recording permissions, migration, deletion, packaging or updater behavior require explicit review. See [build instructions](BUILD.md) and [security guidance](SECURITY.md).
