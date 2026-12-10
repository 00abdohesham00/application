# Part A — 3D model conversion

## Current intermediate mesh pipeline

The OBJ loader reads geometry into material-separated mesh parts, resolves positive and negative OBJ indices, and uses projected ear-clipping triangulation for concave polygon faces while preserving clockwise/counter-clockwise winding. Polygons that cannot be triangulated safely are skipped with a warning. The triangulator uses scale-aware tolerances and rejects consecutive duplicate corners and self-intersecting polygon boundaries rather than generating overlapping or unreliable triangles. Supplied UVs and normals are preserved, and missing normals/UVs are generated for preview and preparation. MTL diffuse-texture references are constrained to the OBJ project directory, preventing parent-directory traversal while still allowing normal relative paths such as `../Textures/albedo.png`. The engine-neutral material manifest also preserves optical density, transmission filters, sharpness, PBR roughness (`Pr`) and metallic (`Pm`) factors, plus PBR texture-map references. Generated normals are normalized with a scale-safe calculation, and generated box-projection UVs use the actual non-zero coordinate range instead of treating small models as zero-sized. The importer rejects OBJ files larger than 512 MiB, files with more than four million lines, and skips individual lines longer than 8 MiB with a warning, limiting resource use when parsing malformed or hostile inputs.

The Part A development branch adds an indexed mesh-buffer exporter and a strict PSMB v1 reader. The exporter writes a versioned `PSMB` intermediate binary container with:
- One submesh record per material part.
- Interleaved position, normal, and UV values as finite 32-bit floats.
- Configurable submesh partitioning so every exported part fits an unsigned 16-bit index buffer (default maximum: 65,535 vertices). Oversized source material meshes are split on triangle boundaries, with a local vertex remap and copied position/normal/UV attributes.
- Optional uniform scale and axis reflections.
- Triangle winding correction when the coordinate transform changes handedness.
- Output safety checks, a 1,024-character material-name limit shared with the reader, and same-directory temporary-file publication so a failed export does not leave a partial final file.

The reader validates the magic/version, rejects empty containers, reserved flags, submesh and buffer limits, finite vertex values, 16-bit index ranges, triangle alignment, truncation, and unexpected trailing bytes. It returns typed material-separated submeshes for later conversion stages.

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
4. 1 byte: index element size (2; version 1 emits 16-bit indices only).
5. 1 byte: flags (currently zero).
6. 2 bytes: reserved.
7. Vertex records: 8 float32 values (position XYZ, normal XYZ, UV).
8. Index array: unsigned 16-bit values (version 1 requires index-size field 2).

This format is versioned so it can be replaced or translated by a later Xbox 360-specific backend without confusing intermediate data with native game assets.

## 16-bit partitioning

The exporter defaults to a maximum of 65,535 vertices per output submesh. If a source material mesh exceeds the configured limit, triangles are streamed into additional submeshes without splitting a triangle. Each output partition gets a compact local vertex buffer; referenced position, normal, and UV attributes are copied together, and the material name is retained. The limit is configurable through `IndexedMeshExportOptions`, but cannot be lower than three vertices or higher than 65,535.

This makes the intermediate output safer for a legacy pipeline that expects 16-bit indices. It does not yet prove the exact index limits, alignment, cache layout, or vertex declaration requirements of a particular Xbox 360 engine.

## Export from the desktop application

1. Choose the unpacked game project folder and click **Analyze Files**.
2. Select an OBJ asset in the asset table.
3. Click **Export Selected OBJ (PSMB)** in the top toolbar.
4. Choose a destination `.psmb` file.

The desktop workflow uses the source coordinate system (no scale or axis flips), reports submesh/vertex/triangle/index counts, and leaves the original OBJ and its dependencies untouched. The export runs in the background so the window remains responsive. After writing the file, the application reads it back with the strict PSMB reader and checks that the submesh, vertex, and triangle totals match before reporting success. If read-back validation fails, the generated file is retained and its location is reported for inspection. The generated PSMB file is an intermediate artifact only; it is not a native Xbox 360 game asset.

## Mesh topology diagnostics

The topology analyzer consumes the same validated, ear-clipped triangles as the OBJ importer, while retaining source vertices that are not referenced by valid faces. It reports boundary edges, non-manifold edges, duplicate faces, isolated vertices, and zero-length edges. It also inspects original face boundaries so degenerate faces rejected by the render importer can still contribute useful diagnostics.

OBJ face indices are resolved at the face declaration point, including negative relative indices. Position matching and edge-length checks retain double precision so large world-space offsets do not collapse distinct nearby vertices during analysis. Faces with invalid references are excluded rather than being allowed to corrupt topology counts.

## OBJ mesh repair and optimization

The repair pipeline writes to a separate OBJ output and refuses to overwrite the source or an existing destination. It can merge nearby duplicate positions, remove degenerate triangles and unused vertices, triangulate validated concave polygons with ear clipping, and make winding locally consistent across manifold triangle adjacency. Its default duplicate-position tolerance is derived from the model's bounding-box diagonal; an explicitly supplied tolerance remains an absolute distance. Face-corner UV and normal references remain attached to their original corners when positions are merged, so UV seams and hard-normal splits are not collapsed merely because positions coincide. Invalid or self-intersecting faces are retained as explanatory comments instead of being emitted as geometry.

Repair geometry and tolerance calculations use double-precision coordinates. Degenerate-triangle checks normalize edge vectors before comparing area, avoiding a fixed world-unit cutoff that would incorrectly discard valid triangles in very small models. Repaired output is written to a same-directory temporary file and moved into place only after the complete file has been flushed; an existing destination is never overwritten. Optional vertex-cluster simplification is approximate and can affect silhouettes and thin features. Feature-aware mode (enabled by default in the repair UI) protects vertices along open boundaries, non-manifold edges and sharp edges whose adjacent face normals differ by more than 45 degrees. This is not QEM decimation and does not guarantee smooth-surface fidelity; inspect simplified output before using it. Local winding consistency does not guarantee outward-facing normals for open or non-manifold surfaces. When winding is changed, existing explicit OBJ vertex normals are preserved rather than silently rewritten; the repair result warns that shading should be reviewed or normals regenerated. The current repair pipeline does not rebase/copy MTL or texture dependencies when writing to a different directory; use the prepared-package workflow for dependency-aware output.


OBJ face-corner validation is strict in both the importer and repair pipeline: extra slash fields and incomplete texture/normal references are rejected and reported rather than silently ignored.

Polygon projection no longer uses a fixed world-unit normal threshold. The importer and repair triangulators therefore accept valid concave polygons at very small scales, with degeneracy decisions based on polygon-relative tolerances.


The OBJ loader accepts finite, non-zero triangles without a fixed world-unit normal threshold, preserving valid small-scale geometry.

Explicit source normals are normalized with component scaling rather than a direct vector-length calculation, preventing overflow for extremely large finite normals and underflow for extremely small non-zero normals.

The PSMB reader verifies that each declared vertex/index payload fits in the remaining file before allocating its arrays, so truncated headers cannot force large avoidable allocations.

The repair parser now applies bounded input handling before processing: OBJ files above 512 MiB, lines above 8 MiB, more than four million lines, or vertex/UV/normal/face declarations beyond the configured safety caps are rejected with an explanatory error. The desktop repair workflow uses the model-relative default duplicate tolerance rather than forcing a fixed world-space threshold. Its simplification option can preserve boundary/non-manifold/sharp-edge vertices.

Both the importer and repair parser cap a single polygon at 256 corners before triangulation. This bounds the quadratic boundary-intersection and ear-clipping work for malformed or adversarial faces; oversized faces are reported or retained as invalid-face comments rather than sent through expensive triangulation.


The dependency-preparation pipeline applies its own matching OBJ resource caps before rewriting or staging files: 512 MiB maximum OBJ size, 8 MiB maximum line length, four million lines, two million declarations per vertex/UV/normal/face category, 256 corners per face, and 256 material-library references. Warning accumulation is capped at 10,000 entries. MTL files are limited to 16 MiB before they are read or staged, and individual copied texture dependencies are limited to 512 MiB. These checks also protect the multi-model prepared-package workflow, which calls this preparation service for each selected model.

The dependency-preparation service now calls the same projected ear-clipping triangulator as the OBJ importer. It preserves each triangulated corner's original vertex/UV/normal token, including negative-index notation, and skips invalid or self-intersecting faces as comments rather than applying an unsafe triangle fan. A regression test prepares a concave C-shaped polygon and checks that the output still covers the correct area without filling the notch.


Aggregate geometry growth is bounded across all three OBJ processing paths: the importer, repair service and dependency-preparation service each stop after ten million generated triangles. This prevents a large collection of individually valid 256-corner faces from expanding into an excessive index buffer. The PSMB exporter also partitions each submesh at both the 65,535-vertex 16-bit index limit and the reader's 30-million-index limit, and stops if the complete container would exceed the reader's 512 MiB file-size limit.

The PSMB writer also enforces the reader's maximum of 100,000 submeshes. This is checked during partition construction, before the temporary container is written, so it cannot emit a file whose declared submesh count the reader will reject.


## Prepared-package resource limits

The multi-model dependency-closed package builder rejects selections above 256 OBJ models, more than 100,000 unique output files, more than 4 GiB of staged package data, or more than 20 million aggregate triangles. It retains at most 10,000 warnings plus a single truncation notice. These caps bound disk, memory and diagnostic growth when processing unusually large projects. The package remains an engine-neutral prepared asset folder and does not create Xbox 360-native resources.


Mesh repair now checks cancellation before starting and periodically during vertex clustering, feature-edge finalization and output serialization. This complements cancellation checks in source reading, feature-edge discovery and face processing, helping long operations stop without waiting for a complete pass. Output is still committed atomically only after successful completion.


The texture batch converter accepts PPM, PNG, BMP, JPEG and TIFF source images and emits PNG, BMP, JPEG or TIFF. Raster dimensions are checked before full decode, with a 512 MiB source-file limit and a 64-million-pixel decoded-image limit. The main window provides multi-file conversion to PNG into a separate folder outside the source project. This remains a general image conversion workflow: it does not generate Xbox 360-native texture containers, swizzled memory layouts, platform-specific mip chains or compressed console texture formats.


## Main-window package creation and integrity verification

The main toolbar now exposes **Build Prepared Package**. Select one or more OBJ models and choose a new or empty output folder outside the source project. The action uses the existing dependency-closed package builder, writes a package manifest, and verifies the resulting files before reporting success. Verification checks the manifest schema, safe relative paths, duplicate entries, missing and unexpected files, recorded sizes and SHA-256 hashes. The verifier applies 100,000-file and 4 GiB bounds. A passing hash check establishes that files match the manifest; it does not prove that geometry, materials or textures are semantically correct or accepted by an Xbox 360 runtime. The newest UI and verifier increment is awaiting Windows CI.


Manifest generation is bounded to 100,000 package files and 4 GiB of aggregate file data. The JSON manifest is written to a same-directory temporary file and published only after serialization completes. Verification also bounds manifest input to 64 MiB and limits actual-file enumeration, avoiding unbounded manifest parsing and file-list growth. Windows .NET 10 CI verified the WPF Release build with 0 warnings and 165 regression checks passed, 0 failed at `36d631f7`.


The main-window package workflow also runs the compatibility analyzer against the prepared output and saves JSON and HTML validation reports in a dedicated package subfolder. These reports are generated before the SHA-256 manifest, so they are included in the manifest and covered by the final integrity check. The UI summary exposes valid OBJ counts and missing MTL/texture-reference findings. Windows .NET 10 CI verified this integration at `28933da6` with 0 build warnings and 165 passing regression checks.


The MTL compatibility analyzer now recognizes the same extended optical/PBR fields and texture-map families supported by the engine-neutral material exporter, including specular exponent (map_Ns), roughness (map_Pr) and metallic (map_Pm) maps. Missing references are checked rather than silently omitted. A regression fixture verifies that these properties are not incorrectly classified as unknown. Prepared packages also include the OBJ preparation warning log in addition to JSON/HTML structural validation reports, all covered by the final SHA-256 manifest. Windows .NET 10 CI verified the latest increment at f948b169: 166 passed, 0 failed, 0 build warnings.

## Xbox 360 target conversion boundary and end-to-end validation

The mesh export service now offers an explicit read-back validation gate. It writes the PSMB intermediate, opens the completed file with the production PSMB reader, and checks submesh, vertex, triangle and index totals plus index bounds before returning a verified result. The regression suite exercises ordinary and transformed (scaled/axis-reflected) geometry through this gate. This catches serialization and reader/writer contract failures before an asset package is treated as prepared.

This is **not Xbox 360-native asset generation**. PSMB remains a host-side, engine-neutral interchange container. The Xbox 360 did not define one universal game-asset file format: runtime mesh resources, vertex declarations, GPU endian modes, texture tiling/swizzling, compression, mip layout, material/shader bindings and resource headers depend on the target engine and its build/runtime conventions. A generic big-endian rewrite or guessed Xenos layout would not be a defensible native converter.

A real native backend therefore remains gated on an identified target game/engine and a documented or authorized asset-build specification (including vertex formats/declarations, index format, texture formats and tiling, alignment, endianness rules, material/shader mapping, and resource/container metadata). Until those are supplied, the application must report native-runtime acceptance as **Unverified/Blocked**, not Passed. End-to-end validation currently proves the OBJ-to-PSMB serialization/read-back path and prepared-package integrity; it does not prove that an Xbox 360 game can load or render the result.

## Prepared-package batch mesh conversion

The prepared-package workflow now continues beyond OBJ triangulation and dependency copying. It discovers every prepared OBJ in the package (with a 256-model cap and reparse-point rejection), exports each model to a mirrored path under `Xbox360-Preparation/IntermediateMeshes`, and validates every PSMB file through the production reader before committing the batch. Conversion is staged first; cancellation or a conversion/commit failure removes the batch output rather than leaving a partial set. Aggregate intermediate output is capped at 2 GiB.

The WPF `Build Prepared Package` action invokes this batch stage before structural analysis and before generating the SHA-256 package manifest. The manifest therefore inventories the generated PSMB intermediates alongside the prepared OBJ/MTL/texture dependencies. The UI summary reports converted model, submesh, vertex, and triangle totals.

This strengthens the OBJ → prepared dependency package → PSMB intermediate → production-reader validation chain. It still does **not** establish Xbox 360-native resource compatibility or runtime acceptance; native conversion remains engine-specific and blocked until the target engine/resource specification is identified.

