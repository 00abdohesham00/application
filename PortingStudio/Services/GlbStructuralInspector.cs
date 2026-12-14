using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record GlbStructuralInspectionReport(
    string SourcePath,
    long FileLength,
    int JsonChunkLength,
    long? BinaryChunkLength,
    IReadOnlyList<string> ChunkTypes,
    int MeshCount,
    int NodeCount,
    int MaterialCount,
    int BufferCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Bounded, read-only structural validation for GLB 2.0 containers.
/// It validates the container and JSON metadata only; it does not decode meshes,
/// images, animations, or establish target-console compatibility.
/// </summary>
public sealed class GlbStructuralInspector
{
    private const uint Magic = 0x46546C67;
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinaryChunk = 0x004E4942;
    private const long MaximumFileBytes = 512L * 1024 * 1024;
    private const int MaximumJsonBytes = 32 * 1024 * 1024;
    private const int MaximumChunks = 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public GlbStructuralInspectionReport Inspect(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        string path = Path.GetFullPath(filePath);
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException("GLB file was not found.", path);

        FileSystemPathSafety.RejectReparsePoints(path, "GLB source");
        if (info.Length < 20 || info.Length > MaximumFileBytes)
            throw new InvalidDataException(
                $"GLB size must be between 20 bytes and {MaximumFileBytes / (1024 * 1024)} MiB.");

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 20 || stream.Length > MaximumFileBytes)
            throw new InvalidDataException("GLB size changed or exceeds the supported inspection range.");

        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
            throw new InvalidDataException("GLB magic is invalid; expected 'glTF'.");

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if (version != 2)
            throw new InvalidDataException($"Only GLB version 2 is supported; found version {version}.");

        uint declaredLength = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        if (declaredLength != stream.Length)
            throw new InvalidDataException(
                $"GLB declared length ({declaredLength}) does not match actual file length ({stream.Length}).");

        byte[]? jsonBytes = null;
        long? binaryLength = null;
        var chunkTypes = new List<string>();
        var warnings = new List<string>();
        bool seenJson = false;
        bool seenBinary = false;
        int chunkCount = 0;

        while (stream.Position < stream.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++chunkCount > MaximumChunks)
                throw new InvalidDataException($"GLB exceeds the {MaximumChunks} chunk safety limit.");

            long remaining = stream.Length - stream.Position;
            if (remaining < 8)
                throw new InvalidDataException("GLB ends with a truncated chunk header.");

            Span<byte> chunkHeader = stackalloc byte[8];
            stream.ReadExactly(chunkHeader);
            uint chunkLength = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader);
            uint chunkType = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..]);

            if ((chunkLength & 3) != 0)
                throw new InvalidDataException("GLB chunk length must be aligned to four bytes.");
            if (chunkLength > stream.Length - stream.Position)
                throw new InvalidDataException("GLB chunk extends beyond the declared container length.");

            string typeName = ChunkTypeName(chunkType);
            chunkTypes.Add(typeName);

            if (!seenJson)
            {
                if (chunkType != JsonChunk)
                    throw new InvalidDataException("The first GLB chunk must be the JSON chunk.");
                if (chunkLength == 0 || chunkLength > MaximumJsonBytes)
                    throw new InvalidDataException(
                        $"GLB JSON chunk must be between 1 byte and {MaximumJsonBytes / (1024 * 1024)} MiB.");

                jsonBytes = new byte[checked((int)chunkLength)];
                stream.ReadExactly(jsonBytes);
                seenJson = true;
            }
            else if (chunkType == JsonChunk)
            {
                throw new InvalidDataException("GLB must contain exactly one JSON chunk.");
            }
            else if (chunkType == BinaryChunk)
            {
                if (seenBinary)
                    throw new InvalidDataException("GLB must contain at most one BIN chunk.");
                if (chunkCount != 2)
                    throw new InvalidDataException("The GLB BIN chunk, when present, must immediately follow JSON.");
                seenBinary = true;
                binaryLength = chunkLength;
                stream.Seek(chunkLength, SeekOrigin.Current);
            }
            else
            {
                warnings.Add($"Unrecognized GLB chunk type {typeName} was skipped without interpretation.");
                stream.Seek(chunkLength, SeekOrigin.Current);
            }
        }

        if (jsonBytes is null)
            throw new InvalidDataException("GLB does not contain a JSON chunk.");

        cancellationToken.ThrowIfCancellationRequested();
        string json;
        try
        {
            int jsonLength = jsonBytes.Length;
            while (jsonLength > 0 && jsonBytes[jsonLength - 1] == 0x20)
                jsonLength--;
            json = StrictUtf8.GetString(jsonBytes, 0, jsonLength);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("GLB JSON chunk is not valid UTF-8.", ex);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 64
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("GLB JSON chunk is not valid JSON.", ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("GLB JSON root must be an object.");

            if (!root.TryGetProperty("asset", out JsonElement asset) ||
                asset.ValueKind != JsonValueKind.Object ||
                !asset.TryGetProperty("version", out JsonElement assetVersion) ||
                assetVersion.ValueKind != JsonValueKind.String ||
                assetVersion.GetString() != "2.0")
                throw new InvalidDataException("GLB JSON must declare asset.version as '2.0'.");

            int meshCount = CountArray(root, "meshes");
            int nodeCount = CountArray(root, "nodes");
            int materialCount = CountArray(root, "materials");
            int bufferCount = ValidateBuffers(root, binaryLength, warnings);

            return new GlbStructuralInspectionReport(
                path,
                stream.Length,
                jsonBytes.Length,
                binaryLength,
                chunkTypes.AsReadOnly(),
                meshCount,
                nodeCount,
                materialCount,
                bufferCount,
                warnings.AsReadOnly());
        }
    }

    private static int CountArray(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out JsonElement value))
            return 0;
        if (value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"GLB JSON property '{property}' must be an array.");
        return value.GetArrayLength();
    }

    private static int ValidateBuffers(
        JsonElement root,
        long? binaryLength,
        List<string> warnings)
    {
        if (!root.TryGetProperty("buffers", out JsonElement buffers))
        {
            if (binaryLength.HasValue)
                warnings.Add("A BIN chunk exists but the JSON document declares no buffers.");
            return 0;
        }

        if (buffers.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GLB JSON property 'buffers' must be an array.");
        if (buffers.GetArrayLength() > 1)
            throw new InvalidDataException("A GLB 2.0 container may declare at most one embedded buffer.");

        if (buffers.GetArrayLength() == 0)
        {
            if (binaryLength.HasValue)
                warnings.Add("A BIN chunk exists but the JSON buffer array is empty.");
            return 0;
        }

        JsonElement buffer = buffers[0];
        if (buffer.ValueKind != JsonValueKind.Object ||
            !buffer.TryGetProperty("byteLength", out JsonElement byteLengthElement) ||
            !byteLengthElement.TryGetInt64(out long byteLength) ||
            byteLength < 0)
            throw new InvalidDataException("GLB embedded buffer must declare a non-negative integer byteLength.");

        if (buffer.TryGetProperty("uri", out _))
            throw new InvalidDataException("GLB embedded buffer must not declare an external URI.");

        if (!binaryLength.HasValue)
            throw new InvalidDataException("GLB declares an embedded buffer but has no BIN chunk.");

        if (byteLength > binaryLength.Value || binaryLength.Value - byteLength > 3)
            throw new InvalidDataException(
                "GLB BIN chunk length must cover buffer.byteLength with no more than three padding bytes.");

        return 1;
    }

    private static string ChunkTypeName(uint type)
    {
        if (type == JsonChunk) return "JSON";
        if (type == BinaryChunk) return "BIN";
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, type);
        bool printable = bytes.ToArray().All(value => value is >= 0x20 and <= 0x7E);
        return printable ? Encoding.ASCII.GetString(bytes) : $"0x{type:X8}";
    }
}
