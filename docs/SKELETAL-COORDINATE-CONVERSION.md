# Skeletal coordinate-system conversion

## Purpose

`CoordinateSystemConversionService` converts an already decoded, engine-neutral `SkeletalMeshData` and optional local-space `SkeletalAnimationClip`. It reuses the same `MeshCoordinateTransform` contract as the PSMB mesh exporter so mesh and skeletal intermediates can use consistent uniform scale and axis-reflection settings.

## Supported transform

- Positive, finite, uniform unit scale that remains representable and numerically invertible in 32-bit matrix operations.
- Explicit X, Y, and Z axis reflections.
- Vertex-position conversion.
- Inverse-bind matrix conversion by basis conjugation.
- Local animation translation conversion.
- Local animation rotation conversion by basis conjugation.
- Triangle winding reversal when the basis determinant is negative.
- Skin weights and joint indices are preserved.
- Cancellation checks during position, index, weight and keyframe processing.

The service rejects texture-V flipping because it is unrelated to skeletal coordinates. It does not infer a source coordinate convention or apply non-uniform scale, arbitrary axis permutations, or translation offsets.

## Matrix convention

The service uses the row-vector convention used by `System.Numerics`. If `B` is the source-to-target basis matrix and `M` is an inverse-bind or local-rotation matrix, the converted matrix is:

`M_target = inverse(B) * M_source * B`

Positions and local animation translations are transformed by `B`. Uniform scale cancels from the rotational part of the conjugation; axis reflections change the basis while preserving a valid rotation representation.

## Desktop workflow

The **Convert Skeletal Coordinates** action is available beside the existing skeletal interchange validation and hierarchy-normalization actions. Select a neutral interchange JSON file, enter a positive uniform scale, choose any axis reflections explicitly, and save to a new interchange file. The source file is never overwritten by the workflow.

The UI does not guess whether the source is Y-up, Z-up, left-handed, right-handed, meters, or centimeters. Choose the settings only when the source and destination conventions are known from reliable format evidence.

## Validation and limits

Input and output skeletal meshes are checked by `SkeletalMeshDataValidator`. Optional animation is checked by `SkeletalAnimationDataValidator` before and after conversion. The service returns warnings stating that proprietary source decoding, target-game skeleton mapping, animation retargeting/compression and Xbox 360-native skinning layout remain out of scope.

This is neutral interchange conversion only. It does not prove that the selected axis convention matches a particular PS4 source asset or Xbox 360 target title. The caller must choose transform settings based on verified source/target conventions.
