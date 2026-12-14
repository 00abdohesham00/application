# Explicit coordinate-system conversion

## Purpose

This service provides an explicit, testable conversion between orthogonal coordinate conventions. A convention declares where its local X/Y/Z axes point in a canonical basis, its handedness, and its meters-per-unit scale. The application does not infer these values from a game name, extension, or engine label.

## Coordinate-system definition

Each `CoordinateSystemDefinition` supplies:
- A non-empty descriptive name.
- Signed canonical directions for local X, Y and Z.
- A meters-per-unit value.
- A declared handedness.

The definition is rejected if the axes are invalid, duplicate/non-perpendicular, the unit scale is non-finite or outside 1e-9–1,000,000 meters per unit, or the declared handedness contradicts the basis determinant.

## Conversion operations

`CoordinateSystemConversionService` supports:
- Position conversion, including unit scaling.
- Direction conversion without unit scaling.
- Normal conversion with normalization and zero-vector rejection.
- Quaternion rotation conversion through basis conjugation.
- Scale conversion through the signed-axis basis change.
- Affine transform conversion through inverse-basis conjugation, including translation-unit conversion.

The conversion matrix follows the row-vector convention used by `System.Numerics.Matrix4x4`. Source and destination descriptors must be established from actual format documentation or authorized samples before use.

## Skeletal workflow integration

The coordinate-aware overload of `SkeletonHierarchyConversionService.Convert`:
1. Validates the input neutral skeletal mesh and optional animation.
2. Converts mesh vertex positions.
3. Converts every joint inverse-bind matrix.
4. Converts each animation keyframe's local translation, rotation and scale.
5. Runs the existing deterministic parent-before-child hierarchy reorder and remaps skin-weight and animation joint indices.
6. Revalidates the resulting neutral mesh and animation.

Skin weights, triangle indices, joint names and hierarchy relationships are preserved apart from the existing deterministic joint-index reorder.

## Boundaries

This does not decode proprietary PS4 skeleton or animation formats, infer the correct convention for a specific title, retarget different skeletons, choose an engine-specific bind-pose convention, compress animation, partition target skinning palettes, or serialize Xbox 360-native resources. A mathematically valid conversion can still be wrong if the caller supplies an incorrect source convention.

## Regression tests

The existing Windows regression harness covers unit scaling, handedness reflection, direction/normal behavior, affine translation conversion, quaternion round-tripping, invalid axis/handedness descriptors, and integration with neutral skeletal mesh and animation conversion.
