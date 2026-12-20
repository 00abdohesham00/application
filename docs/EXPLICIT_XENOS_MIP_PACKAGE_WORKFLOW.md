# Explicit Xenos mip-package workflow

## Purpose

The desktop app now exposes **Build Explicit Xenos Mips** with a 2D texture / 3D volume selector. This workflow connects a caller-authored layout file to the matching Xenos 2D or 3D converter, package builder and source/output verifier.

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

For a 3D volume, select **3D volume** and include `depthInBlocks` on every level:

```json
{
  "schemaVersion": 1,
  "levels": [
    {
      "dataOffset": 0,
      "dataLength": 98304,
      "widthInBlocks": 40,
      "heightInBlocks": 20,
      "depthInBlocks": 9,
      "pitchInBlocks": 64,
      "bytesPerBlock": 4,
      "endianMode": "Swap8In32"
    }
  ]
}
```

The 3D reader supports explicit volume mip subresources with width/height up to 2048 blocks and depth up to 1024 blocks. It rejects duplicate/unknown JSON properties, overlapping ranges, invalid depth/pitch/block sizes, unsupported enum values, and plans over 64 KiB. The 3D package verifier records and checks depth-aware output byte counts in addition to source/output hashes.

## Validation

The plan reader rejects unsupported schema versions, unknown JSON properties, missing/empty or excessive mip lists, invalid dimensions/pitches/depth/block sizes/endian modes, overlapping source ranges, reparse-point plan files and plans over 64 KiB. The builder performs the authoritative source-range-within-file check, validates conversion bounds and writes a new package without overwriting an existing directory.

Before publishing, each builder verifies the staged package and original source. After publication, the UI invokes the source-aware verifier again. It checks the source filename, byte count and SHA-256, regenerates every 2D or 3D mip from its exact source byte range using the recorded dimensions, pitch, block size and endian mode, and compares the regenerated linear bytes with the package payload. It then rechecks source and output hashes to detect changes during verification. An integrity-only package check without the original source does not establish that the output was correctly converted.

## Output and limitations

The output directory contains `texture-mips.linear.bin` and `texture-mips.manifest.json`. The binary is concatenated linear block data with per-level metadata in the manifest.

This is not a native Xbox 360 XPR/XG resource. The workflow does not infer title-specific offsets or pitches, decode texture formats, reconstruct packed mip tails, handle arrays/cubemaps or packed mip tails, generate GPU fetch constants, compile shaders, bind resources at runtime, decrypt PS4 package contents or create a playable game.
