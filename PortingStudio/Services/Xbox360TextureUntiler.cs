namespace PortingStudio.Services;

/// <summary>
/// Compatibility adapter for the Xenos DDS tiler/package implementation.
/// It deliberately delegates address calculation and untile work to the
/// active branch's Xbox360TextureTiling and Xbox360TextureEndian services.
/// </summary>
public static class Xbox360TextureUntiler
{
    public const int StorageAlignmentBlocks = 32;
    public const int MaximumDimensionBlocks = 8192;

    public static int CalculateTiledBlockOffset(
        int x, int y, int pitchBlocks, int bytesPerBlock) =>
        checked((int)Xbox360TextureTiling.GetTiled2DOffset(
            x, y, pitchBlocks, bytesPerBlock));

    public static byte[] Untile2D(
        ReadOnlySpan<byte> tiledData,
        int widthBlocks,
        int heightBlocks,
        int pitchBlocks,
        int bytesPerBlock,
        Xbox360TextureEndianMode endianMode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] endianAdjusted = Xbox360TextureEndian.Apply(
            tiledData, endianMode, cancellationToken);
        return Xbox360TextureTiling.Untile2D(
            endianAdjusted, widthBlocks, heightBlocks,
            pitchBlocks, bytesPerBlock, cancellationToken);
    }
}
