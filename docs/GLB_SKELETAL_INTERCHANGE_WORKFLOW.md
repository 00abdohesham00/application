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

The importer validates finite values, bounds, index references, influence totals, unique joint names, and the resulting skeleton hierarchy using the existing skeletal mesh validator.

## Deliberate limitations

This import does not decode proprietary/encrypted PS4 assets. It does not import node transforms, normals, tangents, UVs, materials, morph targets, additional skin-weight sets, animation clips, or retargeting data. It does not create Xbox 360-native vertex declarations, palettes, compressed animation, XPR/XG resources, or game-ready packages. The output is a neutral skeletal interchange structure.

## WPF workflow

The Model Preview toolbar exposes **Import Skinned GLB**. Select a supported `.glb` file and a destination `.psskel.json` path; the app imports and validates the neutral mesh before saving it. The source file is not modified.

## Verification

`SkeletalGlbImport.Tests` creates a synthetic GLB fixture and checks successful position/skin/index import, normalized weights, invalid joint rejection, invalid container rejection, and cancellation. The focused test project is included in the CI workflow.
