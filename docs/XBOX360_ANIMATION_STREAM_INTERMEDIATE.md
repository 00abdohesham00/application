# Xbox 360 skeletal animation stream intermediate

## Purpose

The prepared-package skeletal workflow can now export validated neutral animation samples to a binary layout. This is an application-defined interchange artifact for downstream tooling; it is not a native Xbox 360 animation resource, executable, animation controller, or game-specific format.

## Files

When the source `*.psskel.json` contains an animation clip, skeletal integration creates:

- `AnimationStreams/animation.bin` — binary track and keyframe payload.
- `AnimationStreams/portingstudio-xbox360-animation.json` — schema-v1 manifest with source identity, clip metadata, track offsets/counts, payload length and SHA-256.

Static skeletal sources without an animation clip do not receive an empty animation package.

## Binary layout (little-endian)

| Offset / record | Size | Meaning |
|---|---:|---|
| Header magic | 8 bytes | ASCII `PS4ANM01` |
| Header version | 4 bytes | Integer 1 |
| Track count | 4 bytes | Number of joint tracks |
| Track header | 8 bytes | Joint index (Int32), keyframe count (Int32) |
| Keyframe | 44 bytes | 11 FLOAT32 values |

Each keyframe stores, in order:

1. Time in seconds.
2. Translation X, Y, Z.
3. Quaternion rotation X, Y, Z, W.
4. Scale X, Y, Z.

Tracks are sorted by joint index. The manifest records each track's absolute payload offset, byte length, joint index and keyframe count. Keyframes retain the source clip's local-space values and sample times; no resampling or interpolation is performed.

## Verification

The package verifier checks the versioned header, track directory, offsets and lengths, aggregate counts, SHA-256, finite transform values, strictly increasing in-range keyframe times, normalized quaternions, nonzero scale components, bounded files, duplicate JSON properties and absence of unexpected package entries. When an original source path is supplied, it also checks the source filename and SHA-256. The aggregate readiness auditor supplies the sibling `skeleton.psskel.json` as that source path, so a valid animation payload generated from an older/different skeleton is rejected rather than being marked internally consistent.

## Explicit limitations

- No proprietary PS4 animation or encrypted PKG decoding.
- No coordinate-system conversion, retargeting, root-motion extraction or skeleton remapping.
- No key reduction, interpolation policy, compression, runtime controller or animation event track.
- No XDK/XG/XPR resource, GPU skinning shader, engine binding or title-specific compatibility claim.

A successful verification establishes the integrity and internal consistency of this intermediate only.
