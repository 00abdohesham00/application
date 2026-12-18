# New-chat handoff — PS4-to-Xbox 360 Porting Studio

Last updated: 2026-12-18

## Repository and active branch

- Repository: https://github.com/00abdohesham00/application
- Active development branch: `claude-code-development`
- Local working folder: `C:\Users\Bob\AI-Workspace\application`
- Latest known development checkpoint before this handoff: `0683a9de3f16f583a17588e9b64bc9e7294e4d28`
- Continuation PR: https://github.com/00abdohesham00/application/pull/35 (head `claude-code-development`, base `part-a-development`, currently open and mergeable).
- The existing PR #1 targets `main` from a different branch (`codex/a-d-mesh-winding-validation`). Do not confuse it with this continuation branch.

## Pull latest work

Run these commands in PowerShell:

```powershell
cd C:\Users\Bob\AI-Workspace\application
git checkout claude-code-development
git pull --ff-only origin claude-code-development
dotnet build .\PortingStudio\PortingStudio.csproj -c Release
```

The development branch is the active work stream. Do not pull `part-a-development` for this checkpoint.

## Latest implementation

The current branch includes the existing project foundation plus continued asset preparation and Xbox 360 intermediate-output work. The latest batches include:

- TGA-to-Xenos RGBA8 tiled-surface package generation and verification.
- DDS BC mip-chain packaging for supported BC1/DXT1, BC2/DXT3, BC3/DXT5 and BC5/ATI2 or DXGI BC5_UNORM cases.
- Source filename, byte count and SHA-256 identity in DDS mip manifests.
- Verification against the original DDS source, per-mip payload SHA-256 checks, duplicate JSON property rejection, and malformed/incomplete identity rejection.
- Desktop toolbar workflow for DDS mip-chain export, output outside the source project, cancellation, and verification before success is reported.
- Regression fixtures for BC1, BC2, BC3 and BC5, source mismatch, payload tampering, duplicate manifest properties, nested-output rejection and cancellation.
- Explicitly restricted format handling rather than silently accepting unsupported compression variants.

## Verification status

- GitHub Actions run `50191998537` for commit `eb4431ed7515515629b52d2abba1fc20bdfb4c89` completed successfully.
- Windows WPF Release build: passed.
- Regression test project compilation: passed.
- Full regression executables: skipped on the development-branch push by workflow policy. Do not describe these tests as having run.
- A pull request targeting `main` will trigger the full test steps under the current workflow policy.

## Important limitations

The TGA and DDS Xenos exports are intermediate tiled texture data/packages. They are not native Xbox 360 XPR/XG resources and do not generate title-specific resource headers, packed mip tails, GPU fetch constants, runtime bindings, shader bytecode, XEX files, or a complete port. Do not claim LEGO Batman 3 or LEGO DC Super-Villains compatibility without real-asset and target-runtime validation.

## Next development priorities

1. Inspect the latest PR/CI results and fix any real build or test failures before expanding the pipeline.
2. Extend bounded GLB/texture extraction and material binding where the existing APIs support it.
3. Improve DDS mip-chain validation with additional fixtures and independent format cross-checks.
4. Continue research into native Xenos resource descriptors only with authoritative evidence; never guess XPR/XG headers or packed mip-tail rules.
5. Keep all progress and claims tied to actual CI evidence; defer full game-file testing until suitable authorized samples are available.

## Working preference

The user wants implementation to continue in substantial batches, not repeated status-only messages. Do not ask them to pull after every commit. Provide a concise status and exact pull command only when a useful checkpoint is ready. The user prefers complete working changes and clear limitations over speculative claims.
