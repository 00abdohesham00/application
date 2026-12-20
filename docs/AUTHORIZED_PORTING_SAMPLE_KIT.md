# Authorized Porting Sample Kit

## Purpose

The Sample Kit Exporter creates a small, reproducible evidence bundle from files the user explicitly selects. It is intended to let a developer share format evidence, validate parser behavior, or preserve a compact fixture without uploading an entire game installation.

The exporter does not recursively scan a game directory, infer which files should be included, decrypt PS4 PKG/PFS content, bypass DRM, or decode proprietary game resources.

## Workflow

Call `PortingSampleKitService.Create` with one to 32 explicit `PortingSampleKitInput` entries. Each entry supplies:
- An existing source file path.
- A plain output filename (no directories or traversal).
- A short purpose label explaining why the sample matters.

The exporter holds each source open read-only while copying, rejects reparse points in source paths, rejects duplicate sources and output names, and enforces 128 MiB per file and 512 MiB aggregate limits. The destination must not already exist. Files are copied to a sibling staging directory and published with a same-volume directory move only after all payloads, the manifest, and the README have been written.

## Evidence

`porting-sample-kit.json` records schema version, creation time, declared scope, file names, purpose labels, exact byte lengths, SHA-256 hashes, total bytes, and limitations. `README.txt` explains the kit's intended use and redistribution caution.

`PortingSampleKitVerifier.Verify` independently reopens the kit, rejects duplicate JSON properties and invalid manifest fields, checks every payload length and SHA-256, and compares the actual directory contents against the exact expected file set. It reports mismatches instead of silently repairing or replacing files.

## Limits and interpretation

A matching SHA-256 proves that a copied file is byte-identical to the bytes read during export. It does not prove that a guessed file extension, archive mapping, codec, mesh layout, texture format, or game-version interpretation is correct. Real-title format claims still require authorized samples from the exact title/build and independent parser validation.

The tool is a local research/evidence utility. Do not distribute copyrighted game assets without authorization. When sharing findings publicly, prefer the manifest metadata and hashes rather than the game payloads.
