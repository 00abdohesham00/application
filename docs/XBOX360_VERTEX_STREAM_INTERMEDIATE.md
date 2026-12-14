# Xbox 360-oriented vertex-stream intermediate

## Scope

The writer converts a validated Porting Studio Mesh Buffer (PSMB v1 or v2) into an application-defined vertex/index stream package. It is a deterministic geometry interchange step between the PSMB mesh-preparation pipeline and future target-specific resource generation. The main window exposes **Export Vertex Streams** and **Cancel Vertex Streams**; the export creates a new timestamped package folder under the selected parent.

It is **not** a native Xbox 360 GPU resource, XG/XPR container, XDK vertex declaration, or hardware compatibility claim. The format names below describe the intermediate payload and must be mapped to an authoritative target declaration only when the required XDK/toolchain evidence is available.

## Package contents

- `portingstudio-xbox360-vertex-streams.json`: schema version, source PSMB SHA-256, submesh/material inventory, stream layout, payload lengths/hashes and explicit limitations.
- `submeshes/NNNN.vertices.bin`: one interleaved vertex stream per PSMB submesh.
- `submeshes/NNNN.indices.bin`: one UInt16 index stream per PSMB submesh.

The writer builds in a sibling staging directory, verifies the complete package by reading it back, and publishes the destination with a directory move. Existing destinations are never overwritten. Cancellation is checked during source reading, hashing and payload conversion; staging is removed on failure. The regression harness cancels after staged vertex bytes begin to be written and verifies that the package destination remains unpublished and the staging directory is removed.

## Vertex layouts

All values are little-endian in this intermediate package.

### PSMB v1 source (24-byte stride)

| Attribute | Format label | Offset | Bytes |
|---|---|---:|---:|
| POSITION | FLOAT3 | 0 | 12 |
| NORMAL | SHORT4N | 12 | 8 |
| TEXCOORD0 | FLOAT16_2 | 20 | 4 |

### PSMB v2 source (32-byte stride)

| Attribute | Format label | Offset | Bytes |
|---|---|---:|---:|
| POSITION | FLOAT3 | 0 | 12 |
| NORMAL | SHORT4N | 12 | 8 |
| TANGENT | SHORT4N | 20 | 8 |
| TEXCOORD0 | FLOAT16_2 | 28 | 4 |

- Position components remain float32 and are checked for finite values.
- Normal and tangent xyz components are normalized and quantized to signed 16-bit normalized values. Normal w is zero; tangent w stores handedness.
- UV components are converted to finite IEEE-754 binary16 values. Values outside the finite half-float range are rejected instead of becoming infinity.
- Indices remain unsigned 16-bit values and are rechecked against each submesh vertex count.

## Verification

The package verifier checks schema and totals, exact expected relative payload names, path traversal and reparse-point safety, payload sizes and SHA-256 hashes, exact attribute layout declarations, finite position/UV values, normalized normal/tangent frames, index bounds and unexpected files.

A successful verification proves only that this intermediate package is internally consistent. It does not prove XDK acceptance, correct GPU fetch constants, target stream alignment, console-native byte order, title-specific vertex semantics or game rendering.

## Explicitly not implemented

- Native Xbox 360 XG/XPR resource headers or GPU fetch constants.
- XDK compilation or validation of a native vertex declaration.
- Game-specific coordinate, unit, UV-origin or winding conversion.
- Skinning/bone-index/weight streams, vertex colors, morph targets, animation, LOD or collision streams.
- Emulator, hardware or LEGO Batman 3 asset validation.
