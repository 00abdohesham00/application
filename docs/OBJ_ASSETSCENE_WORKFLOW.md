# OBJ/MTL to AssetScene workflow

The desktop skeletal-tools toolbar includes **Export OBJ AssetScene**. This workflow adapts the existing bounded `ObjMeshLoader` and `ObjMaterialLoader` output into the shared `assetscene.v1` contract.

## Preserved data

- Each material-separated OBJ part becomes one `MeshAsset`.
- Position, normal, texture-coordinate and generated tangent attributes are stored as typed vertex streams.
- Triangulated indices are stored in a validated UInt32 triangle-list index buffer.
- MTL ambient/diffuse/specular colors, shininess, opacity, illumination model and optional halo dissolve factor are retained as named material parameter arrays.
- A part's material reference is preserved when its MTL definition is available.
- Source OBJ SHA-256, path, length, loader identity, conversion step and warnings are recorded in provenance.

## Explicit constraints

OBJ does not provide a reliable coordinate-system declaration. Before import, the desktop action asks the user to confirm the recorded convention: right-handed, +Y up, +Z forward, one meter per unit. The adapter API requires a caller-supplied `CoordinateSystem`; it does not silently infer one.

MTL `map_Kd` paths are resolved by the existing loader, but image bytes are not decoded or embedded by this adapter. Two-sided rendering behavior is not defined by MTL and is recorded as a fallback. The current `ObjMeshData` API does not expose the source MTL library path/hash, so that provenance gap is also recorded. Missing material definitions leave the submesh material reference null and produce a warning; no fake material is created.

## Output safety

The desktop action writes a temporary sibling file, reads it back through `AssetSceneJson`, validates it with `AssetSceneValidator`, checks cancellation, and only then publishes the selected destination. A cancelled or failed operation removes temporary output and leaves the OBJ/MTL inputs unchanged.

The result is a neutral scene representation, not an Xbox 360-native resource package or proof of a playable game conversion.
