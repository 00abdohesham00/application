# GLB skinned-mesh import into skeletal interchange

## Purpose

`GlbSkeletalInterchangeImporter` imports a bounded subset of glTF 2.0 binary (`.glb`) skinned mesh data into the engine-neutral `SkeletalMeshData` model already used by Porting Studio. It closes the previous gap between standalone skeletal interchange validation and actual skinned-GLB input.

## Supported input

- One embedded GLB 2.0 binary buffer; external URI buffers are rejected.
- Exactly one node that references both a mesh and a skin.
- One skin with 1–256 joints.
- Triangle-list primitives.
- Per-primitive `POSITION` (`FLOAT VEC3`), `JOINTS_0` (unsigned byte/short `VEC4`), and `WEIGHTS_0` (`FLOAT VEC4` or normalized unsigned byte/short `VEC4`).
- Optional unsigned byte/short/int triangle indices; unindexed primitives use sequential indices.
- Optional `inverseBindMatrices` (`FLOAT MAT4`); identity matrices are used when absent.
- Parent relationships are resolved through intermediary non-joint nodes so joint ancestry is retained.

Sparse accessors are rejected rather than partially interpreted. The importer validates the embedded buffer declaration, finite values, bounds, index references, influence totals, unique joint names, inverse-bind count and the resulting skeleton hierarchy using the existing skeletal mesh validator.

## Deliberate limitations

This import does not decode proprietary/encrypted PS4 assets. It does not import node transforms, normals, tangents, UVs, materials, morph targets, additional skin-weight sets, animation clips, or retargeting data. It does not create Xbox 360-native vertex declarations, palettes, compressed animation, XPR/XG resources, or game-ready packages. The output is a neutral skeletal interchange structure.

## WPF workflow

The Model Preview toolbar exposes **Import Skinned GLB**. Select a supported `.glb` file and a destination `.psskel.json` path; the app imports and validates the neutral mesh before saving it. The source file is not modified.

## Verification

`SkeletalGlbImport.Tests` creates a synthetic GLB fixture and checks successful position/skin/index import, normalized weights, invalid joint rejection, invalid container rejection, and cancellation. The focused test project is included in the CI workflow.


## Palette partition preparation

The Model Preview toolbar also exposes **Partition Skeletal Palettes**. Select a validated .psskel.json input and save a .pspalette.json output. The current workflow uses a conservative maximum of 75 global joints per batch. The output maps each batch's palette-local influence indices back to the original skeleton and reports duplicated boundary vertices.

The palette limit is a configurable planning constraint, not a claim about a universal Xbox 360 hardware limit. The output is not a native console mesh or runtime-ready package.


## Skeletal animation import

The Import Skinned GLB action now also imports one skeletal animation clip when present. It supports LINEAR translation, rotation and scale channels targeting joints in the selected skin. Multiple channel time grids are merged into a common track timeline; vector channels are linearly sampled and quaternion channels use spherical interpolation. Node TRS defaults fill channels that are not animated. The clip is saved in the optional animation field of the existing versioned .psskel.json interchange document.

The importer deliberately rejects STEP and CUBICSPLINE interpolation, multiple clips, reused samplers, morph-weight channels, channels targeting non-skin nodes, and animated joint nodes expressed with matrix transforms. This avoids silently changing animation semantics. The resulting clip is neutral local-space data, not a target-specific Xbox 360 animation package.


The skin importer accepts the paired JOINTS_0/WEIGHTS_0 and optional JOINTS_1/WEIGHTS_1 attributes (up to eight source influences per vertex). The two sets are combined, duplicate joint references are merged, positive weights are normalized together, and the neutral mesh validator checks the resulting influences. Supplying only one attribute from the second set is rejected.


## Combined GLB asset package

The combined GLB package builder detects a node that references both a mesh and a skin. For supported files containing exactly one skinned mesh node, it now adds:

- `skeletal/skeleton.psskel.json`: validated neutral skeleton, mesh, skin weights and optional supported LINEAR animation clip.
- `skeletal/skeleton.pspalette.json`: palette partition planning sidecar with local joint indices and global-joint mappings.

The ordinary `geometry.psmb`, material/image extraction and package SHA-256 manifest remain in the same package. Static GLBs continue through the existing static geometry/material path and do not receive skeletal sidecars. The focused skeletal GLB test now builds a combined package, reloads the packaged animation, and verifies the package manifest.

Limitations: the importer currently accepts one skinned mesh node, embedded GLB buffer data, and the documented supported accessor/animation subset. This does not produce native Xbox 360 skinning declarations, fetch descriptors, animation resources or game runtime data.


The combined GLB package builder now runs prepared-package semantic validation before creating the final SHA-256 manifest. This checks extracted MTL texture references and, for skinned GLBs, the matching skeletal interchange/palette sidecars against the source mesh. It writes `portingstudio-semantic-validation.json` inside the package and then inventories that report in `package-manifest.json`. Package generation fails rather than publishing if semantic validation reports issues. The GLB package focused test verifies the report and manifest together.


## Skinned vertex/index stream preparation

For skinned GLBs, the combined package also generates `skeletal/skinned-vertex-streams`. Each palette batch has a 96-byte little-endian vertex record: FLOAT32 position at byte 0, optional FLOAT32 normal at byte 12, optional FLOAT32 tangent (including handedness) at byte 24, optional FLOAT32 TEXCOORD_0 at byte 40, eight UInt16 palette-local joint indices at byte 48, and eight FLOAT32 weights at byte 64. Missing optional attributes are zero-filled and omitted from the manifest's semantic attribute list. Each batch also has a UInt32 little-endian triangle index buffer. The manifest records each batch's global-joint palette mapping, payload sizes/hashes and source skeleton/palette hashes. The writer reads back and verifies generated binary payloads before package publication. This is an application-defined intermediate layout only; no native Xbox 360 declaration, fetch descriptor, shader, XG/XPR resource or runtime binding is generated.


The skinned stream manifest also records aggregate output vertex/triangle counts and verifies these against the sum of read-back batch payloads. The verifier requires the exact declared attribute strings and source skeleton/palette SHA-256 values.


The combined GLB builder invokes the skinned vertex-stream writer after saving and source-validating the palette sidecar. The resulting binary package is included in the semantic validation scan and final SHA-256 package manifest.


## Shared coordinate conversion

The combined GLB package builder applies the same scale and axis reflections to both PSMB scene geometry and skeletal sidecars. Skeletal conversion includes positions, inverse-bind matrix basis conjugation, animation translations/rotations and winding reversal when handedness changes. Texture-V flipping affects the PSMB/material UV path only and is not applied to skeletal coordinates. The selected transform is recorded in `glb-package-info.json`. This is an explicit user-selected transform, not automatic detection of proprietary game coordinate conventions.


## Skeletal interchange schema v2 — vertex attributes

Schema v2 preserves optional per-vertex `NORMAL` (FLOAT3), `TANGENT` (FLOAT4 including handedness), and `TEXCOORD_0` (FLOAT2) attributes. The GLB importer accepts these semantics when they are FLOAT accessors with counts matching POSITION and requires each optional semantic to be present consistently across all mesh primitives. TEXCOORD_0 accepts FLOAT or normalized unsigned-byte/unsigned-short VEC2 encodings. Other UV sets are not yet imported.

The palette partition duplicates these attributes alongside positions when vertices are shared across palette batches. Coordinate conversion reflects/normalizes normal and tangent directions, flips tangent handedness for handedness-reversing transforms, and leaves UVs unchanged. Skeletal interchange and palette sidecar readers continue to accept schema-v1 files; missing optional attributes deserialize as absent.

The skinned vertex-stream intermediate now uses a 96-byte fixed record: POSITION FLOAT3 at byte 0, optional NORMAL FLOAT3 at 12, optional TANGENT FLOAT4 at 24, optional TEXCOORD_0 FLOAT2 at 40, eight palette-local UInt16 indices at 48, and eight FLOAT32 weights at 64. Missing optional attributes are zero-filled and omitted from the manifest's semantic attribute list. This remains an application-defined intermediate, not a native Xbox 360 fetch declaration or resource.


The focused GLB fixture suite exercises all three supported TEXCOORD_0 component forms: FLOAT, normalized unsigned byte, and normalized unsigned short. Integer UV encodings are decoded into the neutral 0–1 range before mesh validation.


The schema-v2 skinned stream manifest identifies the optional vertex semantics that are present. The fixed 96-byte application-defined intermediate record reserves stable offsets for all supported attributes and skinning data. It is not a native Xbox 360 fetch declaration.


## Skinned primitive material bindings

For the selected skinned mesh, each primitive's optional glTF `material` index is retained together with its primitive index and contiguous vertex/index ranges. The combined GLB package writes `skeletal/material-bindings.json`, linked to `materials/materials.json` by the original GLB SHA-256 and material count. The writer validates material references, ordered primitive ranges, and source-manifest identity, then reads the sidecar back before package publication. A missing material reference remains an explicit null binding (the glTF default material); it is not silently assigned to material zero.

This closes the primitive-to-material association gap for skinned geometry, but does not yet compile a skinned material shader, bind texture samplers at runtime, or create native Xbox 360 resources.

## glTF accessor validation hardening

The skinned importer validates accessor component alignment and embedded bufferView bounds. Explicit vertex byteStride values must be 4-byte aligned, between 4 and 252 bytes, large enough for the accessor element, and aligned to the accessor component width. Mesh index accessors must use unsigned integer components and must not be normalized. Focused regression cases reject malformed strides and normalized index accessors. These checks do not imply support for sparse accessors or external GLB buffers.


The synthetic GLB import regression also includes a valid interleaved POSITION bufferView with a 16-byte byteStride (FLOAT3 plus four bytes of padding). It verifies the decoded positions, complementing the malformed-stride rejection case.


The prepared-package semantic validator independently discovers each skeletal material-binding sidecar, checks its source hash and declared material count against the extracted PBR manifest, and verifies every material reference and primitive range. The semantic report records the number of material-binding sidecars checked.

The prepared-package dependency graph now includes explicit edges from the skeletal interchange to `skeletal/material-bindings.json`, and from that sidecar to `materials/materials.json`. It verifies the sidecar and confirms the extracted material manifest shares the same source hash and material count before marking the dependencies resolved.

Focused tests also cover primitives with no explicit material (preserved as a null/default-material binding) and rejection of out-of-range material indices.

The dependency graph also reads the extracted GLB image inventory in `materials/materials.json`, verifies each image payload's declared byte length and SHA-256, and emits dependency edges for image payloads and individual PBR texture slots (base color, normal, emissive, metallic/roughness and occlusion where present). Missing, altered, unsafe or untracked image payloads are reported as unresolved rather than treated as valid merely because a file exists.

The dependency-graph regression also tampers with the extracted PNG after package creation and verifies that the image payload's SHA-256 mismatch is reported as an unresolved dependency.

The GLB dependency-graph tests also modify the extracted image payload after package creation and confirm that the graph reports the image as unresolved when its bytes no longer match the declared SHA-256, even when the file remains present.

## Shared AssetScene export

The desktop toolbar also exposes **Export GLB AssetScene**. It uses `GlbSkeletalAssetSceneAdapter` to adapt the existing validated skeletal import result into the platform-neutral `assetscene.v1` contract.

The adapter preserves typed vertex streams for positions, normals, tangents and UVs; up to eight skin influences as typed joint-index/weight streams; 32-bit triangle indices; per-primitive material-index bindings; skeleton parent indices and inverse-bind matrices; and imported local translation/rotation/scale animation channels. The adapter validates the source and output scene and binds provenance to the source GLB SHA-256. It re-hashes the source after import to detect a file replacement during the operation.

Two limitations are explicit in the resulting scene provenance:

- The skeletal importer does not expose decomposed local bind-pose TRS. The adapter uses identity local TRS placeholders while preserving inverse-bind matrices, and records this as a loss. These placeholders are **not** recovered bind transforms.
- The skeletal importer supplies material indices but not full material/image data. The adapter creates binding-only placeholder materials and records a warning; use the separate GLB material extraction workflow for PBR properties and images.

The desktop action writes a strict `assetscene.v1.json` through a temporary file, reads it back through `AssetSceneJson`, validates it, and only then publishes the output. Cancellation removes temporary output. This remains a neutral interchange representation and does not create native Xbox 360 resources or decode encrypted PS4 game assets.
