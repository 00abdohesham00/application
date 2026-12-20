# TT Games HSEM candidate sample export

The GHG/GSC inventory window can export a compact archive containing size-prefixed byte ranges for community-observed MESH candidates with version >= 0xAD. This includes both candidates that produced a NuRenderMesh structural summary and raw MESH markers that were not parsed (or whose optional parser was not enabled). This makes real-file format validation possible without uploading an entire GHG/GSC resource.

## What is exported

The ZIP archive contains:

- One candidate-*.bin file per eligible candidate. Each file starts with the four-byte size word immediately before the MESH marker and continues through the reader's provisional outer-size range.
- manifest.json, containing source fingerprint, offsets, lengths, sample SHA-256 values, parser warnings and the explicit boundary caveat. Each sample records `ParserAccepted`; unparsed candidates have no `TrailingBytes` value and carry a warning that they are raw marker/size-prefixed evidence only.
- inventory.json, containing the bounded inventory used to select the ranges.

The candidate range is a parser hypothesis, not a certified TT Games chunk boundary. A marker inside opaque payload bytes may be a false positive. Exporting a range does not decode vertices or indices, identify platform, infer topology, or prove that the block belongs to a particular retail game build.

## Limits and safety

- Source files must be .ghg or .gsc and match the inventory filename, length and SHA-256.
- At most 64 candidate samples are considered.
- Each sample is limited to 64 MiB; the total archive payload is limited to 128 MiB.
- Out-of-range, oversized and overlapping candidates are skipped with warnings in manifest.json.
- The source is opened read-only, re-fingerprinted before and after copying, and never modified.
- The archive is written to a temporary file, read back and SHA-256 verified before atomic publication. Cancellation or failure does not publish a partial archive.

## Suggested validation workflow

1. Open a GHG/GSC file in the inventory window.
2. Inspect the file. Enabling the optional NuRenderMesh-style MESH 0xAD+ reader adds structural summaries when its current hypothesis matches, but is no longer required to export raw MESH candidate ranges. This option also covers the ambiguous 0xAF version; version 0xAF alone does not identify the correct layout.
3. Choose Export HSEM samples....
4. Review manifest.json and inventory.json before sharing a candidate .bin file.
5. Compare the candidate against the exact game, platform and build. For samples with `ParserAccepted=false`, first establish the true outer boundary and internal layout. For all samples, confirm vertex/index counts, descriptor layout, byte order and draw metadata before implementing semantic decoding.

A sample archive is diagnostic evidence only. It is not a converted model or an Xbox 360-ready package.
