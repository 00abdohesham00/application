using System.Numerics;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record SkeletalPalettePartitionDocument(
    string Schema,
    string SourceFileName,
    SkeletalPalettePartitionResult Partition);

public sealed record SkeletalPalettePartitionLoadResult(
    SkeletalPalettePartitionDocument Document,
    int VerifiedBatches,
    int VerifiedVertices,
    int VerifiedTriangles);

/// <summary>Safely persists a bounded skeletal palette partition report and payload.</summary>
public sealed class SkeletalPalettePartitionFileService
{
    public const string CurrentSchema = "PortingStudio.SkeletalPalettePartition.v2";
    public const string LegacySchema = "PortingStudio.SkeletalPalettePartition.v1";
    public const long MaximumFileBytes = 256L * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        IncludeFields = true
    };

    public SkeletalPalettePartitionLoadResult Load(
        string path,
        SkeletalMeshData? sourceMesh = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("Skeletal palette partition file was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "Skeletal palette partition input");
        var info = new FileInfo(fullPath);
        if (info.Length is <= 0 or > MaximumFileBytes)
            throw new InvalidDataException($"Skeletal palette partition must be between 1 byte and {MaximumFileBytes / (1024 * 1024)} MiB.");

        SkeletalPalettePartitionDocument? document;
        try
        {
            byte[] payload = ReadBounded(fullPath, cancellationToken);
            using JsonDocument json = JsonDocument.Parse(payload, new JsonDocumentOptions
            {
                MaxDepth = 64,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                HasDuplicateProperties(json.RootElement))
                throw new InvalidDataException("Skeletal palette partition JSON must be an object with unique property names.");
            document = json.RootElement.Deserialize<SkeletalPalettePartitionDocument>(Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Skeletal palette partition JSON is malformed or incompatible.", ex);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (document is null || (document.Schema != CurrentSchema && document.Schema != LegacySchema) ||
            string.IsNullOrWhiteSpace(document.SourceFileName) || document.Partition is null)
            throw new InvalidDataException("Skeletal palette partition schema or required metadata is missing.");

        SkeletalPalettePartitionResult partition = document.Partition;
        if (partition.MaximumPaletteJoints is < 1 or > 75 ||
            partition.SourceVertexCount <= 0 || partition.SourceVertexCount > 10_000_000 ||
            partition.OutputVertexCount <= 0 || partition.OutputVertexCount > 20_000_000 ||
            partition.SourceTriangleCount <= 0 || partition.SourceTriangleCount > 10_000_000 ||
            partition.OutputTriangleCount != partition.SourceTriangleCount ||
            partition.Batches is null || partition.Batches.Count is < 1 or > 100_000)
            throw new InvalidDataException("Skeletal palette partition summary is outside supported bounds.");
        if (sourceMesh is not null)
        {
            new SkeletalMeshDataValidator().Validate(sourceMesh, cancellationToken);
            if (sourceMesh.Positions.Count != partition.SourceVertexCount ||
                sourceMesh.TriangleIndices.Count / 3 != partition.SourceTriangleCount)
                throw new InvalidDataException("Palette partition source geometry does not match the supplied skeletal mesh.");
        }

        int vertices = 0;
        int triangles = 0;
        int sourceTriangleCursor = 0;
        for (int batchIndex = 0; batchIndex < partition.Batches.Count; batchIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SkeletalPaletteBatch? batch = partition.Batches[batchIndex];
            if (batch is null || batch.BatchIndex != batchIndex || batch.GlobalJointIndices is null ||
                batch.SourceVertexIndices is null || batch.Positions is null ||
                batch.VertexWeights is null || batch.TriangleIndices is null ||
                batch.GlobalJointIndices.Count is < 1 ||
                batch.GlobalJointIndices.Count > partition.MaximumPaletteJoints ||
                batch.SourceVertexIndices.Count == 0 ||
                batch.SourceVertexIndices.Count != batch.Positions.Count ||
                batch.SourceVertexIndices.Count != batch.VertexWeights.Count ||
                batch.TriangleIndices.Count == 0 || batch.TriangleIndices.Count % 3 != 0 ||
                (batch.Normals is not null && batch.Normals.Count != batch.Positions.Count) ||
                (batch.Tangents is not null && batch.Tangents.Count != batch.Positions.Count) ||
                (batch.TextureCoordinates is not null && batch.TextureCoordinates.Count != batch.Positions.Count) ||
                (sourceMesh is not null && document.Schema == CurrentSchema &&
                    ((batch.Normals is null) != (sourceMesh.Normals is null) ||
                     (batch.Tangents is null) != (sourceMesh.Tangents is null) ||
                     (batch.TextureCoordinates is null) != (sourceMesh.TextureCoordinates is null))))
                throw new InvalidDataException("Skeletal palette batch contains invalid collection sizes or palette metadata.");

            var uniqueGlobalJoints = new HashSet<int>();
            foreach (int joint in batch.GlobalJointIndices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (joint < 0 || (sourceMesh is not null && joint >= sourceMesh.Joints.Count) ||
                    !uniqueGlobalJoints.Add(joint))
                    throw new InvalidDataException("Skeletal palette batch contains an invalid or duplicate global joint index.");
            }

            var uniqueSourceVertices = new HashSet<int>();
            vertices = checked(vertices + batch.Positions.Count);
            triangles = checked(triangles + batch.TriangleIndices.Count / 3);
            for (int vertex = 0; vertex < batch.Positions.Count; vertex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int sourceVertex = batch.SourceVertexIndices[vertex];
                Vector3 position = batch.Positions[vertex];
                if (sourceVertex < 0 || sourceVertex >= partition.SourceVertexCount ||
                    !uniqueSourceVertices.Add(sourceVertex) ||
                    !float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                    throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} has an invalid source index or position.");

                if ((batch.Normals is not null && !IsFinite(batch.Normals[vertex])) ||
                    (batch.Tangents is not null && !IsFinite(batch.Tangents[vertex])) ||
                    (batch.TextureCoordinates is not null && !IsFinite(batch.TextureCoordinates[vertex])))
                    throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} has non-finite optional attributes.");

                IReadOnlyList<BoneWeight> weights = batch.VertexWeights[vertex];
                if (weights is null || weights.Count == 0)
                    throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} has no skin weights.");
                float totalWeight = 0;
                var localJointIndices = new HashSet<int>();
                foreach (BoneWeight influence in weights)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (influence.JointIndex < 0 || influence.JointIndex >= batch.GlobalJointIndices.Count ||
                        !float.IsFinite(influence.Weight) || influence.Weight <= 0 ||
                        !localJointIndices.Add(influence.JointIndex))
                        throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} has an invalid local joint influence.");
                    totalWeight += influence.Weight;
                }
                if (!float.IsFinite(totalWeight) || Math.Abs(totalWeight - 1f) > 0.001f)
                    throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} weights do not sum to one.");

                if (sourceMesh is not null)
                {
                    Vector3 sourcePosition = sourceMesh.Positions[sourceVertex];
                    if (Vector3.DistanceSquared(position, sourcePosition) > 1e-10f)
                        throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} position differs from its source vertex.");
                    IReadOnlyList<BoneWeight> sourceWeights = sourceMesh.VertexWeights[sourceVertex];
                    if (sourceWeights.Count != weights.Count)
                        throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} influence count differs from its source.");
                    if ((batch.Normals is not null && !MatchesOptional(batch.Normals, sourceMesh.Normals, vertex, sourceVertex)) ||
                        (batch.Tangents is not null && !MatchesOptional(batch.Tangents, sourceMesh.Tangents, vertex, sourceVertex)) ||
                        (batch.TextureCoordinates is not null && !MatchesOptional(batch.TextureCoordinates, sourceMesh.TextureCoordinates, vertex, sourceVertex)))
                        throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} optional attributes differ from their source.");
                    foreach (BoneWeight influence in weights)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int globalJoint = batch.GlobalJointIndices[influence.JointIndex];
                        if (globalJoint < 0 || globalJoint >= sourceMesh.Joints.Count)
                            throw new InvalidDataException($"Palette batch {batch.BatchIndex} references a global joint outside the source skeleton.");
                        BoneWeight? matching = sourceWeights.FirstOrDefault(item => item.JointIndex == globalJoint);
                        if (matching is null || Math.Abs(matching.Weight - influence.Weight) > 0.0001f)
                            throw new InvalidDataException($"Palette batch {batch.BatchIndex} vertex {vertex} local influence does not map to its source joint/weight.");
                    }
                }

            }

            var referencedBatchVertices = new bool[batch.Positions.Count];
            foreach (int index in batch.TriangleIndices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (index < 0 || index >= batch.Positions.Count)
                    throw new InvalidDataException($"Palette batch {batch.BatchIndex} contains an index outside its local vertex array.");
                referencedBatchVertices[index] = true;
            }
            for (int vertex = 0; vertex < referencedBatchVertices.Length; vertex++)
            {
                if ((vertex & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (!referencedBatchVertices[vertex])
                    throw new InvalidDataException($"Palette batch {batch.BatchIndex} contains an unreferenced output vertex.");
            }

            if (sourceMesh is not null)
            {
                for (int triangle = 0; triangle < batch.TriangleIndices.Count; triangle += 3)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (sourceTriangleCursor >= sourceMesh.TriangleIndices.Count)
                        throw new InvalidDataException("Palette partition contains more triangles than the source mesh.");
                    for (int corner = 0; corner < 3; corner++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int batchVertex = batch.TriangleIndices[triangle + corner];
                        int actualSourceVertex = batch.SourceVertexIndices[batchVertex];
                        int expectedSourceVertex = sourceMesh.TriangleIndices[sourceTriangleCursor * 3 + corner];
                        if (actualSourceVertex != expectedSourceVertex)
                            throw new InvalidDataException($"Palette partition triangle {sourceTriangleCursor} does not preserve source topology/order.");
                    }
                    sourceTriangleCursor++;
                }
            }
        }

        var referencedSourceVertices = new HashSet<int>();
        if (sourceMesh is not null)
        {
            for (int index = 0; index < sourceMesh.TriangleIndices.Count; index++)
            {
                if ((index & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                referencedSourceVertices.Add(sourceMesh.TriangleIndices[index]);
            }
        }
        else
        {
            foreach (SkeletalPaletteBatch batch in partition.Batches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (int sourceVertex in batch.SourceVertexIndices)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    referencedSourceVertices.Add(sourceVertex);
                }
            }
        }

        if (vertices != partition.OutputVertexCount || triangles != partition.OutputTriangleCount ||
            partition.DuplicatedVertexCount != partition.OutputVertexCount - referencedSourceVertices.Count)
            throw new InvalidDataException("Skeletal palette partition aggregate counts do not match its batches.");
        if (sourceMesh is not null && sourceTriangleCursor != partition.SourceTriangleCount)
            throw new InvalidDataException("Skeletal palette partition does not cover every source triangle.");

        return new SkeletalPalettePartitionLoadResult(document, partition.Batches.Count, vertices, triangles);
    }

    public void Save(
        string path,
        string sourceFileName,
        SkeletalPalettePartitionResult partition,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFileName);
        ArgumentNullException.ThrowIfNull(partition);
        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("Skeletal palette output directory does not exist.");
        FileSystemPathSafety.RejectReparsePoints(directory, "Skeletal palette output directory");
        if (File.Exists(fullPath))
            FileSystemPathSafety.RejectReparsePoints(fullPath, "Skeletal palette output file");

        var document = new SkeletalPalettePartitionDocument(CurrentSchema, sourceFileName, partition);
        string temporary = Path.Combine(directory,
            "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.WriteThrough))
            {
                using (var bounded = new BoundedWriteStream(stream, MaximumFileBytes, cancellationToken))
                    JsonSerializer.Serialize(bounded, document, Options);
                if (stream.Length == 0)
                    throw new InvalidDataException("Skeletal palette serialization produced an empty file.");
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, fullPath, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class BoundedWriteStream(Stream inner, long maximumBytes, CancellationToken cancellationToken) : Stream
    {
        private long _written;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;
        public override long Position { get => _written; set => throw new NotSupportedException(); }
        public override void Flush() { cancellationToken.ThrowIfCancellationRequested(); inner.Flush(); }
        public override void Write(byte[] buffer, int offset, int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (count < 0 || _written > maximumBytes - count)
                throw new InvalidDataException($"Serialized skeletal output exceeds the {maximumBytes / (1024 * 1024)} MiB file limit.");
            inner.Write(buffer, offset, count);
            _written += count;
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_written > maximumBytes - buffer.Length)
                throw new InvalidDataException($"Serialized skeletal output exceeds the {maximumBytes / (1024 * 1024)} MiB file limit.");
            inner.Write(buffer);
            _written += buffer.Length;
        }
        public override void WriteByte(byte value)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_written >= maximumBytes)
                throw new InvalidDataException($"Serialized skeletal output exceeds the {maximumBytes / (1024 * 1024)} MiB file limit.");
            inner.WriteByte(value);
            _written++;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static byte[] ReadBounded(string path, CancellationToken cancellationToken)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        if (input.Length is <= 0 or > MaximumFileBytes)
            throw new InvalidDataException($"Skeletal palette partition must be between 1 byte and {MaximumFileBytes / (1024 * 1024)} MiB.");

        using var output = new MemoryStream((int)Math.Min(input.Length, 4 * 1024 * 1024));
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (output.Length + read > MaximumFileBytes)
                throw new InvalidDataException("Skeletal palette partition exceeded its maximum size while being read.");
            output.Write(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return output.ToArray();
    }

    private static bool HasDuplicateProperties(JsonElement root)
    {
        var pending = new Stack<JsonElement>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            JsonElement current = pending.Pop();
            if (current.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in current.EnumerateObject())
                {
                    if (!names.Add(property.Name))
                        return true;
                    pending.Push(property.Value);
                }
            }
            else if (current.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in current.EnumerateArray())
                    pending.Push(item);
            }
        }
        return false;
    }

    private static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static bool IsFinite(Vector4 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);
    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);

    private static bool MatchesOptional<T>(IReadOnlyList<T>? batch, IReadOnlyList<T>? source, int batchIndex, int sourceIndex)
    {
        if ((batch is null) != (source is null)) return false;
        return batch is null || EqualityComparer<T>.Default.Equals(batch[batchIndex], source![sourceIndex]);
    }

}
