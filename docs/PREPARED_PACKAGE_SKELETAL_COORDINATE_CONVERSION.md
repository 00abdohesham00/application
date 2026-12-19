# Prepared-package skeletal coordinate conversion

## Workflow

The WPF **Add Skeletal Asset to Package** action asks whether to apply explicit coordinate conversion before generating skeletal package outputs.

- **No:** preserves the source `.psskel.json` byte-for-byte, matching the previous integration behavior.
- **Yes:** opens the existing coordinate options dialog for a positive uniform scale and optional X/Y/Z reflections.
- **Cancel:** exits before package output is created.

## Converted data

The same basis is applied to:

- Mesh positions.
- Mesh normals and tangent directions; tangent handedness is corrected for reflections.
- Inverse-bind matrices using basis conjugation.
- Local animation translations and rotations.
- Triangle winding when the transform reverses handedness.

Skin weights, joint indices, animation sample times and scale components are retained. Texture coordinates are unchanged.

The prepared package's palette partition, skinned vertex stream and animation stream are all generated from the converted neutral interchange. The original source remains untouched.

## Validation

The focused prepared-package integration test exercises a uniform scale plus X reflection, checks transformed vertex positions and reversed triangle winding, verifies animation translation conversion, confirms the original source bytes are unchanged, and validates the generated animation stream and supplemental package manifest.

## Limitations

This is an explicit neutral coordinate conversion, not a coordinate-system detector. It does not infer PS4, TT Games, LEGO Batman 3, or target-engine conventions. It does not retarget joints, change animation timing, compress animation, or generate native Xbox 360 resources. Select scale and axis reflections only when the source and target conventions are known.
