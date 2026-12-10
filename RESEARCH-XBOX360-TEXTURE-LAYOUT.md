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

## Current project status

- Conventional BC1, BC2 and BC3 top-mip decoding exists.
- The UI previews supported single-surface 2D DDS textures.
- The batch converter is being extended to export supported BC1/BC2/BC3 DDS top mips to PNG.
- No Xenos tile-address calculation, endian swap, mip packing, native texture descriptor parsing, or console-native texture emission has been implemented yet.
- Before implementing Xenos normalization, obtain a legitimately accessible Xbox 360 texture resource from the reference title or a public test fixture with known-good output. Validate every address/endian/mip rule against byte-for-byte fixtures.

## References

- Xenia Xenos GPU source: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/xenos.h
- TTGames-Workshop LIJ1 Xbox 360 prototype profile: https://github.com/Loomirr/TTGames-Workshop/blob/main/formats/nu20/lij1-xbox360/FORMAT.md
- tex_codec platform texture layout and codec reference: https://github.com/hearhellacopters/tex_codec
- Xenia GPU texture cache: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_cache.h