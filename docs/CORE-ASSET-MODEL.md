# PortingStudio.Core — rich asset model, pipeline runner and automatic sample kit

Branch: `claude/core-asset-model-integration`, based on `claude-code-development` @ `f8bbfdcb`.
Tests: `PortingStudio.CoreAssetModel.Tests` (110 checks), `PortingStudio.CoreBridge.Tests` (17 checks), and `ObjAssetScene.Tests` (11 checks), run on .NET 10 / Windows CI.

## Relationship to other work (read this before merging)

* **`codex/core-scene-foundation`** (not merged at the time of writing) also adds a `PortingStudio.Core` project, a *light structural* scene contract (`SceneModel`, `SceneJson`, `SceneValidator`, schema `scene` v1, 12 tests, Windows CI verified by that branch). To let both land without conflicts, this branch:
  * uses a byte-identical `PortingStudio.Core.csproj`;
  * names its richer, typed model `AssetScene` / `AssetSceneJson` / `AssetSceneValidator` / `AssetSceneFormatException`, schema `assetscene.v1`;
  * uses its own test project `PortingStudio.CoreAssetModel.Tests` and doc file.
  A later task should decide whether to unify the two models (the rich one carries real vertex/index/texel payloads, skeleton transforms, animation keys and typed provenance; the light one references buffers by offset).
* **`PortingSampleKitService`** (WPF project) already exports user-chosen files. `SampleKitExporter` here is complementary: it works on any `ISourceContainer`, automatically picks the smallest records per content signature, adds container head slices, skips encrypted entries and enforces size caps. The two use different manifests (`porting-sample-kit.json` vs `kit-manifest.json`); unifying them is a follow-up.

## Contents

| File | Purpose |
|---|---|
| `SafeIo.cs` | SHA-256, reparse-chain rejection, duplicate-JSON-property rejection, `PathGuard` |
| `Provenance.cs`, `Validation.cs` | `ConfidenceLevel`, source refs, decoder info, loss/warning records, shared `ValidationReport` |
| `Assets.cs`, `AssetScene.cs` | Typed mesh / streams / indices / skeleton / animation / texture / material / coordinate system |
| `AssetSceneValidator.cs` | 40+ rules: ids, cross-references, bounds, non-finite data, skeleton cycles, animation ordering, mip layout |
| `AssetSceneJson.cs` | Strict versioned reader/writer (size/depth limits, duplicate and unknown fields rejected, string enums) |
| `Profiles.cs` | Game profiles (LEGO Batman 3 PS4/Xbox 360, generic TT Games) and evidence-carrying target limits |
| `Containers.cs` | `ISourceContainer`, `LooseFolderContainer`, content-based signatures, decoder registry/support report |
| `Pipeline.cs` | `PipelineRunner` (staging, atomic publish, cancel, cleanup, run record) and two stages |
| `SampleKit.cs` | Automatic sample-kit exporter + verifier |

## Not in scope / not claimed

Nothing in the WPF project was modified. No existing code calls this library yet (implemented + tested, not integrated). All fixtures are synthetic. No real-game validation, no decoders, no native Xbox 360 output.

## Loss-aware projection into the structural scene contract

`AssetSceneProjection.ToSceneModel` provides a deliberately one-way projection from `assetscene.v1` to the smaller `SceneModel` v1 contract. It validates the rich source scene and validates the projected result before returning it.

The projection preserves IDs and relationships where the destination schema has equivalent fields: mesh counts and primary-stream stride/ranges, material and skeleton references, material texture slots, texture format/dimensions/source hash, bone parent indices, animation duration/key times and available source provenance. The older model has no field for many rich attributes. Those omissions are returned as structured `SceneProjectionLoss` records rather than silently discarded.

Notable reductions include additional vertex streams and declarations, index format/primitive type, submesh ranges and palettes, coordinate conventions, material parameters/features, texture payload and mip details, joint transforms/inverse-bind matrices, and animation channel paths/interpolation/value data. A missing source reference is a warning; the adapter does not invent source paths or claim a decoded payload exists.

The projection does **not** make the older model capable of reconstructing the original binary asset. A future reverse adapter requires an explicit payload source and complete destination metadata, not fabricated zero-filled buffers or guessed vertex declarations.

The `ProjectSceneModelStage` integrates this projection into `PipelineRunner`. It writes `scene-model.v1.json` and `scene-projection-report.v1.json` into the pipeline staging directory, records SHA-256 output identities, reads the projected scene back through the strict reader, and returns `SucceededWithWarnings` when reductions or provenance warnings exist. The report binds its loss list to the source `assetscene.v1` SHA-256. Cancellation is checked before projection and before publication into staging.

## Static OBJ/MTL adapter

The WPF application references the platform-neutral core project and includes `ObjAssetSceneAdapter`. It adapts the existing bounded OBJ loader output into one `MeshAsset` per material-separated part, preserving typed position/normal/UV/tangent streams, triangulated UInt32 indices, and resolved material links. Supported MTL values are retained as named material parameters. The caller must supply the coordinate convention; the desktop action explicitly asks the user to confirm the recorded glTF-like right-handed Y-up convention.

MTL diffuse image paths are not embedded, two-sided behavior is not declared by MTL, and the current OBJ loader result does not expose the MTL library's own source hash. Those gaps are represented as provenance losses. Missing material definitions leave null references rather than fake material records. The desktop action uses temporary output, strict JSON read-back, validation and cancellation before publishing the AssetScene file.


## Static AssetScene → PSMB export bridge

The WPF service AssetScenePsmBExporter now provides a static-mesh bridge from assetscene.v1 through the existing bounded OBJ loader and PSMB writer. Windows CI run #4153 passed the WPF Release build (0 warnings / 0 errors), 17 focused OBJ/AssetScene checks, 110 core asset-model checks and 17 core bridge checks; other configured focused suites also passed. Full regression was skipped by feature-branch policy. It reads typed position, normal and UV streams, preserves submesh triangle ranges and material labels, compensates for the OBJ loader's V-coordinate inversion, and uses the production IndexedMeshBufferReader for full-file read-back validation before publishing the destination.

The bridge is deliberately static-only: skinned meshes, blend streams, skeletons, animation clips and non-triangle-list primitives are rejected rather than stripped. Tangents are regenerated; binormal/color streams, material shader parameters/features/alpha/two-sided state, texture bindings/payloads and game-profile metadata are reported as losses. Coordinate transforms remain explicit caller inputs. PSMB is still an engine-neutral intermediate, not an Xbox 360-native format. Focused coverage was added to ObjAssetScene.Tests; The implementation is covered by Windows CI run #4153.
The conversion layer to `SceneModel` and the PSMB/GLB bridges are described in `docs/CORE-SCENE-INTEGRATION.md`. The desktop UI does not call this library yet. All fixtures are synthetic. No real-game validation, no decoders, no native Xbox 360 output.
