# Prepared Package Dependency Graph

The dependency graph uses schema `PortingStudio.PreparedPackageDependencyGraph.v2` and is a read-only analysis of a prepared asset directory. Version 2 records the material shader translation plan's SHA-256 fingerprint; older v1 reports must be regenerated before verification. The WPF **Build Dependency Graph** action selects the package folder and runs this analysis with cancellation support. It records file nodes and semantic edges, then writes a graph JSON file and a separate material shader translation plan under:

- `Xbox360-Preparation/Dependencies/dependency-graph.json`
- `Xbox360-Preparation/Dependencies/material-shader-translation-plan.json`

## Current dependency families

- OBJ `mtllib` references to MTL libraries.
- MTL texture-map references (diffuse, ambient, specular, emissive, opacity, bump/normal, displacement, roughness, metallic and related supported slots).
- GLB material extraction manifests to extracted image payloads and material texture slots.
- Skeletal interchange and palette sidecar pairings.
- Skinned vertex-stream packages and their source skeletal/palette evidence.
- TT Games texture-sheet crop manifests to source atlases and extracted crop images.

Each edge reports the source path, relationship, literal reference, resolved target path (when accepted), and resolution status. Unresolved or rejected references are counted and disclosed; the graph does not silently substitute another asset.

## Safety and interpretation

- Package traversal rejects reparse points and applies file-count, aggregate-size, per-format, edge-count and warning-count limits. Every inventoried file receives a SHA-256 digest so verification can detect same-size content changes. The graph also fingerprints the shader-plan report, so valid-JSON edits are detected.
- Relative references are resolved within the selected package root. Path traversal and reparse-point targets are rejected.
- GLB extracted images and TT Games crop payloads are checked against manifest byte counts and SHA-256 evidence.
- OBJ/MTL parsing is bounded and preserves quoted paths containing spaces.
- The material shader translation plan is engine-neutral planning metadata. It is not compiled Xbox 360 shader bytecode.
- A dependency-closed graph means the references understood by the implemented analyzers resolved. It does not prove that every proprietary game dependency has been discovered or that a game runtime can consume the assets.

## Focused regression coverage

`PreparedPackageDependencyGraph.Tests` exercises:

- OBJ-to-MTL resolution.
- MTL-to-texture resolution, including quoted filenames containing spaces.
- Missing texture and missing material-library reporting.
- Rejection of OBJ material-library path traversal.
- Material shader translation-plan publication.
- JSON read-back and graph record consistency.
- Verification of exact package inventory, file sizes and SHA-256 content hashes.
- Detection of added files, same-size tampering and stale resolved dependency targets.
- Integration of dependency-graph integrity into the overall prepared-package readiness audit.

The full regression suite remains separate from these focused checks and is not always run on ordinary feature-branch pushes.
