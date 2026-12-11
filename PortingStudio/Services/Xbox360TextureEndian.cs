using System;
using System.IO;
using System.Threading;

namespace PortingStudio.Services;

/// <summary>
/// Xenos texture fetch endian modes. Apply this to the untiled block stream
/// before handing it to a format decoder. This does not perform tiling,
/// compression decoding, channel swizzling, or mip-tail reconstruction.
/// </summary>
public enum Xbox360TextureEndianMode
{
    None = 0,
    Swap8In16 = 1,
    Swap8In32 = 2,
    Swap16In32 = 3
}

public static class Xbox360TextureEndian
{
    public static byte[] Apply(
        ReadOnlySpan<byte> source,
        Xbox360TextureEndianMode mode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int wordSize = mode switch
        {
            Xbox360TextureEndianMode.None => 1,
            Xbox360TextureEndianMode.Swap8In16 => 2,
            Xbox360TextureEndianMode.Swap8In32 => 4,
            Xbox360TextureEndianMode.Swap16In32 => 4,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        if (source.Length % wordSize != 0)
            throw new InvalidDataException(
                $"The source length must be a multiple of {wordSize} bytes for {mode}.");

        byte[] result = source.ToArray();
        switch (mode)
        {
            case Xbox360TextureEndianMode.None:
                break;

            case Xbox360TextureEndianMode.Swap8In16:
                for (int i = 0; i < result.Length; i += 2)
                {
                    if ((i & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                    (result[i], result[i + 1]) = (result[i + 1], result[i]);
                }
                break;

            case Xbox360TextureEndianMode.Swap8In32:
                for (int i = 0; i < result.Length; i += 4)
                {
                    if ((i & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                    (result[i], result[i + 3]) = (result[i + 3], result[i]);
                    (result[i + 1], result[i + 2]) = (result[i + 2], result[i + 1]);
                }
                break;

            case Xbox360TextureEndianMode.Swap16In32:
                for (int i = 0; i < result.Length; i += 4)
                {
                    if ((i & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                    (result[i], result[i + 2]) = (result[i + 2], result[i]);
                    (result[i + 1], result[i + 3]) = (result[i + 3], result[i + 1]);
                }
                break;
        }

        return result;
    }
}
