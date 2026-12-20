# Xbox 360 Xenos Texture Layout — Research Notes

**Status:** research / implementation specification, not an implemented converter  
**Scope:** Xenos GPU texture addressing and the metadata required before a safe PS4-to-Xbox 360 texture conversion can be attempted.

## Why a conventional DDS decoder is not enough

The current DDS pipeline decodes conventional linear BC1–BC5 data for inspection and preview. That is useful for viewing texture pixels, but it does not produce a valid Xbox 360 GPU resource. Xenos texture memory can use tiled addressing, format-specific endian transformations, aligned row pitches, and packed mip tails. Treating a linear DDS payload as if it were already Xenos-native can produce corrupted textures even when the BC block decoder itself is correct.

## Findings from Xenia's implementation

The Xenia emulator is a useful public reference because its GPU texture cache explicitly handles guest texture untiling and endian/format conversion before uploading host textures.

The texture fetch metadata represented in Xenia includes, among other fields:

- Resource dimension and dimensions (width, height, and depth/array size).
- Tiled versus linear storage.
- Row pitch.
- Texture format and endian mode.
- Base-level and mip-level memory locations.
- Maximum mip level and packed-mip state.

This means the target conversion path needs an explicit resource descriptor. A DDS header alone cannot be treated as a complete Xenos resource descriptor.

### Alignment and tiling observations

Xenia's Xenos definitions document a 256-byte row alignment requirement for linear texture block rows. Its address helpers also describe different tiled-address periods depending on bytes per block and whether the resource is 2D or 3D. The emulator's texture-loading code describes tiled regions in block coordinates and handles 3D resources separately.

Implementation consequence: do not reuse one generic Morton/Z-order function for every Xenos texture. The address calculation must select the correct 2D/3D path and block size, and must account for the pitch and resource flags supplied by the source metadata.

### Endian handling

Xenia stores an endian mode in the texture fetch metadata and applies conversion as part of texture loading. The required transformation is tied to the resource's format and endian mode; it must not be guessed from the file extension or applied as an unconditional whole-file byte swap.

Implementation consequence: represent endian mode explicitly in the resource descriptor, implement and test each supported mode at the element/block level, and reject unknown combinations.

### Mip placement

The Xenos texture metadata includes a packed-mips flag and separate base/mip memory locations. The packed mip tail is not safely modeled by simply concatenating conventional DDS mip levels. Until the source layout is known, the tool should report mip metadata as unknown rather than fabricate an Xbox 360 mip allocation.

## Proposed converter boundary

A future Xenos texture converter should accept a validated descriptor containing at least:

1. Resource dimension (2D, cube, or 3D) and array/depth count.
2. Width, height, and depth.
3. Xenos texture format and bytes per block.
4. Linear/tiled flag and pitch.
5. Endian mode.
6. Mip count, mip base address/offset, and packed-mip state.
7. Source payload range and expected allocation size.

The converter should then:

1. Validate dimensions, pitch, offsets, and allocation bounds before reading payload bytes.
2. Apply the format-specific endian transform.
3. Untile using the correct Xenos 2D or 3D address function when the resource is tiled.
4. Extract/crop valid texels or blocks from padded allocations.
5. Decode to a host image for preview, or emit a target resource only when its complete Xbox 360 container/header requirements are known.
6. Verify with synthetic address vectors and independently sourced reference assets.

## What is deliberately not implemented yet

- No Xenos tiling/untile algorithm has been added by this research note.
- No Xenos endian conversion has been added.
- No packed-mip or 3D texture extraction is claimed.
- No PS4 retail package decryption or licensing bypass is performed.
- A decoded PNG is an inspection artifact, not an Xbox 360-ready game texture.

## Public technical references

- Xenia texture_cache.h: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_cache.h
- Xenia xenos.h: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/xenos.h
- Xenia texture_cache.cc: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_cache.cc

These references are implementation research sources. Before production use, the project should pin the exact upstream revision used for each algorithm and preserve independent test vectors alongside any ported logic.
