# Packed mip-tail storage audit

`Xbox360PackedMipTailStorageAuditor` combines the existing Xenos packed-mip coordinate planner and packed-tail extent calculator into one bounded audit operation.

## Inputs and output

The caller supplies the texture dimension, logical dimensions, format, maximum mip level, and the byte length of the separately declared packed-mip region. The auditor:

1. Builds per-mip packed X/Y/Z block offsets using the Xenia-reference algorithm.
2. Calculates the occupied packed-tail block extent and its conservative tiled-address upper bound.
3. Compares that upper bound with the caller-declared region length.
4. Returns the full coordinate plan, extent report, coverage result, and any screening warnings.

The audit rejects declared regions outside 0–512 MiB and supports cancellation. It reports a no-packed-level case separately from an assessable packed tail.

## Limitations

This is a layout-screening tool, not a payload packer. It does not merge source mip payloads into a shared packed tile, place the base and mip regions in a complete native resource, emit fetch constants, create XPR/XG metadata, or prove that a specific game runtime accepts the result. The upper bound is an emulator-reference estimate, not an official hardware allocation guarantee.
