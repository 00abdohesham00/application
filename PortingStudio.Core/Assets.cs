namespace PortingStudio.Core;

public enum Handedness { Right, Left, Unknown }
public enum Axis { PositiveX, NegativeX, PositiveY, NegativeY, PositiveZ, NegativeZ, Unknown }

/// <summary>Declared coordinate convention. Conversions must name both source and target explicitly.</summary>
public sealed record CoordinateSystem(Handedness Handedness, Axis Up, Axis Forward, double UnitScaleMeters)
{
    public static CoordinateSystem GltfLike { get; } = new(Handedness.Right, Axis.PositiveY, Axis.PositiveZ, 1.0);
    public static CoordinateSystem Unknown { get; } = new(Handedness.Unknown, Axis.Unknown, Axis.Unknown, 1.0);
}

public enum VertexSemantic { Position, Normal, Tangent, Binormal, TexCoord, Color, BlendIndices, BlendWeights }
public enum ElementFormat { Float1, Float2, Float3, Float4, Half2, Half4, UByte4, UByte4N, Short2N, Short4N, UShort4 }

public static class ElementFormats
{
    public static int SizeOf(ElementFormat f) => f switch
    {
        ElementFormat.Float1 => 4, ElementFormat.Float2 => 8, ElementFormat.Float3 => 12, ElementFormat.Float4 => 16,
        ElementFormat.Half2 => 4, ElementFormat.Half4 => 8, ElementFormat.UByte4 => 4, ElementFormat.UByte4N => 4,
        ElementFormat.Short2N => 4, ElementFormat.Short4N => 8, ElementFormat.UShort4 => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };
}

public sealed record VertexElement(VertexSemantic Semantic, int SemanticIndex, ElementFormat Format, int Offset);

public sealed record VertexStream(int Index, int Stride, int VertexCount, IReadOnlyList<VertexElement> Elements, byte[] Data);

public enum IndexFormat { UInt16, UInt32 }
public enum PrimitiveType { TriangleList, TriangleStrip }

public sealed record IndexBuffer(IndexFormat Format, PrimitiveType Primitive, int Count, byte[] Data)
{
    public uint Read(int i) => Format == IndexFormat.UInt16
        ? BitConverter.ToUInt16(Data, i * 2)
        : BitConverter.ToUInt32(Data, i * 4);
}

/// <param name="JointPalette">Optional per-submesh remap from local blend index to skeleton joint index.</param>
public sealed record SubMesh(string Name, string? MaterialId, int FirstIndex, int IndexCount, int BaseVertex, IReadOnlyList<int>? JointPalette = null);

public sealed record MeshAsset(
    string Id, string Name, Provenance Provenance, CoordinateSystem Coordinates,
    IReadOnlyList<VertexStream> Streams, IndexBuffer Indices, IReadOnlyList<SubMesh> SubMeshes, string? SkeletonId = null);

public sealed record Joint(string Name, int ParentIndex, float[] LocalTranslation, float[] LocalRotationXyzw, float[] LocalScale, float[]? InverseBind4x4 = null);

public sealed record SkeletonAsset(string Id, string Name, Provenance Provenance, CoordinateSystem Coordinates, IReadOnlyList<Joint> Joints);

public enum ChannelPath { Translation, Rotation, Scale }
public enum Interpolation { Step, Linear, Cubic }

/// <param name="Values">Flattened: 3 floats per key for translation/scale, 4 for rotation (xyzw).</param>
public sealed record AnimationChannel(int JointIndex, ChannelPath Path, Interpolation Interpolation, float[] Times, float[] Values);

public sealed record AnimationClip(string Id, string Name, Provenance Provenance, string SkeletonId, float DurationSeconds, IReadOnlyList<AnimationChannel> Channels);

public enum SurfaceKind { Texture2D, Cube, Volume }
public enum TextureFormat { Rgba8, Bgra8, R8, Rg8, Bc1, Bc2, Bc3, Bc4, Bc5, Bc6h, Bc7 }
public enum ColorSpace { Linear, Srgb, Unknown }
public enum AlphaMode { None, Straight, Premultiplied, Cutout, Unknown }
public enum MemoryLayout { Linear, Ps4Tiled, XenosTiled }

public sealed record MipLevel(int Level, int Width, int Height, int Depth, long Offset, long Length);

public sealed record TextureAsset(
    string Id, string Name, Provenance Provenance, SurfaceKind Kind, TextureFormat Format, ColorSpace ColorSpace,
    AlphaMode Alpha, MemoryLayout Layout, int Width, int Height, int Depth, int ArraySize,
    IReadOnlyList<MipLevel> Mips, byte[] Data);

public sealed record MaterialAsset(
    string Id, string Name, Provenance Provenance, AlphaMode Alpha, bool TwoSided,
    IReadOnlyDictionary<string, string> TextureSlots,
    IReadOnlyDictionary<string, float[]> Parameters,
    IReadOnlyList<string> SourceFeatures);

public static class TextureMath
{
    public static (int bw, int bh, int bytes) BlockInfo(TextureFormat f) => f switch
    {
        TextureFormat.R8 => (1, 1, 1), TextureFormat.Rg8 => (1, 1, 2),
        TextureFormat.Rgba8 or TextureFormat.Bgra8 => (1, 1, 4),
        TextureFormat.Bc1 or TextureFormat.Bc4 => (4, 4, 8),
        TextureFormat.Bc2 or TextureFormat.Bc3 or TextureFormat.Bc5 or
        TextureFormat.Bc6h or TextureFormat.Bc7 => (4, 4, 16),
        _ => throw new ArgumentOutOfRangeException(nameof(f), f, "Unsupported texture format."),
    };

    /// <summary>Byte length of one mip surface with checked arithmetic; -1 for invalid dimensions or overflow.</summary>
    public static long MipBytes(TextureFormat f, int w, int h, int d)
    {
        if (w <= 0 || h <= 0 || d <= 0)
            return -1;

        var (bw, bh, bytesPerBlock) = BlockInfo(f);
        try
        {
            checked
            {
                long blocksWide = ((long)w + bw - 1) / bw;
                long blocksHigh = ((long)h + bh - 1) / bh;
                return blocksWide * blocksHigh * d * bytesPerBlock;
            }
        }
        catch (OverflowException) { return -1; }
    }
}
