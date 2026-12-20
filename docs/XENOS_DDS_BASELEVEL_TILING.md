# Xenos DDS tiling

`Xbox360DdsBaseLevelTiler` is the forward counterpart to the repository's bounded
`Xbox360TextureUntiler` for plain 2D block-compressed DDS textures.

## Supported input

- Legacy DXT1, DXT3, DXT5, ATI2 and BC5U FourCCs.
- DX10 BC1, BC2, BC3 and BC5 formats (including typeless variants with identical block layouts).
- One 2D surface only: arrays, cubemaps and volume resources are rejected.
- Xenos 2D block addressing with 32-block pitch alignment, 4 KiB output allocation rounding and explicit `Swap8In16` element byte order.

## Conversion operations

- `ConvertDdsBaseLevel` converts mip zero and reports the source-declared mip count. It does not require or convert the lower source mip payloads.
- `ConvertDdsMipChain` requires the complete standard linear DDS BC mip chain and converts each mip into a separately allocated tiled buffer. It validates the maximum legal mip count, every level's source extent, per-level output limits and a configurable aggregate output budget (512 MiB by default), and honors cancellation.
- The returned mip list is ordered from largest to smallest. Each result contains its visible dimensions, block dimensions, aligned pitch, endian mode and page-rounded data.

## Explicit limits

- No BC4, BC6H, BC7, uncompressed formats, arrays, cubemaps or volumes.
- The single-top-mip BC2/BC3 path accepts explicit DXT3/DXT5 and typed DXGI BC2/BC3 UNORM/sRGB formats only; premultiplied DXT2/DXT4 and typeless DXGI formats are rejected until their alpha/view semantics are handled explicitly.
- No packed Xenos mip-tail reconstruction: every returned level is an independent allocation. The source layout is standard linear DDS, not a proprietary Xbox 360 container.
- No XPR/XG container, GPU fetch constants, XEX generation, SDK build or hardware validation.
- The caller must still provide and validate the remaining resource metadata required by a real Xbox 360 runtime.
- The 4 KiB rounded output is a bounded buffer representation, not proof of a complete hardware allocation descriptor.

## Verification

Run the platform-neutral harness:

```powershell
dotnet run --project Xbox360DdsTiler.Tests -c Release
```

It checks base-level and complete mip-chain round trips using the repository's own untile/endian implementation, malformed/truncated input, aggregate limits and cancellation. This is an internal consistency test, not independent validation against XDK output or physical hardware.

## Intermediate package output

`Xbox360TiledDdsMipPackageWriter.WriteNew` writes a new, separate directory containing
`mip-00.bin`, `mip-01.bin`, and so on, plus
`xenos-tiled-mip-manifest.json`. The manifest records the format, visible dimensions,
block dimensions, pitch, endian mode, file length and SHA-256 digest for each mip.

The writer snapshots the input descriptor list, validates the layout and aggregate
512 MiB payload limit, hashes while writing, honors cancellation, stages the complete
directory beside the destination and publishes it with a no-overwrite directory move.
It rejects symbolic-link/reparse-point parent paths. A failed or cancelled operation
cleans its staging directory.

This is a reproducible intermediate asset folder defined by Porting Studio. It is
not an official Xbox 360 resource container and does not replace XPR/XG generation.

## Package validation rules

Before writing any files, the package writer accepts only the supported BC1, BC2,
BC3 and BC5 format labels with their matching 8-byte or 16-byte block sizes. It
requires a defined endian-mode value, a 32-block-aligned pitch within the Xenos
addressing limit, and a data buffer that covers the complete visible tiled region.
For multi-level packages, every level after mip zero must have the exact standard
DDS dimensions produced by integer-halving each preceding dimension with a minimum
of one texel. Merely non-increasing or unrelated mip dimensions are rejected.

These checks protect the intermediate manifest from internally inconsistent metadata;
they do not establish that the recorded endian mode or independent mip allocations
match a real game's fetch descriptors or Xenos packed-mip-tail rules.

 
## Package verification

`Xbox360TiledDdsMipPackageVerifier.Verify` reads the bounded JSON manifest and
validates its schema/status, format and block-size pairing, exact mip progression,
layout dimensions, pitch, endian enum, allocation coverage, aggregate byte count,
and per-file size and SHA-256 digest. It accepts only the expected sequential
`mip-NN.bin` payload names, rejects reparse-point paths/files, caps the manifest
at 1 MiB and checks cancellation while hashing.

Without an original source path, the verifier detects accidental corruption and
malformed package metadata but does not prove conversion provenance. When the
original DDS is supplied, it additionally validates the source filename, length and
SHA-256, regenerates the complete mip chain from the source DDS, checks each
regenerated mip's dimensions, block layout, pitch, endian mode and allocation size
against the manifest, and compares every regenerated tiled byte with its package
payload. It rechecks the source hash after conversion verification. The prepared
DDS batch pipeline uses this source-aware mode before publication and during later
batch verification. Regression coverage recalculates a tampered mip's manifest hash
and confirms that integrity-only verification can pass while source-aware verification
rejects the altered payload. This is a reproducibility check for the intermediate
format, not a cryptographic signature or certification of Xbox 360 hardware layout.

The single-top-mip `DdsXbox360TextureConversionVerifier` separately verifies the
`texture.xenos2d` output manifest and payload. It rejects duplicate JSON properties,
invalid or missing scope metadata, ambiguous premultiplied/typeless source-format
labels, unexpected package entries and payload hash/length mismatches. When the
original DDS is supplied, it confirms source identity and replays the explicit
endian-and-tiling conversion byte-for-byte. This is an integrity and reproducibility
check for the intermediate output, not a native resource or hardware compatibility
certification.

The writer and verifier also cap the number of entries to the maximum legal mip
count derived from the base width and height, and require every level to retain
the same endian-mode metadata. A 1x1 base texture therefore cannot claim multiple
repeated 1x1 levels.

The verifier also requires a non-default creation timestamp and a bounded, non-empty list of package limitations. This prevents a manifest from omitting its declared scope and qualification metadata while still appearing valid.


## Desktop workflow

The **Export Xenos DDS Mips** window reads the selected DDS, converts the declared mip chain, then reverses the endian transform and untile operation for each mip and compares the reconstructed bytes with the original linear DDS payload before publishing the package. After publication, it runs the manifest verifier and checks that the verified mip count, format and aggregate payload size match the generated package. Cancellation is disabled after the atomic package publication step because verification cannot safely roll back an already-published output.


### Padded-pitch resource-layout validation

The schema-v1 resource-layout reader now requires every explicit subresource range to cover its declared tiled pitch multiplied by block-row count, depth slices, and bytes per block. It no longer accepts a descriptor whose range covers only the unpadded logical blocks while omitting the padded storage rows. Focused tests cover undersized and complete BC1 2D layouts and an undersized 3D volume layout. This is a conservative byte-capacity check; it does not claim that the descriptor matches undocumented XPR/XG allocation rules.


### Xenos storage planning regression coverage

The focused DDS/Xenos test project now compiles the non-packed resource storage planner and conservative address auditor. Tests exercise a fully covered single-level BC1 surface, a three-level BC1 chain with visible base/final mip storage and 32-block-aligned intermediate mip storage, and the explicit not-assessable status for 1D address auditing. These checks remain emulator-reference screening and do not certify native XPR/XG allocations.


### Descriptor and package integration tests

The focused suite now exercises descriptor serialization and strict read-back, package-size coverage and SHA-256 reporting, refusal to overwrite an existing descriptor, rejection of a truncated payload, and duplicate JSON property rejection. This verifies the intermediate descriptor/package contract end to end without asserting native Xbox resource compatibility.


### TGA package verifier hardening

TGA Xenos package verification now requires a valid creation timestamp, bounded source filename, and 3–32 nonempty bounded limitation statements. It also requires the exact manifest filename and exact two-file package inventory (manifest plus surface payload), rejecting extra files, subdirectories and reparse points. The focused test suite now builds a small TGA package, verifies source replay, and checks rejection of an extra file, missing limitations and missing timestamp.


### TGA descriptor-aware verification

The TGA package verifier accepts either the original two-file package or the same package with its optional schema-v1 layout sidecar. When the sidecar exists, it is parsed with the strict layout reader and cross-checked against the manifest's dimensions, RGBA8 format, pitch, endian mode, mip range, and exact payload range. Any other extra file or directory remains rejected. The WPF TGA export now writes the descriptor, verifies its payload range and SHA-256, then performs the final source-replay/package verification with the descriptor present.


### TGA tiled storage extent correction

The TGA RGBA8 encoder now pads its output to at least both the declared pitch-row byte count and the conservative Xenia-reference 2D tiled-address upper bound. The tile function's minimum logical-pixel address span is not by itself sufficient to back a reusable descriptor with the declared pitch. Padding bytes are zero-filled and included in the package SHA-256. Focused tests assert the output covers the upper bound and that the generated descriptor passes the address auditor.


### DDS BC2/BC3 top-mip resource descriptors

The single-top-mip DDS BC2/BC3 converter now pads output to cover both declared pitch rows and the conservative Xenia-reference tiled-address upper bound. Its verifier replays the same padded output and accepts one optional `texture.xenos2d.layout.json` sidecar, cross-checking BC2/BC3 format, texel/block dimensions, pitch, endian mode, mip range and exact payload range. The descriptor writer first verifies the two-file DDS package, then emits the schema-v1 layout. The WPF export writes and verifies this sidecar for dimensions within the schema-v1 8192-texel limit, then performs final source replay with the sidecar present. Larger DDS textures still export and source-replay, but skip the schema-v1 sidecar until its dimension bounds are expanded.


The TGA package verifier also stops inventory enumeration after the fourth entry; the package contract permits only the manifest, texture payload and optional layout sidecar. This bounds work on directories containing large numbers of unrelated entries.
