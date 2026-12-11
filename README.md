# PS4-to-Xbox 360 Porting Studio — Advanced

Incremental .NET 10 WPF application for inspecting, validating and preparing authorized game assets. This package continues the supplied Advanced project; it is not a rewrite.

## Structure

- `PortingStudio/` — WPF application, existing viewers/inspectors, compatibility workspace and preparation services.
- `PortingStudio/Services/MeshRepairOptimizationService.cs` — non-destructive OBJ repair and approximate vertex-cluster optimization.
- `PortingStudio/MeshRepairWindow.xaml` — UI for mesh repair/optimization.
- `PortingStudio/Services/MtlMaterialConversionService.cs` — engine-neutral MTL-to-JSON material manifest conversion.
- `PortingStudio/Services/PreparedPackageManifestService.cs` — deterministic file inventory and SHA-256 package manifest.
- `PortingStudio/Services/PreparedAssetPackageBuilder.cs` — integrated multi-model preparation with dependency closure, shared-dependency deduplication, transactional staging and no-overwrite output.
- `Tests/` — custom console regression runner; execute it directly with `dotnet run`, not `dotnet test` alone.
- `DemoAssets/PortingStudioDemoGame/` — supplied small OBJ/MTL/PPM test project.
- `REQUIREMENTS-COVERAGE.md` — comparison against the original development assignment/SRS.
- `MODIFIED-FILES.md` — exact new/modified file inventory.

## New mesh repair workflow

1. Open the Xbox 360 Compatibility Engine workspace from the main application.
2. Select an OBJ model.
3. Choose **Repair / optimize mesh**.
4. Choose a new output `.obj` path. Existing files and the source OBJ are never overwritten.
5. Select repair operations and a quality preset.
6. Run the operation and review the before/after counts and warnings.
7. Open the result in the model viewer and visually inspect it before downstream use.

Operations include duplicate-position welding (default tolerance 1e-6 model units), removal of unused vertices, removal of degenerate triangles, local winding propagation across manifold two-face edges, and scale-aware planar concave polygon ear clipping with self-intersection checks and a warned fan fallback for unsupported/unsafe polygons. The output retains UV/normal declarations, face-corner attributes, and object/group/material directives. Invalid faces are omitted from geometry and retained as comments for manual review.

### Simplification warning

Quality presets below 100% use deterministic spatial vertex clustering. This is a real geometry reduction/preparation operation, but it is not a feature-aware quadric-error decimator. It can collapse thin features, alter silhouettes and merge positions across UV seams or hard-normal boundaries. Inspect the output. No claim is made that this preserves visual fidelity.

### Winding warning

Winding propagation enforces local consistency across manifold triangle adjacency. It cannot infer intended outward orientation for open/disconnected/non-manifold surfaces and does not stitch topologically split vertices that merely share coordinates unless those vertices were welded first.

## Material conversion

Select an MTL file and export an engine-neutral JSON manifest. Common ambient/diffuse/specular/emissive colors, opacity, shininess, illumination model, texture references and unknown properties are recorded. Texture paths are retained and checked relative to the MTL location. Missing dependencies are warnings. No Xbox 360 shader bytecode, proprietary material format or GPU state object is generated.

## Texture conversion

PPM P3/P6, PNG, JPEG, BMP, TIFF and uncompressed 8-bit grayscale / 24- or 32-bit true-color TGA source textures can be decoded and converted to PNG, BMP, JPEG or TIFF. Raster input is normalized to BGRA32 to preserve alpha where the source and destination formats support it. RLE/color-mapped TGA and DDS remain unsupported. The written file is decoded again and its dimensions checked. RGBA base and full mip-chain estimates are reported. These are uncompressed estimates; they are not console-specific encoded sizes. DDS and Xbox 360-specific tiled/compressed formats are not implemented and require a legitimate external toolchain/SDK where applicable.

## Integrated prepared asset package workflow

In the Xbox 360 Compatibility Engine workspace, select one or more OBJ models in the package list (Ctrl/Shift for multi-selection) and choose **Build dependency-closed package**. The workflow runs the existing OBJ preparation service for every selected model, triangulates each model, resolves its referenced MTL libraries and texture maps, preserves source-relative folder structure, merges outputs into a new or empty destination, deduplicates byte-identical shared dependencies, and writes a SHA-256 manifest. It preflights destinations and rolls back files committed by the current run if a commit fails. The original source tree is never modified. Select and package additional models by running the operation into a separate package folder; multi-model selection is supported by the service API and regression runner.

The compatibility workspace can also create `portingstudio-package-manifest.json` inside an existing prepared output folder. The manifest records relative file paths, sizes, SHA-256 hashes, profile and explicit limitations. The result is a dependency-prepared asset folder and inventory/checksum manifest only. It is not an Xbox 360 package, XEX or executable build.

## Build and test on Windows

Requirements: Windows 10/11, .NET 10 SDK and Windows Desktop Runtime.

```powershell
dotnet build .\PortingStudio\PortingStudio.csproj
dotnet run --project .\PortingStudio\PortingStudio.csproj
```

Run the custom regression harness:

```powershell
dotnet run --project .\Tests\PortingStudio.RegressionTests.csproj -- .\DemoAssets\PortingStudioDemoGame
```

The runner reports each assertion and a final `RESULT: ... passed, ... failed` line. The source currently contains 107 `Check(...)` assertions. This is a count of assertions in source, not a claim that they passed. A Windows .NET 10 GitHub Actions run reached the application build and exposed one collection-type compile error in SFO notes; that error has been fixed on the branch. The corrected latest revision still needs a fresh CI run, so no passing build/test result is claimed.

## Platform and security limitations

- Configurable Xbox 360-oriented limits are conservative project-planning heuristics, not undocumented official hardware limits.
- Structural validation does not prove Xbox 360 compatibility.
- No PS4 executable decompilation, DRM/encryption bypass, shader compiler, console SDK packaging, XEX generation, or target hardware/runtime verification is provided.
- OBJ preparation ear-clips planar concave polygons and rejects projected self-intersections before clipping. It skips self-intersecting and degenerate polygons rather than emitting invalid triangles. Other unsupported, non-planar or degenerate polygons may use a warned fan fallback; visually inspect fallback faces.
- Mesh repair writes a separate OBJ. Its MTL/texture references remain relative to the original layout; use the existing OBJ preparation pipeline to copy dependencies into a prepared package and verify the resulting relative paths. The repair window explicitly warns about this limitation.
- Use only unencrypted assets you are authorized to inspect and legitimate development tools.


### PS4 package and metadata inventory

The scanner recognizes common PS4-related container extensions such as PKG, PSARC, PFS and SDAT for inventory purposes. It does not extract, decrypt or validate their proprietary contents. PARAM.SFO files receive bounded PSF-header/index-table validation and selected string fields (for example TITLE) are surfaced in the compatibility report. This is metadata inspection, not package validation or game compatibility certification.


MTL conversion also preserves common PBR extension values (`Pr` roughness and `Pm` metallic) and their `map_Pr` / `map_Pm` texture references in the engine-neutral manifest, with [0, 1] clamp warnings. These fields are not translated into console shader bytecode.


Directory scan results now normalize relative asset paths to forward slashes on every operating system, so report references and compatibility checks remain stable between Windows and Unix-like hosts.

TGA regression coverage also exercises 24-bit bottom-right-origin pixel reordering, in addition to 32-bit alpha and grayscale decoding.


Latest Windows .NET 10 CI verification: application and regression projects build with 0 warnings and 0 errors; the regression runner reports **107 passed, 0 failed** on the tested PR merge commit.

OBJ triangulation regression coverage now also verifies that reversed concave input faces retain clockwise triangle winding.

PARAM.SFO structural regression coverage also verifies that a string's declared data length cannot exceed its allocated data block.

PARAM.SFO validation now recognizes the supported binary, UTF-8 string and 32-bit integer field formats, rejects unknown formats and malformed integer lengths, and decodes inspected UTF-8 fields strictly.

MTL texture dependencies can be resolved against an explicit project asset root. Relative references that escape that root and absolute external paths are left unresolved with warnings; project-internal references across folders remain supported.
