# Part A — 3D model conversion

## Current intermediate mesh pipeline

The OBJ loader reads geometry into material-separated mesh parts, resolves positive and negative OBJ indices, triangulates polygon faces, preserves supplied UVs and normals, and generates missing normals/UVs for preview and preparation.

The Part A development branch adds an indexed mesh-buffer exporter. It writes a versioned `PSMB` intermediate binary container with:
- One submesh record per material part.
- Interleaved position, normal, and UV values as finite 32-bit floats.
- 16-bit indices when a part has at most 65,535 vertices; otherwise 32-bit indices.
- Optional uniform scale and axis reflections.
- Triangle winding correction when the coordinate transform changes handedness.
- Output safety checks and temporary-file replacement so a failed export does not leave a partial final file.

## Important limitation

`PSMB` is an engine-neutral intermediate format. It is **not** an Xbox 360-native vertex/index buffer, Xenos GPU resource, or ready-to-run game asset. The target-specific packing, alignment, swizzling, vertex declarations, shader/material mapping, skeletons, animation, and runtime integration remain separate work.

## File format v1

All numeric fields are little-endian (the standard .NET BinaryWriter encoding).

Header:
1. 4 bytes: ASCII `PSMB`.
2. 2 bytes: version (1).
3. 2 bytes: reserved flags.
4. 4 bytes: submesh count.

Each submesh:
1. BinaryWriter string: UTF-8 material name with 7-bit encoded byte length.
2. 4 bytes: vertex count.
3. 4 bytes: index count.
4. 1 byte: index element size (2 or 4).
5. 1 byte: flags (currently zero).
6. 2 bytes: reserved.
7. Vertex records: 8 float32 values (position XYZ, normal XYZ, UV).
8. Index array: unsigned 16-bit or unsigned 32-bit values, according to the index-size field.

This format is versioned so it can be replaced or translated by a later Xbox 360-specific backend without confusing intermediate data with native game assets.
