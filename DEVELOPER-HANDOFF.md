# Developer handoff — current Advanced increment

## Architecture retained

- WPF app: `PortingStudio/` targeting `net10.0-windows`.
- Existing main window partial classes, 3D viewer, asset browser, compatibility analyzer/dashboard, OBJ/MTL/PPM inspection and exporters remain present.
- New independent services live under `PortingStudio/Services/`; UI is in `MeshRepairWindow.xaml` and existing compatibility engine workspace.
- Regression runner remains a custom console project in `Tests/Program.cs` referencing the WPF project.

## New implementation

1. `MeshRepairOptimizationService`
   - Resolves positive and negative OBJ vertex indices using declaration counts at each face line.
   - Welds positions within a configurable Euclidean tolerance.
   - Optionally performs deterministic spatial vertex clustering for quality levels below 100%.
   - Removes unused positions and degenerate triangles.
   - Fan-triangulates polygons.
   - Propagates local winding constraints across manifold edges shared by exactly two triangles.
   - Preserves UV/normal declarations, face-corner references and object/group/material directives.
   - Writes only to a new output file and rejects an existing output or source overwrite.
   - Limit: output MTL/texture references are not copied/rebased by the repair operation. Use the separate OBJ preparation pipeline and inspect the resulting dependency layout.
2. `MeshRepairWindow`
   - Selects output path, repair toggles, quality slider and presets; displays before/after statistics and warnings.
3. `MtlMaterialConversionService`
   - Exports common MTL fields and texture dependency status to engine-neutral JSON. No platform shader conversion.
4. `TextureConversionService`
   - Performs a read-back decode/dimension check after conversion and reports explicit RGBA base/mip estimates.
5. `PreparedPackageManifestService`
   - Generates a SHA-256 inventory manifest for a prepared folder, clearly disclaimed as non-executable.

## Validation added

Regression assertions now cover repair output isolation, duplicate welding, degenerate removal, unused vertex removal, UV/normal/section retention, valid reparsing, local winding repair, overwrite prevention, negative index resolution, approximate clustering, material manifest export and package manifest hashing/safety.

The test source currently has 84 `Check(...)` assertions after the package-builder additions. The user reported a local baseline of 82 passed / 0 failed, but that exact local source tree was not available here. No current test result is claimed because this environment has no `dotnet` executable.

## Known limitations / next work

- Build and run on Windows with .NET 10; resolve any compile/runtime issues before release.
- Integrate the mesh repair output directly into the dependency-closed package workflow; the current package builder accepts original OBJ paths and uses the existing OBJ preparation service. A repaired OBJ can still be prepared separately through the existing workflow.
- Replace spatial clustering with optional feature-aware edge-collapse/quadric-error simplification if quality-preserving reduction is required.
- Add seam-aware welding options and explicit UV/hard-normal boundary protection.
- Add texture conversion support for additional source formats only when decoders are actually implemented; console-specific formats require a legitimate SDK/toolchain.
- Extend material translation only with a documented target material/shader representation.
- Expand package validation to verify semantic references after copying and optionally emit normalized dependency graph reports. The current manifest remains an inventory/checksum manifest; it does not certify semantic correctness or console compatibility.
- Xbox 360 executable generation and hardware validation remain outside the current implementation.


## Latest continuation: dependency-closed package builder

The latest source adds `PreparedAssetPackageBuilder`, integrated into the Xbox 360 Compatibility Engine window. Select an OBJ and choose **Build dependency-closed package**. The builder runs existing OBJ triangulation/dependency-copy logic in isolated temporary folders, merges the outputs while deduplicating identical shared dependencies by SHA-256, rejects path escape/reparse points/non-empty output directories, and rolls back newly copied files if a commit fails. It then creates the existing package manifest and invokes the existing output revalidation workflow.

The UI supports multi-selection (Ctrl/Shift) and the service accepts an enumerable of OBJ paths. The regression fixture exercises two models sharing one MTL and texture. No Xbox 360 SDK packaging or XEX generation is present.


## 11 December 2026 follow-up

Mesh repair now detects contradictory winding constraints encountered while propagating orientation through manifold triangle adjacency and emits a warning instead of silently treating the region as consistently orientable. One regression assertion covers a repairable manifold pair. The runner contains 85 source assertions; these have not been executed in this environment.


## Texture conversion follow-up — 11 December 2026

Texture conversion now decodes PPM, PNG, JPEG, BMP and TIFF source files, applies dimension/pixel/file-size limits, normalizes decoded raster frames to RGB24, and retains read-back validation of outputs. DDS/TGA remain explicit unsupported formats pending dedicated decoders and console-specific texture layout work. Two source-level regression assertions were added; Windows execution is still required.


## Material conversion follow-up — 11 December 2026

The MTL intermediate manifest now preserves `Ni` as `OpticalDensity` and warns on malformed values rather than silently dropping them. A regression assertion covers `Ni 1.45`. This does not implement Xbox 360 shader compilation or material binary output. Build/test execution remains pending on Windows.


## A–C follow-up — 11 December 2026

Latest A–C implementation status: OBJ ear clipping uses scale-aware tolerances and rejects projected self-intersections and zero-length edges before triangulation. TGA decoding supports uncompressed 8-bit grayscale and 24/32-bit true-color, including origin flags and descriptor-aware alpha; RLE and color-mapped TGA are intentionally rejected. MTL conversion validates positive `Ni`, `illum` values 0–10, and warns when `d`/`Tr` are clamped. Regression cases cover concave/crossed OBJ faces, TGA alpha/grayscale/RLE rejection, and MTL ranges. The regression source currently contains 97 assertions; this is not a pass count. Run the full Windows/.NET 10 build and regression suite before merge. These details supersede earlier notes describing TGA as wholly unsupported.

Raster conversion normalizes decoded images to BGRA32 to retain alpha where the selected output format supports it. MTL parsing now warns on malformed color vectors, invalid/negative `Ns`, and malformed `d`/`Tr` opacity values. Regression source contains 90 assertion calls, including transparent PNG and malformed MTL cases; execute on Windows before merge.


## A–C follow-up — 11 December 2026

OBJ preparation now attempts planar concave polygon ear clipping using a dominant-axis 2D projection and Newell normal. Face-corner tokens are preserved so independent UV/normal indices remain attached. Failed/unsafe clipping uses the existing fan fallback with an explicit warning. MTL vector parsing now rejects malformed numeric components. A concave polygon regression assertion was added; run the 91-call regression suite and Windows/.NET 10 build before merging.


## A–D continuation — 11 December 2026

The latest continuation skips self-intersecting OBJ polygons instead of generating invalid triangles, and tests UV/normal corner-reference preservation in concave triangulation. TGA decoding and compatibility inspection now validate origin/alpha metadata, interleaving flags, dimensions and payload bounds for supported uncompressed variants. PS4-oriented scanning recognizes PKG/PSARC/PFS/SDAT container extensions and validates PARAM.SFO header/index/key/data bounds while surfacing selected metadata strings. Container extensions are only inventory hints: no proprietary package extraction/decryption is implemented. The regression source contains 105 assertions, not verified passes. Run the Windows/.NET 10 build and suite before merging.

C follow-up: common MTL PBR extension properties `Pr`/`Pm` and `map_Pr`/`map_Pm` are now retained in the engine-neutral manifest. Roughness/metallic values are bounded to [0, 1] with warnings when clamped. The updated regression source contains 107 assertions (not verified passes).

A follow-up: degenerate OBJ polygons with zero-length edges or a degenerate final triangle are now rejected and preserved as comments, not emitted as active triangles. A regression fixture covers this behavior. The regression source now contains 108 assertions, not verified passes.

C follow-up: the compatibility analyzer's supported MTL command list now matches the engine-neutral converter for PBR roughness/metallic values and their texture maps, preventing false unverified-property findings. The regression source contains 109 assertions (not verified passes).

D follow-up: regression coverage now includes a PARAM.SFO file with invalid table offsets, verifying that out-of-range metadata structures are rejected. The source now contains 110 assertions (not verified passes).


CI note: the first Windows .NET 10 workflow run restored successfully but failed at compile time because SFO inspection returned IReadOnlyList<string> while AssetValidationResult.Notes requires List<string>. Fixed by assigning details.ToList() in commit 9ba927b. A fresh run for the corrected latest revision has not yet been observed; do not treat the old run as a pass.

D/reporting follow-up: the previous Windows regression run built both projects cleanly but reported 104 passing and two failing TGA analyzer assertions. The assertions use canonical `Textures/...` project-relative paths while Windows scanning had emitted backslash-separated paths. Scanner output now normalizes separators to `/`; a fresh Windows CI run is required to verify the correction.

B follow-up: a 24-bit bottom-right-origin TGA fixture now checks the decoded pixel order, complementing the existing 32-bit alpha and grayscale fixtures. Source assertion count is 111; execution is pending.

Latest verification: Windows .NET 10 CI passed application and regression-runner Release builds with 0 warnings and 0 errors, then reported 107 passed / 0 failed. The source has 111 Check call sites; 107 were exercised by this run's configured path. The portable asset-path fix resolved the previous TGA report lookup failures.

A follow-up: the concave OBJ regression now runs in both original and reversed face order and verifies that each emitted triangle preserves the corresponding winding direction. Source assertion count is 112; the next Windows CI run is pending.

D follow-up: PARAM.SFO validation now has a regression fixture for a string entry whose data length exceeds its allocated block. The source contains 113 assertions; the next Windows CI run must verify it.

D follow-up: PARAM.SFO structural inspection now validates known PSF field-format tags (binary, UTF-8 string, and 32-bit integer), requires four-byte integer payloads, and rejects malformed UTF-8 in inspected strings/keys. Two regression assertions were added; source count is 115 pending CI execution.

C follow-up: MTL conversion now offers `Convert(mtlPath, outputJsonPath, assetRoot)` for safe cross-folder dependency resolution. Relative paths must stay inside the supplied project root; absolute external paths and traversal outside the root are warned and left unresolved. The legacy two-argument overload confines resolution to the MTL's own directory. Two new regression checks await CI.
