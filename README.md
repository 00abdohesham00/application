# PS4-to-Xbox 360 Porting Studio — Advanced

## Recent integrated workflow: TGA texture batches

The unified **Build Geometry Pipeline** now converts supported prepared-package TGA images into replay-verified RGBA8 Xenos-tiled intermediate packages. If TGA files are present, the WPF workflow requires an explicit endian selection and explains each byte transform; pitch is padded to the next 32-pixel boundary. Each package includes a SHA-256-bound schema-v1 Xenos resource-layout sidecar, and the batch schema-v2 report records identities for both converted and unsupported/skipped sources. The verifier re-discovers the complete source inventory, replays converted packages, checks skipped-source hashes, requires and validates each layout sidecar, and reconciles the exact output inventory. The pipeline rejects a missing endian selection before publishing any stage. Unsupported TGA variants are reported as skipped. These are intermediate surfaces, not native XPR/XG resources. The same pipeline can optionally add a validated external skeletal interchange, palette partitions, skinned vertex/index streams and animation streams, then verify the supplemental skeletal package manifest in the aggregate readiness audit. See [prepared-package TGA batch documentation](docs/PREPARED_PACKAGE_TGA_TEXTURE_BATCH.md) and [prepared-package skeletal integration documentation](docs/PREPARED_PACKAGE_SKELETAL_INTEGRATION.md).

- `PortingStudio/Services/PngStructuralInspector.cs` — bounded, read-only PNG chunk and CRC validation for signature, IHDR, PLTE, consecutive IDAT, IEND, dimensions and color-type/bit-depth rules. It does not inflate IDAT or decode pixels.

- `PortingStudio/Services/GlbStructuralInspector.cs` — bounded, read-only GLB 2.0 container validation: exact file length, chunk ordering/alignment/bounds, strict UTF-8/JSON parsing, embedded-buffer/BIN consistency, and mesh/node/material counts. It does not decode geometry, images or animation and does not establish Xbox 360 compatibility.

Incremental .NET 10 WPF application for inspecting, validating and preparing authorized game assets. This package continues the supplied Advanced project; it is not a rewrite.

## Structure

- `PortingStudio/` — WPF application, existing viewers/inspectors, compatibility workspace and preparation services.
- `PortingStudio/Services/MeshRepairOptimizationService.cs` — non-destructive OBJ repair and approximate vertex-cluster optimization with optional open-boundary, non-manifold-edge and sharp-edge protection.
- `PortingStudio/MeshRepairWindow.xaml` — UI for mesh repair/optimization.
- `PortingStudio/Services/MtlMaterialConversionService.cs` — engine-neutral MTL-to-JSON material conversion, preserving recognized texture-map transforms/options and Porting Studio material metadata for alpha mode/cutoff and double-sided rendering.
- `PortingStudio/Services/PreparedPackageManifestService.cs` — bounded, reparse-point-safe package inventory and SHA-256 manifest verification (100,000-file and 250,000-entry traversal limits).
- `PortingStudio/Services/PreparedAssetPackageBuilder.cs` — integrated multi-model preparation with dependency closure, shared-dependency deduplication, transactional staging, no-overwrite output and bounded package size/complexity.
- `PortingStudio/Services/FileSystemPathSafety.cs` — shared guard that rejects reparse points in selected metadata files and every existing parent path component before DAT/HDR, SFO or PKG inspection.
- `PortingStudio/Services/Ps4PkgHeaderInspector.cs` — bounded, read-only PS4 PKG header, count-consistency, content/body/PFS range and entry-table metadata inspection; it does not decrypt or extract encrypted PFS game data.
- `PortingStudio/Services/DdsLinearDecoder.cs` — bounded DX10 single-surface RGBA8/BGRA8 top-mip decoder with channel-order normalization, row-pitch support and alpha/resource metadata validation.
- `PortingStudio/Services/ObjMeshLoader.cs` — bounded OBJ geometry import with generated normals, UVs and per-render-vertex tangent direction/handedness for downstream normal mapping. `IndexedMeshBufferExporter` writes those tangent frames in PSMB v2, while `IndexedMeshBufferReader` continues to accept v1.
- PSMB v2 read-back validation checks finite vertex attributes, normalized vertex normals, normalized tangent directions, tangent/normal orthogonality, ±1 tangent handedness, and in-range 16-bit indices. The v1 reader path remains available for older intermediate files; v1 files do not contain tangent frames.
- The Xbox 360 asset budget estimator now rejects impossible mip-chain lengths instead of counting repeated 1x1 levels. Its RGBA memory figures remain planning estimates and do not model Xenos tiling, compression, alignment or residency.
> Xenos resource-layout descriptor schema (metadata/range validation only; not native XPR/XG output): see [schema v1](docs/XENOS_RESOURCE_LAYOUT_SCHEMA_V1.md) and [native texture research notes](docs/XENOS_NATIVE_TEXTURE_RESOURCE_RESEARCH.md).
- `PortingStudio/Services/PreparedPackageAssetBudgetService.cs` — integrated bounded package inventory for DDS, PPM, PNG, BMP and JPEG textures; traverses directories without following reparse points, caps the scan at 250,000 entries and the texture list at 4,096, writes per-texture/per-mip RGBA8 estimates, records skipped/invalid candidates, and includes largest-model triangle threshold checks. For oversized textures it proposes an aspect-preserving dimension reduction and aggregates hypothetical RGBA8 mip-payload savings; it does not resize or encode the image.
- `PortingStudio/Services/RasterTextureHeaderInspector.cs` — bounded PNG IHDR, BMP DIB and JPEG SOF header inspection without full image decoding; validates PNG bit-depth/color-type and compression/filter/interlace fields, JPEG precision/component/segment consistency, dimensions, and caps JPEG header scanning. Header inspection does not validate full image payload integrity.
- `PortingStudio/Services/PreparedPackageMeshQualityAnalyzer.cs` — integrated PSMB geometry audit with per-model/per-submesh bounds, degenerate and repeated-index triangles, winding-vs-normal flags, UV range counts, tangent-frame presence, referenced/unreferenced vertices, connected geometry-island counts and an estimated FIFO-16 vertex-cache miss ratio. Writes `Xbox360-Preparation/MeshQuality/mesh-quality-report.json`; cache metrics are ordering diagnostics, not hardware guarantees or automatic repairs.
- `PortingStudio/Services/MaterialShaderTranslationPlanner.cs` — writes a bounded per-material translation plan with candidate base-color/lighting/alpha/normal modes, texture slots, approximate sampler/stage counts, manual-review items and fallbacks. Material enumeration and texture bindings are capped. This is not shader bytecode or a native material resource.
- `TtGamesGameAnalyzer` now compares adjacent readable PARAM.SFO CONTENT_ID metadata with the public PKG header content ID and surfaces mismatches as warnings; it still does not decrypt or extract encrypted game payloads.
- `PortingStudio/Services/Xbox360TextureTiling.cs` implements bounded 2D Xenos block-address calculation and untile-to-linear conversion, including the format-dependent 128x128, 64x64 and 32x32 block address periods.
- `PortingStudio/Services/Xbox360Texture3DTiling.cs` implements a separate bounded 3D Xenos address calculation and volume untile path using the distinct 32x16x4 macro-tile mapping; 3D volumes are not treated as stacks of 2D slices. Storage pitch remains 32-block aligned; the untile routine checks each computed address against the supplied allocation instead of assuming pitch × height equals the interleaved byte extent. It does not handle 3D/cube/array layouts or packed mip tails.
- `PortingStudio/Services/Xbox360TextureEndian.cs` applies the Xenos NONE, 8-in-16, 8-in-32 and 16-in-32 byte-lane modes. Endian conversion is a separate stage and must be selected from a verified texture descriptor; it is not guessed from a DDS file.
- `PortingStudio/Services/Xbox360TextureSurfaceConverter.cs` composes typed 2D and 3D untile paths with explicitly selected endian stages through separate surface descriptors; it still does not parse PS4 textures or produce native GPU resources. The untile and endian stages both accept cancellation, and invalid endian descriptor values are rejected before source processing.
- `CompatibilityAnalyzer` now recognizes `.psmb` intermediate mesh files, validates them through the production reader, records their vertex/triangle counts and distinguishes structural validity from Xbox 360-native compatibility.
- `PortingStudio/Services/DdsBc1Decoder.cs` — bounded conventional DDS BC1/DXT1 top-mip decoder to CPU RGBA.
- `PortingStudio/Services/DdsBc23Decoder.cs` — bounded conventional DDS BC2/DXT3 and BC3/DXT5 top-mip decoder to CPU RGBA.
- `PortingStudio/Services/DdsBc45Decoder.cs` — bounded conventional DDS BC4/BC5 UNORM top-mip decoder; BC5 is shown as its red/green channels. BC4/BC5 SNORM is also decoded and normalized to an 8-bit display range. All decoders are linear DDS only, not Xenos layout conversion.
- `Tests/` — custom console regression runner; execute it directly with `dotnet run`, not `dotnet test` alone.
- `DemoAssets/PortingStudioDemoGame/` — supplied small OBJ/MTL/PPM test project.
- `REQUIREMENTS-COVERAGE.md` — comparison against the original development assignment/SRS.
- `A-G-IMPLEMENTATION-ROADMAP.md` — cross-workstream implementation gates and status for Parts A through G.
- `RESEARCH-XBOX360-TEXTURE-LAYOUT.md` — Xenos tiling/endian/mip research and evidence requirements before native texture conversion.
- `MODIFIED-FILES.md` — exact new/modified file inventory.

## New mesh repair workflow

1. Open the Xbox 360 Compatibility Engine workspace from the main application.
2. Select an OBJ model.
3. Choose **Repair / optimize mesh**.
4. Choose a new output `.obj` path. Existing files and the source OBJ are never overwritten.
5. Select repair operations and a quality preset.
6. Run the operation and review the before/after counts and warnings.
7. Open the result in the model viewer and visually inspect it before downstream use.

The OBJ importer, repair, topology and quality analyzers normalize homogeneous `v x y z w` positions, including records with trailing RGB vertex colors; plain xyz+RGB(A) extension records retain their xyz values. The OBJ importer also generates per-render-vertex tangent directions and handedness from triangle positions and UV gradients, orthogonalizes them against the final normals, and supplies a stable fallback for degenerate UV mappings. Tangents are serialized into the PSMB v2 intermediate as per-vertex direction plus handedness; the reader remains backward-compatible with PSMB v1 files, which contain no tangent payload.

Operations include duplicate-position welding (default tolerance is the model bounding-box diagonal multiplied by 1e-6; an explicit tolerance is interpreted in model units and zero disables welding), removal of unused vertices, removal of degenerate triangles, local winding propagation across manifold two-face edges, and projected ear-clipping triangulation for simple concave polygons. Invalid or self-intersecting polygons are not emitted as geometry and are retained as explanatory comments for manual review. The output retains UV/normal declarations, face-corner attributes, and object/group/material directives. The importer and repair parser cap individual polygons at 256 corners to bound triangulation work. Both reject files above 512 MiB and cap input at four million lines; the importer skips lines above 8 MiB with a warning, while repair rejects them. Repair also caps declaration counts. The dependency-preparation service applies the same 512 MiB/four-million-line/8 MiB-line limits, caps vertex/UV/normal/face declarations at two million each and polygons at 256 corners, limits material libraries to 256 and warnings to 10,000, and checks MTL/texture dependency sizes before reading or staging them. The importer, repair service and preparation pipeline each cap generated geometry at ten million triangles. Preparation uses the same projected ear-clipping triangulator as the OBJ importer, so concave faces are not incorrectly split with a triangle fan.

### Simplification warning

Quality presets below 100% use deterministic spatial vertex clustering. The **Preserve open boundaries and sharp edges** option is enabled by default in the repair window; it protects vertices on open boundaries, non-manifold edges and edges whose adjacent face normals differ by more than 45 degrees. This is not a quadric-error-metric (QEM) decimator and does not guarantee silhouette or smooth-surface fidelity. UV seams remain represented by face-corner UV indices, but inspect all simplified output, especially thin features and material/normal transitions.

### Winding warning

Winding propagation enforces local consistency across manifold triangle adjacency. It cannot infer intended outward orientation for open/disconnected/non-manifold surfaces and does not stitch topologically split vertices that merely share coordinates unless those vertices were welded first.

## Material conversion

Select an MTL file and export an engine-neutral JSON manifest. Common ambient/diffuse/specular/emissive colors, opacity, halo-dissolve factors, shininess, illumination model, texture references and unknown properties are recorded. The parser also recognizes Porting Studio material extensions for alpha mode/cutoff and double-sided state. Duplicate material names are reported and the later definition replaces the earlier one. The OBJ material loader and MTL manifest converter validate supported texture-map option arguments, reject unknown switches and unterminated quoted paths, and keep `d -halo` separate from constant opacity. Texture paths are resolved relative to the MTL file but must remain inside the scanned project root; traversal and reparse-point references are rejected. MTL input size, line count, line length and material count are bounded. Missing dependencies are warnings. No Xbox 360 shader bytecode, proprietary material format or GPU state object is generated.

## Texture conversion

PPM P3/P6, supported single-surface DXGI RGBA8/BGRA8 and BC1/BC2/BC3/BC4/BC5 DDS top mips, PNG, BMP, JPEG and TIFF sources can be converted to PNG, BMP, JPEG or TIFF using WPF decoders/encoders. DDS conversion decodes only the top mip and rejects arrays, cube maps, volume textures, BC6H and BC7. The written file is decoded again and its dimensions checked. RGBA base and full mip-chain estimates are reported. These are uncompressed estimates; they are not console-specific encoded sizes. The selected-texture preview and batch converter support conventional linear DXGI RGBA8/BGRA8 and BC1/BC2/BC3/BC4/BC5 UNORM/SNORM single-2D DDS surfaces. The Xenos 2D tiling/endian primitives are now integrated into prepared-package DDS and TGA workflows for supported BC1/BC2/BC3/BC5 DDS mip chains and explicitly configured TGA RGBA8 surfaces. The batch stages produce SHA-256-bound resource-layout descriptors and verified intermediate resource-data packages. They still do not parse PS4 texture payloads, infer packed mip tails, handle 3D/cube/array surfaces in the prepared-package pipeline, convert arbitrary source texture formats to target formats, or produce native XPR/XG resources. This is not a complete Xbox 360 texture conversion pipeline.

## Integrated prepared asset package workflow

In the Xbox 360 Compatibility Engine workspace, select one or more OBJ models in the package list (Ctrl/Shift for multi-selection) and choose **Build dependency-closed package**. The workflow runs the existing OBJ preparation service for every selected model, triangulates each model, resolves its referenced MTL libraries and texture maps, preserves source-relative folder structure, merges outputs into a new or empty destination, deduplicates byte-identical shared dependencies, and writes a SHA-256 manifest. It preflights destinations and rolls back files committed by the current run if a commit fails. The original source tree is never modified. Select and package additional models by running the operation into a separate package folder; multi-model selection is supported by the service API and regression runner.

The compatibility workspace can also create `portingstudio-package-manifest.json` inside an existing prepared output folder. The manifest records relative file paths, sizes, SHA-256 hashes, profile and explicit limitations. The result is a dependency-prepared asset folder and inventory/checksum manifest only. It is not an Xbox 360 package, XEX or executable build.

The main-window **Build Prepared Package** workflow also writes `Xbox360-Preparation/IntermediateMeshes/mesh-conversion-report.json`, independently verifies each PSMB hash and geometry count, and generates `Xbox360-Preparation/MeshQuality/mesh-quality-report.json`, `Xbox360-Preparation/AssetBudget/asset-budget-report.json`, and `Xbox360-Preparation/Materials/shader-translation-plan.json`. These reports distinguish static intermediate validation from native target compatibility. It also writes `Xbox360-Preparation/Dependencies/dependency-graph.json`. It inventories package files and records semantic edges from each OBJ `mtllib` declaration to its MTL file, then from each MTL texture-map property to its resolved texture. References that are missing, malformed, absolute or outside the prepared package are recorded as unresolved instead of being silently accepted. The graph is included in the final SHA-256 package manifest. MTL inspection has a read-only API so dependency analysis does not need to create throwaway material manifests. This validates reference closure only; it does not prove that the target engine can load the assets.

## Source asset triage and readiness

The source-analysis workflow can inventory recognized file signatures, calculate streaming SHA-256 hashes to find byte-identical duplicates, and build a conservative readiness report. The readiness report separates files that have verified signatures but still need structural inspection, extension-only candidates, malformed/truncated files and unknown formats. Duplicate groups are listed separately from per-file states. The duplicate audit is read-only, bounded and cancellation-aware; it never deletes or rewrites source assets. Neither report decrypts packages, decodes proprietary resources, approves conversion or creates native Xbox 360 assets.

The main window **Audit Source Assets** action runs the bounded duplicate audit after **Analyze Files**, then presents the readiness counts, byte-identical groups, warnings and explicit limitations. It runs asynchronously and never changes source files.

### Prepared-package semantic validation

The prepared-package workflow now validates OBJ `mtllib`, `usemtl`, MTL texture-map references, package-root containment, missing dependencies and reparse points before creating the SHA-256 manifest. Invalid packages retain a semantic report and warning log but are not finalized with a manifest. A separate **Validate Prepared Package** action can inspect an existing package and export a JSON report outside the package so the manifest remains valid. This is semantic dependency checking, not game-format conversion or Xbox 360 compatibility certification.

### Xbox 360-oriented shader source package

The **Generate Xbox 360 Shader Source** action pairs an MTL library with its matching PSMB v2 mesh export, generates Shader Model 3 HLSL source and per-material sampler/constant bindings, verifies material-to-submesh matches and bundles referenced source textures unchanged. The GLB material bridge carries alpha mode/cutoff, unlit state, double-sided metadata, emissive strength, normal scale and ambient-occlusion strength into the MTL/shader-preparation path where supported. PBR remains a legacy-shader approximation; double-sided back-face normal handling, sampler differences, texture transforms beyond representable scale/offset and renderer blend/cull integration still require review. The package includes source SHA-256 records and a pipeline manifest. It does not compile XDK shader bytecode, perform Xenos texture tiling/endian conversion, create XPR/XG resources, or produce a game executable. See [the shader-generation boundary and format notes](docs/XBOX360_SHADER_GENERATION.md).

### Xenos-oriented tiled DDS mip packages

The **Export Xenos DDS Mips** action accepts supported single-surface BC-compressed DDS textures and writes each mip as a separately allocated, Xenos 2D-tiled intermediate payload with explicit pitch, endian mode, dimensions and SHA-256 metadata. The package verifier checks layout metadata, file lengths, hashes and round-trip untile integrity. It does not infer packed mip tails, create XPR/XG resource headers, establish GPU fetch constants, or produce console-ready native resources. See [the Xenos tiled-mip package boundary](docs/XENOS_DDS_BASELEVEL_TILING.md).

The unified prepared-package DDS batch now also assembles each supported BC1/BC2/BC3/BC5 mip chain into a contiguous Xenos-oriented resource-data file and emits a schema-v1 layout sidecar bound to the combined package SHA-256. Its schema-v2 batch report records size/hash identities for unsupported DDS sources too, and the independent verifier rechecks the assembled resource, every mip, source provenance and exact package inventory. These are explicit intermediate packages, not native XPR/XG resources or game-specific format certification.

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

The runner reports each assertion and a final `RESULT: ... passed, ... failed` line. The Windows GitHub Actions workflow builds the WPF application with the .NET 10 SDK and runs the regression harness against synthetic fixtures and `DemoAssets/PortingStudioDemoGame`. Latest verified Windows CI checkpoint: WPF Release build succeeded with **0 warnings and 0 errors**, and **421 regression checks passed, 0 failed** at code commit `68c1c9ca` on `part-a-development` ([run 48897310178](https://github.com/00abdohesham00/application/actions/runs/48897310178)). This includes the bounded reparse-safe package-manifest traversal and all mesh-quality, budget, raster-header and material-planning tests in that commit. This includes semantic dependency-graph closure tests; it does not replace a local run against your own game assets. This is CI verification on a Windows runner; it does not replace a local run against your own game assets.

## Platform and security limitations

- Configurable Xbox 360-oriented limits are conservative project-planning heuristics, not undocumented official hardware limits.
- Structural validation does not prove Xbox 360 compatibility.
- No PS4 executable decompilation, DRM/encryption bypass, shader compiler, console SDK packaging, XEX generation, or target hardware/runtime verification is provided.
- OBJ polygons are projected and ear-clipped for simple concave faces. Self-intersecting, duplicate-corner, degenerate, or otherwise invalid polygons are skipped with warnings rather than guessed into potentially incorrect triangles.
- Mesh repair writes a separate OBJ. Its MTL/texture references remain relative to the original layout; use the existing OBJ preparation pipeline to copy dependencies into a prepared package and verify the resulting relative paths. The repair window explicitly warns about this limitation.
- Use only unencrypted assets you are authorized to inspect and legitimate development tools.

The PSMB exporter partitions submeshes to satisfy both the unsigned 16-bit vertex limit and the reader's 30-million-index per-submesh limit. It refuses to leave a temporary PSMB output larger than the reader's 512 MiB file-size limit. PSMB v2 adds a four-float tangent frame (direction plus handedness) to each vertex; the Xbox 360-oriented mesh memory estimator now uses the matching 48-byte vertex stride plus 16-bit triangle indices. This remains an intermediate-format estimate, not a native GPU allocation prediction.


### Texture conversion

The batch converter accepts PPM, supported linear DXGI RGBA8/BGRA8 and BC1/BC2/BC3/BC4/BC5 DDS top mips, PNG, BMP, JPEG and TIFF source images and can emit PNG, BMP, JPEG or TIFF. The main window exposes a multi-file **Convert Textures to PNG** workflow; choose a destination folder outside the source project. Windows .NET 10 CI verified the WPF build and 160 regression checks. Inputs are size-bounded and raster dimensions are checked before full decoding. Successful outputs are decoded again for basic read-back validation. This does not generate Xbox 360-native texture containers, swizzled layouts, mipmaps or platform-specific compression.


## Main-window prepared package workflow

Use **Build Prepared Package** in the main toolbar, select one or more OBJ models, then choose a new or empty output folder outside the source project. The workflow can optionally apply conservative mesh repair to staged OBJ copies (duplicate welding, unused-vertex removal, degenerate-triangle removal and local winding correction), while leaving original game files unchanged. It reports per-model progress, copies referenced MTL/texture dependencies, deduplicates identical shared dependencies, batch-converts every prepared OBJ into read-back-validated PSMB v2 intermediates, writes a package-relative mesh-repair audit when repair is enabled, writes `portingstudio-package-manifest.json`, and verifies every listed file's size and SHA-256 hash. The verifier also detects missing, changed, unlisted files and inconsistent extension metadata. Output revalidation now recognizes PSMB files, checks their structure and tangent frames, and reports valid/invalid intermediate mesh counts. PSMB remains engine-neutral; this workflow does not generate native Xbox 360 resources, shader bytecode or an executable.

### Additional signed DDS identifiers

The DDS inspector recognizes legacy `BC4S` and `BC5S` FourCC identifiers as signed-normalized BC4/BC5. They use the same bounded single-surface top-mip decoder and PNG export path as DXGI BC4_SNORM/BC5_SNORM. This remains conventional linear DDS decoding, not Xbox 360 Xenos resource conversion.

### PARAM.SFO metadata analysis

When a standalone `PARAM.SFO` file is already available, the game-folder analyzer reads its metadata without modifying it. It reports string, 32-bit integer and binary entries, highlights common title/build identity fields, and applies strict file/table/value bounds. Retail PKG/PFS decryption or extraction is not performed.

### Plaintext PKG metadata extraction

The **Extract PKG Metadata** header action copies only a fixed allowlist of known plaintext entries (for example `param.sfo`, PlayGo metadata, icons and change-info files) into a new or empty output folder. It records SHA-256 hashes and skipped-entry reasons in a portable JSON report. Encrypted entries are skipped; no key derivation, decryption, PFS mounting, PFSC parsing or game-content extraction is performed. See [the extraction boundary and format notes](docs/PS4-PKG-PLAINTEXT-METADATA-EXTRACTION.md).

### BC6H and BC7 support boundary

DDS inspection recognizes BC6H and BC7 metadata and estimates their block payload sizes. The current CPU decoder supports BC1/2/3 and BC4/5 paths only; BC6H/BC7 decode and Xbox 360 Xenos resource conversion remain unimplemented.

### Texture storage estimates

The format-aware storage estimator reports per-mip linear payload sizes for RGB8, RGBA8 and BC1/BC2/BC3/BC4/BC5, including block rounding for small and non-multiple-of-four dimensions. It rejects impossible mip counts. These figures are format payload estimates only, not Xenos tiled/pitched allocations or native Xbox 360 resource sizes.


### Main-window texture storage estimator

Select a scanned single-surface 2D DDS or PPM file and choose **Estimate Texture Storage**. The view lists every mip's linear payload and the total. DDS BC1–BC5 formats use 4×4 block rounding; PPM uses RGB8 (three bytes per pixel). Arrays, cube maps, 3D textures and unsupported DDS formats are rejected rather than silently undercounted. The result explicitly excludes Xbox 360 Xenos tiling, pitch/alignment, endian conversion, packed mip tails and native headers; it is not a console allocation size.


### Source asset signature inventory

`SourceAssetClassifier` performs a bounded, read-only prefix inspection of individual extracted files and can build a batch inventory from an existing file list. Recognized signatures include PS4 PKG and PARAM.SFO prefixes, DDS, PNG, JPEG, RIFF/WAVE, Ogg, ZIP, binary glTF 2.0 and PSMB intermediate mesh containers. A verified signature is reported separately from an extension-only candidate; signature/extension disagreements are surfaced instead of silently trusting the filename. DAT/HDR and title-specific TT Games extensions remain unverified candidates until a format-specific inspector validates them. The batch API caps input at 100,000 files and 4 TiB aggregate declared size, checks cancellation between files, and reads only a 32-byte prefix per file. The existing TT Games game-analysis workflow now includes this inventory in its summary, including verified signatures, extension mismatches, extension-only candidates, malformed signatures and unknown formats. This is inventory triage, not extraction, decryption, archive decompression or proprietary payload decoding.


### Cancellable material shader package generation

The main-window **Generate Xbox 360 Shaders** workflow includes **Cancel Shader** during package generation. Cancellation propagates through parsing, mesh validation, shader generation, source hashing, texture copying and staged publication. The operation removes staged output and does not publish a partial package. Timestamped output names prevent accidental collisions, and existing output is never overwritten. The package remains HLSL source plus binding metadata and unchanged source textures, not XDK-compiled shader bytecode or a native Xbox 360 resource.

The unified prepared-package asset pipeline also emits a material-shader batch report under `Xbox360-Preparation/MaterialShaders`. The readiness auditor reconciles OBJ/MTL/PSMB references, checks each generated package and its exact output inventory, and re-hashes the current MTL and PSMB files against the package's recorded source identities. Source replacement or unexpected package directories cause the batch audit to fail. These outputs remain HLSL source and intermediate metadata, not XDK-compiled shader bytecode.

The source-asset audit and plaintext PKG metadata extraction workflows also expose cancellation controls. Cancellation is propagated to the underlying bounded services; source files remain read-only and staged PKG output is cleaned before the UI reports cancellation.


### Source audit and PKG extraction cancellation verification

The Windows CI pipeline includes a focused cancellation regression harness for the source-asset audit and plaintext PKG metadata extractor. It exercises cancellation between streamed source files and during a large synthetic allowlisted PKG metadata copy, then checks that no partial metadata files are published and the temporary staging directory is removed. The fixture uses synthetic package metadata only; it does not access encrypted PFS content or decrypt game assets.


### Xbox 360-oriented vertex-stream intermediate

The **Xbox 360 Vertex Stream Intermediate** writer accepts validated PSMB v1/v2 files and emits separate per-submesh vertex and UInt16 index payloads plus a SHA-256 manifest. PSMB v2 tangent frames are packed as normalized SHORT4N values; PSMB v1 remains tangent-free. The read-back verifier checks payload hashes and lengths, declared attribute offsets/strides, finite positions and UVs, normalized normal/tangent data, index bounds, safe relative paths and unexpected files. The regression harness also cancels during staged vertex serialization and confirms that no partial output directory is published.

The main-window **Export Vertex Streams** action selects a PSMB file and creates a uniquely named package folder under the chosen parent directory; **Cancel Vertex Streams** discards staged output. The current application-defined layout uses FLOAT3 positions, SHORT4N normals, optional SHORT4N tangents and FLOAT16_2 UVs. These are descriptive intermediate format labels only. The package does **not** contain an XDK-native vertex declaration, GPU fetch constants, native XG/XPR headers or proof of Xbox 360 hardware acceptance. See [the vertex-stream intermediate specification](docs/XBOX360_VERTEX_STREAM_INTERMEDIATE.md).


### Prepared-package workflow with optional vertex-stream output

The compatibility engine's **Build dependency-closed package** workflow now offers an optional **Include verified Xbox 360-oriented vertex-stream intermediates** setting. When enabled, the workflow prepares selected OBJ models and dependencies, converts prepared meshes to read-back-validated PSMB files, writes a verified vertex-stream package beside each PSMB, and creates the outer package manifest only after every generated file is present. The final package directory is published from a unique sibling staging folder only after all stages complete. **Cancel package** cancels the active stage and removes the staged package, leaving no final output folder.

The checkbox is off by default. The optional vertex streams remain application-defined intermediates, not native Xenos/XG/XPR resources or a playable game asset.


### Unified prepared-package geometry, material, and texture pipeline

Use **Build Geometry Pipeline** in the main toolbar and select a prepared package containing OBJ models, their dependency-closed MTL/texture files, and any DDS textures to prepare. The operation validates semantic dependencies, converts every OBJ to read-back-validated PSMB, matches each OBJ's referenced MTL libraries against its generated PSMB submeshes, creates a verified Shader Model 3.0 HLSL source/binding package for each matching model/library pair, and converts supported single-surface 2D BC1/BC2/BC3/BC5 DDS mip chains into Xenos-tiled intermediate mip packages. It then converts PSMB files into verified vertex/index stream packages and runs the aggregate readiness audit.

DDS batch discovery is bounded to 256 source files and 4 GiB aggregate source bytes. Supported outputs are staged outside the source package during conversion and published only after package verification. The batch report records source hashes, mip counts, output formats and payload sizes; a separate verifier reconciles source identities, every mip package, report totals and the exact output directory set. Unsupported DDS formats (including premultiplied-alpha DXT2/DXT4 variants) are listed as skipped rather than reported as converted.

When TGA files are present, the pipeline asks the user to select an explicit Xenos endian mode. The TGA batch is bounded to 256 files, 512 MiB per source and 4 GiB aggregate source bytes; it pads row pitch to the next 32-pixel boundary, converts supported images to RGBA8 Xenos-tiled intermediate surfaces, and replays each conversion against the original source before publication. Its schema-v2 report records source hashes even for unsupported/skipped images. The verifier reconciles the complete discovered TGA inventory, source identities, skipped-source provenance, each package manifest, replayed output bytes and exact output directory set. Unsupported TGA layouts are skipped only when the verifier independently confirms that the source is genuinely unsupported; malformed files and falsely skipped supported images fail verification.

Generated HLSL is source only, not XDK-compiled GPU microcode. Xenos-tiled DDS and TGA payloads are intermediate data, not native XPR/XG resources. This workflow does not produce XEX files, prove game/runtime compatibility, or create a playable port.

The aggregate prepared-package readiness audit additionally runs the pinned-Xenia guest storage planner for supported non-packed 2D/cube and 3D layouts. It reports region-size and pitch mismatches as separate informational findings, without treating emulator-reference estimates as hardware certification.
