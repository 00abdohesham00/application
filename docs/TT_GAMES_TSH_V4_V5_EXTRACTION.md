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

The separate crop action decodes the conventional DDS top mip using the existing BC1/BC2/BC3/BC4/BC5, supported DX10 linear, or legacy mask-based 16/24/32-bit RGB decoders, then writes each entry's pixel rectangle as an individual RGBA PNG. A PNG writer emits valid zlib-compressed IDAT data and chunk CRCs; every output is structurally inspected and SHA-256 hashed. Crop output is limited to 4,096 entries, 64 million aggregate pixels, and 512 MiB of PNG output. The original UV/crop/trim/name-hash data remains in texture-sheet.json and crops-manifest.json links each PNG to its TSH entry. Each crop manifest entry also carries its UV bounds, trim values and compression FourCC, and the manifest records the atlas SHA-256. Prepared-package dependency analysis now verifies the atlas and every crop PNG against the manifest's byte count and SHA-256, checks unique entry indices and reconciles declared crop counts plus aggregate byte/pixel totals, then emits explicit atlas/crop dependency edges; missing, duplicated, inconsistent or tampered entries are reported as unresolved rather than treated as valid assets.

## Scope and limitations

This is a parser for the documented TSH v4/v5 texture-sheet table and embedded DDS atlas, not a full decoder for every possible NuResourceHeader variant. The surrounding resource header is signature-checked but not fully interpreted. Individual crops are exported as PNG rather than recompressed DDS. The crop decoder reads conventional linear DDS top-mip pixels; it does not untile or endian-convert Xenos GPU memory. TSH repacking is not implemented, and no game-runtime compatibility is claimed. Version 11 and other variants are explicitly unsupported.

The format description is community reverse engineering, not an official TT Games specification. Real Batman 3 files are still required to validate this parser against production samples.

## Desktop workflow

The main toolbar exposes **Extract TT Games TSH**. The window accepts a source TSH file and a new output directory, runs extraction off the UI thread, reports the parsed version/entry count/atlas hash, and supports cancellation. After atlas extraction, **Extract Crops** decodes and writes individual PNGs into a Crops subfolder. Cancelling waits for staged-output cleanup; the source is never modified.
