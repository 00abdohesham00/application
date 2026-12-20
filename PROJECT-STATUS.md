## 2026-12-20 — GHG/GSC metadata decoding now has an aggregate allocation budget

- The marker inventory already bounded each INFO/NTBL string and the number of candidate markers, but repeated false-positive NTBL markers could each reference a large in-file region. Added a shared **16 MiB aggregate decoded metadata-string budget** across INFO and NTBL parsing, in addition to the existing 4 MiB per-string/table cap.
- The budget is checked before allocating each decoded string. A candidate that would exceed the aggregate limit is skipped with a warning; already accepted metadata remains available.
- Added a focused synthetic GHG fixture with five 4 MiB NTBL regions. The test expects only four tables (16 MiB total) to be retained and verifies that the fifth is rejected with an aggregate-budget warning.
- This hardens bounded metadata inventory against memory amplification from overlapping/false-positive markers. It does not establish GHG/GSC chunk boundaries or retail layout compatibility.

## 2026-12-20 — Raw payload ZIPs are verified before publication

- The raw MESH payload exporter now reopens its completed temporary ZIP before replacing the destination. It rejects unexpected, duplicate, missing, directory and empty entries; checks that every payload length matches its inventoried source range; and recomputes SHA-256 for each payload. It drains the manifest and structure entries as well, exercising ZIP decompression/CRC validation before publication.
- Windows CI run [#50640756359](https://github.com/00abdohesham00/application/actions/runs/50640756359) passed at commit `4a44c49415da2d96612f3933865714caf4664d3d`: WPF Release build succeeded, **32 MESH focused checks passed / 0 failed**, and **147 scene-integration checks passed / 0 failed**.
- The general regression execution remains skipped on this development-branch push. This is archive-integrity verification for bounded raw ranges, not evidence that the experimental MESH 0xAF layouts match a retail game asset.

## 2026-12-20 — MESH 0xAF structural readers and payload exporters gained direct boundary coverage

- Expanded `TtGamesMeshAf.Tests` to **32 focused checks**. New synthetic binary fixtures now exercise both the legacy DX11 and NXG structural readers directly, including bounded record parsing, parsed payload offsets, NXG per-stream byte-offset handling, truncated records, reserved-field rejection and cancellation.
- Added multi-part OBJ point-cloud coverage proving point-element indices remain global across objects. Added raw-payload ZIP tests that compare exported DX11 vertex/index entries byte-for-byte with the source and verify source-fingerprint mismatch does not replace an existing archive.
- Windows CI run [#50640208740](https://github.com/00abdohesham00/application/actions/runs/50640208740) passed at commit `c0ca6bd7aaab897aa7289d0efcbf5ed5d6ace7ff`: **32 MESH checks passed / 0 failed**, **147 scene-integration checks passed / 0 failed**, WPF Release build and all enabled focused suites succeeded.
- The fixtures are synthetic and encode the current experimental parser layout; they verify implementation bounds and behavior, not the correctness of that layout against a retail LEGO Batman 3 GHG/GSC file. No game sample, topology/index-base proof, native Xbox 360 serialization or playable conversion is claimed. The workflow's general regression execution remains skipped on this development-branch push.

## 2026-12-20 — PSMB provenance now fingerprints the exact parsed source bytes

- The bounded PSMB reader now hashes bytes as they are consumed by the parser and records the exact source length on the parsed document. The AssetScene PSMB importer uses that same fingerprint and length for provenance instead of reopening the path after parsing, avoiding attribution of parsed geometry to a later file version.
- Added a scene-integration assertion for the parser-bound SHA-256 and source length. Windows CI run [#50638731494](https://github.com/00abdohesham00/application/actions/runs/50638731494) passed with `PortingStudio.SceneIntegration.Tests` at **147 passed / 0 failed**.
- SHA-256 is normalized to lowercase to match the repository's canonical `SafeIo` hash representation.

## 2026-12-20 — MESH 0xAF point-cloud exporter safety tests passed Windows CI

- Expanded `TtGamesMeshAf.Tests` from 11 to **19 focused checks**. Coverage now includes DX11 and NXG end-to-end position-only OBJ point-cloud export, source-hash verification, source/output identity rejection, mismatched inventory filename rejection, invalid output-extension rejection, cancellation, and preservation of an existing destination when no supported parts are available.
- The synthetic DX11 and NXG export tests verify decoded positions and OBJ `p` point elements, and assert that no `f` face records are emitted. Windows CI run [#50638731494](https://github.com/00abdohesham00/application/actions/runs/50638731494) passed: **19 passed / 0 failed**. WPF Release and all enabled focused suites passed; the general regression execution remains skipped by workflow policy.
- These remain synthetic integration tests, not retail GHG/GSC validation. The point cloud is a position diagnostic only; topology, index base, coordinate system, material/UV/skin data and Xbox 360-native serialization are unresolved.

## 2026-12-20 — Legacy MESH 0xAF face-index assumption audited against pinned extractor source

- Inspected the DX11 and NXG community OBJ exporter implementations at `AlubJ/TTGames-Extraction-Tools` commit `e878076477ac88c6b5efdd8aa4b34a587589e63c`.
- Both exporters emit one OBJ face per three selected indices, but the MESH 0xAF part record does not expose an explicit primitive-topology field in the inspected source model. The triangle-list behavior is therefore an exporter assumption, not independently established format metadata.
- The same exporter uses `indexValue - part.NumberVertices` for face output but `part.OffsetVertices + indexValue` for optional color lookup. The two expressions do not establish a consistent index-base rule.
- Recorded the exact source paths, expressions, and safe implementation decision in `docs/TT_GAMES_DX11_MESH_AF_LEGACY_PART_LAYOUT_RESEARCH.md`.
- Porting Studio continues to preserve raw indices and report candidate ranges without generating faces. No Batman 3 retail sample was used; no geometry conversion or playable output is claimed.

## 2026-12-20 — Position-only OBJ point-cloud export passed Windows CI

- Added an inspector action to export supported DX11/NXG MESH 0xAF part candidates as a Wavefront OBJ point cloud. It emits per-part `v` records and `p` point elements, with source/list/window metadata in comments.
- It verifies the source filename, length and SHA-256 against the inspected inventory; writes to a temporary file and atomically publishes only after completion; supports cancellation; bounds source size, part attempts and total exported vertices; and records unsupported/malformed part warnings.
- It deliberately emits **no faces**. Primitive topology, index-base convention, coordinate system, scale, materials, normals, UVs and skinning remain unresolved. This is a visual position diagnostic, not a playable mesh or Xbox 360 conversion.
- Windows CI run `50571442942` passed: WPF Release 0 warnings / 0 errors and `ObjAssetScene.Tests` 134/134, including point-cloud content, no-face, source-hash mismatch and cancellation checks. CoreAssetModel 138/138 and CoreBridge 17/17 also passed; all other configured focused suites passed. Full regression execution remains skipped by workflow policy.

## 2026-12-20 — Direct part-position window decoding passed Windows CI

- The part-data candidate builder now decodes only the requested vertex window directly from the source buffer instead of decoding the entire vertex list and allocating a second sliced array. It still validates the full list payload range, descriptor layout, part window and finite position values.
- Windows CI run `50571007736` passed with WPF Release 0 warnings / 0 errors and `ObjAssetScene.Tests` 131/131. The CoreAssetModel and CoreBridge suites passed 138/138 and 17/17 respectively; all other configured focused suites passed. General regression execution remains skipped by workflow policy.

## 2026-12-20 — DX11/NXG per-part data candidates passed Windows CI

- Added a bounded candidate builder that resolves exactly one position-semantic vertex list referenced by each part, decodes the supported `vec3float` position stream, slices the part's declared vertex window, and joins it with the validated raw 16-bit index draw window.
- DX11 uses the part vertex offset; NXG uses the resolved per-list effective vertex offset. Multiple or missing position streams are rejected rather than guessed.
- Candidates explicitly retain unresolved primitive topology, index-base convention and coordinate system. No faces, normals, UVs, skinning, material binding or native resources are generated.
- Windows CI run `50570612029` passed: `ObjAssetScene.Tests` 131/131, CoreAssetModel 138/138, CoreBridge 17/17, WPF Release 0 warnings / 0 errors; all other configured focused suites passed. Full regression execution remains skipped by branch workflow policy.

## 2026-12-20 — Per-part index-window extraction passed Windows CI

- Windows CI run `50570240688` passed after adding bounded DX11/NXG part index-window extraction. `ObjAssetScene.Tests` increased to 128 passed / 0 failed; the three new checks verify nonzero draw-range slicing for both layouts and rejection of an out-of-range part window.
- WPF Release remained 0 warnings / 0 errors. Core asset-model tests passed 138/138 and core scene bridge tests passed 17/17. Full regression execution remained skipped by branch workflow policy.

## 2026-12-20 — Per-part raw index-window extraction

- Extended the DX11/NXG index decoder to resolve each part's referenced index-list ID and slice its declared `IndexOffset` / `IndexCount` window directly from the validated source range.
- The result retains `VertexOffset` / `PartVertexOffset` as an un-applied hint alongside the raw values. Missing references and out-of-range draw windows are rejected; no topology, restart-index, or base-vertex interpretation is introduced.
- Added synthetic tests for nonzero DX11/NXG part windows and out-of-range rejection. This is still a draw-range extraction primitive, not triangle generation.

## 2026-12-20 — Raw-payload archive stream-lifetime fix and successful CI

- The first Windows run reached the new raw-payload tests and exposed that the previous ZIP entry stream remained open when the next entry was created. Replaced method-scope using declarations with explicit nested disposal scopes for every payload entry and the manifest stream.
- Windows CI run `50569701045` passed after the fix. The OBJ AssetScene adapter suite passed 125/125, including all raw archive and source-endian decoder checks. WPF Release reported 0 warnings and 0 errors. Full regression execution remains skipped by workflow policy.

## 2026-12-20 — Experimental source-endian 16-bit index decoding

- Added a bounded decoder for raw 16-bit index values: legacy DX11 follows the inspected Windows `BitConverter.ToUInt16` path (little-endian), and NXG follows `BigEndianBitConverter.ToUInt16` (big-endian).
- It validates exact two-byte-per-index payload ranges, caps allocations and supports cancellation. Synthetic tests preserve and verify the raw `0xFFFF` sentinel value.
- **Not complete:** no triangle-list/strip decision, restart-index handling, index-base or base-vertex interpretation, submesh construction, or retail sample validation. The inconsistent base expressions in the historical OBJ exporters remain a blocker to safe face generation.

## 2026-12-20 — Experimental DX11/NXG position-only decoder

- Added a bounded decoder for the validated MESH 0xAF position semantic (ID 0) with `vec3float` type (ID 3). Legacy DX11 uses little-endian float reads matching the Windows community extractor; NXG uses big-endian float reads matching its `BigEndianBitConverter` path.
- The decoder honors each descriptor byte offset and vertex stride, checks exact payload lengths/ranges, rejects non-finite coordinates and unsupported half-float position declarations, and propagates cancellation.
- Added synthetic tests for both byte orders, nonzero source/attribute offsets, unsupported types, inconsistent payload lengths and cancellation.
- **Not a mesh importer:** no index decoding, topology/base-vertex resolution, normals/tangents/UVs/skinning, coordinate-system inference, material assignment or native Xbox 360 resource generation. Source coordinates are retained without conversion. Retail Batman 3 validation remains outstanding.

## 2026-12-20 — Verified raw TT Games MESH payload archive

- Added a ZIP exporter for raw NuRenderMesh vertex/index buffers, legacy DX11 vertex/index lists, NXG vertex/index lists, and parsed relative-position regions. The exporter copies exact source byte ranges and records each payload's source offset, length and SHA-256 in `manifest.json`.
- The source is reopened read-only and its size/SHA-256 are checked against the inventory before export and again after copying. Every range is checked against the hashed source, output paths reject reparse points, total output is capped at 512 MiB / 100,000 entries, and the ZIP is published atomically only after successful completion.
- Added an inspector action to export the archive, plus tests for exact DX11/NXG/relative-region bytes, source-hash mismatch, out-of-range payload rejection and cancellation.
- This is a raw forensic export only. It does not infer topology, apply index-base rules, perform coordinate conversion, or produce Xbox 360 resources. Windows CI passed on `99cadf77`; the exact-byte export, changed-source rejection, out-of-range rejection and cancellation tests all passed.

## 2026-12-20 — Correct platform-specific MESH 0xAF vertex-list cursors

- Compared the exact inherited `GetVertexListReference` and `ReadVertexList` implementations in both community extractors. DX11 consumes an additional 4-byte word after the vertex count, then an 8-byte body prefix and a 6-byte descriptor trailer. NXG reads the descriptor count immediately after the vertex count and has no six-byte descriptor trailer; its next word is the per-list byte offset.
- Corrected the DX11 and NXG readers independently and rebuilt their synthetic vertex-list fixtures to match the respective source implementations. This fixes cursor alignment before raw vertex payload ranges and later part records.
- The changes remain source-derived, synthetic-fixture verified only; retail GHG/GSC validation and actual vertex decoding are still outstanding.

## 2026-12-20 — Correct DX11 MESH 0xAF relative-position cursor

- Re-read the exact `MESHAF.ReadRelativePositionList` override after distinguishing it from the inherited `MESH2E` implementation. The DX11 0xAF override has its own empty-record layout; it does not use the inherited 5-byte preamble sequence. It advances one additional 4-byte word after the table terminator before each list's record count.
- Corrected the bounded DX11 reader to consume the override's complete empty-record sequence: position byte length/data, tuple count/data, trailing unknown-value count/data, and final trailer. Both count fields are bounded, and all byte extents remain cursor-checked.
- Expanded synthetic fixtures for empty records, non-empty vector records, tuple arrays, and trailing unknown-value arrays, including a rejection test for an oversized trailing count. Updated the format research note to explain why the 0xAF override must take precedence over the older inherited implementation.
- These are source-derived structural tests only; no retail Batman 3 file has been parsed, and the reader still does not decode geometry or animation semantics.

## 2026-12-20 — Correct DX11-to-NXG per-field byte-order profile

- Directly compared the decompiled DX11 and NXG MESH 0xAF readers. Both use big-endian structural fields. The inspected DX11 path reads float vectors and 16-bit indices through host-little-endian BitConverter methods; its half conversion is delegated to an unavailable helper DLL. The NXG path reads float/half vectors and 16-bit indices through BigEndianBitConverter.
- The NXG path also carries per-vertex-list offsets and uses a different relative-position record layout. These differences require separate source and target readers/writers; the DX11 reader must not be reused as an NXG writer.
- Corrected `Profiles.cs`: PS4 model byte order remains unknown at profile level pending retail verification; the legacy DX11 tool reads float vectors and 16-bit indices as little-endian, while its half helper is unresolved, and the newer NuRenderMesh path reads float/half scalars as little-endian but leaves index decoding unfinished. The Xbox 360 NXG model profile records big-endian float/half vectors and 16-bit indices as a community-tool hypothesis. Added profile regression assertions.
- Research sources and limitations are documented in `docs/TT_GAMES_DX11_MESH_AF_LEGACY_PART_LAYOUT_RESEARCH.md` and `docs/TT_GAMES_LB3_ASSET_FAMILY_RESEARCH.md`. No paired Batman 3 retail samples have verified these byte-order behaviors.

## 2026-12-20 — Bounded legacy DX11 MESH 0xAF structural reader and inspector integration

- Added a separate opt-in `TtGamesDx11MeshAfReader`; it remains distinct from the newer NuRenderMesh-style reader because community implementations describe overlapping MESH versions with different structures.
- The reader inventories new vertex/index list definitions and backward references, models the legacy shared reference counter (default initial value 5 and positive signed-16-bit ID bounds), records raw payload offsets/lengths, validates part draw ranges against referenced list counts, and traverses relative-position records with bounded sentinel scanning, aggregate count/extent limits and cancellation checks. Direct input is capped at 512 MiB and aggregate vertex-list slots at one million.
- The GHG/GSC inspector now exposes separate explicit checkboxes for NuRenderMesh-style, legacy DX11 and NXG MESH 0xAF parsing. All are disabled by default. Automatic NuRenderMesh parsing remains active for >=0xAD versions except ambiguous 0xAF, which now requires explicit selection. Checkbox state is captured on the UI thread before background work.
- Synthetic DX11 tests cover new list definitions, shared references across parts, draw-range/payload metadata, missing/forward and out-of-range signed-16-bit references, invalid draw ranges, truncated input, empty and non-empty relative-position records and opt-in inventory integration. Each selected MESH 0xAF parser caps its candidate attempts at 64 per file.
- No vertex/index values or animation frames are decoded. The parser does not establish the complete enclosing chunk boundary and has not been validated against a retail Batman 3 sample.
- **Windows CI:** [run #50567709134](https://github.com/00abdohesham00/application/actions/runs/50567709134) passed on commit d92971b8. WPF Release build: 0 warnings, 0 errors; ObjAssetScene.Tests: 109 passed; CoreAssetModel.Tests: 138 passed; CoreBridge.Tests: 17 passed; prepared-package skeletal integration: 170 passed; Xbox 360 vertex streams: 41 passed; semantic validation: 28 passed; shader generation: 33 passed; Xenos DDS tiler: 121 passed; source cancellation: 11 passed; Core tests: 12 passed. The general regression step was skipped by the workflow trigger policy. No retail Batman 3 sample was used.

## 2026-12-20 — Separate NXG MESH 0xAF structural reader

- Added `TtGamesNxgMeshAfReader` as a target-side structural path independent of the DX11 parser. It inventories new list definitions and backward references, preserves each vertex-list byte offset, derives effective per-stream vertex offsets from the descriptor stride when the part-level offset is zero, validates index/vertex draw ranges, and traverses the NXG-specific relative-position records with bounded reads.
- Added synthetic tests for shared vertex/index references, per-stream offset derivation and alignment rejection, the NXG relative-position layout, cancellation, and explicit opt-in inventory integration.
- The inspector's NXG checkbox is separate from the DX11 and NuRenderMesh checkboxes. All three are disabled by default for MESH 0xAF. The NXG reader is not a writer and does not decode payload values or construct AssetScene geometry.
- No retail Xbox 360 Batman 3 sample has validated the target layout, byte order, per-stream offset conventions or relative-position records. The parsed end offset is not proof of the complete enclosing MESH block boundary.
- Cross-checked the legacy OBJ exporters: they iterate the selected index-list slice but use inconsistent bases for face indices (`index - NumberVertices`) versus color lookup (`OffsetVertices + index`). The structural readers intentionally preserve raw index bytes rather than copying this unverified formula. Semantic IDs and descriptor type names are now exposed in diagnostic metadata; the research note records the historical decoder's discarded tangent, UV2, skinning and lighting attributes.
- **Verification:** Windows CI run `50571442942` passed on code commit `fb7a75c1`, including the point-cloud OBJ exporter and inspector UI action. WPF Release and all configured focused build steps reported 0 warnings / 0 errors; `ObjAssetScene.Tests` passed 134/134, `PortingStudio.CoreAssetModel.Tests` passed 138/138, and `PortingStudio.CoreBridge.Tests` passed 17/17. The other configured focused suites also passed. The general regression execution was explicitly skipped by the branch workflow policy. Earlier run `50569426149` exposed an open ZIP-entry stream lifetime bug; the exporter now disposes each payload entry before creating the next, and run `50569701045` verified the correction.

## 2026-12-20 — Correct legacy DX11 MESH 0xAF byte-order cross-check

- Inspected the decompiled ExtractDx11MESH inheritance chain rather than relying only on the tool's top-level reader. The legacy 0xAF path reads structural fields as big-endian, float vectors and 16-bit index values with host BitConverter methods (little-endian on Windows/.NET), and half vectors through Half.ToHalf in an unavailable helper DLL (byte order unresolved).
- Corrected the earlier broad byte-order statement in `docs/TT_GAMES_DX11_MESH_AF_RESEARCH.md` and recorded the exact cursor/reference-counter details in `docs/TT_GAMES_DX11_MESH_AF_LEGACY_PART_LAYOUT_RESEARCH.md`.
- The old tool initializes its shared reference counter to 5; per-part and relative-position records also advance it. Its relative-position sentinel scan is unbounded and must not be copied as-is.
- This is reverse-engineering evidence from decompiled community tooling, not validation against a retail Batman 3 PS4 sample. No production decoder or geometry conversion is claimed. Documentation-only CI has not yet been observed.

## 2026-12-20 — Separate legacy DX11 MESH 0xAF part-layout research

- Cross-checked the older decompiled ExtractDx11MESH path against the newer TTGames Explorer Rebirth NuRenderMesh reader and documented why they must remain separate despite overlapping version coverage.
- Recorded the legacy part-oriented evidence: per-part vertex-list definitions and references, shared index-list IDs, draw-range fields, multiple vertex streams, and relative-position lists reported as animation-related.
- Added an explicit preservation requirement for relative-position data and a staged parser plan covering bounded ID tables, reference validation, draw-range semantics, index width/byte order, and eventual AssetScene construction.
- The public sample log is for HEAD_DILOPOSAURUS_DX11, not a Batman 3 retail sample. No legacy geometry parser or byte-order rule is claimed. The two community implementations still disagree about vertex/index payload decoding.
- Research note: `docs/TT_GAMES_DX11_MESH_AF_LEGACY_PART_LAYOUT_RESEARCH.md`. This is a research/documentation checkpoint; Windows CI has not yet run for this commit.

## 2026-12-20 — TT Games inventory and batch-output identity hardening

- Added a read-only GHG/GSC marker/version inventory reader and WPF inspection window. It accepts one .GHG/.GSC file up to 512 MiB, records candidate reversed RESH/MESH/TXGH/IVL5 offsets and 02UN version words, hashes the exact bytes read, and supports cancellation. It does not parse chunk boundaries or decode geometry.
- Added Batman 3 per-asset-family research that keeps PS4 DX11 model hypotheses separate from Xbox 360 NXG model hypotheses and leaves animation byte order unknown until retail samples establish it.
- RGBA8 and BC output filenames now include a deterministic hash of the source scene's relative path, preventing sanitized nested paths or identical scene bytes at different locations from colliding. Regression tests cover both batch types.
- **Windows CI:** [run #50560511230](https://github.com/00abdohesham00/application/actions/runs/50560511230) passed the WPF Release build (0 warnings, 0 errors), ObjAssetScene.Tests (62 passed, 0 failed), prepared-package skeletal integration (170 passed, 0 failed), core asset-model (137 passed, 0 failed), core bridge (17 passed, 0 failed), Xenos DDS tiler (121 passed, 0 failed), semantic validation (28 passed, 0 failed), shader generation (33 passed, 0 failed), vertex-stream (41 passed, 0 failed), source-asset cancellation (11 passed, 0 failed), and core tests (12 passed, 0 failed). The full regression step was skipped by the workflow's current trigger policy.

## 2026-12-20 — End-to-end BC1/BC2/BC3/BC5 batch regression coverage

- Added prepared-package fixtures for all four supported BC block formats, each with a four-level mip chain, selected endian mode, tiled payload and schema-v1 resource-layout sidecar.
- The batch verifier independently replays all four formats and rejects payload changes, descriptor package-hash tampering, altered source inventory counters and unreported output files.
- Corrected the test fixtures so their AssetScene material references and stored lowercase descriptor hashes match the production schema.
- **Windows CI:** [run #50558508945](https://github.com/00abdohesham00/application/actions/runs/50558508945) passed the WPF Release build (0 warnings, 0 errors), ObjAssetScene.Tests (56 passed, 0 failed), prepared-package skeletal integration (170 passed, 0 failed), core asset-model (134 passed, 0 failed), core bridge (17 passed, 0 failed), Xenos DDS tiler (121 passed, 0 failed), semantic validation (28 passed, 0 failed), shader generation (33 passed, 0 failed), vertex-stream (41 passed, 0 failed), and source-asset cancellation (11 passed, 0 failed). The workflow's full regression step remains skipped by its current trigger policy.

## 2026-12-20 — AssetScene BC texture batch and WPF integration

- Added a separate prepared-package batch workflow for linear 2D BC1, BC2, BC3 and BC5 AssetScene textures. Each explicit mip level is endian-adjusted, tiled with block-aware pitch and page alignment, independently untile/read-back verified, and recorded with its own offset, length and SHA-256.
- The batch emits .bc.xenos intermediates plus schema-v1 .layout.json sidecars. Its verifier revalidates source scenes and texture inventory, strictly parses the report, checks package and per-mip hashes, re-encodes deterministically, and reconciles the exact output files.
- Integrated BC conversion into the prepared-package geometry pipeline and added a standalone WPF entry point with explicit endian selection, converted/skipped counts, output size and skip reasons. Pipeline rollback removes both RGBA8 and BC output directories if a later stage fails.
- Extended readiness auditing to discover BC descriptors, reject orphaned BC payloads and include their address/guest-storage findings. Existing RGBA8/BGRA8 AssetScene texture conversion remains a separate batch.
- **Scope limit:** only linear non-array 2D BC1/2/3/5 and RGBA8/BGRA8 intermediates are supported. BC6H/BC7, arrays, cubemaps, volumes, packed mip-tail serialization, native XPR/XG containers and game-runtime compatibility are not implemented.
- **Windows CI:** [run #50558508945](https://github.com/00abdohesham00/application/actions/runs/50558508945) passed the WPF Release build (0 warnings, 0 errors) and all configured focused suites, including ObjAssetScene.Tests (56 passed), core asset-model (134 passed), core bridge (17 passed), Xenos DDS tiler (121 passed), semantic validation (28 passed), shader generation (33 passed), vertex-stream (41 passed), and source-asset cancellation (11 passed). The workflow's full regression step was skipped by its current trigger policy.

## 2026-12-20 — BC Xenos orphan-payload regression coverage

- Added a readiness-audit regression proving a `.bc.xenos` payload without its required layout descriptor is reported as a failure, while a valid BC1 multi-mip package and descriptor are accepted.
- The readiness audit now recognizes both valid and orphaned BC Xenos package names alongside existing RGBA8 and DDS Xenos intermediates.

## 2026-12-20 — BC Xenos packages included in readiness auditing

- Extended the prepared-package readiness auditor to discover `.bc.xenos` tiled payloads and their `.bc.xenos.layout.json` descriptors, then run the same package-hash, subresource, address-extent and guest-storage checks used for other Xenos intermediates.
- Added a regression fixture that writes a BC1 multi-mip package and confirms the aggregate readiness audit discovers and verifies its descriptor.
- This was an earlier checkpoint; it was superseded later on 2026-12-20 by the prepared-package BC batch and standalone WPF action. Native XPR/XG output remains unsupported.

## 2026-12-20 — AssetScene BC resource-layout descriptors

- Added schema-v1 resource-layout sidecar generation for AssetScene BC1/BC2/BC3/BC5 tiled mip chains, including format-specific block geometry, exact per-mip ranges, package identity and per-mip SHA-256 verification.
- Regression tests now generate and parse descriptors for all four BC formats after compressed mip tiling and read-back verification.
- This was an earlier checkpoint; the encoder and descriptor writer were later integrated into a separate prepared-package BC batch and WPF action. They still do not generate native XPR/XG containers. CI verification is pending.

## 2026-12-20 — AssetScene compressed BC texture encoding foundation

- Added a dedicated AssetScene encoder for linear BC1, BC2, BC3 and BC5 2D textures, including explicit mip chains.
- The encoder validates block geometry, exact contiguous mip ranges, dimensions, source-size limits and caller-selected endian mode; each mip is tiled independently, page-aligned, hashed and untile/read-back verified.
- Added regression fixtures covering all four BC formats, full mip chains, malformed/gapped source ranges and cancellation.
- This was an earlier encoder-only checkpoint. The later prepared-package BC batch, descriptor writer and WPF integration are documented above; native XPR/XG serialization remains unsupported.

## 2026-12-20 — Strict Xenos batch-report parsing and bounded inventories

- Xenos batch verification now rejects duplicate JSON property names, unknown report fields, trailing commas and comments instead of silently accepting ambiguous or schema-drifted reports.
- Report verification enforces the same scene/texture inventory limits as conversion and requires the report to be stored at its canonical output path.
- Added regression coverage for duplicate properties, unknown fields, and a report copied outside the canonical output directory.
- These are integrity and input-hardening improvements to the intermediate tiled-surface workflow; they do not add native XPR/XG serialization. Windows CI remains unverified for this checkpoint.

## 2026-12-20 — Bounded-memory AssetScene Xenos package verification

- Changed prepared-package verification to hash tiled payloads and individual mip byte ranges through fixed-size streaming buffers rather than allocating a second full payload array and a temporary array for every mip.
- Deterministic re-encoding is now compared against the published payload incrementally, avoiding a second full-size copy while retaining byte-for-byte verification.
- Tightened exact output inventory reconciliation to reject any unreported file or directory in the published output folder, not only extra files matching known texture suffixes.
- Added a regression fixture for an unexpected file in the output directory. Windows CI for this checkpoint is pending; no pull requested.

## 2026-12-20 — AssetScene mip-chain dimension bounds

- The AssetScene Xenos encoder now rejects explicit mip levels beyond the mathematically possible chain for the texture dimensions (for example, repeated 1x1 levels).
- Added a regression fixture with a third mip level on a 2x2 texture and confirmed the expected rejection path in the test suite.
- Prepared-package replay verification now also runs the full AssetScene structural validator before selecting and re-encoding a reported texture, rejecting invalid source scenes rather than relying on a successful texture lookup alone.

## 2026-12-20 — AssetScene Xenos verification path safety

- The prepared-package AssetScene Xenos verifier now rejects filesystem reparse points along the package root, report, source scene, tiled payload, and descriptor paths before reading them.
- This closes a lexical-path containment gap where an otherwise safe relative path could resolve through a symlink outside the prepared package.
- Combined with descriptor sidecar inventory reconciliation and per-mip SHA-256 verification, the verification stage now checks both artifact identity and filesystem path integrity. CI remains pending.

## 2026-12-20 — Per-mip descriptor hash verification

- Hardened AssetScene Xenos resource descriptor creation to verify every supplied mip SHA-256 against its exact byte range while streaming the payload once. The whole-package hash and each per-mip hash are checked in the same bounded-memory pass.
- Added a regression test proving that a valid whole-package hash cannot mask an incorrect per-mip hash in the descriptor input.
- Hardened prepared-package report parsing against null mip entries and made the descriptor-tampering test restore its fixture even if verification throws.
- Added coverage for missing and unexpected resource-layout sidecars. CI verification is pending.

## 2026-12-20 — AssetScene Xenos descriptor sidecar verification

- Extended prepared-package AssetScene Xenos verification to require each generated `.rgba8.xenos.layout.json` sidecar and parse it through the strict Xenos resource-layout reader.
- The verifier now reconciles descriptor dimensions, format, endian mode, mip range, package SHA-256, and every subresource byte range/pitch against the independently re-encoded mip report.
- Exact output inventory reconciliation now includes both tiled payloads and their layout sidecars, so missing, extra, or altered descriptors invalidate the package report.
- Added a regression case that tampers with a generated descriptor and confirms verification rejects it. CI verification is pending; this descriptor remains a structural intermediate and does not claim native XPR/XG compatibility.

## 2026-12-20 — Strict AssetScene mip payload coverage

- Tightened the AssetScene Xenos texture encoder's source mip validation: each mip must begin exactly at the previous mip's end, and the final mip must end exactly at the embedded texture payload boundary.
- Gaps between mip descriptors and unreferenced trailing bytes are rejected instead of being silently ignored during conversion. This makes the encoder's tightly-packed source-payload contract match its validation message and avoids accepting ambiguous source bytes.
- This is a validation hardening change to the neutral RGBA8/BGRA8 Xenos-tiled intermediate path. It does not add native XPR/XG serialization or claim runtime compatibility. Regression and Windows CI verification are pending.

## 2026-12-20 — Packed Xenos mip-tail plan integrity

- Hardened Xbox360PackedMipTailExtentCalculator to independently regenerate the expected packed mip coordinates from the plan's dimension, size, format and maximum mip.
- The calculator now requires a complete, contiguous, ordered chain and exact agreement for each packed/unpacked flag and X/Y/Z block offset before calculating the conservative tiled-address upper bound.
- Missing mip levels, duplicate identities, reordered entries and tampered offsets are returned as not-assessable findings rather than silently producing a potentially understated packed-tail extent.
- Added regression checks for altered packed coordinates and incomplete chains, while retaining the existing 2D/3D extent, storage-budget and cancellation coverage.
- Packed-tail schema acceptance and native serialization remain intentionally disabled. The result is a validated Xenia-reference address upper bound, not an exact allocation size or native XPR/XG output. CI verification is pending.
## 2026-12-20 — AssetScene Xenos explicit mip-chain conversion

- Extended the AssetScene Xenos encoder from base-level-only output to 1–16 explicit linear RGBA8/BGRA8 2D mip levels. Each level is normalized to RGBA8, tiled independently with a 32-pixel-aligned pitch, and independently untile/read-back verified.
- The combined intermediate records per-mip level, dimensions, pitch, offset, length and SHA-256. The prepared-package report is now schema v2 and the readiness auditor validates each mip range/hash before deterministic full-chain re-encoding and exact output-inventory reconciliation.
- Source mip descriptors are checked for expected halved dimensions, exact pixel byte lengths, non-overlapping ranges and in-bounds payloads. Compressed textures, non-linear layouts, arrays, cubemaps and volumes remain explicit skips. The prepared-package batch is also bounded to 256 scenes, 4,096 textures and 2 GiB aggregate tiled output (512 MiB per texture).
- Added regression checks for two-level conversion, per-mip offsets and dimensions, deterministic repeated output, and rejection of overlapping mip source ranges.
- These remain concatenated Xenos-tiled surface intermediates, not native XPR/XG resources or packed GPU mip tails. Runtime compatibility is not claimed. Windows CI verification for this checkpoint is pending.

## 2026-12-20 — OBJ diffuse texture aggregate memory limits

- Added a 64-unique-texture cap and a 256 MiB aggregate decoded-payload budget to OBJ/MTL-to-AssetScene import, on top of existing per-image source-size, pixel-count and decoded-size limits.
- Repeated references to a texture path remain deduplicated. When the count or aggregate budget is reached, additional texture bindings are omitted with explicit per-material warnings rather than risking unbounded scene memory.
- Added a regression fixture with 65 distinct MTL diffuse image references and checks that the 64-texture limit is enforced and disclosed.
- This safety extension does not change the supported image formats or claim native game texture compatibility. **Windows CI:** run [#50551733098](https://github.com/00abdohesham00/application/actions/runs/50551733098) passed all 37 workflow steps with zero failures; WPF build reported 0 warnings and 0 errors, and ObjAssetScene.Tests reported 34 passed / 0 failed.

## 2026-12-20 — Prepared-package AssetScene Xenos texture batch integration

- Added a prepared-package batch stage that converts embedded single-level linear AssetScene RGBA8/BGRA8 2D textures into Xenos-tiled RGBA8 surface payloads.
- The unified geometry pipeline now runs this stage immediately after OBJ/MTL-to-AssetScene import. The desktop workflow asks for an explicit endian mode and displays converted/skipped counts and output bytes.
- Pitch is padded to a 32-pixel boundary. Every output records its source AssetScene hash, texture identity, source payload hash, explicit pitch/endian settings, output path, output length and output SHA-256.
- Added independent report verification that reloads source scenes, checks exact source/output hashes and metadata, regenerates tiled bytes and reconciles the exact output file inventory and aggregate byte total. The package readiness auditor now includes this report.
- Unsupported texture kinds, compressed formats, non-linear layouts and multi-mip textures are recorded as skipped; no format guessing or silent flattening is performed.
- Expanded prepared-package integration tests to check pipeline output, deterministic re-encoding, readiness reconciliation and tampered-payload detection.
- Output remains a Xenos-tiled intermediate surface, not native XPR/XG metadata or proof of game runtime compatibility. **Windows CI:** run [#50550804973](https://github.com/00abdohesham00/application/actions/runs/50550804973) passed all 37 workflow steps with zero failures; WPF build reported 0 warnings and 0 errors, and ObjAssetScene.Tests reported 33 passed / 0 failed.

## 2026-12-20 — Verified AssetScene texture → Xenos RGBA8 surface conversion

- Added `AssetSceneXenosTextureEncoder` to convert embedded linear RGBA8/BGRA8 AssetScene 2D textures into the existing Xenos tiled-surface intermediate.
- Requires explicit caller-selected pitch and endian mode. BGRA8 is channel-reordered to RGBA8 before the existing endian/tiling encoder is used.
- Validates source kind, format, linear layout, dimensions, exact byte count, single-level mip descriptor and pitch alignment. Unsupported compressed, non-linear, array, volume, cubemap and multi-mip cases are rejected explicitly.
- Independently untile-reads the generated output and compares the restored logical pixel bytes against the normalized source. Returns SHA-256 identities for source payload and tiled output plus explicit limitations.
- Added focused OBJ AssetScene regression checks for successful embedded-texture conversion, output digest/metadata, unsupported compressed formats, mismatched mip descriptors, invalid pitch and cancellation.
- The result is an in-memory Xenos-tiled surface intermediate, not a native XPR/XG resource, game-specific texture layout, packed mip chain or proof of runtime compatibility. Windows CI verification is pending for this checkpoint.

## 2026-12-19 — OBJ/MTL AssetScene adapter and desktop export action (Windows CI passed)

**Code checkpoint:** `97c1c291b67809700f8c2e1ca436cb2224594b75`  
**Windows push CI:** [run #4146 — passed](https://github.com/00abdohesham00/application/actions/runs/50535946847)

- Added `ObjAssetSceneAdapter` over the existing bounded `ObjMeshLoader` and `ObjMaterialLoader`. Each OBJ material part becomes a validated MeshAsset with typed position, normal, UV and tangent streams, UInt32 triangle indices and a material reference when its MTL definition is available.
- Preserves MTL ambient/diffuse/specular colors, shininess, opacity, illumination model and halo dissolve factor as named material parameters. The caller must provide a coordinate convention; the desktop action explicitly asks the user to confirm right-handed, +Y-up, +Z-forward, 1 m/unit before proceeding.
- Diffuse image paths are not embedded as textures, two-sided behavior is not declared by MTL, and MTL library file hashes are not currently exposed by ObjMeshData. These are explicit provenance losses/warnings, not fabricated texture assets.
- Added **Export OBJ AssetScene** and cancellation actions. Output is written to a temporary sibling file, read back through the strict AssetScene JSON reader, validated, and only then published.
- **Verification:** Windows WPF Release build passed with **0 warnings and 0 errors**. OBJ AssetScene suite: **11 passed, 0 failed**; core bridge: **17 passed, 0 failed**; rich asset model: **110 passed, 0 failed**; all other configured focused suites passed, including skeletal GLB import (**0 failures**). Full regression was skipped by feature-branch CI policy.
- This adds OBJ/MTL-to-neutral-AssetScene import only; it does not decode proprietary PS4 assets or serialize native Xbox 360 game resources.

## 2026-12-19 — Desktop GLB AssetScene export action (Windows CI passed)

**Code checkpoint:** `7ab125c81ed48a34ca80e333e2b03178b0031204`  
**Windows push CI:** [run #4136 — passed](https://github.com/00abdohesham00/application/actions/runs/50535111117)

- Added **Export GLB AssetScene** to the existing skeletal-tools toolbar, with a matching cancellation action.
- The desktop workflow runs the GLB skeletal adapter off the UI thread, serializes strict `assetscene.v1.json` into a temporary sibling file, reads it back, validates it, and only then publishes the selected destination. Cancellation/failure cleans temporary output and leaves the GLB source unchanged.
- The summary reports mesh/vertex/triangle/stream/material/joint/animation counts and discloses the binding-only material and local-bind-TRS limitations.
- **Verification:** Windows WPF Release build passed with **0 warnings and 0 errors**. Core foundation (12), rich asset model (110), scene bridge (17), and all configured focused suites passed; the skeletal GLB suite reported **0 failures**. Full regression was skipped by feature-branch CI policy.
- This is a desktop entry point to a neutral interchange model, not native Xbox 360 serialization or proof of a playable game conversion.

## 2026-12-19 — GLB skeletal import adapter into AssetScene (adapter CI passed; desktop action pending)

**Adapter checkpoint:** `85cea77754ccde474788cb5792cef4dde21787d9`  
**Windows CI:** [run #4134 — passed](https://github.com/00abdohesham00/application/actions/runs/50534894897)

- Added a WPF-to-core adapter that runs the existing bounded `GlbSkeletalInterchangeImporter` and maps its validated result into the shared `AssetScene` model.
- Preserves typed POSITION/NORMAL/TANGENT/TEXCOORD streams, up to eight skin influences across typed index/weight streams, 32-bit triangle indices, primitive-to-material bindings, skeleton parent hierarchy, inverse-bind matrices, and imported translation/rotation/scale animation channels.
- Creates material binding placeholders only; it does not invent material parameters or textures. Local bind-pose TRS is not exposed by the current GLB importer, so identity placeholders are used only with an explicit provenance loss record; inverse-bind matrices are retained.
- Source file SHA-256, path, length, importer identity, warnings and conversion limitations are retained in provenance. The source is re-hashed after import to detect replacement during the operation.
- Added regression checks for AssetScene validation, vertex attributes, skin streams, index data, material references, inverse-bind retention, animation channels, strict JSON round trip and cancellation.
- **Verification:** Windows WPF Release build and all configured focused suites passed. Core bridge: **17 passed, 0 failed**; rich asset model: **110 passed, 0 failed**; skeletal GLB import suite reported **0 failures**. Build steps reported **0 warnings and 0 errors**. Full regression was skipped by feature-branch policy.
- **Desktop UI follow-up:** added an `Export GLB AssetScene` toolbar action with cancellation and staged, read-back-verified JSON output. That UI addition is awaiting its own Windows CI run.
- This remains a neutral GLB interchange adapter, not PS4 decoding or Xbox 360-native asset serialization.

## 2026-12-19 — Loss-aware scene projection pipeline integration (Windows CI passed)

**Code checkpoint:** `de16d3c21aa80792f9de28ba2cd08154bbc07517`  
**Windows push CI:** [run #4129 — passed](https://github.com/00abdohesham00/application/actions/runs/50534395806)

- Added the one-way `AssetSceneProjection.ToSceneModel` adapter and `ProjectSceneModelStage` for the atomic pipeline. The stage writes a validated structural scene plus a source-hash-bound loss report, records output hashes, reads the projection back, and reports reductions as warnings.
- Added cancellation checks across projection loops and pipeline-stage boundaries. No binary payloads are invented to fill gaps in the older structural schema.
- **Verification:** WPF Release build and all configured focused suites passed. Core foundation: **12 passed, 0 failed**; rich asset model: **110 passed, 0 failed**; scene bridge: **17 passed, 0 failed**. Additional focused suites passed, including TT Games DAT extraction (170), Xbox 360 vertex streams (41), semantic validation (28), shader generation (33), Xenos DDS tiling (119), and source-asset cancellation (11). Build steps reported **0 warnings and 0 errors**.
- The full regression executable was **skipped** by the feature-branch CI policy; it was compiled successfully but not executed in this run.
- This is a validated interchange projection and reporting stage, not a reverse binary reconstruction path, proprietary decoder, native Xbox 360 serializer or real-game conversion.

## 2026-12-19 — Loss-aware rich-to-structural scene projection (CI pending)

- Added `AssetSceneProjection.ToSceneModel`, a one-way adapter from the rich `assetscene.v1` contract to the smaller Codex `SceneModel` contract. It validates both the source and projected result.
- Preserves mesh identity/counts, primary-stream stride and ranges, index counts/ranges, material/skeleton references, material texture slots, texture format/dimensions/source hash, skeleton parent hierarchy, animation duration/key times, and available provenance.
- Emits per-asset loss records for omitted vertex streams/declarations, normalized index sizing, primitive/submesh detail, coordinate conventions, material properties, texture payload/mip metadata, joint transforms and animation channel values/interpolation. Missing source provenance is surfaced as a warning.
- Added a dedicated .NET 10 bridge test executable and wired it into Windows CI.
- **Verification pending:** Windows CI must build the WPF app and run configured focused suites plus the new bridge tests. This is an interchange projection, not a binary decoder, payload reconstruction path, Xbox 360 serializer or real-game conversion.
## 2026-12-20 — Scene integration: loss-aware SceneModel/AssetScene conversion and PSMB/GLB bridges (CI pending)

- Connected the two merged core models. `SceneConverter` converts the rich `AssetScene` to the lightweight `SceneModel` plus a sidecar (vertex semantics, element formats, offsets, strides, joint transforms, key values, exact provenance) and a deterministic buffer set, and converts back. Every lossy decision is reported as a typed diagnostic (transformed, approximated, unsupported, missing, discarded, relocated, invalid); a missing sidecar never leads to invented data. Material-to-texture, mesh-to-material (per submesh), mesh-to-skeleton and animation-to-skeleton relationships are preserved and validated; edits made in the SceneModel flow back and are reported, while edits that would contradict the stored data are rejected.
- Added `SceneInterchangePackage` (scene, sidecar, buffers, SHA-256 manifest; staged write with read-back verification, strict reader).
- Added `SceneAssetBridge` to the WPF project: the existing PSMB reader (v1/v2) and GLB skeletal importer now feed the unified model; pruned skin influences, derived local joint transforms, assumed interpolation and unlinked glTF material indices are recorded as provenance losses/warnings. `PortingStudio.csproj` references `PortingStudio.Core`; no existing service or window was modified.
- Added `PortingStudio.SceneIntegration.Tests` (platform-neutral, links the real PSMB/GLB sources): **137 passed, 0 failed** on .NET 10 / Linux, including tamper, boundary, determinism and mutation-fuzz cases; wired into the Windows workflow.
- **Verified locally (Linux, .NET 10.0.x):** Core build 0 warnings/0 errors; `PortingStudio.Core.Tests` 12/0; `PortingStudio.CoreAssetModel.Tests` 110/0; `PortingStudio.SceneIntegration.Tests` 137/0; existing linked-source suites rebuilt and run: ShaderGeneration 33/0, Xbox360DdsTiler 119/0, Ps4Metadata and Ps4PkgFingerprint passed.
- **Not verified:** the WPF Release build and the full regression suite (1005 checks at the previous CI run) cannot run on Linux and must be confirmed by Windows CI. The bridge source itself compiles under the same global usings in the platform-neutral test project.
- Not implemented: UI exposure, AssetScene -> PSMB writing, OBJ/MTL/DDS bridges, PS4 proprietary decoding, encrypted PKG/PFS access, native Xbox 360 resource serialization. All fixtures are synthetic.
- Estimates (completion guide rubric): implementation about **47%** (+2), integration about **38%** (+3), end-to-end readiness remains about **7%** (no real decoder or native writer added), real-sample validation and playable output remain **0%**. This status file's own conservative engineering estimate stays at approximately **59%**.

## 2026-12-19 — Platform-neutral scene foundation v1 (CI pending)

- Added a standalone .NET 10 `PortingStudio.Core` library, independent of WPF, with a typed scene model for meshes, materials, textures, skeletons, animation and per-asset provenance.
- Added structural validation for stable IDs, cross-asset references, vertex/index buffer bounds, texture dimensions/hashes, skeleton parent bounds/cycles, animation timing and provenance confidence.
- Added a strict versioned JSON contract that rejects unknown fields and duplicate object properties, plus a deterministic indented writer.
- Added a focused 12-case console test suite and wired its build/run into the Windows workflow. The workflow now also triggers on `codex/**` branches.
- The existing WPF application already has a sample-kit exporter and verifier; this work intentionally reuses that capability rather than creating a duplicate.
- **Verification:** Windows .NET 10 push workflow #4110 and pull-request workflow #4111 passed on commit `651a9c99a05a27ebff220e66c011106619e2a4b8`. WPF Release build and core project build completed with 0 warnings/0 errors; the new core suite reported **12 passed, 0 failed**; full regression reported **1005 passed, 0 failed**; existing focused suites also passed, including semantic validation (28), shader generation (33), Xenos DDS tiling (119), TT Games DAT extraction (170), Xbox 360 vertex streams (41), and source cancellation (11). This is a shared structural contract, not a PS4 decoder, native Xbox 360 serializer or real-game conversion path. No proprietary content is decrypted and no playable output is claimed.

## 2026-12-19 — Complete nested Xenos subresource overlap detection (CI pending)

- Fixed the Xenos resource-layout structural validator's interval sweep. It now compares each sorted subresource range with the furthest end offset seen so far, rather than only the immediately preceding range.
- The previous adjacent-only check could miss an overlap when a short range was nested inside a longer range and a later range overlapped the longer range but began after the nested range ended.
- Added a three-subresource regression fixture that contains two distinct overlaps and asserts that both are reported.
- **Verification:** Windows .NET 10 push workflow #4106 passed on commit `ec006f94c59bff011cc1ace621f9b7afc20a76ee`. WPF Release build completed with 0 warnings/0 errors; the full regression suite reported **1005 passed, 0 failed**; focused Xenos DDS tiler tests reported **119 passed, 0 failed**. This is descriptor-range validation; it does not certify native XPR/XG or GPU allocation behavior.

## 2026-12-19 — PKG source-policy provenance verification (CI pending)

- Strengthened `Ps4PkgMetadataExtractionVerifier.VerifyAgainstPackage` to replay the plaintext metadata extractor's deterministic eligibility rules against the original PKG entry table in source order.
- Provenance verification now rejects unjustified skipped classifications, inaccurate skip reasons, eligible allowlisted plaintext entries hidden as skipped, duplicate eligible output paths, and byte totals that disagree with the independently recomputed extraction policy.
- Added a regression case that rewrites a source-matching extraction report to hide a real plaintext `param.sfo` entry as skipped. The output-only verifier still accepts the internally consistent report, while source-policy verification must reject it.
- **Verification:** Windows .NET 10 push workflow #4106 passed on commit `ec006f94c59bff011cc1ace621f9b7afc20a76ee`. The WPF Release build and full regression suite passed; focused PS4 metadata checks passed, including the new false-skip provenance regression. This closes a report-classification gap; it does not add encrypted PKG/PFS extraction or native Xbox 360 output.

## 2026-12-19 — Cancellable skipped-TGA source verification (CI pending)

- Hardened the prepared-package TGA batch verifier's unsupported-source path. It now hashes skipped TGA files through the same bounded, cancellation-aware streaming helper used by the normal source path instead of a single non-cancellable whole-stream hash call.
- Both the batch service and verifier now count streamed bytes and compare the final stream length before accepting a skipped-source digest. The batch service also compares the post-hash length with the originally captured byte count before publishing its report; the verifier compares the digest and byte count with the recorded identity.
- Added regression coverage for cancellation while validating a batch containing unsupported TGA sources.
- **Verification pending:** the Windows WPF build, focused TGA batch suite and full regression suite must pass before this change is considered validated. This is verification hardening; it does not expand supported TGA formats or claim native XPR/XG output.

## 2026-12-19 — Orphan Xenos resource payload detection (CI pending)

- Updated the development-branch CI policy so pushes to `claude-code-development` execute the full regression suite, rather than only compiling the regression project and running focused suites. This makes the new package-readiness regression cases execute on the active development branch.

- Extended the aggregate prepared-package readiness audit to inventory raw `.xenos2d` resource payloads as well as their schema-v1 `.layout.json` descriptors. A payload without its sibling descriptor is now an explicit **FAIL** finding instead of being silently omitted from descriptor-driven checks.
- Added regression coverage proving that an orphan payload creates a FAIL finding and makes the aggregate report internally inconsistent, while a correctly descriptor-backed payload is not misclassified. Documented the pairing contract in `docs/XENOS_RESOURCE_LAYOUT_SCHEMA_V1.md`.
- The existing descriptor-driven path still verifies payload size/hash and gates address/storage estimates on successful package verification. No metadata is guessed and no descriptor is auto-generated for an orphan.
- **Verification pending:** Windows WPF Release build and regression suite must pass before this change is considered validated. This improves intermediate-package completeness checks; it does not implement native XPR/XG serialization or game compatibility.

## 2026-12-19 — Aggregate Xenos guest-storage assessment integration (in progress verification)

- Integrated the existing pinned-Xenia reference storage planners into the aggregate prepared-package readiness audit. Verified 2D arrays and six-face cubes now receive the non-packed 2D/cube storage estimate; 3D volume descriptors receive the dedicated 3D guest-layout estimate.
- Each descriptor now produces a separate **Xenos guest storage assessment** finding after package hash/structure verification and address assessment. PASS requires base/mip region coverage and supported pitch consistency. Unsupported shapes, insufficient declared ranges, and pitch differences remain INFO with explicit planner warnings rather than being misrepresented as native hardware failures.
- Kept guest storage estimates separate from the conservative tiled-address upper-bound audit. Neither check certifies GPU allocation or produces native XPR/XG serialization.
- Added regression coverage for the aggregate 2D PASS path and the dedicated 3D INFO path. Guest-planner exceptions are isolated as informational assessment findings rather than escaping the package-wide audit. Verified at commit `e3a66fb4bb99576f3e9b769efc6720b4e3906f8d`: WPF Release build passed and the full regression suite reported **1001 passed, 0 failed**. The 2D and 3D aggregate readiness findings now include numeric declared-versus-reference base/mip sizes and per-mip pitch/stride/offset evidence; regression assertions verify that evidence is present. Focused suites also passed: skeletal GLB import, palette partitioning, prepared-package skeletal integration, TT Games DAT extraction, Xbox 360 vertex streams, PS4 metadata, PS4 PKG fingerprinting, semantic validation, shader generation, Xenos DDS tiling, prepared-package TGA batches, and source-asset cancellation.
- Overall implementation estimate remains approximately **59%**; native resource serialization, game-specific extraction and runtime conversion are still outstanding.

## 2026-12-19 — Material-shader batch source provenance and readiness verification (verified)

- Added `PreparedPackageMaterialShaderBatchVerifier` and connected it to the aggregate prepared-package readiness auditor. It reconciles each batch report's OBJ/MTL/PSMB paths, duplicate source pairs, generated package paths, package manifest totals, shader files, bundled texture hashes and exact output-directory inventory.
- The batch verifier re-hashes the current MTL and PSMB sources and compares byte lengths, filenames and SHA-256 identities with the source records embedded in each generated material package. Post-generation source replacement now fails readiness verification.
- Standardized the batch report's JSON property names to camelCase and added regression coverage for a valid batch, unexpected output directories and changed source files.
- Updated `docs/XBOX360_SHADER_GENERATION.md` and README with the batch verification contract and its limits.
- Windows .NET 10 push workflow #4006 and PR workflow #4007 passed on commit `2ed63cd59f95b71659cd2e13be2bc09e58702fc7`. The WPF Release build completed with zero errors; the full regression suite reported **999 passed, 0 failed**. Prepared-package skeletal integration, TT Games DAT extraction (170), Xbox 360 vertex streams (41), semantic validation (28), shader generation (33), Xenos DDS tiling (118), TGA batch and cancellation checks also passed.
- Overall engineering estimate remains approximately **59%**. Real LEGO Batman 3 validation and playable Xbox 360 output remain **0%**. Native XPR/XG serialization, game-specific PS4 texture extraction, XDK-compiled shader microcode and runtime integration remain major gaps.

## 2026-12-19 — Assembled DDS resource packages and stronger source provenance (verified)

- Extended the prepared-package DDS batch to assemble every supported BC1/BC2/BC3/BC5 mip chain into a contiguous texture.xenos2d resource-data file and a schema-v1 texture.xenos2d.layout.json descriptor. The descriptor is SHA-256-bound to the combined payload.
- The tiled-mip verifier now validates the optional assembled resource/layout pair against the original mip manifest and independently hashes each combined-resource mip range against its per-mip payload hash. Replacing the combined resource is detected even if the descriptor is rewritten with the replacement file's new SHA-256.
- Upgraded the prepared-package DDS batch report to schema v2. Unsupported/skipped source entries now record byte length and SHA-256. The verifier streams and checks these identities, re-discovers the complete DDS source inventory, rejects additions/omissions/replacements, and requires the assembled resource plus descriptor for every generated package.
- Added a dedicated prepared-package DDS batch document and updated README texture workflow boundaries. These remain Xenos-oriented intermediate resource-data packages, not native XPR/XG resources.
- Windows .NET 10 push workflow #3969 and PR workflow #3970 passed at commit f3998208 with **995 passed, 0 failed**. The subsequent aggregate-audit gate and rollback test passed in PR workflow #3978 at commit 7512b213, bringing the full regression result to **996 passed, 0 failed**. WPF Release build, skeletal GLB/palette/prepared-package integration, TT Games DAT extraction (170), Xbox 360 vertex streams (41), PS4 metadata/PKG fingerprint, semantic validation (28), shader generation (33), Xenos DDS tiler (118), prepared-package TGA batch and cancellation checks also passed.
- The unified pipeline now requires the aggregate readiness report to be internally consistent; any package-wide FAIL prevents success and rolls back only outputs created by that invocation. A regression test confirms original user files and the failing external descriptor remain untouched.
- Overall engineering estimate is now approximately **59%**. Real LEGO Batman 3 validation and playable Xbox 360 output remain **0%**. Native XPR/XG serialization, game-specific PS4 texture extraction, XDK-compiled shader microcode and runtime integration remain major gaps.

## 2026-12-19 — Optional skeletal integration in the unified geometry pipeline (verified)

- Extended PreparedPackageGeometryPipelineService with an optional external skeletal interchange source, palette-joint limit and optional coordinate transform. The same run now performs OBJ-to-PSMB conversion, material shader-source preparation, DDS/TGA texture preparation, static vertex/index streams, and—when selected—skeletal mesh/palette/skinned-stream/animation integration.
- The WPF pipeline now asks whether to include skeletal assets, selects a validated .psskel.json source, and offers a separate opt-in scale/axis transform applied to the mesh and its local animation together. Geometry-only runs remain available.
- Added focused coverage for successful combined geometry + skeletal mesh + palette + skinned stream + animation generation, aggregate readiness PASS, source-path preflight, and rejection before partial publication when the skeletal source is inside the prepared package.
- The pipeline independently requires PASS findings for the supplemental skeletal package manifest, skinned vertex streams and generated animation streams. Its rollback removes only outputs published by the current run.
- Windows .NET 10 push workflow #3917 and PR workflow #3918 passed on commit e82c39bca2a099cb94439a49f4a0081ad376e67c. WPF Release build, skeletal GLB/palette/prepared-package focused suites, TT Games DAT, Xbox 360 vertex streams, PS4 metadata/PKG fingerprint, full regression suite, semantic validation, shader generation, DDS tiler, TGA batch and cancellation checks passed. The PR workflow ran the full regression suite.
- Together with the TGA batch workflow, this is a larger integrated preparation path. Overall engineering estimate is now approximately **58%**. Real LEGO Batman 3 validation and playable Xbox 360 output remain **0%**; native XPR/XG serialization and XDK-compiled shader microcode remain major gaps.

## 2026-12-19 — Prepared-package TGA texture batch integration (verified)

- Added `PreparedPackageTgaTextureBatchService` and `PreparedPackageTgaTextureBatchVerifier`. The unified Build Geometry Pipeline now discovers supported TGA files, asks for an explicit endian mode, pads pitch to the next 32-pixel boundary, converts to RGBA8 Xenos-tiled intermediate surfaces, and replay-verifies each package against its source before publication.
- TGA batch outputs are staged outside the source package and published to `Xbox360-Preparation/TgaTexturePackages`. The report records source identities, dimensions, pitch, endian mode, output bytes and hashes, and unsupported skips.
- The aggregate readiness auditor independently reconciles TGA source hashes, replayed conversion bytes, report counts, output manifests and exact package directories. Pipeline rollback removes the TGA output tree if a later stage fails.
- Added a WPF settings dialog that requires an explicit endian selection only when TGA sources are present. No default or game-specific endian mode is guessed.
- Added `PreparedPackageTgaTextureBatch.Tests` and CI build/run steps. Tests cover conversion, replay, readiness audit PASS/FAIL, source tampering, unsupported TGA skip, preparation-folder exclusion, cancellation and report tampering.
- Windows .NET 10 push workflow #3803 and PR workflow #3804 passed on commit `c9c031e7d34ddc431e3d81a1645ec443c131e4e7`. The WPF Release build, all focused suites, new TGA batch tests, and the full regression suite on the PR workflow passed.
- Updated `docs/PREPARED_PACKAGE_TGA_TEXTURE_BATCH.md` and README. TGA outputs remain application-defined RGBA8 tiled intermediates, not native XPR/XG resources or proof of game-specific compatibility. Overall estimate remains approximately **57%**; real LEGO Batman 3 validation and playable Xbox 360 output remain **0%**.

## 2026-12-19 — Animation-to-skeleton provenance verification (verified)

- The readiness auditor now verifies every animation-stream package against the sibling `SkeletalAssets/skeleton.psskel.json`, not just the animation manifest and binary payload in isolation. It checks the source filename and SHA-256 recorded when the animation stream was generated.
- Added a regression test that modifies the sibling skeleton after animation export and confirms the aggregate audit marks the animation package as FAIL.
- Windows .NET 10 push workflow #3767 and pull-request workflow #3768 passed on commit `d7d960a149251da66c2d3d2ea6c88ebf7d6d6583`. WPF Release build, regression-project compilation, skeletal GLB import, skeletal palette partition, prepared-package skeletal integration, TT Games DAT, Xbox 360 vertex streams, PS4 metadata, PS4 PKG fingerprint, full regression suite, semantic validation, shader generation, Xenos DDS tiler and cancellation checks passed. The PR workflow ran the full regression suite.
- Together with palette source-consistency and package-manifest/animation payload checks, the readiness audit now catches stale animation-to-skeleton links as well as payload corruption. These remain application-defined intermediate checks, not native Xbox 360 animation compatibility.
- Overall engineering estimate remains approximately **57%**; real LEGO Batman 3 validation and playable Xbox 360 output remain **0%**.

## 2026-12-19 — Skeletal dependency integrity hardening (verified)

- The aggregate readiness audit now independently verifies each skeletal animation-stream package and reports orphaned animation payloads. It also verifies the supplemental `package-manifest.skeletal.json` inventory, hashes, sizes and exact file set.
- The prepared-package dependency graph no longer treats a palette sidecar as resolved merely because the file exists. It loads the sibling `.psskel.json` and validates the paired `.pspalette.json` against the source mesh before resolving the palette edge. Invalid joint mappings or other source-inconsistent palette data become unresolved dependencies with a diagnostic.
- Added regression coverage for a valid skeletal animation audit, tampered animation payload detection, supplemental skeletal manifest hash drift, and a palette whose global joint index exceeds the source skeleton.
- Updated `docs/PREPARED_PACKAGE_SKELETAL_INTEGRATION.md` with the stricter dependency validation behavior.
- Windows .NET 10 push workflow #3760 and pull-request workflow #3761 passed on commit `328e998eabc3b6037d965e88b92050b045388360`. The WPF Release build, regression-project compilation, skeletal GLB import, skeletal palette partition, prepared-package skeletal integration, TT Games DAT, Xbox 360 vertex streams, PS4 metadata, PS4 PKG fingerprint, full regression suite, semantic validation, shader generation, Xenos DDS tiler and cancellation checks all passed. The push workflow intentionally skips the full regression step; the pull-request workflow ran it and passed.
- This is integrity and consistency validation for application-defined intermediates, not native Xbox 360 resource serialization or game compatibility. Overall engineering estimate remains approximately **57%**; real LEGO Batman 3 validation and playable Xbox 360 output remain **0%**.

- **Prepared-package DDS mip-chain integration and batch reconciliation (2026-12-19; verified):** added `PreparedPackageDdsTextureBatchService` and `PreparedPackageDdsTextureBatchVerifier`. The unified geometry workflow now discovers bounded DDS source inventories, converts supported 2D BC1/BC2/BC3/BC5 complete mip chains into Xenos-tiled intermediate packages, stages output outside the source package, verifies each package before publication, and reconciles source SHA-256 identities, mip metadata, payload totals, report counts and exact output directories. Unsupported variants are explicitly reported as skipped. The readiness auditor includes a dedicated DDS batch reconciliation finding, and the WPF summary reports discovered/generated/skipped counts and tiled payload bytes. Regression coverage includes successful mip-chain integration, unsupported DXT2 skip behavior, source/package inventory reconciliation and deliberate report-count tampering. Windows .NET 10 PR workflow #3743 passed on commit `8ea4601f02d5f9cc12425fc98e9a1eba1882fe85`: WPF Release build 0 warnings/0 errors; **988 regression checks passed / 0 failed**; focused suites: TT Games DAT 170/0, vertex streams 41/0, semantic validation 28/0, shader generation 33/0, Xenos DDS tiler 117/0, source-asset cancellation 11/0. TGA remains deferred in the combined batch because pitch/endian configuration must be explicit. No native XPR/XG/XEX or real-game compatibility is claimed.
- **Current conservative estimate after DDS integration:** overall engineering implementation approximately **57%**; geometry, texture and material tooling approximately **61%**; integrated workflows approximately **53%**; end-to-end real-game conversion readiness remains approximately **20%**. Real LEGO Batman 3 validation and playable Xbox 360 output remain **0%**.

- **Prepared-package material-shader batch integration (2026-12-19; verified):** the unified geometry workflow now matches each prepared OBJ's referenced MTL libraries to its converted PSMB submeshes, generates one verified SM3 HLSL source/binding package per matching OBJ/library pair, bundles referenced source textures unchanged with SHA-256 checks, writes a batch report, and includes the packages in aggregate readiness verification. The UI reports package/submesh totals. Semantic validation distinguishes the Xbox 360 shader-binding manifest schema from the separate skeletal-binding sidecar schema. Windows PR workflow #3721 passed on head `81e8c4bdfc4fdbb7f8947280155ed7807c49ff63`: WPF Release build 0 warnings/0 errors; **985 regression checks passed/0 failed**; focused suites: DAT 170/0, vertex streams 41/0, semantic 28/0, shader 33/0, Xenos DDS 117/0, cancellation 11/0. HLSL remains source-only; no XDK microcode, native XPR/XG/XEX or real-game compatibility is claimed.
- **Geometry preflight fixture correction (2026-12-19; verified):** the unified geometry regression fixture now includes the referenced MTL and texture files. PR workflow #3717 passed: **983 regression checks, 0 failures**.
- **Current conservative estimate after this integration:** overall engineering implementation approximately **56%**; geometry/material tooling approximately **58%**; integrated workflows approximately **50%**; end-to-end real-game conversion readiness remains approximately **20%**. Real LEGO Batman 3 validation and playable Xbox 360 output remain **0%**.

- **Vertex-stream batch reconciliation (2026-12-19; verified):** added `PreparedPackageVertexStreamBatchReportVerifier` and connected it to `Xbox360PreparedPackageReadinessAuditor`. It verifies the batch report's bounded JSON structure, unique/safe source and output paths, source PSMB existence and SHA-256 identity, each generated vertex-stream package, per-package geometry counts, verified-file totals, aggregate geometry totals, and discovered manifest count. Regression tests exercise a complete OBJ → PSMB → vertex-stream batch, successful aggregate audit, source PSMB tampering, and altered batch totals. Windows PR workflow passed on commit `df402a3db8f38f547584189e1a5fcdbadbc5aeaf`: WPF Release build 0 warnings/0 errors; full regression suite 979 passed/0 failed; TT Games DAT extraction 170 passed/0 failed; vertex-stream focused suite 41 passed/0 failed; semantic validation 28 passed/0 failed; shader generation 33 passed/0 failed; Xenos DDS tiler 117 passed/0 failed; cancellation suite 11 passed/0 failed. This proves internal intermediate consistency only, not native XG/XPR output or game/runtime compatibility.
- **CI correction (2026-12-19):** the sample-kit push workflow completed successfully, including the WPF build, regression-project compilation, focused TT Games DAT extraction tests, semantic checks, shader tests, Xenos tiler tests, and cancellation checks. The parallel PR workflow exposed an older invalid BC1 Xenos layout test fixture: its 32-block padded pitch requires 4096 bytes for mip 0 and 2048 bytes for mip 1, not 2048/512. The fixture was corrected to match the reader's declared padded-pitch contract. The PR regression failure was not caused by the sample-kit code. A fresh PR run is required to validate the correction.
- **Authorized porting sample-kit WPF workflow (new; Windows CI pending):** the desktop toolbar now offers Create Sample Kit / Cancel Sample Kit. Users explicitly multi-select up to 32 files, choose an external output parent, and receive a staged evidence kit that is independently reverified before success is reported. Output names are prefixed to avoid same-name collisions. This workflow copies only selected files and does not scan or decrypt game installations.
- **Authorized porting sample-kit exporter and verifier (new; Windows CI pending):** added a bounded, explicit-input evidence-kit service for 1–32 user-selected files. It holds source files read-only, rejects reparse points, duplicate sources/names and path traversal, caps files at 128 MiB and the kit at 512 MiB, stages publication, and records per-file sizes/SHA-256/purpose in a manifest. An independent verifier checks manifest structure, duplicate JSON properties, exact directory contents, lengths and hashes. Focused tests cover successful export, tampering, overwrite refusal, traversal rejection and cancellation. This is a sample/evidence workflow, not a proprietary decoder or whole-game scanner. See `docs/AUTHORIZED_PORTING_SAMPLE_KIT.md`.
- **TGA asset structural validation (Windows CI pending):** decoded-record identification now validates plausible TGA candidates with a bounded full pixel-stream inspector instead of trusting header heuristics alone. Supports indexed, true-color and grayscale TGA types in uncompressed and RLE forms; checks dimensions, pixel depth, color-map and image-ID bounds, descriptor bits, packet expansion, indexed-pixel palette references and truncation. This is structural validation, not pixel decoding or visual correctness. Focused tests cover uncompressed/RLE success, packet overrun, truncation and inventory confidence. See `docs/TGA_STRUCTURAL_INSPECTION.md`.
- **Logical CC4 extraction verifier reparse-point hardening (Windows CI pending):** verification now walks directories one level at a time and rejects reparse points before descending, avoiding recursive enumeration through a junction/symlink outside the selected extraction root. Added a Windows regression fixture that creates an external directory symlink and asserts the verifier reports the reparse point without enumerating the external sentinel file. This is a filesystem-containment fix; it does not validate the research-derived CC4 name-to-record mapping or establish real-title format support.
- **Combined TT Games CC4 preparation pipeline (Windows CI pending):** the desktop toolbar now provides one staged operation for CC4 DAT/HDR inspection, supported record decompression, decoded-output and original-DAT-range SHA-256 verification, signature-based asset identification, conservative resolved-path extraction, and logical-output manifest/hash verification. The pipeline refuses incomplete inspector inventories and publishes only after all selected stages pass. It records explicit stage status and limitations. This remains format-limited and does not decrypt PS4 PKG/PFS content or decode proprietary mesh/animation resources.
- **TT Games extraction integrity verifiers (Windows CI pending):** decoded-record and logical-output verifiers check manifest schema, duplicate JSON properties, file identity/path safety, expected files, sizes, aggregate totals, SHA-256 and unexpected directory contents. The decoded verifier can additionally re-hash each stored source range against the original DAT; the logical verifier rejects Windows reserved device names and tampered output files. These checks establish file integrity and byte provenance, not the correctness of reverse-engineered mappings/codecs.
- **Combined TT Games CC4 preparation pipeline (new; Windows CI pending):** the desktop toolbar now offers one operation that inspects a CC4 DAT/HDR pair, decompresses supported physical records, verifies every decoded output against its manifest and re-hashes each stored byte range against the original DAT, identifies decoded asset signatures, and extracts only supported resolved logical paths. All stages run under one staged output directory; a failure or cancellation discards the entire combined output. This remains format-limited and does not decrypt PS4 PKG/PFS content or decode proprietary mesh/animation resources.
- **Decoded CC4 extraction provenance verifier (new; Windows CI pending):** added a standalone verifier for decoded-record manifests, record filenames, sizes, SHA-256 values, aggregate totals, duplicate JSON properties and unexpected files. When the original DAT is supplied it also verifies each stored source-range SHA-256. It verifies bytes/provenance, not the correctness of unsupported or reverse-engineered codec assumptions.
- **CC4 logical filename inventory and path-safe extraction:** the DAT/HDR inspector parses the CC4 names block, reconstructs folder/file paths, and maps logical entries to physical records using v2 Chunk2 index hints with CRC and file-ID fallbacks. The path-safe extractor writes only resolved entries using supported mapping methods, rejects traversal, duplicate paths and Windows reserved device names, and records mapping provenance. These mappings remain research-derived and must be checked against authorized samples from the exact game build.
- **TT Games CC4 decoded-record extraction:** the staged decoded-record extractor reads only bounds-validated physical DAT ranges, applies supported LZ2K/DFLT/ZLIB decompression, writes numbered payloads, verifies read-back SHA-256, and emits a codec/size/hash manifest. The standalone toolbar action remains available; the combined preparation action additionally reconstructs only supported resolved logical paths. PS4 PKG decryption and game-specific asset parsing remain separate blockers.
- **TT Games DAT LZ2K/DFLT/ZLIB record decompression (new; CI pending):** added a bounded managed LZ2K decoder and chunked record decompressor for LZ2K, raw DEFLATE (DFLT), zlib, mixed chunks and equal-size raw chunks. It validates 12-byte chunk headers, exact unpacked totals, per-record limits, Huffman tables, 8 KiB back-references, repeat overruns and cancellation. Focused synthetic tests cover single-symbol literals, distance-one repeats, DFLT, mixed codecs, raw chunks, unsupported codecs and malformed inputs. This is record-level decompression only; it does not yet map every DAT name-table entry to a decoded output path or decode game-specific assets. See docs/TT_GAMES_DAT_RECORD_DECOMPRESSION.md.
- **TT Games TSH individual crop extraction (new; CI pending):** added a bounded crop service that decodes supported conventional DDS top-mip formats (BC1/BC2/BC3/BC4/BC5 and supported DX10 linear) and writes each TSH pixel rectangle as an RGBA PNG. Added a small PNG writer with zlib compression and CRC32 chunk validation; every crop is structurally inspected and SHA-256 hashed. Aggregate limits are 4,096 entries, 64 million pixels and 512 MiB output. The WPF TSH window now offers a second Extract Crops action after atlas extraction. This is not Xenos untile/endian conversion or native texture output.
- **TT Games TSH desktop workflow (new; CI pending):** added an extraction window and main-toolbar action. Users can select a TSH file and a new output directory, run the bounded atlas/metadata extraction off the UI thread, view version/entry/atlas/hash results, and cancel with staged-output cleanup. The underlying TSH reader/extractor and its focused tests passed push CI on d1bb3df; this UI integration is awaiting CI.
- **TT Games NuTextureSheet v4/v5 extraction (new; CI pending):** added a bounded TSH reader for the repeated TXSH/HSXT table, 56-byte crop/trim/hash records, and trailing embedded DDS atlas. Added an extraction service that validates the atlas with the existing DDS inspector, preserves atlas bytes, writes source/atlas SHA-256 provenance and crop metadata, stages output, refuses overwrite, and supports cancellation. Focused tests cover v4/v5, field decoding, malformed UV/crop/table data, truncated DDS payload, provenance and cancellation. This is not full NuResourceHeader decoding, individual crop extraction, TSH repacking, or game-runtime validation. Real Batman 3 samples are still needed. See docs/TT_GAMES_TSH_V4_V5_EXTRACTION.md.
- **Packed Xenos mip-tail storage audit (new; CI pending):** combines the existing Xenia-reference packed-mip X/Y/Z planner and conservative address-extent calculator into a bounded storage audit. It compares a declared mip-region byte budget with the computed tiled-address upper bound, distinguishes a mip range with no packed levels, enforces a 512 MiB limit and supports cancellation. Focused tests cover a 2D BC1 tail, a 3D tail with Z-slice offsets, sufficient/insufficient regions, no-packed-level ranges, budget rejection and cancellation. It remains a screening audit, not packed-payload assembly or native XPR/XG serialization. See `docs/PACKED_XENOS_MIP_TAIL_STORAGE_AUDIT.md`.
- **Neutral skeletal animation sampling (new; CI pending):** added an engine-neutral pose evaluator that validates a supplied bind pose and clip, uses binary search per track, linearly interpolates translation/scale, spherical-interpolates normalized quaternions, preserves untracked joints from bind pose, and supports explicit clamp/loop time behavior with cancellation. Focused prepared-package integration tests cover midpoint interpolation, clamping, loop wrapping, sparse tracks and pre-cancellation. This is a preview/evaluation primitive, not proprietary animation decoding, retargeting, blending, root motion or a native Xbox 360 runtime resource. See `docs/SKELETAL_ANIMATION_SAMPLING.md`.
- **Prepared-package skeletal coordinate conversion:** optional explicit scale/axis conversion now transforms mesh, inverse-bind matrices and local animation consistently before palette/skinned-vertex/animation stream generation. Default integration still preserves source bytes. Focused tests cover reflected winding, animation translation, source preservation and manifest verification. Windows push and PR CI passed on commit `2707f3a`; neutral conversion only, no proprietary convention inference.
- **Skeletal animation stream export:** prepared-package skeletal integration now emits a separately hashed and verified binary animation intermediate with per-joint track offsets and fixed 44-byte local-transform keyframes. Focused integration checks cover source provenance and payload tampering. CI pending; not a native Xbox 360 animation resource.
- **PARAM.SFO comparison report export:** added bounded schema-v1 JSON persistence, strict read validation, atomic publication with explicit overwrite authorization, optional desktop save workflow and focused round-trip/tamper/cancellation checks. CI pending; this remains metadata tooling, not encrypted package extraction.
## 2026-12-19 — PARAM.SFO report export, verification and comparison

**Verified code checkpoint:** `d2d8f81d7e3cba729e6af411652a4521061d5870`  
**Windows push CI:** [run #50427696483 — passed](https://github.com/00abdohesham00/application/actions/runs/50427696483)  
**Windows PR CI:** [run #50427700462 — passed](https://github.com/00abdohesham00/application/actions/runs/50427700462)

- The SFO interpreter now decodes both `SYSTEM_VER` and `SYSTEM_ROOT_VER` into readable firmware versions while retaining raw values.
- Added a standalone **Export SFO Report** action. Its JSON report contains raw entries, interpreted metadata, parser warnings, source filename/length and source SHA-256; publication is atomic and the source cannot be overwritten.
- Added **Verify SFO Report**. It validates bounded JSON structure, rejects duplicate properties, verifies the selected source filename/length/SHA-256, reparses the source and compares all raw entries, warnings and interpreted metadata.
- Added **Compare SFO Reports**. It compares title/identity/version/firmware/application-type/localized-title fields and classifies raw entries as unchanged, changed, added, removed or ambiguous. Duplicate keys are explicitly ambiguous.
- Focused tests cover firmware decoding, export round-trip and source fingerprint, overwrite rejection, cancellation, tampered JSON rejection, changed-source rejection, field/entry comparison and duplicate-key ambiguity.
- The passing workflow also built the WPF app and regression project and passed the selected skeletal GLB/palette/prepared-package, TT Games DAT, Xbox 360 vertex-stream, PS4 metadata/PKG fingerprint, semantic, shader, Xenos DDS and source-cancellation suites. The full regression suite remains skipped by branch policy.
- These additions strengthen PS4 metadata inspection and provenance; they do not decrypt encrypted PKG content, extract game assets, serialize native XPR/XG resources, compile official Xbox 360 GPU microcode or validate a complete LEGO game port.
- Overall engineering estimate remains approximately **48%**.

**Latest skeletal-validation hardening (PR CI passed; full regression suites deferred by branch policy):** Added cancellation-token support to neutral skeletal mesh and animation validators. Cancellation is checked while traversing positions, normals, tangents, UVs, joints/hierarchy, weights, triangle indices and keyframes. The coordinate-conversion service now propagates cancellation through input/output validation and checks it while transforming optional vertex attributes. Added regression assertions for pre-cancelled mesh and animation validation. Latest code checkpoint: `00c145d6eaadb594878aee45faf452c2a0fb4589`. GitHub Actions pull-request run [#50408370220](https://github.com/00abdohesham00/application/actions/runs/50408370220) passed: WPF Release build, regression-project compilation, skeletal GLB, skeletal palette, prepared-package skeletal integration, TT Games DAT, Xbox 360 vertex-stream, PS4 metadata, PS4 PKG fingerprint and semantic-validation focused checks. Main regression, shader-generation, Xenos DDS-tiler and source-cancellation suites were skipped by the development-branch workflow; do not treat them as newly verified. This does not add proprietary PS4 animation decoding, retargeting or native Xbox 360 skinning output.

**Latest Xenos workflow extension (CI pending):** Verified TGA RGBA8 exports now generate a schema-v1 layout sidecar. Verified DDS BC mip-chain packages can be assembled into one contiguous `texture.xenos2d` payload with explicit per-mip offsets and a matching schema-v1 descriptor; the DDS desktop export workflow performs this automatically and reports the combined package and descriptor paths. Per-mip hashes are rechecked during assembly. Focused regression checks cover both flows. This remains intermediate tiled data, not native XPR/XG or certified GPU resources. Latest code checkpoint `8a48da4b86e0be3f49f4b1970059aed4d0d7ea1b`; run #2425 pending.

**PS4 Part D integration (Windows CI passed):** Codex's published metadata work was based on `adf446f`, 55 commits behind the current development branch. Its changes have been selectively ported onto `integration/ps4-metadata-codex` without replacing the newer Xenos work. Added PS4 SFO title/localized-title/version/application-type interpretation, unique cross-folder PKG/SFO CONTENT_ID matching, PS4 PKG content-type names (0x1A/0x1B/0x1C/0x1E with unknown values preserved), unpaired HDR inventory, and focused binary SFO/PKG tests wired into development CI. The full regression suites remain deferred. Encrypted extraction and proprietary game-content decoding remain unsupported. Codex branch `codex/ps4-package-development` remains untouched. Integration checkpoint `02e32d893029364102f8e8695d1693e515c1200f` passed GitHub Actions run #2406 (WPF Release build, regression-project compilation, focused PS4 metadata build and checks); full regression execution was skipped by policy. The checkpoint was fast-forwarded onto `claude-code-development`.

**Latest implementation increment (Windows build and regression-project compilation passed; full regression execution deferred):** added the Xenos package verifier, packed-mip coordinate planner and aggregate tail-extent calculator, 2D/3D tiled address extent calculator, conservative per-subresource address auditor, Xenia-reference 2D/cube guest storage planner, and non-packed 3D guest-layout planner. The main toolbar now opens **Audit Xenos Resource**, which validates a schema-v1 layout and package file, computes SHA-256, displays conservative per-mip/per-slice address-upper-bound findings, and shows Xenia guest base/mip storage estimates for supported non-packed 2D arrays and one six-face cube. The packed-tail extent calculator aggregates X/Y/Z occupied block extents for 2D/cube/3D and computes a conservative tiled-address upper bound; it does not enable packed tails in schema-v1. Ranges below conservative upper bounds are screening warnings, not proof of undersized native allocations. Latest code checkpoint: `e446003f133a6f7484e61aab20fda0bbb2600247`; GitHub Actions run #2386 passed the Windows WPF Release build and regression-project compilation. Full suites remain deferred until final verification.

**Latest Xenos resource-layout increment (Windows CI build and regression-project compilation passed; full test execution intentionally skipped on the development branch):** added a strict schema-v1 reader for explicit 1D/2D/3D/cube resource metadata, format block geometry, endian mode, base/mip regions and subresource ranges. Validation checks legal mip-chain length, full mip/slice coverage, 2D/3D bounds, pitch alignment, package bounds, overlaps, duplicate/unknown JSON fields and unsupported packed-mip-tail declarations. Regression coverage was added and schema documentation is in `docs/XENOS_RESOURCE_LAYOUT_SCHEMA_V1.md`. This remains metadata/range validation only, not certified GPU allocation sizing or native XPR/XG output.

**Latest implementation increment (verification pending):** added `Xbox360TextureResourceLayoutReader`, a strict schema-v1 descriptor reader for explicitly described Xenos 1D/2D/3D/cube resources. It validates format block geometry, endian/dimension metadata, base-versus-mip data regions, complete mip/array-slice coverage, subresource ranges, overlap, bounds, duplicate JSON properties and unknown fields. Added focused regression cases. This is a metadata/range validator only; it deliberately rejects packed mip-tail declarations and does not claim certified GPU allocation sizes or native XPR/XG output. Windows build and regression execution are pending.

**Latest verified Xenos texture checkpoint (2026-12-18):** corrected camel-case JSON manifest deserialization in the TGA and DDS package verifiers, and corrected 2D/3D/DDS encode-decode regression expectations to compare read-back bytes with the original source. The code checkpoint `2268830` passed the full Windows pull-request workflow (run `50193182158`): WPF Release build, regression project compile, **899 main regressions**, semantic validation **17**, shader generation **33**, Xenos DDS tiler **71**, source asset cancellation **7**, and Xbox 360 vertex-stream **13** — all zero failures. Added `docs/XENOS_NATIVE_TEXTURE_RESOURCE_RESEARCH.md` with Xenia-based reference notes for Xenos resource descriptors, storage alignment, format geometry and packed mip tails. This checkpoint still produces intermediate tiled surfaces/packages, not native XPR/XG resources or a complete game port. The active development branch remains `claude-code-development`; see `NEXT-CHAT-HANDOFF.md` for continuation instructions.

**Latest TGA-to-Xenos package increment (core build verified; UI verification pending):** added a transactional RGBA8 tiled-surface package builder, SHA-256 manifest, output verifier and optional source replay. Regression fixtures cover package creation, replay, payload tampering, overwrite refusal and cancellation. The desktop toolbar now exposes an export action for the selected TGA, chooses a 32-pixel-aligned pitch, writes outside the source game folder, and requires replay verification before success. The core service and regression project compiled successfully on commit 028c810 (CI run 50190098858); full regression executables were skipped on the development branch. The later UI wiring is awaiting its own Windows CI build. This remains an intermediate tiled surface, not a native XPR/XG resource or a complete game-texture conversion.

**Latest texture conversion increment (pending Windows verification):** added an explicit TGA-to-Xenos RGBA8 tiled-surface encoder. It decodes supported TGA images, converts BGRA to RGBA, and delegates tiling/endian handling to the existing Xenos surface encoder. Pitch and endian mode are caller-supplied; source/output SHA-256 values are returned and regression fixtures cover color round-trip, digest consistency, invalid pitch and cancellation. This produces an intermediate tiled surface only—not native XPR/XG metadata, game-specific texture layouts, mip tails or runtime bindings. The initial Windows WPF Release build and regression-project compilation passed on commit 674fba9 (CI run 50188305784); the additional Swap8In32 round-trip regression added afterward is awaiting its own compile run. Full regression execution remains deferred on the development branch.

**Latest source-readiness integrity increment (Windows build/compile verified):** the report builder now recomputes inventory bytes and per-format counts from the file list and rejects mismatched summaries or malformed classification entries. Combined with the preceding duplicate-audit validation, it checks SHA-256 syntax, unique groups/paths, file sizes and aggregate hash totals before producing a readiness report. Regression fixtures cover byte-total and format-count mismatches. Windows WPF Release build and regression-project compilation passed on commit c02db69 in CI run 50181623916; the full regression suites were skipped by the development-branch workflow. Full test execution remains deferred on the development branch.

**Latest source-readiness guidance increment (pending Windows verification):** the readiness builder now provides format-specific next steps for integrated PS4 PKG/SFO, DDS, PNG, raster-image, GLB and OBJ inspectors. It explicitly warns that KTX2 still lacks a complete integrated inspector/decoder, and it gives conservative pairing/format-identification guidance for TT Games DAT/HDR and unknown game resources. Added focused regression assertions for PNG and OBJ guidance.

**Latest source-audit UI increment (pending Windows verification):** the desktop Audit Source Assets view now displays up to 50 individual readiness findings with root-relative paths, sizes, and next-step guidance, in addition to aggregate counts and duplicate groups. This makes the previously generated per-file guidance visible without flooding the WPF inspection pane for large inventories. Documentation was updated; the next CI run will verify the UI and service changes together.

**Latest source-readiness increment (pending Windows verification):** readiness items now carry their root-relative source path, preserving the distinction between same-named files in separate directories. The report builder also rejects malformed or repeated SHA-256 duplicate groups, duplicate file paths, inconsistent per-group sizes, and aggregate duplicate counts/bytes that exceed the audit totals. Added regressions for same-named nested files and malformed digests. The Windows build and regression-project compilation are pending CI; the full regression suite remains deferred on the development branch.

# Project status — single current checkpoint

**Last consolidated:** 18 December 2026, source-asset readiness report integrity  
**Repository:** https://github.com/00abdohesham00/application  
**Working branch:** `claude-code-development`  
**Protected baseline:** `main` remains untouched  
**Latest full-suite verified code checkpoint:** `4d13bcd` — Windows .NET 10 WPF Release build passed; main regression **778 passed / 0 failed**; semantic validation **17 / 0**; shader generation **33 / 0**; Xenos DDS tiler **71 / 0**; source-asset cancellation **7 / 0**; Xbox 360 vertex-stream **13 / 0**. [GitHub Actions run 50141442699](https://github.com/00abdohesham00/application/actions/runs/50141442699). **Latest focused build/compile checkpoint:** `3a5221b` — Windows .NET 10 WPF Release build and regression-project compilation passed; regression execution and specialized suites were skipped by the development-branch workflow. This checkpoint includes the stable cancellable GLB source-read path, stable DDS inspection handle, Xenos mip manifest cancellation, and earlier prepared/material package integrity changes. The subsequent DDS decoder and PS4 metadata-correlation follow-ups are pending a fresh build.  


**Latest TGA follow-up (not yet Windows-verified):** TGA decoder/header inspection now reject image-ID lengths that extend beyond the available file before seeking into pixel/palette data. Focused decoding and inspection regressions cover truncated ID fields. Added decoder regressions for one-bit alpha in 16-bit true-color pixels, 16-bit grayscale-plus-alpha, and 32-bit indexed-palette alpha. The previous Windows checkpoint passed the WPF Release build and regression-project compilation; this latest increment is awaiting its own run.


**TGA parser hardening follow-up (not yet Windows-verified):** the decoder and header inspector now validate that the optional image-ID field is fully present before advancing to palette/pixel bytes. Invalid attribute-bit declarations on true-color headers are reported as malformed input (rather than unsupported features). New regression cases cover truncated ID fields, 16-bit one-bit alpha (opaque/transparent), 16-bit grayscale-plus-alpha, and 32-bit indexed-palette alpha. The earlier focused build/compile checkpoint succeeded, but these later changes need a fresh build.


**Latest verifier correctness increment (not yet Windows-verified):** the source-aware Xenos mip-package verification overload now compares the source hash against the exact manifest object already parsed and validated by package verification, rather than reopening and reparsing the manifest path. This closes a time-of-check/time-of-use gap between package verification and source identity checking. A regression confirms the source-aware overload also rejects case-variant duplicate JSON property names. The latest focused Windows build/compile passed before this increment; a new run is pending.


**Latest material-package verifier hardening (not yet Windows-verified):** the shared JSON reader for the Xbox 360 material pipeline and shader-binding manifests now rejects duplicate property names recursively before any fields are trusted. Regression fixtures cover duplicate `Schema` fields in both manifests. This complements the strict Xenos mip-package parser and the source-verification manifest-snapshot fix.


**Prepared-package integrity increment (Windows build/compile verified at bd39ef1; regression execution still pending):** prepared-package manifest verification now parses from a single bounded read-only manifest handle, rejects duplicate JSON properties recursively (including case-variant and nested duplicates), and checks cancellation during that recursive validation. Both manifest creation and verification hash package files from stable read-only handles and use the opened stream's length. Verification also rejects Windows alternate-data-stream paths and trailing-dot/space aliases. Focused regressions cover duplicate top-level and nested properties plus ADS paths. The bd39ef1 Windows build/compile checkpoint includes these follow-ups; the new regression cases were compiled but not executed on this development-branch run.


**Material-package validation follow-up (Windows build/compile verified at bd39ef1; regression execution pending):** recursive duplicate-property scanning for the Xbox 360 material pipeline and shader-binding manifests now honors cancellation. Added a pre-cancelled verification regression. The material verifier still validates both manifests, shader references and texture integrity; this increment improves responsiveness during large manifest validation.


**Xenos 3D volume mip-package increment (Windows WPF Release build and regression-project compilation verified at `575a94c`; latest chunked-write cancellation refinement pending CI):** added a depth-aware 3D volume mip-package builder using the existing Xenos 3D tiler and endian conversion, a strict bounded JSON 3D plan reader, depth-aware manifest validation, and 2D/3D selection in the explicit mip-package WPF window. Regressions cover plan parsing, duplicate/invalid-depth plans, volume package output/source hash verification, depth-tampered manifests and cancellation. This remains intermediate linear block data: it does not infer PS4/game-specific metadata or produce a native XPR/XG resource. Full regression execution is still deferred.



**Latest source-read and metadata-correlation increment (pending Windows verification):** GLB geometry import now holds one read-only source handle across structural inspection and extraction, reads the bounded file in cancellation-aware chunks, and rejects early EOF. DDS inspection now derives file-size and payload bounds from one opened handle; BC2/BC3 decoding holds a read-only handle across inspection and pixel extraction to prevent the source changing between passes. Xenos mip-manifest duplicate-property traversal now checks cancellation recursively. PS4 game-folder metadata matching now refuses the proximity fallback when a directory contains multiple PKGs and one adjacent SFO; a regression fixture ensures one SFO is not assigned to multiple packages. The last passing Windows checkpoint predates the DDS decoder and PS4 correlation changes; these latest follow-ups require a fresh Windows build/compile.

**Latest implementation increment (not yet Windows-verified):** branch commit chain `31b557e` plus `7e08127`, `7840148`, `854ea16` and `c6ad19d` extends the material/shader pipeline with a dedicated package verifier, explicit SHA-256 algorithm declaration checks, texture hashing and byte-count verification on the same opened read-only stream, a 512 MiB streaming bound, a one-million-submesh verification cap, and focused regressions for unsupported integrity algorithms and pre-cancelled verification. The full regression suite (including the user's approximately 700-file run) is intentionally deferred while implementation continues; do not count this increment as verified until a later focused or full Windows build/test checkpoint.
**Latest Part E verification layer (not yet Windows-verified):** `Xbox360TextureMipPackageVerifier` validates schema and SHA-256 declarations, sequential/contiguous mip records, dimensions/block sizes/endian modes, source-range bounds/non-overlap, output length and streamed output digest. It now also accepts the original source path and verifies its byte count and SHA-256 against the manifest, so both ends of the conversion can be checked. It also validates the recorded source basename, creation timestamp, conversion declaration and bounded limitation list. Focused tests cover intact output, tampered output, matching source and modified source rejection. These tests are added but intentionally unexecuted pending a focused Windows build; the full regression suite remains deferred. The application now exposes a dedicated **Build Explicit Xenos Mips** window, backed by a 64 KiB-bounded JSON plan reader that validates caller-supplied 2D mip descriptors and rejects overlapping source ranges, unknown JSON properties and numeric endian enum values. The UI runs the builder and then verifies both source and output hashes. Focused reader tests cover valid plans, overlapping ranges, numeric endian values, unknown fields and malformed JSON; workflow documentation was added; the window also guards against closing during active work. No Windows build/test has yet been run for this increment.

**Latest Part E increment (not yet Windows-verified):** added `Xbox360TextureMipPackageBuilder`, which turns the existing explicit Xenos 2D tiled-surface/mip converter into a publishable, auditable package. Callers supply every mip's source range, block dimensions, pitch, bytes-per-block and endian mode; the builder emits concatenated linear block data and a JSON manifest with per-level offsets/lengths plus source/output SHA-256 hashes. It uses bounded input/output sizes, read-only source access, cancellation checks, staging and no-overwrite publication. Focused regression fixtures cover two-level conversion, manifest integrity, overwrite rejection and pre-cancellation. This is an intermediate linear-block package, not native XPR/XG output, and it does not infer LEGO title-specific texture layouts. The new code and tests are pending Windows build/regression verification; the full suite remains deferred.

**Latest Part D follow-up (not yet Windows-verified):** game-folder analysis no longer pairs every adjacent PARAM.SFO with every PKG in a shared directory. It prefers a unique CONTENT_ID match, falls back only when there is exactly one adjacent PKG and one adjacent SFO, and reports ambiguous cases without inventing pairings. This prevents false cross-package identity mismatch warnings in folders containing multiple packages/metadata files. A regression fixture now covers the one-SFO/two-PKG ambiguity; Windows build/compile verification is pending.

**Latest Part D increment:** PS4 PKG inspection now holds one read-only source handle across header and entry-table reads, flags overlapping payload ranges, and blocks enumeration/extraction for invalid overlaps. Plaintext metadata extraction revalidates the complete header/table after acquiring its read-only handle, rejects duplicate allowlisted output paths, and keeps publication transactional. DAT/HDR inspection now uses bounded read-locked handles, supports cancellation during large CC4 record scans, and propagates cancellation from game-folder analysis.  
**Latest SFO integrity increment:** PARAM.SFO parsing now opens one bounded read-only handle, checks its actual length before allocating, and parses exactly the bytes read from that handle instead of relying on a separate FileInfo check followed by File.ReadAllBytes.  
**Latest Part G/H increment:** The main game-folder analysis action now has a Cancel Analysis control wired through directory inventory and TT Games metadata inspection. It captures the selected root at operation start so changing the folder cannot redirect an in-flight scan. The application also exports the detailed TT Games analysis as a separate JSON report alongside the general inventory report.  
**Latest material/shader work:** resolved MTL texture paths are normalized against an explicit safe root for portable shader plans; map-level alpha mode/cutoff options are applied before shader permutation selection; unsupported `map_RMA`, separate `map_Pr`/`map_Pm`, and `map_Ns` bindings receive explicit review guidance rather than being misrepresented as generated samplers.  
**Latest integrated batch:** In addition to PRs #27–#34, the branch now includes GLB bufferView/accessor and sparse-accessor structural validation, plus an initial GLB triangle-geometry extraction path to OBJ. The importer reads embedded FLOAT VEC3 positions, FLOAT or normalized signed BYTE/SHORT normals, FLOAT or normalized unsigned BYTE/SHORT UVs, and unsigned scalar triangle indices. It validates finite attributes and index ranges, enforces limits aligned with the downstream OBJ reader, honors cancellation, and stages output before publication. It now resolves active-scene node hierarchies, applies composed matrix/TRS world transforms to positions and inverse-transpose transforms to normals, expands multiple instances of shared meshes, and reverses winding for mirrored transforms. Regression fixtures have been added for normalized integer normals/UVs, translations, quaternion rotation, nested transforms, instancing, matrix transforms, mirrored winding, cyclic/multiple-parent graphs, conflicting matrix/TRS declarations, missing node tables and singular normal transforms; the scene-graph batch is pending Windows verification. A separate GLB material/texture extractor and WPF action now write a PBR material manifest and byte-identical embedded and URI-backed PNG/JPEG payloads (safe local relative files and base64 data URIs) with signature checks, path-traversal/reparse-point rejection, per-image/aggregate size limits, SHA-256 records, cancellation and staged folder publication; its new regression fixtures are also pending Windows verification. The earlier test-variable name collision reported by the user was fixed in `9922fdb`; this was a test compile error, not an importer runtime failure. The vertex-stream verifier nullable-flow warning fix is also included. Commits `9922fdb`, `e84d1b1`, `72d6e43`, `ff636be` and `5c719bc` extend the branch; fresh local verification is pending. Completion estimates remain unchanged until the latest scene-graph, material-extraction and combined-package batch passes the user's Windows build and regression run.  
The latest branch work adds `GlbToPsmbConversionService`: supported embedded GLB triangle geometry is staged to OBJ, passed through tangent-frame generation and the PSMB v2 exporter, read back with the production PSMB reader, and published as a separate `.psmb` file. A WPF **Convert GLB to PSMB** action and cancellation control expose the workflow. The conversion now also emits a sibling `.psmb.json` audit manifest with source/output SHA-256 hashes, byte lengths, geometry totals, production-reader validation status and explicit limitations. The source is hashed before and after conversion to detect mutation; existing mesh/sidecar files are protected from overwrite, and mesh publication is rolled back if sidecar publication fails. The UI displays the audit path and both hashes. Regressions cover successful read-back, audit metadata, existing mesh/sidecar protection and pre-cancellation. **Last verified feature checkpoint:** PR #34 merge commit `e514edc57e532b37ba359eba75fad8aff099dce9`. New GLB validation checkpoints: `67a8a76` (base metadata checks), `57f75a3` (sparse accessor validation), `929dce2` (sparse regression tests) and `d23f3f6` (nullable-flow warning fix).  
**Latest user-verified local checkpoint:** after pulling through commit `0ebeb3c`, the user ran the Windows .NET 10 WPF Release build successfully with **0 warnings / 0 errors** and the main regression suite with **693 passed / 0 failed**. This verifies the sparse-geometry importer changes, including sparse-only and sparse-overlay decoding, plus the GLB→PSMB audit-manifest tests. The user has now verified the zero-copy chunk-memory optimization and source-length consistency guard locally: Release build succeeded with 0 warnings/errors and **694 regression checks passed, 0 failed**. After that verified checkpoint, the importer gained active-scene traversal and node transforms; this newest implementation and its new synthetic regression fixtures have not yet been run locally. PR #34 head run [#1664](https://github.com/00abdohesham00/application/actions/runs/49366494479) also passed: main regression suite **678 passed**, semantic validation **17 passed**, shader generation **33 passed**, Xenos DDS tiler **71 passed**, source-asset cancellation **7 passed**, and vertex-stream package tests **13 passed**, all with 0 failures. The audit-manifest batch requires a fresh local build/regression run before it is counted as verified. The subsequent GLB scene-graph and PBR material/image extraction changes are also pending local Windows verification; no test run was performed for those changes. The latest follow-up adds safe URI-backed image extraction, sampler/UV-transform metadata and a combined transactional GLB asset package builder; new regression fixtures cover local/data URI image extraction, traversal/remote URL rejection, sampler/UV-transform metadata, malformed sampler enums, transactional package publication using a combined geometry+embedded-image GLB fixture, package-manifest verification, overwrite protection and cancellation. All follow-up regression additions await the next Windows verification run. PR #33's head run #1648 passed the 12-check vertex-stream suite including mid-write cancellation. PR #32's head run #1634 passed the initial 10 vertex-stream checks. PR #31 head and post-merge runs #1611/#1613 passed the five earlier suites. Optional vkd3d shader compilation was skipped because no compiler path was configured.

> This file is the single current progress snapshot. Older dated entries and previous percentage tables are historical evidence, not additional work to add to the current percentages.

Rooted source-inventory results are ordered by relative path for deterministic reporting even when filenames repeat in different subdirectories.

**BigTIFF extension coverage:** `.btf` and `.tf8` are now included in source texture inventory and extension-candidate triage; content signatures still take precedence over filenames.

The rooted inventory API also rejects reparse points in the root/ancestor path before reading any source file.

**Source inventory traceability increment (not yet Windows-verified):** rooted TT Games scans now preserve normalized relative paths for each signature classification. The report summary lists representative extension-mismatch, malformed-signature, and extension-only candidate paths instead of only aggregate counts. Inputs outside the selected root are skipped before being opened, with a warning; tests cover same-named files in different subfolders and an outside-root input.

TIFF fixtures now also exercise big-endian classic TIFF and malformed classic/BigTIFF header fields, including invalid BigTIFF offset-size and reserved values.

Truncated TIFF byte-order/magic prefixes are also explicitly rejected as malformed, with a short-prefix fixture.

Classic TIFF signatures accept `.tif`/`.tiff`; BigTIFF signatures additionally accept `.btf`/`.tf8`. A classic TIFF carrying a BigTIFF-only extension is explicitly reported as a mismatch.

**TIFF/BigTIFF triage increment (not yet Windows-verified):** classic TIFF now checks the first-IFD offset against file bounds; BigTIFF is identified separately and validates byte order, 8-byte offset-size declaration, reserved field, and first-IFD offset. Both little- and big-endian BigTIFF fixtures and a malformed offset fixture were added. No TIFF image decoding is implemented.

KTX2 checks now also reject non-square cubemaps and 3D textures with array layers, with focused malformed fixtures added. These checks remain header-level structural triage, not payload decoding.

**Latest source-container validation increment (not yet Windows-verified):** KTX2 identification now reads a bounded prefix large enough for its maximum 32-entry level index and checks index size, per-level offsets/lengths, file bounds, metadata overlap, metadata alignment, zero-levelCount base-level semantics, dimension-derived mip limits, and basic dimensional/cubemap consistency. For uncompressed levels it checks equal stored/uncompressed lengths and the guaranteed four-byte offset alignment; stronger texel-block-specific alignment and full DFD semantics remain intentionally unverified. It deliberately does not guess mip payload alignment because KTX2 alignment depends on texel-block size and supercompression. Focused fixtures now use a two-level synthetic container and exercise invalid metadata and level overlap. This only establishes structural plausibility; it does not decode KTX2 payloads, transcode Basis/UASTC, or produce Xbox 360 texture data.

**Latest source-inventory increment (not yet Windows-verified):** source signature triage now recognizes KTX2 (including its 80-byte header fields, valid type/dimension/face/level values, bounded DFD/KVD/SGD ranges, and truncated-header rejection), BMP (declared file size, DIB-header bounds and pixel offset after the complete DIB header; malformed layouts are explicitly flagged), and TIFF identifiers. KTX2 extension mismatches remain visible as signature/extension conflicts rather than being silently renamed. Focused regression fixtures cover KTX2 valid/mislabeled/truncated cases plus BMP and TIFF identification. These checks identify candidate container types only; they do not decode these formats or certify conversion. The new tests have not yet been executed on Windows.


**TGA palette-header increment (not yet Windows-verified):** raster header inspection now accepts structurally bounded indexed TGA variants (raw type 1 and RLE type 9), validates palette origin/length, 15/16/24/32-bit palette entries and 8/16-bit pixel indices, and rejects truncated palette payloads or palette declarations on non-indexed variants. Focused regression fixtures cover raw/RLE acceptance and malformed palette cases. This remains header metadata triage only; no TGA palette decoding or pixel conversion was added.


**TGA decode/conversion increment (not yet Windows-verified):** added a bounded `TgaTextureDecoder` for raw and RLE true-color, grayscale and indexed TGA, including palette expansion, 5:5:5:1 channels, alpha handling, origin normalization, index-range checks, packet bounds, cancellation and source reparse-point rejection. `TextureConversionService` now accepts `.tga` inputs and routes them through the decoder before PNG/BMP/JPEG/TIFF encoding. Focused regressions cover indexed raw/RLE decoding, palette-index rejection, truncated pixel data, and indexed-TGA-to-PNG conversion. This does not add Xenos tiling or certify native Xbox 360 output.


**TGA inventory integration (not yet Windows-verified):** `.tga` files are now represented as `TgaTexture` extension candidates in source-asset inventory. Because TGA has no reliable fixed file signature, inventory does not label it signature-verified; the format-specific bounded TGA inspector/decoder performs the structural validation instead. A focused regression protects this distinction.


**TGA workflow integration (not yet Windows-verified):** the main window now includes `.tga` in supported texture selection, the batch-conversion picker, material texture previews and the selected-texture inspection action. TGA previews use the new decoder and display normalized BGRA32 pixels; the UI explicitly avoids implying that this is native Xenos conversion. Additional decoder regressions cover raw 24-bit true-color, 8-bit grayscale and bottom-origin row normalization.


**TGA 15-bit true-color support (not yet Windows-verified):** the TGA decoder and header inspector now accept 15-bit true-color pixels in addition to 16/24/32-bit variants. The decoder expands the 5:5:5 channels to opaque BGRA32; the reserved high bit is not treated as alpha for 15-bit data. Focused regressions cover both header recognition and decoded pixel values.


**Latest follow-up (not yet Windows-verified):** TGA decoding now also supports 15-bit true-color pixels, and regression coverage exercises malformed RLE packet lengths/payloads, right-origin normalization and 32-bit alpha preservation. The Xenos mip-package verifier now enforces the same 1–8192 block dimension bounds as the plan reader, including the height axis; a tampered-manifest regression covers the previously looser verifier check. The latest branch test run must complete before these additions are treated as verified.


**Xenos mip JSON hardening (not yet Windows-verified):** the explicit 2D mip-plan reader and package verifier now reject duplicate JSON property names before deserialization (case-sensitive for plans, case-insensitive for manifests). The verifier's mip dimension bounds now match the plan reader on both width and height. Focused regressions cover duplicate plan/manifest fields and oversized manifest dimensions.


**TGA header/decoder consistency follow-up (not yet Windows-verified):** the header inspector now validates per-format attribute-bit declarations against the same limits used by the pixel decoder, including indexed palette entry depth, 15/16-bit true color, 32-bit alpha, and grayscale-alpha variants. A malformed 24-bit palette attribute declaration is covered by a regression.

## Consolidated progress

The percentages below are engineering-completion estimates against the intended end-to-end porting goal, not percentages of code written or proof of a playable port. They are intentionally held stable until a meaningful capability is completed and verified.

| Part | Scope | Completion |
|---|---|---:|
| A | 3D models, mesh repair, skeletal interchange and hierarchy preparation | **70%** |
| B | Texture inspection, raster/DDS decoding and Xenos layout primitives | **58%** |
| C | Materials, shader analysis and target shader pipeline | **35%** |
| D | PS4 package/archive metadata and structural analysis | **38%** |
| E | Xbox 360 asset adaptation and target-format preparation | **33%** |
| F | Runtime, executable generation and playable-port integration | **0%** |
| G | Windows desktop application, workflows and integration | **82%** |
| H | Regression coverage, verification, documentation and release readiness | **85%** |
| **Overall** | **Conservative engineering estimate weighted toward end-to-end porting capability** | **38%** |

The overall estimate is intentionally lower than a simple average of the tooling sections: the end-to-end goal depends on game-specific source decoding, native Xbox 360 resource generation and a playable executable. Those critical-path capabilities are still absent, so desktop tooling and synthetic tests do not count as a mostly completed game port. This 38% figure is an engineering estimate, not a measured percentage of game assets converted or proof of a playable build.


## What is actually implemented

### A — Models and skeletal preparation
- Hardened the GLB geometry importer after the 694-test checkpoint: JSON/BIN chunks now use zero-copy read-only memory slices over the bounded source buffer, a source-length consistency guard detects changes between inspection and import, and strided index bufferViews are rejected with a no-partial-output regression. These newest changes are pending local verification.
- Added `GlbGeometryImporter` as the first geometry-decoding bridge from GLB into the existing OBJ preparation/PSMB workflow. It exports triangle geometry from embedded FLOAT VEC3 POSITION, FLOAT or normalized signed BYTE/SHORT NORMAL and FLOAT or normalized unsigned BYTE/SHORT TEXCOORD_0 accessors, plus optional unsigned scalar indices. Base accessors may be bufferView-backed or sparse-only; sparse overrides are applied to supported float/normalized-integer attributes and scalar indices after validating unique, increasing in-range sparse positions and bounded tightly packed payloads. It validates finite attributes and final index bounds, aligns geometry limits with the downstream OBJ loader, and stages the OBJ before publication. Synthetic regressions cover an attribute-preserving triangle OBJ reload, invalid-index rejection, sparse-only positions, sparse overlays and sparse triangle indices. It omits material binding in the mesh payload, skinning, morphs and animation. The separate material extractor supports embedded PNG/JPEG bufferViews, safe local relative PNG/JPEG files, base64 PNG/JPEG data URIs and selected glTF PBR factors, texture sampler state and KHR_texture_transform metadata; remote image URLs, applying texture transforms to UVs, shader generation and Xenos packing remain unsupported.
- OBJ import, bounded parsing, validated concave-polygon triangulation, material-separated mesh parts, topology diagnostics and non-destructive repair.
- Indexed PSMB v1 intermediate export/read-back validation, 16-bit partitioning, transforms and winding correction.
- Engine-neutral skeletal mesh/skin-weight and optional local-space animation JSON interchange, strict validation, bounded file size, atomic publication and cancellation checks.
- Deterministic parent-before-child skeleton reordering with remapping of skin weights and animation tracks.
- Added a neutral coordinate-conversion service for uniform scale and explicit axis reflections; it converts positions, inverse-bind matrices, local animation translations/rotations and triangle winding while preserving weights and joint indices. It explicitly rejects texture-V flips and does not infer proprietary game conventions.
- Added seven regression cases covering identity preservation, scale/reflection/winding, inverse-bind translation scaling, animation translation/rotation, texture-V rejection, pre-cancellation and float32 scale underflow.
- Added a WPF toolbar workflow with scale and axis-reflection options, background execution, separate output selection, source-file preservation, and clear neutral-interchange limitations.
- Added a cancellation button wired through file loading, coordinate conversion and atomic save. Added regression checks for pre-cancelled skeletal file loading and saving; Windows CI verified **598 passed, 0 failed** at `2ebb38e`.
- Hardened toolbar initialization so the cancel control is wired whether the conversion button is newly created or already present. The latest initialization-only fix at `189cd54` is pending its own CI run.
- GLB 2.0 structural inspection validates bufferView ranges/references and alignment, stride/target metadata, accessor component/type/count/alignment and byte ranges, sparse-only and sparse-overlay accessor ranges, sparse index component types and sparse-view restrictions, and node-to-mesh references. Six regression cases cover ordinary accessor validity/bounds, node references, valid sparse-only accessors, sparse-value overflow and forbidden sparse byteStride. Sparse index values are not read; this remains structural validation, not geometry decoding or PSMB conversion.
- **Not complete:** proprietary PS4 model/skeleton/animation decoding, game-specific bind-pose conversion, retargeting, LOD/collision conventions and Xbox-native skinning output. GLB material extraction now captures selected PBR metadata, sampler/UV-transform metadata and embedded/local/data-URI PNG/JPEG bytes, and the combined package builder inventories all outputs; it does not perform shader generation or platform texture conversion.

### B — Textures
- PPM and common raster inspection/conversion; DDS metadata and top-mip decoding for supported linear and BC formats, including DXGI R16G16B16A16_FLOAT, R16G16_FLOAT and R16_FLOAT preview with explicit finite-value clamping and non-finite handling. Supported DXGI R16-family formats route through texture conversion and can export validated PNG output; alpha metadata for premultiplied, opaque and custom modes is surfaced, with opaque mode applied to preview alpha. Added synthetic fixtures for padded rows, clamping, undersized pitch and truncation.
- Bounded Xenos 2D/3D address, untile, endian and explicit mip-chain primitives, descriptor validation and storage estimates. Merged PR #27 adds BC1/BC2/BC3/BC5 DDS conversion into independently allocated 2D-tiled intermediate mip payloads, a SHA-256 manifest/verifier and per-mip untile round-trip checks. The feature is explicitly not a packed-mip-tail or native XPR/XG writer.
- **Not complete:** automatic PS4 texture-resource discovery, all platform-specific formats, packed mip tails, full cube/array resource handling, authoritative native resource headers/fetch constants and hardware validation. The current package is an application-defined intermediate, not a console-ready texture resource.

### C — Materials and shaders
- MTL conversion to material manifests, including legacy and selected PBR properties and texture references.
- Generates Shader Model 3 HLSL source and per-material shader/sampler/constant bindings from matching MTL + PSMB v2 inputs. Normal-mapped submeshes require validated tangent frames; the package records source and bundled-texture SHA-256 hashes and copies referenced textures unchanged.
- The desktop workflow now supports cancellation through parsing, mesh validation, shader generation, hashing, texture copying and staged publication. Timestamped output directories and no-overwrite publication are retained; a pre-cancelled pipeline regression verifies no output is published.
- **Not complete:** Xbox 360 XDK shader-bytecode compilation, verified binding against the actual target renderer, runtime material mapping and visual/hardware validation. HLSL source generation is not proof of XDK acceptance.

### D — PS4/archive analysis
- Latest verified hardening: PKG header and entry-table inspection use one read-only handle; overlapping entry payload ranges are reported and rejected by full entry enumeration. The plaintext metadata extractor rechecks the complete header/table after it acquires its source handle, rejects duplicate allowlisted destinations, and rolls back staged files on failure.
- DAT/HDR metadata inspection now holds bounded read-only handles while checking offsets, validates CC4 payload metadata with periodic cancellation checks, and receives the game-analysis cancellation token. These checks improve inspection integrity; they do not decode or extract proprietary game archives.
- CC4 payload-overlap analysis now identifies exact aliases from adjacent sorted ranges instead of maintaining a second hash set. This lowers peak memory use for large, bounded metadata tables while preserving separate exact-alias and partial-overlap counts.
- Bounded, read-only PS4 PKG/SFO metadata inspection and structural inspection of supported DAT/HDR/CC4 data, including range/overlap checks and cautious wrapper-signature triage.
- **Not complete:** encrypted PFS extraction, proprietary member decompression and game-specific archive interpretation. Candidate signatures are not proof of a decoder.

### E — Xbox 360 adaptation
- Engine-neutral prepared packages, mesh intermediates, compatibility reports, resource estimates and Xenos texture-layout primitives.
- Merged PR #27 adds a bounded DDS-to-Xenos tiled-mip intermediate package workflow for BC1/BC2/BC3/BC5, with per-level dimensions/pitch/endian metadata, integrity hashes, strict package verification and untile round-trip checks.
- Merged PR #32 adds a PSMB v1/v2-to-vertex-stream intermediate: per-submesh FLOAT3 positions, normalized SHORT4N normals and optional tangents, FLOAT16_2 UVs, UInt16 indices, SHA-256 manifests, staged publication and read-back validation. The WPF main window exposes Export Vertex Streams and Cancel Vertex Streams.
- Merged PR #34 integrates optional vertex-stream generation into the dependency-closed package workflow. The user can prepare selected OBJ files/dependencies, generate PSMB v2 meshes, optionally create a verified vertex-stream package for each PSMB, and hash the complete output with the outer package manifest. The entire workflow uses one cancellation token and a unique sibling staging directory; the final package folder is published only after all stages succeed.
- **Not complete:** authoritative per-game target asset specifications, packed mip tails, native XPR/XG resource headers, GPU fetch constants, XDK-validated native vertex declarations, SDK packaging and target-engine integration. The vertex-stream package remains application-defined and is not a native console resource.

### F — Runtime and executable
- Runtime planning and compatibility groundwork only.
- **Not complete:** a playable port, native XEX, game executable rebuild, complete runtime integration or verified target launch. No percentage in this report should be read as evidence that a playable build exists.

### G — Desktop application
- Existing WPF application, asset browsing/analysis, compatibility dashboard, mesh diagnostics/repair, texture conversion/preview, prepared-package workflow, reports and skeletal validation/normalization actions. Skeletal validation and hierarchy normalization execute off the WPF UI thread. Xenos DDS tiled-mip export, material-shader generation, source audit, plaintext PKG metadata extraction and PSMB vertex-stream package generation are accessible from the desktop.
- The dependency-closed package workflow now has an optional vertex-stream checkbox and Cancel package button. It passes one cancellation token through OBJ preparation, PSMB conversion, optional vertex-stream generation and outer manifest hashing. It builds under a unique sibling staging directory and publishes the final directory atomically only after the complete package is ready. Cancel Audit and Cancel PKG controls also pass cancellation through duplicate hashing/readiness analysis and plaintext PKG entry copying, with staged cleanup.
- **Not complete:** full end-to-end guided workflow, consistent determinate progress across every long-running operation, comprehensive UI walkthrough and usability polish.

### H — Verification and release readiness
- Latest verified Windows .NET 10 CI run #1664: WPF Release build **0 warnings / 0 errors**; main regression suite **678 passed / 0 failed**; semantic validation **17 passed / 0 failed**; shader generation **33 passed / 0 failed**; Xenos DDS tiler **71 passed / 0 failed**; source-asset cancellation harness **7 passed / 0 failed**; vertex-stream package harness **13 passed / 0 failed**. PR #34's tested head was merged to `part-a-development` as `e514edc`.
- Regression coverage includes synthetic mesh, texture, package, validation, skeletal interchange, shader package cancellation, Xenos tiled-mip package integrity, source-audit/PKG extraction cancellation including mid-copy cleanup, PSMB v1/v2 vertex-stream layout, integrity, index-bound validation, mid-write cancellation/staging cleanup, and the integrated OBJ -> prepared package -> PSMB -> vertex-stream -> outer manifest workflow.
- **Not complete:** testing against authorized real PS4/Xbox 360 game assets, visual UI walkthrough, target SDK/emulator/hardware validation, packaging/signing and final release acceptance.

## Verification rules

1. The 678/17/33/71/7/13 pass counts apply to PR #34 head `c7c7cd4` and are verified by Windows .NET 10 CI run `49366494479` (#1664). The user subsequently verified commit `0ebeb3c` locally with **693 passed / 0 failed** and a Release build with **0 warnings / 0 errors**. After that checkpoint, the importer was changed to use read-only memory slices over the single bounded GLB file buffer rather than copying JSON and BIN chunks into separate arrays, and it now checks source length consistency between inspection and import. A new regression rejects strided index bufferViews and verifies no OBJ is published. These follow-up changes are pending a fresh local build/test run.
2. Synthetic fixtures validate implemented algorithms and input handling; they do not prove compatibility with LEGO Batman 3 or another commercial game's proprietary assets.
3. PSMB, JSON material/skeletal manifests, HLSL shader source and tiled-mip packages are neutral or application-defined intermediates, not Xbox 360-native game resources.
4. The source-asset cancellation harness uses a synthetic PKG fixture; its pass result proves cancellation and staging cleanup only, not encrypted PFS extraction or proprietary game-content decoding.
5. The vertex-stream package harness validates the application-defined intermediate and cancellation cleanup only; it does not prove XDK declaration acceptance, native Xenos fetch behavior or hardware rendering.
6. The integrated prepared-package test uses a synthetic OBJ fixture; it proves the supported pipeline stages compose and that the outer manifest includes the vertex-stream outputs, not that a proprietary game asset can be rendered.
7. Do not claim a playable port, native XEX, PS4 decryption, DRM bypass or Xbox hardware certification unless those capabilities are implemented and independently verified.

## Next implementation priorities

1. Extend GLB decoding to normalized integer vertex attributes and additional supported primitive attributes, then add material/texture extraction with bounded embedded-image handling.
2. Continue cross-checking the supported Xenos texture and vertex-layout primitives against independent references; expand adversarial DDS, mip-chain, vertex-layout and package fixtures.
2. Define authoritative native vertex declarations and GPU fetch constants, then map the current application-defined vertex streams only when XDK/toolchain evidence is available.
3. Define the target texture resource descriptor, including verified format, pitch, endian, mip and allocation rules; do not guess packed mip tails or native XPR/XG headers.
4. Research and implement native resource contracts only where authoritative format evidence and a legitimate toolchain are available.
5. Improve the material pipeline toward renderer-facing binding contracts, then validate generated source with an available SM3 compiler and ultimately the target toolchain.
6. Continue bounded PS4 metadata and proprietary-container research without claiming encrypted PFS extraction or game-specific decoding prematurely.
7. Add determinate progress and cancellation consistently to remaining long-running WPF operations, with cleanup and no-partial-output regression coverage.
8. Run real-asset validation only when authorized sample assets and the relevant formats are available; target-game tests remain separate from synthetic CI.

## Local pull and verification

The active development branch for the current continuation is `claude-code-development`. Run from the repository root in PowerShell:

```powershell
git checkout claude-code-development
git pull --ff-only origin claude-code-development
dotnet build .\PortingStudio\PortingStudio.csproj -c Release
dotnet run --project .\Tests\PortingStudio.RegressionTests.csproj -c Release -- .\DemoAssets\PortingStudioDemoGame
```

The local pull brings down the branch commits that are actually pushed to GitHub. It cannot pull an unpushed local bundle from another machine/session.


**Development verification policy:** GitHub Actions continues to build the WPF application on development-branch pushes. The full regression suites are now gated to main, pull requests, or a manual workflow dispatch with `run_full_regression=true`, matching the decision to defer the large suite during active feature implementation. The workflow run already triggered before this policy change may still be running the previous full-suite configuration.


**CI follow-up:** The prior Windows run successfully built the WPF application but the regression executable stopped when the explicit mip-plan reader failed to map documented camel-case JSON names to PascalCase record properties. The reader now uses an explicit camel-case naming policy while retaining case-sensitive matching and rejection of unknown properties; the focused test serializer now emits camel-case JSON. This fix is committed but awaits the next Windows build / manual focused verification.


## 2026-12-18 — Desktop DDS Xenos export integration

- Added a toolbar action for the selected DDS asset, limited to single non-cubemap 2D BC2/BC3 textures.
- The workflow chooses a 32-block-aligned top-mip pitch, creates the existing tiled-surface package, and requires SHA-256 plus original-source replay verification before reporting success.
- Added a dedicated cancellation control and pass the token through inspection, conversion and verification.
- The output is an intermediate Xenos tiled block surface only. It does not create native XPR/XG resources, convert lower mips, infer game-specific formats, or provide runtime bindings.
- Windows WPF build and regression-project compilation for this UI increment are pending CI. Existing service regression fixtures cover the BC3 conversion and verifier path; the development-branch workflow skips full regression execution.

## 2026-12-18 — DDS BC mip-chain package workflow

- Added a BC1/BC2/BC3/BC5 DDS mip-chain package builder and a desktop toolbar action.
- The workflow validates a single 2D non-cubemap source, reads a bounded source snapshot, tiles each declared mip independently, checks source identity/metadata consistency, and writes hash-inventoried payloads.
- The UI supports cancellation, keeps generated output outside the source project, and verifies the resulting mip package before reporting success.
- Regression coverage includes BC1, BC3 and BC5 ATI2 package generation/verification, source identity, duplicate-property rejection, payload-tampering detection and pre-cancellation. CI execution is pending; do not interpret compilation as execution.
- Package manifests preserve the source filename, byte count and SHA-256; the verifier can verify the original source file and rejects source mismatches, incomplete identity and duplicate JSON properties.
- This remains an intermediate asset-data workflow, not a native XPR/XG resource or a complete game port. Packed mip tails, title-specific metadata and runtime bindings are not generated.


## 2026-12-18 — Verified extraction and vertex-stream hardening checkpoint

This section supersedes older "awaiting verification" notes above for the workflows listed here.

- **TT Games opaque DAT extraction:** staged output is independently reopened and verified before publication. The verifier checks every file and directory, rejects unexpected nested/empty folders and reparse points, and bounds its inventory walk. The extractor now rejects linked output-parent ancestors before creating anything and checks its private staging directory.
- **PS4 plaintext PKG metadata:** read-back verification audits the exact allowlisted file and directory tree without recursively following reparse points. Unexpected empty folders are rejected; the allowlist is reused rather than allocated for each report entry.
- **Xbox 360 vertex-stream intermediate:** manifest parsing is bounded and strict (duplicate/case-variant keys, unknown nested properties, comments, excessive depth, path traversal and unexpected files/directories are rejected). The source filename is validated as a leaf name. Tangent residuals are orthogonalized against the normalized normal before packing; invalid/degenerate frames and handedness remain rejected by PSMB input validation.
- Development CI now runs the focused vertex-stream tests on each push, alongside the existing TT Games and PS4 metadata/fingerprint checks.

**Windows CI evidence:** pull-request workflow run `50376460015` completed successfully for code commit `edd2cd0ca5fc8b0d1e80f90bda5397da5e8d67d3`:
- WPF Release build and regression-project compilation: passed, 0 warnings / 0 errors.
- TT Games opaque extraction: **35 passed / 0 failed**.
- Xbox 360 vertex streams: **20 passed / 0 failed**.
- PS4 metadata focused checks: passed.
- PS4 PKG fingerprint focused checks: passed.
- Full broad regression, semantic, shader and Xenos suites remain intentionally deferred on this development-branch workflow; this run is not evidence of a real-game or console-runtime port.

The branch has since received documentation-only updates and additional focused validation metadata. Do not treat the CI checkpoint above as native Xbox 360 format/runtime validation.


## 2026-12-18 — Strict PS4 report verification checkpoint

The PS4 plaintext metadata read-back verifier now validates the extraction report's JSON structure before deserialization: bounded depth/size, object root, no comments, duplicate/case-variant property rejection, unknown root/nested property rejection, and correct array shapes. Added regression coverage for duplicate root properties, unknown extracted-entry fields, non-object roots and comments. The report is read through a bounded handle and checked for unexpected growth.

**Windows CI:** workflow run `50377446903` for code commit `11a35b67c6bef56918e56205c480583894a1bc3d` passed:
- WPF Release build: passed.
- Regression project compilation: passed.
- TT Games opaque extraction: passed (35 tests).
- Xbox 360 vertex-stream tests: passed (20 tests).
- PS4 metadata focused checks: passed, including the new strict report JSON tests.
- PS4 PKG fingerprint focused checks: passed.
- Full regression, semantic validation, shader generation and Xenos tiler executions were skipped by the active development workflow policy.


## 2026-12-18 — Required PS4 report fields and final focused verification

The PS4 metadata report validator now requires every root, extracted-entry and skipped-entry schema property to be present. The regression test removes a required root field using a JSON DOM (not fragile string matching) and confirms rejection. The previous strict checks for duplicate/case-variant fields, unknown fields, comments, non-object roots and malformed arrays remain covered.

**Latest Windows CI:** pull-request run `50378473749` passed for commit `d9063e91301769eac71ab81a48ba4d6b604211a3`:
- WPF Release build: passed.
- Regression project compilation: passed.
- TT Games opaque extraction: passed.
- Xbox 360 vertex-stream focused tests: passed.
- PS4 metadata focused checks: passed, including required-field rejection.
- PS4 PKG fingerprint focused checks: passed.
- Full regression, semantic, shader and Xenos tiler execution was skipped by the active development workflow policy.


**New PS4 package comparison feature (CI pending):** added a bounded Ps4PkgFingerprintComparisonService and WPF **Compare Two PKGs** workflow. Users select a baseline and newer authorized PKG; the app fingerprints each raw entry and produces a JSON diff classifying entry IDs as unchanged, changed, added, removed or ambiguous. Duplicate IDs are explicitly ambiguous rather than guessed; offsets are ignored; ciphertext remains raw bytes. Added focused tests for all five classifications, invalid hash rejection and cancellation. This is a package-level byte comparison, not semantic game-asset diffing.


**Latest TT Games parser coverage (Windows CI passed):** added synthetic CC4/0TAD HDR fixtures to the focused extraction test project. The fixtures exercise physical record types -13, -12, -10 and -9, including compressed metadata and the split high/low payload offset, plus out-of-bounds, truncated-table and cancellation cases. This is parser regression coverage against controlled fixtures, not proof of the layout for a specific retail LEGO build. Commit `a803dd3d9f2a336f44ad1013506e8aca0ebb7c19` passed GitHub Actions run `50381081973`: WPF Release build, regression project compilation, TT Games extraction tests, Xbox 360 vertex-stream tests, PS4 metadata tests and PS4 PKG fingerprint/comparison tests. Full regression, semantic, shader and Xenos tiler suites were skipped by development workflow policy.


## Prepared-package vertex-stream batch conversion

The prepared asset-package build now automatically converts every generated PSMB intermediate into an application-defined vertex/index stream package under `Xbox360-Preparation/VertexStreams`. The batch is staged and published as one directory, each model package is independently read-back verified, and a batch JSON report records model/submesh/vertex/triangle totals and limitations. The final prepared-package manifest is generated after this stage so it includes the vertex and index payloads.

The batch supports up to 256 PSMB models, nested relative paths, cancellation, no-overwrite behavior and reparse-point rejection. It is still not a native XDK vertex declaration, XG/XPR resource, or game-ready mesh. Skinning, morphs, animation, LODs and collision are not represented. Multi-model synthetic integration coverage is included in the Xbox 360 vertex-stream focused test executable.


## 2026-12-18 — Skinned GLB to neutral skeletal interchange

Added `GlbSkeletalInterchangeImporter` and a WPF `Import Skinned GLB` action. The importer supports one embedded GLB 2.0 skinned mesh node, one skin (up to 256 joints), triangle-list primitives, POSITION, JOINTS_0, WEIGHTS_0, optional indices and optional inverse-bind matrices. It resolves joint ancestry through intermediary non-joint nodes, normalizes positive per-vertex influences, applies bounded input checks, and validates the resulting neutral skeletal mesh before saving a `.psskel.json` interchange file.

A new `SkeletalGlbImport.Tests` focused project builds a synthetic binary GLB and checks the successful import, weight normalization, index retention, invalid joint rejection, malformed container rejection and cancellation. The CI workflow now builds and runs this focused test project.

This closes the skinned-GLB input gap only. It does not decode PS4 proprietary/encrypted source assets, import GLB animation clips or morph targets, carry materials/normals/UVs into this skeletal interchange, or generate native Xbox 360 skinning/palette/animation resources. No LEGO game asset or console runtime validation has been performed.


## 2026-12-18 — Skeletal joint-palette partitioning

Added SkeletalPalettePartitionService to split a validated neutral skinned mesh into deterministic triangle batches constrained by a local joint palette (conservative planner ceiling: 75). It preserves triangle order, creates a per-batch global-joint map, remaps vertex influences to palette-local joint indices, duplicates shared vertices across batch boundaries, and validates generated local indices and normalized weights. The WPF Model Preview toolbar now exposes **Partition Skeletal Palettes**, which saves a versioned .pspalette.json payload through an atomic, bounded file writer.

A focused SkeletalPalettePartition.Tests project checks deterministic partitioning, triangle preservation, palette bounds, cross-batch vertex duplication, local-to-global joint mapping, impossible palette limits, invalid configuration and cancellation. CI builds and runs the new test project.

This is a target-neutral palette planning artifact, not proof of a fixed Xbox 360 hardware palette limit and not a native Xbox 360 vertex/fetch/shader/animation resource. It does not solve source game decoding or runtime compatibility.


## 2026-12-18 — GLB skeletal animation import

Extended the skinned GLB importer to read one embedded glTF 2.0 animation clip in addition to mesh/skeleton/skin data. LINEAR translation, rotation and scale channels targeting selected skin joints are imported; channel timelines are merged per joint, vector values are linearly sampled, and quaternion values use spherical interpolation. Unanimated TRS properties use node defaults. The existing versioned skeletal interchange writer now persists the clip and the WPF import summary reports clip, track and keyframe counts.

The focused GLB tests now include a synthetic animated skinned triangle, animation round-trip through .psskel.json, and rejection of unsupported STEP interpolation. Multiple clips, CUBICSPLINE, morph weights, non-joint targets, reused samplers and matrix-authored animated joints are rejected explicitly. This does not decode proprietary PS4 animation files or generate native Xbox 360 animation resources.


## 2026-12-18 — Eight-influence skinned GLB support

Expanded the skinned GLB importer to accept optional JOINTS_1/WEIGHTS_1 alongside the required JOINTS_0/WEIGHTS_0 pair. The two sets are combined into up to eight influences per vertex, duplicate references to the same joint are merged, and positive weights are normalized as one set before the skeletal validator runs. Incomplete second-set attribute pairs are rejected. Focused GLB fixture now uses two joints, both influence sets, and an animated child joint.

This improves neutral glTF interchange coverage; it does not prove the target game uses eight influences or that the target runtime accepts the same skinning layout.


**2026-12-18 — Prepared-package skeletal integration (CI pending):** added a package integration service that copies a validated neutral `.psskel.json` (including optional animation) into `Xbox360-Preparation/SkeletalAssets`, generates a palette-partition sidecar, creates a supplemental full-package SHA-256 manifest, and independently verifies that manifest before success. The original package manifest is not overwritten; `package-manifest.skeletal.json` is the authoritative supplemental inventory after this operation. The service refuses existing skeletal outputs, bounds source size, copies with cancellation checks, and rolls back newly published sidecars if manifest verification fails. Added a focused Windows test project for successful integration, mesh/weight round-trip, manifest verification, overwrite refusal and cancellation; the development workflow now runs it. This remains neutral skeletal interchange and palette planning, not native Xbox 360 skinning or animation resources. CI is pending.


**2026-12-18 — Combined GLB skeletal package integration (CI pending):** the GLB asset-package builder now detects skinned mesh nodes and, for the importer's supported single-skinned-node subset, writes a validated `skeletal/skeleton.psskel.json` containing skeleton, mesh, skin weights and optional supported animation plus a `skeletal/skeleton.pspalette.json` palette-planning sidecar. Existing static geometry PSMB and material/image extraction remain in the package. The WPF package summary now reports skeletal joints and animation counts/paths. The skeletal GLB focused test builds a complete combined package, reloads packaged animation and verifies the SHA-256 package manifest. Static GLBs continue without skeletal sidecars. This does not generate native Xbox 360 skinning/animation resources. CI is pending.


**2026-12-18 — Skeletal palette sidecar verification (CI pending):** added a bounded read-back loader/validator for versioned `.pspalette.json` sidecars. It validates schema, size/count bounds, palette uniqueness/limits, local joint indices, finite normalized weights, local index buffers, aggregate counts, and—when given the source mesh—global joint mapping, source positions, influence preservation and source triangle order. Both GLB combined-package generation and standalone prepared-package skeletal integration now reload and source-validate the palette sidecar before reporting success. Focused palette tests cover valid round-trip and corrupted local joint indices. GLB package metadata schema bumped to v2 for its new optional skeletal section. CI pending.


**2026-12-18 — Skeletal sidecars in package semantic validation (CI pending):** extended `PreparedPackageSemanticValidator` to discover paired `.psskel.json` / `.pspalette.json` sidecars, reject missing partners, validate the interchange and cross-check palette data against the source mesh. Validation now checks palette-local indices, normalized weights, global-joint mappings, source positions/influences and triangle order. Semantic result/report schema is v2 and exposes skeletal/palette verification counts. Added synthetic valid-pair and missing-palette tests. CI pending.


**2026-12-18 — Skeletal sidecar validation hardening and CI coverage (CI pending):** tightened palette sidecar loading with aggregate safety bounds, sequential batch IDs, non-negative/in-range global joint references, and cancellation checks during vertex/index validation. Semantic validation tests now run on every development-branch push rather than being deferred to the full-regression opt-in. This makes the new paired skeletal-sidecar validation continuously exercised.


**2026-12-18 — GLB package semantic gate (CI pending):** the combined GLB builder now runs prepared-package semantic validation before publishing. It validates extracted MTL texture references and skeletal sidecars (including source-mesh/palette correspondence), writes a package-local semantic report, and includes that report in the final SHA-256 manifest. Invalid semantic packages are rejected before publication. The WPF completion summary shows the report path and skeletal sidecar validation counts. Focused GLB package tests now assert the semantic report, skeletal validation counts and final manifest. CI pending.


**2026-12-18 — Skinned vertex/index stream output (CI pending):** added `Xbox360SkinnedVertexStreamPackageWriter`, a separate versioned 60-byte vertex layout (FLOAT3 position, eight UInt16 palette-local joint indices, eight FLOAT32 weights) plus UInt32 index buffers for each palette batch. The writer validates source skeleton and palette, writes bounded staged payloads, hashes each binary, and reads the package back to verify sizes, hashes, finite positions/weights, local joint ranges and index ranges. Standalone prepared-package skeletal integration and combined GLB package generation now include these skinned streams. WPF summaries report batch and payload sizes. Focused tests cover layout, payload round-trip and tamper rejection. This remains an application-defined intermediate, not native XDK/XG/XPR output. CI pending.


**2026-12-18 — Skinned stream CI correction (rerun pending):** first workflow for the new skinned stream writer found one C# compile error: a relational pattern used a non-constant manifest field as its upper bound. Replaced that expression with ordinary numeric comparisons. Also strengthened the stream manifest with output vertex/triangle totals and exact attribute-layout validation. The initial run failed at WPF compilation before tests; the corrected commit is awaiting a fresh Windows build.


**2026-12-18 — GLB skinned-stream wiring correction (CI pending):** the new writer and prepared-package path compiled, but the focused GLB package test found that the builder's skinned-stream writer call had not actually been inserted (the manifest result fields existed but the writer result remained null). Wired the palette sidecar read-back and skinned-stream writer into the GLB builder's skinned-node branch. The prior workflow passed WPF build and test-project compilation, then failed at this focused integration assertion. New CI pending.


**2026-12-18 — Skinned stream binary-layout regression coverage (CI pending):** extended focused tests to inspect raw vertex/index bytes at the documented offsets: FLOAT32 position, palette-local UInt16 blend index, FLOAT32 blend weight, and UInt32 triangle indices. Added prepared-package integration assertions for the skinned stream manifest/batch/payload and GLB package assertions that animation track/keyframe metadata survives into the skinned-stream manifest. Previous implementation commit `6bd0dc2` passed all configured focused CI checks; these additional assertions are pending.


**2026-12-18 — Shared coordinate conversion for GLB skeletal packages (CI pending):** corrected combined-package consistency when callers request scale/axis reflections. The GLB builder now applies the same scale and X/Y/Z reflection basis to skeletal positions, inverse-bind matrices, animation translations/rotations and triangle winding as the PSMB export. Texture-V flipping is intentionally excluded from skeletal coordinates. The effective transform is recorded in package metadata. Added a transformed skinned-GLB package regression test.


**2026-12-18 — Focused test compile correction (CI pending):** CI found that the new binary-layout test referenced `firstVertexPayload` before its declaration. Moved the declaration above the first payload read; no production code change was needed. The GLB transform implementation is included in this branch head and awaits the next CI run.


**2026-12-18 — Coordinate-transform scope correction (CI pending):** the first compile of the shared-transform change found that `effectiveTransform` was declared inside the skinned-GLB conditional but also recorded in package metadata outside that scope. Moved the defaulted transform declaration to the package-build scope; this is a compile-scope fix, not a behavior change.


---

## Latest verified checkpoint — 2026-12-18

**Branch:** `claude-code-development`  
**Verified implementation commit:** `8a63fb1b8cbce6c2bd4e09b168adb5d72447a1c6`  
**Windows CI:** [run #2716 — passed](https://github.com/00abdohesham00/application/actions/runs/50394051654)

The WPF Release build passed with 0 warnings and 0 errors. Regression project compilation passed. Focused tests passed for skeletal GLB import (including transformed package generation), skeletal palette partition and binary layout/tamper verification, prepared-package skeletal integration, TT Games DAT extraction, Xbox 360 static vertex streams, PS4 metadata, PS4 PKG fingerprinting, and prepared-package semantic validation. The full regression, shader generation, Xenos DDS tiler and source-cancellation suites remain deferred by the current workflow unless full regression is explicitly requested.

### Updated engineering estimates

| Section | Completion |
|---|---:|
| A — Mesh and geometry | 71% |
| B — Texture pipeline | 55% |
| C — Materials and shaders | 42% |
| D — PS4 package/input | 28% |
| E — Prepared package and validation | 72% |
| F — Native Xbox 360/runtime integration | 9% |
| G — Application UI/workflows | 52% |
| H — Testing/documentation/reliability | 72% |
| **Overall end-to-end project** | **45%** |

The skinned vertex-stream payloads are explicitly application-defined intermediates. They do not constitute native Xbox 360 XDK/XG/XPR resources or runtime compatibility.


**2026-12-18 — Skeletal-aware prepared-package dependency graph (CI pending):** extended dependency analysis beyond OBJ/MTL-only packages. It now supports skeletal-only prepared packages, links each `.psskel.json` interchange to its `.pspalette.json` partner, verifies optional sibling skinned-stream packages, and records per-batch vertex/index payload edges. Missing palette partners and corrupt stream payload references increase unresolved dependency counts. Added integration regression coverage using a skeletal-only prepared package. No native Xbox 360 format support is implied.


**2026-12-18 — Dependency graph corruption regression coverage (CI pending):** extended the skeletal integration suite to remove a required palette sidecar and tamper with a skinned vertex payload. The dependency graph must report both the missing paired sidecar and the failed payload-integrity verification as unresolved dependencies.


**2026-12-18 — Skinned stream semantic package gate (CI pending):** the prepared-package semantic validator now verifies each embedded skinned-stream package, every batch payload hash, and the stream manifest's source skeletal/palette filenames and SHA-256 values against the paired sidecars. GLB package summaries expose the verified stream-package count. Semantic report schema advanced to v3 with that count. Added tests for valid stream packages and payload tampering.


**2026-12-18 — Dependency graph regression string-literal correction:** CI caught malformed escaping in four test assertions that searched the serialized graph for quoted relationship names. Simplified those assertions to search the relationship values directly. Production code was not implicated; rerun pending.


---

## Latest verified development checkpoint — 2026-12-18

**Branch:** `claude-code-development`  
**Verified commit:** `db17e33f61b196fc25f083dd031598814c025ce4`  
**Windows CI:** [run #2725 — passed](https://github.com/00abdohesham00/application/actions/runs/50395774104)

### New implementation in this batch

- Prepared-package dependency analysis now accepts skeletal/GLB-oriented packages without requiring an OBJ model.
- Dependency graph links skeletal interchange to palette sidecars, skinned-stream manifests, and per-batch vertex/index payload files.
- The graph checks stream package payload hashes and reports missing palette partners or corrupted stream payloads as unresolved dependencies.
- Prepared-package semantic validation now verifies skinned-stream manifests, batch payload hashes, and source skeletal/palette hashes against the adjacent sidecars.
- Semantic validation report schema advanced to v3 with a skinned-stream package verification count; GLB build results and UI summary expose that count.
- Regression tests cover a valid skeletal-only package, missing palette sidecars, and tampered vertex payloads.

### CI evidence

- WPF Release build passed.
- Regression project compilation passed.
- Skeletal GLB import tests passed.
- Skeletal palette partition tests passed.
- Prepared-package skeletal integration and dependency graph tests passed.
- TT Games DAT extraction tests passed.
- Xbox 360 static vertex-stream tests passed.
- PS4 metadata and PKG fingerprint tests passed.
- Semantic validation tests passed, including skinned-stream tamper detection.
- Full regression, shader-generation, Xenos DDS tiler and source-cancellation suites were skipped by the workflow's opt-in condition.

### Updated engineering estimates

| Section | Completion |
|---|---:|
| A — Mesh and geometry | 71% |
| B — Texture pipeline | 55% |
| C — Materials and shaders | 42% |
| D — PS4 package/input | 28% |
| E — Prepared package and validation | 74% |
| F — Native Xbox 360/runtime integration | 9% |
| G — Application UI/workflows | 52% |
| H — Testing/documentation/reliability | 73% |
| **Overall end-to-end project** | **46%** |

These remain engineering estimates. No proprietary PS4 game assets or keys have been used for validation, and no native Xbox 360 resource/runtime compatibility is claimed.


**Documentation/CI confirmation:** the checkpoint documentation itself was committed at `cfb5970e69ef000cc947c70cc95d253e077de33c`; Windows CI run [#2727](https://github.com/00abdohesham00/application/actions/runs/50396185224) passed on that exact branch head. The latest code-bearing implementation remains `db17e33f61b196fc25f083dd031598814c025ce4`.


**2026-12-18 — Skeletal vertex attribute preservation (CI pending):** upgraded skeletal interchange to schema v2 while retaining schema-v1 read compatibility. Skinned GLB import now reads FLOAT NORMAL, TANGENT (including handedness), and TEXCOORD_0 accessors; validates optional semantic consistency/counts; and carries the data through mesh validation, coordinate conversion, palette partitioning and palette sidecar validation. Skinned stream payloads now use a 96-byte application-defined layout with optional attribute descriptors and updated blend offsets. Added synthetic GLB, v1 compatibility, coordinate reflection, partition preservation and binary read-back regression checks. This does not add additional UV sets, normalized integer attribute decoding, morph targets, or native Xbox resource output.


**Additional GLB attribute support (CI pending):** the skinned importer now accepts TEXCOORD_0 as FLOAT, normalized unsigned byte, or normalized unsigned short VEC2 data. The focused synthetic GLB fixture now uses normalized unsigned-short UVs and checks that the decoded coordinates survive import, interchange, partitioning and stream serialization.

**Normalized UV coverage expanded (CI pending):** added dedicated synthetic GLB cases for FLOAT, normalized unsigned-byte and normalized unsigned-short TEXCOORD_0 accessors. All three encodings are expected to decode to equivalent 0–1 coordinates.


---

## Verified skeletal vertex attribute checkpoint — 2026-12-18

**Code commit:** `f9376fbde24a82020627cb43d96c280575587437`  
**Windows CI:** [run #2738 — passed](https://github.com/00abdohesham00/application/actions/runs/50398729885)

- Skeletal interchange schema v2 adds optional normals, tangents and TEXCOORD_0; v1 remains readable.
- GLB importer reads FLOAT normals/tangents and FLOAT, normalized UBYTE or normalized USHORT TEXCOORD_0.
- Coordinate conversion, palette partitioning, palette sidecars and skinned vertex-stream output preserve the supported attributes.
- Skinned stream manifest schema v2 documents a 96-byte record layout with optional attribute descriptors.
- Focused tests cover all three UV accessor encodings, legacy compatibility, attribute validation, coordinate reflections, partition preservation and binary offsets.

### Verified CI coverage

WPF Release build, regression project compilation, skeletal GLB import, skeletal palette partition, prepared-package skeletal integration, TT Games DAT extraction, static Xbox vertex streams, PS4 metadata, PS4 PKG fingerprinting and semantic validation all passed. Full regression, shader-generation, Xenos DDS tiler and source-cancellation suites were skipped by the development workflow.

### Updated engineering estimates

| Section | Completion |
|---|---:|
| A — Mesh and geometry | 73% |
| B — Texture pipeline | 55% |
| C — Materials and shaders | 42% |
| D — PS4 package/input | 28% |
| E — Prepared package and validation | 75% |
| F — Native Xbox 360/runtime integration | 9% |
| G — Application UI/workflows | 52% |
| H — Testing/documentation/reliability | 75% |
| **Overall end-to-end project** | **47%** |

These are engineering estimates, not end-to-end game-port success. The current stream files remain application-defined intermediates. Native Xbox 360 resource serialization/runtime execution, additional UV sets, material bindings, and real-game validation remain open work.


---

## Verified GLB accessor hardening checkpoint — 2026-12-19

**Code commits:** `be5ad72e04d24c47cdfb679652f6aa3fe35a978d`, `b3aae232d7212b8787e24dcfde5a13b3e6f43333`  
**Windows CI:** [run #2741 — passed](https://github.com/00abdohesham00/application/actions/runs/50400380144), [run #2743 — passed](https://github.com/00abdohesham00/application/actions/runs/50400607340), [PR run #2744 — passed](https://github.com/00abdohesham00/application/actions/runs/50400615059)

- GLB accessor reads now enforce component-width alignment and bufferView bounds.
- Explicit byteStride values are restricted to valid 4-byte-aligned values from 4 through 252 bytes and must be large enough for the accessor element.
- Normalized mesh index accessors are rejected; glTF mesh indices must be unsigned integer values, not normalized vertex attributes.
- Added focused regression cases for malformed byteStride and normalized indices.
- The 47% overall project estimate remains unchanged; these are reliability improvements, not native Xbox 360 runtime integration.

### CI coverage

WPF Release build, regression project compilation, skeletal GLB import, skeletal palette partition, prepared-package skeletal integration, TT Games DAT extraction, Xbox 360 vertex streams, PS4 metadata, PS4 PKG fingerprinting and semantic validation passed. Full regression, shader generation, Xenos DDS tiler and source cancellation were skipped.


## Verified interleaved GLB accessor regression — 2026-12-19

**Code commit:** `bf2e2f642adfa9fc8a9673e3dc7f1653215635de`  
**Windows CI:** [run #2747 — passed](https://github.com/00abdohesham00/application/actions/runs/50401129930)

- Added a positive regression fixture for a 16-byte interleaved FLOAT POSITION accessor with a 12-byte position and 4-byte padding per vertex.
- The test verifies the imported positions remain correct, proving that the importer honors the declared byteStride for valid interleaved data.
- The same suite rejects invalid stride values and normalized mesh-index accessors.
- Overall engineering estimate remains 47%; native Xbox 360 resource/runtime integration and real-game validation remain major open milestones.


## Skinned primitive material binding implementation (CI pending)

The skinned GLB path now retains per-primitive material indices and source geometry ranges, emits a source-hash-linked `skeletal/material-bindings.json` sidecar alongside extracted PBR materials, and validates/read-backs the sidecar during package assembly. Focused tests cover valid linkage and out-of-range material references. Native shader compilation and runtime texture/sampler bindings remain open.


## Package-wide skeletal material binding validation (CI pending)

Prepared-package semantic validation now independently checks the skinned primitive material-binding sidecar against the extracted PBR material manifest and source GLB hash. Semantic reports record the binding-sidecar validation count; the focused GLB package test verifies this path.


## Skeletal material dependencies in package graph (CI pending)

The prepared-package dependency graph now represents and validates the relationship between skinned geometry, its primitive material-binding sidecar, and the extracted PBR material manifest. This makes the material dependency chain visible to downstream package analysis.

Material binding tests additionally cover explicit default-material behavior and invalid source material references.


## GLB PBR texture/image dependency graph (CI pending)

The package dependency graph now traces extracted GLB PBR texture slots through the material manifest to image payloads and verifies image byte lengths/SHA-256 before resolving those dependencies. The synthetic GLB test now includes an embedded PNG base-color image and asserts its extraction and graph linkage.


---

## Verified skinned material and texture dependency chain — 2026-12-19

**Code commit:** `23f1b9de3cd9c5fc97cd4849148efbc4dc016e5a`  
**Windows CI:** [run #2765 — passed](https://github.com/00abdohesham00/application/actions/runs/50404351939)

- Skinned GLB primitive material indices and vertex/index ranges are preserved in `skeletal/material-bindings.json`, linked to the extracted PBR material manifest by source GLB SHA-256 and material count.
- Package-wide semantic validation independently verifies the sidecar against the material manifest.
- Dependency graph emits primitive-material-binding and material-manifest edges, plus per-PBR-slot edges to extracted images.
- Extracted image payloads are checked against their manifest byte length and SHA-256 before dependency edges are resolved.
- The synthetic GLB fixture now contains an embedded PNG base-color image and verifies extraction plus dependency-graph linkage.
- Progress estimate: A 73%, B 55%, C 44%, D 28%, E 78%, F 9%, G 52%, H 77%; **overall 48%**.
- These are engineering estimates. Native Xbox 360 resource/runtime integration, shader compilation for skinned meshes, further UV sets, and real-game validation remain open.

**Additional regression in progress:** verify that tampering with the extracted PNG causes the dependency graph to report unresolved image dependencies.


### Verified image integrity regression — 2026-12-19

The prepared-package dependency graph now has a negative regression for tampered extracted images. The test changes the PNG payload without removing the file and confirms that the dependency graph rejects it based on the declared SHA-256. Windows CI run [#2767](https://github.com/00abdohesham00/application/actions/runs/50404737802) and PR run [#2768](https://github.com/00abdohesham00/application/actions/runs/50404743983) both passed.

**Latest branch head:** `5976716`  
**Overall engineering estimate:** **48%**. Native Xbox 360 runtime/resource integration and real-game validation remain open.


## 2026-12-19 — Skeletal material-binding geometry coverage (CI pending)

Prepared-package semantic validation now loads the unique sibling skeletal interchange for each material-binding sidecar and verifies that the final contiguous primitive vertex/index ranges cover the complete skeletal geometry. This prevents a syntactically valid but truncated binding sidecar from being counted as semantically valid. Added a focused regression that shortens a primitive vertex range and expects package validation to reject it. The implementation and test are committed as `e6e069f823dfe135b98d7e2df0f61e8127fb18bb` and `a6653f7cc9e0e77652ae74bb0d0f87f3ee90c0ba`. CI has not yet been observed for this code; do not report it as verified until the Windows workflow passes.


**Follow-up — dependency graph consistency:** the prepared-package dependency graph now performs the same sibling skeletal geometry coverage check before resolving primitive-material-binding edges. This keeps semantic validation and dependency analysis aligned when a package is inspected independently. Commit: `ba1347656eab02c649b8409fdbef31cc81766b90`. Windows CI run #2773 is executing the preceding validator/test checkpoint; the graph follow-up run is queued. No new verification claim is made yet.


## 2026-12-19 — Skeletal material-binding identity and dependency integrity (CI pending)

- The skeletal material-binding writer now validates the extracted material manifest schema version, source filename, source SHA-256, material count and bounded entry count before emitting the sidecar.
- Material-binding JSON rejects duplicate/case-variant properties and unknown fields at the root and primitive-binding levels; source filenames containing path separators or drive delimiters are rejected.
- Primitive vertex/index range adjacency uses 64-bit arithmetic to avoid integer-overflow acceptance.
- Prepared-package semantic validation and dependency-graph analysis now require the material manifest to identify the same source filename/hash/material count as the binding sidecar, and reject duplicate material-manifest properties.
- Added regressions for mismatched source filenames, path traversal, unknown nested fields, duplicate fields, and dependency graph edges from skeletal primitive bindings to the material manifest.
- Relevant implementation/test commits include `d625aab`, `f44df76`, `70a5fe1`, `a097687`, `d7461e8`, `d9172f7`, and `ee6564a`.
- Windows CI for the latest combined checkpoint has not yet been observed. Do not treat this batch as verified until the build and focused suites pass.

The current engineering estimate remains approximately **48% overall**. This batch improves reliability and traceability of the skeletal material pipeline; it does not add native Xbox 360 resource serialization, shader bytecode, runtime integration, or real-game conversion validation.



## 2026-12-19 — Semantic validation and mesh-analysis cancellation follow-up (verified)

**Code/test checkpoint:** `b1eb2a61111b299f007333de37c7302c6aada804`  
**Regression-fixture correction:** `895e28718a584eab2b8153c6c69780cca06285b5`  
**Windows push CI:** [run #50409763618 — passed](https://github.com/00abdohesham00/application/actions/runs/50409763618)  
**Windows PR CI:** [run #50409768237 — passed](https://github.com/00abdohesham00/application/actions/runs/50409768237)

- Prepared-package semantic validation now reports duplicate `newmtl` declarations within one MTL library instead of silently collapsing them into a set.
- Hashing the skeletal and palette source sidecars for skinned vertex-stream package validation now uses bounded incremental SHA-256 reads and checks the cancellation token between chunks.
- Prepared mesh-quality analysis now checks cancellation at entry, passes the token into `IndexedMeshBufferReader.Read`, and checks cancellation before publishing its report.
- Added regression coverage for duplicate MTL declarations and pre-cancelled mesh-quality analysis. The first CI attempt exposed an incorrectly escaped newline in the new test fixture; the fixture was corrected in commit `895e287`, and the latest push and PR workflows passed.
- Latest push workflow verified the WPF Release build, regression-project compilation, focused skeletal/PS4/TT Games/Xbox vertex-stream suites, and semantic-validation tests. The workflow policy skipped the full regression, shader, Xenos DDS tiler, and source-asset cancellation suites; these are not newly verified by this run.

The overall engineering estimate remains approximately **48%**. These changes improve validation reliability and cancellation responsiveness; they do not add native Xbox 360 resource serialization, final shader bytecode/runtime integration, encrypted PS4 package extraction, or real-game conversion validation.


## 2026-12-19 — Mesh-quality cancellation and atomic report publication (verified)

**Latest code/test checkpoint:** `8af40eb58de33e25985c2ac5b0ee7ca2ba0a5be6`  
**Windows push CI:** [run #50410913902 — passed](https://github.com/00abdohesham00/application/actions/runs/50410913902)  
**Windows PR CI:** [run #50410920303 — passed](https://github.com/00abdohesham00/application/actions/runs/50410920303)

- `PreparedPackageMeshQualityAnalyzer` now checks cancellation during bounded vertex scans and connected-component aggregation, in addition to its existing triangle traversal and PSMB read cancellation.
- Mesh-quality reports are now written in a unique sibling staging directory and published with a directory rename only after the complete report is flushed. Cancellation or write failure cleans up the staging directory instead of leaving a partially published report folder.
- `MeshQualityAnalyzer.Analyze` now accepts an optional cancellation token and checks it while parsing OBJ lines, searching duplicate-position buckets, triangulating faces, building/checking edge topology, and counting valid vertices.
- Added a regression assertion that the OBJ mesh-quality analyzer observes a pre-cancelled token.
- Both Windows workflows passed WPF Release build, regression-project compilation, and the branch's selected focused checks (skeletal GLB/palette/prepared-package integration, TT Games DAT, Xbox 360 vertex streams, PS4 metadata/PKG fingerprint, and semantic validation). The full regression suite, shader generation, Xenos DDS tiler, and source-asset cancellation suites were skipped by branch policy; they are not newly verified here.

These changes improve responsiveness and safe report publication. They do not implement native Xbox 360 resource serialization, XDK shader compilation/runtime integration, encrypted PS4 package extraction, or validation with real LEGO Batman 3 assets. Overall engineering estimate remains approximately **48%**.


## 2026-12-19 — OBJ mesh analysis and repair cancellation (verified)

**Latest code checkpoint:** `a51a9a68f7028b2b799e5449d57c34f23ac38ff0`  
**Windows push CI:** [run #50411272392 — passed](https://github.com/00abdohesham00/application/actions/runs/50411272392)  
**Windows PR CI:** [run #50411280018 — passed](https://github.com/00abdohesham00/application/actions/runs/50411280018)

- `MeshQualityAnalyzer.Analyze` now accepts an optional cancellation token and checks it during bounded OBJ parsing, duplicate-position lookup, triangulation, edge-topology analysis and final counting.
- `PreparedPackageMeshQualityAnalyzer` checks cancellation during vertex scans and connected-component aggregation. It writes its report in a unique sibling staging directory and publishes the complete directory only after the report is flushed; failed/cancelled publication cleans up the staging directory.
- `MeshRepairOptimizationService` now checks cancellation through large triangle-degeneration filtering, edge construction, adjacency setup, winding propagation, used-vertex collection, compaction, duplicate accounting, and triangle grouping. Polygon triangulation checks cancellation through projection, self-intersection checks and ear clipping.
- Added a pre-cancelled OBJ mesh-quality assertion. Existing mesh-repair cancellation coverage remains in the regression program.
- Both Windows workflows passed WPF Release build, regression-project compilation, and the branch's selected focused suites (skeletal GLB/palette/prepared-package integration, TT Games DAT, Xbox 360 vertex streams, PS4 metadata/PKG fingerprint, and semantic validation). Full regression, shader-generation, Xenos DDS tiler and source-asset cancellation suites were skipped by branch policy and are not newly verified.

These are reliability and responsiveness improvements, not new native-console output capabilities. Native Xbox 360 resource serialization/runtime integration, XDK shader bytecode compilation, encrypted PS4 package extraction and real-game validation remain major gaps. Overall engineering estimate remains approximately **48%**.


## 2026-12-19 — Skeletal palette validation and cancellation hardening (verified)

**Code checkpoint:** `9e3495424d7a5791a9d02961badf0779482f1427`  
**Windows push CI:** [run #50412886408 — passed](https://github.com/00abdohesham00/application/actions/runs/50412886408)  
**Windows PR CI:** [run #50412892596 — passed](https://github.com/00abdohesham00/application/actions/runs/50412892596)

- `SkeletalPalettePartitionService` now propagates cancellation into skeletal mesh validation and checks cancellation during joint collection, local-weight remapping, batch validation, aggregate counting and referenced-source-vertex counting. Large LINQ aggregate passes were replaced with bounded loops.
- `Xbox360SkinnedVertexStreamPackageWriter.Verify` now hashes large payloads incrementally with cancellation checks. Batch global-joint validation no longer relies on uncancellable `Any`/`Distinct` scans.
- `SkeletalPalettePartitionFileService.Load` now validates palette mappings, unique source vertices, source positions, weights and optional normal/tangent/UV preservation; it checks cancellation during large validation passes and rejects unreferenced output vertices.
- Legacy v1 palette sidecars remain readable when optional attributes were omitted by that schema. Current v2 sidecars receive strict optional-attribute presence and value validation.
- Added focused tests for cancellation, tampered source positions, altered optional attributes, unreferenced palette vertices and skinned-stream verification cancellation.
- Both Windows workflows passed WPF Release build, regression-project compilation, skeletal GLB import, skeletal palette partition, prepared-package skeletal integration, TT Games DAT extraction, Xbox 360 vertex-stream, PS4 metadata, PS4 PKG fingerprint and semantic-validation focused checks.
- The full regression suite, shader-generation suite, Xenos DDS tiler suite and source-asset cancellation suite were skipped by branch policy; they are not newly verified by this checkpoint.

These are skeletal-data integrity and responsiveness improvements. They do not make the intermediate vertex streams native XDK/XPR resources. Native Xbox 360 resource serialization/runtime integration, XDK shader bytecode compilation, encrypted PS4 package extraction and real-game validation remain major gaps. Overall engineering estimate remains approximately **48%**.


## 2026-12-19 — Package-wide Xbox 360 readiness audit (implementation checkpoint)

- Added `Xbox360PreparedPackageReadinessAuditor`, a read-only orchestrator for the existing prepared-package semantic validator, package hash manifest verifier, static/skinned vertex-stream verifiers, material/shader package verifier, Xenos mip package verifiers and explicit Xenos resource-layout verifier.
- The report inventories discovered files and emits per-category PASS/FAIL/INFO findings, counts, and explicit native-build blockers. It deliberately keeps `NativeXbox360BuildReady=false`: the audit does not create native XDK/XPR/XG resources, compiled Xbox 360 GPU microcode, a game executable, runtime bindings or a deployable title package.
- Added a desktop **Audit Prepared Package** workflow with cancellation and an external JSON report destination, so audit output cannot invalidate the prepared package's integrity manifest.
- Added integration coverage against a synthetic prepared package containing two mesh conversions and two verified vertex-stream packages. The test also mutates a vertex payload and expects both package-integrity and stream-level failures.
- The previous vertex-stream verifier checkpoint `0159925c828c85e7606b06726a97383d7fb4f40a` passed both Windows workflows (#50413975457 and #50413980777). This larger audit change is not yet CI-verified; wait for both Windows runs before pulling.
- The new audit's passing checks measure package-internal consistency, not actual game conversion. The overall engineering estimate remains approximately **48%** until native Xbox 360 output/runtime and real-game validation advance.


## 2026-12-19 — Package-wide readiness audit and report safety (push CI passed)

**Code checkpoint:** `02e39ba486c48ac0e3f3c33b017827c37cd9a148`  
**Windows push CI:** [run #50415181815 — passed](https://github.com/00abdohesham00/application/actions/runs/50415181815)  
**Windows PR CI:** [run #50415175987 — pending at documentation update](https://github.com/00abdohesham00/application/actions/runs/50415175987)

- Added `Xbox360PreparedPackageReadinessAuditor` to orchestrate semantic dependency validation, prepared-package hash inventory verification, static/skinned vertex-stream verification, material/shader package verification, Xenos texture mip verification, tiled DDS mip verification and explicit Xenos resource-layout verification.
- Added PASS/FAIL/INFO findings with relative paths, concise diagnostics, aggregate counts and explicit native-build blockers.
- Added desktop **Audit Prepared Package** and **Cancel Package Audit** actions. The audit is read-only and writes a standalone JSON report.
- The report writer now requires the selected package root and refuses package-local output so it cannot invalidate the package's integrity manifest. It also refuses overwrites and writes atomically.
- Added integration checks for a synthetic prepared package with two mesh conversions/two vertex-stream packages, deliberate payload tampering, package-local report rejection and pre-cancelled audit.
- The Xbox 360 vertex-stream focused suite reports **27 passed, 0 failed**. WPF Release build, regression-project compilation, skeletal GLB, skeletal palette, prepared-package skeletal integration, TT Games DAT, vertex-stream, PS4 metadata/PKG fingerprint and semantic-validation selected checks passed in the push workflow.
- Full regression, shader-generation, Xenos DDS tiler and source-asset cancellation suites were skipped by branch policy and are not newly verified.
- The audit verifies intermediate consistency only. Native XDK/XPR/XG serialization, official Xbox 360 GPU microcode compilation, executable/runtime integration, encrypted PS4 PKG extraction and real LEGO game validation remain major gaps.
- Overall engineering estimate remains approximately **48%**; the new audit increases visibility and integration validation but does not itself complete a console port.


## 2026-12-19 — Expanded automatic focused CI coverage

**Workflow checkpoint:** `d6e23c648f5a0c5224767fb7b78f15c3f3b814e6`  
**Windows PR CI:** [run #50415579862 — passed](https://github.com/00abdohesham00/application/actions/runs/50415579862)  
**Windows push CI:** [run #50415572764 — queued when recorded](https://github.com/00abdohesham00/application/actions/runs/50415572764)

- Shader-generation tests, Xenos DDS tiler tests and source-asset cancellation tests now run on every push and pull-request build rather than only on main/manual full-regression dispatch.
- The full regression suite remains available through `workflow_dispatch` with `run_full_regression=true`; it remains deferred on ordinary feature-branch CI.
- The expanded PR run passed WPF Release build, regression-project compilation, skeletal GLB, skeletal palette, prepared-package skeletal integration, TT Games DAT extraction, Xbox 360 vertex-stream (27/27), PS4 metadata, PS4 PKG fingerprint, semantic validation, shader generation, Xenos DDS tiler and source-asset cancellation checks.
- The readiness-audit report remains explicitly intermediate-only; native XDK/XPR/XG serialization, official GPU microcode, executable/runtime integration, encrypted PS4 PKG extraction and real-game conversion validation are not complete.
- Overall engineering estimate remains approximately **48%**.

## 2026-12-19 — Decoded TT Games asset signature inventory (CI pending)

- Added `TtGamesDecodedAssetIdentifier` to scan numbered decoded-record outputs and identify common DDS, PNG, JPEG, GLB v2, ZIP, RIFF/WEBP, KTX2, Ogg and FLAC signatures, plus explicitly medium-confidence TGA/OBJ/MTL/glTF JSON candidates.
- The inventory records physical record index, original numbered filename, exact length, SHA-256, detected format, suggested extension, confidence and a format-specific next-validation note.
- Classification reads only a bounded 64 KiB prefix; full-file SHA-256 is streamed with cancellation checks. It rejects reparse points and empty files and enforces 100,000-file / 2 GiB aggregate limits.
- Writes `asset-identification.json`; source records remain unchanged and retain their `.decoded.bin` names. Unknown payloads are preserved and not labeled corrupt.
- Added focused synthetic tests for PNG/GLB recognition, unknown payload handling, unchanged source bytes, inventory provenance and cancellation. Documentation: `docs/TT_GAMES_DECODED_ASSET_IDENTIFICATION.md`.
- **Desktop integration added:** MainWindow now exposes **Identify Decoded Assets** and **Cancel Asset Scan** actions. The scan runs off the UI thread, reports recognized formats/counts and writes the inventory into the selected decoded-record folder.
- This is signature triage only, not full container validation, original archive-path reconstruction, proprietary mesh/animation decoding, PS4 PKG decryption, or native XPR/XG serialization. CI is pending; do not treat this as verified until Windows build and focused suites pass.

- **Regression follow-up:** the first Windows run built the WPF app and test project successfully but found an existing CC4 nested-folder fixture failure: folder names already carried a trailing separator and the path join added a second one. The path join has been corrected to trim the parent separator before combining; a fresh Windows run is pending.

## 2026-12-19 — Resolved CC4 logical-path extraction (CI pending)

- Added `TtGamesDatLogicalFileExtractor` to turn the CC4 inspector's resolved logical-name-to-physical-record map into a staged directory tree.
- Only `HasResolvedName` entries with `chunk2-index-hint` or `name-crc` mappings are emitted; unresolved names and `index-fallback` / `file-id-order-fallback` mappings are counted and skipped. Every physical range is rechecked against the opened DAT file and decoded through the existing bounded LZ2K/DFLT/ZLIB record decompressor.
- Archive path validation rejects rooted paths, drive prefixes, traversal segments, invalid Windows filename characters, excessive path depth/segment length and duplicate destinations. Existing output directories are never overwritten.
- Each extracted file is read-back SHA-256 verified. `logical-extraction-manifest.json` records logical index/path, physical record index, mapping method, codec, sizes and hash. Cancellation or any failure discards staged output.
- Added focused tests for nested path reconstruction, unresolved-name skipping, manifest provenance, overwrite refusal and traversal rejection. Added **Extract Resolved CC4 Paths** and cancellation controls to the WPF desktop workflow, with a warning that the mapping is research-derived and not yet validated against real LEGO samples.
- The decoded-record identifier also recognizes the CC4/0TAD metadata marker and paired HSER NuResource signature, with a synthetic TSH fixture test; this is signature triage, not full NuResource parsing.
- CI is pending. This is not complete archive reconstruction: real-game path mapping, proprietary asset decoding, encrypted PS4 PKG extraction and native Xbox 360 output remain unresolved.

## 2026-12-19 — Decoded asset structural triage (CI pending)

- Extended the decoded-record identifier beyond magic-byte matching with first-pass GLB v2 and DDS structural checks.
- GLB checks verify version 2, exact declared file length, minimum/chunk-header bounds, first JSON chunk type, four-byte alignment and containment, then walk every chunk header in the full file (100,000-chunk cap) to reject truncated, misaligned or out-of-bounds chunks. When the JSON chunk fits inside the 64 KiB inspection prefix, it also parses JSON and requires a glTF 2.x `asset.version` declaration.
- DDS checks validate the 124-byte header size, 32-byte pixel-format structure, bounded nonzero dimensions, FourCC flag and presence of the 20-byte DX10 extension when indicated.
- Malformed GLB/DDS candidates are explicitly classified as malformed and suggested as `.bin`, rather than being treated as valid assets from their magic bytes alone.
- Added positive and malformed synthetic GLB/DDS inventory tests. The scan still hashes full records, reads only a bounded prefix for classification, and never modifies source files.
- Added grouped format summaries to the inventory JSON and service result, including file counts, suggested extension, confidence and aggregate bytes; tests verify category totals reconcile exactly with inventory totals. The WPF results dialog now displays the grouped breakdown rather than only format counts.
- This is triage, not a substitute for full GLB/DDS parsing, texture decode or runtime validation. Windows CI is pending.
- **TGA decode and PNG conversion (Windows CI pending):** added a WPF action to convert the selected TGA into a separate verified PNG output. The workflow uses the existing bounded TGA BGRA decoder, validates supported image streams, normalizes image origin, stages output, verifies PNG structure, records SHA-256 and refuses overwrite; cancellation discards staged output. Tests cover true-color, RLE, indexed/palette-origin, grayscale, alpha, orientation, PNG read-back, hash, overwrite and cancellation. This is a conventional image conversion utility, not native Xenos/XPR output. See `docs/TGA_DECODE_AND_PNG_CONVERSION.md`.


## 2026-12-19 — Sample-kit evidence included in package readiness audit (CI pending)

- Extended `Xbox360PreparedPackageReadinessAuditor` to discover every `porting-sample-kit.json` within the prepared package and run the independent `PortingSampleKitVerifier` against that kit directory.
- The audit now reports a dedicated **Authorized sample-kit evidence** finding with verified payload counts and any size/hash/inventory failures. If no sample kit is present, the audit records an informational finding rather than implying that real source samples were validated.
- This connects the user-selected sample evidence workflow to the broader prepared-package audit. It does not decode proprietary TT Games assets or validate a real game conversion. Windows CI is pending.

## 2026-12-19 — TGA Xenos surfaces and conservative resource-address audit integration (CI pending)

- Extended the prepared-package readiness auditor to discover `texture.xenos2d.manifest.json` files and run the dedicated TGA-to-Xenos package verifier against each manifest. This checks the declared RGBA8 intermediate surface, output byte length and SHA-256; without the original TGA it does not claim source verification or conversion replay.
- Extended schema-v1 Xenos resource-layout auditing with a second-stage conservative address assessment. Structurally valid descriptors are parsed and passed to `Xbox360TextureResourceAddressAuditor`; complete conservative coverage is reported as PASS, while unsupported/unassessable or below-upper-bound cases are explicitly INFO warnings rather than falsely presented as proof of invalid native allocation.
- Added regression coverage that builds a tiny synthetic TGA-to-Xenos package, verifies it independently, and confirms the aggregate readiness auditor discovers it.
- These are intermediate-data integrity and conservative screening checks only. They do not create native XPR/XG resources, official GPU microcode or a runnable Xbox 360 title. Windows CI is pending.

- Extended the aggregate-audit regression test with a post-success payload mutation: the same TGA-derived Xenos package must change from PASS to FAIL when its surface bytes are tampered with. Test commit: `432e449`.

- The aggregate readiness audit now also discovers DDS-derived `texture.xenos2d.json` BC2/BC3 surface packages and runs `DdsXbox360TextureConversionVerifier`. It checks descriptor consistency, payload inventory and SHA-256; source replay is not claimed when the original DDS is not supplied. Regression tests assert PASS for the intact package and FAIL after payload mutation. Commit: `bb85ddc`.

## 2026-12-19 — TGA skipped-source integrity and publication inventory hardening (CI pending)

- Skipped/unsupported TGA source hashing is streamed with cancellation checks. Both recording and verification count the bytes actually read and compare the final stream length; the batch service also compares the post-hash length with the length captured before hashing.
- Added a focused regression case that tampers only with the skipped-source report's `sourceBytes` field while leaving the source file unchanged. The verifier must reject the report with a skipped-source size diagnostic. The earlier source-replacement and false-skip tests remain in place.
- The verifier now independently enforces the same 4 GiB aggregate source-byte ceiling as the batch producer. It accumulates both converted and skipped entries with checked arithmetic and rejects an oversized/tampered report before attempting to open each claimed source; a focused test supplies nine maximum-sized skipped records to cross the limit.
- Added a separate regression case that physically appends bytes to an unsupported TGA source after its batch report is created. The verifier must reject the changed on-disk file length before accepting its skip record; this complements the existing test that tampers only with the report's recorded byte count.
- The batch service now re-enumerates TGA source paths immediately before publishing the staged output. If files were added or removed during conversion, it refuses publication and cleans up staging rather than writing a stale inventory report.
- Windows push CI for the preceding test-only checkpoint passed the full regression suite and all selected focused suites. The current implementation checkpoint's push workflow has passed WPF Release build, regression suite, and the focused TGA batch suite; the matching PR workflow is being checked.
- These changes strengthen provenance and safe publication; they do not expand decoder format support or create native XPR/XG resources. Native Xbox 360 serialization/runtime integration, encrypted PS4 PKG extraction and real-game validation remain unimplemented.

- Tightened unsupported-source classification: only `NotSupportedException` raised by the TGA decoder can create a skipped-source record. Builder, package-verifier, and other failures now propagate as failures rather than being misreported as an unsupported input. Existing unsupported-layout focused coverage exercises the intended skip path.


## AssetScene → PSMB bridge (implementation pending CI)

Added AssetScenePsmBExporter in the WPF service layer. It converts supported static triangle-list AssetScene meshes to a temporary OBJ and delegates to the production PSMB exporter, then requires production-reader read-back validation before output publication. The bridge preserves supported positions/normals/UVs, submesh topology and material labels; compensates for OBJ V inversion; rejects skinned/skeletal/animated data; and returns explicit losses for material/texture metadata and omitted vertex attributes. Added focused tests for round-trip geometry, material labels, UV orientation, output collision safety, mixed-attribute safety and explicit rejection behavior. Windows CI run #4153 passed on commit dacd6ad: WPF Release build succeeded with 0 warnings and 0 errors; ObjAssetScene.Tests reported 17 passed / 0 failed; CoreAssetModel.Tests reported 110 passed / 0 failed; CoreBridge.Tests reported 17 passed / 0 failed; configured focused suites passed. Full regression was skipped by feature-branch CI policy. PSMB remains an engine-neutral intermediate, not Xbox 360-native output.


## 2026-12-19 — Reverse PSMB-to-AssetScene import bridge (verified by Windows CI run #4158)

- Added `AssetScenePsmBImporter`, which reads validated PSMB v1/v2 through the production reader and reconstructs typed position, normal, UV and PSMB-v2 tangent streams, UInt32 triangle indices, material labels and submesh ranges.
- Added source SHA-256 and decoder provenance. Because PSMB does not encode coordinates, the imported scene carries the explicit `CoordinateSystem.Unknown` placeholder and a warning; no target coordinate convention is guessed.
- Added a 192 MiB generated-payload ceiling to avoid uncontrolled memory growth during the conversion into AssetScene.
- Added desktop **Import PSMB AssetScene** and cancellation actions. The JSON is staged, strictly read back and validated before atomic publication; existing outputs are never overwritten.
- Added tests for imported scene validity, typed tangent stream, source provenance, coordinate warning, and PSMB → AssetScene → PSMB round-trip structural validation.
- Added regression coverage for multiple material partitions, interleaved vertex stream semantics, PSMB v1 import without fabricated tangent data, and cancellation.
- Windows CI run #4158 passed: WPF Release build 0 warnings / 0 errors; ObjAssetScene.Tests 26 passed / 0 failed; core asset model 110 passed / 0 failed; core bridge 17 passed / 0 failed; configured focused suites passed. Full regression was skipped by feature-branch CI policy.
- This closes the shared-model interchange loop for static PSMB geometry only. PSMB still carries no game shader/texture/skeleton/animation semantics and is not Xbox 360-native output.


## 2026-12-19 — Typed AssetScene dependency graph and malformed-enum validation

- Added a deterministic, kind-aware AssetSceneDependencyGraphBuilder to the platform-neutral core model. It emits typed nodes and edges for mesh-to-material, mesh-to-skeleton, material-to-texture and animation-to-skeleton references.
- Dependency resolution requires the expected target asset kind and exactly one matching target identity. Missing and ambiguous targets remain unresolved; an unrelated asset with the same textual id cannot satisfy a dependency.
- Added focused tests for a fully closed four-edge synthetic scene, edge relationship typing, missing texture references and both missing skeleton consumers.
- Hardened AssetSceneValidator so duplicate skeleton IDs are reported as findings rather than escaping through ToDictionary; unsupported vertex-element, texture and index-buffer enum values now produce explicit validation errors instead of reaching unsafe format dispatch.
- These checks improve typed intermediate-data integrity. They do not decode encrypted PS4 packages or create native Xbox 360 resources.


## 2026-12-19 — Desktop AssetScene dependency audit workflow

- Added an actual WPF action to load an AssetScene v1 document, run structural validation and typed dependency resolution, and export a standalone JSON report.
- The report includes source SHA-256, validation findings, typed nodes/edges, resolved and unresolved counts, and dependency-closure status.
- Added cancellation, a 512 MiB source-file limit, reparse-point checks, temporary-file publication and overwrite refusal. The source AssetScene remains unchanged.
- The report explicitly distinguishes intermediate-data integrity from native Xbox 360 output or game-playability certification.


## 2026-12-19 — AssetScene integrated into prepared-package readiness

- Extended the package-wide Xbox 360 readiness audit to discover every AssetScene v1 document inside a prepared package.
- Each discovered scene is read through the bounded strict JSON reader, structurally validated, and checked with the typed AssetScene dependency graph. Dangling or ambiguous references fail the package audit rather than being silently ignored.
- Packages without AssetScene documents receive an explicit informational finding; no feature is implied when no scene is present.
- Added prepared-package integration coverage for a valid packaged AssetScene and a negative case with a dangling material-to-texture reference.
- This integrates engine-neutral asset dependency integrity into package readiness; it does not certify native Xbox 360 serialization or runtime compatibility.


## 2026-12-19 — Defensive AssetScene validation and coordinate/material checks

- Expanded the core validator to return structured findings for null scenes, null required collections, null asset entries and malformed nested mesh/texture/skeleton/animation payloads instead of leaking NullReferenceException from hand-built or partially deserialized object graphs.
- Added finite material parameter checks and explicit alpha-mode validation.
- Added coordinate metadata validation for handedness/axis enums, positive finite unit scale and distinct non-collinear up/forward axes.
- Added negative tests for null scene/collections/assets/payloads, non-finite material parameters and invalid coordinate scale.
- This complements the strict JSON reader: callers that construct AssetScene objects directly now receive the same defensive validation behavior rather than relying solely on deserialization guards.


## 2026-12-19 — Reproducible AssetScene dependency manifest in pipeline output

- Extended the existing AssetScene `WriteSceneStage` to emit `assetscene.dependencies.v1.json` alongside `assetscene.v1.json` after strict JSON read-back.
- The manifest embeds the typed dependency graph and SHA-256 of the exact serialized AssetScene document. Pipeline publication fails if the graph is not dependency-closed or if manifest read-back/source-hash linkage is inconsistent.
- Both scene and dependency-manifest hashes are recorded in `run-record.json` output hashes, so the new artifact participates in the existing reproducibility/integrity record.
- Added pipeline tests that verify manifest schema, dependency closure, exact source-hash linkage, run-record inventory and byte-identical manifests across repeated runs with the same synthetic input.
- This creates a deterministic intermediate dependency inventory; it is not a native Xbox 360 package manifest or runtime load-order specification.


## 2026-12-19 — Readiness audit verifies paired AssetScene dependency manifests

- Fixed AssetScene discovery so the pipeline's standard assetscene.v1.json output is included, as well as named *.assetscene.v1.json documents.
- The aggregate prepared-package readiness auditor now discovers the matching assetscene.dependencies.v1.json (or named companion), rejects duplicate JSON properties, verifies its schema and SHA-256 against the exact scene bytes, rebuilds the typed graph, and compares the complete graph contents.
- Missing companion manifests are reported as informational for compatibility with older packages; present but stale, malformed, unresolved or mismatched manifests fail the audit.
- Added regression coverage for standard and named scene filenames, paired manifests, graph equivalence, and a deliberately incorrect source hash.
- This closes the verification loop between the core pipeline's dependency-manifest output and the WPF prepared-package readiness audit. It does not change native Xbox 360 build limitations.


## 2026-12-19 — AssetScene is now a first-class stage in prepared-package conversion

- Added a bounded prepared-package OBJ-to-AssetScene batch stage to the unified geometry pipeline. Every discovered OBJ is imported using the shared typed AssetScene adapter before PSMB conversion.
- The stage records the explicit unknown OBJ coordinate convention instead of guessing, preserves typed geometry and material assignments, validates and serializes each scene, reads it back, builds a kind-aware dependency graph, and writes a paired SHA-256-linked dependency manifest.
- Publishes the complete AssetScene batch from a temporary staging directory; cancellation or a later pipeline failure rolls back only this invocation's new AssetScene output.
- The WPF geometry-pipeline completion summary now reports AssetScene import, mesh and material counts.
- Added end-to-end prepared-package regression coverage asserting that a real synthetic OBJ/MTL fixture creates validated AssetScene and dependency files before the existing PSMB, texture, vertex-stream and skeletal stages, and that the aggregate readiness audit verifies both.
- This creates a shared-model sidecar path in the actual package workflow. The existing PSMB and other conversion outputs remain their own formats; textures referenced by MTL are still not decoded/embedded by the OBJ adapter.


## 2026-12-19 — Independent AssetScene batch reconciliation

- Each AssetScene batch item now records the SHA-256 of its original OBJ source, alongside the scene and dependency-manifest hashes.
- The aggregate readiness auditor validates batch-report schema/counters, safe and unique paths, source/scene/manifest existence and hashes, aggregate mesh/material totals, and the exact scene/manifest file set.
- A prepared-package AssetScene batch without its reconciliation report is a readiness failure. Standalone legacy AssetScene files remain supported.
- Added regression coverage for successful batch reconciliation and detection of source OBJ drift after import.


## 2026-12-19 — Explicit unknown coordinate convention

- Corrected a semantic defect where CoordinateSystem.Unknown was numerically identical to the glTF-like convention. Unknown now uses explicit Unknown enum values for handedness, up axis and forward axis.
- AssetScene validation accepts the fully unknown tuple as an honest source state, rejects partially unknown conventions, and continues validating known axis pairs and positive finite unit scale.
- The prepared-package OBJ-to-AssetScene stage now records genuinely unknown coordinates instead of accidentally labelling OBJ data as right-handed Y-up/Z-forward.
- Added regression coverage for distinction from glTF-like metadata, valid fully-unknown metadata and rejection of partial unknown metadata.


## 2026-12-19 — OBJ/MTL diffuse texture embedding

- Extended the OBJ-to-AssetScene adapter to decode supported MTL map_Kd PNG, JPEG, BMP and TIFF images through the bounded WPF bitmap decoder.
- Diffuse images are normalized to explicit BGRA8 sRGB texture payloads, assigned stable content-derived IDs, given independent SHA-256 provenance, and linked to materials through the typed diffuse texture slot.
- Added source-size, decoded-pixel and decoded-byte limits; unsupported extensions and missing files remain explicit material losses rather than fabricated textures.
- Added an OBJ adapter regression fixture that verifies a real PNG becomes an embedded texture and that the material's diffuse slot resolves to that texture.
- This is an interchange-level image decode, not PS4-native texture decoding or Xenos/XPR serialization.


## 2026-12-19 — Prepared-package texture accounting and integration

- Extended AssetScene batch item, report and result data to count embedded texture assets as well as meshes and materials.
- The aggregate readiness auditor now independently reloads each generated scene, reconciles its mesh/material/texture counts against the batch item, and checks aggregate texture totals.
- Updated the WPF prepared-pipeline completion summary to display AssetScene texture totals.
- Expanded the prepared-package integration fixture to include an actual MTL diffuse PNG and verify it is embedded and linked after the full batch-import stage.
- Updated the PSMB loss test: texture payloads are now present in AssetScene, but PSMB still explicitly reports that it cannot carry texture-slot bindings or texture payloads.


## 2026-12-20 — Prepared-package BC block-texture batch workflow

- Added a dedicated prepared-package batch service for AssetScene BC1, BC2, BC3 and BC5 2D textures. It discovers validated AssetScene inputs, converts supported linear block payloads using the explicit caller-selected endian mode, and writes one .bc.xenos intermediate plus a schema-v1 resource-layout sidecar per texture.
- The batch report records source scene and payload hashes, source/output format identity, dimensions, block pitch, mip metadata, output hashes and exact skipped-source reasons.
- Conversion stages the complete output directory and publishes it only after every texture and descriptor has been written successfully. The verifier independently reconciles the source-scene inventory, source texture identity, package and per-mip hashes, descriptor fields, exact output-file inventory, and deterministic re-encoding.
- Added a prepared-package regression fixture that converts a four-level BC1 mip chain, confirms an RGBA8 texture is reported as unsupported by this BC-only stage, and verifies the generated payload and descriptor.
- Expanded batch regression coverage to create and independently verify BC1, BC2, BC3 and BC5 textures in one prepared package, including per-format layout sidecars and an explicit endian mode.
- This is a usable compressed-texture intermediate workflow. It still does not create native XPR/XG containers, packed mip tails, title-specific texture registration, or a runnable Xbox 360 game package.


## 2026-12-20 — BC texture batch wired into the unified package pipeline

- The unified prepared-package geometry pipeline now runs both the RGBA8/BGRA8 AssetScene tiled-surface stage and the separate BC1/BC2/BC3/BC5 block-surface stage when embedded AssetScene textures exist. Each stage keeps its own report, output directory and supported-format inventory; neither reinterprets the other's payloads.
- The package-wide readiness auditor now independently verifies the BC batch report and reports missing BC batch reconciliation when its output directory exists without the report.
- The WPF pipeline completion summary includes BC block-texture counts and bytes, and the stage description distinguishes pixel pitch from compressed block pitch.
- The unified pipeline regression fixture now checks that an embedded RGBA8 texture is converted only by the RGBA8 stage and is explicitly skipped by the BC-only stage.


## 2026-12-20 — Standalone WPF BC texture batch action

- Added a dedicated WPF action for selecting a prepared package containing AssetScene documents, choosing an explicit Xenos endian mode, converting BC1/BC2/BC3/BC5 textures, and immediately running the independent batch verifier.
- Added cancellation controls and retained staged publication; source scenes remain read-only and existing output directories are not overwritten.
- Updated the shared Xenos texture settings dialog to explain that RGBA8 pitch is measured in pixels while BC pitch is measured in compressed blocks.
- The action reports converted/skipped counts, verified bytes and report location, and explicitly labels the output as an intermediate rather than native XPR/XG or game-ready data.


## 2026-12-20 — BC batch regression and source-integrity hardening

- Expanded prepared-package batch regression coverage across BC1, BC2, BC3 and BC5 using four-level mip chains and an explicit endian mode.
- Corrected the synthetic fixture so its declared base dimensions, mip descriptors and dependency graph are internally consistent; the fixture contains only the BC textures under test.
- Added negative checks for altered payload bytes, a tampered resource-layout package hash, source-scene byte drift, altered inventory counters and unexpected output files.
- The verifier now enforces scene/texture inventory limits before processing the complete source set and includes structured AssetScene validation findings in failures.
- Conversion and verification now deserialize and hash the same bounded source-scene byte snapshot. This binds report provenance to the exact validated bytes and avoids separately reading a scene and hashing a potentially changed file.
- These checks cover intermediate BC surface integrity only. Native XPR/XG serialization, packed mip-tail serialization, title-specific registration and game-runtime validation remain open.

## 2026-12-20 — Batman 3 per-asset platform profiles

- Extended GameProfile with asset-kind-specific format-family, byte-order, confidence and evidence metadata.
- The LEGO Batman 3 PS4 profile now records DX11 GHG/GSC models, NXG-family animations with unknown byte order, and NuTextureSheet v4 / DDS atlas texture sheets as hypotheses.
- The Xbox 360 profile records NXG GHG/GSC models, NXG-family animations with unknown byte order, and the same TSH/DDS family hypothesis. The DX11-to-NXG model-family difference and model byte-order difference are now reported separately by Profiles.Compare.
- Added a dedicated research note with community references and explicit evidence gaps. No GHG/GSC reader or writer is claimed, and no animation byte order is guessed.
- All asset-family mappings remain hypothesis-level until matching retail PS4 and Xbox 360 samples are validated.
- Windows CI for the latest source/profile changes is pending; do not treat these changes as verified until the focused suites complete.


## 2026-12-20 — Bounded TT Games GHG/GSC structure inventory

- Added a bounded .GHG/.GSC signature inventory reader with a 512 MiB input ceiling, cancellation checks, source SHA-256, marker offsets and big-endian version observations for reversed RESH, MESH, TXGH and IVL5 tags plus 02UN.
- The inventory distinguishes MESH versions present in the community extraction-tool version list from unknown versions. TXGH/IVL5 versions are not marked known without evidence.
- Added a desktop **Inspect TT GHG/GSC** window and toolbar action. It displays the inventory as JSON and leaves source files unchanged.
- Added synthetic regression coverage for marker/version discovery, unclassified TXGH/IVL5 versions, unknown MESH versions and truncated version words.
- Windows CI run 50560074930 on commit 9d8deafc passed the WPF Release build and all configured focused suites, including ObjAssetScene.Tests. The broad regression step was skipped by feature-branch workflow policy.
- This is a marker/version inventory only. It does not parse chunk boundaries, resource pointers, vertex/index buffers, skeletons or materials; no native DX11 GHG importer or NXG GHG writer is claimed.

## 2026-12-20 — Additional Xenos resource evidence boundary

- Recorded the MIT-licensed CuteTenshii/xds project as a separate Forza Horizon standalone texture-resource reference. Its 52-byte D3DBaseTexture header and fetch-constant layout are title-specific evidence, not an XPR/XPR2 specification and not proof of LEGO Batman 3 compatibility.
- No XDS code was copied or integrated. Native XPR/XG serialization and target-game resource registration remain blocked on exact LEGO Batman 3 retail reference samples.


## 2026-12-20 — Expanded GHG/GSC candidate chunk inventory

- Extended the bounded GHG/GSC inspector beyond RESH/02UN/MESH/TXGH/IVL5 to inventory candidate INFO, NTBL, BNDS, UMTL, LMDT, CPUS, DISP, TANB, ALA3, PORT, PINS, BSCB, OCCB, IVOL, HGOL, META and WMSH markers and their following big-endian version words.
- Added a synthetic INFO marker/version regression and surfaced the aggregate candidate count in the WPF inspection window.
- Candidate markers are deliberately not called parsed chunks: ordering, lengths, nesting, pointers and payloads are not validated, and false positives remain possible. This is a more useful reverse-engineering index, not a DX11/NXG model importer.
- **Windows CI:** run [#50563892930](https://github.com/00abdohesham00/application/actions/runs/50563892930) passed the WPF Release build and all configured focused suites, including ObjAssetScene.Tests (82 passed, 0 failed), CoreAssetModel.Tests (137 passed, 0 failed), and CoreBridge.Tests (17 passed, 0 failed). The broad regression step was skipped by the feature-branch workflow policy.


## 2026-12-20 — GHG/GSC single-pass inventory and TSH DDS extent validation

- Reworked GHG/GSC marker discovery to search all primary and candidate four-byte signatures in one bounded pass rather than rescanning the entire file once per marker. The scanner retains cancellation checks and a 4,096-observation per-tag cap; marker matches remain candidate offsets, not parsed chunk boundaries.
- Hardened TSH extraction for recognized DDS formats: the payload after the 128-byte legacy or 148-byte DX10 header must exactly match the inspector's computed mip/array payload estimate. Truncated payloads and unexpected trailing bytes are rejected before publishing the extraction directory; unknown formats are not assigned guessed lengths.
- Added synthetic TSH v4 tests for a valid BC1 atlas and an atlas with four unexpected trailing bytes. The valid case extracts and read-back verifies; the tampered case is rejected and leaves no output directory.
- **Windows CI:** run [#50561266750](https://github.com/00abdohesham00/application/actions/runs/50561266750) passed the WPF Release build and all configured focused suites, including compilation of the TSH regression fixture and the ObjAssetScene adapter test executable. The broad regression step was skipped by workflow policy. The single-pass marker scanner then passed the full configured focused workflow in [#50561436647](https://github.com/00abdohesham00/application/actions/runs/50561436647), including WPF build, core asset-model, core scene bridge and ObjAssetScene adapter tests. The broad regression step was skipped there as well.


## 2026-12-20 — DX11 MESH 0xAF research and inventory false-positive hardening

- Added `docs/TT_GAMES_DX11_MESH_AF_RESEARCH.md` from public community reverse-engineering references. It records the specialized 0xAF part layout, vertex descriptor/type widths, mixed byte order, relative-position/animation caveats, historical extractor bounds weaknesses, and a safe parser plan. No third-party extractor source was copied into the application.
- Hardened the GHG/GSC marker inventory so a candidate FourCC at end-of-file without a complete following version word is skipped and reported as a warning, rather than aborting an otherwise useful inventory. Primary structural markers retain strict truncation rejection.
- Added a synthetic regression with a truncated trailing META candidate marker; Windows CI verification pending.
- No DX11 geometry importer or NXG writer is claimed by this research note.


## 2026-12-20 — DX11 MESH byte-order evidence correction

- Corrected the DX11 MESH research note after inspecting the decompiled community extractor: it calls `BigEndianBitConverter` for structural values, vertex float/half values and 16-bit index values. The community forum says DX11 changed vertex/index byte order relative to NXG but does not state direction. The previous little-endian assertion was unsupported and has been withdrawn.
- Changed the PS4 DX11 model profile byte order to `unknown` pending an exact retail sample. This prevents the profile comparison from issuing a false byte-swap recommendation. The Xbox 360 NXG entry remains a hypothesis, not sample-verified.
- No parser byte order is hard-coded from this unresolved evidence.


## 2026-12-20 — Bounded TT Games INFO/NTBL metadata extraction

- Extended the GHG/GSC inspector to parse candidate INFO author/date strings and preserve the NTBL STR32 name-table string using the community-documented big-endian length-prefixed UTF-8 layout.
- Added strict UTF-8 decoding, a 4 MiB per-string ceiling, remaining-buffer checks, NTBL name delimiters are intentionally not inferred. Invalid candidate markers produce warnings rather than aborting the inventory.
- Added synthetic tests for successful INFO/NTBL raw-string extraction and a malicious oversized INFO string length. Updated the WPF inspector status summary to show parsed INFO/NTBL counts.
- This is metadata-only parsing based on NXG-era community documentation. It does not validate outer RESH/block extents or parse geometry; retail Batman 3 samples remain required.
- Windows CI verification pending.


## 2026-12-20 — Second DX11 MESH implementation reviewed

- Inspected the MIT-licensed TTGames Explorer Rebirth NuRenderMesh implementation. Its >=0xAD path uses big-endian buffer headers/descriptors and little-endian BinaryReader methods for vertex floats/halves; its index decoder is explicitly unfinished and its index-size handling is not reliable.
- The legacy DX11 and NXG part-oriented readers show field-specific payload byte-order differences: DX11 float/index reads are host-little-endian, NXG float/half/index reads are big-endian; the legacy DX11 half helper is unresolved. The forum reports a DX11-vs-NXG change but does not specify direction.
- Kept the PS4 model byte-order profile unknown and documented both implementations separately. No endian-specific DX11 vertex decoder has been added based on guesswork.


## 2026-12-20 — Bounded NuRenderMesh MESH 0xAF layout inspection

- Added a separate bounded reader for the newer NuRenderMesh-style MESH layout used by community tooling for versions >=0xAD. It checks the preceding outer block size, inner version/size fields, vertex/index buffer array counts, DXTV descriptor forms and known attribute widths, raw payload extents, draw fields and trailing bytes.
- The GHG/GSC inspector now invokes this reader for candidate MESH versions >=0xAD and includes parsed summaries in its JSON output. Failed candidate parses become warnings rather than aborting inventory.
- Added synthetic tests for MESH 0xAF vertex/index buffer summaries and raw data offsets, truncated outer extents, unknown attribute types, unsupported index widths, cancellation, and end-to-end inventory integration.
- This is structural inspection only. Vertex/index values are not decoded and no AssetScene geometry is produced; endian/index semantics remain unresolved pending retail PS4/Xbox 360 samples.
- Windows CI verification pending.


## 2026-12-20 — NuRenderMesh descriptor-boundary hardening

- The experimental MESH >=0xAD structural reader now rejects non-empty vertex attributes whose descriptor offsets do not match the inferred packed sequential stride. This prevents silently computing payload extents for gapped or interleaved layouts using a sum-of-widths assumption.
- Added a focused regression fixture for a non-sequential descriptor offset.
- The reader explicitly reports that its preceding-word outer block-size convention is unverified and that vertex extents are only inferred for packed sequential descriptors. It still preserves vertex/index bytes without decoding them.
- **Windows CI:** run [#50563892930](https://github.com/00abdohesham00/application/actions/runs/50563892930) passed, including the packed-offset rejection regression. The broad regression step was skipped by the feature-branch workflow policy; retail Batman 3 validation remains outstanding.


## 2026-12-20 — Combined GHG metadata and NuRenderMesh CI checkpoint

- Windows GitHub Actions run [#50563892930](https://github.com/00abdohesham00/application/actions/runs/50563892930) completed successfully on commit `a8e04c53`.
- WPF Release build passed with 0 warnings and 0 errors. `ObjAssetScene.Tests` passed 82/82; `PortingStudio.CoreAssetModel.Tests` passed 137/137; `PortingStudio.CoreBridge.Tests` passed 17/17. The configured PS4 metadata, PKG fingerprint, Xbox 360 vertex stream, semantic validation, shader generation, Xenos DDS, TGA batch and source-cancellation suites also passed.
- The general regression step was skipped by the workflow's branch policy. No retail Batman 3 PS4/Xbox 360 model sample was used; the NuRenderMesh reader remains a bounded structural diagnostic, not a geometry importer.


The declared index-size field is used provisionally as a byte width only to bound the raw index payload. The newer community reader does not establish that field's exact semantics, so the resulting index-data extent is a hypothesis and must be checked against retail samples before decoding or repacking.

## 2026-12-20 — Final NuRenderMesh assumption-disclosure CI check

- Windows CI run [#50564349068](https://github.com/00abdohesham00/application/actions/runs/50564349068) passed on commit `18acb52b`, including the explicit warning that the declared index-size field is only provisionally treated as a byte width for raw extent calculation.
- WPF Release and all focused build/test steps passed. `ObjAssetScene.Tests` passed 82/82, `PortingStudio.CoreAssetModel.Tests` passed 137/137, and `PortingStudio.CoreBridge.Tests` passed 17/17. The general regression step was skipped by branch workflow policy.
- The reader remains a structural diagnostic only; the raw index-size interpretation and outer MESH size convention still require retail Batman 3 sample validation.


## 2026-12-20 — NuRenderMesh array-item cursor correction

- Cross-checked the MIT reference source file-by-file. NuRenderMeshVbArrayItem.Deserialize reads a 32-bit byte-offset word after every vertex buffer. The experimental reader now consumes and preserves this word, preventing the subsequent unknown word and index-buffer array from being read four bytes out of alignment.
- The reference index-buffer reader reads two bytes per declared index and does not use its indexSizeAsU32 field in the read loop; it also labels index decoding as unfinished. The experimental reader now preserves that field without interpretation and bounds the raw payload using the observed two-byte-per-index cursor behavior. No index values or format are claimed.
- Updated synthetic fixture and regression coverage to assert the vertex-array byte offset, new index payload offset, and preservation of an arbitrary index-size metadata value.
- Windows CI is pending. This is still structural inspection only; no retail Batman 3 sample has validated the inferred layout.


## 2026-12-20 — INFO/NTBL metadata parser correction

- Cross-checked NuScene and NuConversionInfo in the MIT TTGames Explorer Rebirth source. INFO (OFNI) strings are versioned null-terminated ASCII: versions below 2 use 32-bit size prefixes and a trailing legacy byte; versions 2+ use 16-bit size prefixes and include a LEGO part ID. The inventory reader now validates and preserves these fields.
- NTBL (LBTN) is a 32-bit-sized region containing null-terminated ASCII names, not a single length-prefixed UTF-8 string. The reader now preserves the bounded raw region, including separators.
- Corrected the NuRenderMesh integration fixture to include the full 193-byte mesh scene block size.
- Focused Windows CI is pending. The metadata parsers are still candidate-marker based; they do not prove chunk boundaries or validate retail game files.


## 2026-12-20 — Per-field endianness correction and NXG parser alignment

- Corrected the previous byte-order summary after inspecting both decompiled MESH2E implementations. DX11 structural fields are big-endian, float vectors and 16-bit indices use host-little-endian BitConverter methods, and the bundled half helper is unresolved. NXG structural fields, float/half vectors and 16-bit indices use BigEndianBitConverter. The NXG model profile is therefore big-endian for multi-byte numeric fields (hypothesis), not mixed.
- The DX11 MESHAF override (not the inherited MESH2E base method) advances one additional 4-byte word after consuming the table terminator, before each list's record count. Its empty-record branch has a 4-byte preamble before position length, then tuple data, trailing unknown-value data and a 4-byte trailer. The NXG MESHAF override uses a per-list 4-byte preamble, a separate 4-byte empty-record preamble and tuple preamble; its non-empty branch has a 12-byte trailer. The two readers keep separate cursor logic, with tests for empty and non-empty records in both layouts.
- The legacy DX11 and NXG structural readers remain opt-in diagnostics. Separate experimental decoders now handle only position semantic 0 / `vec3float` and raw 16-bit index values using source-derived DX11/NXG byte order. They do not build meshes, apply index-base/topology rules, create complete AssetScene geometry, or write native Xbox 360 NXG resources. Paired retail Batman 3 samples remain required.


### Index-value evidence milestone (2026-12-20)

Added a non-destructive per-part index diagnostic to the experimental MESH 0xAF point-cloud workflow. The diagnostic reports raw-value min/max, potential 0xFFFF restart-value count, values fitting the part-local and source-vertex-window ranges, values outside both candidate ranges, and index-count modulo three. The OBJ includes these findings as comments for inspection alongside its point cloud.

The diagnostic deliberately does not apply a base-vertex offset, remove 0xFFFF, infer primitive topology, or emit faces. Overlapping candidate ranges are reported as ambiguous. Synthetic tests cover overlapping and source-window-only evidence plus count mismatch rejection. This is not retail-game validation and does not establish a production index convention.


### Opaque MESHAF part-region preservation milestone (2026-12-20)

The opt-in DX11 and NXG MESH 0xAF readers now retain each part's opaque byte-region source offset in addition to its declared length. The raw-payload ZIP exporter archives non-empty per-part regions with parser/marker/part identity, source range and SHA-256 manifest metadata. Synthetic tests verify exact DX11 and NXG bytes and offsets. The bytes remain uninterpreted; no conversion semantics are claimed.
