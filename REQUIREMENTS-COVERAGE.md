# Requirements coverage — original milestone and current advancement

Statuses: **Implemented in source** = feature exists in the supplied project; **Extended in this increment** = new code/UI added; **Partial** = limited scope or known gaps; **Unverified** = cannot claim without running/building or target toolchain.

## Original SRS / development assignment

| Requirement | Current status | Evidence / limitation |
|---|---|---|
| Recursive scan, inventory, search/filter, JSON scan report | Implemented in source | Existing DirectoryAnalyzer and main asset browser retained. |
| OBJ parsing, positive/negative indices, UVs, normals, triangulation and material splitting | Implemented / partial | Existing inspector/viewer and preparation service; fan triangulation has concave/non-planar limitations. |
| MTL properties and dependency inspection | Implemented in source | Existing material inspector and compatibility dependency analysis. |
| PPM P3/P6 inspection and pixel analysis | Implemented in source | Existing PpmTextureInspector and texture workspace. |
| Compatibility profiles, structural readiness, warnings/unknowns, memory estimates | Implemented in source | Configurable profile values are planning heuristics, not official hardware limits. |
| Issue filtering and selected-asset detail | Implemented in source | Existing Xbox 360 Compatibility Engine workspace. |
| JSON, HTML and issue-CSV detailed reports | Implemented / extended | CompatibilityReportExporter supports JSON/HTML and spreadsheet-safe issue CSV; dashboard exposes HTML and CSV actions. |
| PPM/raster/TGA/DDS to PNG/BMP/JPEG/TIFF, resizing, batch logs and failure reporting | Implemented / extended | Read-back decode/dimension validation; legacy and DX10 BC1–BC5 DDS base-mip decoding. DDS-to-raster emits only the base mip. |
| OBJ triangulation and dependency copying | Implemented in source | Existing ObjPreparationService copies MTL/texture dependencies. |
| OBJ repair: duplicate positions, unused vertices, degenerate triangles, winding | Extended in this increment | MeshRepairOptimizationService; local manifold winding only, opt-in operation, tests added but not run here. |
| OBJ simplification | Partial | Deterministic spatial vertex clustering with quality slider/presets; not feature-aware QEM and can alter seams/silhouettes. |
| Material conversion | Partial | MTL to engine-neutral JSON; common fields and texture refs, not Xbox shader/material binary. |
| Prepared package/build preparation | Extended / partial | Main Asset Browser now offers multi-select OBJ preparation with cancellation and dependency closure. The Xbox 360 Compatibility Engine retains the richer transactional package/manifest/semantic-validation workflow. Standard BC1–BC5 DDS output is available from caller-described untiled Xenos 2D mips. Still not an Xbox 360 platform package or executable build. |
| Xbox 360 format/SDK/runtime compatibility | Partial / unverified | Bounded Xenos 2D/3D untile primitives and a caller-described 2D Xenos-mip-to-standard-DDS output path exist. No proprietary XPR/XG writer, packed mip-tail reconstruction, shader compiler, XEX or target-hardware certification. |
| Preserve existing UI and architecture | Implemented in source / statically checked | Changes are additive to existing WPF project; runtime regression still pending. |

## Engineering requirements

| Requirement | Status | Notes |
|---|---|---|
| Separate services/models/UI components | Implemented | New mesh, MTL and package services; dedicated mesh repair window. |
| Asynchronous long operations | Partial | Mesh repair runs on background task; texture batch already asynchronous. Directory scan and some analysis are asynchronous. |
| Progress for batch operations | Implemented in existing pipeline | Texture batch progress is exposed. Mesh repair currently shows indeterminate progress rather than per-face percentage. |
| Safe output/no source overwrite | Implemented in new services | Mesh output refuses same/existing file; package manifest refuses overwrite; texture/OBJ prep have path protections. |
| Path traversal/reparse protection | Extended | Package builder, manifest verifier and semantic validator reject unsafe relative paths and reparse-point traversal; package path identity now follows host filesystem case sensitivity. Semantic validation checks OBJ/MTL dependencies remain inside the package root. |
| No unnecessary NuGet dependencies | Implemented | No new package references added. |
| Backups | Partial | Work performed on a separate extracted copy; no in-place original files changed. No per-file backup snapshots created inside the package. |

| Xenos mip source-size planning | Extended / verified | Public 2D/3D minimum addressed-source-size helpers; per-level and aggregate address-work limits; exact-length and truncated-payload regressions. Does not infer packed mip tails or container metadata. |
| Xenos 2D mip to standard DDS export | Extended / verified | Validates explicit mip dimensions/block sizes, untile/endian processing and standard BC1–BC5 DDS writing; no proprietary XPR/XG output or packed mip-tail inference. |
| Typed Xbox 360 memory estimate validation | Extended / verified | Rejects negative or inconsistent texture/volume totals and geometry allocations smaller than logical payloads before aggregation. |

## Tests and verification

| Requirement | Status | Notes |
|---|---|---|
| Existing custom regression runner | Present / verified | Latest Windows .NET 10 run #1259: **385 passed / 0 failed**. |
| New mesh repair regression coverage | Verified in CI | Duplicate weld, degenerate removal, unused removal, attributes/sections, winding, negative indices, overwrite guard and simplification. |
| MTL manifest regression coverage | Verified in CI | Material export, texture path and overwrite guard. |
| Package manifest regression coverage | Verified | SHA-256 inventory, explicit non-executable status, overwrite guard, tampering, missing/unexpected files and unsafe paths. |
| Package semantic dependency regression coverage | Verified / extended | Quoted OBJ/MTL paths, map options with negative numeric values, missing textures, undefined materials, traversal rejection and cancellation; four semantic-report exporter checks are verified in CI.
| Build | Verified in Windows CI | Both WPF and regression projects built in Release on .NET 10.
| Runtime/WPF UI tests | Not executed | CI compiles the WPF application; manual interactive testing still requires a Windows desktop session. |
| Xbox 360 SDK/hardware validation | Not executed | No platform SDK/hardware environment supplied.


## Codex continuation — dependency-closed package stage

| Requirement | Status | Evidence / limitation |
|---|---|---|
| Integrated selected-OBJ preparation workflow | Extended in this increment | New WPF action invokes the package builder, then creates a manifest and revalidates the output. The UI supports multi-selection and the service accepts multiple OBJ paths. |
| Dependency closure for OBJ → MTL → texture maps | Implemented in source via existing preparation service + orchestration | Existing `ObjPreparationService` copies referenced MTL and map dependencies; new builder merges staged results. Unresolved or out-of-root references remain warnings, not silently included. |
| Shared dependency deduplication | Extended in this increment | SHA-256 equality is required for same relative path; conflicting content at same path stops packaging. |
| No-overwrite package output | Extended in this increment | Destination must be new or empty; all files are preflighted; committed files are rolled back if commit fails. |
| Package output structural revalidation | Integrated in WPF workflow | Runs existing directory scan and compatibility analysis after manifest creation. It does not prove console compatibility. |
| Multi-model package UI selection | Extended / verified build | Main Asset Browser DataGrid supports Ctrl/Shift multi-selection and a **Prepare OBJ Package** action with cancellation. The Xbox 360 Compatibility Engine retains its own selected-OBJ package workflow. |
| Xbox 360 executable/package generation | Not implemented | Requires legitimate SDK/toolchain and target build inputs. |


## Semantic package validation — 12 December 2026

| Requirement | Status | Evidence / limitation |
|---|---|---|
| OBJ → MTL → texture reference validation | Extended / verified | New `PreparedPackageSemanticValidator` checks quoted library and texture paths, `usemtl` declarations, missing dependencies, unsafe paths and reparse points with bounded reads and cancellation. |
| Package workflow integration | Implemented / verified | Dependency-closed package creation and standalone package-manifest creation run semantic validation and display the result alongside SHA-256 integrity verification. |
| Windows .NET 10 CI | Verified | Run #1217: both Release builds succeeded with **0 warnings / 0 errors**; **334 passed / 0 failed**. |

## DX10 BC4 and spreadsheet export — 12 December 2026

| Requirement | Status | Evidence / limitation |
|---|---|---|
| DX10 BC4 mip-aware report estimates | Verified | DDS-declared mip counts are used consistently for BC4 alongside BC1/BC2/BC3/BC5; one- and two-mip fixtures cover the distinction. |
| Compatibility issue CSV export | Implemented / verified | Dashboard exports quoted issue rows; tests cover commas, multiline text and formula-leading cell neutralization. |
| Engine-window compressed-memory alternatives | Extended / verified | BC4 appears beside BC1/BC2/BC3/BC5 in the engine's alternative DDS scenarios; values remain logical estimates only. |
| Windows .NET 10 CI | Verified | Run #1316: **413 passed / 0 failed**, both Release builds with **0 warnings / 0 errors**. Includes streamed DDS output, Xenos 2D untile-to-DDS output, package path-boundary checks, typed resource-planner validation and mesh duplicate-face analysis. |


## Package progress reporting and planner integrity — 13 December 2026

| Requirement | Status | Evidence / limitation |
|---|---|---|
| Prepared-package live progress | Verified | Builder reports OBJ preparation, dependency staging, package-file commit and completion; Asset Browser displays the current stage and keeps cancellation available. |
| Typed resource estimate integrity | Verified | 2D/3D texture entries, aggregate totals, budget utilization/status and geometry byte counts are revalidated before combined planning. |
| DX10 resource miscFlag validation | Verified | Reserved/unsupported bits rejected by both texture conversion and compatibility inspection. |
| Regression and build verification | Verified | Windows .NET 10 CI #1334: 426 passed / 0 failed; both Release builds with 0 warnings / 0 errors. |
| Native console packaging | Not implemented | No XPR/XG resource packaging, shader compilation or XEX generation is claimed. |
