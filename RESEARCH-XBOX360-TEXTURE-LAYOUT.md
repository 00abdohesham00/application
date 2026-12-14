# Xbox 360 Xenos texture research notes

Date: 10 December 2026

## Why the current DDS decoder is not an Xbox 360 texture converter

The application now decodes conventional linear DDS BC1/DXT1, BC2/DXT3 and BC3/DXT5 top-mip data. That is only the block codec layer. Xbox 360 Xenos resources add separate storage rules: tiled addressing, format-dependent byte order, pitch/alignment, and mip allocation/layout. A BC1 block can be decoded correctly after extraction and still appear corrupted if the stored bytes are not first normalized from the Xenos resource layout.

## Public implementation references

1. **Xenia — Xenos GPU definitions and implementation**
   - Repository: https://github.com/xenia-project/xenia
   - Relevant source: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/xenos.h
   - Xenia's Xenos definitions distinguish texture format, endianness, tiled state, dimensions, pitch and mip state. Its texture implementation should be treated as a primary reference for the GPU-side rules, not replaced by a generic DDS decoder.
2. **TTGames-Workshop — LIJ1 Xbox 360 prototype findings**
   - Format notes: https://github.com/Loomirr/TTGames-Workshop/blob/main/formats/nu20/lij1-xbox360/FORMAT.md
   - The documented profile is explicitly based on a supplied March 2008 LEGO Indiana Jones 1 prototype. It describes a NU20 container, 180-byte texture descriptors, relative payload pointers, format codes and observed GPU words. It reports BC1, BC2, BC3, BC5 and RGBA32F variants, and 8-in-16 endian for the compressed formats.
   - This is useful evidence for one TT Games title/profile only. It is **not** a universal TT Games, LEGO Batman 3, LEGO DC Super-Villains or PS4 asset specification.
3. **tex_codec — codec and platform-layout comparison**
   - Repository: https://github.com/hearhellacopters/tex_codec
   - It documents a separate platform unswizzle/reswizzle layer in addition to BC decoding. This is useful as a comparison/test reference; it is not currently a Porting Studio dependency.

## Implementation implications

A safe future Xenos conversion pipeline must keep these stages separate:

1. **Container/descriptor parsing:** identify the actual game-specific texture record and validate its declared dimensions, format, mip count, payload pointer and payload allocation.
2. **Resource layout normalization:** determine linear vs tiled storage, element/block dimensions, pitch/alignment, endian mode, mip offsets/packed mip rules and face/array layout from the actual descriptor/profile.
3. **Block/pixel decoding:** decode the normalized BC or linear pixel data.
4. **Target output:** emit a conventional DDS/PNG for inspection, or a separately validated Xbox 360-native resource/package if the game runtime requires one.

Do not infer the resource layout from a DDS extension, DXT1, DXT5, or a file extension alone. Do not copy a NU20/LIJ1 prototype descriptor parser into the PS4 game path without a matching target-game sample and corroborating metadata.

## Current project status (updated 14 December 2026)

- Conventional DDS top-mip decoding includes BC1/BC2/BC3 and selected linear DXGI formats. The linear path includes R8/RG8, packed RGB, RGBA8/BGRA8 and R16-family formats, including R16_FLOAT, R16G16_FLOAT and R16G16B16A16_FLOAT for SDR preview/export. Half-float preview clamps finite values to [0, 1] and maps non-finite values to zero; it does not preserve HDR range.
- The DDS inspector reports DX10 premultiplied, opaque and custom alpha semantics. The linear preview applies opaque mode; it does not unpremultiply premultiplied RGB or interpret custom alpha semantics.
- The batch converter can export supported DDS top mips to validated PNG output. Unsupported formats, resource dimensions and container layouts are rejected rather than silently guessed.
- Bounded Xenos address/untile primitives now exist for explicitly described 2D and 3D block surfaces. They separate tiled-address normalization from format decoding and apply an explicitly selected endian mode after untile.
- Explicit 2D and 3D mip-chain conversion descriptors accept caller-supplied offsets, lengths, block dimensions, pitch, bytes-per-block and endian mode. The converter validates source ranges, rejects overlapping mip ranges, bounds output allocation and supports cancellation.
- These primitives do **not** parse a game-specific resource descriptor, infer platform pitch or mip offsets, implement packed mip tails, handle arrays/cubemaps, create GPU resources, or emit a complete Xbox 360-native game resource. They are not proof of a playable target-game texture pipeline.
- The regression suite now includes separate test-only implementations of Xenia's documented `Tiled2D` and `Tiled3D` address formulas and compares them across supported block sizes and tile/slice boundaries. This is an algorithm cross-check, not a byte-for-byte capture from a game resource. The next validation step remains independent byte fixtures for endian/mip behavior, then parsing a documented target-game descriptor only when a legitimate sample and corroborating format evidence are available.

## References

- Xenia Xenos GPU source: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/xenos.h
- Xenia tiled texture address reference (`Tiled2D` / `Tiled3D`): https://github.com/xenia-canary/xenia-canary/blob/canary_experimental/src/xenia/gpu/texture_address.h
- TTGames-Workshop LIJ1 Xbox 360 prototype profile: https://github.com/Loomirr/TTGames-Workshop/blob/main/formats/nu20/lij1-xbox360/FORMAT.md
- tex_codec platform texture layout and codec reference: https://github.com/hearhellacopters/tex_codec
- Xenia GPU texture cache: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_cache.h