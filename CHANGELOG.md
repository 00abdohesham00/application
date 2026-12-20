# Changelog

## Unreleased - scene integration (branch claude/core-asset-model-integration)

- Added loss-aware conversion between `SceneModel` and `AssetScene` (`SceneConverter`, `ConversionReport`, `SceneSidecar`, deterministic buffer set) and an on-disk `SceneInterchangePackage` with hashed manifest and read-back verification.
- Added `SceneAssetBridge` in the WPF project: PSMB (v1/v2, via the existing reader) and GLB skeletal import results -> `AssetScene`. `PortingStudio.csproj` now references `PortingStudio.Core`.
- Added `PortingStudio.SceneIntegration.Tests` (137 checks) and wired it into CI; documented in `docs/CORE-SCENE-INTEGRATION.md`.

## Unreleased - core asset model (branch claude/core-asset-model-integration)

- Added `PortingStudio.Core` rich typed asset model (`AssetScene`), validator, strict `assetscene.v1` JSON, provenance/confidence types, game/target profiles with evidence, source-container abstraction with decoder registry, staged `PipelineRunner`, and an automatic `SampleKitExporter`/`SampleKitVerifier`.
- Added `PortingStudio.CoreAssetModel.Tests` (110 checks including a mutation fuzz); verified on .NET 10 / Linux only. Windows CI not yet run.
- CI: pull requests into `claude-code-development` and pushes to `claude/**` now trigger the workflow; the new tests run in it; `nightly-full.yml` runs the full regression and every `*.Tests` project nightly.
- Added `docs/CORE-ASSET-MODEL.md` (including how this coexists with `codex/core-scene-foundation`) and the end-to-end completion guide (`docs/PortingStudio-Complete-Completion-Guide.docx`).
- No existing source file in the WPF project was changed.

## 18 December 2026 — Xenos resource-layout descriptor schema
- Added strict schema-v1 JSON descriptors for explicit 1D, 2D, 3D and cube texture resources, including format block geometry, endian mode, base/mip data regions and individual subresource ranges.
- Added validation for complete mip/array-face coverage, legal mip-chain length, 2D/3D dimension bounds, 32-block pitch alignment, range containment, overlap, duplicate properties and unknown fields.
- Added regression fixtures for valid BC1 mip metadata, format geometry, JSON round-trip, missing mip levels, impossible mip counts, invalid formats, oversized 3D dimensions and malformed/unknown JSON fields.
- Added `docs/XENOS_RESOURCE_LAYOUT_SCHEMA_V1.md` with the schema and its limitations. Packed mip tails remain explicitly unsupported; this is not native XPR/XG generation or certified GPU allocation calculation.

## 18 December 2026 — strict Xenos resource-layout descriptors
- Added a versioned JSON resource-layout model for explicit 1D, 2D, 3D and cube metadata, supported format block geometry, endian mode, base/mip regions and per-subresource ranges.
- Added strict enum/field parsing, case-insensitive duplicate-property rejection, bounded reads, checked range arithmetic, mip/slice coverage checks, overlap detection and explicit rejection of packed mip tails until independently implemented.
- Added regression fixtures for valid BC1 mip metadata, format geometry, round-trip parsing, missing mip coverage, cross-region overlap, unknown formats, duplicate fields and undeclared fields.
- This validates explicit metadata and package bookkeeping only; it does not calculate certified GPU allocations or generate native XPR/XG resources.

## 2026-12-18 — Xenos texture verifier fixes and full regression checkpoint

- Corrected TGA and DDS Xenos manifest deserialization to use the camel-case property names written by the package builders.
- Corrected the Xenos 2D, 3D and DDS round-trip assertions so conversion read-back is checked against the original linear source bytes.
- Added `docs/XENOS_NATIVE_TEXTURE_RESOURCE_RESEARCH.md`, documenting independently referenced Xenos resource metadata, storage alignment, format geometry and packed-mip constraints.
- Full Windows pull-request CI passed on code checkpoint `2268830`: WPF Release build, regression-project compilation, **899 main regressions**, semantic validation (17), shader generation (33), Xenos DDS tiler (71), source-asset cancellation (7), and Xbox 360 vertex-stream tests (13); all passed with zero failures.
- Current TGA/DDS tiled outputs remain intermediate packages, not native XPR/XG resources. Packed mip tails, native resource headers, fetch constants, game-specific bindings and target-runtime validation remain future work.

## 2026-12-18 — DDS BC mip-chain Xenos package workflow

- Added a reusable DDS mip-chain package builder for supported single 2D BC1, BC2, BC3 and BC5 textures.
- Reads the bounded source with cancellation, validates the supported texture shape, tiles each declared mip independently, and writes per-mip SHA-256 records through the existing safe staging package writer.
- Rechecks source identity after inspection to detect changes during preparation; validates that inspected dimensions, format and mip count agree with the converted data.
- Added a desktop toolbar action for the complete mip chain, with cancellation, output isolation from the source project, and post-write package verification.
- Added BC1, BC3 and BC5 ATI2 package regression fixtures, source-identity checks, duplicate-manifest rejection, payload-tampering detection and pre-cancellation coverage. These tests are committed but have not yet been executed by the development-branch workflow.
- Package manifests preserve the original DDS filename, byte count and SHA-256 identity; verification can compare the package against the original DDS and rejects source mismatches, incomplete identity and duplicate JSON properties.
- Limitation: mip allocations are independent intermediate surfaces; packed Xenos mip tails, native XPR/XG resource metadata, game-specific layout and runtime bindings remain outside this feature.

## 2026-12-18 — Desktop DDS BC2/BC3 Xenos top-mip export

- Added a desktop toolbar action for exporting the selected DDS texture when it is a supported single 2D BC2/BC3 resource.
- The action extracts only the top mip, aligns the explicit block pitch, writes the existing hash-backed Xenos tiled package, and verifies the output by replaying conversion from the original DDS.
- The UI rejects paths outside the analyzed source root and requires the output parent to be outside the source project.
- Clearly identifies the result as an intermediate tiled block surface, not a native XPR/XG resource; lower mips and game-specific metadata are not generated.
- Existing regression fixtures already cover BC3 package creation, round-trip conversion, source replay, manifest validation, output tampering and rejection of unsupported BC1. New WPF UI integration is pending Windows CI build; full regression execution remains deferred on this development branch.

## 2026-12-18 — TGA Xenos package export workflow

- Added a hash-backed TGA-to-Xenos RGBA8 package builder and verifier with bounded manifest parsing, duplicate-property rejection, output integrity checks, and optional replay against the original TGA.
- Added regression fixtures for package creation, successful source replay, payload tampering, overwrite refusal and cancellation.
- Added a desktop toolbar action to export the selected TGA into a separate package folder, using a 32-pixel-aligned pitch and requiring source-replay verification before reporting success.
- Windows WPF Release build and regression-project compilation passed on commit 028c810 in CI run 50190098858; the full test executables were skipped by the development-branch workflow. The desktop UI wiring is a subsequent increment and is pending its own CI verification.

## 2026-12-18 — Explicit TGA-to-Xenos RGBA8 surface encoding

- Added a bounded TGA-to-Xenos surface encoder that decodes supported TGA variants, converts BGRA pixels to explicit RGBA8 channel order, and uses the existing Xenos tiled-surface encoder.
- Requires caller-supplied 32-pixel-aligned pitch and endian mode; records source/output SHA-256 values and clearly states that this is an intermediate tiled surface, not a game-native XPR/XG resource.
- Added regression coverage for a decoded-color round trip, hash consistency, invalid pitch, pre-cancellation and an explicit Swap8In32 round trip. The initial WPF Release build and regression-project compilation passed on the encoder/test checkpoint; the additional endian fixture is awaiting its own CI compile. Full regression execution remains deferred on the development branch.

## 2026-12-18 — Source readiness input consistency checks

- The readiness builder now independently reconciles inventory byte totals and per-format counts against the classified file list before generating a report.
- It also validates individual classification entries and rejects malformed duplicate groups, repeated paths, invalid SHA-256 values and duplicate-audit totals that do not reconcile.
- Added regression coverage for mismatched inventory byte totals and kind counts. Windows WPF Release build and regression-project compilation passed; development-branch test execution remains skipped.

## 2026-12-18 — Format-specific source readiness guidance

- Readiness items now recommend the actual integrated structural inspector for supported PS4 package, SFO, DDS, PNG, raster-image, GLB and OBJ formats.
- KTX2 and TT Games DAT/HDR candidates receive explicit scope and pairing cautions; unsupported formats are not presented as automatically convertible.
- Added regressions for PNG and OBJ next-step recommendations. Windows build and regression-project compilation are pending CI; full regression execution remains deferred on the development branch.

## 2026-12-18 — Source readiness detail in the desktop audit

- The Audit Source Assets view now lists the first 50 per-file readiness findings, their relative paths, sizes, and concrete next steps instead of showing only aggregate counts and duplicate groups.
- The report documentation now describes the bounded display and root-relative path behavior.
- Windows build and regression-project compilation are pending CI for this UI increment.

## 2026-12-18 — Source-asset readiness report integrity

- Readiness items now retain their root-relative source paths so repeated filenames in different folders remain distinguishable in downstream reports.
- Readiness report construction now validates duplicate-audit SHA-256 values, unique groups and file paths, per-group sizes, and aggregate file/byte totals before publishing the summary.
- Added regression coverage for same-named files in separate folders and malformed duplicate-audit digests. Windows build and regression-project compilation are pending CI; full test execution remains deferred on this development branch.

## 2026-12-17 — Stable source reads and PS4 metadata correlation safety

- GLB geometry import holds one read-only source handle across structural inspection and extraction, reads its bounded buffer in cancellation-aware chunks, and detects early EOF.
- DDS metadata inspection derives size and payload bounds from one opened handle. BC2/BC3 decoding holds a read-only handle across inspection and pixel extraction, preventing a source replacement between those passes on Windows.
- Xenos mip-manifest duplicate-property traversal checks cancellation recursively.
- PS4 metadata correlation now uses proximity only when the directory contains exactly one PKG and one SFO. A unique CONTENT_ID match remains preferred; ambiguous folders are left unpaired. Added a two-PKG/one-SFO regression fixture.
- Windows WPF build and regression-project compilation passed at 3a5221b before the final DDS decoder and PS4 correlation changes. Latest follow-ups are pending a fresh Windows build/compile; no full regression execution is claimed.

## 2026-12-17 — 3D DDS volume storage estimation integration

- DDS inspection reports now expose the parsed volume depth as a non-breaking additional property.
- The texture-storage estimate UI now supports single-volume 3D DDS files and reports per-mip width, height, depth and linear payload bytes using the existing volume estimator.
- Array and cube-map restrictions remain explicit; the estimate is linear payload only, not a Xenos allocation or runtime compatibility result.
- Windows .NET 10 WPF Release build and regression-project compilation passed at commit `575a94c` (Actions run `50164151671`); regression execution was skipped.

## 2026-12-17 — Explicit Xenos 3D volume mip-package workflow

- Added a 3D volume mip-package builder that composes the existing 3D Xenos untile and endian-conversion stages, records per-level depth, and emits source/output SHA-256 metadata.
- Extended the shared package verifier to validate 2D versus 3D conversion declarations, dimension bounds, depth, contiguous output ranges and depth-aware byte counts.
- Added a strict bounded JSON plan reader for 3D volume mip levels, including duplicate/unknown-property rejection, overlap checks, cancellation and descriptor bounds.
- Added a 2D/3D selector to the explicit mip-package WPF window; both paths use the same source/output verifier.
- Added regressions for 3D plan parsing, duplicate and invalid-depth plans, package output/source hashes, tampered manifest depth and cancellation.
- Core WPF Release build and regression-project compilation passed at `702737d`; subsequent UI/test-fixture commits were awaiting CI at the time of this entry. Full regression execution remains deferred.
- This produces verified intermediate linear block data only; native XPR/XG resource creation, format decoding, title-specific layout discovery, runtime binding and playable-game generation remain out of scope for this increment.

## 2026-12-17 — Cancellation-aware Xbox 360 material manifest verification

- Material pipeline and shader-binding JSON parsing now propagates the verification cancellation token through recursive duplicate-property checks.
- Added a pre-cancelled verification regression.
- Windows .NET 10 WPF Release build and regression-project compilation passed at bd39ef1; full regression execution remains deferred on the development branch.

## 2026-12-17 — Prepared package manifest integrity hardening

- Manifest verification now parses bounded JSON from the opened read-only handle and rejects duplicate properties recursively, including case-variant names and nested file-record properties.
- Recursive duplicate-property validation honors cancellation.
- Package creation and verification hash file contents from stable read-only handles and use the opened stream's length for size accounting.
- Manifest path validation rejects NTFS alternate-data-stream syntax and trailing-dot/space aliases.
- Added regressions for duplicate top-level and nested manifest properties and alternate-data-stream paths.
- Windows build/compile passed at checkpoint d1353cb before the final cancellation/path-alias/nested-test follow-ups; those latest follow-ups remain pending verification.

## 2026-12-17 — Xbox 360 material package JSON validation

- The material package verifier now rejects duplicate JSON property names recursively in both the pipeline manifest and shader-binding manifest before reading schema, source, texture, material or shader metadata.
- Added tampered-package regressions for duplicate `Schema` properties in both manifests.
- Windows build/compile verification is pending for this addition.

## 2026-12-17 — Xenos mip source-verification snapshot consistency

- Refactored package verification to retain the validated manifest snapshot for the source-aware verification overload.
- Removed the second manifest-path open/deserialize, preventing a time-of-check/time-of-use gap where package and source identity could be checked against different manifest contents.
- Added a regression ensuring source-aware verification rejects case-variant duplicate JSON properties through the same strict parser.
- Windows build/compile verification is pending.

## 2026-12-17 — TGA parser boundary and alpha validation

- Added bounds checks for the optional TGA image-ID field in both header inspection and pixel decoding.
- Aligned malformed true-color attribute-bit declarations with invalid-data error classification.
- Added regressions for truncated image IDs, 16-bit one-bit alpha, grayscale-plus-alpha, 32-bit indexed-palette alpha, and malformed true-color attribute declarations.
- Windows build/compile verification is pending for these final follow-up changes.

## 2026-12-17 — TGA image-ID bounds and alpha regression coverage

- TGA decoder and header inspector now reject image-ID lengths that extend past the available source bytes before advancing to palette/pixel data.
- Added regressions for truncated ID fields, 16-bit true-color one-bit alpha (opaque and transparent), 16-bit grayscale-plus-alpha, and 32-bit indexed-palette alpha.
- These additions await Windows build verification; the previous checkpoint's WPF Release build and regression-project compilation succeeded.

## 2026-12-17 — TGA attribute declaration validation

- Aligned TGA header-inspection validation with the decoder for indexed palettes, true-color and grayscale attribute-bit declarations.
- Rejects unsupported alpha/attribute declarations before the UI reports a structurally acceptable header.
- Added a malformed indexed-palette attribute regression. Windows verification is pending.

## 2026-12-17 — Xenos mip JSON and manifest validation hardening

- Rejects duplicate JSON property names in explicit 2D mip plans and package manifests before deserialization, using the same case-sensitivity rules as their serializers.
- Aligns verifier per-axis mip dimensions with the plan reader's 1–8192 block bounds.
- Adds regression fixtures for duplicate plan fields, duplicate manifest fields and oversized manifest dimensions. Windows verification is pending.

## 2026-12-17 — TGA and Xenos mip verifier hardening

- Extended TGA decoding/header inspection to 15-bit true-color images and added pixel/header regressions.
- Added malformed RLE packet, right-origin orientation and 32-bit alpha regression coverage.
- Tightened Xenos mip manifest verification to enforce the same per-axis 1–8192 block dimension limits as the explicit plan reader; added a tampered-manifest regression.
- These new changes await Windows build/regression verification.

## 2026-12-17 — TGA 15-bit true-color coverage

- Added 15-bit true-color support to the TGA decoder and structural header inspector.
- Expands 5:5:5 RGB channels into opaque BGRA32 without interpreting the unused high bit as alpha.
- Added focused header and pixel-decoding regressions. Windows build/regression verification remains pending.

## 2026-12-17 — TGA workflow integration

- Added `.tga` to source-inventory extension candidates without falsely treating the extension as a verified signature.
- Appended the new `TgaTexture` enum value rather than inserting it among existing values, preserving the numeric values of previously serialized source-asset kinds.
- Integrated TGA decoding into main-window texture previews, material texture previews, selected-texture inspection and the batch conversion picker.
- Expanded regression coverage for true-color, grayscale, palette-indexed raw/RLE packets, bottom-origin orientation, malformed indices and truncated data. Windows build/regression verification remains pending.

## 2026-12-17 — TGA decoding and conversion

- Added a bounded TGA decoder for raw/RLE true-color, grayscale and indexed images, including palette expansion, alpha handling, image-origin normalization, and malformed/truncated input rejection.
- Integrated `.tga` into the existing batch texture conversion workflow so decoded TGA sources can be exported to PNG/BMP/JPEG/TIFF.
- Added focused regressions for indexed raw/RLE packets, out-of-range palette indices, truncated pixel payloads, and indexed-TGA-to-PNG conversion. Windows verification is pending.

## 2026-12-17 — Indexed TGA header validation

- Extended header-only TGA inspection to recognize uncompressed and RLE color-mapped variants.
- Validates palette origin/length, supported palette-entry depths (15/16/24/32-bit), supported pixel-index depths (8/16-bit), and palette payload bounds including the optional image-ID field.
- Rejects truncated palettes and color-map declarations on true-color/grayscale variants. This is metadata validation only; indexed pixel decoding and palette expansion are not implemented.
- Added five focused regression checks for raw/RLE indexed TGA and malformed palette cases. Windows build/test verification is pending.

# Unreleased
- Kept classic TIFF and BigTIFF extension expectations variant-specific: classic TIFF content with `.btf`/`.tf8` is now reported as a signature/extension mismatch rather than verified. Added regression coverage.
- Rooted source inventory now rejects reparse points in the selected root or its parent path before processing inventory inputs, matching the existing source-file safety policy.
- Truncated TIFF byte-order/magic prefixes are explicitly reported as malformed rather than falling through to an extension-only candidate; added a three-byte prefix fixture.
- Tightened KTX2 dimensional validation: cubemaps must be square, and 3D textures cannot declare array layers. Added malformed cubemap and 3D-array fixtures.
- Expanded TIFF regression fixtures to cover big-endian classic TIFF, out-of-range classic first-IFD offsets, and invalid BigTIFF offset-size/reserved fields.
- Rooted source inventory results are now sorted by normalized relative path (rather than basename alone), keeping same-named files in separate folders deterministic in exports and summaries.
- Added the `.btf` and `.tf8` BigTIFF extensions to source classification and texture inventory; a matching extension remains only a candidate unless the BigTIFF header is structurally verified. Added verified `.btf` and unverified `.tf8` fixtures.
- Source signature inventory entries now retain root-relative paths, so duplicate filenames in separate subfolders remain distinguishable in JSON reports and text summaries. The rooted inventory overload checks path containment before opening files and skips outside-root inputs with a warning. Added regression coverage for duplicate basenames and root-boundary enforcement.
- Extended TIFF source triage to distinguish classic TIFF from BigTIFF (both byte orders), validate BigTIFF offset-size/reserved fields, and reject first-IFD offsets that cannot fit in the source file. Classic TIFF first-IFD offsets are also range-checked. Added little-/big-endian BigTIFF fixtures and an out-of-range offset case; this is header validation, not image decoding.
- Aligned malformed-BMP reporting with the stricter signature parser: impossible DIB sizes and pixel offsets that point into headers now receive `MalformedSignature` rather than falling back to an unverified extension candidate.
- Refined KTX2 structural checks to honor the specification's `levelCount = 0` base-level convention, enforce the dimension-derived maximum mip count, and compare stored/uncompressed level lengths when no supercompression is declared. Payload alignment is only checked at the guaranteed four-byte boundary for uncompressed levels; format-specific stronger alignment is not guessed. Regression fixtures cover zero-level semantics and an excessive mip count.
- Tightened BMP structural triage so the declared DIB header must fit inside the declared file size and the pixel-data offset cannot point back into the file/DIB headers. Added a malformed-offset regression fixture; this still does not decode pixels or validate every DIB variant.
- Deepened KTX2 source triage to validate the bounded mip-level index (up to 32 entries), aligned and in-file level payload ranges, non-overlapping metadata/level ranges, dimensional constraints for 1D/2D/3D/cubemap layouts, optional metadata offset/length consistency, and the KTX2 zero-levelCount base-level convention. Level payload alignment is deliberately not guessed because the required alignment depends on the texel-block format and supercompression scheme. Added a two-level synthetic container fixture and malformed level/metadata overlap coverage. This remains structural identification only; it does not decode KTX2 payloads or convert GPU formats.
- Strengthened KTX2 source triage from identifier-only recognition to bounded header validation: checks type size, dimensions, face/level counts and DFD/KVD/SGD ranges. Updated fixtures and added an out-of-file metadata-range rejection case. This remains format identification, not texture decoding.

# Unreleased
- Expanded source-asset signature triage to recognize KTX2, BMP and TIFF headers, preserve extension-mismatch evidence, and flag truncated KTX2 containers; added focused regression fixtures. Recognition is identification only, not full decoding or conversion.

- Hardened Xbox 360 material package verification: the verifier now requires explicit SHA-256 declarations for source and texture integrity, calculates each bundled texture's digest and byte count from the same opened read-only stream, rejects growth/truncation during hashing, and enforces a one-million-submesh inspection ceiling. Added focused regressions for unsupported integrity algorithms and pre-cancelled verification. The complete Windows regression suite was intentionally not run in this implementation batch; verification remains pending.

- Hardened the MTL-to-shader planning handoff: resolved texture paths are normalized to portable package-relative paths against an explicit allowed root, files that disappear or resolve outside that root are rejected, reparse points are refused, and unsafe unresolved references are represented without preserving traversal paths. The dependency-graph workflow now passes its selected asset root into the planner.
- Corrected `map_d` alpha extension ordering so `-ps-alpha-mode` and `-ps-alpha-cutoff` are applied before selecting the generated alpha permutation and writing cutoff constants; map-level options take precedence over material-level alpha metadata. Added regressions for mask/blend selection, cutoff precedence and unresolved opacity textures.
- Shader-generation review now explicitly identifies unsupported `map_RMA` channel packing, separate `map_Pr`/`map_Pm` sampling and per-pixel `map_Ns` sampling rather than leaving them as generic unused maps. These maps are not falsely counted as generated samplers. Material feature analysis skips null entries consistently with its regression contract.
- Windows CI verified at `3334f788`: WPF Release build passed; main regression **769 passed, 0 failed**; semantic validation **17 passed, 0 failed**; shader generation **33 passed, 0 failed**; Xenos DDS tiler **71 passed, 0 failed**; source-asset cancellation **7 passed, 0 failed**; Xbox 360 vertex-stream **13 passed, 0 failed**. [CI run 50135445373](https://github.com/00abdohesham00/application/actions/runs/50135445373).

- Tightened MTL texture-option translation in Xbox 360 shader generation: `-s` and `-o` now validate one-to-three numeric components, explicitly report ignored non-default third (2D-inapplicable) components, and reject malformed `-clamp` values instead of silently treating them as wrap. Added regressions for UV scale/offset, V-flip offset correction, clamp binding, ignored third components and malformed clamp values; execution remains deferred.


- The Xbox 360 material shader generator now samples MTL `map_Ka` as an ambient-occlusion mask at sampler s6, multiplying only the ambient-light term by its red channel. It explicitly warns that generic MTL `map_Ka` is assumed to be a red-channel AO mask and that `Ka` ambient color is not applied. Unlit materials omit the map with an explicit review note. The shader package writer now accepts the resulting three-digit feature-permutation filenames and a 1,024-permutation ceiling. Added generator, analyzer and package-output regression coverage; execution remains deferred.


- GLB geometry import now decodes normalized integer NORMAL and TEXCOORD_0 attributes in addition to FLOAT streams. It also resolves the active scene, traverses node hierarchies, composes matrix/TRS transforms, transforms positions and inverse-transpose normals, expands repeated mesh instances, and reverses triangle winding under mirrored transforms. Added synthetic coverage for translation, quaternion rotation, nested transforms, shared-mesh instancing, matrix translation, mirrored winding, conflicting transform declarations, missing node tables, multiple parents, singular normal transforms and malformed cyclic graphs. Integer attribute decoding is covered by a synthetic signed-byte normal/unsigned-byte UV fixture. Proprietary material, skin, morph and animation decoding remains out of scope.

- Reduced GLB geometry-import peak memory by retaining JSON/BIN chunk views over the bounded source buffer instead of allocating separate full-size copies. Added a source-length consistency check between inspection and import read. The importer now rejects strided index bufferViews, with a regression ensuring malformed index layouts never publish an OBJ.

- GLB-to-PSMB conversion now emits a sibling `.psmb.json` audit manifest with source/output SHA-256 hashes, byte lengths, geometry totals, production-reader validation status and explicit limitations. The source is re-hashed after conversion to detect mutation; existing sidecars are protected from overwrite, and mesh publication is rolled back if the audit sidecar cannot be published. The desktop result displays both hashes and the audit path. Regression coverage verifies the audit metadata and sidecar no-overwrite behavior.
- Added a direct GLB-to-PSMB conversion service and WPF workflow. Supported GLB triangle geometry is extracted to a staged OBJ, passed through the existing tangent-generation and PSMB exporter, read back with the production PSMB reader, and only then published to the requested output path. Added cancellation and no-overwrite behavior plus regressions for successful read-back, pre-cancellation and destination protection. PSMB remains an application-defined intermediate, not an Xbox 360-native mesh resource; GLB scene transforms, materials, skins, morph targets and animation remain unsupported.
- Corrected OBJ face-corner serialization for GLB primitives with UVs and normals, aligned geometry-limit error messages with enforced limits, and propagated cancellation into the indexed-mesh OBJ loader.

- Added an initial bounded GLB 2.0 triangle-geometry extraction path to OBJ. It decodes embedded non-sparse FLOAT VEC3 POSITION, optional FLOAT VEC3 NORMAL and FLOAT VEC2 TEXCOORD_0 accessors, plus optional unsigned scalar triangle indices. It validates finite attributes and index ranges, enforces limits aligned with the downstream OBJ reader, honors cancellation and publishes output atomically. Added regressions for a GLB triangle that re-imports through the OBJ loader and for out-of-range indices. Scene transforms and non-position attributes remain explicit limitations.


- GLB 2.0 inspection now validates sparse accessors, including sparse-only accessors, sparse count limits, index component types, index/value bufferView references, alignment, byte ranges and the prohibition on byteStride for sparse views. BufferView offsets are checked for four-byte alignment. Added regression fixtures for valid sparse-only data, truncated sparse values and invalid sparse byteStride. Also removed a nullable-flow warning in vertex-stream package verification.

- Integrated optional vertex-stream package generation into the dependency-closed prepared-package workflow. The pipeline now stages OBJ preparation, PSMB conversion, optional verified vertex/index streams and final package-manifest hashing together, then atomically publishes the completed directory. Added a package cancellation control that discards the unique staged output on cancellation or failure.

- Added a verified PSMB-to-vertex-stream intermediate package writer and main-window export/cancel workflow. It emits per-submesh FLOAT3 positions, normalized SHORT4N normals/tangents when present, FLOAT16_2 UVs and UInt16 indices with SHA-256 manifests, staged publication and read-back validation. The format is explicitly an application-defined intermediate, not a native Xenos fetch declaration or XG/XPR resource. Regression coverage now cancels during staged vertex serialization and verifies the temporary package is removed without publishing partial output.

- Added a dedicated Windows regression harness for source-audit and plaintext PKG cancellation. It verifies cancellation between streamed files, pre-cancelled readiness/extraction, interruption after staged PKG payload writes begin, absence of partially published metadata, and temporary staging cleanup.

- Added Cancel Audit and Cancel PKG controls. Source duplicate hashing and readiness analysis now receive cancellation tokens; plaintext PKG extraction passes cancellation through entry enumeration and staged file copying, cleaning partial output before reporting cancellation.

- Added a cancellable desktop material-shader package workflow. Cancellation propagates through parsing, mesh validation, shader generation, source hashing, texture copying and staged publication; staged output is removed and partial packages are not published. Timestamped output directories retain the no-overwrite policy, with a regression for pre-cancelled pipeline execution.

- Added a bounded BC1/BC2/BC3/BC5 DDS base-level and full-mip-chain tiler, per-mip Xenos tiled intermediate packages, integrity manifest/verifier and round-trip untile checks. Added a desktop workflow and dedicated regression harness. Packed mip tails, XPR/XG headers, GPU fetch constants and console-ready native resources remain out of scope.

- Added an MTL/PSMB v2 material asset pipeline that generates Shader Model 3 HLSL source, per-material shader/sampler/constant bindings, source integrity records and unchanged texture bundles. Normal-mapped submeshes require validated tangent frames. The output is source/intermediate material data only, not compiled XDK bytecode or native Xenos resources.

- PARAM.SFO string values now require a non-empty payload, exactly one terminal NUL byte and no embedded NUL bytes before strict UTF-8 decoding. Added regression cases for unterminated and embedded-NUL string values.

- Integrated bounded OBJ/MTL/texture semantic validation into prepared-package finalization before SHA-256 manifest creation. Invalid references stop finalization while preserving the semantic report and warning log; valid reports are included in the manifest. Added standalone validation UI, safe JSON report export, resource limits and an isolated regression harness.

- Added bounded enumeration of validated PS4 PKG entry-table records and a fixed-allowlist extractor for plaintext metadata only. Encrypted entries and the signed/encrypted PFS image are skipped; copied files are staged, SHA-256 hashed, and reported without overwriting existing output. Added desktop action and regression fixtures.

- Added a bounded, streaming SHA-256 duplicate audit for source assets, with cancellation, reparse-point protection, resource limits, and read-only reporting. Added a conservative readiness report that combines signature inventory and duplicate findings, assigns next steps to verified signatures, unverified candidates, malformed files and unknown formats, and states conversion/console-output limitations.

- Added bounded PNG chunk/CRC inspection with IHDR, palette, IDAT sequence, IEND, color-type/bit-depth, dimension and unknown-chunk validation. Added synthetic PNG regression fixtures for CRC corruption and malformed chunk ordering. This validates container integrity only; it does not decompress image data or decode pixels.

- Added bounded GLB 2.0 structural inspection for container length, chunk order/alignment/bounds, strict JSON parsing, embedded buffer/BIN consistency and basic scene resource counts. Added regression coverage for valid containers, malformed lengths/JSON, unsupported asset versions, invalid buffer declarations, duplicate JSON chunks, unknown chunks and cancellation. This is structural validation only; it does not decode GLB resources or produce Xbox 360-ready assets.

- Added bounded source-asset signature classification and batch inventory to the TT Games game-analysis workflow. Known PKG/SFO, DDS, PNG, JPEG, WAVE, Ogg, ZIP, GLB and PSMB signatures are distinguished from extension-only candidates; mismatched extensions and malformed/truncated headers are reported explicitly. DAT/HDR and TT Games-specific resources remain unverified candidates. Added regression coverage for signature verification, mismatches, malformed headers, unknown resources, cancellation, inventory totals and analysis-workflow integration.

- DDS DX10 inspection now reports premultiplied, opaque, and custom alpha semantics. The linear preview honors the declared opaque mode by forcing output alpha to 255; premultiplied and custom modes are explicitly disclosed rather than silently reinterpreted.
- Texture conversion now routes supported DXGI R16 formats, including R16G16B16A16_FLOAT, through the linear DDS decoder; half-float input can be exported to PNG with the documented SDR clamp behavior.
- Added DXGI R16_FLOAT and R16G16_FLOAT metadata recognition and top-mip preview decoding. Single-channel values are expanded to grayscale RGBA; two-channel values populate red/green with blue set to zero. Both use the documented half-float SDR clamp behavior. Added padded-row, out-of-range/NaN clamp, undersized-pitch and truncated-row regression coverage for both formats.
- Added test-only cross-checks of the 2D and 3D Xenos tiled-address calculations against the corresponding Xenia `Tiled2D` and `Tiled3D` reference formulas across supported block sizes and tile/slice boundaries. This verifies the address math only; it does not validate a game-specific resource descriptor or native resource writer.

## 14 December 2026 — DXGI half-float DDS preview

- Added metadata recognition for DXGI format 10 (`R16G16B16A16_FLOAT`) and top-mip linear preview decoding into RGBA8.
- Preview conversion clamps finite half-float channels to [0, 1] and maps NaN/infinity to zero; the inspector explicitly warns that HDR range is not preserved.
- Added a synthetic fixture covering fractional values, over-range and negative values, NaN and alpha conversion. Windows CI verification is pending.

## 14 December 2026 — Cancellable skeletal coordinate conversion

- Added a neutral skeletal coordinate conversion service for explicit uniform scale and axis reflections. It converts vertex positions, inverse-bind matrices, local animation translations/rotations and triangle winding while preserving skin weights and joint indices.
- Added the WPF conversion workflow with separate output selection and source-file preservation, plus a cancel control that passes cancellation through file loading, conversion and atomic output publication.
- Added nine focused coordinate/interchange regression cases in total, including pre-cancelled file loading and saving. Windows .NET 10 WPF Release build passed and **598 regression checks passed, 0 failed** at `2ebb38e` ([run 49336650694](https://github.com/00abdohesham00/application/actions/runs/49336650694)).
- Hardened toolbar initialization to wire the cancel control even when the conversion button already exists. The latest initialization-only fix at `189cd54` is awaiting CI verification.
- This remains a neutral interchange conversion. It does not decode proprietary PS4 skeletons, retarget animations, or generate Xbox 360-native skinning resources.

## Unreleased

- Added a bounded engine-neutral skeletal interchange JSON format for skeleton joints, inverse-bind matrices, per-vertex skin weights and optional local-space animation clips.
- Added mesh and animation validation on both save and load, a 64 MiB file limit, atomic output publication, cancellation checks and reparse-point protection.
- Added a desktop action to load and validate skeletal interchange files and display geometry, influence and animation summaries.
- Added regression coverage for skeletal mesh/animation round-trip, unsupported schema versions and malformed JSON. Windows .NET 10 CI passed: 550 regression checks, 0 failures.
- Explicitly does not claim proprietary PS4 skeleton/animation decoding, retargeting, coordinate conversion or Xbox 360-native skinning output.

## Unreleased

- Improved Xenos 2D and 3D untile cancellation responsiveness by checking within wide block rows, not only between rows.
- Added chunked cancellation-aware copying for standalone Xenos endian transforms and an in-place endian path used by 2D/3D surface conversion to avoid a second full-size surface allocation.
- Added a regression check for cancellation before standalone Xenos endian transformation.
- Changed PS4 PKG entry-table inspection to read contiguous entries sequentially instead of seeking for every entry, reducing overhead on large tables without changing the report format.

- Added cancellation checks within Xbox 360 asset-budget estimation, including texture and mip-level calculations; prepared-package budget generation forwards its cancellation token into the estimator.
- Added regression coverage for pre-cancelled budget estimation.

## Unreleased

- Extended cancellation through MTL material inspection and manifest generation; dependency-graph analysis now forwards its cancellation token into referenced material parsing.
- Added regression coverage for pre-cancelled MTL inspection.

## Unreleased

- Added cancellation-aware prepared-package texture budget inventory: directory traversal and per-file inspection now observe cancellation, and cancellation is checked before report creation and finalization.
- Added regression coverage confirming a pre-cancelled budget scan exits without creating its report directory.

# Changelog — Advanced development increment

## Mesh repair, material conversion and package preparation

- Added `MeshRepairOptimizationService` with non-destructive OBJ output, Euclidean position welding, unused-position removal, degenerate triangle removal, validated projected ear-clipping triangulation for concave polygons, local manifold face-winding propagation, positive/negative OBJ index resolution at face declaration, and before/after counts.
- Preserves `vt` and `vn` declarations, face-corner UV/normal references, and object/group/material section directives. Original vertex declaration lines are retained for kept positions, including optional vertex fields.
- Added configurable vertex-cluster simplification quality and Lossless / High / Balanced / Aggressive presets. Simplification is approximate and opt-in; warnings tell users to review silhouettes, seams and thin geometry.
- Added `MeshRepairWindow` and an entry point from the Xbox 360 Compatibility Engine workspace.
- Added `MtlMaterialConversionService` to export engine-neutral JSON material descriptions for common MTL properties, texture references/existence and unrecognized properties. This does not generate target-console shaders.
- Texture conversion now decodes the written output again and validates dimensions, reports RGBA base memory and explicit mip-chain estimates, and records those values in the conversion log.
- Added `PreparedPackageManifestService` to inventory prepared output files, record SHA-256 hashes and selected profile, and explicitly label the result as an asset package manifest rather than an Xbox 360 executable.
- Added UI actions for material manifest export and prepared-package manifest creation.
- Added regression assertions for repair, winding correction, UV/normal/section preservation, negative indices, source overwrite protection, simplification, material manifests and package manifests.

## Preserved prior features

All previously supplied inspection, asset browser, compatibility analysis, texture conversion, OBJ preparation, mesh diagnostics, topology, reporting and 3D viewer source files remain in the project.


## Codex continuation — dependency-closed asset package workflow

- Added `PreparedAssetPackageBuilder` to orchestrate OBJ preparation for selected models.
- Added transactional staging/commit, source/output overlap protection, empty-destination requirement, reparse-point checks, destination preflight, rollback of files created during a failed commit, and SHA-256-based deduplication of identical shared dependencies.
- Added a WPF **Build dependency-closed package** action and extended-selection OBJ list to the Xbox 360 Compatibility Engine workspace. It packages all selected OBJ models, its referenced MTL files and referenced texture maps, then writes a package manifest and runs structural revalidation.
- Added regression assertions for OBJ preparation, dependency closure, source preservation, output-folder safety, out-of-root model rejection, and shared dependency deduplication.
- This remains an asset preparation package, not an Xbox 360 executable or certified console package.


## Part A hardening — 10 December 2026

- Shared the OBJ importer's validated projected ear-clipping triangulator with the dependency-preparation pipeline; concave polygons now retain their correct filled area instead of being split with an unsafe triangle fan.
- Added regression coverage for concave preparation output and the 256-corner face limit.
- Added preparation input/dependency limits: 512 MiB OBJ and texture caps, 16 MiB MTL cap, four million lines, 8 MiB lines, two million vertex/UV/normal/face declarations, 256 face corners and material libraries, and 10,000 accumulated warnings.
- Restricted MTL texture dependencies to the OBJ project root and kept the PSMB exporter material-name limit aligned with its reader.
- Latest Windows .NET 10 CI verification: WPF build succeeded; **142 regression checks passed, 0 failed**.

- Added a ten-million-triangle aggregate safety cap to OBJ import, repair and dependency preparation.
- PSMB export now partitions submeshes by both 16-bit vertex count and the reader's 30-million-index cap, and refuses containers above the reader's 512 MiB file-size limit. Added partitioning/validation regression coverage.

- PSMB export now also enforces the reader's 100,000-submesh limit, with a regression test using two distinct materials.


## MTL material conversion hardening — 10 December 2026

- Constrained material-manifest texture resolution to the selected project root; references that escape the project are recorded as rejected unresolved references and never expose an outside absolute path.
- Added reparse-point checks along the MTL source and referenced texture paths.
- Added bounded MTL input handling (16 MiB, 500,000 lines, 64 KiB per line, 100,000 materials and bounded warning accumulation).
- Wired the WPF material-export action to pass the scanned project root, preserving legitimate paths such as `../Textures/tiny.ppm`.
- Added positive and negative regression coverage for safe relative texture resolution and project-root traversal rejection.
- Updated Windows CI to run the supplied demo project in addition to synthetic fixtures; latest verification: **150 passed, 0 failed**.


## MTL material coverage extension — 10 December 2026

- Added Wavefront `Ni` optical density, `Tf` transmission-filter color and `sharpness` preservation to the engine-neutral material manifest.
- Added a regression assertion covering all three properties.
- Latest Windows .NET 10 CI: WPF Release build passed; **151 regression checks passed, 0 failed**, including the supplied demo project.


## PBR material fields and package safety limits — 10 December 2026

- MTL conversion now preserves the common PBR extension properties `Pr` (roughness) and `Pm` (metallic), clamped to normalized 0–1 values, and recognizes `map_Pr`, `map_Pm`, `map_ORM` and `map_RMA` texture references.
- Regression coverage verifies roughness, metallic and PBR texture-map references.
- Prepared multi-model package building now caps selected models (256), unique files (100,000), aggregate staged data (4 GiB), aggregate triangles (20 million) and retained warnings (10,000).
- Regression coverage verifies the model-count guard rejects oversized selections before creating output.
- Windows .NET 10 CI: WPF Release build passed; **153 regression checks passed, 0 failed** at `236d8bb4`.


## Feature-aware mesh simplification — 10 December 2026

- Added opt-in feature-aware spatial clustering. The feature pass examines OBJ polygon adjacency and face normals, then protects vertices on open boundaries, non-manifold edges and sharp edges (normal alignment below cos 45°).
- The Mesh Repair window exposes the option and enables it by default; callers can disable it when intentionally welding across those features.
- Added regression cases for an open UV-seamed surface and a closed tetrahedral mesh with sharp edges.
- This improves the existing vertex-cluster simplifier but does not turn it into a quadric-error-metric (QEM) decimator; smooth-surface fidelity and triangle-count reduction remain approximate.
- Windows .NET 10 CI: WPF Release build passed; **155 regression checks passed, 0 failed** at `272a5618`.


## Mesh repair cancellation responsiveness — 10 December 2026

- Added bounded-interval cancellation checks to the vertex-clustering pass, feature-edge finalization and output serialization, in addition to existing line/face parsing checks.
- A pre-cancelled repair now exits before path validation, directory creation or file work.
- This is a responsiveness/safety improvement; output remains written atomically and cancellation must not leave a partial destination.
- Windows .NET 10 CI: WPF Release build passed; **160 regression checks passed, 0 failed** at `737eb5e6` (the subsequent output-folder default change also passed at `29bbeff3`).


## Raster texture import and conversion UI — 10 December 2026

- Expanded batch texture conversion inputs from PPM-only to PNG, BMP, JPEG and TIFF, while retaining PNG/BMP/JPEG/TIFF output encoders.
- Added a 512 MiB source-file cap and a 64-million decoded-pixel cap. Raster dimensions are inspected before full decode; malformed raster files are reported as per-file failures and any partially-created output is removed.
- Added regression coverage for importing each supported raster format and rejecting malformed image data.
- Added a main-window workflow to select multiple supported textures and convert them to PNG in a separate output folder outside the source project.
- Windows .NET 10 CI verification for the complete UI increment is pending.


## Main-window package preparation and integrity verification — 10 December 2026

- Added a main-toolbar **Build Prepared Package** action so users can select multiple OBJ models without first opening the compatibility-engine workspace.
- The action invokes the dependency-closed package builder, writes a SHA-256 manifest, then verifies the package before reporting success.
- Added manifest verification for schema, safe relative paths, duplicate entries, missing files, unexpected files, file sizes and SHA-256 content hashes; verification is bounded to 100,000 entries and 4 GiB.
- Added regression checks for valid packages, modified file content and unlisted extra files.
- Windows .NET 10 CI verified the WPF Release build with 0 warnings and **165 regression checks passed, 0 failed** at `36d631f7`. The follow-up manifest-size and package-enumeration limits are included in this verified build.


## Raster 3D preview build correction — 10 December 2026

- Corrected stale PPM-only report references in the multi-format 3D preview handler; the displayed image dimensions now come from the decoded bitmap.
- The failing CI run was traced to these stale references. A corrected commit is pushed and awaits its own Windows .NET 10 build.


## Prepared package validation reports — 10 December 2026

- The main-window package workflow now runs the compatibility analyzer against the completed prepared folder.
- It writes JSON and HTML structural validation reports inside the package before creating the SHA-256 manifest, so the reports are included in the verified file inventory.
- The completion summary reports valid OBJ counts, missing MTL/texture references, warnings and critical findings.
- Windows .NET 10 CI: WPF Release build passed with 0 warnings/errors; **165 regression checks passed, 0 failed** at `28933da6`.


## MTL compatibility analysis and package warning evidence — 10 December 2026

- Compatibility analysis now recognizes MTL optical/PBR scalar properties and extended texture maps including map_Ns, map_Pr, map_Pm, map_ORM and map_RMA.
- MTL conversion now preserves map_Ns (specular exponent) texture references as well as existing PBR maps.
- Added regression coverage confirming PBR map references resolve and are not incorrectly reported as unverified MTL properties.
- Prepared packages now include a preparation-warning log alongside JSON/HTML structural validation reports; all are included in the SHA-256 manifest.
- Windows .NET 10 CI: WPF Release build passed with 0 warnings/errors; **166 passed, 0 failed** at f948b169.


## 10 December 2026 — A–D continued

- Added distinct non-manifold edge reporting and PS4/target engine-variant assessment for Part A.
- Improved Part B DDS cubemap and truncated-payload diagnostics.
- Improved Part C MTL texture option and quoted-filename parsing, with regression coverage.
- Corrected Part D CC4 -12/-11 physical record parsing to use 16-byte records and full 64-bit offsets.
- Verified on Windows .NET 10: WPF Release build passed; 212 regression checks passed, 0 failed (run 48625400890).


## 10 December 2026 — A–D continued

- Improved OBJ triangulation and face-normal calculations for large finite coordinates; added regression coverage at 1e200 scale.
- Added safe handling test for maximum-width 64-bit CC4 payload offsets.
- Verified on Windows .NET 10: WPF Release build passed; 214 regression checks passed, 0 failed (run 48627137083).


## 10 December 2026 — A–D continued

- Mesh-quality analysis now handles double-precision OBJ positions and scale-independent degeneracy checks.
- DDS inspection now estimates legacy and DX10 3D volume payloads with depth-aware mip calculations, and validates DX10 3D array constraints.
- CC4 inspection safely handles maximum-width unsigned 64-bit payload offsets.
- Windows .NET 10 CI: WPF Release build passed; 218 regression checks passed, 0 failed (run 48628653746).


## A–D robustness and archive-scale inspection — 10 December 2026

- Mesh quality analysis now parses OBJ positions in double precision, uses normalized edge vectors for scale-independent triangle degeneracy checks, and avoids infinite spatial buckets for extreme finite coordinates.
- DDS inspection recognizes legacy DXT2/DXT4 and ATI1/BC4 tags, DXGI BC6H/BC7, and calculates depth-aware 3D mip payload estimates alongside array/cube-map sizing.
- Added a 64-million-voxel inspection limit for 3D DDS resources and regression fixtures for invalid oversized volumes.
- Refactored embedded TT Games DAT inspection to read only the declared metadata region (maximum 64 MiB) instead of reading the complete DAT archive. Original DAT offsets are retained in reports.
- Added a 128 MiB sparse-DAT regression fixture proving bounded metadata reads, plus BC7 2D/3D, volume-limit and extreme-coordinate mesh tests.
- Windows .NET 10 CI: WPF Release build passed; **224 regression checks passed, 0 failed** at `dd42c994` ([run 48630679031](https://github.com/00abdohesham00/application/actions/runs/48630679031)).
- These changes do not implement Xenos texture tiling/swizzling/endian conversion, native shader compilation, executable generation or a playable game port.


## DDS format regression coverage — 10 December 2026

- Added regression cases for legacy ATI1/BC4 payload sizing, DXT2/DXT4 premultiplied-alpha identity, and DXGI BC6H payload sizing.
- Latest Windows .NET 10 CI: WPF Release build passed; **228 regression checks passed, 0 failed** at `84a09886` ([run 48631430649](https://github.com/00abdohesham00/application/actions/runs/48631430649)).


## 10 December 2026 — A–D robustness and format research

- Part A: OBJ quality analysis now normalizes homogeneous vertex coordinates and rejects zero or invalid weights; added regression coverage.
- Part B: expanded DDS format recognition for legacy ATI1/BC4, DXT2/DXT4 and DXGI BC6H/BC7, with depth-aware volume mip accounting and oversized-volume rejection.
- Part C: MTL map parsing now handles zero-argument `-halo` and three-component `-turb`; incomplete turbulence vectors are rejected instead of corrupting the referenced filename.
- Part D: added whole-archive CMP2 recognition, a 64 MiB embedded metadata cap, bounded reads from large DAT files and high-bit metadata-offset decoding coverage.
- Added `RESEARCH-NOTES-A-D.md` documenting community CC4 record-layout evidence, Xenos texture layout/endian references, and explicit PS4 compatibility validation requirements.
- Windows .NET 10 CI: WPF Release build passed; **234 regression checks passed, 0 failed** at `5b46c98f` ([run 48634627635](https://github.com/00abdohesham00/application/actions/runs/48634627635)).
- No PS4 payload decryption, Xenos-native texture output, Xbox shader bytecode, XEX generation or playable-port result is claimed.


## Latest A–D continuation — 10 December 2026

- **A — Mesh analysis:** added bounded OBJ input handling: 512 MiB file cap, 8 MiB line cap, 4,000,000-line cap, 2,000,000-vertex/face caps, 100,000 corners per face and 1,000,000 aggregate face corners before topology allocation. Homogeneous OBJ vertex weights are normalized when the declaration is unambiguous.
- **C — Materials:** numeric MTL vectors/scalars now reject malformed or non-finite values instead of silently substituting defaults. The converter preserves the view-dependent `d -halo` factor separately, and shader analysis counts it as a transparency feature. Texture-map switches are validated against known MTL options; `-t` is the turbulence option, while `-halo` belongs to the dissolve statement, not a texture-map switch.
- **D — Game evidence:** TT Games DAT candidates now include the first 32 header bytes and a SHA-256 fingerprint of up to the first 64 KiB. This is a prefix fingerprint, not a full-file hash or proof of game identity. No DAT payload extraction/decompression was added.
- **B — Research:** Xenos resource layout notes now distinguish format, endian mode, pitch, tiling, depth/array and packed-mip state. Current DDS work remains metadata inspection only; Xenos untile/endian/mip-tail/native output is not implemented.
- **Verification:** Windows .NET 10 WPF Release build passed and **241 regression checks passed, 0 failed** at code commit `e1c1b25b` ([CI run 48639109628](https://github.com/00abdohesham00/application/actions/runs/48639109628)). The branch-head documentation-only run is separate.
- **Boundaries:** exact Batman 3 PS4 asset-format compatibility, native Xbox resources, Xbox shader bytecode, XEX packaging and a bootable port remain unverified/not implemented. `main` remains untouched.


## Prepared-package repair, audit and progress — 13 December 2026

- Integrated optional conservative OBJ repair into `PreparedAssetPackageBuilder`. Repair runs on the staged prepared OBJ before dependency merging; source-project files remain unchanged.
- The WPF **Build Prepared Package** workflow now offers conservative repair and reports duplicate welding, unused-vertex removal, degenerate-triangle removal and local winding correction.
- Added per-model progress reporting to the package builder and surfaced it in the main-window status/footer.
- Added `PreparedPackageMeshRepairReportService` to write a portable JSON audit with package-relative model paths, repair options, per-model/aggregate metrics, warnings and explicit limitations.
- The repair audit is generated before dependency analysis and package-manifest creation, so its bytes are covered by the package SHA-256 inventory.
- Added regression coverage for post-weld degenerate removal, dependency preservation, source immutability, PSMB read-back conversion, audit report contents and manifest inclusion.
- Windows .NET 10 CI at `ebfe5f85`: WPF Release build succeeded with 0 warnings/errors; **429 regression checks passed, 0 failed** ([run 49143265358](https://github.com/00abdohesham00/application/actions/runs/49143265358)).


## 13 December 2026

- Hardened Xenos 2D untile against invalid block-size descriptors by validating the block size before destination-buffer allocation.
- Added regression coverage for early rejection on large and minimal surface dimensions.


## Mesh pipeline cancellation responsiveness — 13 December 2026

- Added optional cancellation tokens to indexed PSMB export, verified export/read-back, and PSMB reading while preserving existing call-site compatibility.
- Large vertex and index loops now poll cancellation periodically; batch mesh conversion passes its token through export and package-report verification.
- Added regression checks for pre-cancelled export, verified export, and reader operations, including confirmation that cancelled exports do not publish output files.
- Cancellation remains cooperative: filesystem reads and the OBJ parser's initial load are not yet interruptible internally.


## DDS single/dual-channel format support — 13 December 2026

- Extended DXGI DDS inspection and CPU conversion to recognize R8_UNORM and R8G8_UNORM alongside existing RGBA8/BGRA8 formats.
- R8 expands to opaque grayscale RGBA; RG8 preserves red/green channels with blue zero and alpha opaque, matching the declared channel data without inventing alpha.
- Added synthetic DDS regression fixtures for both formats, including row-pitch handling and exact decoded pixel checks.
- This remains conventional linear DDS decoding; it does not decode Xenos-native tiled/endian layouts or generate console-ready mip chains.


## Additional packed DXGI color formats — 13 December 2026

- Added inspection and top-mip conversion for DXGI R10G10B10A2_UNORM, B5G6R5_UNORM and B5G5R5A1_UNORM.
- Packed integer channels are expanded with rounded integer scaling into RGBA8; 1-bit and 2-bit alpha values are preserved at their representable endpoints.
- Added exact-pixel synthetic DDS regression fixtures for all three formats and routed them through the batch conversion path.
- Scope remains single-surface linear 2D DX10 DDS. This does not imply support for floating-point formats, BC6H/BC7 decoding, or Xenos-native tiling/endian layouts.


## TT Games scan cancellation propagation — 13 December 2026

- Removed eager per-directory entry-array materialization from TT Games game analysis so cancellation can be observed while entries are enumerated and memory use is not multiplied by large directory listings.
- Propagated the scan cancellation token into nested PS4 PKG and PARAM.SFO inspectors rather than allowing those metadata passes to continue after the user cancels.
- Added an early cancellation check before validating or touching the selected game folder and a regression test for that behavior.

- Added DXGI B8G8R8X8_UNORM and B8G8R8X8_UNORM_SRGB linear DDS inspection and decoding; the unused X channel is normalized to opaque alpha, with synthetic pixel regression fixtures.

- Added linear DXGI R16_UNORM, R16G16_UNORM and R16G16B16A16_UNORM top-mip decoding with normalized 16-to-8-bit channel conversion and synthetic inspector/decoder fixtures.


## Neutral skeletal mesh validation — 13 December 2026

- Added engine-neutral skeletal mesh and skin-weight data records plus bounded validation of joint hierarchy, inverse bind matrices, vertex positions, influence normalization and triangle indices.
- Added regression coverage for valid two-joint skinning and malformed hierarchy/weight/index/transform data.
- Does not claim proprietary PS4 skeleton decoding, animation retargeting or native Xbox 360 skinning output.


## Skeletal mesh and animation validation — 13 December 2026

- Added neutral skeletal mesh and skin-weight validation for joint hierarchies, inverse bind matrices, normalized influences and triangle indices.
- Added neutral skeletal animation clip/track/keyframe validation for timing, joint references and finite transforms.
- Windows .NET 10 WPF Release build passed with 0 warnings/errors; regression suite: 543 passed, 0 failed.
- These are neutral interchange foundations, not proprietary PS4 decoders or native Xbox 360 skinning/animation exporters.


- Added a GLB material/texture extraction service and desktop action. It exports supported glTF PBR material properties to a JSON manifest and copies embedded PNG/JPEG image bufferViews into a staged output folder with signature checks, per-image and aggregate payload limits, source/image SHA-256 records, cancellation and staged publication. GLB material extraction now supports safe local relative PNG/JPEG image files and bounded base64 data URIs in addition to embedded bufferViews; remote URLs and paths escaping the GLB directory are rejected. Added a combined transactional GLB asset package workflow that bundles validated PSMB geometry, material/image extraction and a SHA-256 package inventory. Remote URLs, sampler and KHR_texture_transform metadata are recorded but not applied to UVs; shader generation and Xenos-native packing remain explicitly unsupported.


## GLB geometry import loss disclosure — 17 December 2026

- **A:** clarified the GLB-to-OBJ import report so it explicitly discloses omitted vertex color (`COLOR_0`), tangent (`TANGENT`), secondary and later UV sets (`TEXCOORD_1+`), and custom vertex attributes.
- This is a transparency improvement: the importer still exports only POSITION, optional NORMAL and TEXCOORD_0, triangle indices, and active-scene transforms. It does not silently imply that unsupported vertex streams were preserved.
- No regression suite was run for this documentation/warning-only increment; the previously reported local checkpoint remains 710 passed, 0 failed at the preceding code revision.

- Follow-up: the GLB-to-PSMB SHA-256 audit manifest now carries the same explicit omitted-attribute limitation, so the warning survives beyond the on-screen conversion summary and remains attached to the published output.


## Output-path safety hardening — 17 December 2026

- GLB-to-OBJ export now checks all existing output-path ancestors for reparse points before creating the output directory, then checks the resulting directory again.
- GLB-to-PSMB conversion applies the same pre-creation and post-creation checks and verifies its newly created staging directory before writing intermediate files.
- Xbox 360 vertex-stream package generation now checks the parent path before directory creation and repeats the check afterward.
- These checks reduce the risk of writing through a symbolic-link/reparse-point parent. They do not claim to eliminate all filesystem time-of-check/time-of-use races.
- Regression tests have been deferred as requested; these changes are pending the final test pass.

- Follow-up audit extended the same output-path checks to GLB asset-package staging, OBJ-to-PSMB mesh export, prepared-package manifest creation, and tiled DDS mip-package staging. Compatibility report export now rejects linked output files/ancestors and verifies its output directory before and after creation. Texture conversion already performed equivalent pre- and post-creation checks.


## GLB material bridge into the existing MTL workflow — 17 December 2026

- GLB material extraction now also writes a Wavefront `materials.mtl` file beside the original `materials.json` and extracted images.
- Base-color factors/textures, emissive factors/textures, roughness, metallic values, normal maps, occlusion maps and base-color alpha references are mapped to corresponding MTL properties where an approximation exists.
- Material names are normalized to safe, unique identifiers; extracted texture references are checked to remain local and present before the MTL is published.
- The MTL is written atomically inside the same staging folder as the image extraction. A failed MTL conversion prevents partial GLB material output from being published.
- The desktop extraction summary now provides the MTL path, allowing the result to feed into the existing MTL inspection, shader-feature analysis and material package workflows.
- Original glTF sampler/UV-transform metadata, alpha mode/cutoff, double-sided state and PBR channel semantics remain in `materials.json`; MTL is explicitly an approximation, not a lossless glTF conversion or compiled Xbox 360 shader.
- Regression tests have been deferred as requested and this increment is pending the final test pass.

- GLB-to-MTL export now carries representable KHR_texture_transform scale/offset values into MTL map options, retains the complete transform in the JSON manifest, and warns when rotation or a non-zero UV set cannot be represented by the MTL bridge. Non-default glTF normal scale and occlusion strength are also called out for manual material tuning.

- GLB geometry import now preserves each primitive's material index as a stable `usemtl glb_material_####` label in the OBJ intermediate. The GLB material-to-MTL bridge emits the same index-based `newmtl` names, allowing generated PSMB submesh material labels to match the extracted MTL library for the existing material/shader package workflow. Primitives without an explicit material are counted and reported; out-of-range material indices are rejected.

## GLB triangle topology coverage — 17 December 2026

- **A:** GLB geometry import now accepts glTF triangle lists (mode 4), triangle strips (mode 5) and triangle fans (mode 6). Strips use alternating winding; fans retain the first index as their shared center. Both are normalized into triangle-list faces before OBJ/PSMB export.
- Unsupported point/line topologies remain explicitly rejected. Generated triangle counts are checked against the existing 10-million-triangle ceiling before allocating the normalized index array, and cancellation is checked during expansion.
- The conversion summary reports how many strip and fan primitives were normalized. Regression tests are deferred to the final validation pass.

- GLB-to-MTL sampler handling now emits MTL `-clamp on` when both glTF wrap axes use CLAMP_TO_EDGE. Per-axis or mirrored wrapping and explicit minification/magnification filters remain preserved in the JSON manifest and generate targeted manual-review warnings instead of a generic warning for every textured material.

- GLB material extraction now preserves each material's extension object in `materials.json`. The MTL bridge emits a targeted warning for every material extension it cannot translate, rather than silently dropping extension-driven shading features such as clearcoat, unlit, transmission or sheen.

- GLB material extraction now writes `materials-mtl-report.json` beside `materials.json` and `materials.mtl`. The sidecar records the generated MTL filename, material/texture-reference counts, and the MTL bridge's unsupported-feature warnings; it is included in the enclosing GLB asset package inventory.

- The combined GLB asset-package result and desktop summary now expose direct paths to the generated `materials.mtl` bridge and `materials-mtl-report.json`. The package-info record names both artifacts explicitly, and regression coverage checks that both are present in the published package.

- Hardened the Xbox 360 material asset pipeline's output-parent handling: existing ancestor reparse points are rejected before directory creation, then checked again afterward. This prevents the package writer from traversing a linked output parent before its safety check.

- The Xbox 360 Shader Model 3.0 material generator now approximates scalar PBR metallic/roughness factors with its existing Blinn-Phong constants: metallic blends dielectric F0 toward base color and suppresses diffuse energy; roughness maps to a bounded shininess exponent. The manifest flags this as an approximation and continues to warn that packed ORM/RMA texture channels are not sampled.

- GLB-to-MTL validation now enforces glTF material-factor ranges before generating output: base/emissive color channels, metallic, roughness, alpha cutoff and occlusion strength must be in [0,1], while normal scale must be non-negative. Texture-coordinate set indices are also rejected when negative instead of being treated as a warning-only remap.

- The Xbox 360 Shader Model 3.0 generator now recognizes the GLB bridge's `map_ORM` reference as a packed metallic/roughness data texture. It binds a dedicated sampler and reads glTF roughness from green and metallic from blue, applying per-pixel Blinn-Phong approximations; the map remains explicitly non-PBR and does not implement occlusion from its red channel.

- Raised the shader-package permutation ceiling from 256 to 512 to account for the additional packed metallic/roughness shader feature bit. GLB material extraction now checks its output parent before creating directories and rechecks afterward, matching the other hardened package writers.


## GLB ambient-occlusion strength bridge — 17 December 2026

- The GLB-to-MTL bridge now preserves glTF `occlusionTexture.strength` using the explicitly namespaced `-ps-ao-strength` map option. The MTL parser validates and retains the option, and the Xbox 360 Shader Model 3.0 source generator applies it as a blend between fully unoccluded and the sampled red-channel AO value.
- AO strength is supplied through pixel constant c15; the existing AO UV transform remains at c14 and per-frame renderer constants begin at c16. The generated material binding identifies the Porting Studio extension use for review.
- This is a Porting Studio-specific MTL extension, not a Wavefront standard option. Other MTL consumers may ignore or reject it; the original glTF metadata remains in `materials.json`. Native XDK compilation and Xenos hardware behavior remain unverified.
- Added regression cases for default and non-default AO strength constants, HLSL application and out-of-range rejection. Tests remain deferred pending the requested final validation pass.


## GLB normal-map scale bridge — 17 December 2026

- The GLB-to-MTL bridge now preserves glTF `normalTexture.scale` using the Porting Studio-specific `-ps-normal-scale` map option. The MTL parser validates and retains the non-negative value; shader generation multiplies it with the existing MTL bump scale in the tangent-space normal strength constant.
- The extension is intentionally namespaced and is not a Wavefront standard option. Other MTL consumers may ignore or reject it; the original glTF metadata remains in `materials.json`. Normal-map output still requires validated tangent streams and target-renderer convention checks.
- Added regression cases for preserved normal scale and negative-value rejection. Tests remain deferred pending the requested final validation pass.


## GLB alpha-mode and cutoff bridge — 17 December 2026

- GLB materials using MASK or BLEND now carry their alpha mode through the Porting Studio-specific `-ps-alpha-mode` map option. MASK also carries its per-material `alphaCutoff` through `-ps-alpha-cutoff`.
- The MTL parser validates and retains these namespaced options. Shader generation uses the per-material cutoff for alpha-test materials and preserves BLEND as alpha blending with depth writes disabled, rather than relying solely on a global blend toggle.
- These are Porting Studio extensions, not Wavefront-standard MTL options. Other MTL tools may ignore or reject them. BLEND still requires renderer-side sorting and blend-state integration; XDK compilation and console rendering are not verified.
- Added regression cases for MASK cutoff, BLEND state and depth-write behavior. Tests remain deferred pending final validation.


## GLB alpha metadata without texture dependency — 17 December 2026

- GLB MASK/BLEND mode is now also written as a Porting Studio material-level `ps_alpha_mode` declaration, with MASK cutoff stored alongside it. This preserves alpha behavior even when a material has no base-color image and therefore no generated `map_d` reference.
- The MTL conversion model carries the namespaced mode/cutoff into shader generation. MASK creates an alpha-test permutation using the material's cutoff; BLEND selects blending and disables depth writes even for factor-only materials.
- The existing map-level namespaced alpha options remain accepted for hand-authored compatibility. These declarations are Porting Studio extensions, not Wavefront-standard MTL properties.
- Added regression cases for MASK and BLEND materials without alpha textures. Tests remain deferred pending final validation.


- Material shader feature analysis now counts the Porting Studio material-level alpha declaration as transparency evidence, including factor-only GLB MASK/BLEND materials without `map_d`.

- Added an MTL parser round-trip regression fixture for material-level Porting Studio MASK/BLEND declarations, including a factor-only alpha cutoff.


## GLB double-sided material metadata — 17 December 2026

- GLB `doubleSided` is now retained in the generated MTL through the Porting Studio-specific `ps_double_sided on` declaration, parsed into the engine-neutral material model, and carried into each generated Xbox 360 material binding.
- Material analysis now reports the renderer requirement. The binding flag tells a downstream renderer to disable face culling; review text explicitly notes that back-face normal handling is still renderer-side and is not implemented by the generated HLSL itself.
- Added regression coverage for MTL parsing, shader-package binding metadata, and feature analysis. Full build and regression execution remain deferred.


## GLB unlit extension mapping — 17 December 2026

- The supported glTF `KHR_materials_unlit` extension now maps to MTL `illum 0`, which the existing shader generator already interprets as an unlit material. It is no longer incorrectly reported as wholly untranslated.
- The GLB double-sided warning was corrected: the Porting Studio extension does preserve the flag, while explicitly retaining the renderer requirement to disable culling and handle back-face normals.
- Updated the GLB material extraction regression assertions to check unlit mapping and double-sided metadata.


## GLB emissive-strength mapping — 17 December 2026

- The glTF `KHR_materials_emissive_strength` extension is now applied to `emissiveFactor` before writing the MTL `Ke` value. The existing material shader path therefore receives the combined emissive intensity rather than losing the extension's strength multiplier.
- The exporter validates the extension object, non-negative finite strength, and finite multiplied channels. Values beyond the shader generator's supported emissive color range are explicitly warned as clamped.
- Added coverage to the existing embedded-texture GLB fixture for an emissive factor multiplied by strength 2.0.

- Added an end-to-end regression that reads the extracted GLB MTL and verifies the unlit shader path, MASK cutoff, and double-sided renderer metadata survive into the generated material package.


## Material translation planner alignment — 17 December 2026

- The per-material translation planner now honors preserved GLB MASK/BLEND metadata rather than classifying every factor-only material as opaque or every alpha map as an unknown alpha policy.
- Planner output explicitly carries double-sided state and flags renderer-side culling/back-face requirements. MTL illumination model 0 is recognized as unlit instead of being reported as an unresolved legacy lighting model.
- Updated GLB extraction manifest limitations to distinguish metadata preservation and the companion MTL bridge from actual shader compilation/resource packing.
- Added regression coverage for GLB MASK planning, double-sided metadata and unlit planning. Full build and regression execution remain deferred.

- Added an end-to-end regression that feeds the GLB-extracted MTL material descriptions into the translation planner and checks that unlit, MASK and double-sided semantics remain visible in the final plan.

- Refined translation planning for unlit materials: preserved PBR roughness/metallic data is now reported as source metadata that does not affect unlit shading, rather than incorrectly recommending a legacy-lighting approximation.

- Alpha-mode metadata in translation planning is now normalized for casing and surrounding whitespace, with regression coverage for non-canonical but valid values.


## Material translation input validation — 17 December 2026

- Added a validation boundary to the public material translation planner so directly supplied material descriptions cannot serialize NaN/infinite color or scalar data, out-of-range opacity/roughness/metallic/alpha cutoff values, negative shininess, invalid sharpness, malformed color vectors or empty unsupported-property entries.
- Added regression cases for invalid alpha cutoff, non-finite diffuse color and out-of-range opacity. These checks happen before a plan is written.
- Parser-originated material data remains compatible with its existing clamping and validation rules. Full build and regression execution remain deferred.

- Corrected estimated shader sampler/stage counts so lighting-only maps are excluded for unlit materials, while active packed-PBR, ambient-occlusion, emissive and opacity maps are represented for lit materials. Added regression fixtures for both paths.

- Tightened the sampler estimate to count only actual supported texture bindings (a constant base color is not a texture sampler); the stage estimate remains a separate shader-work estimate. Updated expected counts accordingly.

- Fixed whitespace-only alpha-mode metadata handling so it is treated as absent consistently and does not suppress the required manual-review warning for an opacity map. Added a regression case.

- Hardened the translation planner's texture-reference boundary to reject rooted paths, traversal segments, backslash/drive-qualified paths, empty path segments and embedded NUL characters before writing plan JSON. Added a traversal-path regression.

- Refined stage estimates so MASK/BLEND render state does not inflate the estimated texture-stage count when no opacity texture is sampled. The path validator now follows the same safe-segment rules as the shader package writer while still allowing harmless repeated separators. Added MASK/BLEND no-opacity-texture regression coverage.

- Aligned material feature analysis with actual unlit shader behavior: unlit materials are recognized explicitly, while ambient, specular, normal-map and PBR inputs are described as preserved-but-ignored instead of being presented as active lighting work. Added a regression covering all four categories together.

- Added bounded input validation to material feature analysis: missing collections, null/empty texture references, null material entries, empty unsupported-property entries and excessive per-material/aggregate texture inventories now fail with explicit validation errors rather than null-reference failures or unbounded analysis. Added malformed-input regression cases.


## Typeless BC4/BC5 decode safety — 17 December 2026

- The BC4/BC5 preview decoder now rejects DXGI typeless variants instead of silently treating them as UNORM. A concrete UNORM or SNORM view interpretation is required before pixel decoding.
- Added regression cases for both BC4_TYPELESS and BC5_TYPELESS. Existing UNORM and SNORM decoding paths are unchanged.

## PS4 package integrity and cancellable game analysis — 17 December 2026

- PS4 PKG header inspection now keeps one read-only file handle open across the fixed header and complete entry-table reads, preventing a writable source handle from changing the inspected revision between reads.
- PKG entry-table validation now detects overlapping payload ranges in addition to ranges outside the file or overlapping package metadata. Invalid ranges block full entry enumeration and plaintext metadata extraction.
- Plaintext PKG metadata extraction reacquires a read-only source handle and revalidates the header and complete entry table before copying payloads. Duplicate allowlisted output paths are rejected, and staged output is discarded on failure.
- TT Games DAT/HDR inspection now uses bounded read-only file handles for the source DAT and HDR companion, avoiding unbounded ReadAllBytes behavior if an HDR grows after an earlier size check.
- Added cancellation checks to bounded CC4 record validation and propagated the game-analysis token into DAT inspection.
- Main-window game-folder analysis now has a Cancel Analysis control covering directory scanning and TT Games DAT/PKG/SFO analysis. The analysis root is captured at start to prevent a folder selection change from redirecting an active scan.
- The application now exports a separate detailed TT Games JSON report alongside the general asset inventory report.
- Regression coverage includes overlapping PKG payload rejection, duplicate PKG metadata destination rejection, and pre-cancelled DAT inspection.
- Windows .NET 10 verification at commit e00ac32: WPF Release build succeeded; main regression suite 778 passed / 0 failed; semantic validation 17 passed / 0 failed; shader generation 33 passed / 0 failed; Xenos DDS tiler 71 passed / 0 failed; source-asset cancellation 7 passed / 0 failed; Xbox 360 vertex-stream 13 passed / 0 failed.

## CC4 metadata overlap memory optimization — 17 December 2026

- Replaced the additional hash-set used to count exact CC4 payload aliases with adjacent-range comparison after sorting. Exact aliases remain distinguished from partial overlaps, while the large-table validation avoids a second high-overhead collection.
- Added cancellation checks immediately before and after range sorting and at bounded intervals during the overlap pass.
- Windows .NET 10 CI at commit 8488f84 passed: WPF Release build; main regression 778/0; semantic validation 17/0; shader generation 33/0; Xenos DDS tiler 71/0; source-asset cancellation 7/0; Xbox 360 vertex-stream 13/0.

## PARAM.SFO source-read integrity — 17 December 2026

- Replaced the separate FileInfo size check and File.ReadAllBytes call with a bounded, read-only FileStream handle.
- The parser now allocates only after checking the opened handle's actual length and reads exactly that many bytes from the same locked source revision.
- Cancellation is checked before and after the bounded read; existing per-entry cancellation and all SFO parsing limits remain in place.
- Windows .NET 10 CI at commit 4d13bcd passed: WPF Release build; main regression 778/0; semantic validation 17/0; shader generation 33/0; Xenos DDS tiler 71/0; source-asset cancellation 7/0; Xbox 360 vertex-stream 13/0.

- PS4 game-folder analysis now correlates each package with a unique adjacent PARAM.SFO by matching CONTENT_ID first, and only falls back to a sole adjacent SFO. Ambiguous multi-package/multi-SFO folders are reported instead of producing misleading cross-pair mismatch warnings.
- Added an auditable Xenos 2D mip-chain package builder that connects the existing explicit tiled-surface converter to a transactional output package. It accepts caller-supplied per-mip ranges, dimensions, pitches, block sizes and endian modes; writes concatenated linear block data plus a SHA-256 manifest; enforces source/output bounds and overwrite protection; and documents that it does not infer title-specific layouts or produce native XPR/XG resources. Added focused regression fixtures for two-level output, manifest hash/length consistency, overwrite rejection and pre-cancellation (not yet executed on Windows).
- Added a verifier for Xenos linear mip packages. It checks manifest schema and digest declarations, contiguous output layout, explicit per-level dimensions/pitch/block/endian metadata, source-range bounds/non-overlap, output length and streamed SHA-256 integrity. Added regressions for intact package verification and tampered payload rejection; tests await Windows execution.

- The Xenos linear mip-package verifier can now optionally verify the original source file against the recorded source byte count and SHA-256, in addition to validating the generated output. It also rejects missing/unsafe source basenames, missing timestamps, unsupported conversion declarations and malformed limitation metadata. Added focused tests for matching and modified source files; these tests have not yet been run on Windows.

- Added a desktop **Build Explicit Xenos Mips** workflow. A bounded JSON plan reader validates caller-supplied 2D mip ranges, block dimensions, pitch and endian metadata; the UI builds the intermediate linear package and verifies both source and output hashes. Added focused plan-reader tests for valid layouts, overlapping-range rejection and rejection of numeric endian enum values. The reader rejects unknown JSON properties and requires named endian modes. The window also prevents accidental closure during an active build/verification operation. Focused tests now also reject unknown top-level JSON fields and malformed JSON. These additions are not yet Windows-build-verified.

- Hardened the explicit Xenos mip-package window so malformed JSON and security/path exceptions are reported in the UI instead of escaping the asynchronous click handler. Updated GitHub Actions so development-branch pushes still build the WPF app, while the full regression suites are deferred to main, pull requests, or an explicit manual workflow dispatch. This keeps the large test run out of the way during active implementation.

- Fixed the Xenos mip layout reader's JSON contract after Windows CI exposed a casing mismatch: the documented camel-case properties (for example, `schemaVersion`) are now mapped explicitly while case sensitivity and unknown-field rejection remain enabled. The focused plan test serializer now emits the documented camel-case schema. The earlier WPF build passed; the prior regression run stopped on this JSON mapping defect, which is corrected in this commit but not yet rerun.
