# Build and test status — 10 December 2026

## Latest verified Windows CI

- Target: Windows runner, .NET 10 SDK.
- WPF Release build: **passed**.
- Regression harness with the supplied demo project: **150 passed, 0 failed**.
- Verified commit: `664c8633e3443e04e6547b7f134002fd8c786cb0`.
- CI now passes `DemoAssets/PortingStudioDemoGame` to the regression runner, covering generated fixtures and the repository's supplied OBJ/MTL/PPM demo assets.
- CI compilation and regression tests do not replace a local UI walkthrough or testing against the user's own game assets.

## Latest Part A changes

- OBJ importing, mesh repair, topology analysis and dependency preparation share validated projected ear-clipping for concave polygons while preserving winding and original face-corner UV/normal references.
- Invalid, self-intersecting, duplicate-corner and degenerate polygons are rejected with warnings/comments rather than emitted as guessed geometry.
- OBJ preparation enforces bounded file, line, declaration, polygon, material-library, warning, dependency and aggregate-triangle limits.
- MTL texture resolution is constrained to the selected project root. The material-manifest converter rejects traversal outside that root, rejects reparse points along source/texture paths, bounds input size/lines/materials/warnings, and allows legitimate references such as `../Textures/tiny.ppm` when the project root is supplied.
- PSMB export enforces the reader's material-name, 16-bit vertex, per-submesh index, submesh-count and 512 MiB container limits.
- CI regression coverage includes positive in-project relative texture resolution and negative path-traversal cases.

## Run locally on Windows

From the project root in PowerShell:

```powershell
git pull --ff-only
dotnet build .\PortingStudio\PortingStudio.csproj -c Release
dotnet run --project .\Tests\PortingStudio.RegressionTests.csproj -c Release -- .\DemoAssets\PortingStudioDemoGame
```

Expected final test line:

```
RESULT: 150 passed, 0 failed
```

The WPF app still needs local visual testing with the user's own game assets before claiming full end-to-end validation.

## Scope boundary

PSMB is an engine-neutral intermediate mesh container, not an Xbox 360-native GPU format. Part A currently provides OBJ geometry preparation, validation, repair, topology diagnostics, MTL-to-JSON material description, texture conversion, dependency-closed asset preparation, and PSMB export/read-back. Target-engine vertex declarations, proprietary resource packing, skeletons/skin weights, animation, LOD conventions, collision formats, shader/material runtime mapping, and actual console build/runtime verification remain outside the current implementation.
