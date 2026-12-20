# LEGO Batman 3 cross-platform asset-family research

## Why one game profile is not enough

LEGO Batman 3: Beyond Gotham is listed in the TT Games Cinema family on both platforms, but the platform sub-variants differ:

- Xbox 360 is listed under Cinema DX9.
- PlayStation 4 is listed under Cinema DX11.

The TTModding community engine matrix is the source for this distinction. It is community documentation, not an official TT Games specification, and the Porting Studio profiles remain hypothesis-level until checked against retail samples.

Reference: https://ttmodding.com/engine.html

## Per-asset families

The asset family is not uniform across the whole game. The TTGames Workshop build notes explicitly state that Batman 3 uses DX11 models and NXG animations. Community platform/file-family observations also distinguish DX11 GHG/GSC models on PS4 from NXG GHG/GSC models on Xbox 360.

The profiles therefore describe asset families separately:

| Asset kind | PS4 source profile | Xbox 360 target profile | Confidence |
|---|---|---|---|
| Models | DX11 GHG/GSC, per-field byte order unknown | NXG GHG/GSC, per-field byte order still requires retail verification | Hypothesis; no retail sample verified |
| Animations | NXG animation; byte order unknown | NXG animation; byte order unknown | Hypothesis; keep byte order unknown |
| Texture sheets | NuTextureSheet v4 / DDS atlas | NuTextureSheet v4 / DDS atlas | Hypothesis; platform payload equivalence unverified |

This distinction prevents the readiness report from treating the same-title engine family as proof that model, animation and texture assets are interchangeable. Profiles.Compare reports the DX11-to-NXG model-family conversion. The decompiled legacy part-oriented tools show field-specific differences: the DX11 0xAF path reads vertex float/half values as big-endian and 16-bit indices as little-endian, while the NXG path reads vertex float/half values as little-endian and 16-bit indices as big-endian. The newer NuRenderMesh path uses a different layout and leaves index decoding unfinished, so the PS4 profile remains unknown at profile level and the Xbox 360 profile is marked mixed per field. All of these are community-tool observations, not retail Batman 3 verification. Animation byte order remains unknown.

References:
- TTGames Workshop build notes: https://github.com/Loomirr/TTGames-Workshop/blob/main/builds/README.md
- TTModding TSH documentation: https://ttmodding.com/fileformats/tsh.html
- Community report on Batman 3 DX9/DX11 GHG/GSC variants and changed vertex/index byte order: https://rockraidersunited.com/topic/5644-tt-games-explorer/page/3/

## TSH v4

Community TSH documentation identifies NuTextureSheet v4 as introduced with LEGO Batman 3. The current Porting Studio reader supports the documented v4/v5 table and embedded conventional DDS atlas extraction, and the crop workflow exports atlas regions while retaining UV/trim/name-hash metadata.

The surrounding resource header is not fully interpreted, and TSH repacking is not implemented. Extracting a DDS atlas or PNG crop is not equivalent to producing a target-ready Xbox 360 texture sheet.

Reference: https://ttmodding.com/fileformats/tsh.html

## GHG/GSC model conversion status

Public community tooling and research identify versioned MESH sections in TT Games GHG/GSC resources; one DX11 extraction tool dispatches MESH version 0xAF among other versions. A community report describes changes to vertex/index byte order in the DX11 model variant. These findings are useful reverse-engineering leads, not a normative binary specification.

This repository now has separate experimental structural readers for legacy DX11 and NXG MESH 0xAF, but neither is retail-sample-verified and neither creates AssetScene geometry. It still has no validated DX11 GHG/GSC geometry importer, NXG GHG/GSC writer, or game-runtime registration path. The OBJ, GLB and PSMB interchange bridges do not close that gap. Do not label a converted OBJ/GLB/PSMB asset as a Batman 3 native model.

Reference leads:
- DX11 GHG/GSC community extraction-tool source (used as research only; no code copied): https://github.com/AlubJ/TTGames-Extraction-Tools
- GHG structure notes: https://github.com/xMcacutt/TTgames-GHG-Documentation
- NXG GHG/GSC format notes: https://github.com/JaanDev/lego-tt-nxg-formats

## Required evidence before native conversion

1. Obtain legally owned, matching PS4 and Xbox 360 retail samples of the same model, animation and texture-sheet assets.
2. Record the exact source file names, resource versions, hashes, byte order, vertex/index layouts, skeleton bindings and material/texture references.
3. Validate a bounded DX11 GHG/GSC reader against the PS4 sample and a separate NXG reader/writer against the Xbox 360 sample.
4. Preserve animation-family identity and determine its byte order from the files rather than inheriting the platform default.
5. Repack TSH only after the complete target resource header, atlas placement, crop metadata and runtime registration rules are evidenced.
6. Validate the output in the target game or a trustworthy target-runtime loader.

Until those steps are completed, the platform asset-family mappings are research hypotheses, not a conversion certificate.


## GHG/GSC marker inventory now available

The desktop toolbar now exposes **Inspect TT GHG/GSC**. Its bounded inventory reader accepts .GHG/.GSC inputs up to 512 MiB, hashes the exact bytes read, and reports offsets and big-endian version words for candidate reversed RESH (HSER), MESH (HSEM), TXGH (HGXT), IVL5 (5LVI) and 02UN markers. It identifies MESH versions present in the community extraction-tool version list, including 0xAF, while leaving TXGH/IVL5 version knowledge unasserted.

This is deliberately a marker/version scan, not a chunk parser. It does not validate resource pointers or chunk lengths, decode vertex/index buffers, reconstruct skeletons, or produce AssetScene geometry. A marker inside opaque payload bytes can be a false positive. The output is a research inventory to guide the next parser, not a model conversion result.

The new window and synthetic marker/truncation tests passed Windows CI on commit 9d8deafc. Retail PS4 and Xbox 360 samples are still required before treating any offsets or version layouts as sample-verified.


## Expanded GHG/GSC candidate-marker inventory

The bounded inspector now also records candidate INFO, NTBL, BNDS, UMTL, LMDT, CPUS, DISP, TANB, ALA3, PORT, PINS, BSCB, OCCB, IVOL, HGOL, META and WMSH markers, including their following big-endian version words. These names and broad ordering come from JaanDev's community-researched GHG/GSC structure notes. They are reported as *candidate markers*, not parsed chunks: the inspector does not validate their order, lengths, nesting, pointers or payload semantics, and arbitrary payload bytes can still produce false positives.

Reference: https://github.com/JaanDev/lego-tt-nxg-formats/blob/main/GHG%2C%20GSC.md


The GHG/GSC inspector catalogs candidate INFO, NTBL, BNDS, UMTL, LMDT, CPUS, DISP, TANB, ALA3, PORT, PINS, BSCB, OCCB, IVOL, HGOL, META and WMSH markers. These are candidate signatures only, not validated chunk boundaries. All configured markers are now searched in one bounded pass through the input, with cancellation checks and a per-marker observation cap; candidate version words remain provisional until confirmed against retail files.


## DX11 MESH 0xAF follow-up research

See [TT_GAMES_DX11_MESH_AF_RESEARCH.md](TT_GAMES_DX11_MESH_AF_RESEARCH.md) for the community-decompiled DX11 reader's MESH 0xAF part/vertex-list layout, per-field mixed-endian observations, relative-position/animation caveats and safe parser requirements. This is reverse-engineering evidence only; it is not retail Batman 3 sample validation and no native model importer is implemented yet.


## Byte-order evidence correction (2026-12-20)

The first profile draft assigned little-endian to PS4 DX11 model data based on an over-interpretation of the forum discussion. That claim has been withdrawn. Direct inspection of the decompiled DX11 part-oriented 0xAF path shows big-endian structural fields and vertex float/half scalars, but 16-bit index values are read with host `BitConverter.ToUInt16` (little-endian on Windows/.NET). The separate NXG path reads vertex float/half scalars with host-little-endian methods and 16-bit indices with `BigEndianBitConverter`. Both tools use big-endian structural fields. These are community extractor behaviors, not a retail file specification. The PS4 DX11 and Xbox 360 NXG profiles therefore keep their byte-order confidence at the per-field hypothesis level until paired retail samples are examined.


## Bounded GHG metadata parsing

The GHG/GSC inspector now goes beyond signature inventory for two small metadata blocks described by the NXG-era community notes: INFO (version plus two length-prefixed UTF-8 strings, author/date) and NTBL (version plus a length-prefixed UTF-8 name table). The parser enforces a 4 MiB per-string limit, strict UTF-8 decoding and remaining-buffer checks. NTBL text is preserved verbatim; the delimiter/encoding of individual names is not specified by the reference notes, so the inspector does not split it into guessed entries. Candidate markers that do not satisfy these layouts are reported as warnings and are not treated as valid blocks. This is metadata-only parsing based on the community NXG format notes; it does not validate the outer RESH size, block ordering, MESH offsets or payload boundaries, and it is not retail Batman 3 sample verification.


The byte-order evidence must be separated by layout: the older DX11 part-oriented 0xAF reader uses big-endian vertex scalar reads and little-endian index reads; the NXG counterpart uses little-endian vertex scalar reads and big-endian index reads; the newer MIT TTGames Explorer Rebirth NuRenderMesh path uses little-endian BinaryReader methods for vertex scalars and explicitly leaves index decoding unfinished. The forum only reports that DX11 changed byte order relative to NXG. This supports per-field platform differences but does not establish a retail Batman 3 profile. See [DX11 MESH 0xAF research](TT_GAMES_DX11_MESH_AF_RESEARCH.md) and [legacy DX11/NXG part-layout research](TT_GAMES_DX11_MESH_AF_LEGACY_PART_LAYOUT_RESEARCH.md).


The format reference defines STR32 as a big-endian 32-bit byte length followed by that many string bytes, but does not define how the NTBL string separates individual names or specify a character encoding. The inspector therefore preserves the NTBL string as one value and does not infer NUL-separated entries. Strict UTF-8 decoding remains a conservative display constraint for the current metadata reader; non-UTF-8 retail samples will be surfaced as warnings rather than silently replaced.


## NuRenderMesh structural inspection

The GHG/GSC inspector now attempts a bounded structural summary for candidate MESH versions `>=0xAD` using the newer NuRenderMesh-style layout. It validates the preceding outer block extent, vertex/index array counts, DXTV descriptor types and raw payload ranges, then records draw metadata. It preserves vertex/index bytes by offset and length only; it does not decode them or construct geometry. This layout is a community-derived hypothesis and still needs exact Batman 3 retail samples.


The bounded metadata and NuRenderMesh structural-inspection changes passed Windows CI in [run #50563892930](https://github.com/00abdohesham00/application/actions/runs/50563892930) on commit `a8e04c53`. This was synthetic/focused test evidence, not a retail Batman 3 sample validation; the general regression step was skipped by branch policy.
