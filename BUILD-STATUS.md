# Latest verified checkpoint — 13 December 2026

- Branch: `part-a-development`; `main` remains untouched.
- Verified head: `b2657b484caed92105e23b59202a1fca148d1005`.
- Windows .NET 10 WPF Release build: **passed, 0 warnings and 0 errors**.
- Regression suite: **550 passed, 0 failed** in [CI run 49164595407](https://github.com/00abdohesham00/application/actions/runs/49164595407).
- Added bounded engine-neutral skeletal interchange JSON with schema validation, 64 MiB file limit, mesh and optional animation validation, atomic file publication, cancellation checks, and reparse-point checks.
- Added a desktop **Validate Skeletal File** action that loads the interchange and presents vertex, joint, triangle, weight and animation counts.
- Skeletal interchange remains a neutral authoring/validation format. It does not decode proprietary PS4 skeletons/animations, perform coordinate conversion or retargeting, or emit Xbox 360-native skinning data.
- The 550 regression checks include skeletal mesh hierarchy/weight/index validation, animation validation, mesh+animation round-trip, unsupported schema rejection and malformed JSON rejection.

---

# Latest branch checkpoint — 13 December 2026

- Branch: `part-a-development`; `main` remains untouched.
- Commit `432bbcb23863db6d0ea78142d2a1ee73107894f8` verified: Windows .NET 10 WPF Release build passed; regression suite **524 passed, 0 failed**.
- 3D texture volume storage estimator added in `b0d6bc9`; initial CI reported 528 passed and one test assertion failed because it expected wording that did not match the service's explicit `Xenos 3D macro-tiling` limitation. Corrected assertion committed separately; its CI is pending.
- Volume estimates are linear payload estimates, not native Xenos allocation calculations.

---

# Latest branch checkpoint — 13 December 2026

- Branch: `part-a-development`; `main` remains untouched.
- Verified commit `432bbcb23863db6d0ea78142d2a1ee73107894f8`: Windows .NET 10 WPF Release build succeeded and regression suite reported **524 passed, 0 failed** in [CI run 49161869710](https://github.com/00abdohesham00/application/actions/runs/49161869710).
- New 3D texture volume storage estimator is committed. Its BC1 volume fixture was corrected to count all depth slices in the base mip (96 bytes) and the full tested mip chain (112 bytes). CI for the corrected increment is pending.
- 3D volume estimates remain conventional linear payload estimates, not Xenos tiled allocation sizing.

---

# Latest branch checkpoint — 13 December 2026

- Branch: `part-a-development`; `main` remains untouched.
- Verified commit `432bbcb23863db6d0ea78142d2a1ee73107894f8`: Windows .NET 10 WPF Release build succeeded and regression suite reported **524 passed, 0 failed** in [CI run 49161869710](https://github.com/00abdohesham00/application/actions/runs/49161869710).
- New work adds a conventional 3D texture volume storage estimator with per-mip dimensions/depth, BC block rounding, format validation and a 512 MiB estimate cap. Five regression checks added; CI for this increment is pending.
- 3D volume storage estimates remain linear-only; they do not infer Xenos tile pitch, endian mode, packed mip tails or native GPU allocation.

---

# Latest branch checkpoint — 13 December 2026

- Branch: `part-a-development`; `main` remains untouched.
- Verified checkpoint `3f5e1711b40a6153be5d39e05bc0076e8d9b9c97`: Windows .NET 10 WPF Release build succeeded and regression suite reported **523 passed, 0 failed** in [CI run 49161549572](https://github.com/00abdohesham00/application/actions/runs/49161549572).
- Current increment adds early 3D Xenos mip pitch validation (width coverage, maximum pitch and 32-block alignment) plus a malformed-pitch regression case. CI is pending.
- Explicit 2D/3D mip chains remain descriptor-driven; packed mip tails, inferred PS4 resource layouts, and native Xbox GPU resource generation are not implemented.

---

# Latest branch checkpoint — 13 December 2026

- Branch: `part-a-development`; `main` remains untouched.
- Verified checkpoint `de4bb6b8541113635911b4c0f52bfbac117d0fea`: Windows .NET 10 WPF Release build succeeded and regression suite reported **519 passed, 0 failed** in [CI run 49161357213](https://github.com/00abdohesham00/application/actions/runs/49161357213).
- Current increment hardens 2D Xenos mip descriptors: dimensions, 32-block pitch alignment, supported block sizes and endian mode are validated before output sizing and conversion. Four malformed-descriptor regression cases were added. CI for this increment is pending.
- Existing 3D chain remains explicitly descriptor-driven; packed mip tails and automatic PS4 layout discovery are not implemented.

---

# Latest branch checkpoint — 13 December 2026

- Branch: `part-a-development`; `main` remains untouched.
- Verified prior checkpoint `4be70a8d0426b64703285c327f99b46819cf3221`: Windows .NET 10 WPF Release build succeeded and regression suite reported **516 passed, 0 failed** in [CI run 49161055172](https://github.com/00abdohesham00/application/actions/runs/49161055172).
- New increment: explicit 3D Xenos volume mip-chain conversion accepts per-level byte ranges and 3D block descriptors, composes the existing 3D macro-tile untile/endian stages, and validates dimensions, block size, endian mode, overlapping ranges and aggregate output limits. It does not infer platform mip layouts or unpack packed mip tails.
- Regression cases cover two independent volume subresources, equivalence with single-volume conversion, overlapping ranges and invalid dimensions. CI for this increment is pending.

---

# Latest branch checkpoint — 13 December 2026

- Branch: `part-a-development`; `main` remains untouched.
- Latest verified checkpoint before the current change: `ad7f51db93a006908a7a503645b4f1250d6e4ec2`; Windows .NET 10 WPF Release build and regression suite passed in [CI run 49160733907](https://github.com/00abdohesham00/application/actions/runs/49160733907).
- Current implementation increment: explicit Xenos 2D mip-chain conversion accepts per-level source ranges and storage descriptors, composes the existing untile/endian stages, and validates source-range overlap, bounds and aggregate output limits. It does not infer platform mip layouts or unpack packed mip tails.
- Regression cases were added for a synthetic two-level chain, different mip dimensions, overlapping ranges, truncated ranges and empty chains. CI for this increment is pending.

---

# Build and test status — 13 December 2026

## Latest branch head — verification pending

- Branch: `part-a-development`; `main` remains untouched.
- Current head: `bff7f4ec1c9e17d8143e3b7d8de71dc5bc7a8d5c`.
- The latest completed CI checkpoint before this increment is commit `2cb3ae45`: Windows .NET 10 WPF Release build and regression tests passed ([run 49159746657](https://github.com/00abdohesham00/application/actions/runs/49159746657)).
- Two subsequent commits add exact RGBA/BGRA UNORM versus sRGB metadata labels and four synthetic DDS regression fixtures. Their CI run [49160032483](https://github.com/00abdohesham00/application/actions/runs/49160032483) was queued at this update; the new code is **not yet verified**.


## Latest verified Windows CI checkpoint

- Branch: `part-a-development`; `main` remains untouched.
- Latest verified implementation checkpoint: `ebfe5f85`.
- Windows .NET 10 WPF Release build: **passed, 0 warnings and 0 errors**.
- Regression suite: **429 passed, 0 failed**.
- CI run: [49143265358](https://github.com/00abdohesham00/application/actions/runs/49143265358).
- Documentation-only branch head at the previous checkpoint: `cce83a48`; its CI run [49143576620](https://github.com/00abdohesham00/application/actions/runs/49143576620) completed successfully.
- Two new Xenos 2D validation changes are now committed after that verified checkpoint; their CI result is pending and must not be confused with the 429-test verified baseline.

## Latest unverified code increment — Xenos descriptor safety

- `Xbox360TextureTiling.Untile2D` now validates bytes-per-block before calculating/allocating the destination buffer.
- This prevents malformed block-size descriptors from triggering a large avoidable allocation before rejection.
- Added regression checks for invalid block sizes on both a large requested surface and a minimal surface.
- Commits: `c18c9c02` (implementation), `2f99dc26` (regression coverage).
- Verification is pending; the 429-pass result above belongs to the earlier verified code checkpoint.



## Latest verified Windows CI — 11 December 2026

- Branch: `part-a-development`; `main` was not modified.
- Verified code commit: `c83ad39e30119a23d90a6cb664892bdb6e00ea2b`.
- Windows .NET 10 WPF Release build: **passed**.
- CI run: [48888509862](https://github.com/00abdohesham00/application/actions/runs/48886977803).
- Custom regression suite: **397 passed, 0 failed**.
- New verification includes PSMB v2 tangent/normal checks, PSMB v1 backward compatibility, package-to-PSMB end-to-end conversion and analysis, malformed PSMB header/trailing-data rejection, combined mesh-reflection/UV-flip tangent handedness, DDS mip/row-pitch bounds, package manifest extension/hash checks, read-only TT Games wrapper-signature triage, semantic OBJ→MTL→texture dependency-graph closure including missing and escaping references, and package-builder, standalone OBJ preparation and mesh-repair rejection of source/output paths containing reparse-point parent directories.
- Xenos 2D and 3D texture primitives pass address-bijection/bounds tests for 1/2/4/8/16-byte blocks, synthetic untile conversion, explicit endian modes, cancellation, invalid descriptors and truncated source allocations. The 3D tests cover the documented address periods and a basic synthetic volume round-trip.
- This verified checkpoint includes the 32-block 2D pitch correction, 3D converter, expanded multi-macro-tile 3D round-trip fixture, and conservative 2048x2048x1024 block-coordinate safety cap.
- Xenos 2D untile now follows the documented 32-block storage pitch alignment separately from the 128/64/32-block address periods, and validates actual interleaved source addresses rather than assuming a simple pitch × height allocation.
- New 3D Xenos code follows the separate Tiled3D bank/pipe mapping and 32x16x4 macro-tile model; its synthetic address and volume round-trip regression checks passed in the verified checkpoint.
- The DAT signature classifier reports DFLT/RFPK/LZ2K/ZIPX/OODL only as unverified candidates; it does not decompress or extract them.
- CI does not validate proprietary PS4 game assets, Xbox 360 hardware, or visual WPF interactions.

## Current implementation boundary

- **A — Meshes:** OBJ preparation, geometry repair/topology analysis, tangent generation, PSMB v1/v2 reading, PSMB v2 export, and batch package conversion/read-back are implemented. Skeletons, skin weights, animation, LOD/collision conventions and proprietary game model decoding remain incomplete.
- **B — Textures:** conventional linear DDS RGBA8/BGRA8 and BC1–BC5 top-mip CPU decoding, metadata inspection, and raster conversion are implemented. Bounded Xenos 2D block untile and endian byte-lane primitives are now implemented, but they are not yet connected to a PS4 texture parser or full resource descriptor. Packed mip tails, 3D/cube/array layouts, format-specific conversion and native Xbox texture resources remain unimplemented.
- **C — Materials/shaders:** MTL-to-engine-neutral material manifests and shader-feature analysis are implemented. Xbox 360 shader generation, compilation, binding and visual runtime validation remain unimplemented.
- **D — PS4/archive analysis:** bounded read-only PS4 PKG/SFO metadata inspection, DAT/HDR/CC4 structural inspection, overlap checks and candidate wrapper-prefix triage are implemented. Encrypted PFS extraction, exact PS4 title/build archive validation, and proprietary member decompression remain unimplemented.
- **E — Xbox 360 adaptation:** preparation packages, engine-neutral PSMB intermediates, compatibility reporting and planning-only asset budgets are implemented. Native Xbox 360 resource conversion and SDK packaging remain unimplemented.
- **F — Runtime/executable:** no playable port, native XEX, or target runtime build has been produced. A legitimate toolchain and target-runtime implementation are still required.

The PSMB files are engine-neutral intermediates, not Xbox 360-native GPU resources. A successful structural report is not a compatibility certificate or playable port.

Historical status sections below are preserved for context; the current verified checkpoint is the 11 December section above.

---

## Historical Windows CI checkpoint — 10 December 2026

- Target: Windows runner, .NET 10 SDK.
- WPF Release build: **passed**.
- Regression harness with the supplied demo project: **165 passed, 0 failed**.
- Verified code commit: `2fc7fc40`.
- CI runs the custom fixtures and `DemoAssets/PortingStudioDemoGame`, covering the supplied OBJ/MTL/PPM sample assets as well as synthetic edge cases.
- CI compilation and regression tests do not replace a local UI walkthrough or testing against the user's own game assets.

## Earlier Part A implementation notes

- Mesh simplification now offers opt-in feature-aware clustering that protects vertices on open boundaries, non-manifold edges and sharp edges (45-degree normal-change threshold); the UI enables this option by default when simplification is selected. This remains spatial clustering, not quadric-error edge collapse.
- OBJ importing, mesh repair, topology analysis and dependency preparation share validated projected ear-clipping for concave polygons while preserving winding and original face-corner UV/normal references.
- Invalid, self-intersecting, duplicate-corner and degenerate polygons are rejected with warnings/comments rather than emitted as guessed geometry.
- OBJ preparation enforces bounded file, line, declaration, polygon, material-library, warning, dependency and aggregate-triangle limits.
- MTL texture resolution is constrained to the selected project root. The material-manifest converter rejects traversal outside that root, rejects reparse points along source/texture paths, bounds input size/lines/materials/warnings, and supports legitimate references such as `../Textures/tiny.ppm`.
- MTL material manifests now preserve optical density (`Ni`), transmission filter (`Tf`), sharpness, and common PBR roughness (`Pr`) and metallic (`Pm`) factors, including texture-map references such as `map_Pr` and `map_Pm`.
- Prepared multi-model packages now enforce limits of 256 selected models, 100,000 unique files, 4 GiB total staged data, 20 million aggregate triangles and 10,000 retained warnings.
- PSMB export enforces the reader's material-name, 16-bit vertex, per-submesh index, submesh-count and 512 MiB container limits.
- Regression coverage includes positive and negative texture-path cases, PBR material properties, and package model-count limits.

## Run locally on Windows

From the project root in PowerShell:

```powershell
git pull --ff-only
dotnet build .\PortingStudio\PortingStudio.csproj -c Release
dotnet run --project .\Tests\PortingStudio.RegressionTests.csproj -c Release -- .\DemoAssets\PortingStudioDemoGame
```

Expected latest verified baseline:

```
RESULT: 165 passed, 0 failed
```

The WPF app still needs local visual testing with the user's own game assets before claiming full end-to-end validation.

## Scope boundary

PSMB is an engine-neutral intermediate mesh container, not an Xbox 360-native GPU format. Part A currently provides OBJ geometry preparation, validation, repair, topology diagnostics, MTL-to-JSON material description, texture conversion, dependency-closed asset preparation, and PSMB export/read-back. Target-engine vertex declarations, proprietary resource packing, skeletons/skin weights, animation, LOD conventions, collision formats, shader/material runtime mapping, and actual console build/runtime verification remain outside the current implementation.


## Raster texture conversion increment — verified 10 December 2026

- Batch texture conversion now accepts PPM, PNG, BMP, JPEG and TIFF sources and retains PNG/BMP/JPEG/TIFF output formats.
- Added source-size and decoded-pixel safety limits, metadata-first raster dimension checks, malformed-image reporting, and regression cases for each raster input type.
- Added the main-window multi-file Convert Textures to PNG workflow. The destination must be outside the source project.
- Windows .NET 10 CI passed: WPF Release build succeeded and **160 regression checks passed, 0 failed** at `737eb5e6`; the subsequent output-folder default change passed at `29bbeff3`.


## New package-integrity increment — pending verification

- Added a main-window **Build Prepared Package** action for multi-OBJ dependency-closed preparation.
- Package creation now writes a manifest and verifies it before reporting success.
- Manifest verification checks schema, path safety, duplicate entries, missing/extra files, sizes and SHA-256 hashes, with 100,000-file and 4 GiB safety bounds.
- Added three regression checks covering valid packages, tampered content and unlisted files.
- The Windows CI workflow for the newest commits has not completed yet. The last verified baseline remains 160 passing checks; the new total is expected to increase after CI confirms the added tests and WPF build.


## Raster preview compile correction — pending verification

A Windows CI run exposed stale PPM-only report fields in the new multi-format 3D preview handler. Those references have been removed and the preview now reports dimensions from the decoded bitmap. The corrected source is pushed; its Windows build and regression run are still pending.


## Latest package workflow verification

- Main-window multi-OBJ package creation and automatic SHA-256 verification are included in the verified build.
- Package manifest verification detects changed contents, missing entries, unlisted files, traversal paths and malformed JSON.
- Manifest generation is bounded to 100,000 files and 4 GiB and publishes its JSON through a same-directory temporary file.
- Latest verified Windows CI: **Release build succeeded with 0 warnings; 165 regression checks passed, 0 failed** at `36d631f7`.


## Prepared package validation-report integration — verified

- Main-window package creation now scans and structurally analyzes the completed prepared folder.
- It emits JSON and HTML validation reports inside the package before manifest creation, so the reports are covered by the package SHA-256 inventory.
- The UI summary displays valid OBJ counts, missing MTL/texture references, warnings and critical findings.
- Windows .NET 10 CI: Release build succeeded with 0 warnings and 0 errors; 165 regression checks passed, 0 failed at `28933da6`.


## Latest Part A refinements — verified

- Prepared packages now include the JSON/HTML compatibility reports and a preparation-warning log before the SHA-256 manifest is generated.
- The manifest verifies all generated reports along with prepared OBJ/MTL/texture assets.
- Compatibility analysis now recognizes MTL optical/PBR properties and checks specular-exponent, roughness and metallic texture references consistently with the material exporter.
- Added a regression fixture for MTL PBR map conversion and compatibility dependency analysis.
- Windows .NET 10 CI: Release build passed with 0 warnings/errors; **166 passed, 0 failed** at `f948b169`.


## Material-analysis integration — verified 10 December 2026

- The prepared-package workflow now converts discovered MTL libraries to engine-neutral JSON material manifests.
- It runs the material shader-feature analyzer and writes `Xbox360-Preparation/Materials/shader-feature-analysis.json`.
- The WPF package summary reports library/material counts, identified features, unresolved findings and conversion warnings.
- Windows .NET 10 CI: WPF Release build and regression harness **passed** at `ce7a59a8` (run [48620349480](https://github.com/00abdohesham00/application/actions/runs/48620349480)).
- A subsequent refinement includes package, material-conversion and shader-analysis findings in the detailed warning log; that refinement is awaiting its own CI result.
- This is engine-neutral analysis only; Xbox 360 shader compilation and native material resources remain unimplemented.


## TT Games cross-platform profile assessment — CI pending

- Added a source/target profile comparison for known TT Games releases.
- The LEGO Batman 3 comparison explicitly flags PS4 Cinema DX11 → Xbox 360 Cinema DX9 as an engine-family mismatch; the assessment warns that matching game identity does not prove binary asset compatibility.
- Unknown profile IDs are rejected rather than silently falling back to a guessed game.
- Regression checks cover the Batman 3 mismatch and invalid profile IDs. Windows .NET 10 CI passed: WPF Release build and regression harness succeeded at `aee1eac3` (run [48623626072](https://github.com/00abdohesham00/application/actions/runs/48623626072)).
- Research basis: [TTModding engine variant matrix](https://ttmodding.com/engine.html). It lists LEGO Batman 3 under both Cinema DX9 (Xbox 360) and Cinema DX11 (PS4).


## CC4 archive parser correction — verified

- Corrected the CC4 -12/-11 record parser to the public QuickBMS field sequence: 64-bit byte offset + 32-bit compressed size + 32-bit size/packed flag (16 bytes total).
- Removed the previous incorrect 20-byte stride and packed-byte/offset-low interpretation.
- Added two-record regression fixtures for both -11 and -12. Windows .NET 10 CI passed: full 64-bit offset regression at run [48623441888](https://github.com/00abdohesham00/application/actions/runs/48623441888), and the combined current test suite passed 208/208 at run [48623626072](https://github.com/00abdohesham00/application/actions/runs/48623626072).
- Reference: https://github.com/linterniGamer/Tt-Games-quickbms-scripts/blob/main/files/ttgames.bms.


## Mesh topology validation — verified

- Mesh quality analysis now counts non-manifold edges separately from inconsistent winding. An edge shared by more than two faces is reported as a distinct topology finding rather than silently excluded.
- Compatibility analysis records per-asset and aggregate non-manifold counts and emits an actionable warning. It does not automatically alter geometry; some intentional intersections may need manual review.
- Added regression checks for a three-face shared edge and report integration. Windows .NET 10 CI passed: WPF Release build succeeded and **208 regression checks passed, 0 failed** at `aee1eac3` (run [48623626072](https://github.com/00abdohesham00/application/actions/runs/48623626072)).


## Verification of current A/D increments — 10 December 2026

- CC4 -12/-11 16-byte layout and full 64-bit byte offsets passed regression CI. The full-width offset fixture was verified at run [48623441888](https://github.com/00abdohesham00/application/actions/runs/48623441888).
- The combined latest Part A topology and TT Games profile checks passed at run [48623626072](https://github.com/00abdohesham00/application/actions/runs/48623626072): WPF Release build succeeded; **208 passed, 0 failed**.
- External tooling notes are documentation-only and make no claim that third-party PC/other-title extractors work on the PS4 Batman 3 build.


## Legacy DDS cube-map inspection — verified

- DDS inspection now reads legacy caps2 cube-map flags, counts the faces actually declared, and estimates payload bytes using the face count and full mip chain.
- Complete six-face cube maps and partial one-face cube maps have regression fixtures; partial maps produce an explicit warning.
- Windows .NET 10 CI: WPF Release build succeeded; **210 passed, 0 failed** at `0f8410ec` (run [48624141163](https://github.com/00abdohesham00/application/actions/runs/48624141163)).
- The inspector still does not decode texture pixels or convert DDS to Xbox 360 Xenos tiling/swizzling/endian layout.


## Latest A–D verification — 10 December 2026

- Windows .NET 10 CI run 48625400890: WPF Release build passed; **212 regression checks passed, 0 failed**.
- Part A: mesh quality reporting distinguishes non-manifold edges from inconsistent winding and includes the count in per-asset and aggregate compatibility reports. The PS4/target profile assessment warns that Batman 3 PS4 Cinema DX11 and Xbox 360 Cinema DX9 are different engine variants; this is not an asset-conversion result.
- Part B: DDS inspection accounts for legacy cube-map faces and DX10 cube-map arrays, and now has a regression test confirming that a truncated recognized compressed payload is explicitly warned about.
- Part C: MTL texture-map parsing now handles common -o, -s, and -t numeric options, quoted filenames with spaces, and # characters inside quoted paths. Comment handling is quote-aware. The test suite verifies that the texture dependency resolves inside the selected project root.
- Part D: CC4 TYPE_BOH -12/-11 records use the researched 16-byte layout with a full 64-bit byte offset; -10 remains 12 bytes and <= -13 retains its separate 16-byte layout. Bounds checks and regression fixtures cover the corrected records.
- These are structural inspection/preparation improvements only. No PS4 proprietary payload extraction/decryption, Xenos-native texture conversion, Xbox 360 shader compilation, or playable game build is claimed.
- All work remains on part-a-development; main is untouched.


## A–D continuation — verified 10 December 2026

- Part A: OBJ polygon triangulation now projects geometry using scaled coordinates and computes face normals from scaled edge vectors. This avoids intermediate cross-product/area overflow for large but finite coordinate values while preserving generated normals. Added a regression fixture with coordinates around 1e200.
- Part D: added a CC4 -11 record fixture with the maximum unsigned 64-bit payload offset. The inspector safely reports the payload range as outside the DAT bounds without arithmetic overflow.
- Windows .NET 10 CI run 48627137083: WPF Release build passed; **214 regression checks passed, 0 failed**.
- This remains an engine-neutral OBJ/PSMB pipeline and read-only DAT metadata inspection. No native Xbox 360 mesh or executable output is claimed.


## A–D continuation — 10 December 2026 (verified)

- **A — Mesh quality:** analyzer now parses double-precision OBJ positions and uses normalized edge vectors for scale-independent degeneracy checks. Tiny and very large finite triangles are no longer falsely classified due to a fixed world-unit area cutoff or float overflow.
- **B — DDS volume textures:** legacy and DX10 3D BC/linear payload estimates now include depth at every mip level. DX10 3D validation checks the depth flag and rejects array sizes greater than one; mip-chain limits now include depth as well as width/height.
- **D — CC4:** maximum unsigned 64-bit payload-offset bounds are covered by regression tests and safely reported.
- Windows .NET 10 CI run 48628653746: WPF Release build passed; **218 regression checks passed, 0 failed**.
- Limitations remain: no Xenos tiling/swizzle/endian conversion, native target shader compilation, proprietary decryption, or playable Xbox 360 output.


## Latest verified A–D hardening — 10 December 2026

- **Part A — mesh quality:** OBJ position parsing and duplicate-position checks use double precision. Degenerate-triangle checks normalize edge vectors before measuring angular collapse, avoiding fixed world-unit thresholds. Spatial-bucket construction now falls back safely for extreme finite coordinates whose scaled values would overflow.
- **Part B — DDS inspection:** recognizes additional legacy DXT2/DXT4 and ATI1/BC4 tags plus DXGI BC6H and BC7. Payload estimates include arrays, cube faces, 3D depth and depth-reduced mip levels. 3D volumes are capped at 64 million voxels before estimation.
- **Part D — large DAT support:** embedded metadata inspection now reads the 8–16 byte DAT prefix and only the declared metadata region (capped at 64 MiB), rather than loading the entire archive. Reported metadata offsets remain relative to the original DAT. A 128 MiB sparse-DAT regression fixture verifies the bounded-read path.
- Latest verified Windows .NET 10 CI: WPF Release build succeeded; **224 regression checks passed, 0 failed** at `dd42c994` ([run 48630679031](https://github.com/00abdohesham00/application/actions/runs/48630679031)).
- These are structural inspection and intermediate-format improvements. DDS payloads are not decoded or converted to Xenos tiling/endian layout. TT Games record interpretations remain community-derived until validated against authorized samples from the exact PS4 game build. No proprietary payload extraction, decryption, Xbox shader compilation, XEX generation or playable-port claim is made.


## DDS format regression extension — verified 10 December 2026

- Added dedicated legacy-format tests for ATI1/BC4 and premultiplied-alpha DXT2/DXT4, plus DXGI BC6H.
- Latest Windows .NET 10 CI on code commit `84a09886`: WPF Release build succeeded; **228 regression checks passed, 0 failed** ([run 48631430649](https://github.com/00abdohesham00/application/actions/runs/48631430649)).


## Latest A–D implementation and research pass — 10 December 2026

- Latest verified code commit: `5b46c98f`; Windows .NET 10 WPF Release build passed and **234 regression checks passed, 0 failed** ([run 48634627635](https://github.com/00abdohesham00/application/actions/runs/48634627635)).
- **A:** OBJ quality analysis now normalizes optional homogeneous `v x y z w` coordinates and rejects zero/invalid weights; double-precision scale-independent geometry checks remain covered.
- **B:** DDS metadata inspection recognizes additional BC4/BC6H/BC7 and legacy DXT variants, accounts for arrays/cubes/3D volume mip depth, and rejects oversized volumes. This is not Xenos swizzle/endian conversion.
- **C:** MTL texture-map option parsing handles zero-argument `-halo`, three-component `-turb`, and rejects incomplete turbulence vectors rather than treating their remaining numeric values as a filename.
- **D:** DAT inspection detects whole-archive CMP2 without misclassifying it as an index, bounds embedded metadata to 64 MiB before allocation, reads only the declared metadata region from large archives, and tests the high-bit encoded offset path.
- Added [RESEARCH-NOTES-A-D.md](RESEARCH-NOTES-A-D.md), separating public community format observations from unverified PS4-specific assumptions and listing the compact sample evidence needed next.
- Public TTGames-Workshop coverage for Batman 3 and DC Super-Villains is described as PC tooling/partial workflows, not PS4 importer/exporter proof. Exact Batman 3 PS4 DAT/HDR/model/texture samples remain necessary before title-specific format claims.
- A documentation-only CI run for the research note is processing separately; the 234-check result above is from the verified code commit.


## Latest A–D continuation — 10 December 2026

- **A — Mesh analysis:** added bounded OBJ input handling: 512 MiB file cap, 8 MiB line cap, 4,000,000-line cap, 2,000,000-vertex/face caps, 100,000 corners per face and 1,000,000 aggregate face corners before topology allocation. Homogeneous OBJ vertex weights are normalized when the declaration is unambiguous.
- **C — Materials:** numeric MTL vectors/scalars now reject malformed or non-finite values instead of silently substituting defaults. The converter preserves the view-dependent `d -halo` factor separately, and shader analysis counts it as a transparency feature. Texture-map switches are validated against known MTL options; `-t` is the turbulence option, while `-halo` belongs to the dissolve statement, not a texture-map switch.
- **D — Game evidence:** TT Games DAT candidates now include the first 32 header bytes and a SHA-256 fingerprint of up to the first 64 KiB. This is a prefix fingerprint, not a full-file hash or proof of game identity. No DAT payload extraction/decompression was added.
- **B — Research:** Xenos resource layout notes now distinguish format, endian mode, pitch, tiling, depth/array and packed-mip state. Current DDS work remains metadata inspection only; Xenos untile/endian/mip-tail/native output is not implemented.
- **Verification:** Windows .NET 10 WPF Release build passed and **241 regression checks passed, 0 failed** at code commit `e1c1b25b` ([CI run 48639109628](https://github.com/00abdohesham00/application/actions/runs/48639109628)). The branch-head documentation-only run is separate.
- **Boundaries:** exact Batman 3 PS4 asset-format compatibility, native Xbox resources, Xbox shader bytecode, XEX packaging and a bootable port remain unverified/not implemented. `main` remains untouched.


## Prepared-package mesh repair integration and audit — 13 December 2026

- Added an optional conservative mesh-repair stage directly inside prepared-package creation. Repair runs on the staged OBJ after dependency preparation; original game-project files are not modified.
- Package repair can merge duplicate positions, remove unused vertices and degenerate triangles, and repair local manifold winding. Simplification remains opt-in and is not enabled by the WPF package workflow.
- The package builder returns per-model repair metrics and reports progress for each selected model. The WPF workflow displays live preparation progress.
- Added a portable `Xbox360-Preparation/MeshRepair/mesh-repair-report.json` audit containing package-relative model paths, options, aggregate/per-model metrics, warnings and explicit limitations.
- The repair audit is written before dependency analysis and final manifest generation, so it is included in the package SHA-256 inventory and verified with the rest of the package.
- Regression coverage verifies post-weld degenerate removal, duplicate/unused vertex handling, dependency preservation, unchanged source OBJ, PSMB read-back conversion, audit-report contents and manifest inclusion.
- Verified at code commit `ebfe5f85`: Windows .NET 10 WPF Release build succeeded with **0 warnings and 0 errors**; **429 regression checks passed, 0 failed** ([CI run 49143265358](https://github.com/00abdohesham00/application/actions/runs/49143265358)).
- This remains OBJ-level preparation and audit evidence. It does not create Xenos-native meshes, Xbox 360 shader binaries, an XEX, or a playable game port.


## Neutral skeletal mesh and skin-weight validation — 13 December 2026

- **A:** introduced an engine-neutral skeletal mesh contract for positions, a single-root joint hierarchy, inverse bind matrices, per-vertex bone influences and triangle indices.
- Added bounded validation for vertex/joint/index counts, unique joint names, finite positions and matrices, parent references and cycles, 1–8 unique influences per vertex, normalized weights, and triangle index bounds.
- The report exposes vertex/joint/triangle counts and maximum influences, and warns when joint count exceeds a conservative 75-joint palette guideline.
- Added regression coverage for valid two-joint skinning, documented limitations, non-normalized weights, hierarchy cycles, invalid joint references, invalid triangle indices and non-finite inverse bind matrices.
- This is a neutral interchange/validation foundation only. It does not decode proprietary PS4 skeletons, resolve bind-pose conventions, import animations, retarget rigs, or pack Xbox 360 vertex palettes.


## Skeletal mesh and animation interchange validation — 13 December 2026

- **A:** added engine-neutral skeletal mesh data records and bounded validation for vertex positions, a single-root joint hierarchy, inverse bind matrices, per-vertex skin weights and triangle indices.
- Skeletal mesh validation checks finite values, unique joint names, valid acyclic parent links, 1–8 unique influences per vertex, normalized weights and in-range triangle indices. Reports mesh/joint counts and flags skeletons above a conservative 75-joint palette guideline.
- Added engine-neutral skeletal animation clip, joint-track and transform-keyframe records. Validation checks clip duration, track/joint references, duplicate tracks, strictly increasing keyframe times, finite translation/rotation/scale, normalized quaternions and nonzero scale components.
- Regression suite now verifies valid and malformed skeleton/skin-weight and animation data. Windows .NET 10 WPF Release build passed with 0 warnings/errors; regression suite passed **543 checks, 0 failed** (CI run 49163582406).
- Explicit boundary: this is an interchange/validation foundation only. Proprietary PS4 skeleton/animation decoding, bind-pose and coordinate convention conversion, animation interpolation/compression, retargeting and Xbox 360 vertex/palette/animation packing remain unimplemented.


## Shader package publication hardening — 14 December 2026

- **C/F:** Shader package output now validates generated HLSL filenames against the supported vertex/pixel naming scheme, rejects traversal and case-insensitive filename collisions, and bounds shader count, per-file source size, aggregate HLSL bytes and serialized bindings-manifest size.
- **C:** Material bindings must reference shader files actually present in the package. Sampler paths are required to be relative and traversal-free; sampler and constant registers must be unique and bounded; constant vectors must contain four finite values; alpha-blended materials cannot claim depth writes.
- **F/G:** Parent/staging paths are checked for reparse points, shader and manifest files use create-new semantics, data is flushed before publication, and output is published only from a staging directory without overwriting an existing package.
- **G:** Added regressions for traversal-like filenames, unsafe texture references, case-insensitive shader filename collisions and missing shader-source references.
- Windows .NET 10 CI [#102](https://github.com/00abdohesham00/application/actions/runs/49183214244) passed: WPF Release build **0 warnings / 0 errors**, existing regression suite **560 passed / 0 failed**, shader generation harness **30 passed / 0 failed**. External HLSL compilation was skipped because PORTINGSTUDIO_VKD3D_COMPILER was not configured.

## Latest verified C increment — 14 December 2026

- Generated vertex shaders now transform normals with the row-vector inverse-transpose world matrix, supporting non-uniform scale without skewing the normal direction.
- Tangent permutations transform tangent directions with the world linear matrix and multiply tangent handedness by the supplied sign of the world 3×3 determinant, preserving mirrored-transform orientation.
- The renderer contract is explicit: WorldInverseTranspose occupies vertex constants c8-c11; tangent permutations require WorldTangentParams.x at c12. Singular transforms must be handled before drawing.
- Added source regression checks for both vertex shader variants and their constant-register contracts.
- Windows .NET 10 CI [#112](https://github.com/00abdohesham00/application/actions/runs/49186284995) passed: both Release builds **0 warnings / 0 errors**, existing regression suite **560 passed / 0 failed**, and shader-generation harness **32 passed / 0 failed**. External vkd3d compilation was skipped because PORTINGSTUDIO_VKD3D_COMPILER was not configured.
- This remains SM3 HLSL source generation, not XDK-compiled bytecode or proof of target renderer correctness.

## C/H/G — cancellable shader workflow continuation — 14 December 2026

- The desktop shader-generation action now supports cancellation through material parsing, mesh validation, shader generation, source hashing, texture copying and staged publication.
- It uses unique timestamped output directory names, retains no-overwrite publication and reports cancellation only after staged output cleanup.
- This branch uses the latest transform-aware shader generator and regression checks for inverse-transpose normals and mirrored tangent handedness.
- The shader-generation workflow now runs pull requests targeting this shader branch, allowing the stacked desktop workflow to receive its own Windows CI verification.
- External vkd3d bytecode compilation remains optional and was not configured.

## Verification — cancellable shader workflow

- Windows .NET 10 CI [#117](https://github.com/00abdohesham00/application/actions/runs/49187326248) passed on the rebased branch: WPF Release build **0 warnings / 0 errors**, existing regression suite **560 passed / 0 failed**, and shader-generation harness **32 passed / 0 failed**.
- External vkd3d HLSL compilation was skipped because PORTINGSTUDIO_VKD3D_COMPILER was not configured.
