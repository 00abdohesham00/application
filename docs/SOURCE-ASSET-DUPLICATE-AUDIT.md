# Source Asset Duplicate Audit

The source asset duplicate audit complements signature classification with a read-only,
byte-for-byte duplicate check. It streams each eligible file through SHA-256 and groups
files with the same digest. It does not infer that differently encoded resources are
semantically equivalent.

## Safety and limits

- Maximum 100,000 input paths per audit.
- Maximum 2 GiB per file and 16 GiB aggregate bytes hashed.
- Uses a 1 MiB streaming buffer; it does not load complete assets into memory.
- Rejects reparse-point paths using the shared path-safety checks.
- Checks cancellation between input files and during streaming.
- Reports per-file IO, permission, and validation failures as warnings.
- Never deletes, renames, rewrites, or automatically deduplicates files.

The report includes the SHA-256 digest, byte size, and full paths for each duplicate
group. Consumers should treat a matching SHA-256 digest as strong evidence of
byte-identical content, not as proof that two different game resources have the same
meaning or are interchangeable.

This is an inventory aid for later package planning. It does not decrypt PS4 content,
decode proprietary formats, or convert assets for Xbox 360.
