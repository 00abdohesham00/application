# File change inventory

## New files

- `PortingStudio/Services/MeshRepairOptimizationService.cs`
- `PortingStudio/Services/MtlMaterialConversionService.cs`
- `PortingStudio/Services/PreparedPackageManifestService.cs`
- `PortingStudio/MeshRepairWindow.xaml`
- `PortingStudio/MeshRepairWindow.xaml.cs`
- `REQUIREMENTS-COVERAGE.md`
- `MODIFIED-FILES.md`

## Modified existing files

- `PortingStudio/Xbox360CompatibilityEngineWindow.xaml` — repair, MTL export and package manifest actions.
- `PortingStudio/Xbox360CompatibilityEngineWindow.xaml.cs` — selection wiring, repair-window launch, material export, package manifest generation, texture memory/read-back summary.
- `PortingStudio/Services/TextureConversionService.cs` — read-back decode/dimension validation, RGBA/mip estimates and enriched conversion log.
- `Tests/Program.cs` — regression coverage for repair, optimization, material conversion and package manifest behavior.
- `README.md` — updated workflows and limitations.
- `CHANGELOG.md` — this increment's implementation record.
- `BUILD-STATUS.md` — actual command outcomes and static checks.
- `DEVELOPER-HANDOFF.md` — architecture and next steps.
- `Install-UpdatedProject.ps1` — copies the requirements coverage document into the working copy.

All other application source files and demo assets from the supplied Advanced archive are retained in the package.


## Codex continuation

### Created
- `PortingStudio/Services/PreparedAssetPackageBuilder.cs` — multi-model dependency-closed package orchestration with staging, hash deduplication, safe commit and rollback.

### Modified
- `PortingStudio/Xbox360CompatibilityEngineWindow.xaml` — added the dependency-closed package action.
- `PortingStudio/Xbox360CompatibilityEngineWindow.xaml.cs` — integrated package build, manifest creation and output revalidation.
- `Tests/Program.cs` — added package closure, source safety, output safety, path boundary and shared dependency tests.
- `README.md`, `CHANGELOG.md`, `BUILD-STATUS.md`, `DEVELOPER-HANDOFF.md`, `REQUIREMENTS-COVERAGE.md` — updated implementation and verification status.
- `CODEX-CONTINUATION-REPORT.md` — source boundary, changes, verification and handoff.


## Part A hardening — 10 December 2026

- Modified `PortingStudio/Services/MtlMaterialConversionService.cs` — project-root texture containment, reparse-point checks, and bounded MTL input handling.
- Modified `PortingStudio/Xbox360CompatibilityEngineWindow.xaml.cs` — pass the scanned project root to material conversion.
- Modified `Tests/Program.cs` — positive in-project relative texture and negative traversal regression cases.
- Modified `.github/workflows/dotnet.yml` — run regression tests with the supplied demo project path.
- Updated `README.md`, `CHANGELOG.md`, `BUILD-STATUS.md`, and `REQUIREMENTS-COVERAGE.md` with implementation and verified 151-check CI status.

- Extended `PortingStudio/Services/MtlMaterialConversionService.cs` and `Tests/Program.cs` to preserve and verify Wavefront `Ni`, `Tf` and `sharpness` properties.


## Part A hardening — PBR materials and bounded packages

- Modified `PortingStudio/Services/MtlMaterialConversionService.cs` — added PBR roughness/metallic values and PBR texture-map references.
- Modified `PortingStudio/Services/PreparedAssetPackageBuilder.cs` — bounded model count, unique file count, aggregate bytes, triangle count and warnings.
- Modified `Tests/Program.cs` — PBR material/map coverage and package model-count limit regression.
- Updated `README.md`, `PART-A-3D-MODEL-CONVERSION.md`, `CHANGELOG.md`, `BUILD-STATUS.md` and `REQUIREMENTS-COVERAGE.md`.
- Windows .NET 10 CI verified: Release build passed; 153 regression checks passed, 0 failed at `236d8bb4`.


## Feature-aware simplification — 10 December 2026

- Modified `PortingStudio/Services/MeshRepairOptimizationService.cs` — added adjacency/normal-based protection of open boundaries, non-manifold edges and sharp-edge vertices during spatial clustering.
- Modified `PortingStudio/MeshRepairWindow.xaml` and `.xaml.cs` — added a default-enabled feature-preservation option and passed it into the repair service.
- Modified `Tests/Program.cs` — added open-boundary and closed sharp-edge regression fixtures.
- Updated `README.md`, `PART-A-3D-MODEL-CONVERSION.md`, `CHANGELOG.md`, `BUILD-STATUS.md` and `REQUIREMENTS-COVERAGE.md`.
- Windows .NET 10 CI verified: WPF Release build passed; 155 regression checks passed, 0 failed at `272a5618`.


## Mesh repair cancellation responsiveness

- Modified `PortingStudio/Services/MeshRepairOptimizationService.cs` — added cancellation checks before work and during vertex clustering, feature-edge finalization and output serialization.
- CI verification for this increment is pending.


## Raster texture import and conversion UI

- Modified `PortingStudio/Services/TextureConversionService.cs` — added PNG, BMP, JPEG and TIFF source decoding, pre-decode dimension checks, file/pixel safety limits and malformed-image handling.
- Modified `PortingStudio/MainWindow.xaml` and `PortingStudio/MainWindow.xaml.cs` — added a multi-file Convert Textures to PNG workflow with a separate output-folder selection.
- Modified `Tests/Program.cs` — added raster-source round-trip and malformed-image regression checks.
- Updated `README.md`, `CHANGELOG.md`, `BUILD-STATUS.md`, `REQUIREMENTS-COVERAGE.md` and `PART-A-3D-MODEL-CONVERSION.md`.
- Windows .NET 10 CI verified: WPF Release build passed; 160 regression checks passed, 0 failed at `737eb5e6`; the subsequent output-folder default change passed at `29bbeff3`.


## Main-window prepared package and integrity verification

- Modified `PortingStudio/MainWindow.xaml` — added the **Build Prepared Package** toolbar action.
- Modified `PortingStudio/MainWindow.xaml.cs` — connected multi-model selection, dependency-closed package generation, SHA-256 manifest creation and immediate verification.
- Modified `PortingStudio/Services/PreparedPackageManifestService.cs` — added bounded package manifest verification for safe paths, missing/extra files, sizes and SHA-256 content.
- Modified `Tests/Program.cs` — added valid-package, tamper-detection and unexpected-file regression checks.
- Windows .NET 10 CI verified the WPF Release build with 0 warnings and 165 regression checks at `36d631f7`, including the follow-up safety hardening.


- Modified `PortingStudio/MainWindow.xaml.cs` — corrected the multi-format preview details to use the decoded bitmap dimensions rather than the removed PPM-only inspection report.
- CI for the corrected preview is pending.


- Modified `PortingStudio/MainWindow.xaml.cs` — added post-package compatibility analysis and included JSON/HTML validation reports in the package before manifest generation and integrity verification.
- Windows .NET 10 CI verified at `28933da6`: WPF Release build passed with 0 warnings; 165 regression checks passed.


## MTL compatibility and prepared-package evidence

- Modified PortingStudio/Services/CompatibilityAnalyzer.cs — aligned recognized MTL properties and texture maps with the engine-neutral material exporter.
- Modified PortingStudio/Services/MtlMaterialConversionService.cs — added map_Ns texture-reference preservation.
- Modified PortingStudio/MainWindow.xaml.cs — package output now includes JSON/HTML validation reports and a preparation-warning log before manifest hashing.
- Modified Tests/Program.cs — added an integrated PBR material/dependency-analysis fixture.
- Windows .NET 10 CI: 166 regression checks passed, 0 failed at f948b169, with 0 build warnings.


## DDS decoding, preview and PS4 package metadata — 10 December 2026

### New files
- `PortingStudio/Services/Ps4PkgHeaderInspector.cs` — bounded, read-only PS4 PKG header and entry-table metadata inspection.
- `PortingStudio/Services/DdsBc1Decoder.cs` — conventional linear BC1/DXT1 top-mip decoder.
- `PortingStudio/Services/DdsBc23Decoder.cs` — conventional linear BC2/DXT3 and BC3/DXT5 top-mip decoder.
- `RESEARCH-XBOX360-TEXTURE-LAYOUT.md` — research notes and evidence gates for Xenos layout normalization.

### Modified files
- `PortingStudio/Services/TtGamesGameAnalyzer.cs` — inventories and summarizes PS4 PKG header metadata.
- `PortingStudio/Services/TextureConversionService.cs` — supports PNG export from supported BC1/BC2/BC3 DDS top mips.
- `PortingStudio/MainWindow.xaml` and `PortingStudio/MainWindow.xaml.cs` — accept DDS selection, preview BC1/BC2/BC3 and include DDS in the conversion picker.
- `Tests/Program.cs` — synthetic PKG, BC decoder and DDS-to-PNG regression fixtures.
- `README.md`, `A-G-IMPLEMENTATION-ROADMAP.md` — updated supported formats, limitations, research gates and CI status.
- Windows .NET 10 CI verified at `f66488d5`: WPF Release build succeeded with 0 warnings and 0 errors; 268 regression checks passed, 0 failed (run [48644606842](https://github.com/00abdohesham00/application/actions/runs/48644606842)).


## BC4/BC5 decode and conversion expansion — 10 December 2026

- Added `PortingStudio/Services/DdsBc45Decoder.cs` for conventional BC4/BC5 UNORM and DXGI SNORM top-mip decode.
- Updated `DdsTextureInspector.cs` to preserve signedness in format labels.
- Updated selected-texture preview and `TextureConversionService.cs` for BC4/BC5 PNG export.
- Added ATI1/ATI2 and DXGI BC4_SNORM/BC5_SNORM synthetic fixtures for channel decode and PNG round-trip checks.


- Updated `DdsBc45Decoder.cs` to decode DXGI BC4_SNORM and BC5_SNORM, including signed interpolation and normalized display values.
- Updated texture workspace guidance, Part B roadmap and README to include BC4/BC5 UNORM/SNORM.

- Corrected Windows .NET 10 CI run 572 at `79c736a2`: WPF Release build succeeded with 0 warnings/errors; 276 regression checks passed, 0 failed (run [48646046413](https://github.com/00abdohesham00/application/actions/runs/48646046413)).

## Legacy signed BC4S/BC5S texture support

- Modified `PortingStudio/Services/DdsTextureInspector.cs` — recognize legacy `BC4S` and `BC5S` FourCC identifiers as BC4_SNORM and BC5_SNORM.
- Modified `Tests/Program.cs` — add synthetic inspection, decode and validated PNG-export coverage for both legacy signed formats.
- Updated `README.md` and `A-G-IMPLEMENTATION-ROADMAP.md` with format scope and limitations.
- Windows CI verification is pending for this increment.

## PARAM.SFO and DDS format-boundary increment

- Added `PortingStudio/Services/Ps4SfoInspector.cs` — bounded read-only parser for standalone PARAM.SFO string, integer and binary metadata.
- Modified `PortingStudio/Services/TtGamesGameAnalyzer.cs` — discover, inspect and summarize up to 256 standalone SFO files per scan.
- Modified `Tests/Program.cs` — add SFO typed-value, malformed-range and analyzer-integration fixtures; add explicit BC6H/BC7 decoder-boundary checks.
- Updated `README.md` and `A-G-IMPLEMENTATION-ROADMAP.md` with behavior and limitations.
- Windows CI verification pending.

## Format-aware texture storage estimation
- Added `PortingStudio/Services/TextureStorageEstimator.cs` — bounded per-mip linear payload estimates for RGBA8 and BC1/BC2/BC3/BC4/BC5; block dimensions round up at every mip and invalid mip counts/formats are rejected.
- Added synthetic regression checks for odd-sized BC1 dimensions, BC3 block sizes, tiny BC4 textures, RGBA8 mip chains, Xenos limitation labeling and impossible mip counts.

- Modified `PortingStudio/MainWindow.xaml` and `PortingStudio/MainWindow.xaml.cs` — add selected-texture linear storage estimate workflow with explicit 2D/format validation and per-mip output.
- Modified `PortingStudio/Services/TextureStorageEstimator.cs` — add RGB8 payload accounting for PPM sources.
- Modified `Tests/Program.cs` — verify exact RGB8 payload size for a synthetic PPM-sized texture.
- Modified `README.md` and `A-G-IMPLEMENTATION-ROADMAP.md` — document the integrated workflow and its Xenos limitations.

- Modified `PortingStudio/Services/Ps4PkgHeaderInspector.cs` — reject non-empty PKG entry tables that overlap the fixed 0x5A0-byte header.
- Modified `Tests/Program.cs` — add malformed entry-table overlap regression coverage.

- Modified `PortingStudio/Services/MeshTopologyAnalyzer.cs` — count disconnected triangle components and report multi-island topology.
- Modified `PortingStudio/MainWindow.MeshTopology.cs` — display component count in the UI, TXT report and CSV export.
- Modified `Tests/Program.cs` — add a synthetic two-component mesh regression fixture.

- Verified Windows CI run `48652555807`: WPF Release build succeeded; **297 regression checks passed, 0 failed** after connected-component diagnostics.

- Modified `PortingStudio/Services/Ps4PkgHeaderInspector.cs` — detect entry payload ranges outside the package or overlapping fixed header/entry-table metadata.
- Modified `Tests/Program.cs` — add synthetic PKG entry payload overlap fixtures for the fixed header and entry table.

- Modified `PortingStudio/Services/MaterialShaderFeatureAnalyzer.cs` — include map_d-only cutout materials in transparency-user counts.
- Modified `Tests/Program.cs` — add alpha-map-only material transparency regression coverage.

- Modified `PortingStudio/Services/MaterialShaderFeatureAnalyzer.cs` — include PBR texture maps in material summary counts.
- Modified `Tests/Program.cs` — add ORM-only material summary regression coverage.

- Modified `PortingStudio/Services/MaterialShaderFeatureAnalyzer.cs` — count alpha/PBR texture-only materials and recognize diffuse-map-only materials.
- Modified `Tests/Program.cs` — add map_d-only, ORM-only and map_Kd-only material regression fixtures.

- Modified `PortingStudio/Services/MeshTopologyAnalyzer.cs` — preserve source vertex identity when counting used/isolated vertices; remove coordinate-based unioning.
- Modified `Tests/Program.cs` — add regression coverage for an unused vertex sharing coordinates with a used vertex.

- Modified `PortingStudio/Services/MeshTopologyAnalyzer.cs` — apply the production loader's 8 MiB line-length ceiling to both topology source scans.
- Modified `Tests/Program.cs` — add an oversized OBJ line regression fixture.

- Modified `PortingStudio/Services/Ps4SfoInspector.cs` — decode SFO keys and string values using strict UTF-8 and reject malformed sequences.
- Modified `Tests/Program.cs` — add malformed UTF-8 SFO value regression coverage.

- Modified `Tests/Program.cs` — add a duplicate-key PARAM.SFO fixture verifying warning and deterministic first-value lookup.

- Modified `Tests/Program.cs` — add malformed UTF-8 SFO key and duplicate-key regression fixtures.

- Modified `PortingStudio/Services/ObjMeshLoader.cs` — normalize finite non-zero homogeneous vertex weights while preserving extended vertex-color xyz values.
- Modified `Tests/Program.cs` — add mixed homogeneous and vertex-color OBJ regression coverage.

- Modified `PortingStudio/Services/MeshRepairOptimizationService.cs` — normalize homogeneous coordinates during repair analysis while preserving weighted source records.
- Modified `Tests/Program.cs` — add homogeneous OBJ repair and loader read-back regression coverage.

- Modified `PortingStudio/Services/MeshTopologyAnalyzer.cs` — normalize homogeneous source positions in both topology scans and keep face-index accounting aligned with the importer.
- Modified `Tests/Program.cs` — add weighted-versus-Cartesian zero-length edge regression coverage.

- Modified `Tests/Program.cs` — add homogeneous-coordinate duplicate-position regression coverage for mesh quality analysis.


## OBJ material map-option validation — 11 December 2026

- Modified `PortingStudio/Services/ObjMaterialLoader.cs` — reject unsupported map switches rather than silently consuming one following token.
- Modified `Tests/Program.cs` — add negative unknown-switch and positive supported-switch/quoted-path tests.


## Scale-safe mesh repair welding — 11 December 2026

- Modified `PortingStudio/Services/MeshRepairOptimizationService.cs` — use scale-normalized distance comparisons and stable bounding-box diagonal calculation for duplicate welding.
- Modified `Tests/Program.cs` — add tiny/huge coordinate tolerance regression fixtures.

- Modified `Tests/Program.cs` — add tiny/huge model fixtures proving the default scale-relative welding tolerance remains active at extreme magnitudes.


## MTL option and halo semantics hardening — 11 December 2026

- Modified `PortingStudio/Services/ObjMaterialLoader.cs` — validate supported MTL map option arguments and retain `d -halo` independently from constant opacity.
- Modified `Tests/Program.cs` — add malformed-option and halo-semantics regression tests in an isolated temporary material project.

- Modified `PortingStudio/Services/ObjMaterialLoader.cs` — reject unterminated quoted texture-map paths.
- Modified `Tests/Program.cs` — add malformed quoted-path regression coverage.


## Homogeneous OBJ vertices with RGB extensions — 11 December 2026

- Modified `PortingStudio/Services/ObjMeshLoader.cs`, `MeshRepairOptimizationService.cs`, `MeshTopologyAnalyzer.cs`, and `MeshQualityAnalyzer.cs` — normalize homogeneous xyz/w when trailing RGB color components are also present.
- Modified `Tests/Program.cs` — add weighted-RGB regression coverage across import, repair, topology and quality analysis.


## Duplicate MTL material definitions — 11 December 2026

- Modified `PortingStudio/Services/MtlMaterialConversionService.cs` — warn on case-insensitive duplicate material names and replace earlier definitions with the later one.
- Modified `Tests/Program.cs` — add duplicate-name regression coverage for warning and final property values.


## Material feature-analysis count accuracy — 11 December 2026

- Modified `PortingStudio/Services/MaterialShaderFeatureAnalyzer.cs` — count only non-null materials actually analyzed.
- Modified `Tests/Program.cs` — add null-entry count regression coverage.


## MTL duplicate lookup performance — 11 December 2026

- Modified `PortingStudio/Services/MtlMaterialConversionService.cs` — add a case-insensitive name-to-index dictionary for constant-time duplicate material replacement.


## Mesh repair bounds scan optimization — 11 December 2026

- Modified `PortingStudio/Services/MeshRepairOptimizationService.cs` — calculate valid vertex count and bounding-box extrema in a single pass before deriving the scale-safe diagonal.


## DAT/HDR path reparse-point hardening — 11 December 2026

- Modified `PortingStudio/Services/TtGamesDatHeaderInspector.cs` — reject symbolic links/reparse points in all existing path components before reading DAT/HDR metadata.
- Modified `Tests/Program.cs` — add conditional parent-directory symlink rejection coverage.


## Shared PS4/TT Games path safety — 11 December 2026

- Modified `PortingStudio/Services/TtGamesDatHeaderInspector.cs` — host the shared `FileSystemPathSafety` path-component guard.
- Modified `PortingStudio/Services/Ps4SfoInspector.cs` and `Ps4PkgHeaderInspector.cs` — reject reparse points in parent path components as well as the selected file.
- Modified `Tests/Program.cs` — extend conditional symlink-parent tests across DAT, SFO and PKG inspectors.

- Created `PortingStudio/Services/FileSystemPathSafety.cs` — shared reparse-point path-component validation used by DAT/HDR, SFO and PKG inspectors.
- Modified `PortingStudio/Services/TtGamesDatHeaderInspector.cs` — moved the shared guard into its dedicated service file.


## MTL converter quote validation — 11 December 2026

- Modified `PortingStudio/Services/MtlMaterialConversionService.cs` — replace regex token splitting with a quote-aware tokenizer that rejects unterminated quoted lines.
- Modified `Tests/Program.cs` — add malformed quoted texture reference regression coverage.


## Atomic MTL manifest output — 11 December 2026

- Modified `PortingStudio/Services/MtlMaterialConversionService.cs` — reject reparse-point output directories and write manifests through a flushed same-directory temporary file followed by a no-overwrite move.
- Modified `Tests/Program.cs` — extend conditional symlink output-path regression coverage.


## Xenos 2D texture untile and endian primitives — 11 December 2026

- Created `PortingStudio/Services/Xbox360TextureTiling.cs` — add bounded Xenos 2D block-address calculation and padded-surface untile-to-linear conversion, including format-dependent address periods.
- Created `PortingStudio/Services/Xbox360TextureEndian.cs` — add NONE, 8-in-16, 8-in-32 and 16-in-32 byte-lane transforms.
- Modified `Tests/Program.cs` — test address bijection/bounds for 1/2/4/8/16-byte blocks, multi-tile surfaces, synthetic untile output, truncated data, invalid pitch, and all endian modes.
- Modified `README.md` and `RESEARCH-NOTES-A-D.md` — document the implemented primitives, technical references and limitations.

- Created `PortingStudio/Services/Xbox360TextureSurfaceConverter.cs` — add a typed 2D Xenos surface descriptor and compose explicit untile/endian conversion stages.
- Modified `Tests/Program.cs` — add an end-to-end synthetic surface conversion composition test.

- Modified `PortingStudio/Services/Xbox360TextureTiling.cs` — align padded pitch and height validation to the correct 128/64/32-block period for 1/2/4+-byte elements.
- Modified `Tests/Program.cs` — add low-bit-depth 1-byte and 2-byte untile fixtures to verify the larger pitch/height periods.

- Modified `PortingStudio/Services/Xbox360TextureTiling.cs` — clarify format-specific padded extents in API documentation and remove obsolete constant.
- Modified `Tests/Program.cs` — add invalid endian-mode, unsupported block-size and undersized-pitch rejection tests.

- Modified `PortingStudio/Services/Xbox360TextureTiling.cs` — correct 2D storage pitch validation to the documented 32-block alignment, retain separate address periods, and validate actual interleaved source addresses instead of assuming pitch × height is the allocation extent.
- Modified `Tests/Program.cs` — test 1-/2-byte elements at 32-block pitch and reject undersized source allocations based on computed addresses.
- Modified `README.md` and `RESEARCH-NOTES-A-D.md` — document the distinction between address periods, storage alignment and actual source allocation extent.

- Modified `PortingStudio/Services/Xbox360TextureTiling.cs` and `Xbox360TextureSurfaceConverter.cs` — add cancellation-token support through the Xenos untile/conversion loops.
- Modified `Tests/Program.cs` — verify a pre-cancelled Xenos surface conversion stops before processing.
- Modified `README.md` and `RESEARCH-NOTES-A-D.md` — document cancellable conversion behavior.

- Modified `PortingStudio/Services/Xbox360TextureEndian.cs` — add cancellation checks while applying endian byte-lane transformations.
- Modified `PortingStudio/Services/Xbox360TextureSurfaceConverter.cs` — reject undefined endian descriptor values before untile work and propagate cancellation into endian conversion.
- Modified `Tests/Program.cs` — test endian-stage cancellation and early rejection of invalid descriptor modes.
- Modified `README.md` and `RESEARCH-NOTES-A-D.md` — document cancellation and descriptor validation.

- Modified `Tests/Program.cs` — expand multi-macro-tile address bijection/bounds checks across all supported 1/2/4/8/16-byte block sizes.

- Created `PortingStudio/Services/Xbox360Texture3DTiling.cs` — implement bounded 3D Xenos tiled address calculation and volume untile with cancellation and actual source-address validation.
- Modified `PortingStudio/Services/Xbox360TextureSurfaceConverter.cs` — add a typed 3D descriptor and composed volume untile/endian conversion.
- Modified `Tests/Program.cs` — test 3D address periods, bijection/bounds, synthetic volume round-trip, composed conversion and truncated input.
- Modified `README.md`, `RESEARCH-NOTES-A-D.md` and `BUILD-STATUS.md` — document the 3D path, evidence and limitations.

- Modified `Tests/Program.cs` — verify cancellation is honored by the 3D Xenos volume untile path.

- Modified `PortingStudio/Services/Xbox360Texture3DTiling.cs` — fix bank/pipe bitwise arithmetic to use consistent integer widths.
- Modified `Tests/Program.cs` — correct the 2D truncation fixture to provide less data than the logical surface actually references.

- Modified `PortingStudio/Services/Xbox360Texture3DTiling.cs` — bound 3D width/height coordinates to 2048 blocks and depth to 1024 as a conservative safety limit.
- Modified `RESEARCH-NOTES-A-D.md` — clarify the 3D coordinate limit is a safety cap, not format-specific validation.

- Modified `Tests/Program.cs` — expand the synthetic Xenos 3D volume round-trip across X/Y/Z macro-tile boundaries and use a four-slice-aligned fixture.
