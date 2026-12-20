# Source asset readiness report

The readiness report combines the read-only signature inventory with the bounded SHA-256 duplicate audit. It gives the next operator step for each classified file and keeps byte-identical duplicate groups visible as a separate finding.

## Readiness states

- **SignatureVerifiedNeedsInspector** — a supported content signature was recognized. Run the corresponding structural inspector before relying on the file.
- **CandidateNeedsInspector** — only the filename extension suggests a format. The file remains unverified.
- **MalformedOrTruncated** — a known signature prefix has invalid fixed fields or insufficient length. Do not send it into automated conversion.
- **UnknownFormat** — no supported signature or recognized candidate extension was found. Preserve it and research its format.

The report includes counts for each state, inventory byte totals, duplicate group counts, warnings from both input reports, and explicit limitations. Before producing the summary, the builder reconciles the inventory's byte total and per-format counts against its classified files, then validates duplicate-group digests, file-path uniqueness, per-group sizes, and aggregate audit totals. Its next-step text is format-aware: it points supported PKG, SFO, DDS, PNG, raster, GLB and OBJ candidates toward their integrated inspectors, while clearly identifying formats such as KTX2 that still lack a complete integrated structural decoder. GHG/GSC extension candidates are routed directly to the TT Games GHG/GSC chunk inventory workflow, including opt-in NuRenderMesh structural inspection; they remain candidates until that inspector validates the bytes. TT Games DAT/HDR candidates receive conservative companion-pairing guidance. Each readiness item also retains its root-relative path when the inventory was built with a selected root, so same-named files in different directories remain distinguishable. Duplicate groups remain separate hash-based findings rather than being attached to a filename; this avoids incorrectly assigning duplicate status to a same-named file with different content.

## Safety and scope

This is a read-only triage report. It does not modify source assets, infer semantic equivalence, decrypt packages, extract encrypted payloads, decode proprietary resources, or create target-console assets. Signature recognition is not full structural validation. A readiness state is not a conversion approval or Xbox 360 compatibility certification.

The report explicitly does not claim native XPR/XG texture output, compiled Xbox 360 shader bytecode, XEX generation, or a playable port.


## Desktop workflow

After choosing a source folder and running **Analyze Files**, use the main-window **Audit Source Assets** action. The audit hashes the scanned file list asynchronously, then displays readiness counts, up to 20 byte-identical duplicate groups, the first 50 per-file readiness findings with their next steps, warnings and report limitations. The source files are never modified.


### Inventory-to-duplicate cross-check

When the caller supplies the selected inventory root, the readiness builder now verifies that every duplicate-audit path resolves inside that root and maps to a classified inventory item with the same byte length. This prevents a report assembled from unrelated or out-of-root duplicate scan results from being presented as if it described the selected game folder. Existing rootless callers retain the original validation behavior; the WPF source-audit workflow now supplies its selected root.

The root-aware cross-check also reopens each duplicate-group file as metadata (without reading or modifying its content), rejects reparse points, and confirms the file still exists at the hashed size before the readiness report is returned. This catches removed/replaced-size fixtures between duplicate hashing and report assembly; it is not a second content hash.


### Duplicate hashing coverage in the report

The readiness summary now records the actual number of files and bytes successfully hashed by the duplicate analyzer separately from the total classified inventory. If some files could not be hashed, the WPF summary explicitly warns that duplicate-detection coverage is partial. An absence of duplicate groups must not be mistaken for proof that all files were compared.

The focused source-audit regression suite asserts the coverage counters against a two-file, eight-byte fixture so report totals cannot silently drift from the duplicate analyzer's actual work.


### Portable JSON export

The WPF source audit now offers a JSON export after analysis. The export is written through a temporary file and atomically published, and duplicate-group paths are converted to paths relative to the selected inventory root so the report does not embed the user's absolute directory structure. Cancelling the save dialog leaves the in-app audit results available and does not alter source assets.
