# Prepared-package TGA texture batch

The prepared-package TGA batch converts supported source TGA images into explicit RGBA8 Xenos-tiled surface intermediates. It is a preparation-stage format conversion, not native Xbox 360 XPR/XG resource serialization.

## Conversion contract

- Recursively discovers `.tga` sources in the selected package while excluding `Xbox360-Preparation` so generated assets are never recursively reprocessed.
- Applies bounded source discovery and input-size limits before staging output.
- Requires the caller to select an `Xbox360TextureEndianMode`; the batch never guesses endian settings.
- Pads row pitch to the next 32-pixel boundary and rejects pitches outside the supported encoder range.
- Builds each texture in a sibling staging directory, replays conversion against the original source, writes a schema-v1 Xenos RGBA8 layout sidecar bound to the verified payload, and publishes the complete output directory only after all package files and the report have been written.
- Re-enumerates source TGAs immediately before publication and compares the sorted relative-path inventory with the initial snapshot. If a source is added or removed during conversion, publication is refused and the staging directory is discarded rather than emitting a stale batch report.
- Records unsupported TGA layouts as skipped entries. It does not count them as converted packages.
- The skip path is limited strictly to `NotSupportedException` from the TGA decoder. Package construction, payload verification, I/O, and other failures remain hard conversion failures; they cannot be downgraded into an apparently successful unsupported-source skip.
- Does not overwrite an existing `Xbox360-Preparation/TgaTexturePackages` directory.

## Unified geometry workflow

The TGA batch is invoked by `PreparedPackageGeometryPipelineService` after semantic preflight and DDS batch conversion. If source TGAs are present, the pipeline requires an explicit endian mode before it starts publishing any geometry, material, or texture outputs. The end-to-end regression suite exercises both the missing-endian preflight and a successful TGA conversion whose result is included in the aggregate readiness audit.

## Independent verification

The current report contract is schema v2. Each unsupported/skipped source records its original byte length and SHA-256 in addition to the skip reason. The verifier compares those values against the current source before accepting the skip, so replacing a skipped image after the batch is detected. Source and output-payload SHA-256 hashes are streamed in bounded chunks with cancellation checks, including for large files. Reports written with the earlier v1 contract do not satisfy this provenance requirement and must be regenerated.

`PreparedPackageTgaTextureBatchVerifier` validates the report schema and bounded JSON input, rejects duplicate JSON properties and duplicate source/output paths, validates relative paths and metadata, checks source SHA-256 values, requires each package's Xenos resource layout sidecar, replays every generated package, verifies the sidecar's package SHA-256 against the payload, reconciles every layout field with the TGA manifest (dimensions, RGBA8 format, endian mode, pitch and byte ranges), and verifies the exact top-level output-directory inventory.

The verifier also walks the prepared package again and compares the complete discovered source-TGA inventory against the report. A TGA added after conversion, omitted from the report, or removed after conversion therefore makes the batch invalid.

Skipped entries are not trusted merely because the report says they were skipped. The verifier attempts to decode each skipped source and accepts the skip only when the decoder confirms that the image layout is unsupported. A valid supported image falsely listed as skipped is a verification failure; malformed/truncated files are also reported as failures rather than being silently accepted as unsupported.

The aggregate `Xbox360PreparedPackageReadinessAuditor` invokes this verifier and emits a dedicated `TGA texture batch reconciliation` finding. A passing finding verifies intermediate package consistency only.

## Safety limits and remaining limitations

- Maximum 256 discovered source images.
- Maximum 512 MiB per source and 4 GiB aggregate source bytes.
- Maximum 100,000 directory entries during discovery.
- Reparse points and symbolic links are rejected during source and output inventory walks.
- Only TGA variants supported by the bounded decoder can be converted.
- RGBA8 is an explicit intermediate surface format; the batch does not infer a game's native texture format.
- Pitch alignment and endian selection are explicit preparation settings, not game-specific metadata.
- Xenos-tiled intermediate payloads are not native XPR/XG resource files and do not establish game-specific runtime compatibility.
