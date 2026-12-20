# Prepared-package skeletal asset integration

The prepared-package skeletal integration workflow adds a neutral skeletal mesh/skin/animation interchange document to an existing prepared asset folder and produces a separate palette-partition planning sidecar.

## Inputs

- An existing prepared package directory.
- A validated `.psskel.json` document created by the skeletal interchange workflow.
- An optional palette limit from 1 to 75 joints (default 75).

The source interchange must be outside the prepared package. The source document is validated before publication. Its bytes are copied without rewriting, so any imported animation clip and its tracks/keyframes remain available in the package.

## Outputs

- `Xbox360-Preparation/SkeletalAssets/skeleton.psskel.json`: original neutral skeletal interchange, including its optional animation.
- `Xbox360-Preparation/SkeletalAssets/skeleton.pspalette.json`: versioned palette partition output. Vertices are duplicated across palette batches when necessary; batch weights use palette-local joint indices and each batch carries the global-joint mapping.
- `package-manifest.skeletal.json`: supplemental full-package SHA-256 inventory, generated after the sidecars are published and independently verified.

The service stages the new sidecars, refuses to overwrite an existing skeletal output, checks cancellation while copying, and removes newly published outputs if manifest generation or read-back verification fails. The existing `package-manifest.json` is not overwritten; use the supplemental manifest for verification of the package after skeletal integration.

## Limitations

This is an integration of neutral interchange and palette-planning data. It does not convert skin weights into a confirmed Xbox 360 vertex-fetch declaration, serialize native XG/XPR resources, compile a skinning shader, package animation for a specific engine, decode proprietary PS4 animation/model files, or prove compatibility with LEGO Batman 3 or LEGO DC Super-Villains. The 75-joint default is a conservative planning cap, not a verified hardware specification.


## Palette sidecar read-back validation

Both the combined GLB package builder and the standalone prepared-package skeletal integration now reload the generated palette sidecar before publishing success. The loader checks schema and safety bounds, palette uniqueness and limits, local joint indices, normalized weights, batch index ranges, aggregate counts and (when the source mesh is supplied) global-joint mappings, source positions, source influence equivalence and exact source triangle order. This is structural/source-consistency validation only; it does not certify a target-console vertex format.


## Skinned vertex-stream payloads

Standalone skeletal package integration also writes `SkinnedVertexStreams` under the skeletal asset folder. This separate package contains per-palette-batch 60-byte vertex records and UInt32 indices, with source and palette SHA-256 references. The static mesh vertex-stream schema is not changed. The skinned writer verifies its binary payloads before the supplemental prepared-package manifest is created. These are application-defined intermediates, not native Xbox 360 GPU resources.


The skinned stream verifier checks aggregate output geometry totals against its batch payloads and enforces the exact 60-byte attribute declaration.


## Skeletal dependency graph integration

The prepared-package dependency analyzer also inventories `.psskel.json` assets and links them to their paired `.pspalette.json` sidecar and (when present) the sibling `SkinnedVertexStreams` / `skinned-vertex-streams` package. The palette sidecar is loaded against its sibling skeletal interchange, validating source vertex/triangle totals, global-joint mappings, per-batch palette limits, local joint indices, normalized weights, geometry ranges and source triangle consistency before the dependency edge is marked resolved. A present-but-tampered palette is therefore treated like a missing dependency, not accepted merely because its filename exists. The analyzer also verifies the skinned-stream manifest and payload hashes before adding per-batch vertex and index payload edges. Skeletal-only prepared packages are valid dependency-analysis inputs; an OBJ model is not required when the package is based on GLB/PSMB and skeletal interchange. Missing palette partners, inconsistent palette data or invalid/missing stream payload references are reported as unresolved dependencies. These checks are package-structure and integrity checks, not native Xbox 360 compatibility claims.


## Unified geometry and skeletal pipeline

The **Build Geometry Pipeline** action can optionally accept an external validated .psskel.json source. The service validates that source before publishing geometry outputs and rejects a source located inside the prepared package. When selected, the same pipeline generates the neutral skeletal package, palette partitions, verified skinned vertex/index streams, and animation streams when the interchange contains a clip. It then verifies the supplemental package-manifest.skeletal.json and requires the aggregate readiness auditor to report PASS for the skeletal manifest, skinned streams and (when present) animation streams.

The WPF action asks whether to include skeletal assets and allows an explicit coordinate conversion to be applied consistently to mesh, inverse-bind matrices and local animation. If the aggregate audit fails after skeletal publication, the pipeline removes only the skeletal output directory and supplemental manifest created by that invocation, alongside its other newly published pipeline outputs. This is an optional integration stage; geometry-only runs remain supported. All outputs remain application-defined intermediates, not native Xbox 360 skinning or animation resources.


## Optional skeletal stage in the unified geometry pipeline

The WPF **Build Geometry Pipeline** can optionally integrate a validated skeletal interchange in the same run as OBJ/PSMB geometry, material shader-source packages, DDS/TGA texture preparation and static vertex/index streams. When selected, the source `.psskel.json` must be outside the prepared package. The pipeline validates it before publishing outputs, copies it into `Xbox360-Preparation/SkeletalAssets`, generates palette partitions and skinned vertex/index stream packages, and emits animation streams when the source contains clips.

The UI offers an explicit Yes/No/Cancel choice for skeletal integration, a file picker for the interchange, and a separate opt-in dialog for applying a scale/axis transform to the mesh and its local animation together. With no skeletal source selected, the pipeline remains a geometry/texture-only operation. The pipeline verifies the supplemental skeletal package manifest and requires PASS findings for skeletal package integrity, skinned streams and any generated animation streams before reporting success.

If a later stage fails, rollback removes only outputs published by the current invocation, including the supplemental skeletal manifest and its skeletal output directory. Original source interchange bytes remain unchanged. This workflow still produces application-defined intermediate packages, not native Xbox 360 skinning/animation resources.
