using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PortingStudio.Services;

/// <summary>
/// Reads and validates engine-neutral PSMB v1 and v2 intermediate mesh containers.
/// This reader does not interpret the data as an Xbox 360-native asset.
/// </summary>
public sealed class IndexedMeshBufferReader
{
    private static readonly byte[] Magic = "PSMB"u8.ToArray();
    private const ushort MinimumSupportedVersion = 1;
    private const ushort MaximumSupportedVersion = 2;
    private const int MaxSubmeshes = 100_000;
    private const int MaxVerticesPerSubmesh = ushort.MaxValue;
    private const int MaxIndicesPerSubmesh = 30_000_000;
    private const int MaxMaterialNameLength = 1_024;
    private const int MaxMaterialNameByteLength = MaxMaterialNameLength * 4;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private const long MaxFileLength = 512L * 1024 * 1024;

    public IndexedMeshBufferDocument Read(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);

        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The PSMB mesh file was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "PSMB mesh source");

        var info = new FileInfo(fullPath);
        if (info.Length < 12 || info.Length > MaxFileLength)
            throw new InvalidDataException("The PSMB file length is outside the supported safety limits.");

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length != info.Length)
                throw new IOException("The PSMB source length changed before parsing began.");
            using var hashingStream = new HashingReadStream(stream);
            using var reader = new BinaryReader(hashingStream, Encoding.UTF8, leaveOpen: true);

            if (!reader.ReadBytes(4).SequenceEqual(Magic))
                throw new InvalidDataException("The file does not contain a PSMB header.");

            ushort version = reader.ReadUInt16();
            if (version < MinimumSupportedVersion || version > MaximumSupportedVersion)
                throw new InvalidDataException($"Unsupported PSMB version: {version}.");

            ushort headerFlags = reader.ReadUInt16();
            if (headerFlags != 0)
                throw new InvalidDataException("The PSMB header contains unsupported flags.");

            int submeshCount = reader.ReadInt32();
            if (submeshCount < 1 || submeshCount > MaxSubmeshes)
                throw new InvalidDataException("The PSMB submesh count is outside the supported safety limits.");

            var submeshes = new List<IndexedMeshSubmesh>(submeshCount);
            long totalVertices = 0;
            long totalIndices = 0;

            for (int part = 0; part < submeshCount; part++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string materialName = ReadMaterialName(reader);

                int vertexCount = reader.ReadInt32();
                int indexCount = reader.ReadInt32();
                byte indexSize = reader.ReadByte();
                byte flags = reader.ReadByte();
                ushort reserved = reader.ReadUInt16();

                if (vertexCount is < 3 or > MaxVerticesPerSubmesh)
                    throw new InvalidDataException("A PSMB submesh vertex count is invalid.");
                if (indexCount is < 3 or > MaxIndicesPerSubmesh || indexCount % 3 != 0)
                    throw new InvalidDataException("A PSMB submesh index count is invalid.");
                if (indexSize != 2 || flags != 0 || reserved != 0)
                    throw new InvalidDataException("A PSMB submesh uses unsupported index settings or flags.");

                totalVertices += vertexCount;
                totalIndices += indexCount;
                if (totalVertices > 10_000_000 || totalIndices > 60_000_000)
                    throw new InvalidDataException("The PSMB file exceeds the total geometry safety limits.");

                // Check the complete fixed-size payload before allocating arrays.
                // A tiny truncated file must not be able to trigger large allocations
                // merely by declaring maximum vertex/index counts in its header.
                int vertexStride = version >= 2 ? 48 : 32;
                long requiredPayloadBytes = checked((long)vertexCount * vertexStride + (long)indexCount * 2);
                if (requiredPayloadBytes > stream.Length - stream.Position)
                    throw new InvalidDataException("A PSMB submesh payload is truncated or exceeds the remaining file length.");

                var vertices = new IndexedMeshVertex[vertexCount];
                IndexedMeshTangent[]? tangents = version >= 2 ? new IndexedMeshTangent[vertexCount] : null;
                for (int i = 0; i < vertexCount; i++)
                {
                    if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                    float px = ReadFinite(reader);
                    float py = ReadFinite(reader);
                    float pz = ReadFinite(reader);
                    float nx = ReadFinite(reader);
                    float ny = ReadFinite(reader);
                    float nz = ReadFinite(reader);
                    float u = ReadFinite(reader);
                    float v = ReadFinite(reader);
                    if (version >= 2)
                    {
                        double normalLength = Math.Sqrt((double)nx * nx + (double)ny * ny + (double)nz * nz);
                        if (Math.Abs(normalLength - 1.0) > 0.02)
                            throw new InvalidDataException("A PSMB v2 vertex normal is not normalized.");
                    }

                    vertices[i] = new IndexedMeshVertex(px, py, pz, nx, ny, nz, u, v);
                    if (tangents is not null)
                    {
                        float tx = ReadFinite(reader);
                        float ty = ReadFinite(reader);
                        float tz = ReadFinite(reader);
                        float handedness = ReadFinite(reader);
                        double tangentLength = Math.Sqrt((double)tx * tx + (double)ty * ty + (double)tz * tz);
                        double normalLength = Math.Sqrt((double)nx * nx + (double)ny * ny + (double)nz * nz);
                        double tangentNormalDot = normalLength > 1e-12
                            ? Math.Abs(((double)tx * nx + (double)ty * ny + (double)tz * nz) / normalLength)
                            : double.PositiveInfinity;
                        if (Math.Abs(tangentLength - 1.0) > 0.02 ||
                            normalLength < 1e-12 ||
                            tangentNormalDot > 0.02 ||
                            Math.Abs(handedness) < 0.99 ||
                            Math.Abs(handedness) > 1.01)
                            throw new InvalidDataException("A PSMB tangent frame is not normalized, orthogonal to its normal, or has invalid handedness.");
                        tangents[i] = new IndexedMeshTangent(tx, ty, tz, handedness);
                    }
                }

                var indices = new ushort[indexCount];
                for (int i = 0; i < indexCount; i++)
                {
                    if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
                    ushort index = reader.ReadUInt16();
                    if (index >= vertexCount)
                        throw new InvalidDataException("A PSMB index references a vertex outside its submesh.");
                    indices[i] = index;
                }

                submeshes.Add(new IndexedMeshSubmesh(materialName, vertices, indices, tangents));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (stream.Position != stream.Length)
                throw new InvalidDataException("The PSMB file contains unexpected trailing data.");

            return new IndexedMeshBufferDocument(version, submeshes, (int)totalVertices, (int)(totalIndices / 3))
            {
                SourceLength = stream.Length,
                SourceSha256 = hashingStream.GetSha256()
            };
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("The PSMB file is truncated.", ex);
        }
        catch (IOException)
        {
            throw;
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("The PSMB file contains invalid encoded data.", ex);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("The PSMB file contains an invalid material-name length prefix.", ex);
        }
    }

    /// <summary>
    /// Hashes the exact byte sequence consumed by the parser, avoiding a second file open
    /// that could accidentally associate parsed geometry with a later version of the file.
    /// </summary>
    private sealed class HashingReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public HashingReadStream(Stream inner) => _inner = inner;

        public string GetSha256() => Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position
        {
            get => _inner.Position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = _inner.Read(buffer, offset, count);
            if (read > 0)
                _hash.AppendData(buffer, offset, read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = _inner.Read(buffer);
            if (read > 0)
                _hash.AppendData(buffer[..read]);
            return read;
        }

        public override int ReadByte()
        {
            int value = _inner.ReadByte();
            if (value >= 0)
            {
                Span<byte> singleByte = stackalloc byte[1];
                singleByte[0] = (byte)value;
                _hash.AppendData(singleByte);
            }
            return value;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _hash.Dispose();
            base.Dispose(disposing);
        }
    }

    private static string ReadMaterialName(BinaryReader reader)
    {
        // BinaryWriter.Write(string) uses a 7-bit encoded UTF-8 byte count.
        // Validate the count before allocating or decoding attacker-controlled data.
        int byteLength = reader.Read7BitEncodedInt();
        if (byteLength < 0 || byteLength > MaxMaterialNameByteLength)
            throw new InvalidDataException("A PSMB material name exceeds the supported encoded length.");

        byte[] bytes = reader.ReadBytes(byteLength);
        if (bytes.Length != byteLength)
            throw new EndOfStreamException();

        string value;
        try
        {
            value = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("A PSMB material name contains invalid UTF-8.", ex);
        }

        if (value.Length > MaxMaterialNameLength)
            throw new InvalidDataException("A PSMB material name exceeds the supported character length.");

        return value;
    }

    private static float ReadFinite(BinaryReader reader)
    {
        float value = reader.ReadSingle();
        if (!float.IsFinite(value))
            throw new InvalidDataException("The PSMB vertex payload contains a non-finite value.");
        return value;
    }
}

public sealed record IndexedMeshVertex(
    float PositionX,
    float PositionY,
    float PositionZ,
    float NormalX,
    float NormalY,
    float NormalZ,
    float TextureU,
    float TextureV);

public sealed record IndexedMeshTangent(float X, float Y, float Z, float Handedness);

public sealed record IndexedMeshSubmesh(
    string MaterialName,
    IReadOnlyList<IndexedMeshVertex> Vertices,
    IReadOnlyList<ushort> Indices,
    IReadOnlyList<IndexedMeshTangent>? Tangents = null);

public sealed record IndexedMeshBufferDocument(
    ushort Version,
    IReadOnlyList<IndexedMeshSubmesh> Submeshes,
    int VertexCount,
    int TriangleCount)
{
    public long SourceLength { get; init; }
    public string SourceSha256 { get; init; } = string.Empty;
}
