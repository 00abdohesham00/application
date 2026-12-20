# TT Games research notes — LEGO Batman 3 and LEGO DC Super-Villains

Research snapshot: 10 December 2026.

## Target matrix

| Game | Platform target | TT engine family | Porting implication |
|---|---|---|---|
| LEGO Batman 3: Beyond Gotham | Xbox 360 | Nu2 / NXG / Cinema DX9 console generation | First reference target; an Xbox 360 release exists. |
| LEGO Batman 3: Beyond Gotham | PlayStation 4 | Nu2 / NXG / Cinema DX11 generation | Useful comparison target, but do not assume its archive/resource layouts match the Xbox 360 build. |
| LEGO DC Super-Villains | PlayStation 4 | Nu2 / NXG / TFA DX11 | Final target; no Xbox 360 release is listed in the researched platform matrix. |

The engine family name alone does not prove binary compatibility. The same extension can have different layouts across game, platform, engine iteration and resource version. We must detect and validate concrete format variants before writing converters.

## Publicly documented resource families

Community documentation and tools identify the following families as relevant to TT Games titles:

- DAT: primary packed game archive; extraction scripts vary by game generation and archive layout.
- HDR: index/header companion used by some later title builds.
- GHG / GSC: character/model and scene/model resources; their internal structures are game/version dependent.
- TSH: texture-sheet/container resource; versions differ by title generation.
- DDS: common texture payload/container, sometimes embedded in model resources.
- CD / APJ: character definition/list references.
- AN4 / CU3: animation and cutscene-related resources.
- ADP / CBX / WAV / OGG / MP3: audio resource families.
- SCP / GIZ / FNT / FT2: script, interactive object, font and font-texture resources.

These are candidate signatures for inventory and investigation, not a guarantee that every format occurs in every target platform build.

## Existing public research worth studying

1. TTGames Workshop — https://github.com/Loomirr/TTGames-Workshop
   - Has Batman 3 PC character/model and supported animation inspection workflows.
   - Its published support matrix describes partial imports, limited edits and incomplete export/cutscene features.
   - Its maintainers explicitly warn that extensions are reused with differing layouts and that experimental export requires in-game testing.
2. TTModding engine documentation — https://ttmodding.com/engine.html
   - Documents Cinema DX9 titles including LEGO Batman 3 on Xbox 360, and Cinema DX11 titles including LEGO Batman 3 on PS4.
   - Lists LEGO DC Super-Villains under TFA DX11.
3. TT Games file-format reference — https://glitxhhh.github.io/TTGamesLegoModManagerDocs/modding/file-formats
   - Summarizes DAT, GHG/GSC, TSH, CD/APJ, audio and other resource families.
4. QuickBMS script collection — https://github.com/linterniGamer/Tt-Games-quickbms-scripts
   - Lists LEGO Batman 3 DAT extraction script variants. Script compatibility must be confirmed against the exact archive build before adoption.
5. TTGames Explorer Rebirth — https://github.com/AcK77/TTGames-Explorer-Rebirth
   - Public extractor/viewer project with DAT and several TT resource formats; treat its game/version support matrix as authoritative only for the specific variants it has tested.

## What the current application now does

The new `TtGamesGameAnalyzer` service performs a bounded, read-only local folder inventory:
- Counts known TT Games-related extensions and their aggregate sizes.
- Retains selected unknown resource-like extensions for further investigation.
- Skips reparse points and records access warnings.
- Enforces file-count and aggregate-size limits.
- Publishes explicit Batman 3 Xbox 360, Batman 3 PS4 and DC Super-Villains PS4 research profiles.
- Integrates its summary into the existing Analyze Files workflow.

It is intentionally an inventory stage only. It does not parse, decrypt, unpack or rebuild DAT archives; it does not claim that an extension proves the file's identity; it does not bypass DRM or executable protections; and it does not create an Xbox 360 executable.

## Next engineering gates

1. Validate inventory against legally accessible sample files from each platform/version.
2. Implement a read-only DAT header/index parser for a specifically identified Batman 3 archive variant, with strict bounds checks and fixture tests.
3. Only after the parser is validated, add safe extraction of supported entries to a separate output directory.
4. Identify GHG/GSC/TSH versions in extracted files and document exact supported variants.
5. Build asset converters and compare output against known-good reference exports.
6. Separately prototype an Xbox 360 homebrew runtime and executable pipeline. Asset conversion alone cannot port gameplay code.
7. Treat DC Super-Villains as a separate TFA DX11 research/porting track, not a simple extension of the Batman 3 converter.

## Sources

- https://ttmodding.com/engine.html
- https://glitxhhh.github.io/TTGamesLegoModManagerDocs/modding/file-formats
- https://github.com/Loomirr/TTGames-Workshop
- https://github.com/linterniGamer/Tt-Games-quickbms-scripts
- https://github.com/AcK77/TTGames-Explorer-Rebirth


## Archive research update — 10 December 2026

The public QuickBMS script list explicitly names:
- LEGO Batman 3: Beyond Gotham — `ttgames.bms`.
- LEGO Batman 3: Beyond Gotham (PS3) — `ttgames_TFA.bms`.
- LEGO DC Super-Villains — `ttgames.bms`.

This list does **not** explicitly certify the PS4 Batman 3 archive or any console build. The script repository's game list is a useful lead, not a compatibility guarantee. The community getting-started guide also notes that archive variants and title-specific scripts exist, and recommends extracting to a separate folder while preserving original archives.

Research implication:
- Do not wire a single hard-coded DAT parser to every profile.
- First identify the exact archive variant from header/layout evidence.
- Treat same-name HDR companion presence as a clue only, not proof of an archive generation.
- Build a read-only inspection stage before any extraction or repacking.

## New DAT triage in the application

The local TT Games scanner now records each of up to 256 DAT candidates:
- Relative path and file size.
- First 32 bytes as hexadecimal.
- Whether a same-name HDR companion exists.
- Explicit assessment that this is only a candidate and no archive structure has been parsed.

The preview reads at most 32 bytes per archive and does not modify source data. This helps us collect safe evidence about the user's local game folder without copying huge archives to ChatGPT. It is not yet a DAT parser or extractor.

References:
- https://github.com/linterniGamer/Tt-Games-quickbms-scripts
- https://github.com/AlubJ/TTGames-LEGO-Documentation/blob/main/tutorials/getting-started.md
- https://glitxhhh.github.io/TTGamesLegoModManagerDocs/modding/file-formats.html
- https://github.com/Loomirr/TTGames-Workshop


## DAT format observations from the public extractor source

The inspected `ttgames.bms` script is version 0.9.11a and contains several distinct paths. The application should treat these as candidate layout families, not as a universal format specification:

1. **Standalone/compressed wrapper path.** The script checks signatures including `LZ2K`, `DFLT`, `ZIPX`, `RFPK`, and others before handling an archive index. It also has a `CMP2CMP2CMP2CMP2` wrapper path with an LZMA payload.
2. **New index path.** The script recognizes the byte sequence `.CC4` + `0TAD` in a header/index stream, reads a big-endian header-size field and version/count metadata, then name and file-entry tables. Newer versions may include additional per-name fields and 64-bit offsets.
3. **Older index path.** The script calculates an info table and name/CRC regions using counts and version-dependent record sizes. File entries carry offsets, compressed sizes, original sizes, and packed flags; older variants also reconstruct offsets from high/low pieces.
4. **Split DAT/HDR path.** The script may open a same-base `.HDR` file and then the corresponding `.DAT` data file. It also has a path where the header/index data is embedded or decoded from the DAT stream.

Important safety requirements before implementing a parser:
- Every count must be bounded before multiplication or allocation.
- Every offset + length must be checked with overflow-safe arithmetic against the correct stream length.
- Name offsets must be constrained to the name table and decoded with a strict maximum length.
- Version-specific field widths and endianness must be explicit.
- The index may be compressed; do not treat arbitrary first bytes as a definitive layout signature.
- Do not extract, decompress, or allocate based only on untrusted declared sizes.
- A parser must return "unknown/unsupported" rather than guess when header fields are inconsistent.

The current application only records a small header preview and companion presence. None of the index structures above has been implemented yet.


## Opaque DAT record extraction safety update — 18 December 2026

The CC4 physical-record copy workflow now verifies its staged output before publishing the destination directory. After copying selected stored byte ranges and writing the manifest, the extractor reopens the staging directory with the independent TtGamesDatOpaqueExtractionVerifier. Publication is refused if any record is missing, has an unexpected size, fails its SHA-256 check, or if the manifest/file inventory is inconsistent. Cancellation is also observed during this read-back pass.

This is an integrity gate for the application's own opaque byte copy; it does not validate that the CC4 interpretation is correct for a particular game build, identify the records as assets, or decompress them. The existing verifier remains independently callable for later audits.


The extractor now checks every existing output-parent ancestor for reparse points before creating the parent directory, then rechecks the parent and the newly created private staging directory. This avoids traversing a linked output parent before the safety check. A focused regression attempts a symbolic-link parent and confirms no destination is created through it when the platform permits creating the link.


## Synthetic CC4/HDR parser regression coverage (2026-12-18)

The focused TT Games extraction test executable now builds synthetic CC4/0TAD companion headers and exercises the physical-record parser. Fixtures cover the public-research-derived record-type branches -13, -12, -10 and -9, including compressed-size/flag handling and the packed high/low offset form. Additional cases cover a valid in-bounds record, an out-of-DAT range, a truncated physical table and pre-cancelled inspection.

These tests validate the implementation against controlled byte fixtures only. They do not establish that every branch is used by LEGO Batman 3 or another retail title; real authorized DAT/HDR samples are still required to validate title/build applicability.
