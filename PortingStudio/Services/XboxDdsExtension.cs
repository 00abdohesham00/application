using System.Buffers.Binary;

namespace PortingStudio.Services;

/// <summary>
/// Reads the 36-byte Xbox DDS extension defined by Microsoft's DirectX texture
/// tooling. This reports metadata only; it does not untile or decode Xenos surfaces.
/// </summary>
internal static class XboxDdsExtension
{
    public const int Size = 36;

    public static string Describe(ReadOnlySpan<byte> extension)
    {
        if (extension.Length < Size)
            throw new InvalidDataException("Xbox DDS extension header is truncated.");

        uint dxgiFormat = BinaryPrimitives.ReadUInt32LittleEndian(extension[..4]);
        uint resourceDimension = BinaryPrimitives.ReadUInt32LittleEndian(extension[4..8]);
        uint miscFlags = BinaryPrimitives.ReadUInt32LittleEndian(extension[8..12]);
        uint arraySize = BinaryPrimitives.ReadUInt32LittleEndian(extension[12..16]);
        uint miscFlags2 = BinaryPrimitives.ReadUInt32LittleEndian(extension[16..20]);
        uint tileMode = BinaryPrimitives.ReadUInt32LittleEndian(extension[20..24]);
        uint baseAlignment = BinaryPrimitives.ReadUInt32LittleEndian(extension[24..28]);
        uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(extension[28..32]);
        uint xdkVersion = BinaryPrimitives.ReadUInt32LittleEndian(extension[32..36]);

        return $"DXGI format={dxgiFormat}, resource dimension={resourceDimension}, misc flags=0x{miscFlags:X8}, array size={arraySize}, miscFlags2=0x{miscFlags2:X8}, tile mode=0x{tileMode:X8}, base alignment={baseAlignment}, declared data size={dataSize}, XDK version=0x{xdkVersion:X8}";
    }
}
