# Developer handoff — PS4-to-Xbox 360 Porting Studio

## Current verified state

- WPF application targets .NET 10 on Windows.
- Active development branch: `part-a-development`.
- Latest verified code commit: `f948b169cc3cc935d0f2ee39a524b68af974668c`.
- Windows GitHub Actions run: `48605566658`.
- WPF Release build: **passed, 0 warnings, 0 errors**.
- Custom regression runner: **166 passed, 0 failed**, including the supplied `DemoAssets/PortingStudioDemoGame`.
- Documentation commits may be newer than the verified code commit. Later documentation-only updates do not change the verified application source.

The CI result confirms compilation and regression behavior on a Windows runner. It does not replace a local visual walkthrough or testing with the user's own game assets.

## Architecture and implemented workflows

### Asset discovery and compatibility analysis
- Recursive project scanning, asset inventory, search/filter, JSON scan report, compatibility profiles, structural issue reporting and JSON/HTML compatibility exports.
- Compatibility scores and Xbox 360-oriented limits are planning heuristics, not official hardware certification.

### OBJ geometry
- OBJ parsing with positive/negative indices, material-separated meshes, UVs and normals.
- Projected ear-clipping for validated simple concave polygons; invalid, duplicate-corner and self-intersecting faces are rejected with warnings.
- Mesh topology and quality diagnostics include boundary/non-manifold edges, duplicate faces/positions, isolated vertices, degenerate triangles and inconsistent winding.
- Non-destructive OBJ repair supports duplicate-position welding, unused-vertex and degenerate-triangle removal, local winding consistency, and optional deterministic spatial-cluster simplification.
- Feature-aware simplification protects open-boundary, non-manifold and sharp-edge vertices (45-degree adjacent-normal threshold) when enabled. It is not QEM/edge-collapse decimation.
- Repair checks cancellation during long processing and writes output separately.

### Intermediate geometry export
- PSMB v1 exporter/reader with material-separated submeshes, finite float32 position/normal/UV records, 16-bit indices, partitioning, coordinate transforms and strict read-back validation.
- PSMB is an engine-neutral intermediate container, not an Xbox 360-native GPU resource.

### Materials and textures
- MTL-to-JSON material descriptions preserve common legacy properties, optical density, transmission filters, sharpness, PBR roughness/metallic values and texture-map references. Porting Studio MTL extensions carry alpha mode/cutoff and double-sided state.
- The GLB material bridge also maps KHR_materials_unlit to illum 0 and applies KHR_materials_emissive_strength to Ke. Shader preparation consumes the supported alpha, normal-scale and AO-strength metadata; double-sided state is passed to the material binding with renderer-side culling/back-face requirements clearly flagged.
- MTL texture references are constrained to the selected project root and reparse-point/input limits are enforced. Compatibility analysis recognizes extended optical/PBR fields and map_Ns/map_Pr/map_Pm dependencies.
- Texture conversion accepts PPM, PNG, BMP, JPEG and TIFF inputs; outputs PNG, BMP, JPEG or TIFF. Raster dimensions are checked before full decode, and written outputs are decoded again for read-back validation.
- The main window can preview supported raster textures directly on the loaded 3D model.

### Dependency-closed package preparation
- `PreparedAssetPackageBuilder` prepares multiple selected OBJ models, triangulates them, copies referenced MTL/texture dependencies, preserves source-relative paths and deduplicates byte-identical shared dependencies by SHA-256.
- Package output requires a separate new/empty folder; paths and reparse points are checked, staged data is bounded, and files committed by a failed run are rolled back.
- The main toolbar exposes **Build Prepared Package**. It scans and structurally analyzes the package, writes JSON/HTML validation reports, creates a package manifest that includes those reports, and verifies the package before reporting success.
- Package creation can optionally run conservative mesh repair on staged OBJ copies before publishing. It reports per-model repair metrics, emits `Xbox360-Preparation/MeshRepair/mesh-repair-report.json`, and includes that audit in the final SHA-256 manifest. Original project files remain unchanged.
- Package building reports per-model progress to the WPF status/footer; the default UI repair settings do not enable spatial simplification.
- Manifest verification detects missing/modified/unlisted files, wrong sizes, hash mismatches, traversal entries and malformed JSON.
- Manifest creation/verification applies 100,000-file and 4 GiB package bounds; manifest input is capped at 64 MiB and JSON publication is atomic.
- A package manifest proves file identity relative to its inventory, not semantic correctness or console compatibility.

## Safety bounds worth preserving

- OBJ processing: 512 MiB input, four million lines, 8 MiB line length, two million declarations per relevant category, 256 face corners, and ten million generated triangles per processing path.
- Material parsing and dependency handling have separate bounded file/line/material/warning and referenced-texture limits.
- Raster textures: 512 MiB source file and 64 million decoded pixels.
- Multi-model package: 256 models, 100,000 unique files, 4 GiB staged data, 20 million aggregate triangles and 10,000 retained warnings.
- PSMB reader/exporter limits must remain aligned (including 16-bit vertex indices, index/submesh caps and 512 MiB container limit).

## Remaining project work

1. Run the current branch on the user's Windows machine and visually test the package-repair prompt, per-model progress, repair audit, multi-format texture preview and prepared-package reports against authorized assets.
2. Replace or complement spatial clustering with a tested feature-aware edge-collapse/QEM simplifier if the assignment requires high-quality polygon reduction.
3. Define a documented Xbox 360 target asset specification before implementing target-native conversion. Native vertex declarations, GPU formats, alignment/endian packing, texture swizzling/compression/mips, shaders/material runtime mapping and engine-specific metadata cannot be safely guessed.
4. Add skeleton/skin-weight, animation, LOD, collision, audio and proprietary-container conversion only when their source/target formats and authorized toolchain are known.
5. Perform target SDK/emulator/hardware validation when a legitimate toolchain and test target are available.

No PS4 executable decryption, DRM bypass, XEX generation, Xbox 360-native texture/mesh writer or hardware certification is currently implemented. Do not describe PSMB, JSON material manifests or prepared OBJ folders as native console output.

## Local verification commands

From the repository root in PowerShell:

```powershell
git checkout part-a-development
git pull --ff-only
dotnet build .\\PortingStudio\\PortingStudio.csproj -c Release
dotnet run --project .\\Tests\\PortingStudio.RegressionTests.csproj -c Release -- .\\DemoAssets\\PortingStudioDemoGame
```

Latest verified Windows .NET 10 baseline (code commit `ebfe5f85`, CI run [49143265358](https://github.com/00abdohesham00/application/actions/runs/49143265358)):

```
RESULT: 429 passed, 0 failed
```
