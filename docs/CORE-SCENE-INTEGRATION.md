# Scene integration: SceneModel <-> AssetScene, PSMB and GLB bridges

Branch `claude/core-asset-model-integration`. Code: `PortingStudio.Core/Interchange/*`, `PortingStudio/Services/SceneAssetBridge.cs`, tests in `PortingStudio.SceneIntegration.Tests`.

## The two models and how they relate

| | `SceneModel` (Codex, `scene` v1) | `AssetScene` (`assetscene.v1`) |
|---|---|---|
| Role | lightweight, reference-oriented view: ids, counts, buffer offsets, relationships | rich typed model that *owns* vertex streams, semantics, index data, joint transforms, key values, pixel data |
| Mesh data | `VertexStride`, offsets/lengths into a buffer, one `MaterialId` per mesh | N streams with typed elements, index format/primitive, submeshes (material, base vertex, joint palette), coordinate system |
| Provenance | one `AssetProvenance` per asset (coarse confidence string) | structured `Provenance` (source ref, decoder, 5-level confidence, steps, losses, warnings) |

`SceneModel` alone cannot hold everything, so conversion produces a **triple**: `SceneModel` + `SceneSidecar` (layouts, transforms, key values, exact provenance) + a **buffer set** (all bulk bytes, deterministic, 16-byte aligned). Nothing is dropped: whatever the lightweight view cannot express is *relocated* to the sidecar/buffers and reported.

## Conversion rules (`SceneConverter`)

AssetScene -> SceneModel (`ToScene`)
* The source scene is validated first; an invalid source produces `SRC-*` errors and no output.
* One `SceneMesh` per submesh (`<meshId>#subN`, or the mesh id when there is exactly one). Per-submesh materials therefore survive in the SceneModel. A mesh without submeshes exposes its whole index buffer as one unassigned range (reported `MSH-NO-SUBMESH`).
* Base vertex is folded into `VertexOffset`/`VertexCount`; indices stay relative to it (reported).
* **Index width:** the SceneModel validator measures index ranges as 32-bit, so indices are widened to little-endian uint32 in the buffer set (reported `IDX-WIDENED`) and narrowed back on the reverse path (range-checked, `IDX-NARROW`).
* `VertexBufferLength`/`IndexBufferLength` are the length of the containing buffer set (this is how the SceneModel validator interprets them).
* Bones get deterministic ids `<skeleton>/bone<N>`; one animation track per channel.
* Animation duration is extended when keys exceed it (reported); the original stays in the sidecar.
* Provenance confidence is coarsened to high/medium/low/unknown; the exact level is in the evidence text and the sidecar.

SceneModel (+ sidecar + buffers) -> AssetScene (`FromScene`)
* SceneModel is authoritative for ids, names, references, hierarchy and which assets exist; the sidecar is authoritative for layouts and values. Disagreements that change *meaning* (buffer offsets, counts, texture hash/size, key times, bone count) are **errors** (`*-MISMATCH`, `TEX-HASH`), never silently resolved. Benign edits (re-pointed material, re-parented bone, re-targeted track, rename) are applied and reported as `Transformed`.
* Buffer set integrity: length and SHA-256 are verified; every sidecar range is bounds-checked.
* Assets removed from the SceneModel are reported as `Discarded`; references left dangling by skipped assets are dropped *with a diagnostic* (`REF-*-DROPPED`).
* **No sidecar:** nothing is invented. Meshes (`MSH-NO-LAYOUT`), textures (`TEX-NO-PIXELS`), animation (`ANM-NO-KEYS`) cannot be produced. Materials and skeleton hierarchy can be produced only with `AllowApproximation = true`, labelled `Approximated` (default material state; identity joint transforms).
* The result's `Complete` flag is true only when an asset exists and no error diagnostics were raised.

Diagnostic kinds: `Transformed`, `Approximated`, `Unsupported`, `Missing`, `Discarded`, `Relocated`, `Invalid` (each with severity, stable code, asset id, message).

## Interchange package

`SceneInterchangePackage` writes `scene.json`, `scene.sidecar.json`, `scene.buffers.bin` and a SHA-256 manifest to a staging folder, reads it back, then publishes atomically; `Read` verifies hashes, rejects unexpected/missing/duplicate files and duplicate JSON properties. Refuses to write a result that has errors.

## Bridges to existing workflows (`SceneAssetBridge`, WPF project)

* **PSMB** -> AssetScene: uses the existing validating `IndexedMeshBufferReader` (v1 and v2). Submeshes become one vertex stream (position, normal, uv, optional tangent) with per-submesh base vertex; material names become name-only materials (explicitly labelled); an empty material name is recorded as a loss.
* **GLB skeletal import** -> AssetScene: uses the existing `GlbSkeletalInterchangeImporter` result. Skin weights are written as UByte4 indices + Float4 weights (more than four influences are pruned and renormalized, **recorded as a loss**); local joint transforms are *derived* from inverse-bind matrices (declared in provenance); the animation clip becomes translation/rotation/scale channels with linear interpolation recorded as an assumption; glTF material indices are kept in submesh names and losses because that import path carries no material data.
* The WPF project now references `PortingStudio.Core`; no existing service, window or workflow was changed.

## Verification

* `PortingStudio.SceneIntegration.Tests` (137 checks) is platform-neutral: it compiles the real PSMB reader, GLB skeletal importer, validators and the bridge as linked sources. It includes malformed-input, tamper, boundary (65 535 vertices, zero indices), determinism and mutation-fuzz checks (921 mutated documents reached the converter without an exception).
* The PSMB test files are written by an independent byte-level writer in the test; the GLB fixture is the existing skinned-GLB builder.

## Limitations

* No PS4 proprietary decoding, encrypted PKG/PFS access, or native Xbox 360 serialization is implemented here.
* The UI does not call the converter yet; there is no export command in the desktop application.
* AssetScene -> PSMB (writing) is not implemented; the existing exporter remains the only PSMB writer.
* Materials from GLB are not carried on the skeletal path (use the existing GLB material extractor); OBJ/MTL and DDS importers do not have bridges yet.
* The two scene models are bridged, not unified. A future decision may merge them.
* Fixtures are synthetic; nothing is validated against real game data.
