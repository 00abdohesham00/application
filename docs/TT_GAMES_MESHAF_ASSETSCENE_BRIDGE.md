# TT Games MESH 0xAF provisional AssetScene bridge

`TtGamesMeshAfAssetSceneAdapter` bridges the existing bounded DX11/NXG position and index candidates into the shared `AssetScene` model.

## Output behavior

- Each viable index-base interpretation becomes a separate `MeshAsset`. Competing hypotheses are never merged or silently selected.
- Position values are copied into a single Float3 vertex stream.
- Mapped local indices are written as UInt16 triangle-list indices because the preview builder only admits 16-bit source-index candidates and explicitly labels the topology as an assumption.
- The mesh coordinate convention remains `CoordinateSystem.Unknown`.
- Provenance records the source SHA-256, parser, part/list identifiers, index-base hypothesis and triangle-list assumption.
- Provenance confidence is `Hypothesis`, with explicit warnings that retail geometry and Xbox 360 readiness have not been verified.
- Normals, tangents, UVs, colors, skinning, materials, transforms and non-position vertex streams are not invented.

The resulting scene is structurally validated with `AssetSceneValidator` before it is returned. The GHG/GSC inventory window exposes **Provisional AssetScene JSON...** to verify the source fingerprint, build the candidate scene, and write the JSON through a temporary file before publication. A structurally valid scene is not evidence that the proprietary source interpretation is correct.

## Limits

The bridge caps source bytes at 512 MiB, candidate parts at 100,000, aggregate scene vertices at 5,000,000 and aggregate indices at 15,000,000. It rejects a candidate part with more than 65,536 vertices because the currently supported source index values are 16-bit. Cancellation is checked between parts and during vertex/index packing.

## Evidence still required

The bridge has synthetic-fixture coverage only until tested against exact retail GHG/GSC files. Before treating any output as usable game geometry, confirm the parser layout, index byte order, topology, base-vertex convention, coordinate system, all required vertex streams, material bindings and draw ranges against retail samples and an independent viewer/runtime. This adapter does not produce native Xbox 360 resources.
