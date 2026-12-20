# A–H implementation roadmap and progress gates

This roadmap restores the original eight workstreams (A–H) so development can proceed in parallel where dependencies allow. Status describes implemented source and verified evidence separately. A green structural test is not a claim of a playable game port.

## Workstream status

| Part | Scope | Current implementation | Next concrete gate |
|---|---|---|---|
| A — 3D model conversion | Geometry parsing, indexed buffers, validation, repair, mesh intermediate | Strong engine-neutral OBJ → PSMB pipeline; batch conversion, strict read-back validation, repair/topology diagnostics, plus validated skeleton joints, inverse-bind matrices, per-vertex skin weights and local-space animation in a bounded JSON interchange with desktop validation | Add authorized source skeleton/animation decoding, coordinate/bind-pose conversion, retargeting, LOD/collision handling and target-engine skinning resources |
| B — Texture conversion | Image decoding, format inspection, texture conversion, mip and memory planning, target texture representation | PPM preview; bounded PNG/BMP/JPEG header inspection; DDS metadata plus conventional BC1–BC5 UNORM/SNORM top-mip decoders, selected-texture preview and DDS-to-PNG export for single 2D surfaces; prepared-package inventory, per-mip RGBA8 estimates and suggested downscale savings | Add BC6H/BC7 decoding and signed/unsigned format fixtures; validate DDS array/cubemap semantics, then implement a documented Xenos-specific layout only with a lawful format specification and test vectors |
| C — Materials and shaders | Material property mapping, shader feature inventory, target shader strategy | MTL → engine-neutral JSON preserves legacy/PBR properties and texture options; GLB material/image extraction bridges base color, emissive, normal, occlusion, roughness and metallic data; dependency analysis emits portable per-material plans; the Xbox 360 material pipeline writes Shader Model 3 HLSL source, sampler/constant bindings and unchanged texture bundles, with explicit alpha, AO and unsupported-map review guidance | Validate shader output against reference renders and compile with an authorized Xbox 360 XDK toolchain; add game-specific material/shader decoding only from authorized samples; native runtime integration remains separate |
| D — PS4 game analysis | Local game-folder inventory, title/profile identification, archive and asset inspection | TT Games profile references, bounded extension inventory, DAT/HDR metadata inspection, CC4 record-layout handling for 12/16-byte variants, payload-bound checks, and adjacent PS4 PKG/SFO CONTENT_ID comparison warnings | Validate the community-derived record fields against authorized samples from the exact game/build; only then consider safe index reconstruction/extraction |
| E — Xbox 360 adaptation | Hardware-oriented limits, memory/format planning, platform profile, runtime adaptation | Conservative configurable planning profile, structural compatibility report, largest-model triangle checks, per-texture mip breakdown and projected RGBA8 downscale savings; limitations explicitly stated | Use the new transparent mesh/texture memory estimator as an early planning gate; replace heuristics with verified title/runtime constraints and define resource conversion contracts for Xenos/runtime |
| F — Xbox 360 output | Package assembly, build orchestration, executable/runtime integration | Dependency-closed prepared asset packages, semantic OBJ→MTL→texture dependency graph, bounded reparse-safe SHA-256 manifest creation/verification, independently verified PSMB conversion report, mesh-quality/asset-budget/material translation reports, repair audit report and engine-neutral PSMB outputs | Build a separate homebrew/runtime packaging target; XEX generation requires legitimate SDK/toolchain and a defined runtime, not just assets |
| G — automated testing | Unit/regression tests, malformed-input tests, pipeline checks, target validation | Windows .NET 10 CI builds WPF app and runs custom regression harness; latest user-confirmed local suite: 710 passed, 0 failed (at the GLB matrix fix and GLB omitted-attribute disclosure checkpoint; later path-hardening change is pending deferred regression testing); includes skeletal hierarchy/weight/index checks, animation validation, interchange round-trip, unsupported-schema and malformed-JSON rejection | Expand golden-file tests for real authorized assets, fuzz malformed binary readers, then test emulator/hardware where lawful tooling is available |
| H — interface and workflow | WPF navigation, previews, conversion actions, progress, reports and usability | Existing asset browser, mesh/material/texture workspaces and package-preparation workflow; added a desktop skeletal interchange validation action with joint, weight and animation summaries | Run a local visual walkthrough with real authorized sample assets; improve per-stage progress/cancellation and surface detailed findings without modal-only workflows |

## Latest increment

- Added DdsTextureInspector, a bounded, read-only DDS metadata reader.
- Validates DDS magic/header sizes, dimensions and pixel-format structure before reporting metadata.
- Recognizes common legacy DXT1/DXT3/DXT5/ATI2 formats, 16/32-bit legacy RGB, and selected DXGI BC1–BC5/RGBA/BGRA formats.
- Estimates compressed block or linear payload size over the declared mip chain with checked arithmetic.
- Rejects oversized dimensions, excessive pixel counts, truncated DX10 headers and oversized files.
- Explicitly does not claim Xbox 360 Xenos tiling, swizzling, endian conversion, or native resource compatibility.
- Added regression fixtures for DXT1 mip-chain size, the non-native compatibility disclaimer, and truncated-header rejection.\n- Added an Xbox 360-oriented budget estimator for mesh buffers and uncompressed RGBA mip chains, with warnings for configured triangle, texture-dimension and memory thresholds. Its report explicitly excludes console overhead and is not a hardware certification.\n- Added a material shader-feature inventory that detects transparency, specular, emissive, normal mapping, PBR, displacement and reflection requirements, and reports missing textures/unsupported properties with fallback suggestions. It does not generate shader bytecode.\n- DDS DX10 inspection now accounts for declared array surfaces in payload estimates and rejects excessive mip-level declarations; array fixtures cover BC1 sizing.\n- Added bounded, read-only TT Games DAT/HDR metadata inspection for documented CC4/0TAD headers and legacy 16-byte file-table bounds. It handles separate HDR companions and embedded metadata pointers, rejects unreasonable counts/truncated tables, and does not extract or decompress payloads.\n- DAT candidate reports now include structural metadata assessment instead of relying only on the first 32 header bytes. Synthetic CC4 fixtures cover valid separate-HDR and embedded-DAT metadata plus oversized file-table rejection.\n- Research references: QuickBMS TT Games script (https://github.com/linterniGamer/Tt-Games-quickbms-scripts/blob/main/files/ttgames.bms); NTT DAT architecture notes and exporter (https://github.com/Divengerss/NTT-Dat-Exporter/blob/master/doc/DAT-ARCHITECTURE.md); compression format notes (https://github.com/Divengerss/NTT-Dat-Exporter/blob/master/doc/COMPRESSION-FORMATS.md). These are community reverse-engineering references, not a platform-specific specification for every PS4 build.


## Latest cross-workstream implementation increment — mesh, texture and material diagnostics

- A: prepared PSMB mesh-quality output now includes per-submesh referenced/unreferenced vertex counts and an estimated FIFO-16 vertex-cache miss ratio. It now also counts connected geometry islands using a bounded per-submesh disjoint-set pass, so disconnected pieces can be reviewed without allocating a full triangle adjacency graph. This is an ordering diagnostic, not an automatic index reorder or a hardware cache guarantee. Large index scans check cancellation periodically.
- B: PNG inspection now validates legal IHDR bit-depth/color-type combinations and supported compression/filter/interlace values. JPEG inspection validates frame precision, component count and segment length. The inspector remains header-only and does not validate image payload integrity or decode pixels.
- B/E: the texture budget report aggregates projected RGBA8 bytes at its suggested dimensions and potential byte savings. These values describe a hypothetical downscale; source textures are not modified.
- C: material planning now bounds lazy material enumeration, per-material texture references, total package bindings, names and paths before generating the report.
- C: MTL texture references now retain recognized `map_*` options such as scale/offset/turbulence, clamp/blend flags, image channel, bump multiplier, boost, texture resolution and projection type; unknown or malformed options are rejected into manual-review warnings rather than silently discarded.
- E/H: package texture inventory now uses bounded directory traversal, skips its generated preparation directory, and rejects reparse points instead of relying on recursive enumeration that could follow linked folders.
- H: the package preparation summary now displays estimated current and projected texture payload sizes and potential savings.
- G: added regression coverage for mesh vertex/cache metric invariants, aggregate texture savings, and malformed PNG/JPEG headers. The newest CI run is the source of truth for these latest additions.
- Limitations remain: no native Xenos resource allocation, Xbox 360 shader bytecode, PS4 payload decryption, XEX generation, or playable game runtime is produced by these services.

## GLB material workflow integration — 17 December 2026

- C: GLB material extraction now publishes a companion Wavefront MTL bridge and extracted image set, so the existing MTL parser, material analysis and shader-preparation pipeline can consume base-color, emissive, normal, occlusion, roughness and metallic approximations. A: GLB geometry import preserves matching stable primitive material labels, allowing generated PSMB submeshes to bind against that MTL library.
- Original glTF PBR, sampler, UV-transform and alpha semantics remain in the JSON manifest. MTL-compatible UV scale/offset options are forwarded into MTL map references; rotated transforms, alternate UV sets, sampler behavior and alpha policies remain explicit manual-review items.
- Regression tests are deferred to the final validation pass.

## Cross-cutting filesystem safety increment — 17 December 2026

- Extended reparse-point checks to GLB asset-package staging, OBJ mesh export, prepared-package manifest output, tiled DDS mip-package staging, and compatibility report export.
- Output directories are checked before creation and again afterward where the service creates them; newly created staging directories are checked before use.
- Texture conversion already had equivalent pre/post output-path checks.
- This is defense-in-depth against symbolic-link/reparse-point traversal, not a guarantee against every filesystem race.
- Regression tests remain deferred to the final validation pass.

## Verification policy

1. Each new parser must have valid, truncated, inconsistent, oversized and unknown-format fixtures.
2. Do not identify a game from file extensions alone.
3. Do not infer console compatibility from generic DDS, OBJ, PSMB or MTL support.
4. Keep source files read-only; write conversions to a separate output location.
5. Record the exact game/platform/build and sample provenance for every real format fixture.
6. A part is not marked complete until its stated acceptance tests pass. A source feature without target validation remains partial or unverified.

## Current project boundary

The project is a Windows WPF asset-analysis and preparation tool. No PS4 executable decryption, DRM bypass, proprietary executable conversion, Xbox 360-native game engine, or XEX generation is claimed. A playable port ultimately requires an appropriate runtime/gameplay implementation and authorized platform toolchain, not only converted models and textures.


## Latest A–D integration increment

- The main texture inspection toolbar action now accepts either PPM or DDS. PPM retains its pixel preview; DDS displays dimensions, format, mip count, DX10 array size, estimated payload, warnings and the explicit non-Xenos compatibility limitation.
- DDS unknown payload sizes are displayed as unknown rather than a negative byte count.
- Corrected CC4 physical file-table sizing to follow the documented TYPE_BOH variants: 16-byte records for types <= -13 and -12/-11, 12-byte records for -10, and 16-byte records for newer layouts. Synthetic fixtures cover the documented variants.
- Embedded DAT metadata parsing is now constrained to the declared metadata region; a fixture verifies the inspector cannot consume trailing archive bytes as table data.
- The parser remains metadata-only. It does not read archive payloads, decompress them, reconstruct names, or establish that a given PS4 title uses this exact layout.


### CC4 record-level inspection (latest increment)

- The read-only inspector now walks each bounded CC4 physical file record using the TYPE_BOH-specific record stride (12 or 16 bytes).
- It interprets the community-documented version/type-dependent offset, size and packed fields, counts records that appear compressed, and checks each stored payload range against the companion DAT file length.
- Out-of-range payload references are surfaced as warnings. No payload bytes are read, extracted, decrypted or decompressed.
- Synthetic regression fixtures cover a packed record with an out-of-range payload.
- Research correction from the public QuickBMS field sequence: -12/-11 records are 16 bytes (64-bit offset + compressed size + packed-size field), not 20 bytes. The inspector and synthetic fixtures now follow that sequence. This remains community-derived; validate against authorized samples from the exact target title/build before treating it as universal.


- Research correction: the current QuickBMS script does not use a single fixed physical record width. The inspector and synthetic fixtures now distinguish the compact -10 layout and the wider -12/-11 layout rather than assuming all records are 16 bytes. This is a community-derived parser profile and remains subject to per-build validation.


## Latest package material-analysis integration

- Prepared-package creation now discovers up to 256 MTL libraries outside its own generated preparation directory.
- Each MTL is converted to an engine-neutral JSON manifest under `Xbox360-Preparation/Materials`.
- Parsed material descriptions are passed into `MaterialShaderFeatureAnalyzer`; the resulting `shader-feature-analysis.json` is written into the prepared package.
- Material conversion warnings and shader-analysis unknowns are included in the package's detailed warning log, with material warning aggregation bounded to 10,000 entries.
- The material analysis report is covered by the package SHA-256 manifest and verification.
- This remains material feature inventory and preparation only; no Xbox 360 shader bytecode is generated.


## Research-led LEGO Batman 3 source/target profile gate

- Public TTModding engine documentation lists LEGO Batman 3 in the Cinema DX9 sub-variant for Xbox 360 and the Cinema DX11 sub-variant for PS4: https://ttmodding.com/engine.html.
- Added a profile comparison API to the TT Games analyzer. It reports same-game/different-engine-family status, emits an explicit warning, and rejects unknown profile IDs.
- The inventory summary now includes the research profile catalog and the known LEGO Batman 3 PS4 → Xbox 360 variant assessment.
- This is a planning/diagnostic gate only. It does not identify a game from filenames, prove a DAT/HDR layout, or convert DX11 assets into DX9/Xbox 360 assets.
- Windows .NET 10 CI passed at `aee1eac3`: WPF Release build succeeded and 208 regression checks passed, 0 failed (run https://github.com/00abdohesham00/application/actions/runs/48623626072).


## CC4 -11/-12 record-layout correction

- Cross-checked the inspector against the public TT Games QuickBMS script's field reads: for TYPE_BOH <= -11, the record is a 64-bit offset, 32-bit compressed size, and 32-bit size/packed flag (16 bytes total).
- The previous 20-byte assumption and byte-packed/low-offset interpretation for -11/-12 were incorrect. The inspector now uses the full 64-bit byte offset and the high bit of the size field, with 16-byte iteration.
- Added multi-record fixtures for both -11 and -12. The -10 12-byte and <= -13 16-byte paths remain separate.
- This correction follows community script behavior, not a platform vendor specification; exact game-build validation is still required.
- Reference: https://github.com/linterniGamer/Tt-Games-quickbms-scripts/blob/main/files/ttgames.bms (new-format physical record loop).


## Part A — non-manifold topology checks

- Extended OBJ mesh quality analysis to count edges shared by more than two polygon faces separately from inconsistent winding edges.
- Added per-asset and aggregate compatibility-report fields plus a warning that calls out ambiguous downstream topology.
- Added synthetic regression coverage using three faces sharing one edge.
- This is a structural mesh-quality check only; it does not prove Xbox 360 mesh acceptance or automatically repair intentional intersections.
- Windows .NET 10 CI passed at `aee1eac3`: WPF Release build succeeded; 208 regression checks passed, 0 failed (run https://github.com/00abdohesham00/application/actions/runs/48623626072).


## External tool research boundaries

- The public NTT-Dat-Exporter documents CC4/legacy DAT support and DFLT, ZLIB, LZMA, LZ2K and ZIPX decoding, but its README states that extraction was tested with LEGO City Undercover DX11 and remains work in progress. It is a useful cross-check, not proof of LEGO Batman 3 PS4 support: https://github.com/Divengerss/NTT-Dat-Exporter.
- TTGames Workshop lists PC LEGO Batman 3 character/model and cutscene tooling, but those PC workflows are not evidence that PS4 DX11 assets can be imported or converted directly: https://github.com/Loomirr/TTGames-Workshop.
- The public QuickBMS script remains the current reference for CC4 field-order/record-size hypotheses. Our inspector remains read-only and synthetic fixtures must not be mistaken for real-title validation.


## Part B — legacy DDS cube-map accounting

- The DDS inspector now recognizes legacy cube-map flags in caps2, counts the declared face bits, and multiplies the full mip-chain estimate by the actual face count.
- Complete six-face and partial one-face synthetic fixtures validate the estimates; partial cube maps receive a warning.
- Windows .NET 10 CI passed at `0f8410ec`: WPF Release build succeeded; 210 regression checks passed, 0 failed (run https://github.com/00abdohesham00/application/actions/runs/48624141163).
- This remains metadata/payload estimation only; no texture decode, Xbox 360 Xenos swizzle or endian conversion is implemented.


## A–D progress increment — verified 10 December 2026

- **A:** added non-manifold topology counts separately from inconsistent edge winding; integrated per-asset and aggregate reporting and actionable compatibility warnings. Added source/target engine-variant assessment for the known Batman 3 PS4 DX11 → Xbox 360 DX9 mismatch.
- **B:** expanded DDS cube-map accounting for legacy face flags and DX10 cube-map arrays; added explicit regression coverage for incomplete compressed payloads.
- **C:** expanded MTL feature inventory and hardened texture-map argument parsing for common numeric options, quoted paths, spaces, and # characters inside quoted filenames.
- **D:** corrected CC4 -12/-11 record stride and offset parsing to the researched 16-byte form with a full 64-bit offset; retained distinct -10 and <= -13 layouts and bounded record-range validation.
- Verification: Windows .NET 10 WPF Release build passed; 212 regression checks passed, 0 failed at run 48625400890.

## Remaining A–D gates

- A: validate exported intermediate meshes against authorized real source assets and define the target skeleton/skin/animation/LOD/collision contracts.
- B: validate additional DDS formats and build a separately specified Xenos texture-layout stage only when reliable format evidence and test vectors exist.
- C: resolve material texture dependencies from real converted game assets and compare material approximations against reference renders; target shader bytecode remains unimplemented.
- D: validate community-derived archive fields against authorized samples from the exact Batman 3 PS4 build before implementing any further archive interpretation. No decryption or unsupported extraction is planned.


## A–D progress increment — verified 10 December 2026

- **A:** made OBJ triangulation projection and face-normal generation more numerically robust for very large finite coordinates by scaling edge vectors and projected coordinates before area/cross-product calculations. Added a large-coordinate regression fixture.
- **D:** added maximum-width unsigned 64-bit CC4 payload-offset coverage to ensure out-of-range offsets are diagnosed safely.
- Verification: Windows .NET 10 WPF Release build passed; **214 regression checks passed, 0 failed** at run 48627137083.

## Remaining A–D gates

- A: validate intermediate meshes against authorized real source assets and define target skeleton/skin/animation/LOD/collision contracts.
- B: validate additional DDS variants and develop a separately specified Xenos texture-layout stage with trustworthy format evidence and test vectors.
- C: validate dependency resolution and material approximations against real assets/reference renders; target shader bytecode is still not implemented.
- D: validate CC4 field semantics against authorized samples from the exact Batman 3 PS4 build before adding further format-specific interpretation.


## A–D implementation progress — 10 December 2026

- **A:** replaced float-only mesh-quality coordinate parsing and fixed absolute-area degeneracy cutoff with double-precision, scale-independent triangle checks. Added tiny and huge finite triangle fixtures.
- **B:** extended DDS payload estimation for legacy and DX10 3D textures, including depth reduction across mip levels. DX10 volume array-size rules and depth-aware maximum mip-chain validation are covered.
- **D:** regression coverage includes maximum-width unsigned 64-bit CC4 payload offsets.
- **Verified:** Windows .NET 10 WPF Release build and 218 regression checks passed (run 48628653746).


## Latest A–D hardening — verified 10 December 2026

- **A:** Mesh quality analysis now retains double-precision OBJ positions, uses scale-independent triangle degeneracy checks, and avoids infinite spatial buckets for extreme finite coordinates.
- **B:** DDS metadata inspection now recognizes legacy DXT2/DXT4 and ATI1/BC4 plus DXGI BC6H/BC7; it estimates array, cube and 3D-volume mip payloads with depth halving and rejects volumes above the 64-million-voxel safety limit. This remains metadata/payload-size inspection, not Xenos texture conversion.
- **D:** Large embedded DAT files are inspected by reading only the small pointer prefix and bounded declared metadata region (maximum 64 MiB), not the full archive. Original archive offsets are retained in reports.
- Windows .NET 10 CI: WPF Release build passed; **224 regression checks passed, 0 failed** at commit `dd42c994` ([run 48630679031](https://github.com/00abdohesham00/application/actions/runs/48630679031)).
- Next gates: validate parser assumptions against authorized Batman 3 PS4 samples; expand A to skinning/skeleton/animation/LOD/collision; decode additional texture formats and define a separately validated Xenos layout; then establish target-runtime and native-output contracts.


### DDS format coverage follow-up — verified

- Added regression cases for legacy ATI1/BC4, premultiplied-alpha DXT2/DXT4 and DXGI BC6H alongside BC7 2D/3D cases.
- Windows .NET 10 CI: WPF Release build passed; **228 regression checks passed, 0 failed** at `84a09886` ([run 48631430649](https://github.com/00abdohesham00/application/actions/runs/48631430649)).


## A–D progress snapshot — 10 December 2026

| Part | Estimated implementation | Latest verified increment |
|---|---:|---|
| A — 3D model conversion | 63% | OBJ homogeneous coordinate normalization; double-precision and scale-independent mesh quality checks. |
| B — Texture conversion | 50% | DDS BC4/BC6H/BC7 and legacy DXT recognition; array/cube/volume mip sizing and volume safety limits. |
| C — Materials and shaders | 57% | MTL `-halo` and `-turb` map-option handling; incomplete turbulence vectors rejected. |
| D — PS4 game analysis | 56% | CMP2 detection, 64 MiB embedded metadata cap, large-DAT bounded reads and high-bit metadata-offset regression. |

These are implementation estimates, not measured percentages of a playable port. Exact PS4 title/build format compatibility remains unverified.

### Latest CI evidence

- Windows .NET 10 WPF Release build passed; **234 regression checks passed, 0 failed** at code commit `5b46c98f` ([run 48634627635](https://github.com/00abdohesham00/application/actions/runs/48634627635)).
- The research note [RESEARCH-NOTES-A-D.md](RESEARCH-NOTES-A-D.md) records the public QuickBMS CC4 record variants, Xenos texture layout/endian references, and the limits of PC-only TT Games tooling evidence.
- Next A–D gates: validate DAT/HDR layouts with authorized Batman 3 PS4 samples; expand model attribute/skeleton/skin/animation support; implement separately tested texture decoding/layout stages; expand MTL-to-target material policy and visual comparisons.


## Latest A–D continuation — 10 December 2026

- **A — Mesh analysis:** added bounded OBJ input handling: 512 MiB file cap, 8 MiB line cap, 4,000,000-line cap, 2,000,000-vertex/face caps, 100,000 corners per face and 1,000,000 aggregate face corners before topology allocation. Homogeneous OBJ vertex weights are normalized when the declaration is unambiguous.
- **C — Materials:** numeric MTL vectors/scalars now reject malformed or non-finite values instead of silently substituting defaults. The converter preserves the view-dependent `d -halo` factor separately, and shader analysis counts it as a transparency feature. Texture-map switches are validated against known MTL options; `-t` is the turbulence option, while `-halo` belongs to the dissolve statement, not a texture-map switch.
- **D — Game evidence:** TT Games DAT candidates now include the first 32 header bytes and a SHA-256 fingerprint of up to the first 64 KiB. This is a prefix fingerprint, not a full-file hash or proof of game identity. No DAT payload extraction/decompression was added.
- **B — Research:** Xenos resource layout notes now distinguish format, endian mode, pitch, tiling, depth/array and packed-mip state. Current DDS work remains metadata inspection only; Xenos untile/endian/mip-tail/native output is not implemented.
- **Verification:** Windows .NET 10 WPF Release build passed and **241 regression checks passed, 0 failed** at code commit `e1c1b25b` ([CI run 48639109628](https://github.com/00abdohesham00/application/actions/runs/48639109628)). The branch-head documentation-only run is separate.
- **Boundaries:** exact Batman 3 PS4 asset-format compatibility, native Xbox resources, Xbox shader bytecode, XEX packaging and a bootable port remain unverified/not implemented. `main` remains untouched.

## PS4 PKG metadata and entry-table triage — 10 December 2026

- **D:** added a bounded, read-only PS4 PKG header inspector using the documented 0x5A0-byte header minimum and big-endian public fields.
- The game-folder analyzer inventories `.pkg` files and reports content ID, package type, entry count, body/PFS ranges and declared package size.
- The inspector walks the 0x20-byte entry table without loading payloads, previews up to 128 known metadata entries, counts encrypted entries, and flags entry ranges that extend beyond the package.
- Added synthetic regression fixtures for minimum-size headers, known metadata IDs, encrypted flags, malformed signatures, truncated headers, out-of-bounds PFS metadata and out-of-bounds entry payloads.
- **Boundary:** this does not decrypt retail PKGs, read encrypted PFS contents, reconstruct the game filesystem, or bypass platform licensing. It is package metadata triage only.
- Public format references: [PS4 Developer Wiki — PKG files](https://www.psdevwiki.com/ps4/PKG_files), [LibOrbisPkg PS4PKG.bt](https://github.com/maxton/LibOrbisPkg/blob/master/PS4PKG.bt), and [shadPS4 PKG file-table documentation](https://github.com/shadps4-emu/shadPS4/wiki/PKG-Information).
- **Verification:** the initial PKG-header and scanner integration commits passed Windows .NET 10 CI. The newer 0x5A0 minimum-header and entry-table parsing/validation increments are awaiting their own CI runs; do not count them as verified until those runs finish.

## PS4 PKG header consistency follow-up — 10 December 2026

- **D:** exposed the 16-bit special-content entry count and secondary 16-bit entry-count mirror alongside the primary 32-bit entry count.
- The inspector now warns when the secondary count disagrees with the primary count (or the primary count cannot be represented by the documented 16-bit mirror). The game-analysis summary displays all three values.
- Synthetic fixtures cover a consistent header and a deliberately mismatched secondary count. This is metadata consistency checking only; it does not inspect or unlock PFS payloads.
- Public structure references: [PS4 Developer Wiki — PKG files](https://www.psdevwiki.com/ps4/PKG_files) and [LibOrbisPkg PS4PKG.bt](https://github.com/maxton/LibOrbisPkg/blob/master/PS4PKG.bt).
- CI verification for this increment is pending; do not count it as verified until the Windows workflow passes.


## PS4 PKG content-range and entry-catalog follow-up — 10 December 2026

- **D:** extended the read-only PKG report with the public content offset/size fields and bounds validation, independently of the package body and PFS image ranges.
- The analysis summary now displays body and content ranges. Synthetic fixtures cover a valid content range and a deliberately out-of-bounds content range.
- Expanded known entry-ID labels for self/image metadata, app PlayGo files and the trophy entry; a synthetic app PlayGo entry verifies the mapping.
- **Verification:** this follow-up is queued for Windows .NET 10 CI. Do not mark the increment verified until its build and regression run pass.
- References: [PS4 Developer Wiki — PKG files](https://www.psdevwiki.com/ps4/PKG_files), [LibOrbisPkg PS4PKG.bt](https://github.com/maxton/LibOrbisPkg/blob/master/PS4PKG.bt), and [shadPS4 PKG information](https://github.com/shadps4-emu/shadPS4/wiki/PKG-Information).


## Part B — first CPU BC1 decode path — 10 December 2026

- Added a bounded conventional DDS BC1/DXT1 top-mip decoder that expands 4×4 RGB565 blocks into an RGBA byte buffer, including the BC1 three-color/transparent mode and clipped edge blocks.
- The decoder accepts a single 2D surface, validates the DDS metadata through the inspector, checks source and decoded-pixel limits, and refuses arrays/cube maps/3D resources until their subresource handling is implemented.
- Synthetic tests cover opaque RGB565 color expansion, BC1 transparent mode, partial 4×4 edge blocks and explicit cube-map rejection.
- Format cross-check: [Microsoft Direct3D block compression documentation](https://learn.microsoft.com/en-us/windows/win32/direct3d10/d3d10-graphics-programming-guide-resources-block-compression) describes BC1's 4×4/8-byte blocks, RGB565 endpoints, interpolation and one-bit alpha mode.
- **Important limitation:** this decodes conventional linear BC1 DDS blocks only. It does not decode BC2/BC3/BC4/BC5/BC6H/BC7, does not produce a PNG or integrate with the texture UI yet, and does not implement Xbox 360 Xenos tiling, swizzle, endian conversion, packed mips or native resource creation.
- Windows .NET 10 CI is pending for this increment.


## DDS selection and BC1 preview UI integration — 10 December 2026

- Fixed the texture inspection handler so `.dds` selections are accepted instead of being rejected by the earlier PPM-only guard.
- Selecting a supported single-surface BC1/DXT1 DDS now decodes the top mip in the background and displays it in the existing texture preview panel. RGBA decoder output is converted to WPF BGRA32 byte order for display.
- Other DDS formats continue to show metadata with an explicit preview-unavailable note. PPM inspection remains available.
- Added a project-root containment check before inspecting the selected file; source files remain read-only.
- Windows .NET 10 build and regression verification for the UI integration is pending (run 526).


## Part B — BC2/BC3 CPU decode support — 10 December 2026

- Added a bounded decoder for conventional linear BC2/DXT3 and BC3/DXT5 top-mip surfaces, including legacy DXT2/DXT4 premultiplied-alpha variants as stored.
- BC2 expands its explicit 4-bit alpha channel; BC3 expands its interpolated alpha endpoints and 3-bit indices. Both decode the RGB565 color block and clip partial 4×4 edge blocks.
- The selected-texture preview now uses the BC1 decoder for BC1 and the new BC2/BC3 decoder for BC2/BC3 single 2D surfaces.
- Synthetic regression fixtures cover BC2 alpha/color decoding, BC3 interpolated alpha/color decoding and rejection of unsupported cube-map subresources.
- **Verified baseline:** Windows .NET 10 WPF build succeeded and **263 regression checks passed, 0 failed** at commit `e9d1e28d` (Actions run [48643727854](https://github.com/00abdohesham00/application/actions/runs/48643727854)). This run includes BC2/BC3 decoding and cube-map rejection tests; subsequent alpha-index fixture additions and final UI tooltip/docs commits are awaiting their own CI run.
- **Limitations:** these are conventional DDS decoders only. Premultiplied-alpha DXT2/DXT4 data is not unpremultiplied. No Xenos tiling, endian conversion, packed mip, cube-face/array handling, GPU-native texture construction or PS4-native texture extraction is implemented.
- Windows CI for the decoder and UI follow-up is running; see the linked Actions workflows before treating the latest BC2/BC3 increment as verified.


## DDS-to-PNG batch conversion — 10 December 2026

- Extended `TextureConversionService` to accept supported single-surface BC1, BC2 and BC3 DDS files as inputs and decode their top mip into WPF BGRA32 bitmaps before encoding the requested output format.
- The existing batch workflow now includes `.dds` in its file picker; PNG output is decoded again and dimension-checked using the existing read-back validation.
- Added regression fixtures that build synthetic DXT1, DXT3 and DXT5 files, convert each to PNG and assert successful output/read-back dimensions.
- DDS arrays, cube maps, volume textures, BC4/BC5/BC6H/BC7 and Xenos-native tiling/endian layouts remain unsupported by this export path. Only the top mip is exported.
- Initial CI run 542 caught a C# local-variable name collision in the new DDS branch. Renamed the DDS-specific dimensions; corrected Windows .NET 10 CI run 545 passed with **268 regression checks, 0 failures**, WPF build succeeded with **0 warnings and 0 errors** at commit `f66488d5` (run [48644606842](https://github.com/00abdohesham00/application/actions/runs/48644606842)).


## Xenos texture layout research gate — 10 December 2026

- Added `RESEARCH-XBOX360-TEXTURE-LAYOUT.md` to separate conventional BC decoding from Xbox 360 Xenos resource normalization.
- Research cross-checks Xenia's GPU definitions, a narrowly scoped LIJ1 Xbox 360 prototype profile from TTGames-Workshop, and a separate codec/unswizzle library.
- The LIJ1 NU20 findings are explicitly title/profile-specific and must not be treated as the format for LEGO Batman 3, LEGO DC Super-Villains, or PS4 assets without corroborating samples.
- Next technical gate for B is a known-good, legitimately accessible Xenos texture resource with its actual descriptor/pitch/endian/mip metadata. No Xenos tile/endian implementation is being guessed from a generic DDS file.


## BC4/BC5 texture decoding — 10 December 2026

- Added a separate conventional linear DDS BC4/BC5 decoder. BC4 is visualized as grayscale; BC5 exposes the stored red/green channels in an RGBA preview (blue=255, alpha=255), suitable for inspecting common two-channel normal-map data without claiming a reconstructed tangent-space normal.
- Inspector format labels now distinguish BC4_UNORM, BC5_UNORM, BC4_SNORM and BC5_SNORM where DXGI provides signedness. The decoder currently accepts only unsigned UNORM variants and rejects SNORM explicitly rather than silently mis-decoding signed samples.
- Wired BC4/BC5 UNORM into the selected-texture preview and DDS-to-PNG batch converter.
- Added synthetic ATI1/ATI2 and DXGI BC4_SNORM/BC5_SNORM fixtures for direct channel decode and PNG round-trip validation; updated the legacy BC4 inspector expectation.
- Still unsupported: BC6H/BC7 decode, Xenos tiling/endian/mip layout, arrays/cubemaps/volumes, and normal-vector reconstruction.
- Windows CI is pending for this increment.


## BC4/BC5 signed-format follow-up — 10 December 2026

- Extended the BC4/BC5 decoder from UNORM to DXGI SNORM formats. Signed endpoints are interpreted as signed 8-bit values, the reserved -128 endpoint is clamped to -127, interpolation follows the BC signed-channel palette rules, and output samples are mapped to 8-bit display values.
- BC4 preview remains grayscale. BC5 preview preserves its two channels as red/green, blue=255; it does not yet reconstruct tangent-space Z or transform normal vectors.
- Added DXGI BC4_SNORM/BC5_SNORM synthetic decode and PNG conversion tests in addition to ATI1/ATI2 UNORM tests.
- First signed-format CI attempt caught an ambiguous Math.Max overload; explicit integer casts were added. Corrected Windows .NET 10 CI run 572 passed: WPF Release build succeeded with **0 warnings and 0 errors**, and **276 regression checks passed, 0 failed**, at commit `79c736a2` (run [48646046413](https://github.com/00abdohesham00/application/actions/runs/48646046413)).

## Legacy signed BC4S/BC5S compatibility — 10 December 2026

- Extended the DDS legacy FourCC inspector to recognize `BC4S` and `BC5S` as signed-normalized BC4/BC5 rather than unknown formats.
- The existing BC4/BC5 decoder and PNG conversion workflow now automatically handle these legacy signed identifiers using the same signed endpoint interpolation and normalized display path as DXGI BC4_SNORM/BC5_SNORM.
- Added synthetic fixtures for both legacy identifiers covering inspector classification, decoded channel values and PNG export/read-back dimensions.
- This is a format-recognition and linear top-mip decode improvement only; it does not add Xenos tiling, endian conversion, mip/subresource support or normal-vector reconstruction.
- Windows CI verification is pending for this increment.

## PARAM.SFO metadata inspection and workflow integration — 10 December 2026

- Added a bounded, read-only standalone PARAM.SFO parser for the 20-byte header, entry index, key table and value table.
- Reads string, 32-bit integer and binary entries; preserves unknown formats as hex with warnings.
- Enforces file-size, entry-count, key-size, value-size and range limits; rejects malformed table offsets, truncated values and reparse-point inputs.
- Integrated discovered standalone `.sfo` files into TT Games game-folder analysis, capped at 256 files, and includes common title/build identity keys in the generated analysis summary.
- Added synthetic tests for typed metadata, title/title ID lookup, malformed value offsets and game-analyzer integration.
- This only reads SFO files already independently available. It does not extract SFO data from encrypted retail PKG/PFS content or bypass platform protections.

## BC6H/BC7 decoder boundary verification — 10 December 2026

- Added explicit regression checks that BC6H and BC7 remain recognized by DDS metadata inspection but are rejected by the BC4/BC5 decoder with a clear unsupported-format result.
- Metadata recognition and payload-size estimation are not texture decoding or Xbox 360 conversion.

- **B — Texture storage planning:** added format-aware per-mip linear payload estimates for RGBA8 and BC1–BC5. BC block rounding is applied independently at each mip; impossible mip counts are rejected. This deliberately does not claim Xenos tiling, pitch alignment, endian conversion, packed-mip placement or native resource creation.


## Main-window texture storage estimate integration — 10 December 2026

- Added an **Estimate Texture Storage** action to the main toolbar for a selected DDS or PPM asset.
- The workflow validates that DDS inputs are single-surface 2D resources, maps recognized BC1–BC5 formats, and reports per-mip and total linear payload sizes.
- PPM estimates use RGB8 (three bytes per pixel), avoiding an inflated RGBA assumption.
- Unsupported DDS formats and arrays/cube maps/3D resources are rejected with explicit messages; the report repeats the Xenos-layout limitations.
- Added regression coverage for RGB8 payload accounting. Windows .NET 10 CI passed at commit `f2a293d9`: WPF Release build succeeded and **295 regression checks passed, 0 failed** (run [48651321356](https://github.com/00abdohesham00/application/actions/runs/48651321356)).


## PS4 PKG entry-table overlap hardening — 10 December 2026

- Tightened the bounded PKG header inspector so a non-empty entry table must begin after the fixed 0x5A0-byte header.
- A table offset inside the header is now reported as an overlap warning and is never parsed as entry records; zero-entry minimal headers remain valid.
- Added a synthetic malformed-PKG regression fixture. This is structural validation only and does not read or unlock encrypted PFS content. Windows .NET 10 CI passed at commit `b86d84b4`: WPF Release build succeeded and **301 regression checks passed, 0 failed** (run [48653781899](https://github.com/00abdohesham00/application/actions/runs/48653781899)).


## Mesh connected-component diagnostics — 10 December 2026

- Mesh topology analysis now computes connected triangle components using a disjoint-set structure; disconnected parts are reported as a warning rather than automatically merged or removed.
- The topology report UI, TXT report, and CSV export now include the component count.
- Added a synthetic two-island OBJ regression fixture. This is diagnostic information only; separate islands may be intentional in multi-part characters and props. Windows .NET 10 CI passed at commit `5383894c`: WPF Release build succeeded and **297 regression checks passed, 0 failed** (run [48652555807](https://github.com/00abdohesham00/application/actions/runs/48652555807)).


## PKG entry payload overlap validation — 10 December 2026

- The read-only PKG inspector now checks each declared entry payload against the fixed 0x5A0-byte header and the declared entry-table interval, in addition to package-file bounds.
- Non-empty payloads that overlap either metadata region are counted as invalid entry ranges and reported; payload bytes are still not extracted or decrypted.
- Added synthetic header-overlap and entry-table-overlap fixtures. Windows .NET 10 CI passed at commit `7c04716d`: WPF Release build succeeded and **322 regression checks passed, 0 failed** (run [48660015670](https://github.com/00abdohesham00/application/actions/runs/48660015670)).


## Alpha-map-only material transparency accounting — 10 December 2026

- Material shader feature analysis now counts a material with a `map_d` alpha/dissolve texture as a transparency user even when scalar opacity is 1.0.
- Added a synthetic cutout-material regression fixture so summary counts match the alpha-test feature inventory. Windows .NET 10 CI passed at commit `2bfd1854`: WPF Release build succeeded and **304 regression checks passed, 0 failed** (run [48654522985](https://github.com/00abdohesham00/application/actions/runs/48654522985)).


## PBR-map-only material summary accounting — 10 December 2026

- Material shader analysis now counts materials using `map_Pr`, `map_Pm`, `map_ORM` or `map_RMA` as PBR users even when no scalar Pr/Pm value is present.
- Added a synthetic ORM-only material fixture. This improves feature inventory counts only; it does not implement a PBR-to-legacy shader conversion. Windows .NET 10 CI passed at commit `2bfd1854`: WPF Release build succeeded and **304 regression checks passed, 0 failed** (run [48654522985](https://github.com/00abdohesham00/application/actions/runs/48654522985)).


## Texture-only material feature detection — 10 December 2026

- Corrected material summaries so `map_d` alpha maps and `map_Pr`/`map_Pm`/`map_ORM`/`map_RMA` PBR maps are counted even without scalar material properties.
- Corrected the diffuse feature inventory to recognize `map_Kd` when no explicit `Kd` color is present.
- Added alpha-only, ORM-only and diffuse-only material fixtures. These are feature-inventory corrections, not shader compilation or rendering support. Windows .NET 10 CI passed at commit `2bfd1854`: WPF Release build succeeded and **304 regression checks passed, 0 failed** (run [48654522985](https://github.com/00abdohesham00/application/actions/runs/48654522985)).


## Isolated coincident-vertex diagnostic correction — 10 December 2026

- Removed coordinate-based unioning from the topology analyzer's used-vertex accounting.
- Vertices are now considered used only when their original OBJ position indices participate in accepted triangles; a separate, unreferenced vertex at identical coordinates remains isolated.
- Added a regression fixture with one unused coincident vertex. Windows .NET 10 CI passed at commit `48f1b33e`: WPF Release build succeeded and **305 regression checks passed, 0 failed** (run [48654773606](https://github.com/00abdohesham00/application/actions/runs/48654773606)).


## OBJ topology scan line-length safety — 10 December 2026

- Both source scans in mesh topology analysis now skip lines exceeding the same 8 MiB line limit used by the production OBJ loader.
- Added a synthetic oversized-line OBJ fixture to ensure valid geometry on other lines is still analyzed without tokenizing the oversized record. Windows .NET 10 CI passed at commit `8707faeb`: WPF Release build succeeded and **306 regression checks passed, 0 failed** (run [48655096097](https://github.com/00abdohesham00/application/actions/runs/48655096097)).


## PARAM.SFO strict text decoding — 10 December 2026

- The bounded SFO parser now uses strict UTF-8 decoding for both keys and string values; malformed byte sequences are rejected with an explicit invalid-data error instead of silently becoming replacement characters.
- Added synthetic invalid-UTF-8 string and key fixtures. Integer and binary SFO formats are unchanged. Windows .NET 10 CI passed at commit `da1fb74e`: WPF Release build succeeded and **309 regression checks passed, 0 failed** (run [48655682969](https://github.com/00abdohesham00/application/actions/runs/48655682969)).


## PARAM.SFO duplicate-key regression coverage — 10 December 2026

- Added a synthetic duplicate-key SFO fixture to lock in the parser's existing behavior: it warns when a key repeats and `GetValue` deterministically returns the first occurrence.
- This is regression coverage only; it does not change SFO parsing behavior. Windows .NET 10 CI passed at commit `319ba966`: WPF Release build succeeded and **308 regression checks passed, 0 failed** (run [48655465996](https://github.com/00abdohesham00/application/actions/runs/48655465996)).


## PARAM.SFO key and duplicate handling coverage — 10 December 2026

- Expanded strict UTF-8 regression coverage to malformed SFO keys as well as string values.
- Added a duplicate-key fixture confirming the parser emits a warning and returns the first value deterministically.
- These checks harden metadata inspection only; no encrypted package data is accessed. Windows .NET 10 CI passed at commit `da1fb74e`: WPF Release build succeeded and **309 regression checks passed, 0 failed** (run [48655682969](https://github.com/00abdohesham00/application/actions/runs/48655682969)).


## Homogeneous OBJ vertex support — 10 December 2026

- The OBJ loader now handles the Wavefront `v x y z w` form by dividing xyz by a finite non-zero homogeneous weight before mesh generation.
- Extended vertex-color records with additional components retain their xyz coordinates rather than being misinterpreted as homogeneous coordinates.
- Added a mixed homogeneous/vertex-color regression fixture. Windows .NET 10 CI passed at commit `662535ef`: WPF Release build succeeded and **310 regression checks passed, 0 failed** (run [48656269213](https://github.com/00abdohesham00/application/actions/runs/48656269213)).


## Homogeneous OBJ repair consistency — 10 December 2026

- Mesh repair now uses the same Cartesian interpretation of `v x y z w` records as the importer when computing bounds, clustering and face geometry.
- The repaired OBJ preserves its original weighted source vertex records; the importer resolves those weights on read-back.
- Added a repair/read-back regression fixture for a weighted mesh. Windows .NET 10 CI passed at commit `68bd952d`: WPF Release build succeeded and **311 regression checks passed, 0 failed** (run [48656582963](https://github.com/00abdohesham00/application/actions/runs/48656582963)).


## Homogeneous OBJ topology consistency — 10 December 2026

- Topology source scans now normalize finite non-zero homogeneous weights exactly like the OBJ loader and mesh-repair analysis.
- Face-index accounting also excludes malformed homogeneous declarations consistently, and zero-length edge checks compare Cartesian positions.
- Added a weighted-versus-Cartesian coincident-edge regression fixture. Windows .NET 10 CI passed at commit `6bc78b6a`: WPF Release build succeeded and **312 regression checks passed, 0 failed** (run [48656859845](https://github.com/00abdohesham00/application/actions/runs/48656859845)).


## Homogeneous OBJ quality-analysis regression — 10 December 2026

- Added coverage confirming the mesh-quality analyzer recognizes duplicate Cartesian positions when one OBJ vertex uses a homogeneous weight and another uses ordinary xyz coordinates.
- This locks consistency between import, repair, topology and quality diagnostics. Windows .NET 10 CI passed at commit `0e35d5fe`: WPF Release build succeeded and **313 regression checks passed, 0 failed** (run [48657555450](https://github.com/00abdohesham00/application/actions/runs/48657555450)).


## OBJ material map-option validation — 11 December 2026

- The OBJ material loader now rejects unknown Wavefront MTL texture-map switches instead of assuming every unrecognized switch takes one argument. This prevents unsupported switches and their arguments from being misinterpreted as a diffuse texture filename.
- Added regression coverage for an unsupported `-halo` map switch and a supported `-clamp`/`-bm` map with a quoted path. Windows .NET 10 CI passed at commit `7c04716d`: WPF Release build succeeded and **322 regression checks passed, 0 failed** (run [48660015670](https://github.com/00abdohesham00/application/actions/runs/48660015670)).


## Scale-safe mesh repair welding — 11 December 2026

- Replaced squared-distance duplicate welding with a scale-normalized Euclidean comparison, avoiding false merges when coordinate squares or tolerance squares underflow/overflow.
- Bounding-box diagonal estimation now uses scaled components, preserving useful default tolerances for very small and very large finite models instead of collapsing overflow/underflow results to zero.
- Added regression fixtures with coordinates around 1e-200 and 1e200, verifying vertices outside the selected tolerance remain distinct. Windows .NET 10 CI passed at commit `7c04716d`: WPF Release build succeeded and **322 regression checks passed, 0 failed** (run [48660015670](https://github.com/00abdohesham00/application/actions/runs/48660015670)).


## Extreme-scale default welding regression — 11 December 2026

- Extended mesh-repair coverage to confirm the automatically derived bounding-box tolerance remains useful for models around 1e-200 and 1e200 in scale.
- Both fixtures contain a pair of positions separated by less than the intended relative tolerance and verify exactly one merge while preserving both triangles. Windows .NET 10 CI passed at commit `7c04716d`: WPF Release build succeeded and **322 regression checks passed, 0 failed** (run [48660015670](https://github.com/00abdohesham00/application/actions/runs/48660015670)).


## MTL option and halo semantics hardening — 11 December 2026

- Tightened OBJ material-loader validation for Wavefront texture-map options: numeric vector/scalar options must have valid numeric arguments, boolean switches must use on/off, and unsupported switches are rejected rather than mistaken for texture filenames.
- Preserved `d -halo` as a separate halo-dissolve factor instead of incorrectly overwriting the material's constant opacity.
- Regression fixtures now live in an isolated temporary project so they do not change the file count of the supplied demo scan. Windows .NET 10 CI passed at commit `7c04716d`: WPF Release build succeeded and **322 regression checks passed, 0 failed** (run [48660015670](https://github.com/00abdohesham00/application/actions/runs/48660015670)).


## Malformed MTL quoting guard — 11 December 2026

- The OBJ material map tokenizer now rejects unterminated quoted paths instead of returning a partial filename that could resolve to an unintended file.
- Added a malformed-quote regression fixture. Windows .NET 10 CI passed at commit `7c04716d`: WPF Release build succeeded and **322 regression checks passed, 0 failed** (run [48660015670](https://github.com/00abdohesham00/application/actions/runs/48660015670)).


## Homogeneous OBJ vertices with RGB extensions — 11 December 2026

- Extended homogeneous-weight normalization to the Wavefront-compatible form that appends RGB vertex colors after `w`, while keeping plain xyz+RGB(A) records unchanged.
- Kept the interpretation consistent across OBJ import, mesh repair, topology diagnostics and mesh-quality analysis.
- Added importer, repair, topology and quality regression coverage using weighted RGB vertex records. Windows .NET 10 CI passed at commit `37c4b14a`: WPF Release build succeeded and **324 regression checks passed, 0 failed** (run [48660463561](https://github.com/00abdohesham00/application/actions/runs/48660463561)).


## Duplicate MTL material definitions — 11 December 2026

- The engine-neutral material converter now detects duplicate material names case-insensitively, emits a warning, and deterministically uses the later definition rather than emitting ambiguous duplicate records.
- Added a regression fixture verifying the final material values and warning. Windows .NET 10 CI passed at commit `c83057a7`: WPF Release build succeeded and **325 regression checks passed, 0 failed** (run [48661010994](https://github.com/00abdohesham00/application/actions/runs/48661010994)).


## Material feature-analysis count accuracy — 11 December 2026

- Corrected the material shader-feature summary so `MaterialsAnalyzed` counts only non-null material entries actually inspected, matching the analyzer's existing null-entry skip behavior.
- Added a regression fixture containing a null entry and one valid material. Windows .NET 10 CI passed at commit `84b1cb86`: WPF Release build succeeded and **326 regression checks passed, 0 failed** (run [48661482030](https://github.com/00abdohesham00/application/actions/runs/48661482030)).


## MTL duplicate lookup performance — 11 December 2026

- Replaced repeated linear searches of the material list with a case-insensitive name-to-index dictionary. Duplicate replacement is now constant-time per declaration rather than making large MTL libraries trend toward quadratic lookup work.
- Existing duplicate-name regression coverage continues to verify the later definition wins. Windows .NET 10 CI passed at commit `74b59abd`: WPF Release build succeeded and **326 regression checks passed, 0 failed** (run [48661804489](https://github.com/00abdohesham00/application/actions/runs/48661804489)).


## Mesh repair bounds scan optimization — 11 December 2026

- Consolidated valid-vertex counting and bounding-box min/max collection into one pass, replacing six filtered LINQ scans over the same vertex array. This reduces repeated traversal and iterator overhead on large OBJ meshes while preserving the scale-safe diagonal calculation.
- Existing tiny/huge scale and malformed-vertex regression fixtures cover the behavior. Windows .NET 10 CI passed at commit `81e5f386`: WPF Release build succeeded and **326 regression checks passed, 0 failed** (run [48661914690](https://github.com/00abdohesham00/application/actions/runs/48661914690)).


## DAT/HDR path reparse-point hardening — 11 December 2026

- The TT Games DAT/HDR inspector now rejects reparse points in every existing path component, not just the final DAT/HDR file. This closes a parent-directory symlink gap before any metadata bytes are read.
- Added a conditional symlink regression check that runs when the Windows test environment permits symbolic-link creation. Windows .NET 10 CI passed at commit `7f3ea973`: WPF Release build succeeded and **327 regression checks passed, 0 failed** (run [48662934695](https://github.com/00abdohesham00/application/actions/runs/48662934695)).


## Shared PS4/TT Games path safety — 11 December 2026

- Consolidated filesystem reparse-point validation into `FileSystemPathSafety` and applied it to TT Games DAT/HDR, PS4 PARAM.SFO and PS4 PKG inspection.
- All three readers now reject a symlink/reparse point anywhere in the existing source path, including parent directories, before reading metadata.
- Expanded conditional symlink coverage to exercise all three inspectors when the test environment permits link creation. Windows .NET 10 CI passed at commit `7f3ea973`: WPF Release build succeeded and **327 regression checks passed, 0 failed** (run [48662934695](https://github.com/00abdohesham00/application/actions/runs/48662934695)).


## MTL converter quote validation — 11 December 2026

- Replaced regex token splitting in the engine-neutral MTL converter with a bounded line tokenizer that detects unterminated quotes. Malformed property lines are skipped with an explicit warning rather than being misread as partial filenames.
- Added regression coverage confirming malformed quoted texture paths do not create texture dependencies. Windows .NET 10 CI passed at commit `d5212468`: WPF Release build succeeded and **328 regression checks passed, 0 failed** (run [48663258504](https://github.com/00abdohesham00/application/actions/runs/48663258504)).


## Atomic MTL manifest output — 11 December 2026

- Material manifest export now writes UTF-8 JSON to a unique same-directory temporary file, flushes it, and moves it into place without overwriting an existing destination. Failed writes clean up their temporary file where possible.
- The output directory path is checked for reparse points before it is created or used, preventing manifest writes through symlinked parent directories.
- Added conditional symlink-output regression coverage alongside DAT/SFO/PKG path checks. Windows CI verification is pending.


## Semantic prepared-package dependency graph — 12 December 2026

- Added a read-only MTL inspection API that parses material properties and resolves texture references without writing a material manifest.
- Added `PreparedPackageDependencyGraphService`, which inventories the prepared package and records OBJ `mtllib` → MTL and MTL texture-property → texture edges.
- The graph records unresolved references, rejects absolute/traversal paths and reparse points, and is bounded by package file/byte, OBJ line/reference, warning and graph-edge limits.
- Integrated `dependency-graph.json` into the main prepared-package workflow before final manifest creation, so the graph itself is covered by the package SHA-256 manifest.
- Added regression coverage for complete two-model/shared-dependency closure, missing MTL references, escaping paths and read-only MTL inspection.
- Verified: Windows .NET 10 WPF Release build passed; **397 regression checks passed, 0 failed** at code commit `9937ed0a` ([CI run 48886977803](https://github.com/00abdohesham00/application/actions/runs/48886977803)).
- Remaining package gate: integrate repaired OBJ outputs into the dependency-closed package without changing source files or breaking relative MTL/texture references.


## Prepared-package path ancestry hardening — 12 December 2026

- `PreparedAssetPackageBuilder` now rejects reparse points in every existing component of the source project path, each selected OBJ path, and the destination path before creating or writing package output.
- `PreparedPackageMeshConversionService` applies the same path-ancestry validation to the prepared package root and intermediate-mesh output parent.
- Added conditional Windows regression coverage for a symlinked project root and a symlinked output parent. The checks are included in the existing path-safety test so environments without symlink-creation privileges remain supported.
- Verified Windows .NET 10 WPF Release build and **397 regression checks passed, 0 failed** at commit `629b8480` ([CI run 48887915657](https://github.com/00abdohesham00/application/actions/runs/48887915657)).


## Standalone OBJ preparation and mesh-repair path hardening — 12 December 2026

- Extended the shared reparse-point ancestry check to the standalone OBJ preparation workflow. Project root, selected OBJ source, and output path are checked before output creation or source parsing.
- Extended the same check to mesh repair. The source path is validated before file metadata/content processing, and the output directory is validated before it is created.
- Added conditional Windows symlink regression cases for linked project roots and linked output parents across package building, OBJ preparation and mesh repair.
- Removed the superseded mesh-repair-only path helper in favor of the shared implementation.
- Verified at commit `c83ad39e`: Windows .NET 10 WPF Release build passed; **397 regression checks passed, 0 failed** ([CI run 48888509862](https://github.com/00abdohesham00/application/actions/runs/48888509862)).


## Prepared-package repair integration and audit — 13 December 2026

- **A:** optional conservative OBJ repair now runs on staged prepared models before package publication. Duplicate welding, unused-vertex removal, degenerate-triangle removal and local winding correction are reported per model; original source files remain unchanged.
- **F:** repair metrics are written to a package-relative JSON audit before dependency analysis and manifest creation. The audit is included in the package SHA-256 inventory.
- **H:** package creation now reports per-model progress through the WPF status/footer area and asks whether conservative repair should be applied.
- **G:** the regression suite verifies repaired geometry, dependency closure, source preservation, PSMB conversion, audit serialization and manifest coverage.
- Windows .NET 10 CI at `ebfe5f85`: WPF Release build passed with 0 warnings/errors; **429 checks passed, 0 failed** ([run 49143265358](https://github.com/00abdohesham00/application/actions/runs/49143265358)).
- Remaining gates: skeleton/skin/animation/LOD/collision handling, target-engine resource writers, full Xenos texture format/mip/resource integration, target shader compilation, exact-title PS4 sample validation, and a legitimate Xbox 360 runtime/SDK build.


## Latest safety refinement — 13 December 2026

- B: Xenos 2D untile now rejects unsupported bytes-per-block values before allocating the output buffer. Previously, a malformed descriptor could request a large allocation before the first address calculation rejected it.
- Added two regression checks covering large and minimal surfaces with invalid block sizes.
- Commits: `c18c9c02`, `2f99dc26`. CI verification is pending.


## Latest continuation increment — 13 December 2026

- Part B: added bounded top-mip decoding and metadata recognition for linear DXGI R16_UNORM, R16G16_UNORM and R16G16B16A16_UNORM surfaces. The decoder expands normalized 16-bit channels into RGBA8 for preview; synthetic fixtures cover each channel layout. This remains a linear DDS preview path and does not imply Xbox 360 Xenos layout compatibility.


## Exact RGBA/BGRA DXGI metadata and decoder regression expansion — 13 December 2026

- **B — DDS metadata:** DXGI formats 28/29 now report distinct R8G8B8A8 UNORM and sRGB names; formats 87/91 now report distinct B8G8R8A8 UNORM and sRGB names. The inspector no longer collapses linear and sRGB variants into generic labels.
- Added four synthetic DDS fixtures covering both RGBA/BGRA channel ordering and their UNORM/sRGB metadata identities. The existing linear decoder is checked against exact RGBA output for each fixture.
- Code commits: `f491f39a` (metadata mapping), `bff7f4ec` (regression fixtures). CI run [49160032483](https://github.com/00abdohesham00/application/actions/runs/49160032483) was queued at the time this note was written; do not treat this increment as verified until that run completes.
- This improves conventional DDS interpretation only. It does not implement Xenos tiling, endian conversion, packed mip tails, native Xbox resources, or PS4 texture extraction.


## Explicit Xenos 2D mip-chain conversion — 13 December 2026

- **B:** added Xbox360TextureMipLevelDescriptor and ConvertTiledMipChain. Callers supply each mip's exact source byte range, block dimensions, storage pitch, bytes per block and endian mode; each level reuses the bounded 2D untile + endian conversion path.
- The API rejects empty/oversized chains, null descriptors, out-of-payload ranges, overlapping source ranges and aggregate output above 512 MiB. It deliberately does not guess mip dimensions, decode packed mip tails, infer PS4 resource metadata, or claim array/cube/volume support.
- Added synthetic two-level conversion, distinct dimensions, overlap, truncation and empty-chain regression cases.
- Windows .NET 10 CI verification is pending for the new commit.


## Explicit Xenos 3D volume mip-chain conversion — 13 December 2026

- **B:** added `Xbox360Texture3DMipLevelDescriptor` and `ConvertTiledMipChain3D`, allowing callers to provide exact byte ranges and block layouts for independent 3D volume mip subresources. Each level uses the existing 3D macro-tile address mapping and endian conversion; volume slices are not treated as stacked 2D surfaces.
- The chain validates level count, source bounds, non-overlapping byte ranges, dimension limits, supported block sizes, endian modes and a 512 MiB aggregate output ceiling. Mip layout inference and packed mip tails remain unsupported.
- Added regression fixtures for two distinct volume subresources, output equivalence with the established single-volume converter, overlapping ranges and invalid depth metadata. CI pending.


## Xenos 2D mip descriptor validation hardening — 13 December 2026

- **B:** hardened the explicit 2D mip-chain API to validate dimensions, 32-block-aligned pitch, supported bytes-per-block values and known endian modes before output sizing or untile work. This brings its early descriptor checks into line with the 3D chain path and prevents malformed metadata from reaching expensive conversion.
- Added four regression cases for invalid dimensions, pitch, block size and endian mode. Prior verified checkpoint `de4bb6b` passed the Windows WPF Release build and **519 regression checks**; this hardening increment is pending CI.


## Xenos 3D mip descriptor validation hardening — 13 December 2026

- **B:** validate each 3D mip pitch before any mip is converted: pitch must cover its width, remain within the 2048-block bound, and align to 32 blocks. This avoids partially converting earlier levels before a later malformed pitch is rejected.
- Added a regression case for a 3D mip pitch that is not 32-block aligned. The prior 2D descriptor hardening checkpoint `3f5e171` passed the Windows WPF Release build and **523 regression checks**; this 3D validation increment is pending CI.


## 3D texture volume storage estimation — 13 December 2026

- **B:** added a separate 3D volume storage estimator for the existing supported RGBA8/RGB8 and BC1–BC5 formats. It computes each mip's width, height, depth, block-rounded payload and aggregate bytes, with a 512 MiB safety cap and strict dimension/mip validation.
- Added regression coverage for BC block rounding, 3D mip dimension reduction, linear-only limitation reporting, zero depth and excessive mip counts. This is a conventional linear payload estimate, not Xenos tiled allocation sizing.


## 3D BC volume fixture correction — 13 December 2026

- Corrected the synthetic BC1 volume test's expected base-mip byte count to include all three depth slices (96 bytes for 5×7×3), with a total of 112 bytes across the three explicitly requested mips. The estimator's block-rounded per-slice calculation was correct; the fixture expectation had omitted the volume depth multiplier.


## Volume estimate limitation assertion — 13 December 2026

- Corrected the regression assertion to match the estimator's explicit wording, `Xenos 3D macro-tiling`, rather than the shorter phrase `Xenos tiling`. The failing check was a test-string mismatch; the 3D payload and mip arithmetic checks passed.


## Neutral skeletal mesh and skin-weight validation — 13 December 2026

- **A:** added a neutral skeletal mesh data contract and validator for mesh positions, a single-root joint hierarchy, inverse bind matrices, per-vertex influences and triangle indices.
- Validates finite transforms/positions, unique joint names, valid acyclic parent links, 1–8 unique influences per vertex, normalized weights and in-range triangle indices. Reports basic counts and flags skeletons above a conservative 75-joint palette guideline.
- Added regression cases for valid data and malformed weights, cycles, joint references, triangle indices and non-finite matrices.
- Explicit boundary: no proprietary PS4 rig decoding, animation import/retargeting, bind-pose convention conversion or Xbox 360 palette/vertex packing.


## Skeletal mesh and animation interchange validation — 13 December 2026

- **A:** added neutral skeletal mesh and animation data contracts with bounded validators. Skeletal mesh validation covers finite positions and inverse bind matrices, unique acyclic single-root joint hierarchies, normalized per-vertex influences and triangle index bounds. Animation validation covers clip duration, joint-track references, keyframe ordering, finite transforms, normalized quaternions and nonzero scale.
- Added regression coverage for valid and invalid skeleton, skin-weight and animation inputs. CI: Windows .NET 10 WPF Release build passed with 0 warnings/errors; **543 regression checks passed, 0 failed** (run 49163582406).
- Remaining work includes proprietary source decoding, rig convention conversion, animation interpolation/compression/retargeting and native Xbox 360 skinning/animation packing.


## GLB primitive topology increment — 17 December 2026

- Part A now accepts glTF triangle-list, triangle-strip and triangle-fan primitives and normalizes all supported topology to triangle lists before the OBJ/PSMB path. Unsupported point/line modes remain rejected; winding and triangle-count bounds are handled explicitly.
- Regression coverage for strip/fan winding, minimum index counts and cancellation remains part of the deferred final validation pass.


- C: the GLB MTL bridge now maps the representable two-axis CLAMP_TO_EDGE sampler state to MTL `-clamp on`; mirrored/per-axis wrapping and explicit filtering are retained in the JSON source manifest with targeted warnings.


- C: per-material glTF extension objects are retained in the JSON interchange manifest and unsupported extension-driven shading features are surfaced as explicit MTL translation warnings.


- C/F: the GLB material extraction stage now emits a dedicated MTL translation report containing material/texture-reference counts and all lossy-conversion warnings. The combined package manifest includes this report alongside the MTL and original material metadata.


- F/H: the combined GLB package workflow now surfaces the MTL bridge and its translation report as first-class result paths in the service result and desktop completion summary. Both artifacts are part of the package hash inventory.


- F: Xbox 360 material shader-package output now validates existing parent directories before creating the output path, then revalidates afterward to guard against linked/reparse-point parents.


- F: the generated Shader Model 3.0 material path now consumes scalar metallic/roughness factors through an explicitly qualified Blinn-Phong approximation instead of ignoring them. Metallic affects diffuse/specular constants and roughness affects shininess. At this checkpoint packed ORM/RMA textures were not yet sampled; the subsequent increment below adds glTF `map_ORM` green/blue sampling, while `map_RMA` and red-channel occlusion remain unsupported.


- C: tightened GLB material metadata validation to reject out-of-spec numeric ranges and negative UV-set indices before emitting MTL. This protects the downstream shader approximation from malformed source values.


- F: added packed glTF metallic/roughness texture support to the generated Shader Model 3.0 approximation. `map_ORM` binds sampler 5, samples green roughness and blue metallic, and updates diffuse/specular response per pixel. Red-channel occlusion and physically based BRDF evaluation remain unsupported.


- F/C: increased the generated shader permutation cap to 512 to accommodate the new PBR-map feature combinations. GLB material extraction output-parent safety is now checked both before and after directory creation.


## Ambient occlusion material shader increment — 17 December 2026

- **F:** the generated Shader Model 3.0 material path now recognizes MTL `map_Ka` as an ambient-occlusion input. It binds a data sampler at s6, applies the red channel only to the ambient-light contribution, and leaves direct lighting and emissive color unchanged. Unlit materials explicitly ignore the map.
- Added a regression fixture for the sampler, UV constant, HLSL ambient-only multiplication, and package output.
- This remains an approximate renderer contract: the runtime must bind the texture and provide matching UVs. It does not compile XDK shader bytecode or verify target hardware behavior. Regression execution is intentionally deferred; this increment is not yet verified.
