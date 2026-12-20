# Source asset signature inventory

## Purpose

`SourceAssetClassifier` is a bounded first-pass triage service for files that have already been obtained through an authorized workflow. It helps the application avoid treating a filename extension as proof of the underlying format.

## Supported signature checks

The current signature set identifies:
- PS4 PKG header magic (signature recognition only; not package validation or extraction).
- PARAM.SFO magic (signature recognition only; not metadata parsing).
- DDS fixed header signature and header-size field.
- PNG signature plus a bounded fixed-IHDR check (chunk length/type, dimensions, pixel limit, bit-depth/color-type pairing, compression, filter and interlace fields, plus the IHDR chunk CRC-32); a signature-only or invalid IHDR prefix is reported as malformed.
- JPEG start-of-image plus a bounded marker walk to a structurally consistent Start Of Frame (SOF) segment (dimensions, precision and component count); a bare SOI prefix is not treated as a verified image.
- RIFF/WAVE container signature.
- Ogg page signature.
- ZIP local-file, empty-archive, and spanning signatures.
- Binary glTF 2.0 magic/version/declared-length prefix.
- PSMB intermediate mesh magic and supported version prefix. PSMB is an engine-neutral Porting Studio intermediate, not a native Xbox 360 mesh resource.

A content signature identifies a format family only. It does not prove that the entire file is valid, uncorrupted, complete, decryptable, or supported by a downstream decoder. The format-specific inspector remains responsible for deeper validation.

## Extension-only candidates

OBJ, MTL, DAT, HDR and selected TT Games resource extensions are reported as candidates when no supported signature exists. GHG/GSC files receive a dedicated TT Games model-resource candidate classification so the readiness report can route them to the bounded GHG/GSC inventory; the extension still does not verify the container layout. Their extensions do not establish that the bytes use the expected layout. In particular, DAT/HDR candidates still require title/build-specific structural inspection against authorized samples.

## Batch inventory

The TT Games game-analysis workflow now calls this batch service for every file discovered by its bounded 100,000-file scan and includes the resulting evidence counts in the existing analysis summary. Call `ClassifyFiles` directly when a separate inventory is needed. The batch operation:
- Stops after 100,000 files.
- Stops if aggregate declared file size exceeds 4 TiB.
- Checks cancellation between files.
- Reads at most 848 prefix bytes per file (the maximum needed by the current fixed-header checks); it does not decode image pixels or perform full-file CRC validation; it validates only the fixed IHDR chunk CRC.
- Returns deterministic filename ordering, per-kind counts, and aggregate declared bytes.

A missing or inaccessible file is reported as an error rather than silently omitted. Callers can preserve their original scan warnings separately.

## Boundaries

This service does not extract PS4 PFS filesystems, decrypt package contents, decompress DAT archives, parse proprietary model/texture formats, or emit native Xbox 360 resources. It is an inventory and routing aid for later format-specific inspectors and decoders.

## Regression tests

The existing Windows regression harness covers verified signatures, PNG IHDR field and CRC validation, invalid-CRC rejection and truncated-signature rejection; JPEG SOF validation, APP-marker traversal and malformed-segment rejection; extension mismatch, extension-only DAT candidates, malformed DDS headers, unknown binary data, cancellation and aggregate inventory results.
