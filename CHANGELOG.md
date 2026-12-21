## Streamed DDS output, safer package paths and Asset Browser package action — 13 December 2026

- **F:** `Xbox360DdsWriter.WriteNew` now validates the full mip plan once, writes the DDS header and compressed mip payloads directly to a same-directory temporary file, flushes, then moves into place without overwrite. This avoids allocating a second aggregate output buffer in addition to untiled mip payloads.
- **E/F:** Xenos-to-DDS export preflights output directory, reparse-point ancestors and existing destination before running untile work, then rechecks at the final writer boundary.
- **F:** Prepared package path identity now follows the host filesystem's case rules. On case-sensitive filesystems, case-distinct source roots and package paths are no longer collapsed by case-insensitive comparisons.
- **H:** The main Asset Browser now supports extended row selection and a **Prepare OBJ Package** action. It packages selected OBJ models with referenced dependencies into a separate output folder and exposes cancellation through the UI.
- **G:** Regression run [#1316](https://github.com/00abdohesham00/application/actions/runs/49036206667) verified commit `827a922d`: both Windows .NET 10 Release builds succeeded with **0 warnings / 0 errors**; **413 passed / 0 failed**.
- Scope boundary: package preparation still creates an asset folder, not an Xbox 360 XPR/XEX or executable. Xenos 2D export still requires caller-supplied verified mip metadata.

## Xenos 2D mip export and standard DDS output — 13 December 2026

- **E:** Added `Xbox360TextureExportService.Export2DToDds`, connecting caller-described 2D Xenos mip slices to the existing untile and endian-transform path. Pixel dimensions, per-mip block dimensions and bytes-per-block are checked against the selected format before export.
- **F:** Added `Xbox360DdsWriter` for standard linear DDS output: legacy DXT1/DXT3/DXT5 headers for BC1/BC2/BC3 and DX10 BC4/BC5 headers. Each mip's exact compressed payload size and full mip-count bounds are validated.
- **F:** DDS writes are capped at 256 MiB of payload, cancellation-aware, staged through a same-directory temporary file, no-overwrite and blocked when the output directory traverses a reparse point.
- **G:** Added regression coverage for DDS header fields, DX10 metadata, odd-size block rounding, malformed mip payloads, invalid mip counts, cancellation, overwrite refusal and an end-to-end Xenos untile → DDS → raster read-back.
- Windows .NET 10 CI run [#1302](https://github.com/00abdohesham00/application/actions/runs/49034863780) verified commit `bdb40698`: both Release builds succeeded with **0 warnings / 0 errors** and **412 passed / 0 failed**.
- Scope boundary: this emits a conventional linear DDS interchange file from independently described 2D mip data. It does not parse proprietary texture containers, infer packed mip tails, generate XPR/XEX output or certify target hardware compatibility.

## Bounded OBJ topology analysis and repair — 13 December 2026

- **A:** `MeshQualityAnalyzer` now caps topology edge processing at 4,000,000 edges, preventing unusually large face sets from expanding the edge dictionary without bound. Cancellation is also checked while reducing the edge map.
- **A:** `MeshRepairOptimizationService` now rejects repair topology graphs above 500,000 triangles before allocating the edge-classification and adjacency graphs.
- These are defensive workload limits, not geometry-format limits; ordinary meshes remain unaffected. The existing regression suite and Windows .NET 10 CI are being rerun against the updated branch head.

## Bounded Xenos mip source planning and mesh-analysis optimization — 13 December 2026

- **A:** Duplicate-face detection in `MeshTopologyAnalyzer` now uses value-tuple keys instead of allocating a formatted string for every triangle. Orientation-independent duplicate detection is preserved.
- **E:** `Xbox360TextureUntiler` now exposes `GetRequiredSourceBytes2D` and `GetRequiredSourceBytes3D` for minimum addressed payload extents using caller-supplied layout metadata. The untile paths reuse these calculations.
- **E/G:** Added a 32-million-block per-mip address-validation ceiling and a 64-million-block aggregate mip-set ceiling, checked before expensive address walks or output allocation. The 256 MiB per-mip output cap is also checked before scanning.
- **E:** Typed 2D texture, 3D texture and geometry estimates are validated before unified-memory aggregation, preventing negative or internally inconsistent caller-created records from cancelling each other out.
- Regression coverage now includes exact-size and one-byte-short payloads, per-mip and aggregate work limits, and invalid typed estimate records.
- Windows .NET 10 CI run [#1280](https://github.com/00abdohesham00/application/actions/runs/49032797347) verified commit `608c5e3`: both Release builds succeeded with **0 warnings / 0 errors** and **401 passed / 0 failed**.

## Machine-readable prepared-package validation report — 12 December 2026

- **F:** Added `PreparedPackageSemanticValidationReportExporter`, which writes a versioned `portingstudio-semantic-validation.json` report containing validation status, checked-object counts and findings without embedding absolute filesystem paths.
- **F/H:** Both standalone manifest creation and dependency-closed package creation now write the semantic report before creating the SHA-256 inventory, so the report itself is included in package integrity verification.
- The exporter writes through a temporary file, checks cancellation, refuses to overwrite an existing report and checks the package path for reparse points.
- **G:** Added four regression checks for report schema/counts, path privacy, overwrite refusal and pre-write cancellation.
- Windows .NET 10 CI run [#1268](https://github.com/00abdohesham00/application/actions/runs/49031634781) verified both Release builds with **0 warnings / 0 errors** and **389 passed / 0 failed**, including all four new report-export checks.

## Prepared-package semantic dependency validation — 12 December 2026

- **F:** Added `PreparedPackageSemanticValidator` to inspect every packaged OBJ/MTL dependency chain: `mtllib`, `usemtl`, material declarations and MTL texture-map references.
- **F:** Added missing-library/texture and undefined-material findings, package-root traversal protection, reparse-point rejection, quoted path and map-option handling, bounded file/line/entry processing and cancellation.
- **H:** Integrated semantic validation into both the dependency-closed package workflow and standalone package-manifest workflow; the UI displays its counts/findings alongside SHA-256 integrity verification.
- **G:** Added six regression checks for valid quoted dependencies, missing textures, undefined materials, MTL/OBJ path traversal and cancellation.
- **Verification:** Windows .NET 10 CI run #1217 on `3921da71`: both Release builds succeeded with **0 warnings / 0 errors**; **334 passed / 0 failed**.
- This verifies dependency references only; it does not decode every texture, compile shaders, create XEX files or prove console compatibility.

## Xenos 3D addressing, PS4 SCE validation and CI cleanup — 12 December 2026

- **E:** Added explicit Xenos 3D address-period reporting: 1-byte elements use 64x32x8 blocks; 2-byte and larger elements use 32x32x8 blocks. Added full-period bijection checks and complete 1-byte and BC1 volume untile round trips.
- **E:** Added final cancellation checks to 2D/3D untile operations and improved truncated-input diagnostics.
- **D:** Extended ELF entry-point containment validation to PS4 `ET_SCE_EXEC` and `ET_SCE_DYNEXEC` types; added valid and invalid fixtures.
- **E:** Corrected Xbox DDS diagnostics and README wording. Microsoft's `XBOX` DDS extension is a platform-specific container whose tile mode must not be presumed to be Xbox 360 Xenos tiling; conversion remains explicitly unsupported without a matching platform/XDK/GDK decoder.
- **G:** Changed CI triggers so codex branch commits are tested by the pull-request event instead of duplicate push and pull-request workflows. Main pushes and manual dispatch remain available.
- **Verification:** Windows .NET 10 CI run #1196 on `3fa8c28e`: both projects built with **0 warnings / 0 errors**; **328 passed / 0 failed**.

## Xbox 360 Xenos untile expansion — 12 December 2026

- Added a reusable Xenos 2D block untile primitive based on the documented `Tiled2D` address decomposition, including the distinction between 32-block storage alignment and element-size-dependent address periods.
- Added a separate Xenos 3D volume untile primitive based on `Tiled3D`; volumes are handled with the 32x16x4 macro-tile mapping rather than by stacking 2D slices.
- Added explicit None, 8-in-16, 8-in-32 and 16-in-32 endian transforms. 2D/3D untile can normalize endian order in the same copy pass.
- Added allocation/input bounds, invalid-layout checks, cancellation support and regression vectors for 2D/3D address mapping, bijection, BC1/BC3 block ordering, endian transforms, truncation and cancellation.
- Added BSD attribution for the independently written address-formula adaptations in `THIRD-PARTY-NOTICES.md`.
- Windows .NET 10 CI run #1183 on `5eabe301`: both projects built with **0 warnings / 0 errors**; **320 passed / 0 failed**.
- This is a low-level conversion foundation only. Automatic Xbox DDS ingestion, packed mip tails, arrays/cubemaps, resource extraction and hardware/runtime validation remain outstanding.

# Changelog — Advanced development increment

## Verified texture-planning follow-up — 12 December 2026

- **B/E:** DDS BC1/BC2/BC3/BC5 alternative estimates use the mip count declared by the source DDS. TGA inspection now also supplies BC5 planning estimates, completing the BC5 estimate field across DDS, TGA, raster and PPM paths.
- **B/G:** HTML and JSON compatibility exports include project-wide BC1/BC2/BC3/BC5 planning totals; regressions cover the export fields and compressed texture estimates.
- Windows .NET 10 CI run #1125 on commit `78810f4`: both WPF and regression projects built with **0 warnings / 0 errors**; **299 passed / 0 failed**.
- Estimates are logical block-compressed payload comparisons only; they do not implement or validate Xbox 360 Xenos texture tiling/swizzling.

## Latest continuation — 12 December 2026

- OBJ preview loading now ear-clips supported concave faces through the shared conservative triangulator; unsafe polygons are skipped with a line-specific warning rather than rendered as a misleading fan.
- ELF section-name string tables are checked for the required leading NUL and in-table NUL termination of referenced names. A malformed unterminated-name fixture was added.
- Compatibility analysis now forwards cancellation into OBJ inspection, mesh-quality analysis and topology analysis, allowing large per-model passes to stop promptly.
- Compatibility asset details and project summaries now include BC2/DXT3 estimates alongside BC1, BC3 and BC5, with aggregate logical mip-chain totals exposed in the report model and workspace.
- The integrated dependency-closed package workflow now supports cancellation during model preparation, staging/commit, manifest creation, manifest verification and final read-only output revalidation. A failed or cancelled output commit rolls back files written by that phase and removes newly created empty output directories where safe. Cancellation during final revalidation preserves the completed package and manifest while reporting incomplete revalidation.
- Windows .NET 10 CI for the code revision before this documentation update: both WPF and regression projects built with 0 warnings/errors; 294 regression checks passed, 0 failed.


## F — report export hardening

- JSON/HTML report exports now reject existing reparse-point paths and recheck the destination directory before publication.
- Export content is written through an exclusively created same-directory temporary file, flushed to disk, then atomically moved into place while preserving the exporter's intentional overwrite behavior for existing regular report files.

## Scanner diagnostic and ordering limits

- Capped accumulated directory-scan diagnostics at 10,000 entries, retaining a final summary when further warnings are omitted.
- Added an ordinal tie-breaker after case-insensitive path sorting so case-distinct asset paths have deterministic ordering.

## Directory scan safety and cross-platform paths

- Bounded recursive project inventory to 250,000 discovered directories and 1,000,000 collected files, with explicit warnings when a safety ceiling truncates the scan.
- Directory de-duplication now follows the host filesystem's case semantics: case-insensitive on Windows and case-sensitive on Unix-like systems.
- Added regression coverage for pre-cancelled scans and distinct `Folder` / `folder` paths on case-sensitive systems.

## MTL source and output hardening

- MTL conversion now parses through one size-checked, read-shared stream, preventing concurrent writers/deleters from changing the source during parsing.
- Material manifest temporary files are created exclusively, written as UTF-8 without a BOM, flushed to disk, and published with a non-overwriting move.

## Mesh repair, material conversion and package preparation

- Added `MeshRepairOptimizationService` with non-destructive OBJ output, Euclidean position welding, unused-position removal, degenerate triangle removal, polygon fan triangulation, local manifold face-winding propagation, positive/negative OBJ index resolution at face declaration, and before/after counts.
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


## Mesh winding diagnostics follow-up

- Extended OBJ mesh repair winding propagation to detect contradictory orientation constraints in already-visited manifold adjacency.
- Added a user-facing warning when a connected region cannot satisfy all local winding constraints; each conflicting adjacency is counted once.
- Added a regression assertion for a repairable two-triangle manifold region to guard against false contradiction warnings.
- Regression execution remains pending on Windows/.NET 10.


## Texture conversion expansion — 11 December 2026

- Extended the batch texture converter from PPM-only input to PPM, PNG, JPEG, BMP and TIFF input using WPF raster decoders.
- Added file-size, dimension and pixel-count limits before raster conversion, with explicit decode errors and RGB24 normalization.
- Kept DDS and TGA explicitly unsupported until dedicated decoders are implemented; no console-native texture encoding is claimed.
- Added regression assertions for PNG-as-input conversion and the DDS unsupported boundary. Windows build and regression execution are still pending.


## Material conversion follow-up — 11 December 2026

- Preserve Wavefront MTL `Ni` optical density in the engine-neutral material JSON manifest as `OpticalDensity`.
- Invalid or missing `Ni` values now produce an explicit conversion warning instead of being silently discarded.
- Added a regression assertion for a fixture using `Ni 1.45`. This remains an intermediate material description, not Xbox 360 shader bytecode.


## A–C follow-up — 11 December 2026

- A: Ear clipping now uses scale-aware geometric tolerances and rejects projected self-intersections/zero-length polygon edges before clipping. Regression coverage includes concave and crossed polygons; test fixture line endings were corrected.
- B: Added bounded uncompressed TGA decoding for 8-bit grayscale and 24/32-bit true-color images, including top/bottom and left/right origin handling and descriptor-aware alpha. RLE and color-mapped TGA remain unsupported.
- C: Added range validation for `Ni` and `illum`, plus explicit clamp warnings for out-of-range `d` and `Tr` values. Regression coverage verifies the resulting JSON values and omitted invalid properties.
- B: Added grayscale TGA decoding coverage and a test confirming compressed/RLE TGA is rejected with a clear diagnostic. Regression source now contains 97 assertions; execution remains pending.

- Texture conversion now normalizes raster inputs to BGRA32 so transparent PNG/TIFF content is not discarded during decode; added a transparent-PNG round-trip regression assertion.
- MTL conversion now reports malformed Ka/Kd/Ks/Ke vectors, negative/invalid Ns shininess, and invalid d/Tr opacity values rather than silently replacing malformed values with defaults.
- Added regression coverage for malformed MTL properties.
- The regression runner contains 90 `Check(...)` assertion calls. This is a source count only; the suite has not been executed here.


## A–C follow-up — 11 December 2026

- A: Added projected 2D ear-clipping triangulation for planar concave OBJ polygons, preserving the original face-corner tokens (including UV/normal indices). Degenerate, self-intersecting or non-planar cases fall back to the previous fan strategy with a targeted warning.
- Added a concave five-corner OBJ regression fixture.
- C: Tightened MTL color-vector parsing so malformed numeric components are rejected and warned about rather than silently converted to zero. Also corrected the scalar parser implementation.
- Regression source now contains **91 `Check(...)` assertion calls**; execution remains pending.


## A–D continuation — 11 December 2026

- A: Self-intersecting OBJ polygons are skipped and preserved as comments rather than emitted as fan-triangulated geometry. Added regression coverage for preserving UV/normal face-corner references through concave ear clipping.
- B: Added strict TGA descriptor checks for interleaving and alpha-bit metadata; compatibility reports now inspect supported uncompressed TGA header and payload bounds.
- D: Added PS4-oriented inventory classification for PKG, PSARC, PFS and SDAT containers and bounded PARAM.SFO structural validation with selected metadata extraction (TITLE, TITLE_ID, CATEGORY and version fields). No proprietary container extraction or decryption is claimed.
- Regression source contains 105 assertion calls; this is not an execution result.

- C: Added engine-neutral MTL preservation for common PBR `Pr` roughness, `Pm` metallic and `map_Pr`/`map_Pm` texture references, including range validation and clamping diagnostics.
- Regression source now contains 107 assertion calls; this is not an execution result.

- A: Added conservative rejection of degenerate OBJ polygons (zero-length edges and degenerate final ear) alongside self-intersection rejection; invalid faces are preserved as comments rather than active triangles.
- Regression source now contains 108 assertion calls; this is not an execution result.

- C: Aligned compatibility-report MTL property recognition with the PBR exporter for `Pr`, `Pm`, `map_Pr`, `map_Pm` and related supported map commands; added a regression check against false unverified-property warnings.
- Regression source now contains 109 assertion calls; this is not an execution result.

- D: Added a malformed PARAM.SFO offset regression to cover out-of-file key/data table boundaries.
- Regression source now contains 110 assertion calls; this is not an execution result.

- D: Standardized scanned asset relative paths to forward slashes for consistent cross-platform report output and deterministic path-based validation.

- B: Added regression coverage for 24-bit TGA bottom-right-origin orientation and pixel ordering.
- Regression source now contains 111 assertion calls; this is not an execution result.

- Verification: Windows .NET 10 CI passed both Release builds with 0 warnings/errors and ran 107 regression checks successfully (0 failures).

- A: Added a reversed concave OBJ winding regression to ensure ear clipping preserves input orientation in both directions.
- Regression source now contains 112 assertion calls.

- D: Added PARAM.SFO regression coverage for data-length values larger than the allocated data block.
- Regression source now contains 113 assertion calls.

- D: Added PARAM.SFO format-tag validation, exact 32-bit integer-length checks, strict UTF-8 decoding, and regressions for unsupported formats and malformed integer fields.
- Regression source now contains 115 assertion calls.

- C: Added project-root containment for MTL texture dependency resolution and regression coverage for parent-directory traversal and absolute external paths.


## ELF entry-point validation

- Standard ELF ET_EXEC and ET_DYN files with a non-zero entry point are now checked to ensure the address lies inside an executable PT_LOAD segment.
- Added positive and negative synthetic regression fixtures for a valid executable mapping and an entry point outside all executable load ranges.
- The regression source contains 240 `Check(...)` call sites; this is a source inventory, not an executed pass count. Windows/.NET 10 build and regression execution remain deferred until the implementation pass is complete.


## MTL fixture and Xbox 360 index planning follow-up

- Corrected the malformed MTL regression fixture escaping after Windows CI identified compile errors in the test source.
- Added a resource-planner helper that recommends 16-bit indices through vertex index 65,535 and 32-bit indices above that boundary, with range validation.
- Added three regression assertions for the index-width boundary and invalid references.
- ELF compatibility output now includes the parsed entry-point address and executable PT_LOAD mapping status.
- Static regression source inventory: 243 `Check(...)` call sites. This is not an executed test count.


## Mesh repair concave polygon safety

- Replaced unconditional fan triangulation in `MeshRepairOptimizationService` with the shared conservative ear-clipping routine used by OBJ preparation.
- Unsafe/non-planar or degenerate polygons are not silently fan-triangulated; their source declarations are retained as comments for review.
- Added a concave polygon regression that checks four output triangles and no degenerate triangles.
- Fixed two regression runner compilation issues exposed by CI: nullable boolean comparison and duplicate multi-frame TIFF fixture declarations.
- Static regression source inventory: 243 `Check(...)` calls; execution still pending.


## Mesh-quality and material workflow follow-up — 11 December 2026

- **A:** Mesh quality analysis now uses the same conservative ear-clipping routine as OBJ preparation, so concave polygons are measured using their actual triangulation rather than a triangle fan.
- **A:** Structurally valid three-corner faces remain counted as faces even when their area is zero; degenerate-triangle diagnostics are kept separate from malformed/untriangulatable face records.
- **A/G:** Added a concave polygon fixture with collinear corners. The regression suite currently contains 248 `Check(...)` call sites (source inventory, not a pass count).
- **H/C:** Fixed the material-export UI to resolve MTL texture references against the scanned project root, allowing legitimate sibling-folder dependencies such as `../Textures/albedo.png` while retaining root-containment checks.
- Windows CI previously reached 242 passing checks and one failing large-OBJ expectation; the face-classification correction is in the latest branch revision and awaits a fresh CI result.

## Geometry precision and material dependency regression — 11 December 2026

- **A:** Mesh triangle area checks now use double-precision intermediate arithmetic after promoting finite OBJ coordinates, preventing large-coordinate cross-product overflow.
- **A/G:** Added a large-coordinate triangle fixture and corrected its newline escaping after CI exposed the malformed fixture.
- **C/G:** Added an integration regression proving that MTL texture references in sibling folders resolve against the selected project root and point to the actual texture file.
- Windows .NET 10 CI: **245 passed, 0 failed**; both application and regression runner builds succeeded.

## BC5 planning and package-integrity verification — 11 December 2026

- **B/E:** Xbox 360 logical texture planning now includes BC5 two-channel block-compressed payload estimates (4×4 blocks, 16 bytes per block). This is payload planning only; it does not implement Xenos tiling or untile.
- **E/G:** Texture-set planning now validates allocation alignment before iterating requests, including empty input collections.
- **D/G:** Added regression fixtures confirming Xbox-specific DDS extension metadata is detected and refused by the linear texture decoder when Xenos tile handling is unavailable, including truncated extension metadata.
- **G:** Package verification regression coverage now includes path traversal rejection, case-insensitive duplicate manifest paths, inconsistent aggregate byte totals, changed payloads, unexpected files, and missing files.
- Latest Windows .NET 10 CI for commit 25bddce: **254 passed, 0 failed**. WPF application build, regression runner build, and regression execution all succeeded.
- These checks do not establish real PS4 decryption, Xenos untile correctness, Xbox 360 shader compilation, or XEX generation.


## Mesh output safety and compressed DDS planning — 11 December 2026

- **A/G:** Mesh repair now stages the generated OBJ beside the destination and commits it using a no-overwrite rename. This avoids writing a partial final OBJ and protects an existing destination from a concurrent creation race. Regression coverage confirms an existing destination remains unchanged.
- **B/E:** Compatibility analysis now exposes BC5 alternative mip-chain payload estimates for inspected DDS textures, alongside existing BC1 and BC3 alternatives.
- **H/E:** The compatibility window displays BC1, BC3 and BC5 DDS-only memory scenarios separately from the RGBA scenario to avoid double-counting the same DDS assets.
- Windows .NET 10 CI for commit 0643ac0: **255 passed, 0 failed**. WPF application build, regression runner build and regression execution all succeeded.
- These are logical payload planning estimates only; they do not implement Xenos tiling/untile or prove Xbox 360 GPU compatibility.


## Prepared package verification hardening — 12 December 2026

- Enforced the manifest creator's 1,000,000-file cap during verification, including the actual package-directory scan.
- Rejected incomplete manifest descriptive metadata.
- Rejected colon and NUL characters in relative inventory paths to prevent alternate-data-stream and invalid-path interpretations across supported platforms.
- Added regression coverage for NTFS alternate-data-stream path syntax. Latest source inventory: 262 assertion call sites; execution is pending.


## Portable package paths and manifest consistency — 12 December 2026

- Apply shared portable-path validation during both manifest creation and verification, including Windows reserved names and invalid filename characters.
- Validate that extension metadata agrees with each inventory path and that required descriptive metadata is present.
- Use opened file streams for size/hash consistency checks.
- Added regression cases for non-portable paths, mismatched extensions and missing metadata. Current static assertion-call inventory: 265; execution pending.


## Mesh-repair input safety — 12 December 2026

- Bound OBJ mesh-repair input to 256 MB, 5,000,000 lines and 1,000,000 characters per line.
- Keep a read-shared source stream open during the bounded read and honor cancellation between lines.
- Added regression coverage for rejecting an oversized source line.
- Windows .NET 10 CI verification is pending for this newest change.


## OBJ read consistency — 12 December 2026

- OBJ preparation now validates file size and parses through one read-shared stream instead of checking FileInfo and reopening the path for File.ReadLines.
- Kept existing byte, line-count and line-length limits and cancellation checks.
- Applied the same bounded read approach to mesh repair and added an oversized-line regression.


## Topology-analysis bounds and cancellation — 12 December 2026

- Added a 256 MiB OBJ size cap checked against the same read-shared stream used for topology parsing.
- Added optional CancellationToken support and cancellation checks during input reading.
- Added regression cases for pre-cancelled analysis and oversized sparse OBJ input.


## Compatibility-inspection input bounds — 12 December 2026

- Replaced unbounded OBJ material-reference and MTL inspection reads with a shared bounded reader.
- OBJ material-reference scan: 256 MiB / 5,000,000 lines maximum. MTL inspection: 32 MiB / 500,000 lines maximum. Both cap line length at 1,000,000 characters and check cancellation.
- Validation and parsing now use the same read-shared stream.


## Geometry-reader stream and size hardening — 12 December 2026

- **A:** OBJ preview loading and structural inspection now validate and parse through one read-shared stream, retaining their existing 256 MiB limits and line bounds.
- **A/G:** Mesh quality analysis now enforces a 256 MiB source limit and uses the same stream for size validation and parsing.
- Added a sparse-file regression proving that mesh quality rejects an OBJ above its input cap without allocating or reading the file contents.
- The preceding compatibility-diagnostic fix passed Windows .NET 10 CI: **266 passed, 0 failed** on commit 0ebcbc2. This new geometry-reader batch is awaiting its own CI result.


## Texture and metadata stream consistency — 12 December 2026

- **B/C/D:** Texture conversion now checks raster, DDS and TGA lengths on the same read-shared streams used to decode the inputs. DDS/TGA payloads are read exactly from those validated handles.
- **C:** OBJ material loading now applies its existing 16 MiB, 500,000-line and 65,536-character limits while parsing one read-shared stream.
- **A/C:** OBJ preparation now validates an MTL's 32 MiB limit before staging it, copies and parses the same opened source handle, and caps the material-inspection pass at 500,000 lines.
- **D:** Compatibility manifest and shader inspection now parse bounded content from the same stream used for size validation; DDS/TGA structural inspection also uses stream length rather than a separate FileInfo snapshot.
- The preceding reader-hardening batch passed Windows .NET 10 CI on `8a649219390e818cda22ba57b3bd2b6d2c2013b1`: **267 passed, 0 failed**. The new metadata/texture batch is awaiting CI.


## Material-library and manifest edge cases — 12 December 2026

- **C:** OBJ material-library enumeration now has a 256-library ceiling and uses the operating system's path-comparison rules, avoiding unbounded empty-library scans and incorrect case folding on case-sensitive filesystems.
- **D/G:** Game-manifest parsing retains UTF-8 BOM compatibility while still validating and reading from the same 2 MiB-bounded stream. Added a BOM-specific regression fixture.
- The preceding texture/metadata stream batch passed Windows .NET 10 CI on `f0776a8b60c275333a229bbd0c8d62255a2345d9`: **267 passed, 0 failed**. This edge-case batch is awaiting CI.


## Verified bounded-reader expansion — 12 December 2026

- **A–D:** Hardened OBJ preview/inspection/quality/topology readers, OBJ/MTL material loading and preparation, raster/DDS/TGA decoding, PS4 compatibility manifest/shader inspection, and DDS/TGA structural inspection with explicit bounds and same-handle reads.
- Added BOM compatibility and sparse-file input-limit regressions; compatibility analyzer now reports oversized asset inputs as diagnostics rather than terminating a report.
- Windows .NET 10 CI run #944 on commit `b978c76`: **268 passed, 0 failed**; WPF and regression builds both succeeded with 0 warnings and 0 errors.
- Progress estimates: A 93%, B 89%, C 92%, D 93%, E 60%, F 31%, G 86%, H 85%; overall application development 81%. Full PS4 decryption, Xenos texture untile, Xbox 360 shader compilation, XEX generation and hardware validation remain unimplemented.


## Cancellation-aware geometry readers — 12 December 2026

- **A/G:** OBJ preview loading, structural inspection and mesh-quality analysis now accept optional CancellationToken values, check cancellation before opening input, and check again while reading lines. Existing callers remain source-compatible because the token is optional.
- Added three pre-cancelled regression checks covering all three geometry readers.
- Latest completed Windows .NET 10 CI before this change: **268 passed, 0 failed** on documentation snapshot 9b1aa6b. This cancellation-aware batch awaits CI.


## Cancellation-aware geometry and topology UI — 12 December 2026

- **A/G:** OBJ preview loading, structural inspection and mesh-quality analysis now accept optional cancellation tokens and check them before opening the source and during line-by-line parsing. Added three pre-cancelled regression checks.
- **H/A:** Added a `Cancel Topology` toolbar control. It cancels the in-flight topology analyzer, reports cancellation as a normal outcome and restores the controls after completion.
- Windows .NET 10 CI run #950 on commit `133283e`: **271 passed, 0 failed**; both builds succeeded with 0 warnings and 0 errors. The toolbar's interactive behavior still requires a manual WPF runtime check.
- Updated estimated progress: A 93%, B 89%, C 92%, D 93%, E 60%, F 31%, G 86%, H 86%; overall application development 81%.


## Prepared-package integrity cancellation — 12 December 2026

- **F/G:** Manifest creation and package verification now support cancellation between files and during SHA-256 hashing, using bounded 128 KiB streaming buffers instead of an uninterruptible full-stream hash call.
- Added pre-cancelled operation regressions; existing call sites remain compatible through optional tokens.


## Bounded Xbox 360 texture-set planning — 12 December 2026

- **E/G:** Texture-set estimates now stop after 100,000 requests and accept cancellation before/during enumeration. The estimate remains explicitly logical-payload planning; it does not claim Xenos tiled layout or hardware residency.
- Added regression checks for pre-cancelled and over-limit texture-set requests.


## Bounded prepared-package tree traversal — 12 December 2026

- **F/G:** Package creation and verification now use iterative, cancellation-aware directory traversal, reject reparse points while walking, and enforce a 2,000,000-entry ceiling. Manifest file entries are sorted deterministically before serialization.
- Windows .NET 10 CI run #960 on commit 9862a34: **275 passed, 0 failed**; both builds succeeded.


## Bounded package verification diagnostics — 12 December 2026

- **F/G:** Package verification now caps stored diagnostic messages at 10,000, reports the number suppressed, and continues counting all affected files. Added a 10,050-missing-entry regression fixture.
- Windows .NET 10 CI run #967 on commit e46c28c: **276 passed, 0 failed**; both builds succeeded.


## Mesh-analysis scalability and preparation warning bounds — 12 December 2026

- **A/G:** Mesh-quality duplicate-position checks now search newest nearby candidates first, check cancellation during comparisons and stop after 25,000,000 comparisons. Added a 15,000-identical-vertex regression.
- **A/G:** Mesh-quality polygon processing now rejects faces above 256 corners, matching the safe triangulation path and bounding quadratic self-intersection work. Added a 257-corner regression.
- **F/G:** OBJ preparation caps retained warnings at 10,000 and reports suppressed warning totals. Added a 10,050-invalid-vertex regression.
- Windows .NET 10 CI run #988: **279 passed, 0 failed**; both builds succeeded.


## Bounded package building and texture conversion batches — 12 December 2026

- **A/G:** Geometry-buffer estimates now optionally validate the maximum referenced vertex index, allowing valid 16-bit index buffers when an allocation contains extra unreferenced vertices.
- **B/G:** Texture conversion checks cancellation before side effects and limits a batch to 10,000 source paths.
- **F/G:** Prepared package builds now bound selection, traversal, file count, total unique payload bytes and retained warnings; staged hashing and copies are cancellable and staged traversal rejects reparse points.
- Added regression checks for geometry index boundaries, package selection/cancellation and texture batch selection/cancellation.
- Windows .NET 10 CI run #1005: **286 passed, 0 failed**; WPF and regression-runner builds succeeded.


## Bounded compatibility report diagnostics — 12 December 2026

- **D/G:** Compatibility report generation now retains at most 10,000 issue entries and uses hash-based de-duplication for retained findings rather than repeated full-list scans.
- Suppressed issue counts remain reflected in severity totals and readiness scoring; a visible report entry explains that individual details were capped.
- Added a 10,050-missing-asset regression fixture.
- Windows .NET 10 CI run #1010: **288 passed, 0 failed**; both builds succeeded.


## Cancellation-aware PPM, DDS and TGA decoding — 12 December 2026

- **B/G:** PPM reading, parsing and unique-color counting now accept cancellation tokens. DDS decoding checks cancellation between blocks; TGA decoding checks between pixel batches and RLE packets. DDS/TGA file reads are chunked with cancellation checks.
- Added pre-cancelled PPM inspection regression coverage.
- Windows .NET 10 CI run #1014: **289 passed, 0 failed**; both builds succeeded.

## Additional structural and cancellation hardening — 12 December 2026

- **D:** PSARC structural inspection now rejects overlapping stored payload ranges across TOC entries while accepting exactly adjacent ranges. Added overlapping/adjacent archive fixtures.
- **D:** ELF inspection now validates every nonzero section-name offset against the declared `SHT_STRTAB` size. Added valid and out-of-range section-name fixtures.
- **C/G:** MTL material conversion accepts an optional cancellation token, checks cancellation during parsing and before publishing the JSON manifest, and has a pre-cancelled regression.
- **A/C/G:** OBJ preparation now scans MTL map declarations line-by-line with cancellation checks rather than allocating a full `Split` array.
- These changes and their new regression fixtures are committed after Windows CI run #1014. They have **not yet been built or executed**; the earlier 289 passed / 0 failed result applies to the preceding revision.

## DX10 BC4 mip accounting and issue CSV export — 12 December 2026

- **B/D:** BC4 DDS report estimates now use the mip count declared in the source header, matching BC1/BC2/BC3/BC5. Added one- and two-mip regression fixtures with valid DDS capability metadata.
- **H/E:** Added BC4 to the engine-window compressed-memory comparison scenarios.
- **H:** Added compatibility-issue CSV export to the dashboard. All fields are quoted, embedded line breaks are retained, and formula-leading text is prefixed to reduce spreadsheet injection risk.
- **G:** Added regression coverage for BC4 mip-count accuracy and CSV quoting/formula neutralization.
- Windows .NET 10 CI run #1259: **385 passed, 0 failed**; both builds succeeded with **0 warnings / 0 errors**.


## Package progress reporting and latest verification — 13 December 2026

- H/F: The Asset Browser prepared-package workflow now reports live progress while preparing each OBJ, collecting its dependencies, and committing package files. The UI displays the current model/file stage while retaining cancellation.
- G: Added a synchronous progress recorder and regression coverage proving model, dependency and completion progress are emitted.
- E/B/D/G: Typed 2D/3D texture and geometry planner estimates are validated entry-by-entry before memory aggregation; reserved DX10 DDS resource miscFlag bits are rejected consistently by conversion and compatibility inspection.
- Windows .NET 10 CI run #1334 verified head b2fbd0a16e313f24307654927615b66fe2fc6c1a: both Release builds succeeded with 0 warnings / 0 errors; 426 passed / 0 failed.
- The workflow still creates prepared asset folders and standard DDS outputs only. It does not claim native XPR/XG packaging, Xenos runtime allocation, shader compilation or XEX generation.
