# PNG chunk integrity inspection

`PngStructuralInspector` performs bounded, read-only validation of PNG container chunks.

## Checks performed

- Validates the eight-byte PNG signature and each chunk's CRC-32.
- Requires one 13-byte IHDR first, valid dimensions/color type/bit depth, and supported compression/filter/interlace method values.
- Enforces PLTE ordering, size, uniqueness, indexed-color palette limits, and the requirement for a palette on indexed images.
- Requires non-empty, consecutive IDAT chunks followed by a zero-length IEND chunk at the physical end of the file.
- Rejects unknown critical chunks, malformed chunk names, reserved-bit violations, duplicate required chunks, truncated chunks, and trailing data.
- Reports image dimensions, color metadata, IDAT byte count, chunk names and ancillary-chunk warnings.
- Enforces a 1 GiB file limit, 256 MiB per-chunk limit, 100,000-chunk limit, cancellation checks, and source-path reparse-point protection.

## Deliberate limitations

The inspector does not inflate the IDAT zlib stream, reconstruct scanlines, decode pixels, validate visual appearance, or convert PNG data into Xbox 360-native texture resources. Valid chunk CRCs do not prove that the compressed image stream is decodable or visually correct.

## Use

Call `PngStructuralInspector.Inspect(path, cancellationToken)` for a structural report. The desktop **Inspect Selected Texture** action also invokes this inspector when a PNG is selected. The source file is never modified.
