namespace PortingStudio.Core;

/// <summary>Deterministic builder for the shared byte buffer referenced by SceneModel offsets. Segments are 16-byte aligned.</summary>
public sealed class SceneBufferBuilder
{
    public const int Alignment = 16;
    private readonly MemoryStream _ms = new();

    public (long Offset, long Length) Add(ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (_ms.Length % Alignment != 0) _ms.WriteByte(0);
        long off = _ms.Length;
        const int chunkSize = 1024 * 1024;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(chunkSize, data.Length - offset);
            _ms.Write(data.Slice(offset, count));
        }
        return (off, data.Length);
    }

    public byte[] Build(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (_ms.Length % Alignment != 0) _ms.WriteByte(0);
        int length = checked((int)_ms.Length);
        var result = GC.AllocateUninitializedArray<byte>(length);
        byte[] source = _ms.GetBuffer();
        const int chunkSize = 1024 * 1024;
        for (int offset = 0; offset < length; offset += chunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(chunkSize, length - offset);
            Buffer.BlockCopy(source, offset, result, offset, count);
        }
        return result;
    }
}

public static class SceneBuffers
{
    public static bool TrySlice(byte[] buffer, long offset, long length, out ReadOnlyMemory<byte> slice)
    {
        slice = default;
        if (offset < 0 || length < 0 || offset > buffer.Length || length > buffer.Length - offset) return false;
        slice = new ReadOnlyMemory<byte>(buffer, (int)offset, (int)length);
        return true;
    }

    public static byte[] WidenIndices(IndexBuffer ib, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var o = new byte[checked(ib.Count * 4)];
        for (int i = 0; i < ib.Count; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            BitConverter.TryWriteBytes(o.AsSpan(i * 4, 4), ib.Read(i));
        }
        return o;
    }
}
