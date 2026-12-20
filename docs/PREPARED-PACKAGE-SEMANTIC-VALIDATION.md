# Prepared-package semantic validation

## Purpose

The semantic validator checks the internal OBJ -> MTL -> texture relationships in an already prepared asset folder. It complements the dependency-graph report with checks for material names declared by `usemtl` and defined by `newmtl`.

This is an asset-package consistency check. It is not a PS4 package extractor, proprietary game-asset decoder, Xbox 360 resource compiler, or hardware compatibility certification tool.

## What it checks

- OBJ `mtllib` declarations resolve to existing MTL files inside the package.
- OBJ `usemtl` names are defined by the MTL libraries referenced by that OBJ.
- MTL texture-map declarations resolve to existing files inside the package.
- Rooted paths, invalid references, and references that escape the package root are rejected.
- Symbolic links and other reparse points are rejected during package traversal and reference resolution.
- File-count, aggregate package-byte, OBJ/MTL count, total reference, per-text-file size, line-count, line-length, and issue-count limits bound work on untrusted package contents.
- Cancellation is observed during traversal and text parsing.

Quoted names and paths containing spaces are supported. Common MTL map options are skipped when resolving the texture filename.

## Desktop workflow

The prepared-package build now runs semantic validation automatically after the OBJ/MTL/texture conversion and structural reports, but before creating the SHA-256 package manifest.

1. Build a prepared asset package using the existing package-preparation workflow.
2. The workflow validates OBJ material-library declarations, used material names, and MTL texture references.
3. Review the semantic validation report included in the package.
4. If semantic issues exist, package finalization stops and no integrity manifest is created. Fix the reported references and rebuild.
5. If validation passes, the semantic report is included in the package manifest and verified with the other files.

The separate **Validate Prepared Package** toolbar action remains available for checking an existing package. If its integrity manifest already exists, export the standalone report outside the package to avoid changing the manifest-covered file inventory.

The report is exported to a user-selected JSON file outside the package. This is intentional: once `portingstudio-package-manifest.json` exists, adding a report inside the package would create an unexpected unlisted file and invalidate its SHA-256 inventory. The exporter refuses to write a package-local report after the integrity manifest exists, rejects external destinations that resolve inside the package, and never overwrites an existing destination. The report includes schema version, generation time, package folder name, counts, validity, and issues. It does not include absolute package paths.

## Regression tests

Run the dedicated harness on Windows with:

```powershell
dotnet run --project SemanticValidation.Tests/SemanticValidation.Tests.csproj --configuration Release
```

The harness covers valid quoted references, missing material libraries and definitions, unsafe material and texture references, missing textures, `usemtl` without a library, cancellation, JSON report content, package-manifest integrity, external report export, and no-overwrite behavior.

## Package-build integration

`PreparedPackageSemanticValidationGate` runs the validator and writes the semantic JSON report before manifest creation. The main prepared-package workflow treats semantic issues as a finalization blocker: it preserves the report and preparation warning log for diagnosis, but does not create a SHA-256 manifest for an invalid package. For valid packages, the report is present before manifest enumeration and is therefore covered by the manifest and subsequent verification.

## Current boundaries

- Only OBJ/MTL relationships and texture-map references are analyzed.
- This does not parse arbitrary proprietary material formats or proprietary game containers.
- A successful result means the inspected references are internally consistent; it does not establish that the assets can be loaded by an Xbox 360 title.
- Native XPR/XG resource generation, XDK shader compilation, game-specific resource linking, and runtime testing remain separate work.


## Skeletal sidecar validation

Semantic package validation also discovers versioned `.psskel.json` and `.pspalette.json` sidecars. It requires matching pairs in the same directory, validates the skeletal interchange, then validates the palette partition against the loaded source mesh. This checks palette-local joint indices, weights, global-joint mappings, source vertex correspondence and triangle order. The exported semantic report uses schema version 2 and includes the number of skeletal interchanges and palette partitions verified. This remains data-integrity validation, not native Xbox 360 runtime certification.


The palette sidecar reader also enforces bounded aggregate counts, sequential batch identifiers, non-negative/in-range global joint references and cancellation checks while traversing large batches. The semantic-validation focused test suite is run on every development-branch push.


## Skinned stream semantic validation

The package semantic validator verifies every embedded skinned vertex-stream manifest and its batch payload hashes, checks the manifest's source skeletal/palette filenames and SHA-256 values against the paired sidecars beside the stream directory, and reports the number of verified stream packages. A damaged payload, missing source sidecar, unsafe source filename, or stale source hash prevents the package semantic gate from reporting success. The semantic report schema is version 3 and includes the skinned-stream package count. This is integrity verification for Porting Studio intermediates, not validation of native console fetch declarations or GPU execution.
