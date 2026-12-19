# AssetScene → PSMB static-mesh bridge

AssetScenePsmBExporter is a loss-aware bridge for static triangle-list geometry. It reads typed position, normal and UV streams from assetscene.v1, writes a temporary OBJ representation, and delegates serialization to the existing IndexedMeshBufferExporter. The resulting PSMB candidate is read back by IndexedMeshBufferReader before the destination is published.

## Preserved

- Triangle topology and submesh index ranges.
- Position, normal and UV values for supported Float2 / Float3 / Half2 element layouts.
- Submesh/material labels.
- The existing PSMB writer's tangent generation, partitioning, 16-bit index constraints, file-size limits and strict read-back checks.
- UV orientation is compensated for the OBJ loader's Wavefront V inversion.

## Explicit limitations

- Skinned meshes, blend streams, skeletons and animation clips are rejected rather than silently stripped.
- Material shader parameters, source features, alpha/two-sided state, texture-slot bindings, texture payloads and game-profile metadata are not stored in PSMB; structured loss messages are returned.
- Tangents are regenerated through the OBJ pipeline; binormal and vertex-color streams are omitted.
- Only triangle-list meshes are supported. Coordinate transforms are supplied explicitly through MeshCoordinateTransform; no coordinate-system guess is made.
- This is an engine-neutral intermediate serialization path, not an Xbox 360-native mesh format or proof of in-game compatibility.

The bridge reuses the production writer/reader rather than introducing a second PSMB serializer. It writes its intermediate OBJ under a unique temporary directory and removes that directory after success or failure. Existing destination files are never overwritten.
