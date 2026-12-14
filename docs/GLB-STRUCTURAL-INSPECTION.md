# GLB 2.0 structural inspection

`GlbStructuralInspector` performs bounded, read-only validation of a binary glTF (GLB) 2.0 container. `GlbGeometryImporter` extracts supported embedded-buffer triangle meshes to OBJ. `GlbToPsmbConversionService` then runs that OBJ through the existing tangent-generation and PSMB exporter/read-back validator; the WPF workspace exposes this bridge as **Convert GLB to PSMB**.

## Checks performed

- Requires the GLB magic, version 2, and an exact match between the declared and actual container lengths.
- Requires a first JSON chunk, four-byte chunk alignment, bounded chunk count, and in-file chunk ranges.
- Allows one JSON chunk and at most one BIN chunk; the BIN chunk must immediately follow JSON.
- Parses the JSON chunk as strict UTF-8 and JSON with a bounded nesting depth.
- Requires `asset.version` to be `2.0`.
- Validates the optional embedded buffer declaration against the BIN chunk, including the GLB maximum three-byte padding allowance.
- Reports mesh, node, material and embedded-buffer counts; unknown chunk types are skipped with warnings.
- Validates bufferView ranges and references, four-byte offsets, optional stride/target values, accessor component/type/count/alignment and element bounds, plus node-to-mesh references.
- Validates sparse accessor counts, index component types, sparse bufferView references, offset alignment, forbidden sparse byte strides and index/value payload ranges. Sparse-only accessors (without a base bufferView) are supported for the implemented float and normalized-integer vertex streams and scalar indices.
- Enforces a 512 MiB file limit and a 32 MiB JSON chunk limit, rejects source-path reparse points, and observes cancellation.

## Initial geometry extraction

`GlbGeometryImporter.ExportObj(glbPath, outputObjPath, cancellationToken)` extracts triangle-list primitives from embedded buffer data. It supports FLOAT VEC3 POSITION accessors, FLOAT or normalized signed BYTE/SHORT VEC3 NORMAL accessors, FLOAT or normalized unsigned BYTE/SHORT VEC2 TEXCOORD_0 accessors, and optional unsigned scalar indices (UNSIGNED_BYTE, UNSIGNED_SHORT or UNSIGNED_INT). Base accessors may be bufferView-backed or sparse-only; sparse overrides are applied in ascending, unique index order for supported float/normalized-integer attributes and triangle indices. Sparse index/value payloads are read from tightly packed embedded bufferViews. Accessor strides are honored for vertex attributes; index bufferViews with byteStride are rejected because index elements must be tightly packed. JSON and BIN chunks are exposed as read-only memory slices over the single bounded source buffer, avoiding additional full-size chunk copies; the importer also checks that source length did not change between initial inspection and its read. It validates finite attribute values, matching attribute counts, index bounds and aggregate geometry limits, then writes to a temporary sibling file before publishing the OBJ. If a primitive has no index accessor, sequential vertex indices are used. The OBJ can enter the existing OBJ preparation pipeline. For a direct single-file bridge, `GlbToPsmbConversionService.Convert(glbPath, outputPsmbPath, transform, options, cancellationToken)` stages the temporary OBJ and PSMB beside the requested destination, validates the PSMB through `IndexedMeshBufferReader`, and publishes the final `.psmb` only after successful read-back. It also writes a sibling `.psmb.json` audit manifest containing source/output SHA-256 hashes, byte lengths, geometry totals, validation status and explicit limitations. The source is hashed before and after conversion to detect changes during processing; an existing mesh or sidecar is never overwritten, and cancellation/failure removes the private staging directory. The mesh and sidecar are published as a pair with rollback if the sidecar move fails. The desktop workflow provides source/output dialogs and a cancellation control.

This remains a deliberately bounded glTF subset, not a complete importer. When nodes and scenes are present, the importer resolves the default scene (or scene zero when the default is omitted), traverses its roots and descendants, composes column-major node matrices or TRS transforms, applies world transforms to positions, applies inverse-transpose transforms and normalization to normals, and expands repeated mesh instances. Mirrored transforms reverse triangle winding. A GLB without a node graph retains the mesh-definition fallback. Invalid child/mesh references, multiple parents, active-scene cycles, conflicting matrix/TRS declarations, non-finite or non-affine matrices, non-normalized quaternions, scene roots without a node table and singular normal transforms are rejected before output publication. Materials, skins, morph targets, animations, non-FLOAT attribute encodings and non-triangle primitive modes remain unsupported. Geometry limits align with the existing OBJ reader.

## Deliberate limitations

The structural inspector validates accessor metadata and sparse payload ranges. The geometry importer also applies sparse indices and values for the supported FLOAT attributes and scalar triangle indices. The direct PSMB bridge composes this supported subset with the existing OBJ-to-PSMB conversion; it does not broaden the GLB decoder's attribute coverage. A structurally valid GLB is not proof of correct geometry, material fidelity, source-game compatibility, Xbox 360 resource compatibility, or a playable port.

## Use

The structural inspector is available through `GlbStructuralInspector.Inspect(path, cancellationToken)`. The geometry bridge and WPF workflow write only a separate output file and never modify the source GLB.
