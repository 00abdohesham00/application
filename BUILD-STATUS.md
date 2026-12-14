# Build and test status — 13 December 2026

## Current project snapshot

- **Repository:** `00abdohesham00/application`
- **Development branch:** `codex/a-d-mesh-winding-validation`
- **Latest CI-verified code and workflow revision:** `89285cdb4c03d0f5dbe1975c6f9397513d345cd5`
- **Pull request:** [Draft PR #1](https://github.com/00abdohesham00/application/pull/1)
- PR #1 remains open and in draft. No merge was performed; `main` remains untouched.
- **Latest completed Windows .NET 10 CI:** [run #1441](https://github.com/00abdohesham00/application/actions/runs/49186808873) built both Release projects successfully and reported **432 passed, 0 failed, 0 warnings and 0 errors**.
- The run also confirmed that no generated `bin/` or `obj/` build artifacts are tracked. CI tests pull-request branch commits through the pull-request event; main-branch pushes and manual dispatch remain supported.

## Estimated implementation progress

| Section | Area | Progress |
|---|---|---:|
| A | Models and geometry | **97%** |
| B | Textures | **95%** |
| C | Materials and shaders | **94%** |
| D | PS4 analysis | **97%** |
| E | Xbox 360 adaptation | **89%** |
| F | Build and output | **77%** |
| G | Testing and automation | **99%** |
| H | UI and integration | **98%** |
|  | **Overall application development** | **95%** |

These are engineering estimates, not test-pass percentages, completed feature coverage, or a claim of end-to-end console compatibility.

Latest verified increment: Xenos 2D mip data can be streamed to standard BC1–BC5 DDS output, package path handling respects filesystem case rules, and the main Asset Browser exposes multi-OBJ package preparation with cancellation. These remain asset-preparation capabilities, not XPR/XEX output.

## Latest verified E/F/H increment — 13 December 2026

- **E/F:** Xenos 2D export rejects an existing or unsafe output destination before performing expensive untile work, then revalidates it before writing.
- **F:** `Xbox360DdsWriter.WriteNew` writes its small DDS header and each mip payload directly to a temporary file. It no longer constructs an additional full-size DDS byte array for file output; `Build` remains available when an in-memory byte array is explicitly needed.
- **F:** `PreparedAssetPackageBuilder` now uses filesystem-aware path comparers and boundary checks so case-distinct paths remain distinct on case-sensitive filesystems.
- **H:** The main Asset Browser supports Ctrl/Shift multi-selection of OBJ rows and a **Prepare OBJ Package** action. It builds to a separate output folder and has a cancellation control wired to the builder's cancellation token.
- **G:** Windows .NET 10 CI [run #1316](https://github.com/00abdohesham00/application/actions/runs/49036206667) verified commit `827a922d`: both Release builds succeeded with **0 warnings / 0 errors** and the runner reported **413 passed, 0 failed**.
- Scope: the Asset Browser action creates a dependency-prepared asset folder. The Xbox 360 Compatibility Engine retains the more complete manifest/semantic-validation package workflow. Neither is an XPR/XEX or executable build.

## Latest verified E/F output increment — 13 December 2026

- **E:** `Xbox360TextureExportService.Export2DToDds` validates supplied pixel dimensions, per-mip compressed-block dimensions and block byte sizes, then invokes the existing bounded Xenos 2D untile/endian path.
- **F:** `Xbox360DdsWriter` builds standard DDS files for BC1/BC2/BC3 using legacy DXT1/DXT3/DXT5 FourCCs and BC4/BC5 using DX10 metadata.
- The writer validates exact payload lengths for each mip, legal mip counts, 256 MiB aggregate payload bounds, cancellation, output-directory reparse-point safety and no-overwrite atomic file placement.
- **G:** Regression coverage includes header fields, DX10 BC4/BC5, odd block dimensions, malformed payloads, mip-count bounds, cancellation, no-overwrite behavior and end-to-end untile → DDS → raster read-back.
- Windows .NET 10 CI run [#1302](https://github.com/00abdohesham00/application/actions/runs/49034863780) verified commit `bdb40698`: both Release builds succeeded with **0 warnings / 0 errors**; **412 passed / 0 failed**.
- Boundary: caller-supplied metadata is required. This is standard linear DDS output, not proprietary XPR/XG packaging, XEX generation, packed mip-tail reconstruction or console certification.

## Latest verified increment — bounded Xenos mip planning and mesh analysis

- **A:** Duplicate-face detection now uses value-tuple keys rather than allocating one formatted string per triangle. The existing opposite-winding duplicate-face fixture continues to cover orientation-independent detection.
- **E:** Added public `GetRequiredSourceBytes2D` / `GetRequiredSourceBytes3D` helpers. They return the minimum source length covering every visible addressed block for the caller-supplied pitch/storage layout; they do not infer packed mip tails or extra allocation/page padding.
- **E/G:** Each mip is limited to 32 million addressed blocks and 256 MiB output. Mip sets are limited to 64 million aggregate addressed blocks and the existing 512 MiB output budget. These checks occur before the address walk and output allocation.
- **E:** Typed texture/volume/geometry estimates are validated before combined memory planning, rejecting negative totals, aligned totals below logical payloads, invalid budgets and inconsistent geometry allocation sizes.
- **G:** Regression coverage includes exact-length and one-byte-truncated 2D/3D payloads, per-mip and aggregate workload limits, and malformed typed planner inputs.
- Windows .NET 10 CI run [#1280](https://github.com/00abdohesham00/application/actions/runs/49032797347) verified commit `608c5e3`: both Release builds succeeded with **0 warnings / 0 errors**; **401 passed / 0 failed**.

## Xbox 360 independent mip-set preparation — verified in CI

- Added `Xbox360TextureMip2D` descriptors and `Untile2DMips` to process a caller-supplied sequence of independently stored 2D mip payloads.
- Each level carries its own visible block dimensions, aligned pitch, block size and explicit endian mode. The caller must provide exact source slices from verified metadata.
- Enforces a 32-level descriptor cap, the existing per-level output cap, a configurable aggregate output budget (512 MiB default), checked size arithmetic, endian compatibility and cancellation. The aggregate budget is checked before output allocation.
- Added four regression checks for multi-level output, per-level dimensions, aggregate budget rejection, empty input and pre-cancelled operation.
- Boundary: this deliberately does not infer packed mip-tail offsets, array/cubemap strides, or proprietary container metadata. It is a safe orchestration layer for independently extracted mip payloads, not a complete Xbox 360 texture-container importer.

## Earlier repository verification — 12 December 2026

- The live PR head is `35d40ebfa3ab10e0e3b4ca5f3f4f28e2ad640851`.
- Windows .NET 10 workflow run [#1261](https://github.com/00abdohesham00/application/actions/runs/49031042040) completed successfully on that exact commit.
- Both Release builds completed with **0 warnings / 0 errors**; the regression runner reported **385 passed / 0 failed**.
- The regression run used the synthetic fixture because no demo-folder argument was supplied. This is automated regression verification, not manual WPF interaction or target-console validation.

## Verified implementation — machine-readable semantic report

- **F:** Added `PreparedPackageSemanticValidationReportExporter`. It writes `portingstudio-semantic-validation.json` with schema version, UTC generation time, package directory name, validity, OBJ/MTL/reference counts and issue details.
- **F/H:** Both standalone manifest creation and dependency-closed package creation now save the report before generating the SHA-256 inventory, so the report is itself covered by package integrity verification.
- The report contains no absolute filesystem paths. Export uses a temporary file and atomic no-overwrite move, honors cancellation and rejects package paths traversing reparse points.
- **G:** Added three regression checks covering schema/counts, absolute-path omission, overwrite refusal and cancellation.
- Windows .NET 10 CI run [#1268](https://github.com/00abdohesham00/application/actions/runs/49031634781) verified commit `cd1510e8`: both Release builds completed with **0 warnings / 0 errors** and the regression runner reported **389 passed / 0 failed**, including all four new exporter assertions.

## Latest verified work — prepared-package semantic validation

- **F:** Added `PreparedPackageSemanticValidator` to check OBJ `mtllib` and `usemtl` declarations, referenced MTL material names and MTL texture-map files.
- **F:** Reports missing libraries/textures and undefined materials; rejects absolute or out-of-root paths and reparse points. Handles quoted filenames and map options, including signed numeric option values.
- **F:** Applies bounded package traversal, file sizes, line counts and cancellation.
- **H:** Dependency-closed package creation and standalone package-manifest creation now run semantic validation and show its result alongside SHA-256 inventory verification.
- **G:** Added six regression checks covering valid quoted paths, missing textures, undefined materials, unsafe OBJ/MTL paths and cancellation.
- **Verification:** Windows .NET 10 CI run #1217 on `3921da71` built both Release projects with **0 warnings / 0 errors** and reported **334 passed / 0 failed**.
- **Boundary:** Semantic validation checks reference consistency only; it does not decode every image, generate XEX output or prove Xbox 360 compatibility.

## Latest verified work — Xbox texture addressing and PS4 ELF validation

- **E — Xenos 2D:** added bounded 2D untile support using the documented Xenos `Tiled2D` address decomposition. Handles 1/2/4/8/16-byte elements, 32-block storage pitch alignment, visible-region cropping, checked source extents, output-size limits and cancellation.
- **E — Xenos 3D:** added volume untile support using the distinct `Tiled3D` address decomposition. The implementation handles the 32x16x4 macro-tile layout and separate 3D address periods; it does not treat a volume as a stack of 2D slices.
- **E — 3D address periods:** added period reporting and complete round-trip tests for 1-byte elements (64x32x8) and BC1 blocks (32x32x8). Two-byte and larger elements use the 32x32x8 period. The tests verify full-period address uniqueness as well as actual row-major output.
- **E — endian handling:** added explicit None, 8-in-16, 8-in-32 and 16-in-32 transforms. 2D and 3D untile operations can apply the selected transform during the copy pass, avoiding a second full-size output buffer. The caller must supply a mode grounded in verified texture metadata.
- **E — Xbox DDS boundary:** clarified that Microsoft's `XBOX` DDS extension is a separate platform-specific container. Its tile mode is not assumed to be the Xbox 360 Xenos layout; automatic conversion remains rejected until the target graphics platform and XDK/GDK generation are identified and supported.
- **D — PS4 ELF:** entry-point containment checks now also apply to PS4 `ET_SCE_EXEC` and `ET_SCE_DYNEXEC` executable types, with valid and invalid fixtures.
- **G — regression coverage:** added golden address vectors, full 2D/3D address-period bijection checks, BC1/BC3 block ordering, endian transforms, truncation/invalid-pitch checks, cancellation and PS4 SCE entry-point cases.
- **F/G — CI:** removed the duplicate codex-branch push trigger because pull-request synchronization already tests those commits. This avoids overlapping builds cancelling one another.
- **Verification:** Windows .NET 10 CI run #1196 on `3fa8c28e` built both projects with **0 warnings / 0 errors** and reported **328 passed / 0 failed**.
- **Integration boundary:** these are reusable Xenos untile primitives, not yet an automatic Xbox 360 DDS import path. Packed mip tails, array/cubemap layout, resource extraction, exact platform-specific Xbox DDS decoding and end-to-end game texture conversion remain outstanding.

## Remaining major gaps

- **A:** broader real-world mesh fixture coverage and full scene validation.
- **B/E:** packed mip-tail and platform-specific texture metadata integration, plus real-game reference fixtures.
- **C:** target-console shader compilation and material binding/runtime validation.
- **D:** real PS4 decryption/content extraction and additional executable/container fixtures.
- **E:** full Xbox 360 asset/container extraction, Xenos mip/array/cubemap integration and hardware/runtime validation.
- **F:** target runtime/output generation and end-to-end package validation.
- **G:** real-game fixtures and broader integration/negative-path coverage.
- **H:** manual interactive WPF testing and workflow polish.

## Verification history

- Commit `3e72fdde`: **299 passed, 0 failed**.
- Commit `e73415c8`: **318 passed, 0 failed**; introduced the 2D/3D untile and endian regression set.
- Commit `5eabe301`: **320 passed, 0 failed**; added 3D truncation and cancellation checks.
- Commit `327ee354`: **323 passed, 0 failed**; verified complete 3D address periods.
- Commit `ef184667`: **328 passed, 0 failed**; verified complete 3D untile round trips, PS4 SCE entry points and corrected Xbox DDS platform messaging.
- Commit `3fa8c28e`: **328 passed, 0 failed**; verified the CI workflow de-duplication change.

## Latest verified work

- **A — OBJ preview:** concave polygon faces now use the shared conservative ear-clipping path; unsafe concave/non-planar/self-intersecting/degenerate faces are skipped with line-specific warnings instead of being rendered as misleading triangle fans.
- **D — ELF inspection:** section-name string tables must begin with the required NUL byte, and every referenced section name must be NUL-terminated within the table. A malformed unterminated-name fixture is covered.
- **G — analysis cancellation:** the compatibility analyzer now forwards its cancellation token into OBJ structural inspection, mesh-quality analysis and topology analysis, so cancellation is honored inside expensive per-model passes instead of only between files.
- **B/E — texture planning:** compatibility reports now calculate per-texture and project-wide alternative BC1, BC2/DXT3, BC3 and BC5 logical mip-chain estimates, include BC2 in HTML/JSON asset details, and show aggregate totals in the workspace. These are comparisons only—not claims of Xbox 360 Xenos format acceptance or tiling.
- **F/H — package workflow:** the prepared-asset package build exposes cancellation through model preparation, package staging/commit, manifest creation, manifest verification and final output revalidation. If a commit fails or is cancelled, files created by that commit are removed and newly created empty output directories are cleaned up where safe. If cancellation occurs during final revalidation, the completed package and manifest remain and the UI reports that revalidation is incomplete.
- The current Windows CI run for `acc2f1c` built both projects and executed **294 regression checks successfully**. This verifies compilation and the configured regression runner; manual interactive WPF testing and real Xbox 360 runtime validation remain outstanding.

- OBJ preview loading, structural inspection and mesh-quality analysis now accept optional cancellation tokens and check them before opening input and while reading lines.
- The mesh topology toolbar now includes a **Cancel Topology** control, wired to the topology analyzer's cancellation token. The WPF build passed; interactive runtime behavior still merits a manual Windows check.
- Bounded OBJ readers validate and parse from the same read-shared file handle across preview loading, structural inspection, mesh quality and topology analysis.
- OBJ material and MTL inspection has explicit byte, line and line-length limits; material library enumeration is capped and follows OS path case rules.
- Raster, DDS and TGA conversion validates input length on the same stream used for decoding. Compatibility manifest and shader readers likewise use bounded streams.
- Added UTF-8 BOM manifest and sparse-file input-limit regressions. Compatibility inspection treats expected oversized-input failures as asset diagnostics rather than terminating the full report.

## Verification history

- Commit `0ebcbc2`: **266 passed, 0 failed**.
- Commit `9de9224`: **267 passed, 0 failed**.
- Commit `f0776a8`: **267 passed, 0 failed**.
- Commit `b978c76`: **268 passed, 0 failed**.
- Commit `bcaf1ba`: **271 passed, 0 failed**.
- Commit `0a4b8f6`: **294 passed, 0 failed** (latest code revision with fully completed CI verification before the UI cancellation additions).
- Commit `acc2f1c` (current code): WPF application build passed with 0 warnings/errors; regression runner build passed with 0 warnings/errors; **294 passed, 0 failed**. CI post-run cleanup was still finishing at documentation update time.

## Historical implementation notes

## Follow-up — 11 December 2026

- Added contradictory manifold winding-constraint detection to `MeshRepairOptimizationService`.
- The repair result now warns when a connected manifold region contains mutually inconsistent winding requirements; it does not silently imply that every region was made globally consistent.
- Added one regression assertion covering a repairable two-triangle manifold region.
- The custom regression source now contains **85 `Check(...)` assertions**. This is a source count only; no build or test execution is claimed.
- Windows verification remains required: `dotnet build .\PortingStudio\PortingStudio.csproj` and `dotnet run --project .\Tests\PortingStudio.RegressionTests.csproj -- .\DemoAssets\PortingStudioDemoGame`.


## Texture conversion follow-up — 11 December 2026

- `TextureConversionService` now accepts PPM, PNG, JPEG, BMP and TIFF source textures and normalizes decoded raster frames to RGB24 before output encoding.
- Added 256 MB file, 32768-pixel dimension and 25-million-pixel count limits for raster input.
- DDS and TGA remain explicitly unsupported; this change does not implement PS4 texture extraction, Xbox 360 swizzling or Xenos-native encoding.
- Added two regression assertions: PNG source decoding/conversion and explicit DDS decoder boundary.
- Regression source now contains **87 `Check(...)` assertions** (source count only; not executed).
- Build and regression execution remain pending on Windows/.NET 10.


## Material conversion follow-up — 11 December 2026

- MTL `Ni` optical density is now retained as `OpticalDensity` in the intermediate JSON material description; invalid values are reported as warnings.
- Added a regression assertion for `Ni 1.45` preservation.
- The regression runner contains **88 `Check(...)` assertion calls**. These are source-level assertions and have not been executed in this environment.
- Windows/.NET 10 build and regression execution remain pending.


## A–C follow-up — 11 December 2026

- A: Ear clipping uses scale-aware tolerances, rejects zero-length edges and projected self-intersections, and reports fan fallback when safe clipping is not possible. Concave and crossed-polygon regression fixtures are included.
- B: Added uncompressed TGA decoding for 8-bit grayscale and 24/32-bit true-color with image-origin and alpha metadata handling. RLE and color-mapped TGA remain unsupported.
- C: `Ni` must be positive, `illum` must be in the supported 0–10 range, and out-of-range `d`/`Tr` values are clamped with warnings. Added regression assertions for range behavior.
- B: TGA regression coverage now includes 32-bit alpha, 8-bit grayscale and explicit RLE rejection.
- Regression source now contains **97 `Check(...)` calls**. This is a source count only; it has not been executed. Windows/.NET 10 build and test verification remain pending.

- B: Raster texture decoding now preserves alpha by normalizing to BGRA32; transparent PNG round-trip coverage was added.
- C: Invalid MTL color vectors and invalid/negative shininess or malformed opacity values now produce warnings instead of silently defaulting.
- Added two regression assertions; source now contains **90 `Check(...)` calls** (not executed).
- Build and regression execution remain pending on Windows/.NET 10.


## A–C follow-up — 11 December 2026

- A: Planar concave OBJ faces now use ear-clipping triangulation after projection onto the dominant plane. Original face corner strings are retained in generated triangles. If safe clipping cannot be completed (e.g. degenerate/non-planar/self-intersecting polygon), the service uses its conservative fan fallback and emits a face-specific warning.
- C: MTL vector parsing now rejects malformed/non-finite components instead of silently substituting zero; malformed property diagnostics are covered by the regression fixture.
- Added a concave polygon regression assertion. Regression source contains **91 `Check(...)` calls** (not executed).
- No Windows/.NET 10 build or test execution has been performed in this environment.


## A–D continuation — 11 December 2026

- A: Self-intersecting OBJ polygons are now skipped and preserved as comments instead of being emitted as misleading fan triangles. Concave ear-clipping regression coverage also verifies each generated corner retains its UV and normal references.
- B: TGA descriptor validation now rejects unsupported interleaving and alpha-bit metadata that conflicts with pixel depth. Compatibility analysis now inspects uncompressed TGA header/payload bounds and reports dimensions for supported grayscale/true-color variants.
- D: Directory scanning now classifies PKG, PSARC, PFS and SDAT as console container candidates and PARAM.SFO as console metadata. The compatibility analyzer validates bounded SFO header/index/key/data table structure and extracts selected string metadata such as TITLE. Container extensions are inventory labels only; proprietary extraction/decryption is not implemented.
- Regression source now contains 105 Check(...) calls (source count only; not executed). Windows/.NET 10 build and test verification remain pending.

- C: MTL conversion now preserves common PBR extension values `Pr` (roughness), `Pm` (metallic), and `map_Pr`/`map_Pm` references. Out-of-range scalar values are clamped with warnings. Regression coverage checks both values and map dependencies.
- Regression source now contains **107 Check(...) calls**; source count only, not executed.

- A: Ear clipping now also rejects degenerate polygons with zero-length edges or a degenerate final triangle; regression coverage verifies these faces are skipped instead of being written as active geometry.
- Regression source now contains **108 Check(...) calls** (source count only; not executed).

- C: Compatibility analysis now recognizes the same common PBR material values and map commands as the MTL exporter, avoiding false 'unverified MTL property' warnings for supported Pr/Pm/map_Pr/map_Pm entries. Regression coverage checks this alignment.
- Regression source now contains **109 Check(...) calls** (source count only; not executed).

- D: Added an additional malformed PARAM.SFO fixture to verify that invalid key/data table offsets are rejected, not merely flagged by extension.
- Regression source now contains **110 Check(...) calls** (source count only; not executed).


## CI verification note — 11 December 2026

The first Windows .NET 10 workflow run successfully checked out the branch, installed the SDK and restored both projects, then failed during the application build on a type mismatch assigning SFO notes (`IReadOnlyList<string>` to the report's `List<string>` property). The source was corrected to materialize the notes with `ToList()` and the fix was pushed. GitHub did not start a new run for the later API-authored commits, so the corrected latest revision still requires a fresh Windows CI run. No tests passed/failed count is claimed for the corrected revision.

- D / reporting reliability: normalized scanner relative asset paths to `/` separators across platforms. This addresses Windows-only regression lookups that expected canonical project-relative paths such as `Textures/alpha-origin.tga`.
- Latest CI run before this fix: both .NET builds passed; regression suite reported 104 passed / 2 failed. The two failures were TGA analyzer lookups using canonical slash-separated paths; a cross-platform path normalization fix has now been pushed. Fresh CI result is pending.

- B: Added a 24-bit TGA regression fixture with bottom-right origin to verify both horizontal and vertical pixel reordering in the decoded raster.
- Regression source now contains **111 Check(...) calls** (source count only; latest CI run pending).


## Latest Windows CI — 11 December 2026

- Restore: passed.
- WPF application Release build: passed, 0 warnings, 0 errors.
- Regression runner Release build: passed, 0 warnings, 0 errors.
- Regression execution: **107 passed, 0 failed**.
- The portable relative-path normalization resolved the two TGA compatibility assertions that failed in the previous run.
- Source contains 111 `Check(...)` call sites; 107 were exercised in this run's configured execution path.

- A: Added a reversed concave OBJ fixture and checks every emitted triangle retains clockwise winding, complementing the existing counter-clockwise concave fixture.
- Regression source now contains **112 Check(...) calls**; Windows CI re-run pending.

- D: Added a malformed PARAM.SFO fixture whose declared string data length exceeds its allocation; validation must reject the entry.
- Regression source now contains **113 Check(...) calls**; fresh Windows CI is pending.

- D: PARAM.SFO validation now accepts only known binary/string/32-bit integer format tags, checks integer field lengths, and strictly decodes UTF-8 key/value strings. Added regressions for unknown format tags and malformed integer lengths.
- Regression source now contains **115 Check(...) calls**; the newest Windows CI run is pending.

- C: MTL conversion now accepts an explicit asset root and refuses absolute or parent-traversal texture dependencies that escape it, while preserving valid cross-folder references inside the project. Added regressions for traversal and absolute external paths.
- Regression source now contains **117 Check(...) calls**. The latest completed run verified 111 checks before these newest MTL path tests; a fresh CI run is required.


## A-D implementation expansion — 11 December 2026

The following implementation work has been added after the last recorded Windows CI result. The expanded regression source currently contains **188 `Check(...)` call sites**; this is a source count, not a passing-test count.

- **A — OBJ / topology:** polygon triangulation now uses translated projection coordinates for better numerical stability at large world-coordinate offsets. Topology analysis retains double-precision vertex positions and uses coordinate-magnitude-aware zero-length edge detection. Regression fixtures cover large translated and very small meshes.
- **B — textures:** DDS conversion now decodes DXT1-DXT5, including premultiplied-alpha DXT2/DXT4, plus unsigned ATI2/BC5U and signed BC5S two-channel blocks. DDS mip-count/header consistency and maximum mip-chain length are validated. Multi-frame raster inputs are explicitly rejected rather than silently dropping frames. DDS raster exports clearly report that only the base mip is emitted.
- **C — materials:** MTL conversion now preserves `Tf` transmission-filter vectors and `sharpness`, supports `d -halo`, and validates common texture-map option arguments before retaining the options in the material manifest.
- **D — PS4 inspection:** PKG entry payloads are checked against the declared body, and plaintext PARAM.SFO metadata can be inspected directly from a PKG entry. PSARC inspection uses the documented 16-bit block-size table and verifies complete, non-overlapping block references. PFS superblock reporting includes mode/backup metadata. SELF/SPRX inspection validates metadata and segment ranges plus embedded ELF headers; ELF inspection checks program-header file ranges, alignment and architecture.

**Historical verification note (superseded):** the earlier implementation batch deferred its final Windows .NET 10 run. Subsequent CI runs have since built the application and executed the regression suites; see the latest run at the top of this file.

- **D follow-up:** PKG analysis now inventories plaintext versus encrypted table entries and key slots, validates the duplicated entry-count field, and inspects plaintext PARAM.SFO directly from its bounded package entry. Selected embedded metadata (including TITLE and CONTENT_ID) is surfaced without extracting the package.
- **B follow-up:** BC5 support includes both unsigned ATI2/BC5U and signed BC5S channels; DXT2/DXT4 premultiplied alpha is unpremultiplied for raster export.
- Current regression source count remains **195 Check(...) call sites**. The requested final build/test pass is still deferred; no new pass/fail result is claimed.

- **D follow-up:** SELF/SPRX inspection now rejects overlapping stored segment ranges and checks the embedded ELF header's program/section table bounds before reporting the container as structurally inspected.
- **A follow-up:** topology analysis now uses double precision from OBJ parsing through triangulation and scale-aware edge checks, including tests for tiny meshes and large translated coordinates.
- Regression source currently contains **195 Check(...) call sites**; this remains a source count only, not a test result.

- **A follow-up:** topology analysis now validates face-corner UV and normal indices as well as vertex indices, including negative OBJ indices. New regression fixtures cover invalid UV/normal references and valid negative attribute indices.
- **D follow-up:** generic BIN/PRX/object files are now classified by ELF magic as well as extension, while SELF magic continues to take precedence for SELF containers.
- Current regression source contains **195 Check(...) call sites**. This is still source-only; the final execution is deferred.

- **D follow-up:** PKG analysis now avoids parsing encrypted PARAM.SFO payloads; it reports their encryption state and key-slot metadata instead. A regression fixture covers this path.
- Current regression source contains **195 Check(...) call sites**; source count only, final execution remains deferred.

- **D follow-up:** standalone ELF inspection now validates section-name string-table indices and rejects inconsistent empty program/section table metadata; a malformed section-index fixture was added.
- Current regression source contains **195 Check(...) call sites**. No final test execution or pass count is claimed yet.

- **D follow-up:** ELF section-name table validation now verifies that the selected section actually has type SHT_STRTAB, not merely that its index is in range. Regression source count: **195 Check(...) call sites**; still not executed in the deferred final pass.


## ELF entry-point follow-up — 11 December 2026

- D: Standard ELF ET_EXEC/ET_DYN inspection now verifies that a non-zero `e_entry` address falls inside an executable PT_LOAD segment. The check uses the class- and endian-correct program-header flags field and the already validated virtual-memory range.
- Added one positive fixture and one malformed entry-point fixture. The regression source now contains 240 `Check(...)` call sites.
- This is a source-level assertion count only. No build or test result is claimed for this revision; final Windows .NET 10 verification remains deferred until the implementation pass is complete.


## Latest CI correction and implementation update — 11 December 2026

- The Windows CI run for commit `091230b` built the WPF application successfully but failed while compiling `Tests/Program.cs`: the malformed MTL fixture had over-escaped quotes/newlines. Corrected the C# string literal in commit `079e912`.
- Added the Xbox 360 planner's conventional index-width recommendation and boundary/range regression source in commits `7eef538` and `5f37ad0`.
- ELF inspection output now reports the entry-point address and executable PT_LOAD mapping.
- Current static regression inventory: **243 `Check(...)` call sites**. This is source count only; the tests have not yet been confirmed passing.
- Latest CI run for `5f37ad0` is queued/in progress. The earlier WPF build passed, but the regression build must complete before any test success is claimed.


## Regression runner and mesh repair follow-up — 11 December 2026

- Windows CI reached the WPF build successfully, then the regression runner exposed compile errors in `Tests/Program.cs`: nullable boolean negation and a duplicate multi-frame TIFF fixture/local name.
- Corrected the nullable check to compare explicitly with `false` and removed the duplicate fixture block (the shared TIFF fixture and its dedicated conversion check remain).
- **A:** Mesh repair now reuses the shared conservative ear-clipping implementation for concave polygons; unsafe polygons are retained as comments rather than fan-triangulated into potentially invalid geometry.
- Added a concave polygon regression (four triangles expected; zero degenerate triangles).
- Static regression inventory: 243 `Check(...)` calls. This is not an executed pass count. A clean Windows CI run for the current branch head is still pending.


## Mesh-quality and material workflow follow-up — 11 December 2026

- **A:** Mesh quality reports now share the conservative OBJ ear-clipping path for concave polygon metrics. Degenerate triangles remain counted without incorrectly increasing malformed-face totals; a concave polygon with collinear corners is covered by a regression fixture.
- **C/H:** Material manifest export now passes the scanned project root into MTL dependency resolution, fixing cross-folder texture references from the UI without relaxing path containment.
- Regression source inventory: **248 `Check(...)` call sites**. This is not the number of passing tests.
- Previous completed CI revision reported **242 passed, 1 failed**; the failure was the large-OBJ fixture's degenerate triangle classification. The correction and subsequent UI path fix are committed, and the latest Windows CI run is pending.

## Geometry precision and verified regression follow-up — 11 December 2026

- **A:** Mesh triangle area calculations now promote coordinate differences to double before cross-product arithmetic, avoiding intermediate float overflow for large finite OBJ coordinates.
- **A/G:** Added a large-coordinate triangle regression fixture. Its first CI execution revealed the fixture string itself was over-escaped; corrected the fixture to write actual OBJ lines.
- **B/C/G:** Added a regression that checks an MTL texture reference such as ../Textures/tiny.ppm resolves to the actual sibling-folder texture under the selected project root.
- Latest Windows .NET 10 CI for commit 6da2cc9: **245 passed, 0 failed**. WPF build, regression runner build, and regression execution all succeeded.
- Regression source inventory: **249 Check(...) call sites**; the executed CI result is 245 passed. These counts differ because some check sites are conditionally executed or not reached in a given environment.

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


## Package verification hardening — 12 December 2026

- **Package integrity:** Verification now enforces the same 1,000,000-file maximum as manifest creation and stops while enumerating actual files once the ceiling is reached.
- **Path safety:** Manifest metadata must include the required descriptive fields. Relative package paths containing a colon or NUL are rejected, preventing Windows NTFS alternate-data-stream syntax from being accepted as a normal inventory path.
- **Regression source:** Added a dedicated alternate-data-stream path rejection assertion. Static source inventory is now **262 `Check(...)` call sites**; this is not a test pass count.
- **Verification:** No fresh Windows .NET 10 CI result is available for this change yet. The prior recorded successful CI result (255 passed, 0 failed) belongs to an earlier revision.


## Portable package paths and manifest consistency — 12 December 2026

- **Package creation and verification:** Both now share portable relative-path validation. Rejects traversal/rooted paths, alternate separators, colon/NUL, Windows-invalid characters, trailing dots/spaces and reserved DOS device names.
- **Manifest consistency:** The declared extension must match the inventory path. Required descriptive metadata is checked. File lengths are read from the opened stream during hashing and verification to reduce metadata/hash race inconsistencies.
- **Regression source:** Added checks for invalid Windows filenames, mismatched extension metadata and missing descriptive metadata. Static source inventory: **265 `Check(...)` call sites**; this is not an executed pass count.
- **Verification:** No fresh Windows .NET 10 CI result is available for the latest commits. The earlier 255 passed / 0 failed result remains tied to its earlier revision.


## Mesh-repair input bounds — 12 December 2026

- **A/G:** Mesh repair now reads the OBJ through one read-shared stream, rejects inputs larger than 256 MB, limits source lines to 5,000,000 and individual lines to 1,000,000 characters, and checks cancellation while loading. This avoids unbounded File.ReadAllLines input allocation and prevents the source changing between a separate size check and the read.
- Added a regression case confirming that an overlong OBJ line is rejected before geometry processing.
- Regression source inventory: **268 Check(...) call sites** (source count only; not an executed pass count).
- Windows .NET 10 CI for the preceding commit 294cc9c passed. The new mesh-repair bound and its regression are committed after that run and await their own CI verification.


## OBJ source-read consistency — 12 December 2026

- **A:** The OBJ preparation pipeline now keeps one read-shared stream open while enforcing its existing 256 MB, 5,000,000-line and 1,000,000-character-per-line bounds. This removes the separate FileInfo/read race and prevents a concurrent writer or replacement from changing the source during parsing.
- Mesh repair uses the same bounded, cancellation-aware read pattern and rejects oversized lines before geometry processing.
- Regression source inventory remains **268 Check(...) call sites**; the added mesh-repair guard has source coverage but the newest branch head still awaits CI.


## Topology-analysis input safety — 12 December 2026

- **A/G:** Mesh topology analysis now checks a 256 MiB OBJ input limit on the same read-shared stream used for parsing, rather than reopening the path after validation. It also accepts a CancellationToken and checks it while reading lines.
- Added regression coverage for pre-cancelled analysis and rejection of a sparse OBJ file above the input limit.
- Regression source inventory: **270 Check(...) call sites**; this is a source count, not an executed pass count. The new topology changes are awaiting Windows .NET 10 CI.


## Compatibility-inspection input bounds — 12 December 2026

- **D/G:** Compatibility inspection now reads OBJ material references and MTL libraries through a shared bounded-stream helper. OBJ inspection is capped at 256 MiB and 5,000,000 lines; MTL inspection is capped at 32 MiB and 500,000 lines; both enforce a 1,000,000-character line cap and honor cancellation while reading.
- The stream used for size validation is the same stream used for parsing, preventing a separate-check/reopen race.
- Regression source inventory: **270 Check(...) call sites** (not an executed pass count). Latest compatibility-inspection and topology changes await CI verification.


## Geometry-reader stream and size hardening — 12 December 2026

- **A:** OBJ preview and model-inspection readers now validate file length and parse using the same read-shared stream. This closes the separate metadata-check/reopen gap while preserving their existing 256 MiB and line limits.
- **A/G:** Mesh quality analysis now has a 256 MiB input cap and reads from the same handle used for the size check.
- Added sparse-file regression coverage for mesh quality's byte limit.
- Latest completed Windows .NET 10 CI before this batch: commit 0ebcbc2, **266 passed / 0 failed**. The geometry-reader batch is committed but not yet verified by CI.
- Regression assertion inventory has increased by one check; source call-site counts are not executed pass totals.


## Texture and metadata stream consistency — 12 December 2026

- **B/C/D:** Raster, DDS and TGA texture conversion now validates and decodes from the same read-shared file handle. DDS/TGA reads use exact-length stream reads after the byte cap is checked.
- **C:** OBJ material loading applies its existing 16 MiB, 500,000-line and 65,536-character bounds through one read-shared stream.
- **A/C:** OBJ preparation checks MTL size before staging, copies and parses through the same source handle, and caps the material-inspection pass at 500,000 lines.
- **D:** Game manifest JSON and shader source are parsed from the same bounded streams used for their size checks; DDS/TGA structural inspection no longer relies on a separate FileInfo length snapshot.
- Latest completed Windows .NET 10 CI before this batch: **267 passed / 0 failed** on commit 8a64921. This batch awaits its own CI result.


## Material-library and manifest edge cases — 12 December 2026

- **C:** Material-library loading is capped at 256 unique paths and compares paths using OS-specific case sensitivity.
- **D/G:** Manifest parsing uses a BOM-aware UTF-8 reader over the already size-validated stream; regression coverage checks a UTF-8 BOM manifest.
- Latest completed Windows .NET 10 CI: **267 passed / 0 failed** on commit f0776a8. The new library/manifest changes await CI.


## Cancellation-aware geometry readers — 12 December 2026

- **A/G:** OBJ preview loading, structural inspection and mesh-quality analysis now accept optional CancellationToken values and honor cancellation before opening the source and during line-by-line parsing.
- Added three pre-cancelled regression assertions; existing call sites remain compatible.
- Latest completed Windows .NET 10 CI before this batch: run #946, **268 passed / 0 failed**. The cancellation-aware geometry-reader change awaits its own verification.


## Cancellable prepared-package integrity operations — 12 December 2026

- **F/G:** Prepared-package manifest creation and verification now accept optional cancellation tokens, check between file/inventory operations, and hash large payloads incrementally in 128 KiB chunks so cancellation remains responsive during hashing. Existing callers remain source-compatible.
- Added pre-cancelled creation and verification regression checks. The cancellation-aware package-manifest batch awaits Windows .NET 10 CI.


## Bounded Xbox 360 texture planning — 12 December 2026

- **E/G:** Aggregate texture planning now accepts an optional cancellation token and enforces a 100,000-texture request ceiling, preventing an unbounded enumerable from consuming memory indefinitely. Existing callers remain compatible.
- Added cancellation and over-limit regression checks. This Xbox resource-planning update awaits Windows .NET 10 CI.


## Bounded and cancellable prepared-package tree traversal — 12 December 2026

- **F/G:** Replaced recursive SearchOption.AllDirectories reparse-point discovery with iterative directory traversal that checks cancellation between entries, rejects reparse points as it walks, and stops after 2,000,000 total tree entries.
- Package inventory files are sorted before manifest serialization so the output remains deterministic without relying on an unbounded recursive OrderBy scan.
- Windows .NET 10 CI run #960 on commit 9862a34: **275 passed / 0 failed**; both application and regression-runner builds succeeded.
- Estimated progress: A 93%, B 89%, C 92%, D 93%, E 60%, F 32%, G 87%, H 86%; overall application development 81%.


## Bounded package-verification diagnostics — 12 December 2026

- **F/G:** Verification now retains at most 10,000 diagnostic messages while continuing to count every missing, modified and unexpected file. A final summary reports how many additional messages were suppressed, preventing a damaged package from creating an unbounded issue list.
- Added a 10,050-entry missing-file regression fixture to prove diagnostic capping does not truncate the actual missing-file count.
- Windows .NET 10 CI run #967 on commit e46c28c: **276 passed / 0 failed**; both builds succeeded.
- Estimated progress: A 93%, B 89%, C 92%, D 93%, E 60%, F 33%, G 88%, H 86%; overall application development 82%.


## Mesh-analysis scalability and preparation warning bounds — 12 December 2026

- **A/G:** Mesh-quality duplicate-position detection searches recent spatial-bucket candidates first, adds cancellation checks inside candidate scans and enforces a 25,000,000-comparison ceiling. A 15,000-identical-vertex fixture checks that repeated-position analysis does not regress into quadratic rescanning.
- **A/G:** Mesh-quality polygon input now shares the 256-corner limit used by the safe ear-clipping path, preventing oversized polygons from causing unbounded quadratic self-intersection checks. Added a 257-corner rejection regression.
- **F/G:** OBJ preparation now stores at most 10,000 warnings and appends a suppression summary while still completing the preparation operation. Added a 10,050-invalid-vertex fixture.
- Windows .NET 10 CI run #988 on commit 4a676d9: **279 passed / 0 failed**; WPF and regression-runner builds succeeded.
- Estimated progress: A 94%, B 89%, C 92%, D 93%, E 60%, F 34%, G 90%, H 86%; overall application development 83%.


## Package-build and conversion-batch hardening — 12 December 2026

- **E/G:** Geometry-buffer planning now accepts an optional highest referenced vertex index. It can correctly allow a 65,537-vertex allocation with 16-bit indices when the highest referenced vertex is 65,535, while rejecting a 16-bit reference above that boundary. Omitting the index retains conservative behavior.
- **F/G:** Prepared asset package builds now cap selected model paths at 10,000, package files at 1,000,000, traversal entries at 2,000,000, and unique staged payload size at 8 GiB. Warning retention is capped at 10,000 with a suppression summary.
- **F/G:** Package staging uses iterative reparse-point-aware traversal, cancellable SHA-256 hashing and cancellable copying. Cancellation during output commit removes files committed by that operation.
- **B/G:** Texture conversion batches now cap source paths at 10,000 and honor cancellation before creating the output directory; added pre-cancelled and over-limit regressions.
- Windows .NET 10 CI run #1005 on commit 7c15d4b: **286 passed / 0 failed**; WPF application and regression runner both built successfully.
- Estimated progress: A 94%, B 90%, C 92%, D 93%, E 61%, F 38%, G 92%, H 88%; overall application development 84%.
- These changes improve analysis, preparation, safety and planning. They do not implement PS4 decryption/extraction, Xenos texture untile/swizzle, Xbox 360 shader bytecode translation, XEX generation or hardware certification.


## Bounded compatibility diagnostics — 12 December 2026

- **D/G:** Compatibility reports now retain at most 10,000 issue entries (9,999 details plus a suppression summary), avoiding unbounded report growth on damaged or unusually large projects.
- Issue de-duplication for retained diagnostics now uses a case-insensitive hash set instead of repeatedly scanning the growing issue list.
- Suppressed findings retain per-severity totals, and the readiness score includes their severity deductions; the report explicitly states when detail entries were suppressed.
- Added a 10,050-missing-asset regression fixture to verify bounded output, severity totals and scoring.
- Windows .NET 10 CI run #1010: **288 passed / 0 failed**; WPF application and regression runner both built successfully.
- Estimated progress: A 94%, B 90%, C 92%, D 94%, E 61%, F 38%, G 93%, H 88%; overall application development 85%.


## Cancellation-aware texture decoding — 12 December 2026

- **B/G:** PPM inspection now accepts cancellation and checks it while reading the source, parsing pixel samples and counting unique colors.
- **B/G:** DDS decoding checks cancellation between block rows and blocks; TGA decoding checks between pixel batches and RLE packets. DDS/TGA payload reads use bounded 128 KiB chunks with cancellation checks rather than one uninterruptible exact-read call.
- Added a pre-cancelled PPM inspection regression; existing callers remain compatible through an optional token.
- Windows .NET 10 CI run #1014: **289 passed / 0 failed**; WPF application and regression runner both built successfully.
- Estimated progress: A 94%, B 91%, C 92%, D 94%, E 61%, F 38%, G 94%, H 88%; overall application development 85%.

## Additional implementation after CI run #1014 — 12 December 2026

- Current development branch head: `3dc0d49fae5282bd711bb830df8115a7d3253721`.
- **D:** PSARC TOC entries now undergo cross-entry stored-payload overlap validation; adjacent ranges remain valid. Added malformed-overlap and valid-adjacency fixtures.
- **D:** ELF section-name offsets are checked against the selected section-name string-table size. Added valid and malformed fixtures.
- **C/G:** MTL material conversion now supports optional cancellation, checks it during parsing and before atomic output publication, and includes a pre-cancelled regression.
- **A/C/G:** OBJ preparation's MTL texture-map scan now uses a line-by-line reader with cancellation checks rather than `string.Split` allocation.
- Regression source has new checks/fixtures, but **the latest changes have not been built or tested yet**. The last verified Windows .NET 10 run remains #1014 on the preceding revision: 289 passed / 0 failed; both builds succeeded.
- Current documented estimates remain A 94%, B 91%, C 92%, D 94%, E 61%, F 38%, G 94%, H 88%; overall 85%. Reassess after the next verification and implementation pass.


## OBJ preview concave-polygon fix — 12 December 2026

- **A:** OBJ preview previously triangulated every face as a fan, unlike the safer preparation pipeline. Concave faces could therefore create triangles outside the source polygon and visibly fill the notch.
- The preview now routes non-triangular faces through the shared conservative ear clipper; unsafe polygons are skipped with a source-line warning. Triangle faces retain the existing degenerate-triangle diagnostic path.
- Added a concave L-shaped preview regression: expects four triangles and checks their centroids do not land in the concave notch.
- Latest verified CI before this change: commit `c5069b0`, Windows .NET 10 WPF build and regression runner both succeeded. The preview change and its new regression are not yet verified.
- Current implementation estimates remain A 94%, B 91%, C 92%, D 94%, E 61%, F 38%, G 94%, H 88%; overall 85%. These are feature-completion estimates, not test-pass percentages.
- Current branch code/test commit: `b0f0b939ccab9f3a2bd5b372b857229e6da76862`. Documentation update follows separately.


## Latest preview fix verification queue — 12 December 2026

- Current branch includes the concave OBJ preview implementation and regression from commit `b0f0b939ccab9f3a2bd5b372b857229e6da76862`.
- GitHub cancelled the overlapping push/pull-request workflow attempts before restore/build/test began. This is **not** a code failure and is **not** a successful verification.
- No further source changes are being queued in this verification batch; the next completed Windows .NET 10 run should be used to confirm the OBJ preview fix and regression.


## Independent Xenos 3D mip-set untile — 12 December 2026

- **E:** Added Xbox360TextureMip3D descriptors and Untile3DMips for independently stored 3D mip payloads. Each level supplies its own visible dimensions, depth, padded storage height, pitch, byte order and exact source slice.
- Aggregate output is checked before allocation, with the existing per-level output cap, 1–32 level bound and cancellation support.
- Added regression coverage for matching each batch result to individual 3D untile calls, aggregate-budget rejection, empty descriptors and cancellation.
- The method deliberately does not guess packed mip-tail offsets, array/cubemap strides or proprietary container metadata. It requires verified per-level layout data.
- Latest verified Windows .NET 10 CI before this addition: run #1224 on commit 1070255, 338 passed / 0 failed; WPF and regression-runner builds succeeded with 0 warnings and 0 errors. Windows .NET 10 CI run #1225 on commit b66987a verified the addition: 342 passed / 0 failed; WPF and regression-runner builds succeeded. A follow-up snapshots each bounded descriptor list before validation and processing, and strengthens the fixture with distinct source payloads.

## Mip descriptor snapshot hardening — 12 December 2026

- **E/G:** Both 2D and 3D mip-set operations now copy the bounded 1–32 descriptor list into a fixed array before validation and output processing. Both passes therefore use the same descriptor values, rather than re-reading a caller-owned list between preflight and allocation.
- **E/G:** The 3D mip-set regression now supplies different source payloads for the two levels and confirms the outputs remain distinct as well as matching individual untile calls.
- Windows .NET 10 CI run #1227 on commit aaf108d: **342 passed / 0 failed**. WPF and regression-runner builds succeeded with **0 warnings and 0 errors**.

## Mip-chain descriptor consistency checks — 12 December 2026

- **E/G:** 2D and 3D mip-set preflight now rejects dimensions that grow between successive levels and rejects block-size or endian-mode changes within one chain. Equal block dimensions remain permitted because small compressed texel mips can occupy the same number of blocks.
- Added regression checks for growing 2D/3D levels and inconsistent block formats. These checks run before output allocation.
- Latest verified Windows .NET 10 CI before this addition: run #1229 on commit bb3fb7d, 342 passed / 0 failed; both builds succeeded with 0 warnings and 0 errors. The new chain-consistency checks await CI.

## Mip-chain consistency verification — 12 December 2026

- **E/G:** The 2D and 3D mip-set chain checks reject increasing dimensions and changes in block size or endian mode. Regression cases cover both dimensions and block-format consistency.
- Windows .NET 10 CI run #1230 on commit e2d329f: **346 passed / 0 failed**. The WPF application and regression runner both built successfully with **0 warnings and 0 errors**.

## Additional Xenos mip-set negative coverage — 12 December 2026

- **G/E:** Expanded 2D and 3D mip-set regression coverage for null descriptors, non-positive aggregate budgets, truncated source payloads, and endian-mode changes between levels. These cases complement the existing dimension-growth, block-size, aggregate-cap, cancellation and successful-output checks.
- Windows .NET 10 CI run #1235 on commit `8b630d2`: **360 passed / 0 failed**. The WPF application and regression runner both built with **0 warnings and 0 errors**.

## 3D texture resource planning — 12 December 2026

- **E/F:** Added a 3D texture payload estimator for RGBA32, RGB565, Alpha8, BC1, BC2, BC3 and BC5. It computes base-level bytes, a width/height/depth-halved mip chain, compressed partial-block rounding, and configurable allocation alignment.
- **G:** Added regression checks for BC1 block-volume sizing, complete 3D mip-chain sizing, uncompressed RGBA volume sizing, invalid depth, invalid mip count and invalid alignment.
- This remains a planning estimate, not a claim about Xenos tiled volume layout, packed mip tails, runtime residency or an Xbox 360 SDK allocation.
- Windows .NET 10 CI run #1235 on commit `8b630d2` verified the estimator and all new tests: **360 passed / 0 failed**; both builds had **0 warnings and 0 errors**.

## DX10 DDS structural inspection — 12 December 2026

- **B/D:** Compatibility analysis now parses the 20-byte DDS DX10 extension and recognizes BC1, BC2, BC3, BC4, BC5, BC6H and BC7 DXGI block-compressed formats, including their sRGB/signed variants where defined.
- Payload sizing uses the correct 8-byte or 16-byte block size and starts after the full 148-byte DX10 header. DX10 resource dimension, array count, cube flag and alpha-mode reserved bits are validated.
- **G:** Added fixtures for valid DX10 BC1 and BC5 files, truncated extension headers, texture arrays and cubemaps.
- This is structural inspection only; array/cubemap conversion and Xbox-specific tiled/swizzled decoding remain unsupported.
- Structural inspection was verified by Windows .NET 10 CI run #1238: **365 passed / 0 failed**; both builds had **0 warnings and 0 errors**.

## DX10 DDS conversion support — 12 December 2026

- **B:** Extended the DDS decoder to decode DX10 BC1, BC2, BC3 and BC5 (unsigned and signed) by mapping DXGI formats to the existing tested block decoders and using the 148-byte payload offset.
- DX10 resource dimension, array size, cube flag, alpha-mode reserved bits and truncated extension headers are validated before decoding.
- **G:** Added DX10 BC1, BC5 unsigned and BC5 signed conversion regressions. DX10 BC4, BC6H, BC7 and non-block formats remain inspection-only or unsupported for conversion; arrays/cubemaps/volumes and Xbox-specific tiled data remain unsupported.
- Windows .NET 10 CI run #1244: **378 passed / 0 failed**; WPF and regression builds both completed with **0 warnings and 0 errors**.

## DX10 BC4 texture decoding — 12 December 2026

- **B:** Extended the DX10 decoder to BC4 UNORM and SNORM. The single decoded channel is emitted as opaque grayscale for preview/export; signed endpoint normalization uses the existing BC4 channel decoder.
- **G:** Added unsigned and signed DX10 BC4 conversion fixtures and regression checks.
- BC6H/BC7 and non-block DXGI formats remain unsupported for pixel conversion; arrays/cubemaps/volumes and Xbox-specific tiled/swizzled payloads remain unsupported.
- Windows .NET 10 CI run #1239 on commit `832e74e` verified DX10 BC1/BC5 decoding: **368 passed / 0 failed**; both builds had **0 warnings and 0 errors**.
- Windows .NET 10 CI run #1241 on commit `5bb3f83` verified DX10 BC4 unsigned/signed decoding: **370 passed / 0 failed**; both builds had **0 warnings and 0 errors**. Additional BC2/BC3 decode and BC4 grayscale-pixel assertions are being added.

## Aggregate 3D texture-set planning — 12 December 2026

- **E:** Added bounded aggregate planning for multiple 3D textures, including per-resource mip-chain and aligned-allocation totals, aggregate budget-overrun reporting, cancellation, and a 100,000-request safety cap.
- **G:** Added regression coverage for mixed compressed/uncompressed volume sets, aggregate totals, budget overrun, cancellation, invalid budget/alignment and excessive request count.
- Estimates remain logical payload planning only; no Xenos volume tiling, packed mip-tail, slice layout, runtime allocation or residency claim is made.
- CI verification pending.

## Typed combined resource planning and compatibility-report accuracy — 12 December 2026

- **E:** Connected 2D texture-set, 3D texture-set and geometry estimates through a typed unified-memory planning overload. It sums logical 2D/3D texture payloads, aligned geometry allocation and explicitly supplied reserved bytes.
- **G:** Added regression coverage for normal and over-budget combined typed plans.
- **D/H:** Updated compatibility-analysis findings to accurately describe the current DX10 BC1-BC5 pixel decoder, including BC4 grayscale previews, instead of the older legacy-only description.
- The typed planner still reports estimates, not actual Xbox 360 memory availability, Xenos surface layout or runtime residency.
- Latest typed-combination CI verification pending.

## Compatibility dashboard texture-memory breakdown — 12 December 2026

- **H:** Dashboard and HTML export now show aggregate logical mip-chain alternatives for RGBA, BC1, BC2, BC3 and BC5 across inspected textures, alongside the existing PPM-specific figures.
- The display explicitly labels compressed estimates as alternatives, not simultaneous allocations or verified Xbox 360 layouts.
- CI verification pending.

## BC4 resource-memory planning — 12 December 2026

- **B/E:** Added BC4 (single-channel 8-byte 4×4 blocks) to 2D and 3D resource estimates.
- **D/H:** Compatibility reports and dashboard/HTML export now include aggregate BC4 mip-chain estimates alongside RGBA and BC1/2/3/5.
- **G:** Added odd-dimension 2D and 3D BC4 block-rounding regressions.
- BC4 memory figures are logical payload comparisons; they do not imply a particular Xbox 360 GPU format or hardware allocation.
- CI verification pending.

## BC4 report/export regression coverage — 12 December 2026

- **G:** Compatibility-report tests now verify DX10 BC4 asset estimates, aggregate BC4 totals, and BC4 values in HTML/JSON exports.
- **D/H:** The full compatibility report exporter now includes BC4 in aggregate and per-asset compressed-memory comparisons, and its qualification text names BC4 explicitly.
- CI verification pending.

## BC4 DDS mip-count consistency fix — 12 December 2026

- **D/E:** Corrected the BC4 per-asset estimate to use the mip count declared by each DDS, matching BC1/BC2/BC3/BC5 instead of silently estimating a full chain when the source declares fewer levels.
- **G:** Added a two-level BC4 DX10 fixture and regression coverage to verify the source mip count is honored; the existing one-level BC4 expectation remains 8 logical bytes.
- CI run #1254 exposed the initial mip-count mismatch (382 passed / 1 failed). Run #1255 showed the two-mip fixture also needed the DDS COMPLEX/MIPMAP capability bits (383 passed / 1 failed); fixture metadata corrected, verification pending.

## Engine-window BC4 scenario completion — 12 December 2026

- **H/E:** Added BC4 to the Xbox 360 compatibility engine's visible texture-memory breakdown and DDS-only alternative memory scenarios, matching the dashboard and HTML/JSON report.
- Alternative BC4 totals remain logical payload estimates and are not presented as measured Xenos memory use.
- CI verification pending.

## Spreadsheet issue export — 12 December 2026

- **H:** Added a dashboard button to export compatibility findings as UTF-8 CSV for spreadsheet review.
- **G:** Added regression coverage for quoted commas, multiline fields, and spreadsheet-formula-leading values.
- CSV cells are quoted and formula-like leading characters are prefixed to reduce spreadsheet formula-injection risk. All text fields are RFC 4180-style quoted and embedded line breaks are retained.
- CI verification pending.

## DX10 BC4 consistency and compatibility-report CSV — 12 December 2026

- **B/D/E:** Corrected BC4 DDS memory estimates to honor the mip count declared in the source header; BC1–BC5 source-format estimates now use consistent mip-count handling.
- **G:** Added a two-mip DX10 BC4 fixture with required DDS capability flags, and verified the declared mip count is reflected in logical memory totals.
- **H:** Added a dashboard CSV export for issue findings, including RFC-style quoting, multiline fields and neutralization of spreadsheet-formula-leading values.
- **H/E:** Added BC4 to the engine window's compressed-memory comparison and separate DDS-only planning scenario.
- Windows .NET 10 CI run #1259: **385 passed / 0 failed**; WPF application and regression runner both built successfully with **0 warnings / 0 errors**.
- These estimates remain logical payload comparisons; they do not validate Xenos tiling, memory residency or actual console compatibility.


## Package progress reporting and latest verification — 13 December 2026

- H/F: The Asset Browser prepared-package workflow now reports live progress while preparing each OBJ, collecting its dependencies, and committing package files. The UI displays the current model/file stage while retaining cancellation.
- G: Added a synchronous progress recorder and regression coverage proving model, dependency and completion progress are emitted.
- E/B/D/G: Typed 2D/3D texture and geometry planner estimates are validated entry-by-entry before memory aggregation; reserved DX10 DDS resource miscFlag bits are rejected consistently by conversion and compatibility inspection.
- Windows .NET 10 CI run #1334 verified head b2fbd0a16e313f24307654927615b66fe2fc6c1a: both Release builds succeeded with 0 warnings / 0 errors; 426 passed / 0 failed.
- The workflow still creates prepared asset folders and standard DDS outputs only. It does not claim native XPR/XG packaging, Xenos runtime allocation, shader compilation or XEX generation.


## Latest cross-section validation update — 14 December 2026

- **A/B/E/G:** Xenos DDS export now calculates legal mip-chain length using exact integer dimension reduction, with a regression test rejecting repeated levels beyond the dimension-derived chain. Windows .NET 10 CI [#1401](https://github.com/00abdohesham00/application/actions/runs/49183068750) passed both Release builds with **0 warnings / 0 errors** and the existing suite with **427 passed / 0 failed**.
- **C/F/G:** the separate shader-generation branch now validates shader filenames, output size bounds, material shader references, sampler paths/registers, constant vectors and alpha/depth state before publishing a package. Its Windows CI [#102](https://github.com/00abdohesham00/application/actions/runs/49183214244) passed **560 existing regression checks** and **30 shader-package checks**.
- **E/F/G/H:** the separate Xenos desktop-export branch now reopens and verifies every published mip package before reporting success. Its Windows CI [#1402](https://github.com/00abdohesham00/application/actions/runs/49183109181) passed **426 existing regression checks** and **69 Xenos package/verifier checks**.
- These branches remain separate draft pull requests. Their capabilities must be integrated and reviewed before they represent one releasable application. No XPR/XG, XEX, SDK-compiled shader bytecode, protected PS4 decryption or console hardware certification is claimed.

## Latest verified A/F increment — 14 December 2026

- **A:** Mesh quality analysis now parses and retains OBJ vertex positions in double precision end-to-end. This prevents distinct coordinates at large world offsets from collapsing through an intermediate float representation.
- **A:** Degenerate-triangle classification now compares squared area against the square of the largest local edge length, so valid tiny-scale geometry is not rejected merely because its world-unit dimensions are small.
- **F/G:** Prepared-package manifest creation and verification now use filesystem-aware path identity. Case-distinct directories/files remain distinct on case-sensitive filesystems; path overlap checks and self-manifest comparisons use the same host path rules. Manifest ordering uses an ordinal tie-breaker for deterministic output.
- **G:** Added regression cases for large translated coordinates, sub-micrometre duplicate detection at large offsets, tiny-scale valid triangles, and case-distinct package paths on case-sensitive systems.
- Windows .NET 10 CI [#1437](https://github.com/00abdohesham00/application/actions/runs/49186160333) passed both Release builds with **0 warnings / 0 errors** and the regression runner with **429 passed / 0 failed**.
- Scope: these improvements strengthen asset analysis and package inventory correctness; they do not add native XPR/XG output or console runtime validation.

## Latest verified F/G increment — 14 December 2026

- Prepared-package manifest verification now requires a non-default UTC creation timestamp and bounded descriptive metadata.
- The manifest must include a non-empty, bounded limitations list; empty, missing, or oversized declarations are rejected instead of allowing an apparently valid package to omit its qualification scope.
- Added regression checks for default timestamps, missing limitations and oversized limitation entries.
- Windows .NET 10 CI [#1441](https://github.com/00abdohesham00/application/actions/runs/49186808873) passed both Release builds with **0 warnings / 0 errors** and the regression runner with **432 passed / 0 failed**.

## E/F/G — bounded Xenos DDS mip-chain package

- Added bounded forward tiling for plain 2D legacy/DX10 BC1, BC2, BC3 and BC5 DDS resources, for both base levels and complete standard linear mip chains. Cubemaps, arrays, volumes and unsupported formats remain explicitly rejected.
- Added staged no-overwrite publication of an application-defined package with one binary payload per independently tiled mip and a versioned JSON manifest containing layout metadata and SHA-256 hashes.
- Uses Xenos 2D tiled addressing, 32-block pitch alignment, explicit byte-order transform and page-rounded allocation. This does not create packed Xenos mip tails, GPU fetch constants, XPR/XG resources or XEX output.
- Added a platform-neutral test harness for legacy and DX10 formats, odd/non-square dimensions, round trips, invalid DDS metadata, truncation, unsupported resource types, cancellation and package integrity.
- The Windows CI workflow now includes this stacked branch as a pull-request target. Verification is being rerun after rebasing onto the latest A-D development head.

## Rebased branch verification

- Windows .NET 10 CI [#1445](https://github.com/00abdohesham00/application/actions/runs/49187961460) passed both Release builds with **0 warnings / 0 errors** and the regression suite with **432 passed / 0 failed**, and Xenos tiler/package harness **59 passed / 0 failed**.

## E/F/G — strict tiled-mip package verification

- Added a reusable verifier for the application-defined tiled-mip package. It validates the schema/status, supported BC format and block size, exact mip progression, legal mip count, pitch/alignment, consistent endian mode, visible tiled-region coverage, expected payload names, payload lengths, aggregate size and SHA-256 digests.
- It rejects malformed/oversized manifests, missing or reparse-point payloads, path traversal, missing/default timestamps, empty or oversized limitation entries, and modified payload bytes. Hashing is streamed in bounded chunks and honors cancellation.
- The writer applies matching format, pitch, endian, mip-count and allocation checks before publication. This is an integrity check, not a digital signature or Xenos hardware certification.
- The latest rebased code is undergoing Windows .NET 10 CI verification.

## Rebased branch verification

- Windows .NET 10 CI [#1453](https://github.com/00abdohesham00/application/actions/runs/49188304089) passed both Release builds with **0 warnings / 0 errors**, existing regression suite **432 passed / 0 failed**, and Xenos tiler/package/verifier harness **71 passed / 0 failed**.
