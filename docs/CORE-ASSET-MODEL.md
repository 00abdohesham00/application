# PortingStudio.Core — rich asset model, pipeline runner and automatic sample kit

Branch: `claude/core-asset-model-integration`, based on `claude-code-development` @ `f8bbfdcb`.
Tests: `PortingStudio.CoreAssetModel.Tests` (110 checks, run on .NET 10 / Linux; Windows CI pending).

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
