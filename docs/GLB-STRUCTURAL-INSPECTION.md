# GLB 2.0 structural inspection

`GlbStructuralInspector` performs bounded, read-only validation of a binary glTF (GLB) 2.0 container.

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

## Deliberate limitations

This inspector validates accessor metadata and bounds, including sparse payload ranges, but does not read sparse index values or decode accessor bytes into vertex/index geometry, inspect image payloads, validate animation semantics, resolve external resources, or convert GLB into the application's PSMB interchange format. A structurally valid GLB is not proof of correct geometry, material fidelity, source-game compatibility, Xbox 360 resource compatibility, or a playable port.

## Use

The service is available to other workflows through `GlbStructuralInspector.Inspect(path, cancellationToken)`. It currently provides a structural report and does not change the source file.
