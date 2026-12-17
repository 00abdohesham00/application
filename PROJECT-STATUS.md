# Project status — single current checkpoint

**Last consolidated:** 17 December 2026, material shader-planning hardening and Windows CI verification  
**Repository:** https://github.com/00abdohesham00/application  
**Working branch:** `claude-code-development`  
**Protected baseline:** `main` remains untouched  
**Latest verified code checkpoint:** `3334f788` — Windows .NET 10 WPF Release build passed; main regression **769 passed / 0 failed**; semantic validation **17 / 0**; shader generation **33 / 0**; Xenos DDS tiler **71 / 0**; source-asset cancellation **7 / 0**; Xbox 360 vertex-stream **13 / 0**. [GitHub Actions run 50135445373](https://github.com/00abdohesham00/application/actions/runs/50135445373).  
**Latest material/shader work:** resolved MTL texture paths are normalized against an explicit safe root for portable shader plans; map-level alpha mode/cutoff options are applied before shader permutation selection; unsupported `map_RMA`, separate `map_Pr`/`map_Pm`, and `map_Ns` bindings receive explicit review guidance rather than being misrepresented as generated samplers.  
**Latest integrated batch:** In addition to PRs #27–#34, the branch now includes GLB bufferView/accessor and sparse-accessor structural validation, plus an initial GLB triangle-geometry extraction path to OBJ. The importer reads embedded FLOAT VEC3 positions, FLOAT or normalized signed BYTE/SHORT normals, FLOAT or normalized unsigned BYTE/SHORT UVs, and unsigned scalar triangle indices. It validates finite attributes and index ranges, enforces limits aligned with the downstream OBJ reader, honors cancellation, and stages output before publication. It now resolves active-scene node hierarchies, applies composed matrix/TRS world transforms to positions and inverse-transpose transforms to normals, expands multiple instances of shared meshes, and reverses winding for mirrored transforms. Regression fixtures have been added for normalized integer normals/UVs, translations, quaternion rotation, nested transforms, instancing, matrix transforms, mirrored winding, cyclic/multiple-parent graphs, conflicting matrix/TRS declarations, missing node tables and singular normal transforms; the scene-graph batch is pending Windows verification. A separate GLB material/texture extractor and WPF action now write a PBR material manifest and byte-identical embedded and URI-backed PNG/JPEG payloads (safe local relative files and base64 data URIs) with signature checks, path-traversal/reparse-point rejection, per-image/aggregate size limits, SHA-256 records, cancellation and staged folder publication; its new regression fixtures are also pending Windows verification. The earlier test-variable name collision reported by the user was fixed in `9922fdb`; this was a test compile error, not an importer runtime failure. The vertex-stream verifier nullable-flow warning fix is also included. Commits `9922fdb`, `e84d1b1`, `72d6e43`, `ff636be` and `5c719bc` extend the branch; fresh local verification is pending. Completion estimates remain unchanged until the latest scene-graph, material-extraction and combined-package batch passes the user's Windows build and regression run.  
The latest branch work adds `GlbToPsmbConversionService`: supported embedded GLB triangle geometry is staged to OBJ, passed through tangent-frame generation and the PSMB v2 exporter, read back with the production PSMB reader, and published as a separate `.psmb` file. A WPF **Convert GLB to PSMB** action and cancellation control expose the workflow. The conversion now also emits a sibling `.psmb.json` audit manifest with source/output SHA-256 hashes, byte lengths, geometry totals, production-reader validation status and explicit limitations. The source is hashed before and after conversion to detect mutation; existing mesh/sidecar files are protected from overwrite, and mesh publication is rolled back if sidecar publication fails. The UI displays the audit path and both hashes. Regressions cover successful read-back, audit metadata, existing mesh/sidecar protection and pre-cancellation. **Last verified feature checkpoint:** PR #34 merge commit `e514edc57e532b37ba359eba75fad8aff099dce9`. New GLB validation checkpoints: `67a8a76` (base metadata checks), `57f75a3` (sparse accessor validation), `929dce2` (sparse regression tests) and `d23f3f6` (nullable-flow warning fix).  
**Latest user-verified local checkpoint:** after pulling through commit `0ebeb3c`, the user ran the Windows .NET 10 WPF Release build successfully with **0 warnings / 0 errors** and the main regression suite with **693 passed / 0 failed**. This verifies the sparse-geometry importer changes, including sparse-only and sparse-overlay decoding, plus the GLB→PSMB audit-manifest tests. The user has now verified the zero-copy chunk-memory optimization and source-length consistency guard locally: Release build succeeded with 0 warnings/errors and **694 regression checks passed, 0 failed**. After that verified checkpoint, the importer gained active-scene traversal and node transforms; this newest implementation and its new synthetic regression fixtures have not yet been run locally. PR #34 head run [#1664](https://github.com/00abdohesham00/application/actions/runs/49366494479) also passed: main regression suite **678 passed**, semantic validation **17 passed**, shader generation **33 passed**, Xenos DDS tiler **71 passed**, source-asset cancellation **7 passed**, and vertex-stream package tests **13 passed**, all with 0 failures. The audit-manifest batch requires a fresh local build/regression run before it is counted as verified. The subsequent GLB scene-graph and PBR material/image extraction changes are also pending local Windows verification; no test run was performed for those changes. The latest follow-up adds safe URI-backed image extraction, sampler/UV-transform metadata and a combined transactional GLB asset package builder; new regression fixtures cover local/data URI image extraction, traversal/remote URL rejection, sampler/UV-transform metadata, malformed sampler enums, transactional package publication using a combined geometry+embedded-image GLB fixture, package-manifest verification, overwrite protection and cancellation. All follow-up regression additions await the next Windows verification run. PR #33's head run #1648 passed the 12-check vertex-stream suite including mid-write cancellation. PR #32's head run #1634 passed the initial 10 vertex-stream checks. PR #31 head and post-merge runs #1611/#1613 passed the five earlier suites. Optional vkd3d shader compilation was skipped because no compiler path was configured.

> This file is the single current progress snapshot. Older dated entries and previous percentage tables are historical evidence, not additional work to add to the current percentages.

## Consolidated progress

The percentages below are engineering-completion estimates against the intended end-to-end porting goal, not percentages of code written or proof of a playable port. They are intentionally held stable until a meaningful capability is completed and verified.

| Part | Scope | Completion |
|---|---|---:|
| A | 3D models, mesh repair, skeletal interchange and hierarchy preparation | **70%** |
| B | Texture inspection, raster/DDS decoding and Xenos layout primitives | **55%** |
| C | Materials, shader analysis and target shader pipeline | **35%** |
| D | PS4 package/archive metadata and structural analysis | **35%** |
| E | Xbox 360 asset adaptation and target-format preparation | **30%** |
| F | Runtime, executable generation and playable-port integration | **0%** |
| G | Windows desktop application, workflows and integration | **82%** |
| H | Regression coverage, verification, documentation and release readiness | **84%** |
| **Overall** | **Conservative engineering estimate weighted toward end-to-end porting capability** | **37%** |

The overall estimate is intentionally lower than a simple average of the tooling sections: the end-to-end goal depends on game-specific source decoding, native Xbox 360 resource generation and a playable executable. Those critical-path capabilities are still absent, so desktop tooling and synthetic tests do not count as a mostly completed game port. This 37% figure is an engineering estimate, not a measured percentage of game assets converted or proof of a playable build.


## What is actually implemented

### A — Models and skeletal preparation
- Hardened the GLB geometry importer after the 694-test checkpoint: JSON/BIN chunks now use zero-copy read-only memory slices over the bounded source buffer, a source-length consistency guard detects changes between inspection and import, and strided index bufferViews are rejected with a no-partial-output regression. These newest changes are pending local verification.
- Added `GlbGeometryImporter` as the first geometry-decoding bridge from GLB into the existing OBJ preparation/PSMB workflow. It exports triangle geometry from embedded FLOAT VEC3 POSITION, FLOAT or normalized signed BYTE/SHORT NORMAL and FLOAT or normalized unsigned BYTE/SHORT TEXCOORD_0 accessors, plus optional unsigned scalar indices. Base accessors may be bufferView-backed or sparse-only; sparse overrides are applied to supported float/normalized-integer attributes and scalar indices after validating unique, increasing in-range sparse positions and bounded tightly packed payloads. It validates finite attributes and final index bounds, aligns geometry limits with the downstream OBJ loader, and stages the OBJ before publication. Synthetic regressions cover an attribute-preserving triangle OBJ reload, invalid-index rejection, sparse-only positions, sparse overlays and sparse triangle indices. It omits material binding in the mesh payload, skinning, morphs and animation. The separate material extractor supports embedded PNG/JPEG bufferViews, safe local relative PNG/JPEG files, base64 PNG/JPEG data URIs and selected glTF PBR factors, texture sampler state and KHR_texture_transform metadata; remote image URLs, applying texture transforms to UVs, shader generation and Xenos packing remain unsupported.
- OBJ import, bounded parsing, validated concave-polygon triangulation, material-separated mesh parts, topology diagnostics and non-destructive repair.
- Indexed PSMB v1 intermediate export/read-back validation, 16-bit partitioning, transforms and winding correction.
- Engine-neutral skeletal mesh/skin-weight and optional local-space animation JSON interchange, strict validation, bounded file size, atomic publication and cancellation checks.
- Deterministic parent-before-child skeleton reordering with remapping of skin weights and animation tracks.
- Added a neutral coordinate-conversion service for uniform scale and explicit axis reflections; it converts positions, inverse-bind matrices, local animation translations/rotations and triangle winding while preserving weights and joint indices. It explicitly rejects texture-V flips and does not infer proprietary game conventions.
- Added seven regression cases covering identity preservation, scale/reflection/winding, inverse-bind translation scaling, animation translation/rotation, texture-V rejection, pre-cancellation and float32 scale underflow.
- Added a WPF toolbar workflow with scale and axis-reflection options, background execution, separate output selection, source-file preservation, and clear neutral-interchange limitations.
- Added a cancellation button wired through file loading, coordinate conversion and atomic save. Added regression checks for pre-cancelled skeletal file loading and saving; Windows CI verified **598 passed, 0 failed** at `2ebb38e`.
- Hardened toolbar initialization so the cancel control is wired whether the conversion button is newly created or already present. The latest initialization-only fix at `189cd54` is pending its own CI run.
- GLB 2.0 structural inspection validates bufferView ranges/references and alignment, stride/target metadata, accessor component/type/count/alignment and byte ranges, sparse-only and sparse-overlay accessor ranges, sparse index component types and sparse-view restrictions, and node-to-mesh references. Six regression cases cover ordinary accessor validity/bounds, node references, valid sparse-only accessors, sparse-value overflow and forbidden sparse byteStride. Sparse index values are not read; this remains structural validation, not geometry decoding or PSMB conversion.
- **Not complete:** proprietary PS4 model/skeleton/animation decoding, game-specific bind-pose conversion, retargeting, LOD/collision conventions and Xbox-native skinning output. GLB material extraction now captures selected PBR metadata, sampler/UV-transform metadata and embedded/local/data-URI PNG/JPEG bytes, and the combined package builder inventories all outputs; it does not perform shader generation or platform texture conversion.

### B — Textures
- PPM and common raster inspection/conversion; DDS metadata and top-mip decoding for supported linear and BC formats, including DXGI R16G16B16A16_FLOAT, R16G16_FLOAT and R16_FLOAT preview with explicit finite-value clamping and non-finite handling. Supported DXGI R16-family formats route through texture conversion and can export validated PNG output; alpha metadata for premultiplied, opaque and custom modes is surfaced, with opaque mode applied to preview alpha. Added synthetic fixtures for padded rows, clamping, undersized pitch and truncation.
- Bounded Xenos 2D/3D address, untile, endian and explicit mip-chain primitives, descriptor validation and storage estimates. Merged PR #27 adds BC1/BC2/BC3/BC5 DDS conversion into independently allocated 2D-tiled intermediate mip payloads, a SHA-256 manifest/verifier and per-mip untile round-trip checks. The feature is explicitly not a packed-mip-tail or native XPR/XG writer.
- **Not complete:** automatic PS4 texture-resource discovery, all platform-specific formats, packed mip tails, full cube/array resource handling, authoritative native resource headers/fetch constants and hardware validation. The current package is an application-defined intermediate, not a console-ready texture resource.

### C — Materials and shaders
- MTL conversion to material manifests, including legacy and selected PBR properties and texture references.
- Generates Shader Model 3 HLSL source and per-material shader/sampler/constant bindings from matching MTL + PSMB v2 inputs. Normal-mapped submeshes require validated tangent frames; the package records source and bundled-texture SHA-256 hashes and copies referenced textures unchanged.
- The desktop workflow now supports cancellation through parsing, mesh validation, shader generation, hashing, texture copying and staged publication. Timestamped output directories and no-overwrite publication are retained; a pre-cancelled pipeline regression verifies no output is published.
- **Not complete:** Xbox 360 XDK shader-bytecode compilation, verified binding against the actual target renderer, runtime material mapping and visual/hardware validation. HLSL source generation is not proof of XDK acceptance.

### D — PS4/archive analysis
- Bounded, read-only PS4 PKG/SFO metadata inspection and structural inspection of supported DAT/HDR/CC4 data, including range/overlap checks and cautious wrapper-signature triage.
- **Not complete:** encrypted PFS extraction, proprietary member decompression and game-specific archive interpretation. Candidate signatures are not proof of a decoder.

### E — Xbox 360 adaptation
- Engine-neutral prepared packages, mesh intermediates, compatibility reports, resource estimates and Xenos texture-layout primitives.
- Merged PR #27 adds a bounded DDS-to-Xenos tiled-mip intermediate package workflow for BC1/BC2/BC3/BC5, with per-level dimensions/pitch/endian metadata, integrity hashes, strict package verification and untile round-trip checks.
- Merged PR #32 adds a PSMB v1/v2-to-vertex-stream intermediate: per-submesh FLOAT3 positions, normalized SHORT4N normals and optional tangents, FLOAT16_2 UVs, UInt16 indices, SHA-256 manifests, staged publication and read-back validation. The WPF main window exposes Export Vertex Streams and Cancel Vertex Streams.
- Merged PR #34 integrates optional vertex-stream generation into the dependency-closed package workflow. The user can prepare selected OBJ files/dependencies, generate PSMB v2 meshes, optionally create a verified vertex-stream package for each PSMB, and hash the complete output with the outer package manifest. The entire workflow uses one cancellation token and a unique sibling staging directory; the final package folder is published only after all stages succeed.
- **Not complete:** authoritative per-game target asset specifications, packed mip tails, native XPR/XG resource headers, GPU fetch constants, XDK-validated native vertex declarations, SDK packaging and target-engine integration. The vertex-stream package remains application-defined and is not a native console resource.

### F — Runtime and executable
- Runtime planning and compatibility groundwork only.
- **Not complete:** a playable port, native XEX, game executable rebuild, complete runtime integration or verified target launch. No percentage in this report should be read as evidence that a playable build exists.

### G — Desktop application
- Existing WPF application, asset browsing/analysis, compatibility dashboard, mesh diagnostics/repair, texture conversion/preview, prepared-package workflow, reports and skeletal validation/normalization actions. Skeletal validation and hierarchy normalization execute off the WPF UI thread. Xenos DDS tiled-mip export, material-shader generation, source audit, plaintext PKG metadata extraction and PSMB vertex-stream package generation are accessible from the desktop.
- The dependency-closed package workflow now has an optional vertex-stream checkbox and Cancel package button. It passes one cancellation token through OBJ preparation, PSMB conversion, optional vertex-stream generation and outer manifest hashing. It builds under a unique sibling staging directory and publishes the final directory atomically only after the complete package is ready. Cancel Audit and Cancel PKG controls also pass cancellation through duplicate hashing/readiness analysis and plaintext PKG entry copying, with staged cleanup.
- **Not complete:** full end-to-end guided workflow, consistent determinate progress across every long-running operation, comprehensive UI walkthrough and usability polish.

### H — Verification and release readiness
- Latest verified Windows .NET 10 CI run #1664: WPF Release build **0 warnings / 0 errors**; main regression suite **678 passed / 0 failed**; semantic validation **17 passed / 0 failed**; shader generation **33 passed / 0 failed**; Xenos DDS tiler **71 passed / 0 failed**; source-asset cancellation harness **7 passed / 0 failed**; vertex-stream package harness **13 passed / 0 failed**. PR #34's tested head was merged to `part-a-development` as `e514edc`.
- Regression coverage includes synthetic mesh, texture, package, validation, skeletal interchange, shader package cancellation, Xenos tiled-mip package integrity, source-audit/PKG extraction cancellation including mid-copy cleanup, PSMB v1/v2 vertex-stream layout, integrity, index-bound validation, mid-write cancellation/staging cleanup, and the integrated OBJ -> prepared package -> PSMB -> vertex-stream -> outer manifest workflow.
- **Not complete:** testing against authorized real PS4/Xbox 360 game assets, visual UI walkthrough, target SDK/emulator/hardware validation, packaging/signing and final release acceptance.

## Verification rules

1. The 678/17/33/71/7/13 pass counts apply to PR #34 head `c7c7cd4` and are verified by Windows .NET 10 CI run `49366494479` (#1664). The user subsequently verified commit `0ebeb3c` locally with **693 passed / 0 failed** and a Release build with **0 warnings / 0 errors**. After that checkpoint, the importer was changed to use read-only memory slices over the single bounded GLB file buffer rather than copying JSON and BIN chunks into separate arrays, and it now checks source length consistency between inspection and import. A new regression rejects strided index bufferViews and verifies no OBJ is published. These follow-up changes are pending a fresh local build/test run.
2. Synthetic fixtures validate implemented algorithms and input handling; they do not prove compatibility with LEGO Batman 3 or another commercial game's proprietary assets.
3. PSMB, JSON material/skeletal manifests, HLSL shader source and tiled-mip packages are neutral or application-defined intermediates, not Xbox 360-native game resources.
4. The source-asset cancellation harness uses a synthetic PKG fixture; its pass result proves cancellation and staging cleanup only, not encrypted PFS extraction or proprietary game-content decoding.
5. The vertex-stream package harness validates the application-defined intermediate and cancellation cleanup only; it does not prove XDK declaration acceptance, native Xenos fetch behavior or hardware rendering.
6. The integrated prepared-package test uses a synthetic OBJ fixture; it proves the supported pipeline stages compose and that the outer manifest includes the vertex-stream outputs, not that a proprietary game asset can be rendered.
7. Do not claim a playable port, native XEX, PS4 decryption, DRM bypass or Xbox hardware certification unless those capabilities are implemented and independently verified.

## Next implementation priorities

1. Extend GLB decoding to normalized integer vertex attributes and additional supported primitive attributes, then add material/texture extraction with bounded embedded-image handling.
2. Continue cross-checking the supported Xenos texture and vertex-layout primitives against independent references; expand adversarial DDS, mip-chain, vertex-layout and package fixtures.
2. Define authoritative native vertex declarations and GPU fetch constants, then map the current application-defined vertex streams only when XDK/toolchain evidence is available.
3. Define the target texture resource descriptor, including verified format, pitch, endian, mip and allocation rules; do not guess packed mip tails or native XPR/XG headers.
4. Research and implement native resource contracts only where authoritative format evidence and a legitimate toolchain are available.
5. Improve the material pipeline toward renderer-facing binding contracts, then validate generated source with an available SM3 compiler and ultimately the target toolchain.
6. Continue bounded PS4 metadata and proprietary-container research without claiming encrypted PFS extraction or game-specific decoding prematurely.
7. Add determinate progress and cancellation consistently to remaining long-running WPF operations, with cleanup and no-partial-output regression coverage.
8. Run real-asset validation only when authorized sample assets and the relevant formats are available; target-game tests remain separate from synthetic CI.

## Local pull and verification

Run from the repository root in PowerShell:

```powershell
git checkout part-a-development
git pull --ff-only origin part-a-development
dotnet build .\PortingStudio\PortingStudio.csproj -c Release
dotnet run --project .\Tests\PortingStudio.RegressionTests.csproj -c Release -- .\DemoAssets\PortingStudioDemoGame
```

The local pull brings down the branch commits that are actually pushed to GitHub. It cannot pull an unpushed local bundle from another machine/session.
