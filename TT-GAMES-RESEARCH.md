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
