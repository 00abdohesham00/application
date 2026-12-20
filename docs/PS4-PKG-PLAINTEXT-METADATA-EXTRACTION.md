# PS4 PKG plaintext metadata extraction

## Purpose

`Ps4PkgUnencryptedMetadataExtractor` reads the validated PKG entry table and copies only a conservative allowlist of known plaintext metadata files into a separate output directory. It does not decrypt PKG entries, open the signed/encrypted PFS image, or extract game assets.

The entry-table reader reuses `Ps4PkgHeaderInspector` validation and rejects invalid entry-table ranges, out-of-package payloads and entries overlapping the fixed header or entry table before copying any payload.

## Allowlisted entries

The initial allowlist is limited to public plaintext metadata/file IDs:

- `0x1000` — `param.sfo`
- `0x1001`–`0x1005` — PlayGo chunk/manifest and pronunciation metadata
- `0x1008`–`0x100A` — app PlayGo metadata
- `0x1200`, `0x1220`, `0x1240` — icon, background image and sound metadata
- `0x1260` — change-info XML
- `0x1280`, `0x12A0` — DDS icon/background metadata
- `0x1400` — trophy metadata

This is a fixed ID-to-path map. The extractor does not trust filenames supplied by an unparsed entry-name table.

## Safety and output

- The PKG entry table is capped at 100,000 records for extraction planning.
- Invalid payload ranges stop extraction before the output folder is created.
- Encrypted entries are recorded as skipped; no key derivation or decryption is attempted.
- Each copied entry is limited to 256 MiB and the aggregate copied payload is limited to 1 GiB.
- Reparse points are rejected along source and destination paths.
- Output must be a new or empty directory. Existing files are never overwritten.
- Files are staged, copied with cancellation checks, SHA-256 hashed and then committed.
- A portable JSON report records the source filename, content ID, extracted paths/sizes/hashes, skipped entries and limitations. It does not record an absolute source path.

## Desktop workflow

1. Select **Extract PKG Metadata** in the application header.
2. Choose an authorized PS4 `.pkg` file.
3. Choose a new or empty output folder.
4. Review the copied plaintext entries, skipped-entry reasons and SHA-256 report.

## Explicit limitations

The signed/encrypted PFS image is not decrypted, mounted, parsed or extracted. The nested PFSC payload and game-content archive formats are not opened. This feature does not bypass DRM, derive entitlement keys, decode proprietary models/textures/materials/animations, or produce Xbox 360 resources.

The documented PKG structure distinguishes ordinary plaintext metadata entries from the signed/encrypted PFS image. The plaintext allowlist follows public PKG entry tables and published entry-ID notes; individual packages can vary, so every source range is validated before copying.


## Read-back verification

Every staged extraction is now reopened and verified before any staged file is published. The verifier checks:

- Report schema and aggregate entry/byte counts.
- Each output path against the same fixed allowlist used by extraction.
- No rooted paths, traversal segments, alternate separators, or reparse points.
- Exact output file lengths and SHA-256 values using bounded streaming reads.
- No unexpected or unlisted files in the extraction tree.
- Per-entry and aggregate size limits and cancellation.

The verifier can also be run independently against an existing output folder through `Ps4PkgMetadataExtractionVerifier`. It verifies the bytes against the extraction report; it does not validate PS4 signatures, parse the semantics of SFO/XML/PlayGo files, or prove that a package is authentic.


The folder inventory is audited without recursive traversal through reparse points. Empty and nested directories are checked against the parent directories required by the allowlisted output paths, and an inventory-entry ceiling bounds the audit. Unexpected empty directories are therefore rejected just like unexpected files.


## Strict extraction-report validation

The read-back verifier now parses the report as bounded JSON before deserialization. It rejects non-object roots, comments, nesting beyond 32 levels, duplicate or case-variant properties, and unknown properties at the report and extracted/skipped-entry levels. It also validates the limitations array shape. The report is read through a bounded file handle and checked for growth while being read. Focused tests cover duplicate root properties, unknown nested fields, a non-object root, and JSON comments.


The report schema now also requires every defined root property and every extracted/skipped-entry property to be present, not merely permitted. The verifier rejects incomplete records rather than allowing serializer defaults to stand in for omitted metadata. It also bounds the source filename, content ID, entry counts, aggregate byte count and limitations, and validates every skipped-entry name and reason for length and control characters. Focused tests reject oversized skipped-entry reasons and empty limitations.


The verifier also binds every extracted entry ID to its exact fixed output path. A report cannot relabel an arbitrary PKG entry as `param.sfo` or another allowlisted file merely by editing its manifest; the numeric entry ID and path must match the extractor's fixed map.

## Source-package provenance verification

The desktop workflow now offers **Verify PKG Extraction**. In addition to checking the output folder against its manifest, it asks for the original PKG, validates the source header and entry table, maps every extracted/skipped report record back to a source entry, and recomputes SHA-256 directly from each extracted plaintext source payload. It detects a report paired with the wrong PKG even when the entry IDs and content ID are otherwise the same. The source and output remain read-only; no encrypted entry or PFS payload is decrypted.


The provenance verifier indexes the source entry table by numeric entry ID and by the exact (entry ID, known name) pair before matching report records. This avoids repeatedly scanning the full table for each extracted/skipped record on large inventories. Duplicate IDs for extracted entries remain ambiguous and are rejected rather than guessed; repeated skipped records with the same ID/name are matched deterministically to distinct source records. A focused regression fixture exercises 10,000 repeated skipped-entry IDs.


## Automatic PARAM.SFO interpretation

When extraction produces `param.sfo`, the desktop workflow now parses it with the bounded binary SFO inspector and displays the SFO version and entry count, title, title ID, content ID, application/package/content versions, category, required system version, and both the decoded application type and its raw numeric code. Up to eight localized title fields are shown; additional localized titles are counted rather than flooding the completion dialog. Parsing runs off the UI thread after extraction has committed, and the extraction-cancel control is disabled during this optional interpretation step so a completed extraction is not mislabeled as cancelled. Duplicate or malformed identity fields remain warnings/unknown values rather than being guessed. If the SFO content ID differs from the PKG header content ID, the result explicitly flags the discrepancy. The SFO bytes remain unchanged.

## Independent source-policy verification

Source provenance verification does more than match report records to PKG entry IDs and payload hashes. It replays the extractor's deterministic eligibility rules against the source entry table in original order:

- encrypted entries must be skipped without decryption;
- entries outside the fixed plaintext metadata allowlist must be skipped;
- empty entries, entries over the 256 MiB per-entry limit, and entries that would exceed the 1 GiB aggregate limit must be skipped for their corresponding reason;
- every eligible allowlisted plaintext entry must be extracted, and duplicate eligible output paths are rejected;
- the independently calculated extracted-byte total must match the report.

This prevents a report from passing provenance checks merely by matching a real source entry while falsely claiming that an otherwise extractable plaintext metadata entry was skipped. This remains metadata-only extraction; it does not decrypt the PFS image or extract game assets.
