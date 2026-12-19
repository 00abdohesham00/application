## 2026-12-19 — Optional skeletal integration in the unified geometry pipeline (verified)

- Latest verified pipeline commit: e82c39bca2a099cb94439a49f4a0081ad376e67c.
- Unified pipeline accepts an optional external .psskel.json source, palette limit and optional coordinate transform. It can generate skeletal interchange copy, palette partitions, skinned vertex/index streams, animation streams and a supplemental skeletal package manifest alongside static geometry/texture outputs.
- WPF UI prompts Yes/No/Cancel for skeletal integration, selects the interchange file, and offers an explicit optional scale/axis transform for mesh and animation together.
- Pipeline preflights source location and existing outputs before publishing. Aggregate readiness must pass skeletal package integrity, skinned stream and (when present) animation stream findings. Rollback removes only outputs created by the current run.
- CI passed: push #3917 and PR #3918. The PR workflow ran the full regression suite and all focused suites.
- Engineering estimate updated conservatively to ~58%; real-game validation and playable output remain 0%.

## 2026-12-19 — Prepared-package TGA texture batch integration (verified)

- Latest verified code commit: `c9c031e7d34ddc431e3d81a1645ec443c131e4e7`.
- Unified geometry pipeline now includes an explicitly configured TGA batch. When TGA files exist, the WPF UI prompts for the Xenos endian mode; pitch is padded to 32 pixels.
- Each TGA is decoded and packaged as RGBA8 Xenos-tiled intermediate data. Per-package conversion replay, source identity, output hash and exact output inventory are checked before/after staged publication.
- Readiness auditor adds TGA batch reconciliation; pipeline rollback removes TGA outputs if a later stage fails.
- Added focused tests for valid conversion, report reconciliation, source hash tampering, unsupported TGA skip, generated-output exclusion, cancellation and report tampering.
- CI passed: push #3803 and PR #3804. PR workflow ran the full regression suite and all focused suites.
- This remains an intermediate surface workflow, not native XPR/XG or game-specific texture reconstruction. Do not claim real-game validation.

## 2026-12-19 — Animation-to-skeleton provenance verification (verified)

- Latest verified code commit: `d7d960a149251da66c2d3d2ea6c88ebf7d6d6583`.
- Readiness auditor passes the sibling `SkeletalAssets/skeleton.psskel.json` into animation-stream verification. If the skeleton changed after animation export, source SHA-256/filename provenance fails.
- Added a regression case that modifies the sibling skeleton after stream generation and expects the animation-stream readiness finding to fail.
- CI passed on push #3767 and PR #3768; PR ran full regression suite and all focused suites.
- No pull instruction yet; additional work follows this verified checkpoint.

## 2026-12-19 — Skeletal dependency integrity hardening (verified)

- Latest branch head: `328e998eabc3b6037d965e88b92050b045388360`.
- Readiness audit now checks animation-stream manifests/payloads, rejects orphan animation payloads, and verifies the supplemental skeletal package manifest against the package inventory.
- Dependency graph palette edges are only marked resolved after loading the sibling skeletal interchange and validating the paired palette sidecar against its mesh. A corrupted global-joint mapping is now detected and counted as unresolved.
- Regression tests cover tampered animation bytes, package-manifest hash drift, and a palette with an invalid global joint index.
- CI passed on push run #3760 and PR run #3761. The PR workflow ran the full regression suite; all focused suites and full regression passed.
- Do not claim native XPR/XG/XDK skinning or animation output. These remain application-defined intermediate packages; real-game validation is still outstanding.

## 2026-12-19 — Prepared-package DDS mip-chain integration (verified)

- Added `PreparedPackageDdsTextureBatchService` to the unified **Build Geometry Pipeline**. It discovers up to 256 DDS files / 4 GiB aggregate source bytes and converts supported single 2D BC1/BC2/BC3/BC5 mip chains using the existing Xenos tiled-mip package builder.
- DDS outputs are generated in a staging directory outside the source package, each package is independently verified, and the completed batch is published to `Xbox360-Preparation/TextureMipPackages` only after successful verification.
- Unsupported formats such as premultiplied-alpha DXT2/DXT4 are recorded as skipped with reasons. TGA is deliberately not auto-converted because pitch and endian configuration require explicit choices.
- Added `PreparedPackageDdsTextureBatchVerifier`; it checks report schema/counts, safe unique paths, source sizes and SHA-256 hashes, every tiled mip package, output metadata, payload totals, and exact output directory inventory. The readiness auditor now includes a dedicated DDS batch reconciliation finding.
- UI summary includes DDS discovered/generated/skipped counts and verified tiled payload bytes. README and project status describe the new stage and limitations.
- Windows .NET 10 PR workflow #3743 passed on commit `8ea4601f02d5f9cc12425fc98e9a1eba1882fe85`: WPF Release build 0 warnings/0 errors; **988 regression checks passed / 0 failed**; focused suites: DAT 170/0, vertex streams 41/0, semantic 28/0, shader 33/0, Xenos DDS 117/0, cancellation 11/0.
- The full pipeline still produces verified intermediate assets, not native XPR/XG resources, XDK-compiled shader microcode, XEX files or a playable port. Real LEGO Batman 3 validation remains outstanding.

## 2026-12-19 — Prepared-package material-shader batch integration (verified)

- Semantic validation now exposes the exact OBJ-to-MTL library references it already resolves safely.
- Added `PreparedPackageMaterialShaderBatchService`: for each converted OBJ/PSMB pair, it matches referenced MTL libraries to submeshes and creates a separate verified Shader Model 3.0 HLSL package for each library that binds at least one submesh.
- Each material package bundles only its referenced source textures unchanged, records source and texture SHA-256 identities, and is verified before staged publication. The batch emits `material-shader-batch-report.json`.
- The unified **Build Geometry Pipeline** now runs OBJ → PSMB → matching material shader packages → vertex/index streams → aggregate readiness audit. The UI reports generated material package and matched-submesh totals.
- The readiness auditor verifies each generated material package. Semantic validation now distinguishes `PortingStudio.Xbox360MaterialBindings.v1` from `PortingStudio.SkeletalMaterialBindings.v1`, so the two different `material-bindings.json` formats are not confused.
- Regression coverage verifies generated material packages, internally consistent readiness, schema separation and refusal to overwrite prior outputs.
- Windows .NET 10 PR workflow #3721 passed on head `81e8c4bdfc4fdbb7f8947280155ed7807c49ff63`: WPF Release build 0 warnings/0 errors; **985 regression checks passed / 0 failed**; TT Games DAT extraction 170/0; Xbox 360 vertex streams 41/0; semantic validation 28/0; shader generation 33/0; Xenos DDS tiler 117/0; source asset cancellation 11/0.
- The preceding PR run #3719 exposed the material-manifest schema collision; the correction in commit `81e8c4b` is included in the passing #3721 run.
- This remains an intermediate workflow. HLSL is not XDK-compiled microcode; textures are not native Xenos/XPR resources; no XEX or playable port is produced. Real LEGO Batman 3 validation remains outstanding.

## 2026-12-19 — Geometry preflight fixture and dependency closure (verified)

- Fixed the unified geometry-pipeline regression fixture to copy its referenced MTL and texture, matching the semantic preflight contract.
- Windows .NET 10 PR workflow #3717 passed on commit `e39a5acf4006fe5e3a44a10af71cce15c12cb2a0`: **983 regression checks passed / 0 failed**, WPF build succeeded, and all focused suites passed.

## 2026-12-19 — Vertex-stream batch reconciliation (verified)

- Added `PreparedPackageVertexStreamBatchReportVerifier` and integrated it into the aggregate Xbox 360 prepared-package readiness audit.
- Verifies report schema/limits/duplicate JSON keys, safe unique paths, source PSMB existence and SHA-256 identity, each generated vertex-stream package, manifest geometry counts, verified file counts, aggregate totals and discovered manifest inventory.
- Added an end-to-end regression fixture that builds OBJ → PSMB → vertex-stream batch, verifies aggregate PASS, detects a source PSMB changed after conversion, and detects altered batch geometry totals.
- Windows PR workflow passed on commit `df402a3db8f38f547584189e1a5fcdbadbc5aeaf`: WPF Release build 0 warnings/0 errors; full regression 979 passed / 0 failed; TT Games DAT extraction 170/0; Xbox 360 vertex streams 41/0; semantic validation 28/0; shader generation 33/0; Xenos DDS tiler 117/0; source asset cancellation 11/0.
- This validates application-defined intermediate consistency only. Native Xbox 360 XG/XPR serialization, official fetch declarations, proprietary TT Games mesh decoding and target-runtime compatibility remain unresolved.

## 2026-12-19 — CI regression fixture diagnosis

- The push workflow for sample-kit integration completed successfully. WPF build, regression-project compilation, focused TT Games DAT extraction, semantic validation, shader generation, Xenos DDS tiler and cancellation suites all passed. The full regression step was skipped on push.
- The PR workflow reached the full regression suite and exposed a pre-existing invalid BC1 resource-layout fixture in `Tests/Program.cs`. With 32-block pitch and 16/8 BC1 block rows, padded payload lengths must be 4096 and 2048 bytes. The fixture was corrected accordingly; its expected package end is now 6144.
- The verifier was also hardened to reject case-variant duplicate JSON properties and a missing/reparse-point README.
- Do not treat the failed PR run as a sample-kit failure. Require a fresh PR workflow to pass before pull.

## 2026-12-19 — Sample-kit desktop integration (CI pending)

- Added Create Sample Kit and Cancel Sample Kit toolbar actions to the WPF application.
- The file picker is multi-select and capped at 32 explicit files; the user chooses an output parent outside the currently analyzed project.
- Output filenames receive stable selection-order prefixes so same-named files from different folders do not collide.
- Export runs off the UI thread; the newly published kit is reopened and independently verified before the UI reports success.
- Cancellation and failure are reported distinctly; the service stages output and publishes only after all files and metadata are complete.
- Windows CI must pass before asking the user to pull.

## 2026-12-19 — Authorized porting sample-kit exporter and verifier (CI pending)

- Added `PortingSampleKitService` for an explicit list of one to 32 user-selected files. It does not recursively scan a game directory.
- Enforces 128 MiB per-file and 512 MiB aggregate limits; rejects duplicate sources, duplicate output names, traversal, reparse points, pre-existing destinations and cancellation.
- Opens source files read-only while copying to a sibling staging directory; publishes only after payloads and metadata are complete.
- Emits `porting-sample-kit.json` with purpose labels, sizes, SHA-256 hashes, aggregate totals and limitations, plus a short README.
- Added `PortingSampleKitVerifier` to check schema, duplicate JSON properties, exact file inventory, file sizes and SHA-256 values.
- Focused tests cover successful export, payload tampering, overwrite refusal, traversal rejection and pre-cancellation.
- This is an evidence-bundle utility, not a game-wide scanner, PS4 package decryptor, proprietary decoder or proof of real-title format compatibility.
- Windows push/PR CI must pass before asking the user to pull.
- Documentation: `docs/AUTHORIZED_PORTING_SAMPLE_KIT.md`.

## 2026-12-19 — CC4 logical filename inventory (CI pending)

- Extended TtGamesDatHeaderInspector with bounded CC4 name-graph parsing: null-terminated UTF-8 name strings, folder IDs, file IDs, v2 Chunk2 index hints, and logical path reconstruction.
- Logical files map to physical table records using the v2 hint first, then CRC-table matching (same FNV variant used by the reference exporter), then file-ID order fallback.
- TtGamesDatHeaderReport now carries a bounded LogicalFiles inventory with archive path, physical record index, resolved-name flag and mapping method.
- Added a synthetic CC4v2 folder/file fixture proving nested path reconstruction and primary Chunk2 index-hint mapping.
- This is metadata mapping only. It does not yet safely write original archive paths or validate fallback mapping against a real LEGO Batman 3 DAT/HDR pair.
- Windows push/PR CI must pass before asking the user to pull.

## 2026-12-19 — TT Games CC4 decoded-record extraction (CI pending)

- Added TtGamesDatDecodedRecordExtractor to read only physical records previously marked within DAT bounds, decompress supported LZ2K/DFLT/ZLIB chunks, copy equal-size raw chunks, and write numbered decoded payload files.
- Output is staged and never overwrites. It enforces per-record and aggregate limits, verifies each output SHA-256 by reading the file back, and writes manifest.json with source offsets, stored/unpacked sizes, codecs, chunk counts, and hashes.
- Added a main-toolbar Extract & Decompress CC4 action with explicit confirmation, progress/status reporting, cancellation, and clear abort behavior when an unsupported codec is encountered.
- Original game filenames are not resolved and decoded records are not yet identified as specific asset formats. Real LEGO Batman 3 DAT/HDR samples are still needed.
- Windows push/PR CI must pass before asking the user to pull.

## 2026-12-19 — TT Games DAT record decompression (CI pending)

- Added TtGamesLz2kDecompressor implementing the documented MSB-first bitstream, hybrid/coded Huffman tables, single-symbol mode, 8 KiB LZ window and overlapping repeats.
- Added TtGamesDatRecordDecompressor for chunked LZ2K, DFLT raw-DEFLATE and ZLIB records. Equal-size stored/unpacked chunks are copied as raw payloads. Multiple codecs may appear in one record.
- Enforces 512 MiB per-record limits, 100,000 chunks, exact output size, chunk-boundary checks, Huffman bounds, back-reference history and cancellation.
- Focused synthetic tests cover LZ2K literals, distance-one repeat, DFLT, mixed chunks, raw chunks, malformed/truncated input, unsupported codecs, source-bound checks and cancellation.
- This does not yet perform complete DAT name-table path resolution, full archive extraction/decryption, or game-specific asset decoding. Real LEGO Batman 3 DAT/HDR samples remain necessary.
- Windows push/PR CI must pass before asking the user to pull.
- Documentation: docs/TT_GAMES_DAT_RECORD_DECOMPRESSION.md.

## 2026-12-19 — TT Games TSH individual crop extraction (CI pending)

- Added PngRgba32Writer, a bounded RGBA PNG writer using zlib IDAT data, PNG IHDR/IEND chunks and CRC32.
- Added TtGamesTextureSheetCropExtractionService to decode supported conventional DDS top-mip atlases through the existing BC1/BC2/BC3/BC4/BC5 and DX10 linear decoders, crop each validated TSH pixel rectangle and write standalone PNGs.
- Crop output has limits of 4,096 entries, 64 million aggregate pixels and 512 MiB total PNG bytes. Each PNG is structurally checked and SHA-256 hashed into crops-manifest.json.
- TSH extraction results now retain parsed entries for the crop stage. The desktop window has an Extract Crops action that writes a Crops subfolder and supports cancellation.
- This is not Xenos untile/endian conversion, TSH repacking or native Xbox 360 texture serialization. Real LEGO Batman 3 files are still required for production validation.
- Windows push/PR CI must pass before asking the user to pull.

## 2026-12-19 — TSH extraction desktop workflow (CI pending)

- Added a dedicated WPF window and main-toolbar action named Extract TT Games TSH.
- The user can select a source TSH and a new output directory; extraction runs off the UI thread and reports version, entry count, atlas dimensions/bytes/hash, and output file paths.
- Cancellation is wired to the extraction service and the window prevents closing while staged cleanup is still running.
- The underlying TSH parser/extractor tests passed push CI on d1bb3df. This UI wiring requires its own push/PR CI pass before asking the user to pull.

## 2026-12-19 — TT Games NuTextureSheet v4/v5 extraction (CI pending)

- Added TtGamesTextureSheetReader for the community-documented TSH v4/v5 texture-sheet table and trailing embedded DDS atlas.
- Reader checks outer CC4 and paired HSER signatures, locates the repeated TXSH/HSXT block, validates version/vector-tag variants, bounded entry count, UV ranges, crop bounds, printable FourCC, DDS header and atlas dimensions.
- Parsed 56-byte records preserve UVs, pixel crop coordinates/dimensions, compression FourCC, trim values and name hash.
- Added TtGamesTextureSheetExtractionService: extracts atlas DDS byte-for-byte, inspects it with the existing DDS inspector, writes JSON crop metadata and source/atlas SHA-256, stages output, refuses overwrite and supports cancellation.
- Focused tests use synthetic v4/v5 fixtures and cover field values, invalid version, invalid UV/crop, truncated DDS, missing HSER signature, extraction output, hashes, overwrite refusal and cancellation.
- This does not fully parse all NuResourceHeader variants, split each crop into a separate DDS, repack TSH, or prove game-runtime compatibility. Real LEGO Batman 3 TSH samples are required for production validation.
- Windows push/PR CI must pass before asking the user to pull.
- Documentation: docs/TT_GAMES_TSH_V4_V5_EXTRACTION.md.

## 2026-12-19 — Packed Xenos mip-tail storage audit (CI pending)

- Added `Xbox360PackedMipTailStorageAuditor` to combine the existing Xenia-reference packed-mip coordinate planner and conservative tiled-address extent calculator.
- The audit compares a caller-declared packed mip-region byte count with the calculated address upper bound and distinguishes no-packed-mip ranges.
- It enforces the 512 MiB safety limit and honors cancellation.
- Focused tests cover 2D BC1 tail coordinates, 3D Z-slice offsets, extent calculation, undersized/sufficient region decisions, no packed levels, budget rejection and cancellation.
- It does not assemble packed mip payloads, place complete base/mip resources, or serialize native XPR/XG files.
- Windows push/PR CI must pass before asking the user to pull.
- Documentation: `docs/PACKED_XENOS_MIP_TAIL_STORAGE_AUDIT.md`.

## 2026-12-19 — Neutral skeletal animation sampling (CI pending)

- Added `SkeletalAnimationSampler` for deterministic engine-neutral pose evaluation from the neutral skeletal interchange model and a caller-supplied bind pose.
- Translation and scale are linearly interpolated; normalized quaternion rotations use spherical interpolation. Per-track keyframe lookup uses binary search.
- Explicit Clamp and Loop modes handle sample times outside the clip duration. Untracked joints preserve the supplied bind-pose transform.
- Added focused integration assertions for midpoint translation, normalized rotation output, clamp endpoint behavior, loop wrap, sparse tracks and cancellation.
- This is not proprietary PS4 animation decoding, game-specific timing/loop metadata, skeleton retargeting, blending, root motion, compression or native Xbox 360 animation serialization.
- Windows push/PR CI must pass before asking the user to pull.
- Documentation: `docs/SKELETAL_ANIMATION_SAMPLING.md`.
## 2026-12-19 — Coordinate conversion integrated into prepared skeletal packages (CI passed on 2707f3a)

- Prepared-package skeletal integration now accepts an optional explicit `MeshCoordinateTransform`. The default path still preserves the original interchange byte-for-byte.
- When selected, the same conversion basis is applied to vertex positions/normals/tangents, inverse-bind matrices, local animation translations/rotations, and triangle winding when handedness changes. Skin weights and joint indices are retained.
- Palette partitioning, skinned vertex streams and animation streams are generated from the converted interchange, not the unconverted source.
- The WPF integration workflow now asks whether to apply coordinate conversion and reuses the existing scale/axis options dialog. Choosing No preserves source coordinates; cancelling the options dialog cancels before package changes.
- Focused tests cover scale + X reflection, handedness/winding correction, animation translation conversion, original-source preservation, converted animation-stream provenance and package manifest verification.
- This remains explicit neutral coordinate conversion. It does not infer proprietary PS4/TT Games coordinate conventions, retarget skeletons, or create native Xbox 360 resources.
- Windows push CI: [run #50433102282 — passed](https://github.com/00abdohesham00/application/actions/runs/50433102282). Windows PR CI: [run #50433107516 — passed](https://github.com/00abdohesham00/application/actions/runs/50433107516).

## 2026-12-19 — Skeletal animation binary stream export (CI passed on c46f145)

- Prepared-package skeletal integration now emits a separate `AnimationStreams` package whenever the neutral skeletal interchange contains an animation clip.
- The binary intermediate has a versioned 16-byte header, ordered joint-track directory records, and fixed 44-byte little-endian FLOAT32 keyframes (time, translation, quaternion rotation, scale). The JSON manifest records source filename/SHA-256, clip duration/name, per-track offsets/counts, payload size and SHA-256.
- The writer validates the source through the existing skeletal interchange loader, stages output, verifies the emitted bytes and source provenance, then publishes without overwriting an existing destination. The verifier checks bounded file sizes, duplicate JSON properties, track offsets/counts, finite transforms, monotonic keyframe times, normalized quaternions, nonzero scale, payload hash, unexpected files and optional original-source identity.
- Prepared-package tests now use an animated fixture and check generated animation output, source identity rejection and tampered-payload rejection.
- This is an application-defined animation intermediate only. It does not decode proprietary PS4 animation, convert coordinate systems, retarget, compress animation, implement runtime interpolation or generate an Xbox 360-native animation resource/controller.
- Windows CI pending; do not pull this checkpoint until both push and PR workflows pass.

## 2026-12-19 — PARAM.SFO comparison report persistence (CI pending)

- Added a bounded schema-v1 JSON comparison-report writer/reader for saved PARAM.SFO comparisons.
- Export validates source filenames and SHA-256 fields, field-change and entry-change counts, per-entry classifications, and bounded nested values. The reader rejects duplicate/case-variant JSON properties and unknown JSON members.
- Publication stages and reopens the report before an atomic move. Existing files are replaced only when the caller explicitly authorizes overwrite (the desktop Save dialog asks first); cancellation is checked during validation and publication.
- The Compare SFO Reports workflow now offers an optional save step. Cancelling the save dialog still leaves the in-memory comparison available.
- Focused checks cover round-trip, unsupported schema rejection, no-overwrite behavior and cancellation.
- This records differences between two saved metadata reports; it does not authenticate either source. Verify each source report against its original PARAM.SFO when provenance is required.
- Windows CI must pass before this checkpoint is treated as validated or ready to pull.

## 2026-12-19 — PARAM.SFO report export, verification and comparison

**Verified code checkpoint:** `d2d8f81d7e3cba729e6af411652a4521061d5870`  
**Windows push CI:** [run #50427696483 — passed](https://github.com/00abdohesham00/application/actions/runs/50427696483)  
**Windows PR CI:** [run #50427700462 — passed](https://github.com/00abdohesham00/application/actions/runs/50427700462)

- The SFO interpreter now decodes both `SYSTEM_VER` and `SYSTEM_ROOT_VER` into readable firmware versions while retaining raw values.
- Added a standalone **Export SFO Report** action. Its JSON report contains raw entries, interpreted metadata, parser warnings, source filename/length and source SHA-256; publication is atomic and the source cannot be overwritten.
- Added **Verify SFO Report**. It validates bounded JSON structure, rejects duplicate properties, verifies the selected source filename/length/SHA-256, reparses the source and compares all raw entries, warnings and interpreted metadata.
- Added **Compare SFO Reports**. It compares title/identity/version/firmware/application-type/localized-title fields and classifies raw entries as unchanged, changed, added, removed or ambiguous. Duplicate keys are explicitly ambiguous.
- Focused tests cover firmware decoding, export round-trip and source fingerprint, overwrite rejection, cancellation, tampered JSON rejection, changed-source rejection, field/entry comparison and duplicate-key ambiguity.
- The passing workflow also built the WPF app and regression project and passed the selected skeletal GLB/palette/prepared-package, TT Games DAT, Xbox 360 vertex-stream, PS4 metadata/PKG fingerprint, semantic, shader, Xenos DDS and source-cancellation suites. The full regression suite remains skipped by branch policy.
- These additions strengthen PS4 metadata inspection and provenance; they do not decrypt encrypted PKG content, extract game assets, serialize native XPR/XG resources, compile official Xbox 360 GPU microcode or validate a complete LEGO game port.
- Overall engineering estimate remains approximately **48%**.

## PARAM.SFO report comparison (CI pending)

- Added **Compare SFO Reports** to compare two saved metadata JSON reports.
- Interpreted field differences include title/title ID/content ID, category, application/package/content versions, system and root-system firmware requirements, application type and localized titles.
- Raw SFO entries are compared by key. Duplicate keys on either side are explicitly marked ambiguous instead of being paired arbitrarily.
- Regression coverage checks a changed title/raw entry and duplicate-key ambiguity.
- Comparison does not authenticate either report; use **Verify SFO Report** against each original PARAM.SFO when source provenance is required.

## PARAM.SFO report verification (CI pending)

- Added **Verify SFO Report** beside the standalone report exporter.
- Verification validates bounded JSON structure and rejects duplicate properties, then checks the selected source filename, length and SHA-256.
- It re-parses the original SFO and compares every raw entry, parser warning and interpreted metadata field with the saved report.
- Regression coverage verifies an intact report and rejects modified JSON metadata and a different source file with the same filename/length.
- The report remains a read-only metadata artifact; no encrypted PKG payload is decrypted or extracted.

## PARAM.SFO standalone metadata JSON export (CI pending)

- Added an **Export SFO Report** desktop action for a standalone PARAM.SFO file.
- The exporter emits a bounded JSON report containing all parsed raw SFO entries, interpreted title/version/firmware fields, parser warnings, the source filename/length and a SHA-256 fingerprint. It does not store the user's absolute source path.
- The report is written through a temporary sibling file and atomically published; the source is opened read-only and cannot be selected as the report destination.
- Added focused checks for JSON round-trip fields, source SHA-256, source-overwrite rejection and pre-cancelled export.
- This is metadata inspection/export only; it does not decrypt PKG content or extract game assets. Windows CI must pass before this work is considered verified or ready to pull.

## PARAM.SFO firmware requirement decoding (CI pending)

- The SFO interpreter now preserves the raw integer `SYSTEM_VER` and decodes the upper 16-bit firmware representation for display (for example, `0x05050000` → `5.05`).
- It also interprets `SYSTEM_ROOT_VER` using the same documented encoding and shows the raw hexadecimal values alongside the readable versions.
- Regression assertions cover `SYSTEM_VER=5.05` and `SYSTEM_ROOT_VER=6.72`. This is metadata interpretation only; it does not establish whether a particular firmware can run the game.

## PARAM.SFO interpretation in extraction results (2026-12-19; CI pending)

- The **Extract PKG Metadata** completion dialog now parses an extracted `param.sfo` with the existing bounded SFO inspector and displays title identity, versions, category, required system version and application type.
- Reports SFO warnings and explicitly flags a mismatch between SFO `CONTENT_ID` and the PKG header content ID; missing or ambiguous values are not inferred.
- Added an integration fixture that extracts a binary PARAM.SFO and validates the interpreted title metadata.

## Scalable PS4 PKG extraction provenance matching (CI pending)

- Replaced repeated full entry-table scans in `Ps4PkgMetadataExtractionVerifier.VerifyAgainstPackage` with precomputed indexes by entry ID and by (entry ID, known name).
- Unique extracted IDs still require exactly one source record; duplicate IDs remain explicitly ambiguous and are never guessed.
- Skipped entries retain deterministic first-unmatched matching for duplicate (ID, name) pairs through per-key queues.
- This changes provenance matching from repeated quadratic scans to bounded linear-time index construction and lookup for normal inventories, without changing the verification rules.
- Windows push CI run #3177 was queued for commit `4c975df35f375fd5109fc43498b4b0899229f294`; verify its final result before treating this change as validated or asking the user to pull.

## PS4 plaintext extraction source provenance verification (2026-12-19; CI pending)

- Added `Ps4PkgMetadataExtractionVerifier.VerifyAgainstPackage`: validates the output folder, matches extracted and skipped manifest records to the selected PKG entry table, and re-hashes each extracted plaintext payload directly from the original package.
- Added WPF **Verify PKG Extraction** action with cancellation and clear PASS/mismatch reporting.
- Added focused tests for a valid source/output pair and rejection of a different PKG with matching entry IDs but different plaintext payload bytes.
- This verifies only allowlisted plaintext metadata provenance; encrypted PFS extraction remains unimplemented.

## Offline comparison of saved PS4 fingerprint reports (2026-12-19; CI pending)

- Added `CompareSavedReports` to load and validate two saved fingerprint inventories, then reuse the existing entry-ID comparison logic.
- Added WPF **Compare Saved Reports** workflow. It does not require the original PKGs, validates both JSON files, supports cancellation, and writes the comparison output via a temporary file.
- Added a regression asserting saved-report comparison matches the live fingerprint comparison for the same two package fixtures.

## WPF saved fingerprint report verification (2026-12-19; CI pending)

- Added a **Verify PKG Report** action to the PS4 package workflow.
- It accepts a saved fingerprint JSON report and the source PKG, re-fingerprints the package, and confirms every stored entry field and SHA-256. It reuses the existing cancellation control and does not modify either input.

## Reverify archived fingerprint reports against source PKG (2026-12-19; CI pending)

- Added `VerifyAgainstPackage` to reopen a saved report, fingerprint the selected source PKG again, and compare source metadata plus every entry field and SHA-256.
- Added regression coverage for successful source revalidation and rejection of a syntactically valid but tampered SHA-256 value.

## Fingerprint report cancellation and test fixture correction (2026-12-19; CI pending)

- Passed cancellation through report-model invariant validation for large inventories.
- Corrected the JSON tampering fixtures to inject actual duplicate/unsupported JSON property names, rather than escaped backslash sequences.

## Validated PS4 fingerprint report persistence (2026-12-19; CI pending)

- Added `Ps4PkgFingerprintReportFileService` with bounded 64 MiB read/write, strict schema/entry-property checks, duplicate/case-variant JSON property rejection, and inventory invariant validation through the comparison service.
- Fingerprint export now writes a same-directory temporary report, reopens and validates it, then atomically publishes it and checks the saved report round-trip.
- Added regression coverage for valid round-trip, duplicate JSON properties and unsupported properties.

## Source readiness JSON export (2026-12-19; CI pending)

- Added a JSON export prompt after source readiness analysis.
- Export is staged to a temporary file and atomically moved into place; cancellation/failed writes clean up the temporary artifact.
- Duplicate-group absolute paths are converted to root-relative forward-slash paths before serialization, avoiding disclosure of the user's absolute source directory in the portable report.

## Readiness hash-coverage regression assertion (2026-12-19; CI pending)

- Added a focused assertion that a two-file/eight-byte duplicate fixture reports exactly two successfully hashed files and eight hashed bytes in the readiness result.

## Source duplicate-hash coverage reporting (2026-12-19; CI pending)

- Added explicit `FilesHashedForDuplicates` and `DuplicateAuditBytesHashed` report fields, distinct from total classified inventory count/bytes.
- WPF readiness summary displays actual duplicate-hash coverage and warns when coverage is partial or warnings exist, preventing a partial scan from looking complete.

## Readiness duplicate-file freshness guard (2026-12-19; CI pending)

- Root-aware duplicate-group verification now rejects reparse-point files, missing files, and size changes detected after hashing.
- Added a focused test for a duplicate member removed after the hash report was produced. This is a metadata freshness check, not a second SHA-256 pass.

## Source readiness inventory cross-check (2026-12-19; CI pending)

- The readiness report builder accepts an optional inventory root and, when supplied, verifies each duplicate-audit file resolves within that root and matches a classified inventory relative path and byte size.
- WPF source asset audit now supplies its selected root.
- Added focused tests for valid duplicate-to-inventory linkage and rejection of an out-of-root duplicate record.

## PS4 PKG stable-entry enumeration hardening (2026-12-19; CI pending)

- Changed `Ps4PkgHeaderInspector.ReadEntries` to acquire and hold a read-only source handle before header inspection, then enumerate the entry table through that same handle. This reduces same-length source-rewrite race exposure between header validation and record enumeration.
- Explicitly rejects overlapping entry payload ranges before returning the inventory. Added a focused malformed-PKG fixture with two records pointing to overlapping payload bytes.

## PKG fingerprint comparison precision update (2026-12-19; CI pending)

- Tightened the comparison service: an entry is classified unchanged only when its entry label, stored size, raw SHA-256 and encryption flag match. File offsets remain ignored because package layout can legitimately move records.
- Entry-label mismatches now classify as Changed with a specific explanation instead of being silently treated as unchanged.
- Added a focused regression check for entry-label mismatch. Content IDs remain context fields, not an automatic comparison veto; the report states that users must deliberately select comparable packages.

## Latest verified checkpoint — 2026-12-19

**Code commit:** `91ccce132ce857b60e94dd7714a5b4276d6f530f`  
**Local comparison:** 105 commits ahead, 0 behind versus the user's last known local commit `f51ff8d5c0ff05eb9631b1333f64ff725366c180`. The user has not pulled; all changes are remote on `claude-code-development`.

### Latest implementation
- Hardened PS4 PKG raw-entry fingerprint comparison and plaintext metadata extraction report verification, including bounded metadata, safe filenames, limitations, skipped-entry fields, and exact entry-ID-to-output-path identity checks.
- Fixed Windows path-separator normalization in the PKG metadata verifier while preserving the fixed ID/path allowlist.
- Hardened DDS and TGA intermediate Xenos texture packages: strict manifests, exact package inventories, optional schema-v1 layout sidecars, descriptor/manifest cross-checks, source replay and payload SHA-256 verification.
- DDS BC2/BC3 top-mip and TGA RGBA8 outputs now pad to cover declared pitch rows and the conservative Xenia-reference tiled-address upper bound. DDS and TGA WPF export flows verify descriptors/packages and then replay the original source.
- Added schema-v1 resource-layout capacity checks, storage planner/address auditor tests, descriptor serialization and package integration tests. The TGA verifier's package inventory is bounded to three entries.
- DDS schema-v1 sidecars are currently emitted for dimensions up to 8192 texels; larger DDS top-mip packages still export and source-replay but skip the layout sidecar due to the current schema reader's dimension limit. sRGB/view interpretation remains in the source DDS manifest; the sidecar records physical BC2/BC3 storage family only.

### Windows CI evidence
Both push run **#3141** and pull-request run **#3142** completed successfully for code commit `91ccce1`.
- WPF .NET 10 Release build: passed.
- Regression project compilation: passed.
- Skeletal GLB import, skeletal palette partition and prepared-package skeletal integration focused checks: passed with 0 failures.
- TT Games opaque DAT extraction: **43 passed / 0 failed**.
- Xbox 360 vertex-stream: **41 passed / 0 failed**.
- PS4 metadata interpretation and PKG raw-entry fingerprint checks: passed.
- Semantic validation: **28 passed / 0 failed**.
- Shader generation: **33 passed / 0 failed**.
- Xenos DDS tiler / resource layout / TGA / DDS integration suite: **108 passed / 0 failed**.
- Source asset cancellation: **7 passed / 0 failed**.

The workflow skips the main broad regression executable on this development branch; do not invent or report a main-regression total from these focused checks. The focused checks above are real Windows CI evidence.

### Remaining major blockers
- No PS4 PKG decryption or protected PFS/game-content extraction.
- No proprietary game-asset decoding or full real-game asset mapping.
- No native Xbox 360 XPR/XG container serialization or title-specific GPU fetch/resource metadata.
- No official Xbox 360 shader microcode generation.
- No XEX/runtime integration or real-game end-to-end conversion validation.
- The TGA/DDS outputs remain intermediate tiled resource packages, not native Xbox 360 game resources.

### Next development priorities
1. Continue closing source PS4 package-to-asset pipeline gaps without claiming encrypted extraction.
2. Research and implement native XPR/XG serialization only against verified format references and independent fixtures.
3. Extend schema-v1 descriptor coverage beyond the current 8192-texel limit and preserve color-space/view semantics where needed.
4. Integrate more of the asset conversion pipeline into prepared-package generation and keep every new capability covered by focused Windows tests.
5. Do not ask the user to pull until a deliberate checkpoint after further requested work.



# New-chat handoff — PS4-to-Xbox 360 Porting Studio

Last updated: 2026-12-18

## Repository and active branch

- Repository: https://github.com/00abdohesham00/application
- Active development branch: `claude-code-development`
- Local working folder: `C:\Users\Bob\AI-Workspace\application`
- Continuation PR: https://github.com/00abdohesham00/application/pull/35 (head `claude-code-development`, base `part-a-development`). The branch is the active work stream; re-check PR mergeability and CI after new commits.
- The existing PR #1 targets `main` from a different branch (`codex/a-d-mesh-winding-validation`). Do not confuse it with this continuation branch.

## Pull latest work

Run these commands in PowerShell:

```powershell
cd C:\Users\Bob\AI-Workspace\application
git checkout claude-code-development
git pull --ff-only origin claude-code-development
dotnet build .\PortingStudio\PortingStudio.csproj -c Release
```

The development branch is the active work stream. Do not pull `part-a-development` for this checkpoint.

## Current collaboration and verification policy

- The user has requested implementation-first development. Do not run the full regression suites after every implementation batch.
- The GitHub workflow now builds the WPF application and compiles the regression project on development-branch pushes and pull requests. Full regression/specialized suites run on `main` or when explicitly requested with workflow dispatch input `run_full_regression=true`.
- Codex published Part D work on `codex/ps4-package-development` at `508d906638d24597b137071c3d1754d5c9cf46de`, based on `adf446f`. Its six-file change set was reviewed and selectively ported onto `integration/ps4-metadata-codex`, which starts from the newer `claude-code-development` head. Do not pull or merge the stale Codex branch directly.
- The integration branch preserved all newer Xenos work and added PS4 SFO title interpretation, global unique CONTENT_ID matching, PS4 PKG content-type labels, unpaired HDR inventory, and focused binary metadata tests. It passed Windows CI run #2406 and was fast-forwarded onto `claude-code-development` at `02e32d893029364102f8e8695d1693e515c1200f`. The Codex branch remains untouched.

## Codex Part D review and integration

- Codex's published branch was based on `adf446f`, while `claude-code-development` had advanced 55 commits from that common ancestor. The branches were divergent; a direct checkout/pull was not appropriate.
- Reviewed the six changed files and selectively ported the changes to `integration/ps4-metadata-codex`, based on the current development head. The Codex branch remains untouched.
- Added `Ps4SfoMetadataInterpreter` for TITLE/TITLE_xx, TITLE_ID, CONTENT_ID, CATEGORY, APP_VER, VERSION, CONTENT_VER, SYSTEM_VER, and APP_TYPE. Duplicate or wrongly typed identity fields remain ambiguous rather than guessed.
- PKG content types now name PS4 game data (0x1A), additional content (0x1B), additional license (0x1C), and delta patch (0x1E), while preserving unknown numeric values.
- PKG/SFO correlation now accepts a CONTENT_ID match across folders only when the identity is unique among both scanned package and SFO inventories; ambiguous pairings are not selected. Unique same-folder proximity remains a fallback only when no identity match exists.
- Added unpaired `.hdr` inventory and report output.
- Added a small focused test project with binary SFO and PKG fixtures; the development workflow builds and runs these focused checks. The full 900+ regression suites remain deferred.
- Encrypted PKG/PFS extraction, proprietary content decoding, and validation against real game packages remain unimplemented/not verified.
- The integrated code checkpoint on `claude-code-development` is `02e32d893029364102f8e8695d1693e515c1200f`; Windows CI run #2406 passed the WPF Release build, regression-project compilation, focused PS4 metadata test-project build, and focused binary metadata checks. The full regression suites were skipped as requested. A subsequent documentation-only handoff update may advance the branch SHA without changing verified source code.
## Latest Xenos package-to-layout integration (CI pending)

- Added `Xbox360TextureResourceLayoutDescriptorWriter`. Verified single-level TGA RGBA8 exports now receive a strict schema-v1 `texture.xenos2d.layout.json` sidecar, derived only from the TGA package manifest and verified payload hash.
- Added `Xbox360DdsMipResourcePackageAssembler`. It re-verifies a DDS BC1/BC2/BC3/BC5 mip package, concatenates its independently tiled mip payloads into `texture.xenos2d`, re-hashes each mip while copying to close the verify/copy race, and writes a schema-v1 descriptor with explicit base/mip regions and per-mip offsets.
- DDS export UI now runs the assembler after the existing source and mip package verification. It reports the combined package path, descriptor path and combined SHA-256. The TGA export UI writes the single-level descriptor sidecar after source replay and payload verification.
- Focused regression coverage now checks TGA sidecar generation, strict reader round-trip, package verification, address audit, DDS BC1 assembly, per-mip address assessment and overwrite rejection. Full regression suites remain deferred.
- This bridges existing intermediate texture export into the resource-layout audit workflow. It is still not native XPR/XG output, packed-tail placement, hardware-certified allocation, title-specific GPU metadata or runtime integration.
- Latest branch commit at this checkpoint: `a1b7465e0ddaf472d4c794c0bea87687e3d9101d`. GitHub Actions run #2425 for the preceding code commit is pending; verify the newest run before asking the user to pull.
## Latest implementation (Windows build/compile passed; full suites deferred)

- Added `Xbox360TextureResourcePackageVerifier`: strict schema-v1 descriptor parsing, package existence/reparse-point checks, 512 MiB bound, declared-region length check, and streaming SHA-256 from one read-only package handle.
- Added `Xbox360PackedMipTailPlanner`: Xenia-reference packed-mip start-level and per-level X/Y/Z block coordinates for explicit 2D, 3D and cube dimensions.
- Added `Xbox360PackedMipTailExtentCalculator`: aggregates X/Y/Z block extents for the packed levels using Xenia's `GetGuestTextureLayout` pattern and computes a conservative tiled-address upper bound. It does not establish exact allocation size or enable packed tails in schema-v1; native placement and resource registration remain unsupported.
- Added `Xbox360TextureAddressExtentCalculator` for Xenia-reference 2D/3D address upper bounds, including the special one-byte/two-byte spans.
- Added `Xbox360TextureResourceAddressAuditor`: compares each structurally valid 2D/cube or 3D subresource's declared byte length with the conservative reference address upper bound. Ranges below the upper bound are screening warnings, not proof of undersized native allocations; unsupported 1D or out-of-bound inputs are reported as not assessable.
- Added `Xbox360TextureResourceStoragePlanner`: calculates Xenia guest storage bookkeeping for non-packed 2D arrays and one six-face cube, including base/final visible extents, aligned intermediate mip sizes, mip-region offsets, and descriptor-pitch comparisons. It explicitly declines 1D, 3D, and cube-array cases.
- Added `Xbox360Texture3DGuestLayoutPlanner`: ports the non-packed 3D guest-layout path, including aligned row/Z strides, 4-slice depth alignment, 4 KiB mip-stride alignment, tiled/linear data extents, and mip-region offsets.
- Added the **Audit Xenos Resource** main-toolbar workflow. It accepts schema-v1 layout JSON plus a package file, verifies package length/hash, displays per-mip/per-slice conservative address-upper-bound findings and Xenia-reference base/mip storage estimates, and supports cancellation. It does not modify the input.
- Added focused regression source for package coverage/truncation/cancellation, packed mip coordinate and aggregate extent cases, 2D/3D address bounds, per-face address auditing, 2D array storage sizes, cube-face storage, descriptor-pitch mismatch, and unsupported 1D/3D cases. The full regression suites have not been run; the workflow compiles the regression project only on this branch.
- Updated `docs/XENOS_RESOURCE_LAYOUT_SCHEMA_V1.md` and `docs/XENOS_NATIVE_TEXTURE_RESOURCE_RESEARCH.md` with audit scope and UI behavior.
- Current code checkpoint: `e446003f133a6f7484e61aab20fda0bbb2600247`. GitHub Actions run #2386 completed successfully: Windows WPF Release build and regression-project compilation passed. Full regression/specialized suites were skipped by the development-branch policy and remain deferred until final verification. This compile result covers the resource auditor, 2D/cube storage planner, 3D guest-layout planner, packed-mip aggregate extent calculator, and WPF audit window.

## Latest implementation

- Added `Xbox360TextureResourceLayoutReader` and `docs/XENOS_RESOURCE_LAYOUT_SCHEMA_V1.md`: schema-v1 descriptors cover resource dimension, logical dimensions, supported block geometry, endian mode, base/mip regions and explicit per-subresource ranges. The reader validates mip/slice coverage, legal mip-chain length, 2D/3D limits, range containment/overlap and strict JSON input. Packed mip tails are rejected. Windows WPF build and regression-project compilation passed in the development-branch workflow; full regression executables were skipped by the branch policy. This is not native XPR/XG generation or certified GPU allocation calculation.

- Added a schema-v1 explicit Xenos resource-layout descriptor reader covering resource dimension, format block geometry, endian mode, base/mip regions and per-subresource metadata. It rejects incomplete mip/slice coverage, invalid ranges, overlap, duplicate/unknown JSON fields and packed mip-tail declarations. Focused regression coverage was added; this increment is awaiting Windows CI. It is metadata validation, not native XPR/XG generation or certified GPU allocation calculation.

The latest fully verified code checkpoint is `2268830f61f010aa078ee0581869b2ccad345902`. A subsequent documentation-only commit added `docs/XENOS_NATIVE_TEXTURE_RESOURCE_RESEARCH.md`; further handoff/status documentation updates may also follow.

Additional fixes in the verified checkpoint:
- TGA and DDS Xenos package verifiers now deserialize the camel-case manifests emitted by their builders.
- Corrected 2D, 3D and DDS conversion round-trip regression expectations to assert that decode/read-back restores the original linear source bytes.
- Full CI on the pull-request workflow passed after these fixes.


The current branch includes the existing project foundation plus continued asset preparation and Xbox 360 intermediate-output work. The latest batches include:

- TGA-to-Xenos RGBA8 tiled-surface package generation and verification.
- DDS BC mip-chain packaging for supported BC1/DXT1, BC2/DXT3, BC3/DXT5 and BC5/ATI2 or DXGI BC5_UNORM cases.
- Source filename, byte count and SHA-256 identity in DDS mip manifests.
- Verification against the original DDS source, per-mip payload SHA-256 checks, duplicate JSON property rejection, and malformed/incomplete identity rejection.
- Desktop toolbar workflow for DDS mip-chain export, output outside the source project, cancellation, and verification before success is reported.
- Regression fixtures for BC1, BC2, BC3 and BC5, source mismatch, payload tampering, duplicate manifest properties, nested-output rejection and cancellation.
- Explicitly restricted format handling rather than silently accepting unsupported compression variants.

## Verification status

- GitHub Actions pull-request run `50193182158` for code checkpoint `2268830f61f010aa078ee0581869b2ccad345902` completed successfully.
- Windows WPF Release build: passed.
- Regression test project compilation: passed.
- Main regression executable: **899 passed / 0 failed**.
- Semantic validation: **17 passed / 0 failed**.
- Shader generation: **33 passed / 0 failed**.
- Xenos DDS tiler: **71 passed / 0 failed**.
- Source asset cancellation: **7 passed / 0 failed**.
- Xbox 360 vertex-stream: **13 passed / 0 failed**.
- Development-branch push runs intentionally skip full execution; use the PR workflow result above as the full-suite evidence.


## Important limitations

The TGA and DDS Xenos exports are intermediate tiled texture data/packages. They are not native Xbox 360 XPR/XG resources and do not generate title-specific resource headers, packed mip tails, GPU fetch constants, runtime bindings, shader bytecode, XEX files, or a complete port. Do not claim LEGO Batman 3 or LEGO DC Super-Villains compatibility without real-asset and target-runtime validation.

## Next development priorities

1. Implement a strict, versioned Xenos resource-layout descriptor model using the constraints documented in `docs/XENOS_NATIVE_TEXTURE_RESOURCE_RESEARCH.md`.
2. Add independent subresource/allocation calculations for 2D, 3D, arrays, cubes, base/mip regions and storage alignment.
3. Research and implement packed mip tails only against verified reference layouts and dedicated fixtures.
4. Research native XPR/XG container headers and game-specific runtime registration separately; do not treat current intermediate tiled packages as native resources.
5. Continue bounded GLB/texture extraction and material binding where supported by the existing APIs.
6. Keep progress tied to CI evidence; defer full game-file testing until suitable authorized samples are available.

## Working preference

The user wants implementation to continue in substantial batches, not repeated status-only messages. Do not ask them to pull after every commit. Provide a concise status and exact pull command only when a useful checkpoint is ready. The user prefers complete working changes and clear limitations over speculative claims.


## 2026-12-18 — Latest implementation handoff

The active branch remains `claude-code-development`. The latest verified code checkpoint is `edd2cd0ca5fc8b0d1e80f90bda5397da5e8d67d3`; later commits on the branch are documentation/metadata-only and the current head must be fetched from GitHub before pulling.

### New work since the previous handoff

- TT Games opaque DAT extraction now verifies staged output before publishing, inventories every file and directory, rejects unexpected nested/empty directories and reparse points, and checks linked output parents before creating directories.
- PS4 plaintext PKG metadata verification now walks directories manually, checks each existing ancestor for reparse points before traversing, rejects unexpected empty directories, and uses a reusable immutable allowlist.
- Xbox 360 vertex-stream package verification now rejects unexpected directories, path-bearing source filenames, duplicate or case-variant JSON keys, unknown nested fields, and malformed/oversized manifests.
- Vertex-stream writer orthogonalizes small residual tangent/normal error before packing; PSMB reader's strict source tangent and handedness validation remains in place.
- Development-branch CI now executes the focused vertex-stream test project on pushes.

### Verified CI checkpoint

GitHub Actions pull-request run `50376460015` for `edd2cd0ca5fc8b0d1e80f90bda5397da5e8d67d3` passed:
- WPF Release build: 0 warnings / 0 errors.
- Regression project compilation: passed.
- TT Games opaque extraction: **35 passed / 0 failed**, including symbolic-link output-parent rejection.
- Xbox 360 vertex-stream tests: **20 passed / 0 failed**.
- PS4 metadata focused checks: passed, including exact file/directory inventory validation.
- PS4 PKG fingerprint focused checks: passed.
- Broad regression, semantic validation, shader generation and Xenos tiler suites were skipped by the development workflow policy. No real LEGO asset or Xbox 360 runtime validation is claimed.

### Remaining boundary

The DAT bytes are still opaque stored ranges, not decoded TT Games assets. PS4 encrypted PFS/game content remains outside the plaintext metadata workflow. Vertex-stream and Xenos outputs remain application-defined intermediates rather than native XPR/XG/XDK-validated resources. Continue implementing evidence-backed format support, and keep real-game/runtime validation separate from synthetic CI.


## 2026-12-18 — PS4 report-schema hardening

The PS4 PKG plaintext metadata extraction verifier now validates its report as bounded strict JSON before deserialization. It rejects duplicate/case-variant keys, unknown root and nested fields, comments, non-object roots, malformed array shapes and JSON depth beyond 32 levels. New tests cover duplicate root properties, unknown nested extracted-entry fields, comments and a non-object root. The path allowlist is static/reused; directory inventory is bounded and does not follow reparse points.

Latest code checkpoint: `11a35b67c6bef56918e56205c480583894a1bc3d`.

GitHub Actions run `50377446903` passed the WPF Release build, regression-project compilation, TT Games focused tests (**35/35**), Xbox 360 vertex-stream tests (**20/20**), PS4 metadata focused checks and PS4 PKG fingerprint focused checks. Full regression/semantic/shader/Xenos suites were skipped under the development-branch policy. No encrypted PS4 PFS extraction, native XPR/XG generation, real LEGO asset validation or Xbox 360 runtime compatibility is claimed.


## 2026-12-18 — Latest verified checkpoint

Latest code checkpoint: `d9063e91301769eac71ab81a48ba4d6b604211a3`. Since the user's previous local pull baseline `9258db0b9885003add40a4f24bb5d00f00543f0d`, the branch has advanced by 25 commits.

The PS4 plaintext metadata verifier now requires all schema properties at report, extracted-entry and skipped-entry levels. Its tests remove a required root field using JsonNode and verify that the report is rejected. This supplements strict JSON parsing, unknown/duplicate property rejection, comments/depth/root checks and bounded file/directory inventory.

GitHub Actions PR run `50378473749` passed at the latest code checkpoint:
- WPF Release build and regression-project compilation passed.
- TT Games opaque extraction tests passed.
- Xbox 360 vertex-stream tests passed.
- PS4 metadata focused checks passed, including the required-field test.
- PS4 PKG fingerprint focused checks passed.
- Broad regression, semantic, shader and Xenos suites remain deferred on this development branch.

The full game-port boundary is unchanged: no encrypted PFS extraction, native XPR/XG/XDK output, real LEGO game-asset validation or Xbox 360 runtime validation is claimed.


## 2026-12-18 — PS4 PKG build comparison added

Added Ps4PkgFingerprintComparisonService and a desktop toolbar action **Compare Two PKGs**. Select two authorized PKGs in baseline/newer order; the workflow computes bounded raw SHA-256 fingerprints for both and writes a JSON report. Entry IDs are classified as unchanged, changed, added, removed or ambiguous. Duplicate IDs are never paired heuristically. Offsets are ignored, encrypted payloads remain ciphertext, and the report is explicitly non-semantic.

Focused test fixtures cover all five classifications, invalid SHA-256 rejection and cancellation. The latest code commit at the time of this note must be checked in CI before pulling; do not claim validation until the current workflow run has completed.


## 2026-12-18 — CC4 physical-record parser coverage

Added synthetic CC4/0TAD HDR fixtures in TtGamesDatExtraction.Tests. Tests exercise record-layout branches -13, -12, -10 and -9, compressed-size/flag interpretation, split high/low payload offsets, valid and out-of-bounds ranges, truncated tables and cancellation. These controlled fixtures validate parser behavior but do not prove a branch is used by a specific LEGO retail title.

Latest code checkpoint: `a803dd3d9f2a336f44ad1013506e8aca0ebb7c19`. GitHub Actions run `50381081973` passed WPF Release build, regression project compilation, TT Games extraction tests, Xbox 360 vertex-stream tests, PS4 metadata checks and PS4 PKG fingerprint/comparison checks. Full regression, semantic validation, shader generation and Xenos tiler suites remain deferred by development workflow policy.


## 2026-12-18 — Prepared-package vertex-stream batch

Added `PreparedPackageVertexStreamBatchService`. The prepared asset-package workflow now runs it immediately after PSMB mesh conversion and report verification. It converts all PSMB models, preserves nested source-relative paths, validates each generated vertex/index package using the existing independent verifier, writes `vertex-stream-batch-report.json`, and atomically publishes the complete output folder. The final package manifest is built later and hashes the emitted payloads.

The focused Xbox 360 vertex-stream tests now exercise a two-model OBJ → prepared package → PSMB → vertex-stream batch → final manifest flow, as well as pre-cancellation. The stream output remains an application-defined intermediate, not a native XDK/XPR resource or proof of game runtime compatibility.


## 2026-12-18 — Skinned GLB import milestone

The new `Import Skinned GLB` toolbar action imports a supported embedded glTF 2.0 skinned mesh into the existing neutral skeletal interchange file. It uses `GlbSkeletalInterchangeImporter`, validates the result with `SkeletalMeshDataValidator`, and writes a separate `.psskel.json` file. Supported subset and limitations are documented in `docs/GLB_SKELETAL_INTERCHANGE_WORKFLOW.md`.

The focused CI project `SkeletalGlbImport.Tests` builds a synthetic GLB fixture and tests success, normalized weights, index retention, invalid joint references, invalid GLB header and cancellation. Do not describe this as PS4 extraction or native Xbox 360 skinning support. Next steps: run the focused CI workflow to completion, then expand to GLB animation import and/or connect skeletal payloads to a clearly versioned target-neutral prepared package. Native XDK/XPR/XG layout and real game/runtime compatibility remain separate research and implementation gaps.


## 2026-12-18 — Skeletal palette planning milestone

Added SkeletalPalettePartitionService and WPF **Partition Skeletal Palettes** action. Given a validated .psskel.json, the service greedily partitions triangles into deterministic batches with at most 75 global joints per local palette, remaps per-vertex weights to local palette indices, duplicates vertices crossing batch boundaries, and writes a versioned .pspalette.json output. The file writer is bounded and stages before atomic publication.

The focused SkeletalPalettePartition.Tests project covers two-batch splitting, deterministic palette order, preserved triangles, shared-vertex duplication, local-to-global joint mapping, impossible palette size, invalid configuration and cancellation. CI is configured to build and run it.

Do not describe the 75-joint planning cap as a confirmed hardware specification. This is still neutral planning data; native Xbox 360 vertex declaration/fetch descriptors, target shader integration, animation packing, XPR/XG resource creation, PS4 source decoding and real game runtime checks remain open.


## 2026-12-18 — GLB animation import increment

The skinned GLB importer now also reads one animation clip with LINEAR translation/rotation/scale channels targeting joints in the selected skin. Per-joint channel timelines are merged, vector channels are linearly sampled, quaternion channels use spherical interpolation, and non-animated TRS properties use node defaults. The WPF import flow saves the optional clip into .psskel.json and reports track/keyframe counts.

Focused tests include a synthetic animated skinned triangle, save/load round-trip and rejection of STEP interpolation. The importer explicitly rejects multiple clips, CUBICSPLINE, morph weights, non-joint targets, sampler reuse and matrix-authored animated joints. This remains neutral interchange animation data, not a native Xbox 360 animation package or PS4 proprietary animation decoder.


## 2026-12-18 — Eight-influence skin import

Skinned GLB import now accepts JOINTS_0/WEIGHTS_0 plus the optional paired JOINTS_1/WEIGHTS_1 set. Up to eight influences per vertex are combined; repeated joint indices are merged and positive weights are normalized. The synthetic animated GLB test fixture now covers two joints, both influence sets, and animation targeting the child joint. Incomplete second-set pairs are rejected. This remains neutral import data rather than an Xbox 360-native skinning declaration.


## 2026-12-18 — Prepared-package skeletal integration

Added `PreparedPackageSkeletalAssetService` to integrate a validated `.psskel.json` into an existing prepared package. It preserves the original skeletal interchange byte-for-byte (including an optional animation clip), generates a versioned `.pspalette.json` sidecar using the existing deterministic palette partitioner, and writes a supplemental `package-manifest.skeletal.json` after all sidecars are published. The supplemental manifest inventories the entire package and is independently verified before the operation reports success. Existing skeletal output is never overwritten; copying is bounded and cancellation-aware, and newly published outputs are rolled back if manifest generation or verification fails.

A new focused `PreparedPackageSkeletalIntegration.Tests` project covers integration, skeleton/weight round-trip, manifest verification, overwrite refusal and pre-cancelled operation. The development-branch workflow now builds and runs these focused tests. This is neutral interchange plus palette planning; the original `package-manifest.json` is intentionally not overwritten, and the supplemental manifest is the verification target after integration. No native Xbox 360 skinning resource or runtime compatibility is claimed. CI for this commit is pending.


## 2026-12-18 — Combined GLB skeletal package integration

Extended `GlbAssetPackageBuilder` to detect skinned GLB mesh nodes. If a supported skinned node is present, the builder imports the neutral skeletal mesh and optional supported animation, saves `skeletal/skeleton.psskel.json`, creates `skeletal/skeleton.pspalette.json` using the existing palette partitioner, and includes both in the same SHA-256 prepared-package manifest as PSMB geometry and extracted materials/images. Static GLBs continue through the existing static workflow with no skeletal sidecars. The WPF combined-package completion summary reports skeleton and animation counts and output paths. Extended `SkeletalGlbImport.Tests` to build a complete skinned GLB package, reload its packaged animation and verify the complete package manifest. Documentation updated. CI pending. The importer still supports one skinned mesh node and its documented embedded-buffer/accessor/animation subset; sidecars remain neutral interchange/planning data, not native Xbox 360 skinning or animation resources.


## 2026-12-18 — Skeletal palette sidecar read-back validation

Added `SkeletalPalettePartitionFileService.Load` with bounded JSON loading and structural validation of palette schema, collection sizes, palette limits/uniqueness, local joint references, normalized weights, batch indices and aggregate counts. When supplied the source mesh, it also checks global-joint mappings, positions, exact source influence preservation and source triangle order. The combined GLB package builder and standalone prepared-package skeletal integration both reload and validate the sidecar against the source mesh before package manifest publication. Added tests for successful round-trip and a corrupted local joint reference. Combined GLB package metadata schema is now v2. CI pending.


## 2026-12-18 — Semantic validation of skeletal package sidecars

Extended `PreparedPackageSemanticValidator` to locate `.psskel.json` and `.pspalette.json` sidecars, require a matching pair in the same directory, load/validate the skeletal interchange and cross-validate the palette sidecar against its source mesh. It reports missing partners and invalid sidecar content. Semantic result and report schema advanced to v2 with counts for skeletal interchanges and palette partitions verified. Added synthetic semantic-validation tests for a valid pair and a missing palette partner. CI pending.


## 2026-12-18 — Skeletal validation hardening and CI

Hardened palette sidecar loading with explicit aggregate vertex/triangle bounds, sequential batch IDs, non-negative global joint references (and source-skeleton upper bounds when cross-validating), plus cancellation checks inside large vertex/index loops. Changed the .NET workflow so the semantic-validation focused suite runs on every branch push, ensuring paired skeletal sidecar checks are exercised continuously rather than only during full regression.


## 2026-12-18 — Semantic validation gate in combined GLB package generation

The combined GLB asset-package builder now runs `PreparedPackageSemanticValidator` before manifest creation, rejects semantic issues rather than publishing a questionable package, writes `portingstudio-semantic-validation.json` into the staging package, then creates the final SHA-256 manifest covering the report and all other package assets. This validates extracted MTL texture references and, for skinned GLBs, the paired skeletal/palette sidecars against the source mesh. WPF completion summary reports the semantic report path and skeletal validation counts. Focused GLB tests assert report presence, skeletal checks and final manifest validity.


## 2026-12-18 — Skinned vertex/index stream intermediate

Added `Xbox360SkinnedVertexStreamPackageWriter` as a separate path, leaving the existing static vertex-stream writer and manifest unchanged. It consumes the validated skeletal interchange and palette sidecar, writes per-batch 60-byte vertices (FLOAT32 position, eight UInt16 palette-local blend indices, eight FLOAT32 blend weights) and UInt32 index payloads, and emits a versioned manifest with palette global-joint mappings, source hashes and animation metadata. Read-back verification checks payload hashes/lengths, finite positions and weights, normalized weight sums, local joint indices, and index bounds. Standalone prepared-package skeletal integration and combined GLB package generation now include this output. Added tests for payload layout, read-back counts and tamper rejection. This is an application-defined intermediate, not an XDK-native declaration or XG/XPR resource.


## 2026-12-18 — Skinned stream CI compile correction

The first Windows CI for commit `5655b934` failed during WPF compilation at a relational pattern that incorrectly used a non-constant manifest field as a pattern bound. Replaced it with explicit integer comparisons. The follow-up also records aggregate output vertex/triangle counts in the skinned-stream manifest, validates them against read-back payload totals, and requires the exact declared vertex attribute layout. The failed run did not reach tests; the corrected commit needs a fresh CI run.


## 2026-12-18 — GLB skinned-stream integration wiring correction

The Windows workflow for `5655b934` built the WPF app and regression test project successfully (0 warnings/errors), but `SkeletalGlbImport.Tests` failed because the combined GLB builder had declared the skinned-stream result fields without actually invoking the writer in its skinned-node branch. Added the missing palette sidecar read-back and `Xbox360SkinnedVertexStreamPackageWriter.Write` call before semantic validation and manifest creation. The standalone prepared-package skeletal integration already invoked the writer. Awaiting fresh CI.


## 2026-12-18 — Skinned stream binary-layout tests

Expanded `SkeletalPalettePartition.Tests` to read the generated binary payloads and assert the exact 60-byte vertex stride and byte offsets for FLOAT32 position, UInt16 palette-local joint index, FLOAT32 weight, plus little-endian UInt32 triangle indices. Expanded standalone prepared-package integration tests to assert skinned stream manifest/batch/payload inclusion. Expanded combined GLB package tests to assert animation track/keyframe metadata is carried into the skinned-stream manifest. Prior implementation commit `6bd0dc2` passed all configured focused CI checks.


## 2026-12-18 — Shared GLB coordinate conversion

Fixed a consistency gap in combined GLB package generation: PSMB geometry honored the caller's `MeshCoordinateTransform`, while skeletal sidecars previously stayed in source coordinates. The builder now applies the same unit scale and axis reflections to skeletal positions, inverse-bind matrices, animation translations/rotations and winding. Texture-V flipping is explicitly excluded from the skeletal transform. The effective transform is recorded in `glb-package-info.json`. Added a focused regression fixture checking transformed vertex position, winding, animation translation and regenerated skinned streams.


## 2026-12-18 — Binary-layout test declaration correction

The focused palette test project did not compile because the new raw-byte assertion referenced `firstVertexPayload` before its declaration. Moved the declaration to precede the read; production code was unaffected. The shared coordinate-transform implementation is included in the current branch and awaits fresh CI.


## 2026-12-18 — Coordinate-transform variable scope correction

The first Windows build of the shared-transform change found `effectiveTransform` was declared inside the skinned-node conditional but referenced by package metadata outside that block. Moved the declaration to the outer package-build scope so static and skinned GLBs both record the selected/default transform. No transform behavior changed.


## Latest verified checkpoint — 2026-12-18

- Development branch head at verification: `8a63fb1b8cbce6c2bd4e09b168adb5d72447a1c6`.
- Windows CI run #2716 passed: [GitHub Actions](https://github.com/00abdohesham00/application/actions/runs/50394051654).
- WPF Release build: 0 warnings / 0 errors.
- Regression project compilation passed.
- Skeletal GLB import/package tests passed, including shared coordinate conversion (scale, axis reflection, winding and animation translation).
- Skeletal palette partition tests passed, including exact binary layout offsets and tamper rejection.
- Prepared-package skeletal integration tests passed, including generated skinned vertex/index package.
- TT Games DAT, static Xbox 360 vertex-stream, PS4 metadata, PS4 PKG fingerprint and semantic validation focused tests passed.
- Full regression, shader generation, Xenos DDS tiler and source-cancellation suites were skipped by the workflow's opt-in condition; do not claim them passed.

Updated estimates at this checkpoint: A 71%, B 55%, C 42%, D 28%, E 72%, F 9%, G 52%, H 72%, overall 45%. Remaining critical work is native Xbox 360 resource serialization/runtime integration, proprietary PS4 asset decoding, broader shader/material translation and validation against real game assets/hardware.


## 2026-12-18 — Skeletal-aware prepared-package dependency analysis

- Dependency graph analysis no longer rejects packages solely because they contain no OBJ model; GLB/PSMB-oriented and skeletal-only packages can still be inventoried.
- `.psskel.json` nodes link to their paired `.pspalette.json` sidecar.
- When a sibling `SkinnedVertexStreams` or `skinned-vertex-streams` package exists, the graph verifies its manifest and hashes, then links the manifest to each batch's vertex and index payload.
- Missing palette sidecars or invalid stream payload references are surfaced as unresolved dependencies.
- Added a prepared-package integration regression that analyzes a skeletal-only package and checks the graph relationships.
- CI is pending. These remain application-defined intermediate assets, not native Xbox 360 resources.


Additional regression: the dependency graph test now deliberately removes the palette partner and flips a byte in a skinned vertex payload. It asserts both conditions are surfaced as unresolved dependencies rather than treating the package as dependency-closed.


## 2026-12-18 — Semantic gate validates skinned stream packages

- Extended semantic validation to discover skinned vertex-stream manifests, run the package read-back/hash verifier, and verify that source skeletal/palette filenames and hashes match the paired sidecars beside the stream directory.
- Added a `SkinnedVertexStreamPackagesChecked` result/report count; semantic report schema is now v3.
- GLB package build result and WPF summary expose the number of stream packages validated.
- Semantic tests build a real synthetic skinned stream package and assert payload tampering is rejected.
- CI pending. This remains integrity validation for application-defined intermediate files, not console-native validation.


CI for the dependency graph test batch exposed malformed C# escaping in its four JSON substring assertions. Replaced them with plain relationship-name checks; no production change. Fresh CI pending.


## Latest verified checkpoint — 2026-12-18 (dependency graph + semantic gate)

- Branch head: `db17e33f61b196fc25f083dd031598814c025ce4`.
- Windows CI run #2725 passed: [GitHub Actions](https://github.com/00abdohesham00/application/actions/runs/50395774104).
- Added skeletal/palette/skinned-stream relationships and binary payload dependencies to prepared-package dependency graphs; OBJ is no longer mandatory for graph generation.
- Dependency graph tests verify skeletal-only package support and detect a missing palette plus tampered stream payload.
- Semantic validation now verifies skinned stream package payload hashes and confirms the stream manifest's source skeletal/palette file names and hashes match the paired sidecars.
- Semantic report schema is v3; GLB WPF summary reports verified skinned-stream package count.
- Passed: WPF Release build, regression-project compilation, skeletal GLB, palette partition, prepared-package skeletal/dependency graph, TT Games DAT, static vertex streams, PS4 metadata, PS4 PKG fingerprint, and semantic validation suites.
- Skipped by workflow: full regression, shader generation, Xenos DDS tiler, source cancellation.
- Updated estimates: A 71%, B 55%, C 42%, D 28%, E 74%, F 9%, G 52%, H 73%, overall 46%.

### Next work

1. Extend neutral skeletal interchange to preserve normals, tangents and UVs rather than position/skin data only, with a versioned schema and backward-compatible v1 reading.
2. Carry those attributes through palette partitioning and skinned stream output, then add binary read-back tests.
3. Add explicit material/texture bindings to skeletal mesh packages and dependency validation.
4. Continue Xenos resource-layout and shader-generation work without labeling intermediate files as native resources.
5. Expand PS4 package extraction only where public structure and safe, lawful inputs allow; encrypted content remains blocked without authorized keys/specifications.


The follow-up documentation-only checkpoint commit is `cfb5970e69ef000cc947c70cc95d253e077de33c`. Windows CI run #2727 passed on that exact head: https://github.com/00abdohesham00/application/actions/runs/50396185224. No source code changed in that documentation-only commit.


## Latest skeletal attribute preservation batch — 2026-12-18 (CI pending)

- Skeletal mesh model adds optional per-vertex normals (Vector3), tangents (Vector4 including handedness), and TEXCOORD_0 (Vector2).
- Skeletal interchange schema is now v2; the reader remains backward-compatible with v1 files whose mesh JSON lacks these optional arrays.
- GLB skinned import reads FLOAT NORMAL, TANGENT and TEXCOORD_0 accessors, validates vertex counts and consistent semantic presence across all primitives.
- Mesh validator rejects mismatched counts, non-finite values, zero-length normals/tangent directions, and invalid tangent handedness.
- Coordinate conversion applies axis reflections to normals/tangents, normalizes directions, flips tangent W when handedness changes, and preserves UV values.
- Palette partition batches duplicate and preserve the optional attributes; palette sidecar reader validates counts, finite values, and correspondence to source vertices.
- Skinned stream writer now serializes a 96-byte intermediate record with stable offsets for position, optional normal/tangent/UV, blend indices and weights; manifest attribute list identifies the semantics actually present. This is not a native Xbox 360 fetch declaration.
- Tests extend the synthetic GLB fixture and cover schema-v1 read compatibility, schema-v2 round-trip, partition propagation, coordinate reflections, and binary stream attribute offsets.
- CI pending. Remaining gaps include normalized integer attribute accessors, additional UV sets, colors, morph targets, material bindings and actual native resource/runtime integration.


- Additional GLB UV handling: TEXCOORD_0 supports FLOAT, normalized unsigned byte and normalized unsigned short VEC2 accessors; the synthetic GLB regression fixture now exercises normalized unsigned-short decoding. CI pending.

- Expanded the GLB test fixture to cover all currently supported TEXCOORD_0 encodings: FLOAT, normalized UBYTE and normalized USHORT; integer accessors decode to the normalized [0,1] range. CI pending.


## Verified attribute-preservation checkpoint — 2026-12-18

- Latest code commit: `f9376fbde24a82020627cb43d96c280575587437`.
- Windows CI run #2738 passed: https://github.com/00abdohesham00/application/actions/runs/50398729885.
- Skeletal mesh data now includes optional normals, tangents and TEXCOORD_0. Skeletal interchange v2 writes these attributes while accepting v1 input; palette partition schema v2 writes attributes while accepting v1 input.
- GLB import supports FLOAT NORMAL/TANGENT and FLOAT/normalized UBYTE/normalized USHORT TEXCOORD_0. Optional attributes must be present consistently across every primitive and match POSITION counts.
- Coordinate conversion transforms normals/tangents and tangent handedness; UVs remain unchanged.
- Palette partitioning and 96-byte skinned vertex stream output preserve the imported attributes. The stream manifest is schema v2; offsets: POSITION 0, NORMAL 12, TANGENT 24, TEXCOORD_0 40, blend indices 48, blend weights 64.
- Focused CI passed WPF Release build, regression compilation, skeletal GLB, palette partition, prepared-package skeletal integration, TT Games DAT, Xbox static vertex stream, PS4 metadata, PS4 PKG fingerprint and semantic validation tests.
- Full regression, shader generation, Xenos DDS tiler and source cancellation were skipped.
- Updated progress estimates: A 73%, B 55%, C 42%, D 28%, E 75%, F 9%, G 52%, H 75%, overall 47%.
- Next high-value tasks: support additional UV sets and material bindings for skinned GLBs, preserve material/texture dependencies through prepared-package assembly, expand normalized/strided accessor support carefully, then deepen native Xenos/Xbox resource and runtime work.


## Verified GLB accessor hardening checkpoint — 2026-12-19

- Code commits: `be5ad72e04d24c47cdfb679652f6aa3fe35a978d` (accessor alignment/stride validation) and `b3aae232d7212b8787e24dcfde5a13b3e6f43333` (reject normalized mesh indices).
- Windows CI run #2741 passed for the first code commit: https://github.com/00abdohesham00/application/actions/runs/50400380144.
- Windows CI run #2743 passed for the second code commit: https://github.com/00abdohesham00/application/actions/runs/50400607340. PR validation run #2744 also passed: https://github.com/00abdohesham00/application/actions/runs/50400615059.
- Accessor reads now validate component-width alignment, embedded view bounds, and explicit byteStride constraints (4–252 bytes, divisible by four, and at least the element width).
- Mesh index accessors marked normalized are rejected as invalid glTF input.
- Regression tests cover malformed byteStride and normalized index accessors. Existing valid skeletal import, palette partition, prepared-package integration, TT Games extraction, Xbox vertex streams, PS4 metadata/fingerprinting and semantic validation checks passed.
- Full regression, shader-generation, Xenos DDS tiler and source-cancellation suites remain skipped by the workflow.
- Latest known overall engineering estimate remains 47%; these reliability fixes do not close the larger missing native Xbox resource/runtime and real-game validation milestones.
- Next substantial implementation target: preserve skinned GLB primitive/material bindings and connect their texture/material dependencies into prepared-package validation, then broaden skeletal attributes beyond TEXCOORD_0.


## Verified interleaved GLB accessor coverage — 2026-12-19

- Latest code commit: `bf2e2f642adfa9fc8a9673e3dc7f1653215635de`.
- Windows CI run #2747 passed: https://github.com/00abdohesham00/application/actions/runs/50401129930.
- The synthetic skeletal GLB fixture now exercises valid 16-byte interleaved FLOAT POSITION records with a 4-byte padding field, in addition to the malformed-stride rejection case. The import result is checked against the expected three positions.
- This confirms the importer respects the declared vertex stride instead of assuming tightly packed POSITION data.
- Overall project estimate remains 47%. The next substantial feature work should focus on preserving per-primitive material bindings and their texture dependencies, then expanding skeletal UV-set support.


## Skinned primitive material binding implementation — 2026-12-19 (CI pending)

- The skinned GLB importer now captures each primitive's material index and its primitive index, vertex start/count, and index start/count. A missing material remains an explicit null/default-material reference.
- Material references are checked against the GLB materials array during import.
- Combined GLB packages now emit `skeletal/material-bindings.json`, linked to the extracted `materials/materials.json` using the source GLB SHA-256 and material count.
- The sidecar writer validates material index ranges, primitive ordering and contiguous geometry ranges; the package builder reads it back before publication.
- Focused tests cover the valid primitive-to-material association and rejection of an out-of-range material reference.
- This preserves the association and dependencies but does not yet compile a skinned material shader or create native Xbox runtime bindings/resources.


## Package-wide skeletal material binding validation — 2026-12-19 (CI pending)

- Extended prepared-package semantic validation to discover and validate skeletal material-binding sidecars.
- The validator verifies the sidecar schema/source hash/material count, confirms the referenced extracted PBR manifest belongs to the same source GLB, and checks all material indices and primitive ranges.
- Semantic validation reports now include the number of skeletal material-binding sidecars checked (report schema v4).
- The skeletal GLB focused test asserts that a complete combined package passes the package-wide semantic check and reports one validated binding sidecar.


## Skeletal material dependencies in package graph — 2026-12-19 (CI pending)

- The prepared-package dependency graph now discovers the optional `material-bindings.json` sidecar beside a skeletal interchange.
- It adds explicit `primitive-material-bindings` and `material-manifest` dependency edges.
- The graph verifies the sidecar, extracted PBR manifest, source GLB SHA-256 and material count before marking both edges resolved; invalid or missing references are reported as unresolved.
- The GLB focused test verifies both dependency edges and their package-relative paths.

- Additional focused cases verify null/default material preservation when a primitive omits its material property and reject an out-of-range material index.


## GLB PBR texture/image dependency graph — 2026-12-19 (CI pending)

- The prepared-package dependency graph now reads the GLB material manifest's image inventory and per-material texture slots.
- Each extracted image is checked against its declared byte length and SHA-256 before its image-payload edge is marked resolved.
- Texture-slot edges are emitted for each PBR slot and point to the extracted image payload; slots whose image is missing, unsafe, absent from the inventory or hash-invalid remain unresolved.
- Synthetic GLB fixture now embeds a PNG base-color image; the package test verifies the image is extracted and the graph links the baseColor slot to `materials/image_0000.png`.


## Verified GLB PBR image dependency graph — 2026-12-19

- Code commit: `23f1b9de3cd9c5fc97cd4849148efbc4dc016e5a`.
- Windows CI run #2765 passed: https://github.com/00abdohesham00/application/actions/runs/50404351939.
- The dependency graph reads extracted image inventory entries from `materials/materials.json`, checks the declared byte length and SHA-256, and emits `image-payload` plus per-slot `texture-slot:...` edges.
- The synthetic GLB fixture includes an embedded PNG base-color image. The combined package extracts it, and the graph connects the skinned primitive's material binding to the PBR manifest and the actual PNG.
- Package integrity verification remains valid because dependency graph output is generated in a separate package copy in the test.
- Current engineering estimate advances to 48%; native Xbox 360 runtime/resource integration and real-game validation remain major gaps.

**Additional regression in progress:** tamper with the extracted PNG and assert that the dependency graph reports the size/hash mismatch as unresolved.


## Verified texture payload tamper detection — 2026-12-19

- Test commit: `5976716cae0a0fef206ee679078d6d13e9868a3c`.
- Windows CI run #2767 passed: https://github.com/00abdohesham00/application/actions/runs/50404737802; PR validation run #2768 passed: https://github.com/00abdohesham00/application/actions/runs/50404743983.
- Added a package-copy regression that alters the extracted PNG while keeping the file present; the dependency graph must mark image payload and PBR texture-slot dependencies unresolved because the SHA-256 no longer matches the manifest.
- Latest verified project estimate remains 48%. Current branch head: `5976716`.
- The next major geometry increment is additional UV-set preservation through skeletal interchange, palette partitioning and the skinned vertex-stream intermediate. Native Xbox 360 resource/runtime integration remains the largest gap.


## 2026-12-19 — Skeletal material-binding geometry coverage (CI pending)

Prepared-package semantic validation now loads the unique sibling skeletal interchange for each material-binding sidecar and verifies that the final contiguous primitive vertex/index ranges cover the complete skeletal geometry. This prevents a syntactically valid but truncated binding sidecar from being counted as semantically valid. Added a focused regression that shortens a primitive vertex range and expects package validation to reject it. The implementation and test are committed as `e6e069f823dfe135b98d7e2df0f61e8127fb18bb` and `a6653f7cc9e0e77652ae74bb0d0f87f3ee90c0ba`. CI has not yet been observed for this code; do not report it as verified until the Windows workflow passes.


**Follow-up — dependency graph consistency:** the prepared-package dependency graph now performs the same sibling skeletal geometry coverage check before resolving primitive-material-binding edges. This keeps semantic validation and dependency analysis aligned when a package is inspected independently. Commit: `ba1347656eab02c649b8409fdbef31cc81766b90`. Windows CI run #2773 is executing the preceding validator/test checkpoint; the graph follow-up run is queued. No new verification claim is made yet.


## 2026-12-19 — Skeletal material-binding identity and dependency integrity (CI pending)

- The skeletal material-binding writer now validates the extracted material manifest schema version, source filename, source SHA-256, material count and bounded entry count before emitting the sidecar.
- Material-binding JSON rejects duplicate/case-variant properties and unknown fields at the root and primitive-binding levels; source filenames containing path separators or drive delimiters are rejected.
- Primitive vertex/index range adjacency uses 64-bit arithmetic to avoid integer-overflow acceptance.
- Prepared-package semantic validation and dependency-graph analysis now require the material manifest to identify the same source filename/hash/material count as the binding sidecar, and reject duplicate material-manifest properties.
- Added regressions for mismatched source filenames, path traversal, unknown nested fields, duplicate fields, and dependency graph edges from skeletal primitive bindings to the material manifest.
- Relevant implementation/test commits include `d625aab`, `f44df76`, `70a5fe1`, `a097687`, `d7461e8`, `d9172f7`, and `ee6564a`.
- Windows CI for the latest combined checkpoint has not yet been observed. Do not treat this batch as verified until the build and focused suites pass.

The current engineering estimate remains approximately **48% overall**. This batch improves reliability and traceability of the skeletal material pipeline; it does not add native Xbox 360 resource serialization, shader bytecode, runtime integration, or real-game conversion validation.



## Latest verified checkpoint — 2026-12-19

- Latest code/test fix: `895e28718a584eab2b8153c6c69780cca06285b5`.
- Latest source work includes duplicate MTL material declaration detection, cancellable SHA-256 verification of skeletal/palette sidecars, and cancellation propagation through PSMB reads in prepared mesh-quality analysis.
- Added tests for duplicate MTL declarations and pre-cancelled mesh-quality analysis.
- Windows push CI [#50409763618](https://github.com/00abdohesham00/application/actions/runs/50409763618) and PR CI [#50409768237](https://github.com/00abdohesham00/application/actions/runs/50409768237) both passed.
- WPF Release build, regression-project compilation, focused skeletal GLB/palette/prepared-package suites, TT Games DAT tests, Xbox 360 vertex-stream tests, PS4 metadata and PKG fingerprint tests, and semantic-validation tests passed.
- This workflow intentionally skipped the full regression suite, shader-generation tests, Xenos DDS tiler tests, and source-asset cancellation tests. Do not claim these skipped suites passed in this checkpoint.
- Current overall engineering estimate remains **48%**. Native Xbox 360 resource serialization/runtime integration, full shader bytecode/runtime integration, legitimate-key-dependent PS4 package decryption/extraction, and validation with real LEGO Batman 3 assets remain major gaps.

**Current remote branch head before docs update:** `895e287`. The documentation update itself will advance the branch; check the branch head and CI again before telling the user to pull.


## Latest verified code checkpoint — 2026-12-19

- Latest code commit: `8af40eb58de33e25985c2ac5b0ee7ca2ba0a5be6`.
- `PreparedPackageMeshQualityAnalyzer` now checks cancellation during bounded vertex scans and connected-component aggregation.
- Mesh-quality reports are staged in a unique sibling directory and atomically published with a directory rename only after the report is complete. Failed/cancelled publication cleans up the staging directory.
- `MeshQualityAnalyzer.Analyze` now accepts an optional `CancellationToken` and checks cancellation during OBJ parsing, duplicate-position lookup, triangulation, edge-topology analysis, and final vertex counting. Existing callers remain compatible.
- Added a pre-cancelled OBJ mesh-quality regression assertion.
- Windows push CI [#50410913902](https://github.com/00abdohesham00/application/actions/runs/50410913902) and PR CI [#50410920303](https://github.com/00abdohesham00/application/actions/runs/50410920303) both passed WPF Release build, regression-project compilation, and the branch's selected focused test suites.
- Full regression, shader-generation, Xenos DDS tiler, and source-asset cancellation suites were skipped by branch policy. Do not claim these suites passed in this checkpoint.
- Major remaining gaps remain native Xbox 360 resource serialization/runtime integration, XDK shader bytecode compilation, legitimate-key-dependent PS4 package decryption/extraction, and real-game asset validation.
- Overall engineering estimate remains approximately **48%**.

The status and handoff documents are being refreshed after this verified code checkpoint. Re-check latest branch SHA and CI before telling the user to pull.


## Latest verified code checkpoint — 2026-12-19 (OBJ analysis/repair responsiveness)

- Latest source-code commit: `a51a9a68f7028b2b799e5449d57c34f23ac38ff0`.
- `MeshQualityAnalyzer.Analyze` now accepts an optional cancellation token. It checks cancellation during OBJ line parsing, duplicate-position lookup, triangle calculation, edge-topology construction/counting and final vertex counting.
- `PreparedPackageMeshQualityAnalyzer` checks cancellation during large vertex scans and connected-component aggregation. It stages the report in a unique sibling directory and publishes the complete report directory by rename after the file is flushed; temporary staging is cleaned on failure/cancellation.
- `MeshRepairOptimizationService` now checks cancellation during large triangle-degeneration filtering, edge construction, adjacency creation, winding propagation, used-vertex/compaction passes, duplicate accounting and triangle grouping. Polygon triangulation also checks cancellation during projection, self-intersection checks and ear clipping.
- Added a pre-cancelled OBJ mesh-quality regression assertion; existing mesh-repair cancellation regression remains in `Tests/Program.cs`.
- Windows push CI [#50411272392](https://github.com/00abdohesham00/application/actions/runs/50411272392) and PR CI [#50411280018](https://github.com/00abdohesham00/application/actions/runs/50411280018) both passed WPF Release build, regression-project compilation and the branch's selected focused checks.
- Full regression, shader-generation, Xenos DDS tiler and source-asset cancellation suites were skipped by branch policy. Do not claim these skipped suites passed.
- The status document has been refreshed. This handoff update itself will advance the branch SHA; verify latest Actions runs before telling the user to pull.
- Overall engineering estimate remains approximately **48%**. Native Xbox 360 resource serialization/runtime integration, XDK shader bytecode compilation, encrypted PS4 package extraction and real-game asset validation remain major gaps.


## Latest verified code checkpoint — 2026-12-19 (skeletal palette validation)

- Source checkpoint: `9e3495424d7a5791a9d02961badf0779482f1427`.
- `SkeletalPalettePartitionService` propagates cancellation into mesh validation and checks cancellation throughout joint collection, weight remapping, batch validation and aggregate counting.
- `Xbox360SkinnedVertexStreamPackageWriter.Verify` hashes payloads incrementally with cancellation checks and validates global joint palettes without uncancellable LINQ scans.
- `SkeletalPalettePartitionFileService.Load` checks palette uniqueness, source positions/weights/optional attributes, source topology, per-batch vertex references, and rejects unreferenced output vertices. Current v2 files are strict; legacy v1 files may omit optional attributes and remain supported.
- New focused assertions cover altered source geometry, optional attributes, unreferenced vertices and cancellation.
- Windows push CI [#50412886408](https://github.com/00abdohesham00/application/actions/runs/50412886408) and PR CI [#50412892596](https://github.com/00abdohesham00/application/actions/runs/50412892596) passed WPF Release build, regression project compilation and selected focused tests (skeletal GLB, palette partition, prepared-package skeletal integration, TT Games DAT, Xbox 360 vertex streams, PS4 metadata/PKG fingerprint and semantic validation).
- Full regression, shader-generation, Xenos DDS tiler and source-asset cancellation suites were skipped by branch policy.
- `PROJECT-STATUS.md` now records the checkpoint. This handoff update advances the branch SHA; verify the latest CI runs before asking the user to pull.
- Overall engineering estimate: approximately **48%**. Native Xbox 360 resource serialization/runtime integration, XDK shader bytecode, encrypted PS4 package extraction and real-game validation remain major gaps.


## 2026-12-19 — New package-wide readiness audit (CI pending at handoff)

- Added `Xbox360PreparedPackageReadinessAuditor` to run one read-only pass across prepared-package semantic dependencies, the final SHA-256 inventory, static and skinned vertex-stream packages, material/shader bundles, Xenos mip packages and explicit Xenos resource-layout sidecars.
- Each discovered subsystem receives a PASS/FAIL/INFO finding. The JSON report includes counts, relative paths, concise diagnostics and explicit native-build blockers.
- The report is intentionally saved outside the prepared package so it cannot invalidate the package's hash manifest. Desktop UI exposes **Audit Prepared Package** and **Cancel Package Audit**.
- The report always marks native Xbox 360 build readiness false: no native XDK/XPR/XG resource serialization, official GPU microcode compilation, complete executable/runtime binding or real LEGO Batman 3 / LEGO DC Super-Villains end-to-end validation is claimed.
- Added synthetic prepared-package integration coverage, including a tampered vertex payload that must trigger both package-hash and vertex-stream verification failures.
- Prior checkpoint `0159925c828c85e7606b06726a97383d7fb4f40a` passed both Windows workflows. The package-wide auditor commit still needs fresh CI; verify both push and PR workflows before asking the user to pull.
- Overall engineering estimate remains approximately **48%**; this audit makes package quality visible but does not close native runtime gaps.


## Latest implementation — package-wide readiness audit

- Latest code checkpoint at this handoff update: `02e39ba486c48ac0e3f3c33b017827c37cd9a148`.
- New service: `Xbox360PreparedPackageReadinessAuditor`. It runs the existing semantic validator, prepared-package manifest verifier, static and skinned vertex-stream verifiers, material/shader package verifier, Xenos texture mip verifier, tiled DDS mip verifier and Xenos resource-layout verifier.
- New WPF actions: **Audit Prepared Package** and **Cancel Package Audit**. The audit is read-only and emits a standalone JSON report with PASS/FAIL/INFO findings, relative paths, counts and native-build blockers.
- Report writing requires the package root, rejects any destination inside the package, refuses overwrite and publishes atomically. This prevents the report from invalidating the package's SHA-256 inventory.
- Tests cover a prepared package with two converted meshes/two vertex-stream outputs, package-wide pass, tampered vertex payload (both package and stream verifiers must fail), package-local report rejection and pre-cancelled audit. Xbox 360 vertex-stream suite: **27 passed, 0 failed**.
- Windows push CI [#50415181815](https://github.com/00abdohesham00/application/actions/runs/50415181815) passed WPF Release build, regression-project compilation and selected focused suites. Windows PR CI [#50415175987](https://github.com/00abdohesham00/application/actions/runs/50415175987) was pending when this handoff text was prepared; verify its final result before asking the user to pull.
- Full regression, shader-generation, Xenos DDS tiler and source-asset cancellation suites were skipped by branch policy. Do not claim they passed.
- Native XDK/XPR/XG serialization, official Xbox 360 GPU microcode compilation, executable/runtime integration, encrypted PS4 package extraction and real LEGO game validation remain major gaps. Overall engineering estimate remains approximately **48%**.


## Latest workflow checkpoint — expanded focused CI coverage

- Workflow commit: `d6e23c648f5a0c5224767fb7b78f15c3f3b814e6`.
- Windows PR CI [#50415579862](https://github.com/00abdohesham00/application/actions/runs/50415579862) passed.
- CI now runs shader-generation, Xenos DDS tiler and source-asset cancellation tests on every push/PR. All three passed on this checkpoint. Full regression remains deferred to manual workflow dispatch with `run_full_regression=true`.
- The readiness audit code checkpoint remains `02e39ba486c48ac0e3f3c33b017827c37cd9a148` and its 27-test vertex-stream suite passed. Newest branch head after documentation refresh may advance; verify Actions and branch SHA before asking the user to pull.
- Continue next with larger native-output work: investigate XDK-compatible vertex/resource declaration and shader integration from authoritative references, then implement only format behavior that can be independently validated. Do not fabricate native XPR/XG or microcode fields.
- Overall estimate remains approximately **48%**.

## 2026-12-19 — Decoded TT Games asset signature inventory (CI pending)

- Added `TtGamesDecodedAssetIdentifier`, a conservative second stage for numbered outputs from the CC4 decoded-record extractor.
- Detects fixed signatures for DDS, PNG, JPEG, GLB v2, ZIP, RIFF/WEBP, KTX2, Ogg and FLAC; TGA, OBJ, MTL and glTF JSON are only medium-confidence candidates.
- Produces `asset-identification.json` with record index, filename, size, SHA-256, format, suggested extension, confidence and a next-validator note.
- Reads only a 64 KiB prefix for classification and streams the full SHA-256 with cancellation. Enforces 100,000 files / 2 GiB aggregate, rejects empty files and reparse points, and never renames or mutates decoded records.
- Wired the scan into MainWindow with **Identify Decoded Assets** and **Cancel Asset Scan** controls; scanning runs asynchronously and displays format counts and the report path.
- Signature coverage also includes CC4/0TAD metadata and paired HSER NuResource candidates; a synthetic TSH fixture checks the latter. This is only a signature hint, not a NuResource parser.
- Added tests for PNG/GLB recognition, unknown records, source preservation, hash/size provenance and cancellation; added `docs/TT_GAMES_DECODED_ASSET_IDENTIFICATION.md`.
- CI is pending. Run the Windows WPF Release build and `TtGamesDatExtraction.Tests`; do not call the work validated until those checks pass.
- Next: connect signature findings to dedicated structural validators without guessing asset types; then work toward logical archive-path reconstruction and title-specific NuResource parsing. Native XPR/XG, official shader microcode, PS4 PKG decryption and runtime integration remain major blockers.

## 2026-12-19 — CC4 nested-folder separator regression fix (CI pending)

- First Windows CI run built the WPF app and focused test project, then reported 88 passed / 1 failed. The failure was the existing synthetic nested-folder name-map test: the parser appended a separator to a folder name and then added another separator when joining the child.
- Corrected path joining to trim the stored trailing separator before adding the child segment. A new Windows run on the updated branch is pending.

## 2026-12-19 — Resolved CC4 logical-path extraction (CI pending)

- Added `TtGamesDatLogicalFileExtractor` to reconstruct output folders from the CC4 logical-name inventory and validated physical-record table.
- Extracts only `HasResolvedName` entries with `chunk2-index-hint` or `name-crc` mappings; unresolved names and `index-fallback` / `file-id-order-fallback` mappings are counted and skipped. Rechecks DAT source ranges, applies the existing bounded chunk decompressor, and stages all output before publishing.
- Path safety rejects rooted/drive paths, traversal, invalid Windows characters, excessive depth and duplicate destinations. No overwrite; read-back SHA-256; cancellation and failures remove staged output.
- Emits `logical-extraction-manifest.json` containing logical and physical indexes, archive path, mapping method, codec, byte counts and hashes.
- Added focused tests for nested path mapping, unresolved skipping, manifest, overwrite refusal and traversal. Added WPF **Extract Resolved CC4 Paths** / cancel actions with an explicit warning about unvalidated reverse-engineered mapping assumptions.
- Documentation: `docs/TT_GAMES_DAT_RECORD_DECOMPRESSION.md`. CI must pass before pull.

## 2026-12-19 — Decoded asset structural triage (CI pending)

- `TtGamesDecodedAssetIdentifier` now validates more than the GLB/DDS magic bytes.
- GLB v2: checks version, exact total length, first JSON chunk type, four-byte alignment and bounds; walks all chunk headers in the full file (100,000 cap) and rejects truncated, misaligned or out-of-bounds chunks; parses the JSON chunk when it fits in the 64 KiB prefix and requires `asset.version` 2.x.
- DDS: checks base header size, pixel-format structure size, dimensions, FourCC flag and DX10 extension presence.
- Malformed GLB/DDS signatures are classified separately as malformed candidates, not as valid assets.
- Added synthetic valid and malformed GLB/DDS fixtures to TT Games extraction tests. Documentation updated at `docs/TT_GAMES_DECODED_ASSET_IDENTIFICATION.md`.
- Added per-format category totals (files, bytes, suggested extension and confidence) to the service report and JSON manifest; tests assert category totals exactly reconcile with inventory totals. The WPF completion dialog now shows this grouped breakdown.
- CI pending; these are triage checks, not replacements for complete format validators.


## 2026-12-19 — Logical extraction verifier filesystem-boundary hardening

- Changed `TtGamesDatLogicalExtractionVerifier` to enumerate one directory level at a time instead of using recursive `SearchOption.AllDirectories` enumeration.
- Reparse points are now detected before any directory is descended into; they are reported as `reparse-point` issues and are never followed.
- Motivation: recursive enumeration can traverse a junction/symlink before a later safety check gets a chance to inspect it, potentially escaping the selected extraction root during verification.
- Code commit: `460537d2b16b49c4007182a5a70e147cc1589d8a`; status documentation commit: `ac7dd97773a0e4ef890668a53a0d994bc386ab8d`.
- Windows CI status must be checked before treating this security fix as verified or asking the user to pull.

- Added a Windows regression fixture in `TtGamesDatExtraction.Tests` that creates a directory symlink to an external folder and asserts the verifier reports the reparse point without enumerating the external sentinel file. Test addition commit: `0e60e94fe98984eab4a12e0016a4da99c51cae93`; status update commit: `4809554e209ef80d0edc17b4600c48e22edaedee`.

## 2026-12-19 — TGA structural asset validation (Windows CI pending)

- Added `TgaTextureInspector` for bounded TGA v1 header and full pixel-stream validation: indexed, true-color and grayscale layouts; uncompressed and RLE packets; dimensions, image-ID/palette bounds, descriptor metadata, packet expansion, indexed-pixel palette range checks and truncation checks.
- Decoded asset identification now upgrades plausible TGA candidates to high confidence only after the full supported pixel stream passes; malformed and unsupported variants are distinguished.
- Added synthetic tests for uncompressed true-color, RLE run packets, RLE overrun, truncated payloads and inventory integration.
- This does not decode pixel values or establish visual correctness; TGA v2 extension/developer metadata remains uninterpreted.
- Added `docs/TGA_STRUCTURAL_INSPECTION.md`.
- Commits: inspector `ce364e3`, identifier integration `ffc5e34`, regression tests `b6a5062`, docs/status follow-ups pending below.
- Windows CI is pending; do not treat the implementation as verified until the Windows workflow passes.

## 2026-12-19 — TGA decode and WPF PNG conversion (Windows CI pending)

- Audited the existing `TgaTextureDecoder` and connected the full TGA inspector/decoder to a new `TgaPngConversionService`.
- Added a WPF **Convert Selected TGA to PNG** action for the selected TGA asset. It validates the selected path remains inside the analyzed project, requires an output parent outside the project, supports cancellation, stages a temporary PNG, validates the written PNG structure, hashes output, and refuses overwrite.
- Improved TGA inspector indexed alpha metadata handling and explicitly classifies unsupported optional color maps on true-color/grayscale images as unsupported rather than high-confidence supported candidates.
- Added regression tests for true-color, RLE, indexed non-zero palette origin, grayscale, bottom-origin normalization, indexed alpha, PNG read-back/hash, overwrite refusal and cancellation.
- This does not decode proprietary TT Games wrappers or create native Xenos/XPR resources. Windows CI is pending.
- Commits: inspector correction `a6e17b9`, decoder tests `1fdd842`, conversion service `b8ae4bb` / `09755a5`, conversion tests `ddb98e9`, WPF action `15c6dee` / `6b831e0` / `d25117b`, documentation/status follow-ups below.

- Follow-up verification found a Windows compiler error caused by the `Convert` method name shadowing `System.Convert` in SHA-256 formatting. Fixed with an explicit `System.Convert.ToHexString` call in commit `f7a720a` before proceeding. Expanded decoder tests again in `73454a5` to cover literal RLE packets and 16-bit palette indices with origins above 255.

- Added explicit negative tests for optional color maps on true-color TGA and interleaved scan ordering; both remain unsupported and are not promoted as validated assets (`301b0ca`).


## 2026-12-19 — Sample-kit evidence integrated into package readiness audit (CI pending)

- `Xbox360PreparedPackageReadinessAuditor` now discovers nested `porting-sample-kit.json` manifests and independently runs `PortingSampleKitVerifier` on each kit directory.
- Successful kits produce a PASS finding with verified payload counts; missing or tampered payloads produce a FAIL finding with bounded issue details. No discovered kit produces an INFO finding explicitly stating that real source samples were not validated.
- This connects sample evidence to the aggregate audit without claiming proprietary decoding, native Xbox 360 output, or real-game validation.
- Implementation commit: `0ef6b42`. Windows CI must pass before pull.
- Added regression coverage in `TtGamesDatExtraction.Tests`: a valid sample kit must create a PASS evidence finding in the aggregate readiness audit, and a tampered payload must create a FAIL finding. This checks the cross-service integration rather than only testing the standalone sample-kit verifier.


## 2026-12-19 — TGA Xenos and conservative address checks in aggregate readiness audit (CI pending)

- The aggregate `Xbox360PreparedPackageReadinessAuditor` now discovers TGA-derived `texture.xenos2d.manifest.json` packages and invokes `TgaXbox360TexturePackageVerifier`. The success finding explicitly says source replay is not claimed when the source TGA is not supplied.
- For every structurally verified `.xenos2d.layout.json`, the auditor now parses the layout and runs `Xbox360TextureResourceAddressAuditor`. Fully assessable conservative extent coverage is PASS; incomplete or below-upper-bound assessments are INFO with the calculator warnings. Do not interpret these estimates as certified GPU allocation or hardware validation.
- Added `TtGamesDatExtraction.Tests` regression coverage for a synthetic 1x1 24-bit TGA converted into an intermediate Xenos surface, independent package verification, and discovery by the aggregate readiness auditor.
- Implementation commits: `8aabd35` (auditor integration), `5217bae` (regression coverage), `da1a9a8` (status documentation). Windows CI must pass before pull.


## 2026-12-19 — DDS Xenos surface verification added to aggregate readiness audit (CI pending)

- `Xbox360PreparedPackageReadinessAuditor` now discovers `texture.xenos2d.json` packages and runs `DdsXbox360TextureConversionVerifier`, including the package's optional resource-layout descriptor check.
- The audit reports payload/manifest integrity only when no original DDS is supplied; source identity and conversion replay are not claimed.
- `Tests/Program.cs` covers successful DDS-to-Xenos package discovery (PASS) and byte-tampering detection (FAIL).
- Commit: `530d04e` auditor integration; `bb85ddc` regression coverage. Wait for Windows CI before pulling.
