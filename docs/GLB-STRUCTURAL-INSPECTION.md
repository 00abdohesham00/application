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

This remains a deliberately bounded glTF subset, not a complete importer. When nodes and scenes are present, the importer resolves the default scene (or scene zero when the default is omitted), traverses its roots and descendants, composes column-major node matrices or TRS transforms, applies world transforms to positions, applies inverse-transpose transforms and normalization to normals, and expands repeated mesh instances. Mirrored transforms reverse triangle winding. A GLB without a node graph retains the mesh-definition fallback. Invalid child/mesh references, multiple parents, active-scene cycles, conflicting matrix/TRS declarations, non-finite or non-affine matrices, non-normalized quaternions, scene roots without a node table and singular normal transforms are rejected before output publication. Material-to-mesh binding, skins, morph targets, animations and non-triangle primitive modes remain unsupported in the geometry/PSMB path. A separate material extractor records supported PBR factors and extracts embedded PNG/JPEG image payloads. Geometry limits align with the existing OBJ reader.

## Deliberate limitations

The structural inspector validates accessor metadata and sparse payload ranges. The geometry importer also applies sparse indices and values for the supported FLOAT attributes and scalar triangle indices. The direct PSMB bridge composes this supported geometry subset with the existing OBJ-to-PSMB conversion. It does not include material data in the PSMB mesh payload. A structurally valid GLB is not proof of correct geometry, material fidelity, source-game compatibility, Xbox 360 resource compatibility, or a playable port.

## Use

The structural inspector is available through `GlbStructuralInspector.Inspect(path, cancellationToken)`. The geometry bridge and WPF workflow write only a separate output file and never modify the source GLB.

## Material and embedded image extraction

`GlbMaterialTextureExtractor.Extract(glbPath, outputDirectory, cancellationToken)` writes a separate output directory containing `materials.json` and byte-for-byte copies of embedded PNG/JPEG image bufferViews. The manifest records material names, base-color factors, metallic/roughness factors, emissive factors, alpha mode/cutoff, double-sided state and supported texture-slot-to-image links. It validates image MIME signatures, bounds each extracted image to 64 MiB and aggregate image output to 512 MiB, limits the image/material inventory, records source and extracted-image SHA-256 hashes, observes cancellation, stages the complete directory privately and publishes it only after successful completion. Existing output directories are never overwritten.

Images stored as external URIs or data URIs are currently reported but not extracted. PNG/JPEG payloads are signature-checked, not fully decoded; texture samplers, KHR texture transforms, other glTF extensions, shader generation, pixel transcoding and Xenos-native texture packing remain outside this feature. The WPF workspace exposes this as **Extract GLB Materials**, with a cancellation control. The result is a material/texture interchange package, not an Xbox 360-ready asset.
