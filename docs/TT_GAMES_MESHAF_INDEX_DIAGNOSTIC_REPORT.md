# TT Games MESH index diagnostic report

The GHG/GSC inventory window can export a JSON report for part-index windows from the optional legacy DX11 and NXG MESH 0xAF readers, plus bounded width/byte-order hypotheses from the newer NuRenderMesh-style reader.

## Report contents

Each supported part record includes parser family, MESH marker offset and part index; referenced index-list ID and payload offsets; part index and vertex windows; parser byte order; min/max non-restart values; potential 0xFFFF restart count; competing vertex-range counts; index-count modulo three; interpretation label; and explicit limitations.

Each NuRenderMesh block record includes its marker/version/outer size, raw vertex/index buffer descriptors (declared sizes, counts, stride, byte offsets and attribute descriptors), all bounded index width and byte-order hypotheses (including the first 16 decoded values for candidates actually decoded), and the block warnings. Multi-buffer cases retain the explicit skip warning rather than guessing an association. Schema v5 also preserves the draw-state words, primitive-type value, vertex-buffer usage/instance fields, skin-map value, centre/extents vectors, and parsed/trailing-byte accounting verbatim; these fields are evidence only and their meanings are not inferred.

The report is source-fingerprinted with the inventoried filename, byte length and SHA-256. Source hashing is performed in bounded chunks, and only the selected part-index windows are read for analysis; the exporter does not load the entire source file into a byte array. It rechecks the source fingerprint before publishing the report. It contains no decoded vertex coordinates and does not alter the source.

Only NuRenderMesh blocks that produced a structural summary appear in this report. If a MESH >= 0xAD marker could not be parsed, use the [HSEM candidate sample export](TT_GAMES_HSEM_CANDIDATE_SAMPLE_EXPORT.md) to preserve its raw size-prefixed bytes for alternate parsing.

## Interpretation limits

The report is evidence, not a mesh decoder:

- 0xFFFF is counted as a potential restart value; restart semantics are not established.
- Part-local and source-vertex-window ranges are competing hypotheses. A value fitting either range does not prove the base-vertex convention.
- NuRenderMesh 16/32-bit and big/little-endian interpretations are reported independently. A candidate that fits the provisional outer block is not proof of the true index width or byte order; a candidate may also read beyond the currently declared two-byte payload extent.
- IndexCount modulo three is descriptive only. It does not establish triangle-list topology; strips, restart-separated runs, other primitives or draw metadata may apply.
- No faces, normals, UVs, materials, coordinate conversion, or AssetScene mesh are produced.
- The DX11/NXG readers describe specific community-observed 0xAF layouts. They are opt-in and must not be assumed to describe every platform or game build.

## Safety limits

- Source files are limited to 512 MiB and must match the inventory filename, length and SHA-256.
- At most 100,000 DX11/NXG part attempts and 5,000,000 total 16-bit index values are analyzed. Parts exceeding the remaining budget are skipped before index decoding.
- NuRenderMesh index hypotheses are bounded to 250,000 indices per candidate interpretation by the underlying diagnostic analyzer.
- Output is written to a temporary file and published only after serialization completes; cancellation does not publish a partial report.

Use the report alongside the raw candidate HSEM sample archive when validating an exact retail game/platform/build. Plausible ranges are not proof of correct geometry. The 16-value previews are convenience samples only; use the raw payload export for complete binary evidence.
