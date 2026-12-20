# TT Games MESH 0xAF index diagnostic report

The GHG/GSC inventory window can export a JSON report for part-index windows from the optional legacy DX11 and NXG MESH 0xAF readers.

## Report contents

Each supported part record includes parser family, MESH marker offset and part index; referenced index-list ID and payload offsets; part index and vertex windows; parser byte order; min/max non-restart values; potential 0xFFFF restart count; competing vertex-range counts; index-count modulo three; interpretation label; and explicit limitations.

The report is source-fingerprinted with the inventoried filename, byte length and SHA-256. It contains no decoded vertex coordinates and does not alter the source.

## Interpretation limits

The report is evidence, not a mesh decoder:

- 0xFFFF is counted as a potential restart value; restart semantics are not established.
- Part-local and source-vertex-window ranges are competing hypotheses. A value fitting either range does not prove the base-vertex convention.
- IndexCount modulo three is descriptive only. It does not establish triangle-list topology; strips, restart-separated runs, other primitives or draw metadata may apply.
- No faces, normals, UVs, materials, coordinate conversion, or AssetScene mesh are produced.
- The DX11/NXG readers describe specific community-observed 0xAF layouts. They are opt-in and must not be assumed to describe every platform or game build.

## Safety limits

- Source files are limited to 512 MiB and must match the inventory filename, length and SHA-256.
- At most 100,000 part attempts and 5,000,000 total index values are analyzed.
- Output is written to a temporary file and published only after serialization completes; cancellation does not publish a partial report.

Use the report alongside the raw candidate HSEM sample archive when validating an exact retail game/platform/build. Plausible ranges are not proof of correct geometry.
