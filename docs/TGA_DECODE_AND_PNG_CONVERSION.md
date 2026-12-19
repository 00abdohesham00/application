# TGA decode and PNG conversion

The decoded-asset workflow includes a bounded TGA v1 inspector and a BGRA32 decoder. The decoder supports indexed, true-color and grayscale image types in uncompressed and RLE forms, including 15/16/24/32-bit palette or true-color entries, 8/16-bit indices and grayscale, palette-origin offsets, alpha metadata, and top-/bottom- and left-/right-origin normalization.

The inspector validates the full supported pixel stream before a candidate is promoted to high-confidence TGA. It rejects truncated payloads, invalid palette references, RLE packet overruns, unsupported image layouts, invalid descriptor flags, oversized dimensions, and files beyond the configured bounds. Optional color maps on true-color/grayscale images and interleaved layouts are not supported.

The WPF asset workspace now exposes **Convert Selected TGA to PNG**. It converts a selected TGA file from the analyzed project into a separate output folder outside the source project, writes via a staged temporary file, checks the PNG dimensions and structure after writing, records output SHA-256, never overwrites an existing file, and supports cancellation. The original game asset remains untouched.

Automated tests cover raw true-color decoding, RLE decoding, indexed palette origin, alpha metadata, grayscale conversion, top-/bottom-origin normalization, PNG read-back, SHA-256 reporting, unsupported optional color-map/interleaved-layout rejection, overwrite rejection, and cancellation.

This creates a conventional PNG for inspection and downstream authoring. It does not prove that the source TGA originated from LEGO Batman 3, decode proprietary TT Games wrappers, preserve original compressed texture blocks, or produce native Xbox 360 XPR/XG resources.