# Explicit Xenos mip-package workflow

## Purpose

The desktop app now exposes **Build Explicit Xenos Mips**. This workflow connects a caller-authored layout file to the existing Xenos 2D tiled-surface converter, package builder and source/output verifier.

It is intended for research and asset-preparation cases where the source byte ranges and surface metadata have already been established from a trustworthy title-specific analysis. It does not discover those values.

## Inputs

- Raw tiled source data, limited to 512 MiB.
- A JSON layout file, limited to 64 KiB.
- An existing parent folder where a new output directory can be created.

Example layout:

```json
{
  "schemaVersion": 1,
  "levels": [
    {
      "dataOffset": 0,
      "dataLength": 65536,
      "widthInBlocks": 64,
      "heightInBlocks": 32,
      "pitchInBlocks": 64,
      "bytesPerBlock": 8,
      "endianMode": "Swap8In16"
    }
  ]
}
```

All dimensions and pitch are expressed in format blocks, not pixels. The data offset and length refer to byte ranges in the raw source. Supported endian names are `None`, `Swap8In16`, `Swap8In32` and `Swap16In32`.

## Validation

The plan reader rejects unsupported schema versions, unknown JSON properties, missing/empty or excessive mip lists, invalid dimensions/pitches/block sizes/endian modes, overlapping source ranges, reparse-point plan files and plans over 64 KiB. The builder performs the authoritative source-range-within-file check, validates conversion bounds and writes a new package without overwriting an existing directory.

After package publication, the UI invokes the verifier with the original source path. This checks both the generated linear output and the original source against the recorded SHA-256 and byte counts.

## Output and limitations

The output directory contains `texture-mips.linear.bin` and `texture-mips.manifest.json`. The binary is concatenated linear block data with per-level metadata in the manifest.

This is not a native Xbox 360 XPR/XG resource. The workflow does not infer title-specific offsets or pitches, decode texture formats, reconstruct packed mip tails, handle arrays/cubemaps/volumes, generate GPU fetch constants, compile shaders, bind resources at runtime, decrypt PS4 package contents or create a playable game.
