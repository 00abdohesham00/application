# TT Games DX11 MESH 0xAF legacy part-layout research

## Purpose and separation from NuRenderMesh

This note records a second, older community-documented MESH 0xAF layout lead. It must remain separate from the newer NuRenderMesh-style MESH >= 0xAD reader.

Two community code paths describe MESH resources in this version range:

- TTGames Explorer Rebirth's `NuMeshSceneBlock` path reads a size word and then a `NuRenderMesh` containing vertex-buffer and index-buffer arrays.
- The older `ExtractDx11MESH` tool's MESH 0xAF path reads a part list, per-part vertex-list references or definitions, index-list references or definitions, draw ranges, and optional relative-position lists.

These descriptions are not interchangeable. The target game, platform, resource family and exact outer scene context must be established before choosing a parser. A version number alone is insufficient evidence to dispatch to one layout.

## Evidence and provenance

The legacy layout is based on public decompiled community tooling and discussion:

- Decompiled tool repository: https://github.com/AlubJ/TTGames-Extraction-Tools
- MESH 0xAF extraction log, including part, vertex-list, index-list and draw-range offsets: https://rockraidersunited.com/topic/5644-tt-games-explorer/page/5/
- Discussion reporting a DX11-vs-NXG vertex/index byte-order change: https://rockraidersunited.com/topic/5644-tt-games-explorer/page/3/
- Discussion describing relative vertex lists as animation-related and noting that an earlier extractor did not export their frames: https://rockraidersunited.com/topic/7771-tool-extract-mesh-from-_nxgghg-and-_nxggsc/

The published extraction log is for a model named `HEAD_DILOPOSAURUS_DX11`, not a LEGO Batman 3 retail sample. It is evidence of a community-observed layout, not proof that Batman 3 uses the same exact records.

## Observed part-oriented structure

The 0xAF log shows this high-level organization:

1. A big-endian part count follows the MESH marker and version.
2. Each part begins with an unknown 32-bit field and a vertex-list count.
3. Each vertex-list slot either defines a new list with an ID or references a previously defined list ID.
4. A part may define a new index list or reference an existing index-list ID.
5. Draw metadata includes index offset/count and vertex offset/count.
6. Additional per-part words follow, including a relative-position-list count and optional relative-position data.

The sample log demonstrates reuse: later parts refer to vertex-list IDs created by an earlier part and reuse an index-list ID. A parser must therefore model buffer identity and references explicitly rather than treating every part as a self-contained vertex/index payload.

The sample also shows distinct vertex streams. For one part, the reported definitions include a position list and a second list containing normal, color, tangent, UV, blend-index and blend-weight attributes. Another part introduces additional lists. Do not assume one interleaved vertex record per part.

## Relative-position lists and animation preservation

A later community discussion identifies relative vertex lists as animation-related vertex movement data and notes that an older extractor did not export their frames. A subsequent tool revision was needed to handle more files with additional relative vertex lists.

This is a critical preservation requirement:

- Do not silently drop relative-position lists when creating an AssetScene.
- Do not treat them as ordinary static vertex buffers without proving their semantics.
- Preserve their raw ranges, IDs, counts and per-part associations in a diagnostic representation until a bounded parser and a typed animation/vertex-delta model are validated.
- If a static-only export is eventually offered, it must report the exact animation-related data omitted and must not label the result lossless.

## Draw-range interpretation

The sample log records per-part index offset/count and vertex offset/count, including multiple parts referencing a shared index list. These fields appear to describe ranges into shared lists, but their units, base conventions, restart values, topology and validation rules are not fully established by the log.

Before converting a part to AssetScene geometry, a future parser must establish and validate:

- whether index offsets/counts are measured in elements or bytes;
- whether vertex offsets/counts are local to a referenced list or global to the MESH resource;
- whether indices are absolute, list-relative, or adjusted by the draw vertex base;
- the primitive topology and any restart/sentinel convention;
- the exact index scalar width and byte order;
- the relationship between vertex-list IDs and their per-attribute streams;
- whether relative-position records modify base positions, other attributes, or a separate animation stream.

A range that merely fits within the file is not enough to establish correct draw semantics.

## Byte-order evidence by field

The public decompiled DX11 and NXG MESH2E readers can be compared field by field. Both use big-endian structural counts, offsets and descriptor fields, but their payload readers are not the same:

- **DX11:** float vectors use host `BitConverter.ToSingle`, and 16-bit indices use host `BitConverter.ToUInt16` (little-endian on Windows/.NET). Half vectors use the bundled `Half.ToHalf` helper in `ExtractHelper.dll`; its implementation is not included as source, so the half byte order is unresolved. Packed byte attributes are byte sequences, not endian-sensitive scalars.
- **NXG:** float and half vectors use `BigEndianBitConverter`, and 16-bit indices use `BigEndianBitConverter.ToUInt16`. The NXG path also carries per-list offsets and a different relative-position record layout.
- **Newer NuRenderMesh:** the separate MIT implementation reads float/half vertex values through little-endian BinaryReader methods; its index decoder is unfinished. Do not conflate this with either legacy part-oriented reader.

The forum's statement that DX11 changed vertex/index byte order relative to NXG is consistent with the float/index differences in these legacy tools. This is still community extractor behavior, not a retail Batman 3 specification. Paired PS4 and Xbox 360 samples are required before treating these behaviors as normative. Keep each field's byte order explicit; do not apply a single global byte swap to the whole resource.

## Recommended implementation sequence

1. Keep the existing marker inventory as discovery only.
2. Add a separate legacy 0xAF diagnostic parser only after its record cursor has been independently reconstructed from the decompiled source; do not extend the NuRenderMesh reader to absorb this layout.
3. Represent vertex-list and index-list definitions in bounded ID tables. Resolve only references that point to a previously validated definition; reject duplicate IDs, missing references, unsupported forward references and out-of-range IDs.
4. Keep per-part draw ranges as untrusted metadata until their element/byte units and base conventions are established.
5. Preserve relative-position lists as typed raw records with source offsets and associations; do not discard them.
6. Decode one attribute at a time only after its semantic, type, width, offset, stride and byte order are established.
7. Construct AssetScene streams and submeshes only after the full referenced ranges validate.
8. Verify using multiple retail samples, including paired PS4 and Xbox 360 versions of the same Batman 3 asset. Compare geometry, UVs, normals, weights, part boundaries and animation-related data.

## Current Porting Studio status

Porting Studio now has three separate structural paths for MESH 0xAF: the newer NuRenderMesh-style reader, an opt-in legacy part-oriented DX11 reader, and an opt-in NXG reader. The GHG/GSC inspector exposes separate checkboxes for all three, disabled by default. Automatic NuRenderMesh parsing remains enabled for versions >= 0xAD except ambiguous 0xAF; version alone no longer selects among the three 0xAF layouts. The DX11 reader inventories new vertex/index list definitions, resolves backward references using the decompiled tool's shared reference-counter model (default initial value 5), validates draw ranges against referenced list counts, records raw payload offsets, and traverses DX11 relative-position records with explicit count/extent limits. The NXG reader additionally preserves per-vertex-list byte offsets, derives effective per-stream vertex offsets, and traverses the distinct NXG relative-position layout. Neither legacy reader decodes vertex or index values, interprets relative-position semantics, or creates geometry.

No retail Batman 3 sample has been validated. The legacy reader does not establish the complete enclosing chunk boundary; its parsed end offset is only the end of the fields it consumed. No PS4 DX11-to-Xbox 360 NXG geometry conversion, native NXG writer, animation conversion, or playable package is claimed.


## Decompiled 0xAF cursor reconstruction (2026-12-20)

The public decompiled inheritance chain was inspected directly: `MESHAF : MESHAA : MESHA9 : MESH30 : MESH2F : MESH2E : MESH05`. The 0xAF override reads a part count and then, per part, skips an unknown word, reads a vertex-list slot count, consumes each slot as either a new list or a reference, skips an unknown word, consumes an index-list definition/reference, and reads the draw-range fields. It then reads a byte-region length, an optional relative-position structure, a fixed 36-byte tail, and advances the shared reference counter twice.

The inherited DX11 list readers reveal additional cursor details:

- A new vertex-list record skips two 32-bit words, reads a vertex count, skips one word, then reads a vertex-list body. The A9 body skips two words, reads a descriptor count, consumes 3-byte semantic/type/offset descriptors, skips 6 bytes, and consumes the declared number of vertices using the descriptor type widths.
- A vertex-list reference is recognized by a leading `0xC0`; its 16-bit big-endian ID is stored at byte offset +2, followed by two additional 32-bit words. The complete reference record is 12 bytes.
- A new index-list record contains two unknown 32-bit words, an index count, one additional 32-bit word, then `count * 2` raw index bytes. The DX11 override uses host-little-endian `BitConverter.ToUInt16` when decoding those values. An index-list reference is also recognized by `0xC0`; it reads a 16-bit big-endian ID at +2 and consumes 8 bytes total.
- The decompiled extractor initializes its shared reference counter to 5. New lists consume IDs from that counter, but per-part and relative-position records also advance it. Reproducing only the list count will therefore mis-resolve IDs.
- Relative-position parsing uses a sentinel scan and variable-length subrecords. The original loop has no explicit end bound. The new parser must use a bounded cursor, cap every count and byte extent, and preserve the complete region even when it cannot decode its semantics.

The descriptor type IDs in the legacy reader are 2=vec2float (8 bytes), 3=vec3float (12), 4=vec4float (16), 5=vec2half (4), 6=vec4half (8), and 7/8/9=4-byte packed values. These IDs and widths are specific to this legacy reader; they must not be confused with the newer NuRenderMesh DXTV type table, which also includes type 0/1 entries.

This is a cursor reconstruction from a decompiled extractor, not a verified file specification. The old tool's assumptions about unknown words, fixed tails, reference-counter bookkeeping and relative-position subrecords must be validated before a production parser or geometry importer is enabled.


## Cross-check of published sample draw ranges

The public 0xAF diagnostic log provides a useful internal consistency check for element-based draw ranges. Its first shared index list reports `0xB97C` indices. Three logged part ranges are:

- Part 0: index range `[0, 0x5A90)`; vertex range `[0, 0x1104)`.
- Part 1: index range `[0x5A90, 0x7CF8)`; vertex range `[0x1104, 0x1742)`.
- Part 2: index range `[0x7CF8, 0x7D94)`; it uses newly defined vertex lists with reported counts `0xC0` and `0x100`, and draws vertex range `[0, 0x38)`.

The three index ranges are contiguous and all end below the shared list's `0xB97C` count. The first two parts' vertex ranges fit within their shared `0x23AF`-vertex streams, and the third part's range fits within both newly defined streams. This supports validating draw offsets/counts as element ranges against their referenced lists. It does not prove that every game uses identical units or base conventions; the evidence is one community-published model log, not a Batman 3 retail sample.


## Xbox 360 NXG contrast: do not reuse the DX11 reader or payload byte order

The same decompiled tool repository contains a separate `ExtractNxgMESH` implementation. Its MESH 0xAF path is not a byte-for-byte alias of the DX11 path:

| Observed field | DX11 extractor | NXG extractor |
|---|---|---|
| Structural counts and offsets | Big-endian | Big-endian |
| Float vertex components | Host `BitConverter.ToSingle` (little-endian on Windows/.NET) | `BigEndianBitConverter.ToSingle` |
| Half vertex components | `Half.ToHalf` helper (byte order unresolved from public source) | `BigEndianBitConverter.ToHalf` |
| 16-bit index values | Host `BitConverter.ToUInt16` (little-endian on Windows/.NET) | `BigEndianBitConverter.ToUInt16` |
| New vertex-list record | No per-list offset word after the list body in the DX11 MESH2E path | Reads a per-list byte offset after the body |
| Vertex-list references | Reference ID plus two 32-bit words | Reference ID plus an unknown word and a per-list offset |
| Relative-position records | DX11-specific variable record layout | Different NXG-specific variable record layout |
| Packed color4char channel assignment | File bytes map to B, G, R, A | File bytes map to R, G, B, A |

Both MESH 0xAF dispatch paths reset their shared reference counter to 5 in the inspected tool. That does not make their list records interchangeable: the NXG reader uses each vertex-list reference's byte offset to calculate a per-stream vertex base when the part-level vertex offset is zero. It also interprets nonzero part-level vertex offsets differently from those calculated offsets.

The NXG reader's relative-position parser has a different field sequence and reference-counter increment pattern from the DX11 parser. A target-side parser/writer must therefore have its own bounded cursor and tests; reusing the DX11 relative-position reader would misalign the stream and potentially corrupt all following part records.

The exact empty/non-empty relative-position cursor branches were compared separately because the two MESHAF overrides do not share the same implementation:

- **DX11 (MESHAF override):** after the 4-byte table header, 8-byte nonzero table entries and 4-byte zero terminator, the override advances one additional 4-byte word before each list's record count. An empty record has a 4-byte preamble before its raw-position byte length, then consumes raw bytes, a tuple count and count * 4 tuple bytes, a trailing unknown-value count and count * 4 unknown bytes, and a final 4-byte trailer. Its reference-counter increments are one for the raw-position block, one if tuples exist, and one for the trailing unknown-value array. A non-empty record consumes count * 12 bytes followed by a 21-byte trailer and increments the counter twice.
- **NXG (MESHAF override):** after its 4-byte table header, 8-byte nonzero entries and 4-byte terminator, each list has a 4-byte preamble before its record count. An empty record then has a separate 4-byte preamble before its raw-position byte length, followed by raw bytes, a 4-byte tuple preamble, tuple count and count * 4 tuple bytes. A non-empty record has a 4-byte preamble, count * 12 vector bytes and a 12-byte trailer. Its reference-counter increments differ from DX11.

The inherited DX11 and NXG MESH2E base implementations contain other relative-position variants; the MESHAF overrides above are the paths reconstructed by these two readers. Do not substitute the base-class relative parser for the MESHAF override.


Source files inspected:
- DX11: https://github.com/AlubJ/TTGames-Extraction-Tools/blob/e878076477ac88c6b5efdd8aa4b34a587589e63c/ExtractDx11MESH/ExtractDx11MESH.MESHs/MESH2E.cs
- NXG: https://github.com/AlubJ/TTGames-Extraction-Tools/blob/e878076477ac88c6b5efdd8aa4b34a587589e63c/ExtractNgxMESH/ExtractNxgMESH.MESHs/MESH2E.cs
- NXG MESH 0xAF part and relative-position overrides: https://github.com/AlubJ/TTGames-Extraction-Tools/blob/e878076477ac88c6b5efdd8aa4b34a587589e63c/ExtractNgxMESH/ExtractNxgMESH.MESHs/MESHAF.cs

These differences are community extractor behavior, not a verified Batman 3 resource specification. They are a concrete conversion hypothesis to test against paired PS4 and Xbox 360 retail samples. Porting Studio's current `TtGamesDx11MeshAfReader` is source-side DX11 structural inventory only; it must not be used as an NXG target writer.


### Caution from the community OBJ exporters

The DX11 and NXG community OBJ export routines both iterate the selected index-list slice from `OffsetIndices` through `OffsetIndices + NumberIndices`. However, their face-index expression subtracts `part.NumberVertices` from each stored index, while their optional color lookup indexes the vertex list using `part.OffsetVertices + indexValue`. Those are not the same base convention.

This may be a bug or an undocumented assumption in the exporters; it is not safe evidence for a production index-base formula. Porting Studio's structural readers therefore validate the index-list slice and vertex draw ranges but do not decode index values or construct faces. A future geometry importer must verify the stored index values against known positions and paired retail samples before deciding whether indices are list-relative, part-relative or require a base-vertex adjustment.


## Attribute semantic IDs and historical decoder coverage

The public DX11 and NXG `VertexDefinition` enums use the following semantic IDs in the inspected tool revision:

| ID | Semantic name | Historical DX11 `ReadVertex` behavior |
|---:|---|---|
| 0 | position | Decoded as Vector3 |
| 1 | normal | Decoded as Vector3 |
| 2 | colorSet0 | Decoded as Color4 |
| 3 | tangent | Consumed, then discarded |
| 4 | colorSet1 | Decoded as Color4 |
| 5 | uvSet01 | Assigned to UVSet0 as Vector2 |
| 6 | unknown6 | Consumed, then discarded |
| 7 | uvSet2 | Consumed, then discarded |
| 8 | unknown8 | Consumed, then discarded |
| 9 | blendIndices0 | Consumed, then discarded |
| 10 | blendWeight0 | Consumed, then discarded |
| 11 | unknown11 | Consumed, then discarded |
| 12 | lightDirSet | Consumed, then discarded |
| 13 | lightColSet | Consumed, then discarded |

This table describes the old extractor's semantic names and behavior, not a complete GPU input-layout specification. In particular, the historical reader does not preserve tangent, UV2, skinning, or lighting attributes in its OBJ output. A lossless AssetScene importer must retain the original semantic/type/offset descriptors and raw stream data until each mapping is validated.


### 0xAF-specific relative-position override (important inheritance distinction)

The DX11 `MESHAF` class overrides the inherited `MESH2E.ReadRelativePositionList` method. The 0xAF reader must follow the override, not the older inherited cursor sequence. In the override, the relative-position header is followed by a sentinel table and terminator; each list then begins directly with its record count. For an empty list, the parser skips one 4-byte preamble, reads the position-byte length and payload, reads a tuple count and tuple array, then reads an additional unknown-value count and its 4-byte array before a final 4-byte trailer. The reference counter advances for the position payload, optionally for a non-empty tuple array, and once more for the trailing unknown-value array record. For a non-empty list, the override advances twice, consumes 12 bytes per vector record, then skips a 21-byte trailer.

The diagnostic reader now follows this `MESHAF` override, including bounded validation of both tuple and trailing unknown-value counts. Its synthetic fixtures cover empty records, non-empty vector records, and non-empty tuple/unknown-value arrays. This distinction is easy to miss when reading the inheritance chain because `MESH2E` contains a different older relative-position implementation.


### DX11 versus NXG vertex-list body prefixes

The inherited vertex-list methods also differ between the two extractors. The DX11 chain's `MESH2E.GetVertexListReference` skips one 32-bit word after the vertex count before calling `MESHA9.ReadVertexList`; the latter skips two more 32-bit words before the descriptor count and skips six bytes after the descriptors. The DX11 parser therefore consumes a 12-byte prefix after the vertex count and a 6-byte descriptor trailer. The NXG `MESH2E.GetVertexListReference` calls its `ReadVertexList` immediately after the vertex count; the NXG override reads the descriptor count directly and has no six-byte descriptor trailer. Its following 32-bit word is the per-list byte offset. The readers and synthetic fixtures now preserve this platform-specific cursor difference rather than sharing one vertex-list body layout.


### Reproducible source revision

The cursor comparisons above were checked against `AlubJ/TTGames-Extraction-Tools` commit `e878076477ac88c6b5efdd8aa4b34a587589e63c`, specifically:

- DX11: `ExtractDx11MESH/ExtractDx11MESH.MESHs/MESHAF.cs`, `MESH2E.cs`, and `MESHA9.cs`.
- NXG: `ExtractNgxMESH/ExtractNxgMESH.MESHs/MESHAF.cs` and `MESH2E.cs`.

Pinning the revision makes later comparisons reproducible and helps prevent a future reader from silently mixing base-class behavior with the 0xAF overrides.


## Raw payload archive workflow

The GHG/GSC inspector can export the exact vertex-list, index-list, NuRenderMesh buffer and parsed relative-position byte ranges into a ZIP archive. The exporter reopens the original source, verifies its length and SHA-256 against the completed inventory, bounds every range against that source, hashes each exported payload, and writes a `manifest.json` containing parser identity, MESH marker offset, source range, element count/stride when known, and payload hash. It uses a temporary archive and publishes the final ZIP only after all ranges and the final source hash have been checked. Cancellation or a source/range mismatch leaves no partial archive at the requested destination.

The archive is a forensic/interchange aid, not a model conversion. It preserves bytes exactly as stored; it does not decode endianness, vertex attributes, index values, primitive topology, material bindings, skinning, relative-position semantics, or native Xbox 360 resources. The manifest explicitly records this limitation. Use the exported payloads to compare candidate interpretations against retail samples before implementing a geometry decoder.


## Position-only decode milestone

The experimental position decoder now extracts only semantic ID 0 with type ID 3 (`vec3float`) from a validated vertex-list payload. It uses the observed Windows DX11 extractor behavior (`BitConverter.ToSingle`, little-endian on Windows) for legacy DX11 and the NXG extractor's `BigEndianBitConverter.ToSingle` for NXG. It honors the descriptor's byte offset and the list stride, validates the exact payload range and finite coordinates, and supports cancellation.

This is intentionally narrower than a mesh importer. Half-float positions, `vec4float` position declarations, packed/mini attributes, normals, tangents, colors, UVs, skinning, index values, primitive topology, base-vertex rules, coordinate-system conversion and material assignment remain unsupported or unverified. Decoded positions retain source coordinates; the decoder does not guess axes, handedness or scale. Synthetic tests cover little-/big-endian vectors, nonzero offsets, unsupported half positions, truncated payloads and cancellation. Retail-sample validation is still required before treating these results as game-accurate geometry.


## Raw 16-bit index-value decode milestone

A separate experimental index decoder now reads the stored 16-bit values without applying any base-vertex adjustment: legacy DX11 follows the community reader's host-little-endian `BitConverter.ToUInt16` behavior on Windows, while NXG follows `BigEndianBitConverter.ToUInt16`. It validates the exact two-byte-per-index range, caps allocations, and supports cancellation. Synthetic tests verify both byte orders and preserve the sentinel value `0xFFFF`.

The decoder deliberately does not turn these values into triangles. The legacy OBJ exporters use inconsistent index-base expressions for face construction versus color lookup, and no retail sample has established whether values are list-relative, part-relative, or require a base-vertex adjustment. Primitive topology and restart-index rules also remain unverified.


### Per-part index-window extraction

The 16-bit index decoder can now resolve a part's referenced index-list ID and extract only the declared `IndexOffset` / `IndexCount` window. The result preserves the part's `VertexOffset` (DX11) or `PartVertexOffset` (NXG) as a hint, but returns the raw index values unchanged. Missing list references, inconsistent full-list ranges, and draw windows outside the referenced list are rejected. This provides a validated per-part draw slice without silently applying the still-unverified base-vertex convention.


## Per-part data candidates and position-only OBJ preview

The current experimental extraction path can resolve one referenced position-semantic vertex list per DX11/NXG part, decode only that part's declared vertex window, and pair it with the part's validated raw 16-bit index window. DX11 uses its part-level vertex offset; NXG uses the resolved effective per-list offset. Direct window decoding avoids allocating a full decoded vertex list for every part.

The inspector can export supported candidates as a Wavefront OBJ point cloud. It writes source-coordinate `v` vertices and `p` point elements grouped by part, but emits no `f` faces. The export verifies the inspected source length and SHA-256, supports cancellation, and publishes atomically. This gives a way to inspect whether decoded positions look plausible in a 3D tool without pretending that topology or index-base rules are known.

A point-cloud OBJ is not a mesh conversion. The index values are retained as diagnostic draw-window metadata only; primitive topology, restart-index behavior, base-vertex convention, coordinate axes/handedness/scale, materials, normals, UVs and skinning remain unresolved. Retail Batman 3 source samples are still required before building faces or claiming game-accurate geometry.


### Non-destructive index-range evidence

The point-cloud OBJ now writes a per-part index diagnostic comment. It reports the minimum/maximum non-0xFFFF value, the number of 0xFFFF values (labelled only as *potential* restart values), the number of values fitting the part-local range [0, VertexCount), the number fitting the source vertex window [FirstVertex, FirstVertex + VertexCount), values fitting neither range, and IndexCount modulo 3. The diagnostic labels a range as a candidate only when all non-potential-restart values fit it; overlapping ranges remain explicitly ambiguous.

These are observations, not decoding decisions. 0xFFFF is not removed from the raw index array and is not asserted to be a primitive-restart marker. A count divisible by three is not proof of triangle-list topology. The diagnostic does not offset, clamp, filter, reorder, or emit indices as faces. In particular, it cannot resolve the known inconsistency in the community OBJ exporters' index expressions. Retail samples and independent geometry evidence are still required before creating triangles.


### Opaque per-part byte-region preservation

The DX11 and NXG structural readers now record the source offset as well as the declared length of each part's opaque byte region. The raw-payload ZIP exporter includes each non-empty region as its own `opaque-part-byte-region` entry, keyed by parser, MESH marker and part index, with the exact source offset, byte length and SHA-256 in the manifest. Synthetic fixtures verify both readers' offsets and byte contents, and verify that the exporter copies the DX11 and NXG regions byte-for-byte.

The region remains opaque: no semantics, alignment, platform equivalence or conversion behavior is inferred. This closes a previous preservation gap in the diagnostic archive; it does not add geometry or Xbox 360 serialization.


### Source-level audit of the legacy OBJ face-index assumption (2026-12-20)

The exact exporter implementation was inspected at the same pinned revision, `e878076477ac88c6b5efdd8aa4b34a587589e63c`:

- DX11 exporter: `ExtractDx11MESH/ExtractDx11MESH/ExtractDx11MESH.cs`, method `CreateObjFile`.
- NXG exporter: `ExtractNgxMESH/ExtractNxgMESH/ExtractNxgMESH.cs`, method `CreateObjFile`.

Both routines iterate the part's selected index-list window beginning at `part.OffsetIndices`, advancing by three values, and emit one OBJ `f` record per triplet. This is an implementation assumption that the selected index stream is a triangle list; the MESH 0xAF part record itself does not expose a topology enum in the inspected `Part` model. The loop is therefore evidence of what this particular exporter attempts, not independent proof that every 0xAF part is a triangle list.

More importantly, the same routine uses two different expressions over the same stored index value:

- Face output uses `indexValue - part.NumberVertices`.
- Optional vertex-color lookup uses `part.OffsetVertices + indexValue`.

The exporter does not document why these expressions use different bases. It also writes face indices using the first expression without a corresponding derivation from the part's declared vertex window. This inconsistency makes the output unsuitable as an authoritative index-base specification.

The DX11 and NXG `MESHAF.ReadPart` implementations both parse `OffsetIndices`, `NumberIndices`, `OffsetVertices`, and `NumberVertices`, but neither records an explicit primitive topology field. The public code therefore does not establish a safe production rule for face construction.

**Porting Studio decision:** keep the current raw-index decoder and range diagnostics non-destructive. Do not copy the legacy `CreateObjFile` face expression, do not infer triangle-list topology solely from `IndexCount % 3 == 0`, and do not interpret `0xFFFF` as a restart marker without sample evidence. A future face-generation implementation needs paired retail PS4/Xbox 360 samples or another independently verified source that establishes topology, index base, restart behavior, and the relationship between part vertex offsets and referenced vertex lists.

This source audit narrows the uncertainty; it does not resolve it. No retail Batman 3 sample was used.
