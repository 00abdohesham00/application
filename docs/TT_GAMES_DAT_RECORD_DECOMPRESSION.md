# TT Games DAT record decompression

Porting Studio now has a bounded managed decoder for the chunked TT Games record wrappers observed in community reverse-engineering references.

## Supported chunk wrappers

- LZ2K: four-byte signature, little-endian uncompressed chunk size, little-endian compressed chunk size, then the LZ2K bitstream.
- DFLT: four-byte signature, little-endian compressed chunk size, little-endian uncompressed chunk size, then raw DEFLATE data.
- ZLIB: the same size ordering as DFLT, followed by a zlib stream.
- Equal stored/unpacked chunk sizes are copied verbatim, matching the observed TT Games chunk convention.

A single record may contain multiple chunks, including mixed supported codecs. The final output must match the DAT header's declared unpacked size exactly.

## LZ2K decoder

The managed LZ2K implementation follows the published bitstream/Huffman/LZSS description:

- Bits are read most-significant-bit first.
- Huffman dictionaries support hybrid and coded code-length tables, single-symbol mode and code lengths up to 16 bits.
- The LZ history window is limited to 8 KiB.
- Literal symbols and overlapping back-references are decoded until the expected output size is reached.
- Distance-one repeats are handled as normal overlapping copies.

## Safety

- Per-record stored and unpacked sizes are limited to 512 MiB.
- Chunk count is limited to 100,000.
- Every chunk header and payload range is checked before decoding.
- Huffman table sizes, code lengths, zero runs, token counts, back-reference distances and output growth are bounded.
- Cancellation is checked during bitstream and chunk processing.
- Unsupported codecs (including LZMA, ZIPX, RFPK and RNC) fail explicitly rather than being copied and mislabeled as decoded data.

## Limitations

This is a record-level decompression primitive. It does not yet connect every DAT/HDR name-table entry to a decoded output path, decrypt PS4 package data, handle every legacy DAT version, or decode game-specific assets after decompression. A real Batman 3 DAT/HDR pair is still required to validate record-table assumptions and codec coverage against production files.

## Decoded record extraction workflow

The desktop toolbar now exposes **Extract & Decompress CC4**. The workflow re-inspects a DAT/HDR pair, uses the bounded physical-record inventory, asks for explicit confirmation, and writes numbered decoded record files into a new directory. The manifest records original payload offsets, stored/unpacked sizes, detected codecs, chunk counts, and stored/output SHA-256 hashes. Unsupported codecs abort the entire staged extraction and remove partial output. Original game filenames are not yet resolved.

## CC4 logical filename and physical-record mapping

The bounded CC4 inspector now also parses the names block and name-entry graph. It reconstructs folder/file paths, uses the v2 Chunk2 index hint as the primary logical-name-to-physical-record mapping, then applies the documented CRC-table and file-ID ordering fallbacks. The report exposes a bounded logical-file inventory with the archive path, mapped physical-record index, name-resolution flag and mapping method.

The mapping is metadata-only: it does not write archive paths to disk, decompress payloads, or certify that fallback mappings are correct for every title. If name counts and physical record counts differ, or the metadata does not contain a complete CRC table, the report includes warnings. Real game samples are still required to validate the title-specific path and mapping assumptions.


## Resolved logical-path extraction

The desktop workflow also exposes **Extract Resolved CC4 Paths**. It re-inspects the DAT/HDR pair, then uses the CC4 logical-name inventory and physical-record table to write entries marked `HasResolvedName` beneath their reconstructed archive paths.

- Only entries marked `HasResolvedName` with a direct `chunk2-index-hint` or `name-crc` physical mapping are written. Unresolved names and `index-fallback` / `file-id-order-fallback` mappings are counted and skipped.
- Archive paths are normalized and checked against rooted paths, drive prefixes, traversal segments, invalid Windows filename characters, excessive depth and duplicate destinations.
- Every physical range is rechecked against the opened DAT handle. Supported record codecs are decoded with the same bounded decompressor.
- Output is staged, never overwrites an existing directory, and includes `logical-extraction-manifest.json` with logical index, path, physical record index, mapping method, codec, sizes and SHA-256.
- Unsupported codecs, unsafe paths, invalid ranges or cancellation discard the staged output.

**Important:** the name-to-record mapping is research-derived. Although the tool records which mapping method was used and extracts only entries flagged as resolved, it is not yet validated against a real LEGO Batman 3 DAT/HDR pair. A successful extraction is not proof that the reconstructed paths or payloads are correct game assets.


## Decoded extraction verification

The decoded-record output can now be checked independently with `TtGamesDatDecodedRecordVerifier`. The verifier validates the manifest schema and duplicate JSON properties, checks that every expected decoded record exists with the declared byte count and SHA-256, reconciles aggregate stored/unpacked totals, and rejects unlisted files or directories. Supplying the original DAT also causes each manifest payload offset/size range to be re-read and compared with its stored SHA-256. This establishes output integrity and source-byte provenance; it does not prove that the format interpretation or decompression algorithm is correct for every title/build.

## Combined preparation pipeline

The desktop **Prepare CC4 Archive** action runs CC4 metadata inspection, supported record decompression, decoded-output/source-range verification, signature-based asset identification and conservative resolved logical-path extraction in one staged output directory. The pipeline publishes only after all selected stages complete. Unsupported codecs, incomplete inspector inventories, failed hashes or cancellation discard the staging directory. A JSON `preparation-pipeline.json` records stage status, counts and explicit limitations.


The combined preparation pipeline also verifies the resolved logical-file output directory before publication. The logical verifier validates the manifest, duplicate properties, relative paths, unique outputs, aggregate byte totals, every file size and SHA-256, and rejects unexpected files/directories. This protects the generated output but does not independently prove the research-derived mapping from CC4 logical names to physical records.
