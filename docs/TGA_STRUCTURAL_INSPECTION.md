# TGA structural inspection

The asset-identification pass now sends plausible TGA candidates through \`TgaTextureInspector\` rather than treating a plausible 18-byte header as sufficient evidence.

Supported structural layouts:

- Indexed images (image types 1 and 9), with 8- or 16-bit indices and 15/16/24/32-bit color-map entries.
- True-color images (types 2 and 10), with 15/16/24/32-bit pixels.
- Grayscale images (types 3 and 11), with 8- or 16-bit pixels.
- Uncompressed and RLE packet streams, including exact expanded-pixel accounting, palette-index range checks, and packet-overrun/truncation rejection.

The inspector applies 32768-per-axis, 64-million-pixel and 512-MiB file limits, checks image-ID and palette bounds, validates descriptor/interleave metadata, and observes cancellation while walking large streams. It reports the consumed pixel-stream byte count and any trailing bytes.

This is structural validation only: it does not decode pixel values, inspect TGA v2 extension/developer areas, or prove visual correctness. The asset inventory promotes a TGA candidate to high confidence only after the complete supported pixel stream passes. Unsupported layouts are reported separately from malformed candidates.
