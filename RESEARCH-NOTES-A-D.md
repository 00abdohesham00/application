# Research Notes — Parts A–D

Updated: 11 December 2026 (A–D validation and Xenos texture research)

This note separates documented observations from assumptions that still need validation against authorized files from the exact PlayStation 4 release/build.

## D — TT Games archive structures

### Observed in public community tooling

- TT Games games commonly store assets in DAT archives, with a companion HDR used by some title/build variants. The public QuickBMS script handles both separate-HDR and embedded-metadata cases.
- Its CC4 branch reads a big-endian `.CC4` / `0TAD` header and uses multiple physical record layouts selected by the signed `TYPE_BOH` field: packed-short + 32-bit offset for values at or below -13; 64-bit offset for -12/-11; 32-bit offset and packed-size flag for -10; and a compact 32-bit-high/8-bit-low offset form for newer values.
- The current inspector intentionally reports structure and payload-range diagnostics only. It does not extract or decompress payloads.

### Implemented wrapper-prefix triage (read-only)

The DAT inspector now checks the first four bytes before interpreting them as an embedded metadata pointer. It identifies CMP2 whole-DAT wrapping and labels DFLT, RFPK, LZ2K, ZIPX and OODL as candidate wrapper signatures reported by public research. These results remain **unknown/unverified** for the exact Batman 3 PS4 and DC Super-Villains PS4 builds. The inspector does not parse wrapper headers, decompress, extract or infer a compression algorithm from the signature alone.

References:
- QuickBMS TT Games script: https://github.com/xmusjackson/ttgames-quickbms/blob/main/ttgames.bms
- TT Games archive workflow overview: https://github.com/AlubJ/TTGames-LEGO-Documentation/blob/main/tutorials/getting-started.md
- NTT DAT exporter notes that its implementation is work in progress and its reported test target is LEGO City Undercover DX11: https://github.com/Divengerss/NTT-Dat-Exporter

### Compatibility boundary

Community tools listing LEGO Batman 3 support do not establish that the exact PS4 release uses the same record layout, compression wrapper, names table, or payload conventions as a PC or PS3 release. The TTGames-Workshop coverage matrix labels Batman 3 as PC and describes partial model/animation workflows; it does not establish PS4 importer/exporter support.

Reference: https://github.com/Loomirr/TTGames-Workshop

Required validation before title-specific parsing is promoted from experimental:
1. Record the exact game title, platform, region/build/update and source file hashes.
2. Inspect authorized DAT/HDR samples and compare declared offsets/counts with the actual file lengths.
3. Verify representative archive versions and payload signatures independently.
4. Keep unknown versions classified as unknown; do not guess a decompressor from file extension alone.

## B — Texture layout research

- Xbox 360 Xenos texture handling is not equivalent to writing a DDS header. The GPU has explicit texture format and endian modes, and tiled surfaces require address mapping.
- Xenia's texture resource key tracks more than a format: tiled state, packed-mip state, dimensions, depth/array size, pitch, mip range, format and endian mode are distinct inputs. This confirms that a future Xbox texture writer needs a complete resource descriptor rather than a single "DXT" label.
- Public Noesis code and other community implementations provide reference forms of XGAddress2DTiledOffset. They must be compared against an independent reference and tested pointwise across pitches, block sizes, tile boundaries and edge dimensions before use.
- A newer DDX format research note describes a Fallout-specific Xbox 360 container. Its Xenos tiling and byte-order discussion is useful as a worked example, not a universal LEGO or TT Games file specification. In particular, a block-compressed DXT payload must be tiled in block coordinates with the correct block pitch; pixel-coordinate assumptions produce incorrect addressing.
- Mip layout is a separate concern: packed mips and mip-tail placement are represented explicitly in Xenia's texture key and must not be approximated by simply halving dimensions and concatenating linear mip buffers.

References:
- Xenia Xenos GPU definitions: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/xenos.h
- Xenia texture resource metadata (tiled, packed mips, pitch, format, endian mode): https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_cache.h
- Noesis Xbox 360 tiling helper: https://github.com/leeao/Noesis-Plugins/blob/master/Textures/inc_xbox360_untile.py
- DDXConv Xbox 360 DDX research (Fallout-specific worked example; not a universal game format): https://github.com/slfx77/bethesda-multitool/blob/main/docs/Xbox_360_DDX_Format.md
- Example of format-specific Xenos endian and tiled-surface handling: https://github.com/hearhellacopters/tex_codec

Implementation boundary: current DDS work includes bounded CPU top-mip decoding for conventional linear DXGI RGBA8/BGRA8 and BC1/BC2/BC3/BC4/BC5 UNORM/SNORM single-surface 2D textures, plus metadata inspection and payload-size estimation for additional recognized formats. It is not a Xenos unswizzler/reswizzler, mip-tail builder, tiled-layout decoder, or native Xbox texture writer. Before adding those stages, define a typed resource descriptor for format, element/block size, dimensions, pitch, tile mode, endian mode, array/depth, mip levels and packed-mip state; reject unknown combinations rather than guessing.

### Implemented Xenos 2D tiling and endian primitives (11 December 2026)

The project now has a bounded 2D Xenos block-address calculator and untile-to-linear operation. The address calculation follows the independently documented Xenia Tiled2D model: 32x32 macro tiles, bank/pipe interleave, and a block-size-dependent address period. The address period is 128x128 blocks for 1-byte elements, 64x64 for 2-byte elements, and 32x32 for 4-byte-or-larger elements. These address periods must not be confused with storage pitch/height alignment: Xenia documents 32x32-block storage alignment for 2D subresources, while the tiled address equation interleaves bank/pipe bits. The untile routine therefore requires a pitch aligned to 32 blocks and validates each computed address against the actual supplied allocation; it does not assume pitch × height × bytes-per-block is the correct allocation extent. Input and output are capped at 512 MiB.

A separate endian helper implements the four Xenos byte-lane modes: NONE, 8-in-16, 8-in-32 and 16-in-32. The mode must come from a validated texture descriptor; the helper does not infer it. The composed surface conversion accepts a cancellation token and checks it between rows and during endian processing; invalid endian enum values are rejected before untile work begins. Regression tests check address uniqueness/bounds across all five supported block sizes, a multi-tile surface, a synthetic untile round-trip, 1-/2-byte surfaces with 32-block pitch, undersized interleaved allocations, truncated input, invalid pitch, and exact endian byte patterns. A small typed 2D surface descriptor now composes the untile and explicitly selected endian stages; it does not infer dimensions, pitch or endian mode from source bytes.

### Implemented Xenos 3D volume tiling (11 December 2026)

A separate 3D address and untile implementation now follows Xenia's Tiled3D equation rather than reusing the 2D function. It models 32x16x4 macro tiles, the Z-dependent bank/pipe interleave, 3D storage height alignment, and the distinct address periods: 64x32x8 blocks for 1-byte elements and 32x32x8 for 2-byte-or-larger elements. A typed 3D descriptor composes volume untile with an explicit endian stage. The implementation is bounded to 2048x2048x1024 block coordinates as a conservative safety cap and 512 MiB buffers, supports cancellation, and checks every source address against the supplied allocation.

Regression tests cover address bijection and bounds for 1/2/4/8/16-byte blocks, a synthetic 3D volume round-trip, composed untile/endian conversion, and truncated source data. This remains one 3D subresource only: it does not parse a PS4 volume descriptor, support arrays/cubemaps, reconstruct mip chains or packed mip tails, or emit a native Xbox 360 GPU resource.

This is deliberately a **primitive, not a finished texture pipeline**. It does not parse a PS4 texture container, derive a Xenos resource descriptor, support arrays/cubemaps or packed mip tails, decode/encode BC data in target layout, or emit native GPU resources. Xenia's notes also warn that pitch/height alignment and actual guest allocation sizes can differ, so the simple padded-surface requirement here must not be generalized to every console texture allocation.

Additional references:
- Xenia-canary texture_address.h (Tiled2D address equation, bank/pipe interleave, macro-tile periods): https://github.com/xenia-canary/xenia-canary/blob/canary_experimental/src/xenia/gpu/texture_address.h
- Xenia xenos.h (format/endian fields and format-dependent texture address granularity): https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/xenos.h
- Xenia texture-layout notes (pitch, 32x32 alignment, packed mips, linear row alignment and endian behavior): https://github.com/PaulCombal/mw2-recompiled/blob/master/docs/textures.md
- Xbox 360 endian-mode reference table: https://github.com/jrobiche/xbox360-aurora-developer-documentation/blob/main/docs/aurora-0.7b.2r1655-assets/README.md

## A — Model and geometry research

The current geometry-quality stage accepts OBJ position/face data and performs structural checks. OBJ is an intermediate format, not evidence that the proprietary PS4 game model container has been decoded. The next major model milestones remain vertex attributes, index buffers, coordinate conventions, skeleton/skin weights, animation tracks, material bindings, LODs and collision data.

No model should be declared Xbox-ready solely because it can be exported to OBJ.

## C — Material and shader research

The MTL conversion stage emits an engine-neutral JSON material manifest. MTL properties are useful as a portable staging representation, but they do not describe every proprietary game shader feature or the original PS4 rendering pipeline. The MTL specification includes view-dependent `d -halo` dissolve, which cannot be represented by a single constant opacity; the converter now preserves its factor separately and the shader analyzer flags the feature. The specification also defines illumination modes 0–10 and texture-map options such as `-blendu`, `-blendv`, `-clamp`, `-mm`, `-o`, `-s`, and `-t`.
Xbox 360 shader output requires an explicit target feature policy, vertex/pixel shader implementation, resource binding and visual validation; the current analyzer does not generate or compile target bytecode.

Reference: https://github.com/JeremyAnsel/JeremyAnsel.Media.WavefrontObj/blob/master/Specs/mtl.txt

## Evidence required to move A–D toward title-specific compatibility

A compact authorized sample set is sufficient; the full game need not be uploaded. The game scanner now records the first 32 DAT header bytes and a SHA-256 prefix fingerprint over up to the first 64 KiB. This is a sample fingerprint, not a full-file hash or proof of game identity. Useful evidence includes:
- DAT/HDR file sizes, full-file hashes when available, the scanner's 32-byte DAT header preview and 64 KiB prefix hash, plus any metadata/header sample the user is authorized to share.
- A few extracted, non-sensitive sample asset files with extensions, sizes and first 64 bytes.
- For models: a small mesh sample or parser report containing vertex/index counts, vertex stride, attribute declarations and coordinate bounds.
- For textures: header fields, dimensions, format identifiers, mip count, array/depth fields and payload byte count.

Never infer proprietary layout from a filename alone. Do not bypass encryption or claim support for a platform/build that has not been tested.

### Additional D research — CC4 member compression families (11 December 2026)

A newer public format note reports additional compression paths in later TT Games archives. These findings are useful for designing a future read-only member classifier, but they are title/build-specific observations and are not yet verified against the user's PS4 samples:

- **DFLT:** reported in LEGO Star Wars: The Skywalker Saga 1.10.0 shader members. The note describes a 12-byte chunk header carrying stored and decoded lengths, followed by a DEFLATE block whose block-type bits differ from the standard zlib expectation in the observed files. Its implementation validates complete input consumption and exact decoded output length against the enclosing member.
- **RFPK:** reported as a headerless command stream in compressed shader members for CC4 layouts -11 and -12 in LEGO City Undercover 1.0.2 and The LEGO NINJAGO Movie Video Game 1.0.2. The enclosing chunk provides input/output lengths; overlapping backreferences are required by the reported decoder.
- **OODL:** the same note groups OODL with DFLT as a chunk-framed compression path. The current Porting Studio does not implement any of these payload decoders.

Reference: nxnative packing research, including the reported title/builds and validation constraints: https://github.com/seedds/nxnative/blob/main/docs/reference/packing.md

Implementation decision:
1. Do not infer DFLT/RFPK/OODL from a DAT extension or from CC4 record version alone.
2. First add a bounded, read-only member-prefix classifier that records raw signature/header bytes and validates declared compressed/uncompressed lengths against the indexed member range.
3. Keep each decompressor behind a separate format-specific implementation with strict input-consumption, output-size, cancellation, and expansion-ratio limits.
4. Add synthetic fixtures plus authorized samples from the exact PS4 Batman 3 and DC Super-Villains builds before marking any family supported.
5. Never silently fall back to a different decoder when a signature or length check fails.

This research does not establish that these compression families occur in LEGO Batman 3 PS4 or LEGO DC Super-Villains PS4. It does not add extraction or decryption support.

