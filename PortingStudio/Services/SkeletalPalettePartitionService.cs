using System.Numerics;

namespace PortingStudio.Services;

public sealed record SkeletalPaletteBatch(
    int BatchIndex,
    IReadOnlyList<int> GlobalJointIndices,
    IReadOnlyList<int> SourceVertexIndices,
    IReadOnlyList<Vector3> Positions,
    IReadOnlyList<IReadOnlyList<BoneWeight>> VertexWeights,
    IReadOnlyList<int> TriangleIndices,
    IReadOnlyList<Vector3>? Normals = null,
    IReadOnlyList<Vector4>? Tangents = null,
    IReadOnlyList<Vector2>? TextureCoordinates = null);

public sealed record SkeletalPalettePartitionResult(
    int MaximumPaletteJoints,
    IReadOnlyList<SkeletalPaletteBatch> Batches,
    int SourceVertexCount,
    int OutputVertexCount,
    int SourceTriangleCount,
    int OutputTriangleCount,
    int DuplicatedVertexCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Greedily partitions a neutral skinned mesh into triangle batches whose
/// referenced global joints fit within a bounded local palette. This creates
/// planning/interchange data, not an Xbox 360-native vertex declaration.
/// </summary>
public sealed class SkeletalPalettePartitionService
{
    private const int MaximumPaletteJoints = 75;
    private const int MaximumBatches = 100_000;
    private const int MaximumOutputVertices = 20_000_000;

    public SkeletalPalettePartitionResult Partition(
        SkeletalMeshData mesh,
        int maximumPaletteJoints = MaximumPaletteJoints,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        cancellationToken.ThrowIfCancellationRequested();
        if (maximumPaletteJoints is < 1 or > MaximumPaletteJoints)
            throw new ArgumentOutOfRangeException(
                nameof(maximumPaletteJoints),
                $"Palette size must be between 1 and {MaximumPaletteJoints} joints.");

        _ = new SkeletalMeshDataValidator().Validate(mesh, cancellationToken);
        var batches = new List<SkeletalPaletteBatch>();
        var palette = new List<int>();
        var paletteLookup = new Dictionary<int, int>();
        var sourceToBatchVertex = new Dictionary<int, int>();
        var sourceVertices = new List<int>();
        var positions = new List<Vector3>();
        var vertexWeights = new List<IReadOnlyList<BoneWeight>>();
        var normals = mesh.Normals is null ? null : new List<Vector3>();
        var tangents = mesh.Tangents is null ? null : new List<Vector4>();
        var textureCoordinates = mesh.TextureCoordinates is null ? null : new List<Vector2>();
        var triangleIndices = new List<int>();
        int outputVertexCount = 0;

        void PublishBatch()
        {
            if (triangleIndices.Count == 0)
                return;
            cancellationToken.ThrowIfCancellationRequested();
            ValidateBatch(palette, positions, vertexWeights, triangleIndices, cancellationToken);
            batches.Add(new SkeletalPaletteBatch(
                batches.Count,
                palette.ToArray(),
                sourceVertices.ToArray(),
                positions.ToArray(),
                vertexWeights.ToArray(),
                triangleIndices.ToArray(),
                normals?.ToArray(),
                tangents?.ToArray(),
                textureCoordinates?.ToArray()));
            palette.Clear();
            paletteLookup.Clear();
            sourceToBatchVertex.Clear();
            sourceVertices.Clear();
            positions.Clear();
            vertexWeights.Clear();
            normals?.Clear();
            tangents?.Clear();
            textureCoordinates?.Clear();
            triangleIndices.Clear();
        }

        for (int triangle = 0; triangle < mesh.TriangleIndices.Count / 3; triangle++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int a = mesh.TriangleIndices[triangle * 3];
            int b = mesh.TriangleIndices[triangle * 3 + 1];
            int c = mesh.TriangleIndices[triangle * 3 + 2];
            int[] sourceTriangle = [a, b, c];
            var requiredJoints = new HashSet<int>();
            foreach (int vertex in sourceTriangle)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (BoneWeight influence in mesh.VertexWeights[vertex])
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    requiredJoints.Add(influence.JointIndex);
                }
            }

            if (requiredJoints.Count > maximumPaletteJoints)
                throw new InvalidDataException(
                    $"Triangle {triangle} references {requiredJoints.Count} joints and cannot fit a {maximumPaletteJoints}-joint palette.");

            int additionalJoints = 0;
            foreach (int joint in requiredJoints)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!paletteLookup.ContainsKey(joint)) additionalJoints++;
            }
            if (triangleIndices.Count > 0 && palette.Count + additionalJoints > maximumPaletteJoints)
            {
                PublishBatch();
                if (batches.Count >= MaximumBatches)
                    throw new InvalidDataException($"Skeletal palette partition exceeds the {MaximumBatches:N0}-batch safety limit.");
            }

            foreach (int joint in requiredJoints.OrderBy(value => value))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!paletteLookup.ContainsKey(joint))
                {
                    paletteLookup.Add(joint, palette.Count);
                    palette.Add(joint);
                }
            }

            foreach (int sourceVertex in sourceTriangle)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!sourceToBatchVertex.TryGetValue(sourceVertex, out int batchVertex))
                {
                    if (outputVertexCount >= MaximumOutputVertices)
                        throw new InvalidDataException($"Skeletal palette partition exceeds the {MaximumOutputVertices:N0}-vertex output safety limit.");
                    batchVertex = positions.Count;
                    sourceToBatchVertex.Add(sourceVertex, batchVertex);
                    sourceVertices.Add(sourceVertex);
                    positions.Add(mesh.Positions[sourceVertex]);
                    var localWeights = new List<BoneWeight>(mesh.VertexWeights[sourceVertex].Count);
                    foreach (BoneWeight influence in mesh.VertexWeights[sourceVertex])
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        localWeights.Add(new BoneWeight(
                            paletteLookup[influence.JointIndex], influence.Weight));
                    }
                    localWeights.Sort((left, right) => left.JointIndex.CompareTo(right.JointIndex));
                    vertexWeights.Add(localWeights.ToArray());
                    if (normals is not null) normals.Add(mesh.Normals![sourceVertex]);
                    if (tangents is not null) tangents.Add(mesh.Tangents![sourceVertex]);
                    if (textureCoordinates is not null) textureCoordinates.Add(mesh.TextureCoordinates![sourceVertex]);
                    outputVertexCount++;
                }
                triangleIndices.Add(batchVertex);
            }
        }

        PublishBatch();
        cancellationToken.ThrowIfCancellationRequested();
        if (batches.Count == 0)
            throw new InvalidDataException("Skeletal palette partition produced no triangle batches.");

        int outputTriangles = 0;
        foreach (SkeletalPaletteBatch batch in batches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            outputTriangles = checked(outputTriangles + batch.TriangleIndices.Count / 3);
        }
        int sourceTriangles = mesh.TriangleIndices.Count / 3;
        if (outputTriangles != sourceTriangles)
            throw new InvalidDataException("Skeletal palette partition lost or duplicated triangle topology.");

        var referencedVertices = new bool[mesh.Positions.Count];
        for (int index = 0; index < mesh.TriangleIndices.Count; index++)
        {
            if ((index & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            referencedVertices[mesh.TriangleIndices[index]] = true;
        }
        int referencedSourceVertices = 0;
        for (int vertex = 0; vertex < referencedVertices.Length; vertex++)
        {
            if ((vertex & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (referencedVertices[vertex]) referencedSourceVertices++;
        }
        return new SkeletalPalettePartitionResult(
            maximumPaletteJoints,
            batches,
            mesh.Positions.Count,
            outputVertexCount,
            sourceTriangles,
            outputTriangles,
            outputVertexCount - referencedSourceVertices,
            new[]
            {
                "Triangle order is preserved; batches are greedily filled in source index order.",
                "Each batch has a local joint palette. Skin weights reference palette-local indices, while GlobalJointIndices maps them back to the source skeleton.",
                "Vertices shared by triangles in different batches are duplicated so each batch is self-contained.",
                "The configured palette limit is a conservative planning constraint, not a verified Xbox 360 hardware or game-specific limit.",
                "No native Xbox 360 vertex declaration, fetch descriptor, shader, animation resource or XPR/XG package is generated."
            });
    }

    private static void ValidateBatch(
        IReadOnlyList<int> palette,
        IReadOnlyList<Vector3> positions,
        IReadOnlyList<IReadOnlyList<BoneWeight>> weights,
        IReadOnlyList<int> indices,
        CancellationToken cancellationToken)
    {
        if (palette.Count is < 1 or > MaximumPaletteJoints ||
            positions.Count == 0 || positions.Count != weights.Count ||
            indices.Count == 0 || indices.Count % 3 != 0)
            throw new InvalidDataException("Generated skeletal palette batch has invalid collection sizes.");
        var uniquePalette = new HashSet<int>();
        for (int index = 0; index < palette.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!uniquePalette.Add(palette[index]))
                throw new InvalidDataException("Generated skeletal palette contains duplicate global joint indices.");
        }
        for (int vertex = 0; vertex < positions.Count; vertex++)
        {
            if ((vertex & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();
            Vector3 position = positions[vertex];
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                throw new InvalidDataException($"Generated palette vertex {vertex} has a non-finite position.");
            float sum = 0;
            foreach (BoneWeight influence in weights[vertex])
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (influence.JointIndex < 0 || influence.JointIndex >= palette.Count ||
                    !float.IsFinite(influence.Weight) || influence.Weight <= 0)
                    throw new InvalidDataException($"Generated palette vertex {vertex} has an invalid local joint influence.");
                sum += influence.Weight;
            }
            if (Math.Abs(sum - 1f) > 0.001f)
                throw new InvalidDataException($"Generated palette vertex {vertex} weights do not sum to one.");
        }
        for (int indexPosition = 0; indexPosition < indices.Count; indexPosition++)
        {
            if ((indexPosition & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            int index = indices[indexPosition];
            if (index < 0 || index >= positions.Count)
                throw new InvalidDataException("Generated palette batch index references a missing local vertex.");
        }
        cancellationToken.ThrowIfCancellationRequested();
    }
}
