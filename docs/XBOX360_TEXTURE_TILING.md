# Xbox 360 texture tiling (roadmap E)

Converts the base level of a 2D BC1/BC2/BC3/BC5 DDS to tiled, 8-in-16 swapped Xenos block order.

    dotnet run --project Xbox360Texture.Tests -- convert input.dds output.bin

`output.bin.json` records format, size, pitch and endian mode.

## Limits
- Base level only: no mips or packed mip tail. No cubemaps, volumes, arrays or uncompressed formats.
- No XPR/XEX container or GPU fetch constant.
- Verified by round-trip against the repository's untiler, not against the XDK or hardware.
- BC5 channel order on target still needs validation.
