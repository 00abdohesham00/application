# NuRenderMesh Position/Float3 and Float4 point-cloud experiment

## Scope

The GHG/GSC inventory window has an opt-in NuRenderMesh-style MESH reader for candidate versions `>= 0xAD`. This follow-up adds a separate experimental export action for vertex buffers whose descriptor contains exactly one `Position` attribute (semantic `0`) with type `Float3` (type `3`) or `Float4` (type `4`).

The exporter writes OBJ vertex records and point elements only. It does not emit faces, consume index buffers, infer primitive topology, attach materials, decode normals/UVs/skin data, apply transforms, or convert coordinate systems/units. The exported values are a diagnostic point cloud, not an imported AssetScene mesh and not a target-ready Xbox 360 asset.

## Evidence used

The implementation follows a deliberately narrow subset of the public MIT-licensed TTGames Explorer Rebirth source:

- [NuVertexDescAttributeDefinition.cs](https://github.com/AcK77/TTGames-Explorer-Rebirth/blob/main/src/TTGamesExplorerRebirthLib/Formats/NuCore/NuVertexDescAttributeDefinition.cs) assigns `Position` enum value 0.
- [NuVertexDescAttributeType.cs](https://github.com/AcK77/TTGames-Explorer-Rebirth/blob/main/src/TTGamesExplorerRebirthLib/Formats/NuCore/NuVertexDescAttributeType.cs) assigns `Float3` enum value 3 and `Float4` enum value 4.
- [NuVertexBuffer.cs](https://github.com/AcK77/TTGames-Explorer-Rebirth/blob/main/src/TTGamesExplorerRebirthLib/Formats/NuCore/NuVertexBuffer.cs) reads both `Float3` and `Float4` components using `BinaryReader.ReadSingle()`, which reads little-endian IEEE-754 single-precision values on .NET.
- [NuVertex.cs](https://github.com/AcK77/TTGames-Explorer-Rebirth/blob/main/src/TTGamesExplorerRebirthLib/Formats/NuCore/NuVertex.cs) emits position values as an OBJ `v` record.

Attribution: the reference project is [TTGames-Explorer-Rebirth](https://github.com/AcK77/TTGames-Explorer-Rebirth), copyright (c) 2024 Ac_K, distributed under the MIT License. This implementation is an independent, narrowly scoped interpretation of the cited format-reading behavior rather than a copy of its decoder source.

The separate [Superposition28 HSEM parser](https://github.com/Superposition28/Lego/blob/main/operations/ConvertGhgGscToGlb.py) also publishes a descriptor-width table with type 10 = 4 bytes and type 11 = 2 bytes. The local reader accepts those two IDs only to calculate a bounded packed stride and preserve their descriptors; it does not decode their values or infer their semantics.

This is community-tool behavior, not a normative TT Games specification. The reference `NuVertexBuffer` reader consumes attributes sequentially and uses `BinaryReader.ReadSingle()` for Float3/Float4 values; the local structural reader only permits packed attribute offsets that agree with that sequential layout before using the descriptor's Position offset.

The reference `NuIndexBuffer` implementation contains an explicit TODO noting index issues in some cases, and its own `NuRenderMesh` reader marks draw/index metadata as wrong in some cases. Therefore the point-cloud implementation deliberately does not interpret index payloads, primitive type, draw ranges, or vertex-buffer base offsets. Those fields remain raw/diagnostic data until retail samples establish their semantics.

## Competing HSEM scene-layout research

A second public reference, [Superposition28/Lego — ConvertGhgGscToGlb.py](https://github.com/Superposition28/Lego/blob/main/operations/ConvertGhgGscToGlb.py), describes a different HSEM interpretation and claims empirical coverage across 17 game builds, including Batman 3-era HSEM versions. Its parser treats the post-header count as a mesh count, then reads per-mesh vertex-buffer slots, shared `0xC000xxxx` references, an index-buffer record, draw ranges, a primitive-type field, and optional per-mesh trailing data. It interprets index elements as big-endian 16- or 32-bit values and distinguishes triangle lists from triangle strips.

That conflicts with the simpler `NuRenderMesh` array interpretation in TTGames Explorer Rebirth, whose own reader comments that the outer size is unexplained and that index/draw fields are wrong in some cases. There is also a specific index-span conflict: TTGames Explorer Rebirth consumes two bytes per index and ignores its declared element-size field, while the alternative parser treats that field as a 2- or 4-byte element width (zero defaults to 2). Because the two interpretations have not been reconciled against a retail sample, this reader preserves the declared field but retains the established provisional two-byte cursor extent for all values. Important: when the declared field is 4 (or another nonzero, non-2 value), the reader still advances by two bytes per index and then attempts to parse draw metadata at that provisional offset. If the field really is a byte width, the remaining index bytes can therefore be consumed as draw fields; those draw values and the resulting trailing-byte count are untrusted. The reader now emits an explicit warning for this condition. Export the full candidate HSEM block to preserve the bytes for alternative parsing. This is deliberately conservative about decoding, not a retail-validated format rule. The two interpretations may describe different revisions or layers of the HSEM container; synthetic fixtures built for one layout do not validate the other.

Although the reference documentation includes Batman 3 among its HSEM-era builds, its game index identifies the Batman 1–3 work as PS3 and PC; it does not establish that the PS4 release uses the same GHG/GSC/HSEM layout. This application's PS4-specific format validation therefore remains zero.

This is now the primary research lead for real triangle extraction. Do not merge the alternative parser's heuristics into the current decoder until the layout is reconciled against actual PS4 LEGO Batman 3 GHG/GSC files and independently checked against known vertex/index counts. In particular, do not treat its endianness detection, shared-buffer resolution, LOD filtering, material binding, or topology assumptions as validated by this application's tests.

## Safety and rejection rules

- The source file must match the filename, byte length and SHA-256 captured by the inventory.
- GHG/GSC inventory scans a read-only memory-mapped view (still capped at 512 MiB) instead of allocating a full-size managed byte array; mapped pointers are released before the inventory returns.
- The source and destination are checked for unsafe reparse-point paths; output is written to a temporary file and atomically published only after successful completion.
- Descriptor types 10 and 11 are accounted for as 4-byte and 2-byte opaque fields solely for stride calculation; their values are never decoded. 
- Only a single Position/Float3 or Position/Float4 descriptor is accepted. Missing, duplicate or other position types are skipped with a warning; the exporter does not guess among alternatives. For Float4, W must be finite but is omitted from the XYZ point-cloud output.
- Vertex count, stride, payload length, payload range and each decoded coordinate are validated. Non-finite coordinates are rejected.
- Cancellation is checked during source reading, vertex decoding and OBJ writing.
- A five-million-point output limit bounds the generated OBJ.
- The source is SHA-256 verified through a streaming read; position values are then decoded directly from a seekable source stream one vertex at a time, avoiding a full-file byte-array copy and a full per-buffer Vector3 array.
- The OBJ records explicitly state that coordinate system and units are unknown.

## Validation status

Synthetic tests cover little-endian Position/Float3 and Position/Float4 decoding, unsupported and duplicate position descriptors, non-finite coordinates, invalid payload ranges, cancellation, source-fingerprint mismatch and point-only OBJ output.

No real LEGO Batman 3 PS4 GHG/GSC sample has been validated. The NuRenderMesh outer-boundary/layout hypothesis and the source-derived Position/Float3/Float4 interpretation remains experimental until checked against matching retail samples. This does not change the project's real-game validation or playable-output status.


## Index-layout diagnostics (experimental)

For exactly one non-empty vertex buffer and one non-empty index buffer, the inventory reports four bounded candidate interpretations: 16-bit/32-bit values in big-/little-endian order. Each records whether the candidate byte range remains inside the provisional outer MESH extent, whether it reads beyond the current two-byte-per-index cursor extent, and how many decoded values are below the vertex count. A separate 250,000-element per-hypothesis cap bounds CPU work across the inventory's multiple candidate blocks; larger candidates retain their range metadata but are not decoded.

These are non-selecting diagnostics. A candidate can look numerically plausible while reading bytes belonging to draw metadata. The report does not apply primitive-restart rules, infer topology, validate draw ranges, or establish the correct vertex-buffer association. Multi-buffer layouts are skipped rather than guessed. No index decoder or triangle importer is enabled.

### Independent per-mesh HSEM reference

A third public implementation, [Diorama's NuMeshSceneBlock.cs](https://github.com/connorh315/Diorama/blob/501f794afe924fa1aa588af1e8cc4eb7ee398bca/src/Core/Filetypes/GSC/Components/NuMeshSceneBlock.cs), describes a per-mesh HSEM structure for versions 0xA9, 0xAD, 0xAF and 0xC8. It reads per-mesh vertex-buffer slots, shared-object references with the 0xC0000000 high-bit pattern, optional fast-blend vertex buffers, an index-list reference or inline index list, draw bases/counts, primitive type, vertex count, instance bits, skin-matrix map, optional blend shape, and centre/extents data.

For an inline index list, Diorama reads flags, an index count and an additional 32-bit word, then stores the values as 16-bit indices. It selects the `ReadUShort` byte-order argument from `(flags & 0x100) == 0`. The referenced [BrickVault RawFile.cs](https://github.com/connorh315/BrickVault/blob/ba85f5ca7cb002c234e34f16d359d376408bd1f0/RawFile.cs) confirms that a true argument reverses the bytes, so this parser's hypothesis is big-endian when bit 0x100 is clear and little-endian when it is set.

This is useful independent evidence, but it conflicts with other community readers: TTGames Explorer Rebirth reads 16-bit values with a known issue, while the Superposition parser treats the extra word as a 2- or 4-byte element width. Diorama also labels several fields as unknown or uncertain. Its per-mesh/reference layout differs from the simpler array-based layout currently read by this application. The current diagnostics therefore report all four width/byte-order candidates without applying the Diorama flag rule or selecting an interpretation.

Do not merge any of these hypotheses into a triangle decoder until they are reconciled against an actual GHG/GSC sample from the target game and platform. This research does not establish that the PS4 release uses this GHG/GSC layout.
