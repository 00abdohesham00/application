# TT Games NuTextureSheet (TSH) v4/v5 extraction

Porting Studio now has a bounded reader and extraction path for the community-documented TT Games NuTextureSheet versions 4 and 5. Version 4 is relevant to the LEGO Batman 3: Beyond Gotham era.

## What is read

- The outer .CC4 file signature and paired HSER resource-header signature are checked.
- The embedded texture-sheet block is located using its repeated HSXT marker and inner .CC4 block header.
- Version 4 requires the ROTV vector tag. Version 5 accepts the documented variant where this tag is absent/zero.
- The entry table is read as fixed 56-byte records: normalized UV bounds, pixel crop origin and size, four-byte compression FourCC, trim values, and the name hash.
- The trailing embedded DDS atlas is extracted byte-for-byte.
- Entry count, file size, UV ranges, crop rectangles, FourCC printability, atlas dimensions and table bounds are validated before extraction.

## Output

The extraction service writes a new output directory containing:

- atlas.dds — the embedded DDS atlas copied without recompression.
- texture-sheet.json — version, source and atlas SHA-256 values, atlas dimensions, and all parsed crop/trim/name-hash records.

The atlas is inspected with the existing DDS inspector, read back and compared byte-for-byte, and the output is staged before publication. Existing destinations are never overwritten. Cancellation is supported.

## Scope and limitations

This is a parser for the documented TSH v4/v5 texture-sheet table and embedded DDS atlas, not a full decoder for every possible NuResourceHeader variant. The surrounding resource header is signature-checked but not fully interpreted. Individual atlas rectangles are not cropped into separate DDS files, texture blocks are not recompressed, TSH repacking is not implemented, and no game-runtime compatibility is claimed. Version 11 and other variants are explicitly unsupported.

The format description is community reverse engineering, not an official TT Games specification. Real Batman 3 files are still required to validate this parser against production samples.

## Desktop workflow

The main toolbar now exposes **Extract TT Games TSH**. The window accepts a source TSH file and a new output directory, runs extraction off the UI thread, reports the parsed version/entry count/atlas hash, and supports cancellation. Cancelling waits for staged-output cleanup; the source is never modified.
