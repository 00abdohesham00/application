# TT Games DX11 GHG/GSC MESH 0xAF reverse-engineering notes

## Scope and evidence

This note records a layout lead for the DX11 MESH 0xAF family. It is based on the public, community-decompiled `ExtractDx11MESH` implementation and contemporaneous reverse-engineering discussion. It is **not** an official TT Games specification and has not been validated against a retail LEGO Batman 3 PS4 file in this repository.

References:

- DX11 extractor source: https://github.com/AlubJ/TTGames-Extraction-Tools/tree/main/ExtractDx11MESH
- DX11 extractor's published supported-version list: https://rockraidersunited.com/files/misc/extract-dx11-mesh-tool-v10676822942-r215/
- Discussion identifying the DX11 vertex/index byte-order change: https://rockraidersunited.com/topic/5644-tt-games-explorer/page/3/
- DX11 MESH 0xAF part/vertex-list diagnostic output: https://rockraidersunited.com/topic/5644-tt-games-explorer/page/5/

No extractor source code is copied into Porting Studio. The links are used as reverse-engineering references only.

## Version dispatch

The community DX11 extractor dispatches MESH versions 0x04, 0x05, 0x2E, 0x2F, 0x30, 0xA9, 0xAA, 0xAF and 0xC8. This is a list of versions accepted by that tool, not proof that all versions share one layout or that every version is valid for Batman 3.

MESH 0xAF uses a specialized part reader. It derives from the 0xAA/0xA9/0x30/0x2F family, but overrides the per-part record and relative-position-list handling. A parser must dispatch by the exact version rather than treating 0xAF as an alias for 0xAA.

## MESH 0xAF layout leads

The decompiled reader exposes the following high-level sequence:

1. Big-endian 32-bit part count.
2. For each part, a 32-bit unknown field, followed by a big-endian vertex-list count.
3. One or more vertex-list references or newly embedded vertex lists.
4. A 32-bit unknown field and an index-list reference or newly embedded index list.
5. Big-endian draw metadata: index offset, index count, vertex offset, a required zero 16-bit field, and vertex count.
6. Additional unknown words and an optional byte-sized skin-matrix map.
7. A relative-position-list flag and optional relative-position records.
8. A trailing fixed-size region (36 bytes in the decompiled reader) with additional reference bookkeeping.

The values above describe the observed reader's cursor movement. The unknown fields and the meaning of the final region are not established. Do not treat the 36-byte tail or the relative-position loop as a universal guarantee without sample comparison.

## Vertex-list records

The inherited 0xA9 reader describes a vertex list as an 8-byte preamble, a big-endian definition count, that many 3-byte attribute descriptors, a 6-byte preamble, and then the declared number of packed vertex records.

Each attribute descriptor contains:
- attribute semantic ID (position, normal, color, tangent, UV, blend data, or an unknown slot);
- variable-type ID;
- a byte offset.

The historical extractor reads attributes sequentially and does not use the descriptor offset when decoding. A new implementation must validate offsets and record stride rather than silently assuming the legacy reader's sequential interpretation is correct.

The extractor's variable-type table gives these byte widths:

| Type ID | Encoding | Bytes |
|---:|---|---:|
| 2 | vec2 float | 8 |
| 3 | vec3 float | 12 |
| 4 | vec4 float | 16 |
| 5 | vec2 half | 4 |
| 6 | vec4 half | 8 |
| 7 | vec4 char | 4 |
| 8 | vec4 mini | 4 |
| 9 | color4 char | 4 |

Unknown type IDs must be rejected; never infer a stride from the file's remaining length.

## Byte order: resolve the contradictory evidence before decoding

The community discussion says the DX11 variant changed vertex and index byte order relative to NXG, but does not state the direction in the quoted post. The decompiled `ExtractDx11MESH` source uses `BigEndianBitConverter` for structural counts and vertex float/half values. However, the DX11 `MESH2E.GetIndexListReference` override reads 16-bit index values with host `BitConverter.ToUInt16` (little-endian on Windows/.NET). The old DX11 path therefore treats structural fields and vertex scalars as big-endian while treating index values as host-little-endian. This is a community implementation observation, not a retail Batman 3 format guarantee.

These two pieces of evidence do **not** justify the previous claim that DX11 vertex/index payloads are little-endian. The parser must not assume a mixed-endian layout based on host `BitConverter` behavior: the decompiled source does not call host `BitConverter` directly for those values.

Current safe conclusion:
- the DX11 extractor treats the structural fields as big-endian;
- the DX11 extractor also routes vertex scalar and index reads through a helper explicitly named `BigEndianBitConverter`;
- the forum reports a byte-order change relative to NXG but does not establish direction;
- the NXG community format notes describe big-endian data for a different title/build, which is not sufficient to resolve the Batman 3 DX11-vs-NXG pair.

A second, newer community implementation is also relevant: [TTGames Explorer Rebirth](https://github.com/AcK77/TTGames-Explorer-Rebirth) is MIT-licensed and has a `NuMeshSceneBlock` path for versions `>= 0xAD`. Its `NuVertexBuffer` reader uses big-endian reads for buffer headers/counts, then host-little-endian `BinaryReader.ReadSingle` / `ReadInt16` for vertex float/half payloads. Its `NuIndexBuffer` decoder is explicitly marked TODO and does not reliably honor the declared index width. Its mesh reader also labels one nested size field as unknown. This is independent evidence for a mixed-endian MESH layout, but the code is incomplete and does not prove that the exact Batman 3 PS4 0xAF resource follows every assumption.

Therefore, Porting Studio's PS4 DX11 model byte order is **unknown pending retail-sample verification**. The old decompiled extractor and newer MIT implementation disagree about vertex scalar decoding. Keep byte order explicit per field and per layout version; do not promote either implementation's assumptions into a universal rule. Compare known values from the same model on PS4 and Xbox 360 before promoting either profile from hypothesis.

## Known gaps in the historical extractor

- Its relative-position-list loop reads until a zero word without an explicit end-of-buffer bound. Porting Studio must use a bounded cursor and reject truncated lists.
- The community discussion reports relative vertex lists as animation-related and notes that the extractor does not export their frames. This is a data-loss issue, not a feature to silently discard.
- The extractor's output path focuses on OBJ geometry and does not provide a complete skeleton/animation/material round trip.
- The source reader contains assumptions and cursor skips for unknown fields. They need validation against multiple retail samples before they can become normative parser rules.

## Safe implementation plan

1. Keep the existing marker inventory as discovery only; do not make it the parser.
2. Add a bounded cursor with explicit per-field byte-order selection; keep the legacy MESH 0xAF part-reader path separate from the newer NuRenderMesh-style >=0xAD path until samples establish which layout applies to the target title.
3. Dispatch the MESH payload by its exact version and reject unsupported versions.
4. Parse vertex-list definitions into explicit descriptors; validate semantic/type IDs, offsets, computed stride, vertex counts, and all byte ranges before allocation.
5. Track new-object IDs and back-references with a bounded object table; reject forward, missing, duplicate or out-of-range references.
6. Parse the optional relative-position/animation structures separately and preserve them as raw typed data until their semantics are established.
7. Only then construct AssetScene streams and submeshes, retaining unknown attributes and reporting losses.
8. Verify with paired retail PS4 and Xbox 360 samples of the same Batman 3 asset, and compare geometry/UVs/normals/material links in a target-runtime test.

## Current Porting Studio status

The application still does not import MESH 0xAF geometry. Its GHG/GSC inventory reports candidate markers, bounded INFO/NTBL metadata, and experimental NuRenderMesh structural summaries; a separate opt-in legacy DX11 MESH 0xAF reader now inventories part/list structure, shared-list references, draw ranges and bounded relative-position extents. Neither reader decodes a retail model into AssetScene geometry. The profile's PS4 DX11 / Xbox 360 NXG mapping remains a hypothesis until retail samples are checked. No native NXG writer, animation conversion, target resource registration, or playable package is claimed.


## Newer NuRenderMesh-style implementation lead

TTGames Explorer Rebirth (MIT) provides a second MESH path for versions `>= 0xAD`: its scene-block reader consumes an additional size field and then reads a render-mesh structure containing vertex-buffer and index-buffer arrays. Vertex-buffer headers/descriptors are big-endian, while the implementation decodes float/half vertex components through little-endian `BinaryReader` methods. The index-buffer decoder is explicitly marked unfinished and its index-size handling is not reliable. This differs from the older decompiled `ExtractDx11MESH` reader, which uses `BigEndianBitConverter` for vertex/index payloads. Porting Studio therefore records byte order as unknown and keeps the legacy MESHAF cursor layout distinct from the newer NuRenderMesh-style layout. Reference: https://github.com/AcK77/TTGames-Explorer-Rebirth (MIT license; inspected as research, not copied).


## Bounded NuRenderMesh layout reader (2026-12-20)

Porting Studio now has a separate `TtGamesNuRenderMeshBlockReader` for the newer version-`>=0xAD` layout described by TTGames Explorer Rebirth. It requires the candidate MESH marker to have a plausible preceding big-endian outer block size, validates the outer extent against the source, reads the version/inner-size and bounded vertex/index buffer arrays, parses DXTV attribute descriptors (fixed 16-entry form for descriptor versions `<=0x2D`, counted 3-byte descriptors above that), validates known type widths, and records raw vertex/index payload offsets and lengths. It parses the draw metadata and records any unparsed trailing bytes.

The reader does **not** decode vertex values, interpret index bytes, resolve skin maps, or create AssetScene geometry. It keeps payload bytes untouched because the older extractor and newer MIT implementation disagree about vertex/index byte order and the newer index decoder is unfinished. The GHG inventory invokes this reader only for candidate MESH versions `>=0xAD`; failed candidates produce warnings and do not abort the broader inventory. Synthetic tests cover a valid 0xAF block, the exact raw payload ranges, a truncated outer block, unknown vertex type, unsupported index width, cancellation, and integration through the GHG inventory. Retail Batman 3 validation remains outstanding.


The structural reader deliberately accepts only descriptors whose non-empty attribute offsets form the packed sequential layout used by the inspected community reader. If a descriptor has a gap, overlap, or another non-sequential offset pattern, it is rejected instead of calculating a misleading vertex-buffer extent. The reader also treats the 32-bit word immediately preceding the HSEM marker as the outer block byte extent; this is an explicit experimental assumption, not a proven Batman 3 or universal GHG convention. The inner size field remains recorded but uninterpreted. These assumptions must be checked against real files before using the summary for geometry extraction.


## Windows CI evidence

The bounded NuRenderMesh reader, packed-offset rejection, malformed-block cases and GHG inventory integration passed Windows CI in [run #50563892930](https://github.com/00abdohesham00/application/actions/runs/50563892930) on commit `a8e04c53`. The WPF Release build passed with 0 warnings/errors and `ObjAssetScene.Tests` passed 82/82. The broad regression step was skipped by branch policy. This evidence validates the synthetic parser behavior only; it does not validate the layout against a retail Batman 3 file.


The newer NuRenderMesh reference implementation's NuRenderMeshVbArrayItem.Deserialize reads a 32-bit byteOffset immediately after every vertex-buffer record. Porting Studio's structural reader now consumes and preserves this word for each vertex-buffer array item, including empty records; its relocation/reference semantics remain unknown. Omitting this word shifts every following field, so it is required for cursor alignment.

The reference NuIndexBuffer.Deserialize reads a declared indexSizeAsU32 field but does not use it to determine its loop's byte consumption: it reads two bytes for every index and contains a TODO noting index decoding issues. Porting Studio therefore preserves the declared field as uninterpreted metadata and uses count * 2 only as a provisional raw cursor bound. It does not call this field an element width, decode indices, or infer 8/16/32-bit index format from it. The community implementation's index decoding is unfinished, so this cursor rule is a layout lead rather than a validated file-format fact.

## INFO and NTBL metadata cross-check

The MIT reference's NuScene parser reads the reversed OFNI marker as NuConversionInfo. Its version controls string prefixes: versions below 2 use 32-bit big-endian sizes for null-terminated ASCII author and date strings, followed by one legacy byte; versions 2 and later use 16-bit big-endian sizes for author and date, then a third 16-bit-sized null-terminated ASCII LEGO part ID. The inventory reader now follows these version branches, validates the terminator and bounds, and preserves the version-2+ LEGO part ID or legacy byte.

The same NuScene reader identifies the reversed LBTN marker as its name table. After the version it reads a 32-bit byte-region size, then a region containing one or more null-terminated ASCII names. The inventory reader now preserves that bounded raw region, including its null separators, instead of treating it as a single length-prefixed UTF-8 string. These details are from the reference reader and remain subject to sample validation. References: https://github.com/AcK77/TTGames-Explorer-Rebirth/blob/main/src/TTGamesExplorerRebirthLib/Formats/NuCore/NuScene.cs and https://github.com/AcK77/TTGames-Explorer-Rebirth/blob/main/src/TTGamesExplorerRebirthLib/Formats/NuCore/NuConversionInfo.cs.


## Legacy DX11 MESH 0xAF source-code cross-check (2026-12-20)

A direct inspection of the decompiled `ExtractDx11MESH` inheritance chain corrects an overly broad byte-order summary above. The 0xAF reader inherits its vertex decoder from `MESHA9/MESH2E`, where float and half vertex components are read with `BigEndianBitConverter`. However, the DX11 `MESH2E.GetIndexListReference` override reads each 16-bit index with `BitConverter.ToUInt16`, which is little-endian on the Windows/.NET host used by that tool. It consumes exactly two bytes per index. Thus the legacy DX11 community implementation treats structural fields and vertex scalars as big-endian while treating index values as host-little-endian. This is evidence of a mixed-endian implementation, not a universal Batman 3 format guarantee.

The same inheritance-chain inspection confirms that the legacy 0xAF part layout is a different parser path from the newer NuRenderMesh-style >=0xAD path. The legacy path's vertex/index list IDs are generated through a shared reference counter initialized to 5 by the extractor, and its per-part reader increments that counter for additional referenced objects. A safe independent implementation must model this counter and the record types rather than assuming list IDs are simply array indices. The legacy parser also contains an unbounded sentinel loop for relative-position lists; Porting Studio must replace it with explicit count, source-range and cancellation limits.

Reference source files inspected (decompiled community tooling; no source code copied): https://github.com/AlubJ/TTGames-Extraction-Tools/blob/e878076477ac88c6b5efdd8aa4b34a587589e63c/ExtractDx11MESH/ExtractDx11MESH.MESHs/MESHAF.cs, https://github.com/AlubJ/TTGames-Extraction-Tools/blob/e878076477ac88c6b5efdd8aa4b34a587589e63c/ExtractDx11MESH/ExtractDx11MESH.MESHs/MESH2E.cs, and https://github.com/AlubJ/TTGames-Extraction-Tools/blob/e878076477ac88c6b5efdd8aa4b34a587589e63c/ExtractDx11MESH/ExtractDx11MESH.MESHs/MESHA9.cs. These observations remain unverified against a retail Batman 3 PS4 sample.
