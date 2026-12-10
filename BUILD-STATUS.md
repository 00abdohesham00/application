# Build and test status — 10 December 2026

## Latest verified Windows CI


- Target: Windows runner, .NET 10 SDK.
- WPF application build: **passed**.
- Regression harness: **142 passed, 0 failed**.
- Verified code commit: `559fccc6f5e4264b5c70b3fe6e52475c863b6839`.
- The CI run validates compilation and the custom regression harness. It does not replace a local UI walkthrough or testing with the user's own game assets.

## Latest Part A changes

- The OBJ importer, mesh repair service, topology analyzer and dependency-preparation pipeline now use validated projected ear-clipping for concave polygons. The preparation pipeline preserves each original face-corner token (including UV/normal references and negative-index notation) when emitting triangles.
- Self-intersecting, duplicate-corner, degenerate or otherwise invalid polygons are skipped with warnings/comments rather than guessed into overlapping geometry.
- The OBJ preparation pipeline enforces file-size, line-count, line-length, declaration-count, polygon-corner, material-library, warning-accumulation, dependency-size and aggregate ten-million-triangle limits.
- MTL diffuse texture references are constrained to the OBJ project directory, including reparse-point checks.
- PSMB exporter material-name limits are aligned with the strict PSMB reader. Export partitions at the 16-bit vertex and 30-million-index limits, caps containers at 100,000 submeshes, and refuses files larger than the reader's 512 MiB limit.
- README, technical documentation and changelog were updated to match the implementation.

## Run locally on Windows

From the project root in PowerShell:

```powershell
git pull --ff-only
dotnet build .\PortingStudio\PortingStudio.csproj -c Release
dotnet run --project .\Tests\PortingStudio.RegressionTests.csproj -c Release
```

The expected final test line for the currently verified code is:

```
RESULT: 138 passed, 0 failed
```

A local run is still required on the user's machine before relying on the WPF UI with personal project files.

## Scope boundary

PSMB is an engine-neutral intermediate mesh container, not an Xbox 360-native GPU format. Part A currently supports OBJ geometry preparation, validation, repair, topology diagnostics, and PSMB export/read-back. Target-engine vertex declarations, proprietary resource packing, skeletons/skin weights, animation, LOD conventions, collision formats, shader/material runtime mapping, and actual console build/runtime verification remain outside the current implementation.
