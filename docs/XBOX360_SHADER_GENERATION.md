# Xbox 360 shader generation (roadmap C)

`Xbox360MaterialShaderGenerator` turns parsed MTL materials into Shader Model 3.0 HLSL plus
`material-bindings.json` (samplers, constants, alpha/depth state, review items).

`Xbox360MaterialAssetPipeline` connects the MTL parser, PSMB reader and shader generator.
The integrated workflow requires the mesh and material files from the same asset revision.

## Desktop workflow

The main window includes **Generate Xbox 360 Shaders**. Select the matching MTL library and PSMB mesh, then choose a parent output folder. The app creates a new package directory containing generated HLSL, `material-bindings.json`, `asset-pipeline-manifest.json`, and any safely resolved source textures used by generated samplers. Existing package directories are not overwritten. The manifest records per-submesh material matches, shader filenames, vertex/triangle counts, tangent requirements, warnings and limitations. It also declares `SourceIntegrityAlgorithm: SHA-256` and records the exact input MTL and PSMB filenames, byte lengths and SHA-256 digests, plus `TextureIntegrityAlgorithm: SHA-256` and each bundled texture's package-relative path, source filename, exact byte length and streaming SHA-256 digest. These records let reviewers verify that the package was generated from the intended source revision and that bundled files were not altered. Per-material shader review items (such as unresolved textures and unsupported MTL features) are also surfaced in the desktop warning summary. A package is published from a staging directory only after both manifests are complete; if no PSMB submesh matches an MTL material, generation stops before writing output. OBJ tangent generation also reports skipped UV-degenerate tangent contributions and fallback tangent vertices so normal-map risk is visible. Referenced source textures that resolve safely inside the selected asset root are copied unchanged into the package's `textures/` directory, and sampler bindings are rewritten to those package-relative paths. This makes the package self-contained for subsequent texture processing, but does not convert the images to Xenos-native layout, endian order, mip packing or GPU resources. The pipeline enforces a 512 MiB total source-texture bundle limit.

## Prepared-package material-shader batch verification

The unified prepared-package asset pipeline creates one material/shader package for each OBJ and referenced MTL pair that has at least one matching PSMB submesh. The batch report is written to `Xbox360-Preparation/MaterialShaders/material-shader-batch-report.json`.

The readiness auditor runs a dedicated batch verifier in addition to the individual material-package verifier. It reconciles the reported OBJ, MTL and PSMB paths; checks that each generated package exists exactly once; verifies shader bindings and bundled texture hashes; compares package totals with the batch report; and rejects unexpected package directories. It also hashes the current MTL and PSMB source files and compares them with the source identities captured in each package manifest. Replacing either source after generation therefore invalidates the batch audit.

The batch verifier now goes beyond package hashes: it regenerates material bindings and every HLSL file from the original MTL, compares the generated shader inventory and contents, resolves each referenced source texture, and byte-compares every bundled texture with its original file. This rejects modified shader or texture payloads even if an attacker recalculates the package's internal hashes. Source MTL and PSMB identities are also checked against their recorded filenames, byte lengths and SHA-256 digests. The verifier proves consistency of this generated source/intermediate package only. It does not compile HLSL with the Xbox 360 XDK, establish native resource serialization, or prove game/runtime compatibility.

## Tangent-space normal maps
- PSMB v2 stores a normalized tangent direction and handedness for each vertex.
- The integrated pipeline rejects a normal-mapped submesh when its matching PSMB data is v1 or lacks a complete tangent frame.
- The generated vertex shader expects `TANGENT0`; the pixel shader builds the tangent basis from that frame.
- Matching material names alone cannot prove that the correct texture set or UV convention was used.

## Tests
Run `dotnet run --project ShaderGeneration.Tests`. Set `PORTINGSTUDIO_VKD3D_COMPILER` to also compile generated permutations.

## Limits
- Not compiled with the Xbox 360 XDK and not run on hardware or an emulator. vkd3d checks SM3 only.
- No XEX or native material resource is produced.
- `bump`/`map_Bump` is treated as a height map unless `TreatBumpAsNormalMap` is set.
- One directional light and no gamma conversion. The vertex renderer must provide `WorldInverseTranspose` in `c8-c11`; tangent permutations also require `WorldTangentParams.x` in `c12` to contain the sign of the 3×3 world-transform determinant so mirrored transforms preserve tangent-frame handedness.
- PBR, reflection, decal, displacement and ambient maps are reported, not converted.
- Only MTL input; no PS4 shader binaries are read or translated.

## World-transform contract

Generated vertex shaders use the row-vector inverse-transpose matrix for normals, so non-uniform scale does not skew the normal direction. Tangent vectors use the linear world matrix and their handedness is multiplied by the sign of the world 3×3 determinant. The renderer is responsible for supplying the inverse-transpose matrix and determinant sign in the documented vertex constant registers; singular world transforms must be rejected or handled before drawing. This source-level contract still requires validation with the Xbox 360 XDK compiler and target renderer.

## Cancellation and safe publication

The desktop action now exposes **Cancel Shader** while a package is being generated. Cancellation is passed through MTL inspection, PSMB reading, shader generation, source hashing, texture copying and staged publication. The operation checks cancellation between bounded work units, removes its sibling staging directory on cancellation, and never publishes a partially generated package. The final package directory uses a timestamped name and the existing no-overwrite publication rule remains in force. A pre-cancelled pipeline regression verifies that cancellation is honored before any output directory is created. External vkd3d compilation remains an optional separate check; cancellation does not imply XDK bytecode compilation or hardware validation.
