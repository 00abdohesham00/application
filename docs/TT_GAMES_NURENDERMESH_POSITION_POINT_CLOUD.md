# NuRenderMesh Position/Float3 point-cloud experiment

## Scope

The GHG/GSC inventory window has an opt-in NuRenderMesh-style MESH reader for candidate versions `>= 0xAD`. This follow-up adds a separate experimental export action for vertex buffers whose descriptor contains exactly one `Position` attribute (semantic `0`) with type `Float3` (type `3`).

The exporter writes OBJ vertex records and point elements only. It does not emit faces, consume index buffers, infer primitive topology, attach materials, decode normals/UVs/skin data, apply transforms, or convert coordinate systems/units. The exported values are a diagnostic point cloud, not an imported AssetScene mesh and not a target-ready Xbox 360 asset.

## Evidence used

The implementation follows a deliberately narrow subset of the public MIT-licensed TTGames Explorer Rebirth source:

- [NuVertexDescAttributeDefinition.cs](https://github.com/AcK77/TTGames-Explorer-Rebirth/blob/main/src/TTGamesExplorerRebirthLib/Formats/NuCore/NuVertexDescAttributeDefinition.cs) assigns `Position` enum value 0.
- [NuVertexDescAttributeType.cs](https://github.com/AcK77/TTGames-Explorer-Rebirth/blob/main/src/TTGamesExplorerRebirthLib/Formats/NuCore/NuVertexDescAttributeType.cs) assigns `Float3` enum value 3.
- [NuVertexBuffer.cs](https://github.com/AcK77/TTGames-Explorer-Rebirth/blob/main/src/TTGamesExplorerRebirthLib/Formats/NuCore/NuVertexBuffer.cs) reads `Float3` components using `BinaryReader.ReadSingle()`, which reads little-endian IEEE-754 single-precision values on .NET.
- [NuVertex.cs](https://github.com/AcK77/TTGames-Explorer-Rebirth/blob/main/src/TTGamesExplorerRebirthLib/Formats/NuCore/NuVertex.cs) emits the Position/Float3 value as an OBJ `v` record.

This is community-tool behavior, not a normative TT Games specification. The source itself contains unfinished areas in NuRenderMesh/index handling. The point-cloud implementation therefore does not interpret index payloads or draw metadata.

## Safety and rejection rules

- The source file must match the filename, byte length and SHA-256 captured by the inventory.
- The source and destination are checked for unsafe reparse-point paths; output is written to a temporary file and atomically published only after successful completion.
- Only a single Position/Float3 descriptor is accepted. Missing, duplicate or other position types are skipped with a warning; the exporter does not guess among alternatives.
- Vertex count, stride, payload length, payload range and each decoded coordinate are validated. Non-finite coordinates are rejected.
- Cancellation is checked during source reading, vertex decoding and OBJ writing.
- A five-million-point output limit bounds the generated OBJ.
- The source is SHA-256 verified through a streaming read; position values are then decoded directly from a seekable source stream one vertex at a time, avoiding a full-file byte-array copy and a full per-buffer Vector3 array.
- The OBJ records explicitly state that coordinate system and units are unknown.

## Validation status

Synthetic tests cover little-endian Position/Float3 decoding, unsupported and duplicate position descriptors, non-finite coordinates, invalid payload ranges, cancellation, source-fingerprint mismatch and point-only OBJ output.

No real LEGO Batman 3 PS4 GHG/GSC sample has been validated. The NuRenderMesh outer-boundary/layout hypothesis and the source-derived Position/Float3 interpretation remain experimental until checked against matching retail samples. This does not change the project's real-game validation or playable-output status.
