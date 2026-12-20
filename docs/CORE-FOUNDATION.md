# Platform-neutral scene foundation

## Purpose

`PortingStudio.Core` is the first platform-neutral shared asset contract for the PS4-to-Xbox 360 Porting Studio. It is deliberately independent of WPF and Windows so importers, validators, command-line tools and the desktop application can share one representation.

## Included in schema v1

- Stable IDs for meshes, materials, textures, skeletons, bones and animations.
- Explicit mesh vertex/index buffer offsets, lengths, counts and stride.
- Material-to-texture and mesh-to-material/skeleton references.
- Skeleton parent indices and animation tracks keyed by bone ID.
- Per-asset provenance: source path, decoder, evidence and confidence.
- A strict JSON reader that rejects duplicate object properties and unknown fields.
- A deterministic indented JSON writer and structural validation report.

## Validation guarantees

The validator checks schema version, required source identity, duplicate IDs, material/texture/skeleton references, positive texture dimensions, SHA-256 syntax, mesh buffer ranges, bone parent bounds and cycles, animation skeleton/bone references, finite duration/key times, monotonic key ordering, and provenance confidence labels.

This is a structural interchange contract. It does **not** claim that an input decoder has correctly interpreted proprietary PS4 or TT Games bytes, that coordinate systems or transforms are semantically correct, or that an asset is valid for a particular Xbox 360 title.

## Build and test

```powershell
dotnet build PortingStudio.Core.Tests\PortingStudio.Core.Tests.csproj --configuration Release
dotnet run --project PortingStudio.Core.Tests\PortingStudio.Core.Tests.csproj --configuration Release
```

The focused test executable uses no external test packages and is included in the Windows CI workflow.

## Existing sample-kit work

The desktop application already contains `PortingSampleKitService`, its verifier and a WPF export workflow. The foundation does not duplicate that feature. The next integration task is to add adapters that turn verified sample-kit entries and existing import results into this scene model, retaining source hashes and decoder evidence.

## Next implementation phases

1. Add a bounded source-container abstraction over the existing DAT/CC4 and PKG metadata inventory services.
2. Add decoder capability declarations and explicit unsupported-format results.
3. Implement import adapters for the existing OBJ/GLB, DDS/TGA and material workflows.
4. Preserve coordinate-space, unit, endian and confidence metadata rather than guessing.
5. Add target profiles whose limits cite evidence and distinguish measured facts from estimates.
6. Connect the prepared-package readiness audit to scene validation.
7. Add a real LEGO Batman 3 sample kit and compare importer output with independently inspected source evidence.

## Explicit non-goals

No encrypted PKG/PFS extraction, DRM circumvention, proprietary-key handling, native XPR/XG serialization, Xbox 360 GPU allocation, compiled XDK shader microcode or playable-game patching is implemented by this foundation.

## Related

The rich `AssetScene` model and the loss-aware converter to/from this `SceneModel` are documented in `docs/CORE-ASSET-MODEL.md` and `docs/CORE-SCENE-INTEGRATION.md`.
