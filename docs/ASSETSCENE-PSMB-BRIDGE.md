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

## Reverse bridge: PSMB → AssetScene

`AssetScenePsmBImporter` reads PSMB v1/v2 through the production reader and constructs a typed `assetscene.v1` scene. It creates typed position, normal, UV and (for PSMB v2) tangent streams, a UInt32 triangle index buffer, one submesh per PSMB partition, and material assets for the stored labels. It records the source file SHA-256 and decoder provenance.

The desktop workflow adds **Import PSMB AssetScene** and **Cancel PSMB AssetScene**. It stages the JSON beside the destination, reads it back through strict `AssetSceneJson`, validates the scene, and only then publishes the file. Existing outputs are never overwritten.

The reverse bridge applies a 192 MiB generated-payload safety ceiling. PSMB contains no coordinate-system declaration, so the importer uses the model's `CoordinateSystem.Unknown` placeholder and returns an explicit warning; the user must confirm coordinates before any game-target conversion. PSMB labels do not reconstruct shaders, textures, skeletons or animations. PSMB v1 has no tangent frame; no tangent data is fabricated. The exporter resolves semantics by both stream and element identity, including interleaved vertex layouts.

Focused tests cover typed import, v1 compatibility without fabricated tangents, v2 tangent preservation, provenance/hash, unknown-coordinate warning, multi-material partitions, cancellation, interleaved vertex layouts, and PSMB → AssetScene → PSMB read-back. Windows CI run #4158 passed: WPF Release build succeeded with 0 warnings and 0 errors; ObjAssetScene.Tests reported 26 passed / 0 failed; all configured focused suites passed. Full regression was skipped by feature-branch CI policy. The round trip validates structural consistency only, not native Xbox 360 compatibility.


Coordinate metadata now distinguishes an explicitly unknown source convention from the right-handed Y-up/Z-forward convention. OBJ imports that do not declare axes use the all-unknown representation; conversion must not infer a basis from the file extension or visual geometry.


### OBJ/MTL diffuse texture payloads

The OBJ AssetScene adapter now resolves supported MTL `map_Kd` image paths and decodes PNG, JPEG, BMP and TIFF images into linear-memory BGRA8 sRGB TextureAsset payloads. Import is bounded by a 64-unique-texture cap and a 256 MiB aggregate decoded-payload budget in addition to the existing per-image limits; over-budget bindings are explicitly skipped and reported. Material `diffuse` slots reference the resulting content-derived texture IDs. Each texture records the original image SHA-256 and a decode step. Missing and unsupported image files remain explicit losses; they are never represented by placeholder bytes. The conversion is an interchange decode only and does not claim native PS4 or Xbox 360 texture compatibility.


The prepared-package AssetScene batch report now counts embedded textures per scene and in aggregate. The readiness auditor reloads each scene and reconciles mesh, material and texture totals against the report. The WPF pipeline summary displays all three asset counts. PSMB export remains explicitly loss-aware: it records that texture-slot bindings and texture payloads are not represented by the PSMB format.


### AssetScene → Xenos RGBA8 surface intermediate

`AssetSceneXenosTextureEncoder` now accepts one linear, non-array 2D AssetScene texture whose embedded payload is explicitly RGBA8 or BGRA8. It validates the base-mip descriptor and exact byte length, requires the caller to supply a 32-pixel-aligned pitch and Xenos endian mode, converts BGRA channel order to RGBA, and delegates address mapping/endian handling to the existing Xenos surface encoder.

Before returning, the encoder independently untile-reads the generated payload and compares every logical pixel byte against the normalized RGBA source. It returns source/output SHA-256 identities and explicit limitations. Compressed formats, non-linear layouts, arrays, volumes, cubemaps and multi-level mip chains are rejected rather than guessed or silently flattened. This is an in-memory Xenos-tiled surface intermediate only; native XPR/XG resource metadata, mip-tail allocation and runtime binding are not generated.


### Prepared-package Xenos texture batch

The unified prepared-package geometry pipeline now processes embedded AssetScene textures after OBJ/MTL import. Supported single-level linear RGBA8/BGRA8 2D textures are written as separate Xenos-tiled RGBA8 payloads under `Xbox360-Preparation/AssetSceneXenosTextures`. The pipeline requires an explicit endian mode, pads pitch to the next 32-pixel boundary, and writes a source-scene/source-texture/output-hash report. Unsupported texture kinds, layouts, formats and mip counts are listed as skipped rather than coerced.

The batch report records the explicit RGBA8 output format together with each source texture's original format, color-space, alpha mode and mip count. The readiness auditor reloads each source AssetScene, checks source and payload hashes and all recorded metadata, regenerates each tiled payload with the recorded settings, and reconciles the exact output file inventory and aggregate byte count. The desktop pipeline exposes the endian selection and reports converted/skipped totals. These payloads remain intermediate Xenos surfaces, not native XPR/XG resources or proof of game runtime compatibility.
