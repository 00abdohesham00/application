# ZIP Archive Asset Candidate Pipeline

## Purpose

The ZIP workflow provides a bounded, auditable path from a game or asset archive to supported neutral/intermediate asset representations. It does not claim that arbitrary ZIP contents are safe to decode, that proprietary formats are understood, or that the resulting files are native Xbox 360 resources.

## Processing stages

1. **Inventory** — reads central-directory metadata only. It records paths, declared sizes, compression ratios, links, duplicates, conflicts, and extension-based candidates. It does not open or extract entry payloads.
2. **Candidate export** — copies only inventoried candidates into a new staging directory after conservative path and size checks. Each exported file is recorded with its archive path, byte count, and SHA-256.
3. **Export verification** — validates the manifest schema, source archive fingerprint, output path set, file hashes, and candidate inventory. Crucially, each exported candidate is also hashed against the corresponding entry bytes in the original source archive. A rewritten manifest cannot make substituted bytes appear to originate from the archive.
4. **Signature and structural inspection** — distinguishes signature-verified formats from extension-only candidates. GLB and DDS candidates are passed to their bounded format-specific structural inspectors. An extension is a hint, not proof.
5. **Format-specific conversion** — supported GLB, OBJ, DDS, and TGA candidates are routed through their dedicated conversion/import services. Each service writes to a new staging directory and publishes only after its checks complete.
6. **Read-back and replay verification** — supported paths validate AssetScene JSON after writing, validate PSMB through the production reader, or replay-verify generated Xenos-oriented intermediate texture packages.
7. **Final provenance check** — conversion services re-verify the candidate export before publishing their result, detecting source/export changes during processing.

## Provenance and safety guarantees

- The source archive is fingerprinted with SHA-256.
- Candidate export manifests are strict JSON and reject duplicate properties, unknown fields, unsafe paths, duplicate outputs, missing files, and unlisted files.
- Verification holds a read-only source archive handle while comparing exported bytes to source entries, preventing concurrent writers from changing the source during that comparison.
- The archive is inventoried again during verification; unsafe or ambiguous source inventories are rejected.
- Candidate count, source archive path, output path, and declared byte count must agree with the fresh source inventory.
- Entry and aggregate size limits, expansion-ratio checks, path traversal checks, Windows reserved-name checks, and symbolic-link rejection remain in force.
- Conversion output directories are new destinations; existing output is not overwritten.
- Cancellation is observed during long-running reads, hashing, inspection, and conversion.

These controls establish consistency with the selected source archive; they are not a cryptographic signature or proof that the archive itself is trustworthy. A malicious archive can still contain malformed or deceptive data, so format-specific parsers retain their own bounds and validation.

## Current supported paths

| Candidate family | Current intermediate workflow | Important limitation |
|---|---|---|
| GLB 2.0 | PSMB conversion, production-reader validation, material/texture extraction, typed AssetScene import and validation | Does not produce native Xbox 360 geometry or prove in-game rendering |
| OBJ/MTL | OBJ/MTL dependency import, typed AssetScene and neutral PSMB output | Coordinate conventions and game-specific shader semantics may remain unknown |
| DDS | DDS inspection, typed AssetScene texture import, replay-verified Xenos-oriented mip package | Package is an intermediate, not a native XPR/XG resource |
| TGA | Structural decode, BGRA8 AssetScene import, replay-verified Xenos-oriented surface package | Extension-only discovery; TGA has no dependable fixed signature |

Other recognized extensions remain inventory candidates only until a dedicated, bounded parser and tests are implemented.

## Validation expectations

A successful ZIP export means that the copied candidate bytes match the selected archive entries. It does not mean that the assets are valid or convertible.

A successful structural inspection means that a supported parser accepted the file's bounded structure. It does not mean all payload semantics are understood.

A successful AssetScene or PSMB validation means that an intermediate representation passed the relevant validator or reader. It does not mean the game engine can consume it.

A successful Xenos package replay means that the intermediate package can be reconstructed and checked against its recorded source/output evidence. It does not establish native Xbox 360 runtime compatibility.

## Next engineering milestones

- Expand format support only where parser bounds, provenance, malformed-input tests, and read-back checks can be implemented together.
- Improve cross-asset dependency resolution for geometry, materials, textures, and skeletons without guessing undocumented semantics.
- Add stronger batch-level reporting for unsupported and partially converted assets.
- Connect validated intermediates to the native Xbox 360 serialization work when the required format evidence is available.
- Validate against real LEGO Batman 3 PS4 assets before claiming game-level conversion or playability.
