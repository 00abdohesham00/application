## AssetScene block-compressed BC intermediate path

The application now has a separate `AssetSceneXenosBlockTextureEncoder` for explicitly described linear BC1, BC2, BC3 and BC5 2D textures. It validates each mip's texel dimensions, 4x4 block geometry, exact contiguous source byte range and caller-selected endian mode, then tiles each mip independently and verifies it by untile/read-back. `Xbox360TextureResourceLayoutDescriptorWriter.WriteAssetSceneBlockSurface` writes a schema-v1 sidecar with format-specific block dimensions, per-mip ranges, package SHA-256 and per-mip SHA-256. The prepared-package readiness auditor recognizes `.bc.xenos` payloads and `.bc.xenos.layout.json` descriptors, including orphan-payload detection.

This is a low-level conversion foundation now exposed through a prepared-package BC AssetScene batch workflow and a dedicated WPF action. The batch converts supported BC textures, records unsupported inputs, writes verified payload and layout sidecars, and independently verifies its published output. It still does not serialize native XPR/XG headers, fetch constants, packed mip tails or title-specific resource registration. Endian mode remains explicit input, not a value inferred from the source game.

# Xenos native texture-resource research notes

Last reviewed: 2026-12-18

## Purpose and scope

This note records implementation constraints found in the public Xenia Xbox 360 emulator source. Xenia is a valuable independent implementation/reference, not a complete official Xbox 360 hardware specification and not proof that a particular game uses a particular layout. These notes guide future work; they do not certify this application's intermediate texture packages as native Xbox 360 resources.

## Resource metadata that must be known

Xenia's texture-fetch interpretation carries substantially more information than a width, height, format and byte array:

- Resource dimension: 1D, 2D/stacked array, 3D volume, or cube.
- Logical width, height and depth/array-layer count.
- GPU texture format and format-specific block geometry/bytes per block.
- Endian mode.
- Tiled versus linear storage.
- Whether packed mip storage is enabled.
- Minimum and maximum mip levels.
- Base and mip memory locations, which can be separate.
- Pitch, which is not always identical to logical width.

The source maps these values from the Xbox 360 texture fetch constant and then calculates extents and memory ranges. A conversion plan that omits these fields cannot safely claim to reconstruct the original resource layout.

## Storage and tiling constraints

The Xenia address implementation documents these important rules:

- 2D storage dimensions are aligned to 32x32 blocks for subresource/macro-tile calculations.
- 3D storage dimensions use 32x32x4 alignment, while the 3D macro tile is 32x16x4.
- Non-base mip dimensions may require power-of-two alignment before address calculation.
- Linear rows have a 256-byte alignment rule in the documented storage calculations.
- Tiled address calculation uses macro-tile, micro-tile, pipe and bank components. It is not simply row-major data with a Morton swizzle.
- Merely multiplying aligned pitch, height and depth is not always a safe allocation-size estimate; tightly allocated resources can omit padding that a naive estimate would read.

The application's current explicit 2D/3D tilers cover address transforms for caller-supplied subresource descriptors. They do not yet implement every resource-allocation, base/mip placement or fetch-constant rule.

## Tiled address extent calculation

The application now includes `Xbox360TextureAddressExtentCalculator`, which translates Xenia's `GetTiledAddressUpperBound2D` and `GetTiledAddressUpperBound3D` helpers into bounded C# calculations. Inputs are explicit visible block extents, aligned pitch/height and bytes per block. The implementation accounts for the special one-byte and two-byte address spans as well as the normal larger-block spans.

Reference: [Xenia `texture_util.cc`](https://github.com/xenia-project/xenia/blob/95a5c3ee250f80c3b9d139658649d9ffb6db3eec/src/xenia/gpu/texture_util.cc), functions `GetTiledAddressUpperBound2D` and `GetTiledAddressUpperBound3D`.

This calculator provides an address upper bound for one explicit tiled subresource. It does not determine game-specific pitch, derive mip/array/face strides, estimate allocation padding across the whole resource, or resolve packed mip-tail placement. It is an emulator-reference calculation, not an official hardware allocation guarantee.

## Resource subresource address audit

`Xbox360TextureResourceAddressAuditor` now applies the independently implemented 2D/3D upper-bound functions to every explicit subresource in a structurally valid layout. It reports whether each declared range covers the reference address span, and distinguishes unsupported 1D assessment from a passing result. This is intentionally a separate audit rather than a schema-reader rejection: existing descriptors may represent logical payload lengths rather than padded tiled allocations. A warning identifies a range that is too short for the address function, but a passing result is not proof of the complete GPU allocation, base/mip stride, or native resource registration.

## Packed mip tail occupied extent

`Xbox360PackedMipTailExtentCalculator` aggregates the packed levels using the pinned Xenia `GetGuestTextureLayout` pattern: it computes the maximum X/Y (and 3D Z) block extent from each packed mip's offset plus its actual mip dimensions, derives the tile-aligned row pitch and slice-row stride from the power-of-two base dimensions, then applies the existing 2D/3D tiled-address upper-bound calculation. It deliberately does not assume that packed mip rectangles must be disjoint; the reference implementation's placement rules and tail extents are more nuanced than a simple rectangle-packing check. The resulting byte count is a conservative address upper bound, not the exact storage allocation. The schema-v1 reader still rejects packed-tail declarations because complete base/mip placement and native resource registration are not yet implemented.

## Guest texture storage-size planning

`Xbox360TextureResourceStoragePlanner` translates the relevant 2D/cube portion of Xenia's `TextureExtent::Calculate` and `TextureInfo::SetupMemoryInfo` bookkeeping. For supported non-packed 2D arrays and one six-face cube, it reports visible base/final mip byte requirements, fully aligned intermediate mip sizes, mip-region offsets, and whether explicit descriptor pitches match reference-derived pitches. It declines 3D, 1D and cube-array cases. The separate `Xbox360Texture3DGuestLayoutPlanner` handles non-packed 3D volumes beginning at mip zero, including 32-block row/Z-stride alignment, four-slice depth alignment, 4 KiB mip strides, and per-mip address extents. Both are deliberately separate from the conservative tiled-address upper-bound audit. The 2D/cube implementation follows the pinned Xenia `texture_extent.cc` and `texture_info.cc`; the 3D implementation follows the pinned `GetGuestTextureLayout` path in `texture_util.cc` at revision `95a5c3ee250f80c3b9d139658649d9ffb6db3eec`. These are emulator-reference estimates, not hardware certification.

## Non-packed 3D guest layout planning

`Xbox360Texture3DGuestLayoutPlanner` ports the 3D path of Xenia's `GetGuestTextureLayout` for schema-v1 non-packed volume layouts beginning at mip zero. It calculates 32-block-aligned row pitch and Z-slice rows, aligns volume depth to four slices, aligns each mip stride to 4 KiB, computes tiled or linear per-mip data extents, and derives offsets/total extent for the mip region. The linear path applies the 256-byte row alignment to non-base mips. It reports descriptor offset/pitch/length mismatches as warnings. This remains a pinned emulator-reference calculation, not a certified hardware layout.

## Desktop resource-layout audit

The main toolbar now exposes **Audit Xenos Resource**, a WPF workflow that combines the strict schema-v1 descriptor/package verifier with `Xbox360TextureResourceAddressAuditor`. It displays the package byte count and SHA-256 alongside per-mip/per-slice conservative address-upper-bound findings and Xenia-reference base/mip storage estimates, and supports cancellation. It is an inspection workflow only; it does not modify or convert the package.

## Guest storage extents and allocation-size distinctions

Xenia's `TextureExtent::Calculate` implementation aligns guest tiled block pitch and block height to 32 blocks. Its `TextureInfo::SetupMemoryInfo` then uses visible blocks for the base mip and final mip, while intermediate non-packed mip levels contribute their full aligned block extent. This is a different calculation from the conservative `GetTiledAddressUpperBound2D/3D` helpers. Consequently, an address-upper-bound audit can intentionally report a larger number than a tightly sized region accepted by Xenia's texture-memory bookkeeping; that result must be treated as a screening warning, not a native-allocation failure. Reference files at the pinned Xenia revision: [`texture_extent.cc`](https://github.com/xenia-project/xenia/blob/95a5c3ee250f80c3b9d139658649d9ffb6db3eec/src/xenia/gpu/texture_extent.cc) and [`texture_info.cc`](https://github.com/xenia-project/xenia/blob/95a5c3ee250f80c3b9d139658649d9ffb6db3eec/src/xenia/gpu/texture_info.cc).

## Packed mip tails

Packed mips are a separate layout problem, not just a list of independently tiled mip surfaces. Xenia's implementation walks the mip chain, identifies the transition into a shared packed tile, and calculates per-level offsets within that tile. Its comments describe small mip levels (including 16x16 and smaller cases) sharing a tile, with layout dependent on aspect ratio and format block geometry.

The current Porting Studio mip-package workflows deliberately require explicit per-level descriptors and keep levels independent. They must not infer or claim packed-tail support until the layout has been independently implemented and regression-tested against trusted examples.

## Packed mip-tail coordinate planner

The application now includes `Xbox360PackedMipTailPlanner`, a deliberately narrow implementation of Xenia's `GetPackedMipOffset` algorithm. Given explicit logical dimensions, dimension type, format block geometry and a mip index, it reports the first packed mip level and each packed level's X/Y/Z block coordinates within the shared tail tile.

Reference implementation: [Xenia `texture_util.cc`](https://github.com/xenia-project/xenia/blob/95a5c3ee250f80c3b9d139658649d9ffb6db3eec/src/xenia/gpu/texture_util.cc), function `GetPackedMipOffset`. Xenia is an independent emulator implementation and research reference, not an official hardware specification.

`Xbox360PackedMipTailExtentCalculator` now aggregates the packed levels' X/Y/Z block extents and applies the existing Xenia-reference 2D/3D tiled-address upper-bound functions. Before calculating, it independently regenerates the canonical mip-coordinate plan and requires a complete, ordered, contiguous chain with exactly matching per-level coordinates. Missing levels, duplicate identities, reordered entries, and altered offsets are reported as not assessable instead of producing a potentially understated extent. Dedicated regression fixtures cover 2D and 3D layouts, coordinate tampering, incomplete chains, storage-budget bounds and cancellation.

This still does **not** enable `packedMipTail=true` in the schema-v1 resource reader. It does not establish exact native allocation size, base/mip memory placement, per-face/per-slice strides, packed-tail byte serialization, or the native XPR/XG container. The calculated extent remains a conservative address upper bound from the pinned Xenia reference, not a hardware allocation guarantee. The schema reader continues to reject packed-tail packages.

## Format mapping

Xenia's format metadata distinguishes block width, block height and bits per pixel. Examples include:

- DXT1: 4x4 blocks, 4 bits per pixel.
- DXT2/3 and DXT4/5: 4x4 blocks, 8 bits per pixel.
- DXN: 4x4 blocks, 8 bits per pixel.
- Additional Xenos-only formats and special interpretations exist beyond the common DDS BC formats.

This is why source DDS format names should not be treated as a complete Xbox 360 GPU format descriptor. BC block-byte preservation is useful intermediate work, but native format codes, channel interpretation and title-specific usage still need evidence.

## AssetScene texture batch coverage

The prepared-package workflow now has two separate AssetScene texture batch paths:

- Linear RGBA8/BGRA8 2D textures are normalized to RGBA8, tiled per mip, independently untile/read-back verified, and emitted as .rgba8.xenos payloads.
- Linear BC1/BC2/BC3/BC5 2D textures retain their block-compressed format, apply the explicitly selected endian mode, tile per mip using block geometry, page-align the resulting intermediate, and independently untile/read-back verify each level. Outputs use .bc.xenos.

Both paths emit schema-v1 resource-layout sidecars with package identity and per-subresource offsets, extents, pitch and SHA-256. Their prepared-package verifiers validate source AssetScenes, strictly parse reports, reconcile the source texture inventory, verify package and per-mip hashes, reproduce outputs deterministically, and check exact output-file inventories. Reparse-point/path checks and bounded payload limits are enforced. The geometry pipeline invokes both batches, and the WPF workspace exposes a separate BC batch action with explicit endian selection and skipped-item reasons.

These remain surface intermediates. BC6H/BC7, arrays, cubemaps, volumes, packed mip-tail serialization, native XPR/XG container generation and target-game runtime compatibility are not supported by these AssetScene batches.

## Native XPR/XPR2 evidence boundary

The available public material is not sufficient to define a safe, generic Xbox 360 XPR/XG writer:

- The xboxdevwiki XPR page documents an XPR resource table and an XPR0 header, but its texture description uses NV097 registers and the NV2A GPU. It also marks parts of the resource-entry structure as incomplete. This is original-Xbox evidence, not a verified Xenos/Xbox 360 serialization specification.
- Community reports identify an XPR2 marker in some Xbox 360 game data, but also describe title-specific file counts, names, offsets, payload sizes and differing archive layouts. A four-byte magic marker is not a complete container specification.
- Xenia's TextureInfo model is useful for the runtime texture state (format, endian, dimension, pitch, mip range, tiled/packed-mip flags and base/mip memory ranges). It describes guest GPU memory interpretation, not the on-disk XPR/XG resource table or title-specific registration data.

Therefore, the project must not copy the NV2A XPR0 header, assume every XPR2 file has one universal layout, or serialize the Xenia TextureInfo structure as a file header. A native writer remains blocked on a legally obtained Xbox 360 reference asset from the target title, independently verified resource-table parsing, and evidence for the title's payload placement and alignment rules.

References:
- Original-Xbox XPR description (including its NV2A/NV097 context and incomplete structure notes): https://xboxdevwiki.net/XPR
- Xenia runtime texture metadata: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_info.h
- Xenia texture addressing and packed-mip research: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_address.h
- Community XPR2 marker observations (anecdotal, title-specific, not a normative format spec): https://forums.operationsports.com/forums/forum/hockey/ea-sports-nhl/ea-sports-nhl-legacy/850162-xbox-360-legacy-texture-modding/page9

## Recommended implementation sequence

1. Continue to keep all current TGA, DDS and AssetScene outputs explicitly labeled as intermediate tiled surfaces/packages.
2. Expand the strict schema-v1 descriptor model only when new format/dimension fields have verified evidence and fixtures.
3. Research native XPR/XG container headers, resource allocation, texture registration and title-specific metadata independently; do not assume a tiled payload plus a JSON manifest is a native resource.
4. Revisit packed mip tails only after the required base/mip allocation and serialization semantics are established from trusted reference layouts.
5. Validate any future native writer against legally obtained reference assets and, ultimately, the target Xbox 360 runtime/emulator.

## Public reference implementation

- Xenia texture metadata and mip placement: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_info.h
- Xenia texture metadata calculations and packed mip placement: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_info.cc
- Xenia format block geometry: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_info_formats.cc
- Xenia texture address calculations and storage-alignment notes: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_address.h
- Xenia texture-fetch/resource interpretation: https://github.com/xenia-project/xenia/blob/master/src/xenia/gpu/texture_cache.cc

Xenia is released under the BSD license. This project uses the files as references for research; this note does not copy source implementation code.


## Prepared-package BC block-texture batch workflow

The AssetScene BC1/BC2/BC3/BC5 encoder is now reachable through a dedicated prepared-package batch service. It scans validated AssetScene documents, converts supported linear 2D block-compressed textures, and writes .bc.xenos payloads with .layout.json sidecars. The report binds each result to the exact source scene and texture bytes and records per-mip dimensions, block pitch, byte ranges and SHA-256 values.

Verification reopens the source scenes, reconciles the supported/unsupported texture inventory, checks output and per-mip hashes, validates the resource-layout descriptor and exact directory inventory, then deterministically re-encodes each source texture and compares the complete output. Publication uses a staging directory so a failed or cancelled batch does not leave a partially published result.

The stage intentionally remains separate from the RGBA8 batch stage: BC block payloads retain their compressed source format and block geometry rather than being relabelled as RGBA pixels. Its output is still a verified tiled intermediate, not a native XPR/XG resource or evidence of game-runtime compatibility.


The unified prepared-package geometry pipeline now invokes both AssetScene texture stages when embedded textures are present. RGBA8/BGRA8 pixel surfaces and BC1/BC2/BC3/BC5 compressed block surfaces are emitted into separate output directories and verified by separate report verifiers. This avoids treating compressed blocks as pixel data. The WPF completion summary exposes the BC-stage counts, while the aggregate readiness audit independently reconciles its report. A current integration fixture checks that the RGBA8 input is not accidentally accepted by the BC stage.


The BC batch is also exposed as a standalone WPF action for packages that already contain AssetScene documents. The action asks for an explicit endian mode, supports cancellation, runs conversion and then runs the independent verifier before reporting success. This is a convenience workflow around the same service; it does not change the intermediate/native-resource boundary described above.


## Separate standalone XDS texture-resource reference

A separate MIT-licensed community project, CuteTenshii/xds, documents a standalone .xds texture-resource layout used by Forza Horizon. Its reader describes a 52-byte big-endian D3DBaseTexture header and a six-word texture fetch constant, and its README claims validation against 9,656 Forza Horizon .xds files.

This is useful additional evidence that a real Xbox 360 title can store texture state in a title-specific standalone resource header. It is not an XPR/XPR2 specification, does not establish LEGO Batman 3's resource layout, and does not prove that the current .bc.xenos or .rgba8.xenos payloads can be wrapped directly. No XDS code has been copied or integrated.

Reference: https://github.com/CuteTenshii/xds
