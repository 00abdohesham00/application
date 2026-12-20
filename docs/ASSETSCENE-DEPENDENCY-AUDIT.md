# AssetScene dependency audit

The desktop **Audit AssetScene Dependencies** action reads an existing AssetScene v1 JSON file and writes a separate JSON audit report. It does not modify the source file.

The audit:

- Applies the core AssetScene structural and cross-reference validator.
- Inventories mesh, material, texture, skeleton and animation-clip nodes.
- Emits typed dependency edges for submesh material bindings, mesh skin skeletons, material texture slots and animation skeleton bindings.
- Resolves a reference only when exactly one target with the expected asset kind and ID exists. Missing and ambiguous references remain unresolved.
- Records the source filename and SHA-256, validation findings, graph nodes and graph edges.
- Writes through a temporary file and refuses to overwrite the source or an existing report. The UI exposes cancellation.

A dependency-closed and structurally valid AssetScene is still only an engine-neutral intermediate. This audit does not create native Xbox 360 XPR/XG resources, shader microcode, executable/runtime integration or a playable title package.


## Pipeline dependency manifest

The AssetScene pipeline's WriteSceneStage now writes `assetscene.dependencies.v1.json` next to `assetscene.v1.json`. The manifest contains the typed graph and SHA-256 of the exact AssetScene JSON bytes. It is deterministic for identical source scenes (no generation timestamp), read back before publication, and included in `run-record.json` output hashes. The pipeline refuses publication if dependency resolution is not closed or the manifest cannot be read back consistently.

The desktop dependency-audit report remains a separate user-invoked audit and includes validation findings and a source hash. Neither report represents a native Xbox 360 load-order/resource package.


## Aggregate readiness verification of AssetScene dependency manifests

The prepared-package readiness auditor recognizes both the pipeline-standard assetscene.v1.json filename and named *.assetscene.v1.json documents. When a paired assetscene.dependencies.v1.json (or named companion) exists, it verifies the manifest schema, rejects duplicate JSON properties, recomputes the paired scene SHA-256, rebuilds the typed dependency graph, and compares the complete graph. A missing companion is informational for legacy packages; a present but stale or inconsistent companion is a failure.


## Prepared-package AssetScene batch stage

The unified prepared-package geometry pipeline now imports discovered OBJ files into typed AssetScene documents before PSMB conversion. Each output is validated, serialized and read back, paired with a deterministic typed dependency manifest linked to the exact scene SHA-256, and included in the aggregate readiness audit. OBJ coordinate conventions remain explicitly unknown unless a caller supplies a conversion policy; the batch stage does not decode or embed MTL image payloads.


## AssetScene batch reconciliation

Prepared-package AssetScene batch items bind the source OBJ, generated scene and dependency manifest by SHA-256. The aggregate readiness audit validates each file, reconciles mesh/material totals, rejects unsafe or duplicate paths, and checks that the batch report describes the exact generated scene/manifest inventory. Modifying a source OBJ after import therefore invalidates the batch reconciliation result even when the generated AssetScene and its paired dependency manifest remain internally valid.
