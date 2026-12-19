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
