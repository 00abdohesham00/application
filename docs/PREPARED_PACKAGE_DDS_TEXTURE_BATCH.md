# Prepared-package DDS texture batch

The prepared-package DDS batch converts supported single-surface 2D BC1, BC2, BC3 and BC5 DDS sources into verified Xenos-oriented intermediate mip packages. Each supported source produces both its independently tiled mip payloads and a contiguous resource-data package with an explicit schema-v1 resource-layout sidecar. This is not native XPR/XG serialization.

## Conversion outputs

Each package directory contains:

- The original per-mip mip-XX.bin tiled payloads and xenos-tiled-mip-manifest.json.
- A contiguous texture.xenos2d resource-data file assembled in mip order.
- A texture.xenos2d.layout.json descriptor with dimensions, format, endian mode, base/mip byte regions, per-mip offsets/pitches and the SHA-256 identity of the combined resource file.

The assembler re-verifies each source mip while copying it, hashes the combined output, writes the descriptor atomically, and runs the resource-package verifier before returning success. The mip-package verifier accepts the assembled pair only when both files are present and their layout agrees with the original mip manifest.

## Batch report and independent verification

The current batch report contract is schema v2. Supported items retain source identity and mip metadata. Unsupported/skipped DDS entries now record source byte length and SHA-256 in addition to the reason. The verifier streams and rechecks those source identities, so replacing a file that was skipped as unsupported invalidates the report.

PreparedPackageDdsTextureBatchVerifier requires every generated batch package to contain the combined resource and layout descriptor. It rechecks the original source hash, every tiled mip payload, exact package inventory, assembled resource SHA-256 and layout-to-mip metadata reconciliation. The aggregate readiness auditor independently discovers and verifies each .xenos2d.layout.json sidecar and performs its separate conservative tiled-address assessment.

## Safety and limitations

- Maximum 256 discovered DDS sources and 4 GiB aggregate source bytes.
- Supported 2D BC1/BC2/BC3/BC5 formats only; unsupported variants are reported as skipped.
- Existing output directories are never overwritten.
- Conversion is staged outside the source package and published only after every generated package verifies.
- Reparse points, malformed paths, duplicate report entries and unexpected package files are rejected.
- These are application-defined Xenos-tiled intermediate payloads. The workflow does not infer native packed mip-tail placement, native XPR/XG headers, GPU fetch constants, title-specific texture format selection or runtime bindings.
