# Prepared-package Xbox 360 readiness audit

## Purpose

The desktop **Audit Prepared Package** action runs a read-only, package-wide verification pass over supported intermediate outputs. It brings existing verifiers together so a user can see whether the prepared assets agree with their own schemas and integrity manifests.

A passing audit means **internally consistent intermediate assets only**. It does not mean that the package is a native Xbox 360 build.

## How to use it

1. Open Porting Studio and choose **Audit Prepared Package**.
2. Select the prepared asset package directory.
3. Choose a JSON report destination outside that directory.
4. Review the summary in the application and the saved JSON report.
5. Correct any FAIL findings, rebuild the package integrity manifest if package contents change, and run the audit again.

The report writer enforces the external destination rule. This prevents the report itself from changing the file inventory after the prepared-package SHA-256 manifest has been created. Existing reports are never overwritten. Before publishing, it validates the report schema, package identity, finding paths, bounded field sizes, summary counters and consistency flags. The package-integrity flag must agree with an actual PASS finding. It also rejects any attempt to mark native Xbox 360 readiness as true. The audit and report writer support cancellation.

## Checks performed

| Category | Verification |
|---|---|
| Semantic dependencies | OBJ to MTL and texture references plus supported skeletal interchange/palette and skinned-stream relationships |
| Package integrity | Exact prepared-package file inventory, declared sizes and SHA-256 digests |
| Intermediate mesh conversion | Strict JSON report parsing (duplicate fields rejected), exact PSMB inventory, file hashes, valid triangle/index arithmetic and read-back geometry totals |
| Skinned vertex-stream package | Strict manifest JSON parsing (duplicate fields rejected), bounded inventory, payload hashes rechecked after semantic read-back, palette indices, blend weights and index bounds |
| Static vertex streams | Manifest schema, payload hashes rechecked after semantic read-back, lengths, attribute declarations, finite positions/UVs, packed normal/tangent validity, index bounds and orphan-payload detection |
| Skinned vertex streams | Existing skeletal batch/palette verification, payload integrity and orphan-payload detection |
| Material and shader bindings | Material-to-shader bindings, shader source marker/files and bundled texture SHA-256 values |
| Xenos texture mip packages | Strict bounded manifest parsing, duplicate-field rejection, mip metadata and source/output payload integrity |
| Tiled DDS mip packages | Strict manifest and mip metadata validation, source provenance, stable byte-count/hash verification, complete directory inventory, rejection of unlisted files/subdirectories/reparse points |
| Xenos resource layout | Explicit descriptor, declared package ranges and package SHA-256 |

Only artifacts actually discovered in the selected directory are deeply checked. Missing optional artifact families are reported as INFO rather than treated as failures.

## Report meaning

The JSON report schema is `PortingStudio.Xbox360PreparedPackageReadiness.v2`. It includes:
- Package name and generation timestamp.
- Number of files discovered.
- PASS, FAIL and INFO finding counts.
- `PackageIntegrityVerified`, which is true only when the package-wide inventory manifest exists and its complete file set, lengths and SHA-256 values verify. A missing manifest remains an INFO finding but is no longer visually confused with verified package-wide integrity.
- Relative path, category, summary and bounded detail list for each finding.
- Explicit blockers for native Xbox 360 output.

`IsInternallyConsistent` is true only when no discovered check fails. `NativeXbox360BuildReady` is deliberately always false in this version. The auditor does not generate native resources or a game executable.

## Safety and limitations

- The audit refuses to follow symbolic links/reparse points and has a 250,000-entry inventory limit.
- It does not modify source or package files.
- The report must be written outside the package and an existing report is not overwritten.
- Passing checks do not prove that a game will run on Xbox 360 hardware or an emulator.
- Native XDK/XPR/XG serialization, title-specific resource headers, official GPU microcode compilation, complete runtime bindings, executable packaging and real-game validation remain outstanding.
- It does not decrypt PS4 PKGs or supply proprietary keys.

## Regression coverage

The Xbox 360 vertex-stream test program includes synthetic prepared-package integration checks:
- Audit a package containing two converted mesh assets and two vertex-stream packages.
- Verify semantic dependencies and the package hash inventory.
- Confirm both static vertex-stream packages pass.
- Reject static or skinned vertex/index payloads discovered in their expected payload folders without a corresponding package manifest.
- Verify the PSMB mesh-conversion report, re-check its SHA-256 after geometry read-back to reduce the hash/read race window, and reject a deliberately modified PSMB intermediate.
- Treat discovered PSMB intermediates without their required conversion inventory report as a readiness failure.
- Reject extra PSMB files that are not represented in the mesh-conversion report.
- Reject ambiguous mesh-conversion JSON containing duplicate property names.
- Reject reports with impossible per-model index/triangle counts or invalid summary metadata.
- Bound recursive skinned-stream package inventory scanning to prevent unbounded directory traversal.
- Reject duplicate JSON properties in skinned vertex-stream manifests.
- Deliberately alter a vertex payload and require both package-integrity and stream-level failures.
- Confirm report output inside the package is rejected.
- Reject inconsistent readiness summary counters, package-integrity flag mismatches, false native-readiness claims and path-traversal finding paths before writing a report.
- Confirm pre-cancelled audits stop before scanning.
- Verify that tiled DDS mip packages contain exactly the manifest and declared mip payload files; reject extra files, unexpected directories, reparse points and excess directory entries.
- Verify optional original DDS source provenance against filename, byte count and SHA-256; reject same-length source modifications. Package file hashing also confirms the byte count read matches the manifest declaration.

At checkpoint `02e39ba486c48ac0e3f3c33b017827c37cd9a148`, Windows push CI passed the WPF Release build and selected focused tests. The Xbox 360 vertex-stream suite reported **27 passed, 0 failed**. The Windows PR workflow passed on the workflow-expansion checkpoint. Shader-generation, Xenos DDS tiler and source-asset cancellation suites now run on every push/PR and passed on checkpoint `d6e23c648f5a0c5224767fb7b78f15c3f3b814e6`. The complete regression suite remains manually triggerable and was skipped in this run.


## Package integrity coverage (schema v2)

The readiness report separates `IsInternallyConsistent` from `PackageIntegrityVerified`. The former means no discovered verifier reported a failure. The latter means the package-wide `portingstudio-package-manifest.json` was present and its exact inventory, file sizes and SHA-256 digests verified. If that manifest is absent, the audit can still report successful checks for individual intermediate artifacts, but package-wide integrity is explicitly marked unverified and the desktop summary uses a warning state. A regression fixture removes the package manifest while retaining the individually valid assets to protect this distinction.
