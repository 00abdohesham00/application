# Prepared-package dependency graph verification

The dependency graph workflow has two distinct operations:

1. **Build Dependency Graph** inventories the selected prepared package and records dependency relationships discovered by the implemented OBJ/MTL, GLB material/image, skeletal sidecar and TT Games crop analyzers. It also writes a material shader translation planning report.
2. **Verify Dependency Graph** reopens the saved graph and checks that the package file inventory has not gained or lost files (excluding the two generated reports), every inventoried node still exists at the same relative path, size and SHA-256 content hash, every resolved edge points to an inventoried node, the saved unresolved-edge total exactly matches the unresolved edge records, and the shader planning report has the expected schema and aggregate counts.

Verification is intentionally a consistency check against the current package, not a second dependency discovery pass. It cannot detect undocumented dependency families that the graph builder does not understand. A successful result does not prove that every game dependency has been discovered, that source assets are semantically valid, or that any asset is natively serialized for Xbox 360.

Hashing is streamed in bounded 1 MiB chunks and observes cancellation between reads. The verifier rejects unsafe relative paths, package escapes, reparse points, duplicate JSON properties, mismatched package-root identity, noncanonical graph/plan report locations, malformed graph or shader-plan schemas, oversized metadata fields/collections, changed package inventory, same-size content tampering and reports exceeding its configured size/collection limits. It does not rewrite source assets or reports.

The focused dependency graph test project covers graph generation, OBJ-to-MTL resolution, quoted MTL texture paths, missing references, traversal rejection, shader-plan creation, output non-overwrite behavior, verification of a valid graph, detection of package-file size and same-size content changes, shader-plan content changes that leave valid JSON, exact unresolved-edge count tampering, duplicate JSON properties, stale resolved targets and package inventory drift.
