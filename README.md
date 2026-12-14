# PS4-to-Xbox 360 Porting Studio — Advanced

Incremental .NET 10 WPF application for inspecting, validating and preparing authorized game assets. This package continues the supplied Advanced project; it is not a rewrite.

## Structure

- `PortingStudio/` — WPF application, existing viewers/inspectors, compatibility workspace and preparation services.
- `PortingStudio/Services/MeshRepairOptimizationService.cs` — non-destructive OBJ repair and approximate vertex-cluster optimization.
- `PortingStudio/MeshRepairWindow.xaml` — UI for mesh repair/optimization.
- `PortingStudio/Services/MtlMaterialConversionService.cs` — engine-neutral MTL-to-JSON material manifest conversion.
- `PortingStudio/Services/PreparedPackageManifestService.cs` — deterministic file inventory and SHA-256 package manifest.
- `PortingStudio/Services/PreparedPackageSemanticValidator.cs` — bounded OBJ → MTL → texture dependency validation inside prepared packages.
- `PortingStudio/Services/PreparedPackageSemanticValidationReportExporter.cs` — versioned, portable JSON export of semantic validation findings.
- `PortingStudio/Services/PreparedAssetPackageBuilder.cs` — integrated multi-model preparation with dependency closure, shared-dependency deduplication, transactional staging and no-overwrite output.
- `PortingStudio/Services/Xbox360TextureExportService.cs` and `Xbox360DdsWriter.cs` — caller-described Xenos 2D mip untile/endian conversion to standard BC1–BC5 DDS output.
- `PortingStudio/Services/Xbox360DdsBaseLevelTiler.cs` — bounded forward tiling of plain 2D BC1/BC2/BC3/BC5 DDS base levels or complete standard linear mip chains. Each converted mip is a separate allocation.
- `PortingStudio/Services/Xbox360TiledDdsMipPackageWriter.cs` — writes those independent mip buffers into a new SHA-256-described intermediate folder with a versioned JSON manifest; this is not an XPR/XG resource.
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

PPM P3/P6, PNG, JPEG, BMP, TIFF, uncompressed and RLE TGA (8-bit grayscale, 16-bit grayscale-alpha, and 16/24/32-bit true-color), legacy DXT1-DXT5 / BC5-ATI2 DDS, and DX10 BC1/BC2/BC3/BC4/BC5 DDS source textures can be decoded and converted to PNG, BMP, JPEG or TIFF. Raster input is normalized to BGRA32 to preserve alpha where the source and destination formats support it. DDS-to-raster conversion emits the base mip only; source mip levels are validated but are not copied into raster output. DX10 BC6H/BC7, cubemaps, volume textures, color-mapped TGA and Xbox-specific tiled/swizzled payloads remain unsupported by the general raster decoder. The Microsoft `XBOX` DDS extension is a separate platform-specific container; its tile mode is not assumed to be the Xbox 360 Xenos layout, and it remains rejected until a decoder for the exact target graphics platform and XDK/GDK generation is available.

The `Xbox360TextureUntiler` service contains separately tested 2D and 3D Xenos block-address untile primitives, explicit endian transforms, cancellation and source-extent/work limits. `Xbox360TextureExportService.Export2DToDds` now connects independently described 2D Xenos mip slices to the untile path and then to `Xbox360DdsWriter`, which emits standard linear DDS files for BC1–BC5 (legacy DXT1/DXT3/DXT5 or DX10 BC4/BC5). The caller must supply trustworthy pixel dimensions, per-mip block dimensions, aligned pitches, source slices and endian metadata; the service validates that metadata and each output mip payload. The forward DDS tiler also converts a complete standard linear BC mip chain into separately allocated Xenos-tiled mip buffers, with aggregate output limits and cancellation; it does not reconstruct packed mip tails. The writer caps payloads at 256 MiB, streams its header and mip payloads into a same-directory temporary file (avoiding a second full-size output buffer), preflights destination safety before untile work, and refuses overwrite. This is a bounded 2D Xenos-mip-to-standard-DDS export path, not automatic proprietary-container extraction or an Xbox 360 XPR/XEX writer. Packed mip tails, array/cubemap metadata, and automatic extraction remain unsupported. The existing raster converter can read back supported standard DDS output. Resource estimates remain planning values, not hardware allocation measurements.

## Integrated prepared asset package workflow

In the main Asset Browser, select one or more OBJ rows (Ctrl/Shift for multi-selection) and choose **Prepare OBJ Package** to create a dependency-closed prepared folder in a separate output location. The operation supports cancellation and reports model/file/triangle totals. For the more complete package workflow, the Xbox 360 Compatibility Engine workspace also offers **Build dependency-closed package**. The workflow runs the existing OBJ preparation service for every selected model, triangulates each model, resolves its referenced MTL libraries and texture maps, preserves source-relative folder structure, merges outputs into a new or empty destination, deduplicates byte-identical shared dependencies, and writes a SHA-256 manifest. The package build, manifest verification and final read-only compatibility revalidation support cancellation through the package-operation cancel control. A failed or cancelled output commit rolls back files written by that run and removes newly created empty output directories where safe. If cancellation happens during final revalidation, the completed package and manifest remain available and the UI reports that revalidation is incomplete. The workflow preflights destinations before committing files. The original source tree is never modified. Select and package additional models by running the operation into a separate package folder; multi-model selection is supported by the service API and regression runner.

The compatibility workspace can also create `portingstudio-package-manifest.json` inside an existing prepared output folder. The manifest records relative file paths, sizes, SHA-256 hashes, profile and explicit limitations. `PreparedPackageManifestService.Verify(...)` independently checks the manifest schema, safe relative paths, duplicate entries, file sizes, SHA-256 hashes, missing files and unexpected files without modifying the package. A successful result confirms inventory integrity only; it does not prove that assets are semantically valid or Xbox 360 compatible. `PreparedPackageSemanticValidator.Validate(...)` checks OBJ `mtllib` and `usemtl` references, MTL texture-map dependencies, missing files, unsafe/out-of-root paths, quoted filenames and supported map options. It rejects reparse-point paths and applies bounded traversal, file and line limits with cancellation support. Both dependency-closed package creation and the standalone **Create package manifest** workflow run these semantic checks and save `portingstudio-semantic-validation.json` with a schema version, validation counts, validity flag and findings. The report is included in the SHA-256 inventory manifest, contains no absolute filesystem paths and refuses to overwrite an existing report. This is semantic dependency validation, not image decoding or console certification. The result remains a dependency-prepared asset folder and inventory/checksum manifest only; it is not an Xbox 360 package, XEX or executable build.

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

The runner reports each assertion and a final `RESULT: ... passed, ... failed` line. Windows .NET 10 CI run [#1316](https://github.com/00abdohesham00/application/actions/runs/49036206667) verified commit `827a922d`: both Release builds succeeded with **0 warnings / 0 errors** and the runner reported **413 passed, 0 failed**. This includes streamed DDS output, Xenos 2D untile-to-DDS-to-raster-readback, package path-boundary checks and the existing mesh/texture/material/PS4 regressions. Pull-request commits are tested through the pull-request workflow; main pushes and manual dispatch are also supported.

## Platform and security limitations

- Configurable Xbox 360-oriented limits are conservative project-planning heuristics, not undocumented official hardware limits.
- Structural validation does not prove Xbox 360 compatibility.
- No PS4 executable decompilation, DRM/encryption bypass, shader compiler, console SDK packaging, XEX generation, or target hardware/runtime verification is provided.
- OBJ preparation ear-clips planar concave polygons and rejects projected self-intersections before clipping. It skips self-intersecting and degenerate polygons rather than emitting invalid triangles. Other unsupported, non-planar or degenerate polygons may use a warned fan fallback; visually inspect fallback faces. OBJ vertex RGB/RGBA extension data is detected and warned about. The preview does not preserve it; preparation retains the original declarations but does not convert them into target vertex-color data.
- Mesh repair writes a separate OBJ. Its MTL/texture references remain relative to the original layout; use the existing OBJ preparation pipeline to copy dependencies into a prepared package and verify the resulting relative paths. The repair window explicitly warns about this limitation.
- Use only unencrypted assets you are authorized to inspect and legitimate development tools.


### PS4 package and executable inspection

The scanner recognizes PS4-related PKG, PSARC, PFS, SELF/SPRX and ELF assets. Compatibility analysis now performs bounded structural inspection rather than relying only on filename extensions:
- PKG: validates the big-endian package header, declared file/body/content/PFS ranges, entry-table bounds, individual entry payload ranges and encrypted-entry/key-slot flags; plaintext PARAM.SFO entries are inspected in place and selected metadata such as TITLE is surfaced.
- PSARC: validates the header, TOC, fixed 16-bit block-size table, block references and stored data ranges.
- PFS: validates the little-endian superblock, format/version, block size, read-only/clean flags and basic inode metadata consistency.
- SELF/SPRX: validates the SELF header, metadata region, segment table and non-overlapping stored segment payload bounds; SELF magic is also detected in generic BIN/PRX files.
- ELF: validates class/endianness, header and section/program table bounds, plus file-backed program segment sizes and alignment; ELF magic is also detected in generic BIN/PRX/object files. Entry-point containment in executable PT_LOAD segments is also checked for standard ET_EXEC/ET_DYN and PS4 ET_SCE_EXEC/ET_SCE_DYNEXEC types.


SELF/SPRX inspection also checks the embedded ELF header and its program/section table bounds. These checks do not decrypt packages or filesystems, verify cryptographic signatures, decompress archives, extract files or convert executable code. PARAM.SFO files receive bounded PSF-header/index-table validation and selected metadata fields are surfaced in the compatibility report. Structural inspection is not game compatibility certification.


MTL conversion preserves common classic and PBR material values, including `Tf` transmission filter, `sharpness`, `Pr` roughness and `Pm` metallic. Texture map options are validated and retained alongside quoted paths in the engine-neutral manifest. This manifest is not translated into Xbox 360 shader bytecode.


Directory scan results now normalize relative asset paths to forward slashes on every operating system, so report references and compatibility checks remain stable between Windows and Unix-like hosts. OBJ topology analysis also validates positive and negative vertex, texture-coordinate and normal indices in face corners, rather than treating a geometrically valid face as safe when its UV/normal references are invalid.

TGA conversion supports uncompressed and RLE 8-bit grayscale, 16-bit grayscale-alpha, and 16/24/32-bit true-color images, including origin reordering and descriptor-declared alpha. DDS conversion decodes legacy DXT1-DXT5 blocks (including premultiplied-alpha DXT2/DXT4) and signed/unsigned BC5/ATI2 two-channel blocks, and validates mip-chain dimensions. Raster exports emit the base mip only; DX10 formats, cubemaps, volume textures and Xbox 360 swizzling remain unsupported.


Windows .NET 10 CI run #1268 verified the semantic-report exporter and its four additional regression assertions.

OBJ triangulation regression coverage now also verifies that reversed concave input faces retain clockwise triangle winding. Polygon triangulation and topology inspection retain double-precision coordinates and use translated projection coordinates to reduce precision loss for meshes positioned far from the world origin.

PARAM.SFO structural regression coverage also verifies that a string's declared data length cannot exceed its allocated data block.

PARAM.SFO validation now recognizes the supported binary, UTF-8 string and 32-bit integer field formats, rejects unknown formats and malformed integer lengths, and decodes inspected UTF-8 fields strictly.

MTL texture dependencies can be resolved against an explicit project asset root. Relative references that escape that root and absolute external paths are left unresolved with warnings; project-internal references across folders remain supported.


Latest OBJ preview diagnostics: the WPF OBJ loader now reports the number of zero-area triangles skipped during fan triangulation, while retaining valid triangles from the same file. The regression source includes a mixed valid/degenerate-face fixture; it has not yet been executed in the deferred final test pass.

## Latest cross-section implementation update
- **C — Materials:** Unknown MTL directives now preserve both the property key and the complete source line in the engine-neutral manifest, allowing later target-specific translators to inspect values that this converter does not understand.
- **D — PS4 analysis:** ELF inspection now validates PT_LOAD virtual-memory ranges against the address space in addition to file-backed segment bounds. Added a malformed ELF fixture for virtual-range overflow.
- **A — geometry:** OBJ preview and preparation input ceilings are aligned at 256 MB, 1,000,000 characters per line and 5,000,000 lines; malformed MTL quoted map paths are isolated so later materials remain readable.
- **B — textures:** The current decoder supports uncompressed/RLE TGA and legacy DXT1-DXT5 plus BC5/ATI2 DDS. DDS conversion validates the declared mip payload but emits only the base mip; DX10, cubemaps, volume textures and Xbox 360 swizzling remain unsupported.
- **C — materials:** MTL conversion preserves unsupported directive source lines as well as keys, and texture-map vector options correctly consume negative numeric components.
- **D — PS4 analysis:** ELF PT_LOAD validation also rejects non-power-of-two alignment and incongruent file-offset/virtual-address alignment.
- Static regression inventory: **225 `Check(...)` call sites**; source count only, not executed results.
- **E — Xbox 360 adaptation:** Added conventional vertex/index buffer footprint estimates with configurable vertex stride, 16/32-bit index selection, allocation alignment and unified-memory budget comparison. Xenos mip helpers also expose minimum addressed source extents and enforce per-level and aggregate address-work limits. These remain planning/untile primitives and do not model full resource-container layouts.
- **H — UI workflow:** The compatibility engine now displays an aggregate geometry-buffer estimate from inspected OBJ vertex/triangle counts, with the 32-byte vertex stride assumption and limitations shown explicitly.
- **G — regression source:** Added coverage for unknown MTL directive preservation, ELF PT_LOAD virtual-range overflow and geometry-buffer planning. The source inventory is now 223 `Check(...)` call sites; these have not been executed in the deferred final test pass.

## Latest mesh-analysis hardening
- **A:** Mesh quality analysis now rejects OBJ files containing a line longer than 1,000,000 characters or more than 5,000,000 lines, with explicit diagnostics. Topology analysis now applies the same 5,000,000-line total-input ceiling in addition to its existing per-line, vertex and face limits.
- Added regression source for the oversized-line quality-analysis rejection. The static regression inventory is now 223 `Check(...)` call sites; the suite remains intentionally unexecuted during this implementation phase.

## Latest OBJ preview and preparation safeguards
- **A — preview:** The OBJ preview loader now enforces a 256 MB file limit, 1,000,000-character line limit and 5,000,000-line limit before tokenizing input.
- **A — preparation:** OBJ preparation now also stops after 5,000,000 lines, complementing its existing file-size, line-length, declaration, face and polygon-corner limits.
- Added regression source proving that the preview loader rejects an oversized line before tokenization. The static regression inventory is **223 `Check(...)` call sites**, not executed test passes.

- **A — structural inspection:** The standalone OBJ model inspector now also enforces a 5,000,000-line ceiling. This keeps scanning, inspection, preview and preparation from having materially different total-line exposure.

## Latest geometry/material and executable-header regression coverage
- **A/C — OBJ material dependencies:** Added a fixture covering quoted material-library filenames, material names and texture filenames containing spaces, plus map options, through the actual OBJ preview loader.
- **D — ELF validation:** Added a malformed PT_LOAD fixture proving that non-power-of-two segment alignment is rejected by structural inspection.
- Static regression inventory: **223 `Check(...)` call sites**. This is source coverage inventory only; the full suite remains deferred and has not been run for this revision.

- **C — material preview correctness:** The OBJ MTL preview loader now treats negative numeric components in `-o`, `-s` and `-t` texture-map vector options as values, not as new options. The quoted-path regression now uses a negative offset to cover this case.

## Latest OBJ material parsing hardening
- The preview MTL loader now rejects an unterminated quoted texture-map filename at that declaration, while continuing to parse later materials in the same library.
- Added a regression fixture with a malformed `map_Kd` followed by a valid material and diffuse color. This protects the rest of a library from one broken quoted texture path.
- Static regression inventory: **224 `Check(...)` call sites**. The source inventory is not an executed test result; the full build and suite remain intentionally deferred.
- **D — ELF section validation:** The structural inspector now checks each section's file-backed payload range, correctly exempts SHT_NOBITS sections from file-byte bounds, and rejects non-power-of-two `sh_addralign` values. Regression source covers truncated section payloads and invalid alignment.

- **D — ELF segment alignment:** Added a second malformed ELF fixture for a power-of-two `p_align` whose file offset and virtual address are incongruent, alongside the non-power-of-two alignment fixture. The analyzer rejects both structural cases.
- Static regression inventory is now **225 `Check(...)` call sites**; execution remains deferred.


## Latest continuation — combined Xbox 360 memory planning
- **E:** Added a combined unified-memory estimate that totals logical texture mip payloads, aligned geometry-buffer allocations and an explicitly supplied reserve. It reports budget utilization and over-budget status, and rejects negative inputs and arithmetic overflow.
- **H:** The compatibility dashboard now shows combined texture-plus-geometry utilization alongside the geometry estimate. It explicitly notes that unmodeled title costs and actual Xenos layout/residency are not inferred.
- **G:** Added regression source for combined totals, budget overruns, negative values and overflow. The current static source inventory is **229 `Check(...)` call sites**; these are not executed test results.
- Full build and regression execution remain deferred until the implementation pass is substantially complete.


## Latest implementation continuation
- **A — OBJ vertex-color diagnostics:** Preview detects OBJ vertex RGB/RGBA extension attributes and warns that they are not preserved. Preparation retains original vertex declarations but warns that it does not convert them into target vertex-color streams.
- **D — ELF section validation:** Every ELF section header is now inspected for file-backed payload bounds and valid power-of-two alignment. SHT_NOBITS is correctly treated as memory-only and excluded from file payload range checks.
- **G — regression source:** Added preview/preparation OBJ vertex-color warning checks and malformed ELF fixtures for out-of-file section payloads and invalid section alignment.
- Static regression source inventory: **238 `Check(...)` call sites**. This is a source count, not an executed pass count. Build and regression execution remain deferred as requested.


ELF executable inspection now checks that a non-zero entry point in standard ET_EXEC/ET_DYN files falls inside the memory range of an executable PT_LOAD segment. This is a structural consistency check only; it does not validate relocations, signatures, loader behavior or runtime compatibility.


## Latest continuation — MTL recovery, index planning and ELF reporting

- **A/C:** Corrected the malformed MTL regression fixture so it contains actual newline and quote escapes; it now exercises an unterminated texture filename followed by a valid material declaration.
- **D:** The ELF report now prints the entry-point address and whether an executable PT_LOAD mapping was found, alongside the structural validation.
- **E:** Added `RecommendIndexElementBits` to select a conventional 16-bit or 32-bit index width from the highest referenced vertex index. The helper rejects indices outside the vertex array and explicitly does not claim to encode a hardware-specific buffer.
- **G:** Added boundary regressions for vertex index 65,535 (16-bit), 65,536 (32-bit), and an out-of-range index. Static regression inventory: **243 `Check(...)` call sites**, not executed pass count.
- The Windows CI run for the preceding revision built the WPF application but failed compiling the regression runner due to over-escaped C# fixture text. That fixture has been corrected; the new revision's CI run is queued/in progress. No regression pass result is claimed yet.


## Latest geometry and regression-runner continuation

- **A:** Mesh repair now uses the existing conservative ear-clipping triangulator for concave polygons instead of an unconditional triangle fan. Faces that cannot be safely triangulated are preserved as review comments rather than silently emitted as potentially incorrect triangles.
- **G:** Added a concave six-corner polygon regression checking the expected four triangles and zero degenerate triangles. The regression source currently contains **243 `Check(...)` call sites**; this is not an executed pass count.
- The latest completed CI attempt built the WPF application, then exposed four regression-runner compile errors: one nullable-boolean assertion and a duplicated multi-frame TIFF fixture. Both source issues have been corrected. Newer CI attempts were cancelled while later commits superseded them; a clean run for the current branch head is still needed.


## Latest package-verification hardening

- Package verification now applies the same 1,000,000-file ceiling as manifest creation, including a bounded count while enumerating actual package contents.
- Manifest verification rejects missing descriptive metadata and unsafe path syntax containing a colon (including Windows NTFS alternate-data-stream forms) or NUL characters.
- Added a regression assertion for alternate-data-stream path rejection.
- Static regression inventory: **265 `Check(...)` call sites**. This is a source count only, not an executed test result.
- The new changes have not yet been verified by a fresh Windows .NET 10 CI run.

- The latest follow-up also rejects Windows-invalid filename characters, trailing dots/spaces, and reserved DOS device names in package paths. Creation and verification now share the same portability rules.
- File size is taken from the opened stream during hashing, and verification hashes the opened stream after checking its length, reducing metadata/hash race inconsistencies.
- Added regression coverage for non-portable names, extension metadata mismatch and missing descriptive metadata. Static source inventory: **265 `Check(...)` call sites**; execution remains pending.


## Latest verified development update — 12 December 2026

- Mesh-quality analysis now bounds duplicate-position comparison work, prioritizes recent spatial candidates, checks cancellation during post-processing, and rejects polygons above the shared 256-corner safe-triangulation limit.
- OBJ preparation retains at most 10,000 warnings and reports how many were suppressed.
- Windows .NET 10 CI run #988 passed: **279 regression checks, 0 failures**; both the WPF application and regression runner built successfully.
- These are analysis, preparation and planning improvements. They do not constitute Xenos texture untile/swizzle conversion, shader bytecode translation, Xbox 360 executable generation, or hardware compatibility certification.


## Latest verified safety and planning update — 12 December 2026

- Geometry index planning validates the highest referenced vertex, rather than assuming every allocated vertex is referenced.
- Prepared asset packaging is bounded to 10,000 selected paths, 1,000,000 files, 2,000,000 traversal entries and 8 GiB of unique staged payload. Hashing/copying is cancellable; reparse points are rejected during staged traversal.
- Texture conversion batches are bounded to 10,000 sources and honor cancellation before creating output directories.
- Windows .NET 10 CI run #1005 passed: **286 regression checks, 0 failures**; WPF application and regression runner both built successfully.
- These are verified asset-analysis, preparation and planning capabilities. They do not establish PS4 decryption, Xenos texture untile/swizzle, Xbox 360 shader compilation, XEX generation or hardware compatibility.


## Latest verified compatibility-report safeguards — 12 December 2026

- Compatibility reports cap retained diagnostics at 10,000 entries and use hash-based de-duplication for the retained details.
- Suppressed findings remain represented in severity totals and readiness scoring, with an explicit report warning that details were capped.
- Windows .NET 10 CI run #1010 passed: **288 regression checks, 0 failures**; WPF application and regression runner both built successfully.


## Latest verified texture-decoder cancellation — 12 December 2026

- PPM parsing and color counting, DDS block decoding, and TGA pixel/RLE decoding now honor cancellation during their CPU-intensive loops.
- DDS/TGA payload reads use bounded chunks with cancellation checks.
- Windows .NET 10 CI run #1014 passed: **289 regression checks, 0 failures**; WPF application and regression runner both built successfully.

## Additional structural and cancellation hardening — 12 December 2026

- PSARC inspection rejects overlapping stored payload ranges between TOC entries while accepting adjacent payloads.
- ELF inspection validates nonzero section-name offsets against the declared section-name string table.
- MTL conversion and OBJ preparation's MTL dependency scan now honor cancellation more consistently.
- Regression fixtures were added for the new cases. These latest changes are pending Windows .NET 10 CI; the previously reported 289 passed / 0 failed result applies to the preceding revision.


## OBJ preview triangulation hardening — 12 December 2026

- **A:** The interactive OBJ preview now uses the same conservative ear-clipping triangulator as asset preparation for polygons with more than three corners. Concave polygons no longer get blindly split into a triangle fan that can fill areas outside the source face.
- Unsafe non-triangular polygons are skipped with a line-specific warning instead of producing misleading preview geometry.
- Added an L-shaped concave polygon regression that checks the expected four triangles and confirms no triangle centroid falls inside the polygon's concave notch.
- The change is committed on the development branch and awaits its own Windows CI run.

## Latest verified texture planning and report-export update — 12 December 2026

- DX10 BC4 resource estimates now honor the DDS-declared mip count, with one- and two-mip regression fixtures.
- The Xbox 360 compatibility engine window includes BC4 in its alternate compressed-memory scenarios.
- The compatibility dashboard now exports issue findings to CSV with quoted fields, preserved embedded line breaks and spreadsheet-formula-leading value neutralization.
- Windows .NET 10 CI run #1259 passed: **385 regression checks, 0 failures**; WPF and regression runner both built with **0 warnings / 0 errors**.
- These changes improve asset analysis, planning and reporting only. They do not implement Xenos texture tiling, Xbox shader compilation, XEX generation or hardware compatibility.


## Package progress reporting and latest verification — 13 December 2026

- H/F: The Asset Browser prepared-package workflow now reports live progress while preparing each OBJ, collecting its dependencies, and committing package files. The UI displays the current model/file stage while retaining cancellation.
- G: Added a synchronous progress recorder and regression coverage proving model, dependency and completion progress are emitted.
- E/B/D/G: Typed 2D/3D texture and geometry planner estimates are validated entry-by-entry before memory aggregation; reserved DX10 DDS resource miscFlag bits are rejected consistently by conversion and compatibility inspection.
- Windows .NET 10 CI run #1334 verified head b2fbd0a16e313f24307654927615b66fe2fc6c1a: both Release builds succeeded with 0 warnings / 0 errors; 426 passed / 0 failed.
- The workflow still creates prepared asset folders and standard DDS outputs only. It does not claim native XPR/XG packaging, Xenos runtime allocation, shader compilation or XEX generation.

- Xenos tiled-mip intermediate packages can be reopened with `Xbox360TiledDdsMipPackageVerifier.Verify`, which checks the manifest, mip layout progression, safe payload paths, declared lengths and SHA-256 integrity before downstream use. This is integrity checking, not an XPR/XG or hardware-compatibility certificate.
