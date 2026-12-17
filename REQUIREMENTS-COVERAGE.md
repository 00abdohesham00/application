# Requirements coverage — original milestone and current advancement

Statuses: **Implemented in source** = feature exists in the supplied project; **Extended in this increment** = new code/UI added; **Partial** = limited scope or known gaps; **Unverified** = cannot claim without running/building or target toolchain.

## Original SRS / development assignment

| Requirement | Current status | Evidence / limitation |
|---|---|---|
| Recursive scan, inventory, search/filter, JSON scan report | Implemented in source | Existing DirectoryAnalyzer and main asset browser retained. |
| OBJ parsing, positive/negative indices, UVs, normals, concave triangulation and material splitting | Implemented / partial | Import, repair and preparation share validated projected ear-clipping for simple concave polygons. Non-planar/self-intersecting or otherwise invalid faces are rejected with warnings; this is not a general polygon tessellator. |
| MTL properties and dependency inspection | Implemented in source | Existing material inspector and compatibility dependency analysis. |
| PPM P3/P6 inspection and pixel analysis | Implemented in source | Existing PpmTextureInspector and texture workspace. |
| Batch texture conversion | Implemented in source; verified in Windows .NET 10 CI | PPM, PNG, BMP, JPEG and TIFF inputs; PNG/BMP/JPEG/TIFF outputs; source-size and decoded-pixel limits; multi-file PNG conversion entry point in the main window. No Xbox-native texture container, swizzle or compression output is claimed. |
| Compatibility profiles, structural readiness, warnings/unknowns, memory estimates | Implemented in source | Configurable profile values are planning heuristics, not official hardware limits. |
| Issue filtering and selected-asset detail | Implemented in source | Existing Xbox 360 Compatibility Engine workspace. |
| JSON and HTML detailed reports | Implemented in source | Existing CompatibilityReportExporter; winding data included. |
| PPM to PNG/BMP/JPEG/TIFF, resizing, batch logs and failure reporting | Implemented / extended | Existing WPF encoder pipeline; this increment adds read-back decode/dimension validation and memory reporting. Windows runtime verification pending. |
| OBJ triangulation and dependency copying | Implemented in source | Existing ObjPreparationService copies MTL/texture dependencies. |
| OBJ repair: duplicate positions, unused vertices, degenerate triangles, winding | Extended in this increment | MeshRepairOptimizationService; local manifold winding only, opt-in operation, tests added but not run here. |
| OBJ simplification | Partial / extended | Deterministic spatial vertex clustering with quality slider/presets and optional feature-aware protection for open boundaries, non-manifold edges and sharp edges. Still not QEM; can alter smooth surfaces and thin features. |
| Material conversion | Extended / partial | MTL to engine-neutral JSON with legacy/PBR properties and texture options. GLB bridge maps alpha mode/cutoff, double-sided state, unlit materials and emissive strength; shader preparation also carries normal scale and AO strength. PBR is still approximated in legacy HLSL, and renderer-side culling/blend behavior and native shader/material binaries are not generated. Paths are constrained with reparse-point and bounded-input checks. |
| Prepared package/build preparation | Implemented for engine-neutral asset preparation | Multi-OBJ dependency-closed preparation, shared-dependency hash deduplication, staged commit/rollback, SHA-256 inventory and structural revalidation are implemented. Builder bounds selections to 256 models, 100,000 files, 4 GiB aggregate staged bytes, 20 million triangles and 10,000 warnings. This is not an Xbox 360 platform package or executable build. |
| Xbox 360 format/SDK/runtime compatibility | Not implemented / unverified | Requires legitimate platform SDK/toolchain and target hardware; structural checks are not proof. |
| Preserve existing UI and architecture | Implemented in source / statically checked | Changes are additive to existing WPF project; runtime regression still pending. |

## Engineering requirements

| Requirement | Status | Notes |
|---|---|---|
| Separate services/models/UI components | Implemented | New mesh, MTL and package services; dedicated mesh repair window. |
| Asynchronous long operations | Partial | Mesh repair runs on background task; texture batch already asynchronous. Directory scan and some analysis are asynchronous. |
| Progress for batch operations | Implemented in existing pipeline | Texture batch progress is exposed. Mesh repair currently shows indeterminate progress rather than per-face percentage. |
| Safe output/no source overwrite | Implemented in new services | Mesh output refuses same/existing file; package manifest refuses overwrite; texture/OBJ prep have path protections. |
| Path traversal/reparse protection | Implemented in covered file workflows | OBJ preparation, package building and MTL conversion enforce project/output boundaries and reject relevant reparse points; this does not certify every filesystem race or platform-specific edge case. |
| No unnecessary NuGet dependencies | Implemented | No new package references added. |
| Backups | Partial | Work performed on a separate extracted copy; no in-place original files changed. No per-file backup snapshots created inside the package. |

## Tests and verification

| Requirement | Status | Notes |
|---|---|---|
| Custom regression runner | Verified | Windows .NET 10 CI runs synthetic fixtures and the supplied demo project: 155 checks passed, 0 failed at commit `272a5618`. |
| Mesh repair regression coverage | Verified in CI | Duplicate weld, degenerate removal, unused removal, attributes/sections, winding, negative indices, overwrite guard, simplification, open-boundary protection and sharp-edge protection. |
| MTL manifest regression coverage | Verified in CI | Material export, valid relative texture references, project-root traversal rejection, optical density/transmission-filter/sharpness and PBR roughness/metallic preservation, PBR texture references and overwrite guard. |
| Package manifest regression coverage | Verified in CI | SHA-256 inventory, explicit non-executable status and overwrite guard; package-builder model-count safety limit. Verifier tests cover unchanged packages, tampering, unlisted files, traversal entries and malformed JSON; Windows CI passed 165 checks at `36d631f7` with 0 build warnings; the verifier also applies manifest-size and package-enumeration limits. |
| Release build | Verified in Windows CI | .NET 10 WPF Release build passed at commit `236d8bb4`. |
| Runtime/WPF UI tests | Partially verified | User reports the WPF application works locally; CI compiles the app but does not automate visual UI interactions. |
| Xbox 360 SDK/hardware validation | Not executed | No platform SDK/hardware environment supplied. |


## Codex continuation — dependency-closed package stage

| Requirement | Status | Evidence / limitation |
|---|---|---|
| Integrated selected-OBJ preparation workflow | Extended in this increment | New WPF action invokes the package builder, then creates a manifest and revalidates the output. The UI supports multi-selection and the service accepts multiple OBJ paths. |
| Dependency closure for OBJ → MTL → texture maps | Implemented in source via existing preparation service + orchestration | Existing `ObjPreparationService` copies referenced MTL and map dependencies; new builder merges staged results. Unresolved or out-of-root references remain warnings, not silently included. |
| Shared dependency deduplication | Extended in this increment | SHA-256 equality is required for same relative path; conflicting content at same path stops packaging. |
| No-overwrite package output | Extended in this increment | Destination must be new or empty; all files are preflighted; committed files are rolled back if commit fails. |
| Package output structural revalidation | Integrated in WPF workflow | Runs existing directory scan and compatibility analysis after manifest creation. It does not prove console compatibility. |
| Multi-model package UI selection | Implemented in source | Extended-selection ListBox supports Ctrl/Shift selection and passes all selected OBJ paths to the package builder. |
| Xbox 360 executable/package generation | Not implemented | Requires legitimate SDK/toolchain and target build inputs. |


## Additional package-integrity increment

| Requirement | Status | Evidence / limitation |
|---|---|---|
| Main-window dependency-closed package action | Extended in source; CI pending | Select multiple OBJ files, choose a separate output folder, prepare dependencies, generate manifest and verify before success is reported. |
| Package manifest verification | Extended in source; CI pending | Checks schema, safe relative paths, duplicate entries, missing and unexpected files, byte sizes and SHA-256 hashes; bounded by 100,000 files and 4 GiB. |
| Tamper and unexpected-file detection | Regression tests added; CI pending | Tests cover an unchanged package, changed file content and an extra file absent from the manifest. |


| Multi-format 3D texture preview | Implemented in source; latest correction pending CI | Main model preview accepts PPM, PNG, BMP, JPEG and TIFF through bounded raster decoding; latest Windows compile issue from stale PPM-only summary fields has been corrected and awaits CI confirmation. |


| Prepared-package validation evidence | Implemented in source; Windows CI build/test passed | Main-window workflow scans and analyzes the completed package, emits JSON/HTML validation reports, includes them in the manifest, then verifies all package files by SHA-256. CI at `28933da6`: 165 passed, 0 failed. |


| MTL PBR dependency validation | Verified in Windows CI | Compatibility analysis recognizes optical/PBR fields and validates map_Ns, map_Pr and map_Pm texture dependencies consistently with the material exporter. Regression suite: 166 passed, 0 failed at f948b169. |
| Package preparation evidence | Implemented and verified | Prepared output includes JSON/HTML compatibility reports and a preparation-warning log; the SHA-256 manifest includes and verifies these files. |


## Latest material-analysis package integration

| Requirement | Status | Evidence / limitation |
|---|---|---|
| MTL conversion during prepared-package creation | Implemented in source; latest Windows CI passed | Discovers up to 256 package MTL libraries and writes engine-neutral material JSON under `Xbox360-Preparation/Materials`. |
| Shader feature analysis in package workflow | Implemented in source; latest Windows CI passed | Runs `MaterialShaderFeatureAnalyzer` over parsed material descriptions and writes `shader-feature-analysis.json`; no native shader bytecode is claimed. |
| Material findings retained in package warning log | Implemented in source; latest CI pending | Package warning log now includes package warnings, MTL conversion warnings and unresolved shader-analysis findings; material warning aggregation is capped at 10,000. |


| TT Games source/target variant assessment | Verified in Windows .NET 10 CI | Compares known source and target profile IDs, flags the LEGO Batman 3 PS4 Cinema DX11 → Xbox 360 Cinema DX9 mismatch, and warns that engine-family labels do not prove binary compatibility. Regression checks added. Research: [TTModding engine matrix](https://ttmodding.com/engine.html). |


| CC4 -12/-11 physical record parsing | Verified in Windows .NET 10 CI | Matches public QuickBMS sequence: 64-bit byte offset, compressed size, packed-size field; 16-byte record. Added two-record regression fixtures for both values. Community-derived interpretation; exact title/build samples still needed. |


| Non-manifold mesh topology validation | Verified in Windows .NET 10 CI | Separately counts edges shared by more than two faces, includes per-asset and aggregate report fields, and emits a warning. Regression checks cover a three-face shared edge and report integration. CI at `aee1eac3`: 208 passed, 0 failed. No automatic geometry changes. |


| Legacy DDS cube-map metadata | Verified in Windows .NET 10 CI | Reads legacy caps2 face flags, accounts for the declared face count in payload estimates across mip levels, and warns for partial cube maps. Complete and partial fixtures passed at `0f8410ec` (210 passed, 0 failed). No Xenos conversion is claimed. |


## Latest A–D implementation and verification evidence — 10 December 2026

- **A — Geometry:** non-manifold edge counts are now distinct from inconsistent winding and appear in per-asset and aggregate compatibility results. The source/target engine profile comparison identifies the known PS4 DX11 versus Xbox 360 DX9 Cinema variant mismatch for Batman 3.
- **B — Textures:** DDS legacy cube-map face accounting and DX10 cube-map array accounting are covered by regression tests. Truncated recognized compressed payloads produce an explicit warning while metadata inspection remains read-only.
- **C — Materials:** MTL conversion preserves the expanded material feature set and correctly parses texture-map options and quoted paths containing spaces or hash characters. Dependency resolution remains constrained to the selected project root.
- **D — Game/archive analysis:** CC4 physical record handling covers <= -13, -12/-11, and -10 layouts with bounded metadata/table reads and payload-range checks. The -12/-11 interpretation is based on public community parser research and still requires validation against authorized samples from the exact game build.
- Windows .NET 10 CI run 48625400890 passed the WPF Release build and **212/212 regression checks**.
- None of these results establishes a native Xbox 360 asset, executable, or playable port.


## Latest A–D verification — 10 December 2026

- **A — Geometry:** OBJ polygon projection and generated face-normal calculations use scaled coordinates/edges to avoid overflow for large finite values. Regression coverage includes a 1e200-coordinate mesh.
- **D — Archive inspection:** CC4 -11 parsing safely handles the maximum unsigned 64-bit payload offset and reports it as out of bounds without overflow.
- Windows .NET 10 CI run 48627137083 passed the WPF Release build and **214/214 regression checks**.


## Latest verified implementation increment — 10 December 2026

- A: mesh quality analysis uses double-precision OBJ positions and scale-independent triangle degeneracy checks.
- B: DDS legacy and DX10 3D texture metadata includes depth-aware payload estimation at every mip; DX10 3D array constraints and mip-chain limits are validated against all three dimensions.
- D: maximum unsigned 64-bit CC4 payload offsets are safely bounds-checked.
- Verification: Windows .NET 10 WPF Release build passed; **218/218 regression checks** passed in run 48628653746.


## Latest A–D verification increment — 10 December 2026

| Requirement | Status | Evidence / limitation |
|---|---|---|
| Extreme-coordinate mesh quality analysis | Verified in Windows .NET 10 CI | Double-precision OBJ position analysis, scale-independent triangle degeneracy checks and finite fallback spatial buckets; synthetic tiny/large/extreme-coordinate fixtures. |
| DDS BC4, BC6H and BC7 metadata recognition | Verified in Windows .NET 10 CI | Legacy ATI1/BC4 and DXGI BC6H/BC7 plus DXT2/DXT4 recognition; payload sizing remains metadata-only. |
| DDS volume and mip accounting | Verified in Windows .NET 10 CI | Legacy/DX10 3D volume depth is included at each mip; arrays/cube faces are included; 64-million-voxel safety bound and invalid 3D array checks. No Xenos swizzle/endian conversion or native texture writer. |
| Large embedded DAT metadata inspection | Verified in Windows .NET 10 CI | Reads only the declared metadata region (maximum 64 MiB) from large DAT files; a 128 MiB sparse archive fixture verifies the full archive is not loaded. |
| Latest Windows Release build and regression suite | Verified | WPF .NET 10 Release build passed; **224 passed, 0 failed** at `dd42c994` ([run 48630679031](https://github.com/00abdohesham00/application/actions/runs/48630679031)). |
| Exact Batman 3 PS4 archive compatibility | Unverified | Community-derived CC4 layouts still require validation against authorized samples from the exact title/build. |
| Xbox 360 native assets and playable output | Not implemented / unverified | No Xenos-native texture output, target shader bytecode, XEX generation or game boot is claimed. |


### Additional DDS format checks — verified 10 December 2026

- Legacy ATI1/BC4, DXT2 and DXT4 identity/payload estimation and DXGI BC6H recognition have dedicated regression coverage.
- Windows .NET 10 CI: WPF Release build passed; **228 passed, 0 failed** at `84a09886` ([run 48631430649](https://github.com/00abdohesham00/application/actions/runs/48631430649)).


## Latest A–D coverage increment — 10 December 2026

| Requirement | Status | Evidence / limitation |
|---|---|---|
| OBJ homogeneous coordinate handling | Verified in Windows .NET 10 CI | `v x y z w` is normalized to Cartesian coordinates; zero/invalid weights are rejected. |
| MTL map-option parsing | Verified in Windows .NET 10 CI | Handles `-halo` and three-component `-turb`; incomplete turbulence vectors are not misparsed as filenames. |
| Whole-DAT CMP2 identification | Verified in Windows .NET 10 CI | Recognizes the CMP2 repeated prefix as a compressed archive case and reports unknown/unverified rather than parsing it as an index. No decompression performed. |
| Bounded DAT metadata reads | Verified in Windows .NET 10 CI | Embedded metadata is capped at 64 MiB before allocation; large DAT test reads only the declared metadata block. |
| Encoded DAT metadata offset | Verified in Windows .NET 10 CI | High-bit offset encoding has a regression fixture with a decoded offset of 512 bytes. |
| Latest code build and regression suite | Verified | Windows .NET 10 WPF Release build passed; **234 passed, 0 failed** at `5b46c98f` ([run 48634627635](https://github.com/00abdohesham00/application/actions/runs/48634627635)). |
| Exact Batman 3 PS4 archive/model compatibility | Unverified | Public PC tool coverage does not establish PS4 binary compatibility; authorized exact-build samples are still required. |
| Xenos-native texture conversion | Not implemented / unverified | DDS metadata inspection is present; Xenos tiling, per-format endian conversion, mip layout and native resource writing are not. |


## Latest A–D continuation — 10 December 2026

- **A — Mesh analysis:** added bounded OBJ input handling: 512 MiB file cap, 8 MiB line cap, 4,000,000-line cap, 2,000,000-vertex/face caps, 100,000 corners per face and 1,000,000 aggregate face corners before topology allocation. Homogeneous OBJ vertex weights are normalized when the declaration is unambiguous.
- **C — Materials:** numeric MTL vectors/scalars now reject malformed or non-finite values instead of silently substituting defaults. The converter preserves the view-dependent `d -halo` factor separately, and shader analysis counts it as a transparency feature. Texture-map switches are validated against known MTL options; `-t` is the turbulence option, while `-halo` belongs to the dissolve statement, not a texture-map switch.
- **D — Game evidence:** TT Games DAT candidates now include the first 32 header bytes and a SHA-256 fingerprint of up to the first 64 KiB. This is a prefix fingerprint, not a full-file hash or proof of game identity. No DAT payload extraction/decompression was added.
- **B — Research:** Xenos resource layout notes now distinguish format, endian mode, pitch, tiling, depth/array and packed-mip state. Current DDS work remains metadata inspection only; Xenos untile/endian/mip-tail/native output is not implemented.
- **Verification:** Windows .NET 10 WPF Release build passed and **241 regression checks passed, 0 failed** at code commit `e1c1b25b` ([CI run 48639109628](https://github.com/00abdohesham00/application/actions/runs/48639109628)). The branch-head documentation-only run is separate.
- **Boundaries:** exact Batman 3 PS4 asset-format compatibility, native Xbox resources, Xbox shader bytecode, XEX packaging and a bootable port remain unverified/not implemented. `main` remains untouched.


## Prepared-package repair integration — 13 December 2026

| Requirement | Status | Evidence / limitation |
|---|---|---|
| Optional mesh repair inside package creation | Verified in Windows .NET 10 CI | Package builder repairs its staged OBJ after dependency preparation; original project files are not modified. |
| Repair metrics returned per model | Verified in Windows .NET 10 CI | Duplicate vertices merged, unused vertices removed, degenerate triangles removed, faces reoriented and preserved invalid faces are recorded. |
| Dependency preservation through repair | Verified in Windows .NET 10 CI | MTL and texture dependencies remain in the prepared package; semantic dependency graph analysis runs afterward. |
| Portable repair audit report | Verified in Windows .NET 10 CI | JSON report stores package-relative paths, options, per-model/aggregate counts, warnings and limitations. |
| Repair report package integrity | Verified in Windows .NET 10 CI | Report is created before manifest generation and is covered by SHA-256 package verification. |
| Live package preparation progress | Implemented in source; Windows CI build passed | Per-model progress is reported to the WPF status/footer. Full local visual interaction remains a manual check. |
| Repaired OBJ to PSMB conversion | Verified in Windows .NET 10 CI | Repaired model is converted and read back through the production PSMB reader. |
| Native Xbox 360 mesh resource generation | Not implemented / unverified | PSMB remains an engine-neutral intermediate. |
| Playable Xbox 360 game build | Not implemented | Requires title-specific resource/runtime work and a legitimate SDK/toolchain; no XEX or playable port is claimed. |

Windows .NET 10 CI at code commit `ebfe5f85`: WPF Release build succeeded with 0 warnings/errors; **429 regression checks passed, 0 failed** ([run 49143265358](https://github.com/00abdohesham00/application/actions/runs/49143265358)).
