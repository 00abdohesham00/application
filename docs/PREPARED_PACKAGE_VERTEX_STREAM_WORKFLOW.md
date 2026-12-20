# Prepared package workflow with optional vertex streams

## Workflow

The Xbox 360 Compatibility Engine's dependency-closed package action now offers an optional **Include verified Xbox 360-oriented vertex-stream intermediates** checkbox.

1. Selected OBJ files and their referenced dependencies are prepared into a unique sibling staging directory.
2. Prepared OBJ files are converted into validated PSMB v2 engine-neutral mesh intermediates.
3. When the checkbox is selected, every generated PSMB is converted into a sibling `.vertex-streams` package using the Xbox 360 Vertex Stream Intermediate writer and read-back verifier.
4. The outer prepared-package manifest is generated after all outputs exist, so it inventories and hashes the PSMB files, vertex/index payloads, nested manifests and other package dependencies.
5. The complete staging directory is moved to its final unique package path only after all stages succeed.

The checkbox is off by default. Without it, the existing prepared OBJ + PSMB workflow remains unchanged.

## Cancellation and publication

The **Cancel package** control passes one cancellation token through OBJ preparation, PSMB conversion, optional vertex-stream conversion and outer manifest generation. Each sub-operation cleans its own temporary stage. The compatibility engine owns a unique sibling staging root and deletes it on cancellation or failure. The final output directory is not created until the full package is complete and the outer directory move succeeds.

## Verification boundary

The outer manifest verifies file inventory and SHA-256 identity. Nested vertex-stream manifests independently verify vertex/index layout, payload integrity, finite values and index bounds.

This still does not produce native XG/XPR resources, XDK-validated vertex declarations, Xenos fetch constants, a native XEX or a playable Xbox 360 game. The package is a dependency-prepared collection of intermediate assets only.


## Manifest strictness update — 18 December 2026

The vertex-stream read-back verifier now parses the bounded manifest before deserialization and rejects non-object roots, duplicate or case-variant JSON properties, unknown fields at the package/submesh/attribute/payload levels, comments, and JSON nesting beyond 32 levels. The manifest is read through a bounded file handle and checked for growth during the read. These checks prevent ambiguous metadata from being silently accepted while preserving the schema-v1 writer format.

Regression coverage includes case-variant duplicate root properties and unknown nested submesh properties. The package remains an application-defined intermediate; stricter manifest validation does not imply native Xbox 360 format compatibility.


The vertex-stream verifier also audits directory entries, not just files: the only permitted package subdirectory is `submeshes`. Unexpected empty folders and nested directories are rejected, reparse points are never followed, and the inventory walk is bounded to 200,000 entries. Development-branch CI now builds and runs the focused vertex-stream test project on each push.


## Tangent-frame packing

When PSMB v2 supplies tangent vectors, the writer normalizes the normal and applies Gram-Schmidt orthogonalization to each tangent against that normal before quantizing to signed normalized 16-bit components. Tangent handedness must be approximately -1 or +1; degenerate tangents that become zero after orthogonalization are rejected. The focused tests include a deliberately non-perpendicular source tangent, a degenerate tangent, and invalid handedness. This improves consistency of the intermediate tangent frame but does not define a title-specific tangent basis or certify an Xbox 360 vertex declaration.


The PSMB reader retains its existing strict input checks: tangent frames must already be normalized and orthogonal within its documented numeric tolerance. The writer's Gram-Schmidt pass then removes the remaining small residual before 16-bit packing; it is not a substitute for accepting invalid source tangent frames.


## Automatic batch conversion from prepared packages

The prepared-package build now automatically runs `PreparedPackageVertexStreamBatchService` after the PSMB batch conversion and independent PSMB report verification. All discovered PSMB models are converted into separate vertex/index packages under `Xbox360-Preparation/VertexStreams`, retaining nested relative directories. Each model package is verified before publication; the batch writes `vertex-stream-batch-report.json` and publishes the complete directory atomically. The prepared package's final hash manifest is generated after this stage.

The service enforces a 256-model limit, refuses an existing output folder, rejects reparse points, observes cancellation, and cleans its staging directory on failure. This remains an application-defined intermediate format; it is not a native Xbox 360 XG/XPR package or compiled GPU fetch declaration.
