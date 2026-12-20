# TT Games MESH 0xAF provisional triangle-index mappings

`TtGamesMeshAfTriangleIndexCandidateBuilder` is a conservative bridge between the existing position/index part-data candidates and a future visual triangle preview.

## Eligibility

- Position and raw-index counts must match the part metadata.
- The raw index count must be at least three and divisible by three.
- The index count is capped at 5,000,000.
- Any `0xFFFF` value suppresses triangle candidates because primitive-restart handling is unresolved.
- Every index must fit a reported mapping.

## Competing mappings

- `part-local`: use each raw index directly into the decoded part position window.
- `source-vertex-window`: subtract the part's first-vertex offset before indexing the decoded part position window.
- If both mappings produce identical local indices, one result is returned and explicitly labelled equivalent. If they differ, both are preserved.

## Limits

The topology field is `triangle-list-assumption`, not a claim about the source format. Divisibility by three is not proof of triangle-list topology. This builder does not process strips, restart-separated sequences, draw-state metadata, coordinate transforms, or other vertex streams. It does not create faces, an `AssetScene` mesh, or a target package. A future preview must retain competing hypotheses and be checked against exact retail files before any interpretation is promoted to a real importer.
