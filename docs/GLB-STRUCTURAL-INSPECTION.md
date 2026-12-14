# GLB 2.0 structural inspection

`GlbStructuralInspector` performs bounded, read-only validation of a binary glTF (GLB) 2.0 container. `GlbGeometryImporter` adds a first geometry-extraction path for supported embedded-buffer triangle meshes.

## Checks performed

- Requires the GLB magic, version 2, and an exact match between the declared and actual container lengths.
- Requires a first JSON chunk, four-byte chunk alignment, bounded chunk count, and in-file chunk ranges.
- Allows one JSON chunk and at most one BIN chunk; the BIN chunk must immediately follow JSON.
- Parses the JSON chunk as strict UTF-8 and JSON with a bounded nesting depth.
- Requires `asset.version` to be `2.0`.
- Validates the optional embedded buffer declaration against the BIN chunk, including the GLB maximum three-byte padding allowance.
- Reports mesh, node, material and embedded-buffer counts; unknown chunk types are skipped with warnings.
- Validates bufferView ranges and references, four-byte offsets, optional stride/target values, accessor component/type/count/alignment and element bounds, plus node-to-mesh references.
- Validates sparse accessor counts, index component types, sparse bufferView references, offset alignment, forbidden sparse byte strides and index/value payload ranges. Sparse-only accessors (without a base bufferView) are supported.
- Enforces a 512 MiB file limit and a 32 MiB JSON chunk limit, rejects source-path reparse points, and observes cancellation.

## Initial geometry extraction\n\n`GlbGeometryImporter.ExportObj(glbPath, outputObjPath, cancellationToken)` extracts triangle-list primitives using non-sparse FLOAT VEC3 POSITION accessors and optional unsigned scalar indices (UNSIGNED_BYTE, UNSIGNED_SHORT or UNSIGNED_INT). It validates index bounds, finite coordinates, aggregate vertex/triangle limits, and writes to a temporary sibling file before publishing the OBJ. If a primitive has no index accessor, sequential vertex indices are used. The OBJ can then enter the existing OBJ preparation and PSMB read-back pipeline.\n\nThis is an initial mesh-local geometry path, not a complete glTF importer. It does not apply node transforms, decode sparse POSITION accessors, normals, UVs, materials, skins, morph targets or animations; non-triangle primitive modes are rejected rather than guessed. Mesh definitions are exported once each, so scene instancing is not expanded.\n\n## Deliberate limitations

The structural inspector validates accessor metadata and bounds, including sparse payload ranges, but does not read sparse index values. The initial geometry importer decodes only the supported non-sparse POSITION and index accessors described above; it does not yet convert GLB directly into PSMB. A structurally valid GLB is not proof of correct geometry, material fidelity, source-game compatibility, Xbox 360 resource compatibility, or a playable port.

## Use

The service is available to other workflows through `GlbStructuralInspector.Inspect(path, cancellationToken)`. It currently provides a structural report and does not change the source file.
