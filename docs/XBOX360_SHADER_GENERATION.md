# Xbox 360 shader generation (roadmap C)

`Xbox360MaterialShaderGenerator` turns parsed MTL materials into Shader Model 3.0 HLSL plus
`material-bindings.json` (samplers, constants, alpha/depth state, review items).

    dotnet run --project ShaderGeneration.Tests -- generate input.mtl out-dir [asset-root]

Tests run with no arguments. Set `PORTINGSTUDIO_VKD3D_COMPILER` to also compile every permutation.

## Limits
- Not compiled with the Xbox 360 XDK and not run on hardware or an emulator. vkd3d checks SM3 only.
- No XEX or native material resource is produced.
- Normal mapping needs tangents, which PSMB does not store yet.
- `bump`/`map_Bump` is treated as a height map unless `TreatBumpAsNormalMap` is set.
- One directional light, no gamma conversion, uniform scale only.
- PBR, reflection, decal, displacement and ambient maps are reported, not converted.
- Only MTL input; no PS4 shader binaries are read or translated.
