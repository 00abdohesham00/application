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
- File-count, text-file-size, line-count, line-length, and issue-count limits bound work on untrusted package contents.
- Cancellation is observed during traversal and text parsing.

Quoted names and paths containing spaces are supported. Common MTL map options are skipped when resolving the texture filename.

## Desktop workflow

1. Build a prepared asset package using the existing package-preparation workflow.
2. Select **Validate Prepared Package** in the main toolbar.
3. Choose the prepared package directory.
4. Review the OBJ, MTL, reference, and issue summary.
5. Use **Validate Again** after making corrections.
6. Export a JSON report when the validation result is ready.

The report is written as `portingstudio-semantic-validation.json` at the package root. Existing reports are never overwritten; remove or rename an earlier report before exporting another one. The report includes schema version, generation time, package folder name, counts, validity, and issues. It does not include absolute package paths.

## Regression tests

Run the dedicated harness on Windows with:

```powershell
dotnet run --project SemanticValidation.Tests/SemanticValidation.Tests.csproj --configuration Release
```

The harness covers valid quoted references, missing material libraries and definitions, package path traversal, missing textures, `usemtl` without a library, cancellation, JSON report content, and no-overwrite behavior.

## Current boundaries

- Only OBJ/MTL relationships and texture-map references are analyzed.
- This does not parse arbitrary proprietary material formats or proprietary game containers.
- A successful result means the inspected references are internally consistent; it does not establish that the assets can be loaded by an Xbox 360 title.
- Native XPR/XG resource generation, XDK shader compilation, game-specific resource linking, and runtime testing remain separate work.
