using System.Numerics;

namespace PortingStudio.Services;

/// <summary>Engine-neutral skeleton joint. ParentIndex -1 denotes a root joint.</summary>
public sealed record SkeletonJoint(string Name, int ParentIndex, Matrix4x4 InverseBindMatrix);

/// <summary>A bone influence uses a zero-based joint index and a normalized weight.</summary>
public sealed record BoneWeight(int JointIndex, float Weight);

/// <summary>
/// Engine-neutral skeletal mesh data. This is an interchange/validation model,
/// not a decoder for proprietary PS4 or Xbox 360 model containers.
/// </summary>
public sealed record SkeletalMeshData(
    IReadOnlyList<Vector3> Positions,
    IReadOnlyList<SkeletonJoint> Joints,
    IReadOnlyList<IReadOnlyList<BoneWeight>> VertexWeights,
    IReadOnlyList<int> TriangleIndices,
    IReadOnlyList<Vector3>? Normals = null,
    IReadOnlyList<Vector4>? Tangents = null,
    IReadOnlyList<Vector2>? TextureCoordinates = null);

public sealed record SkeletalMeshValidationReport(
    int VertexCount,
    int JointCount,
    int TriangleCount,
    int WeightedVertexCount,
    int MaximumInfluencesPerVertex,
    IReadOnlyList<string> Warnings);

/// <summary>Validates neutral skeleton/skin data before target-specific conversion.</summary>
public sealed class SkeletalMeshDataValidator
{
    private const int MaximumVertices = 10_000_000;
    private const int MaximumJoints = 256;
    private const int MaximumInfluencesPerVertex = 8;
    private const int MaximumTriangleIndices = 30_000_000;
    private const float WeightTolerance = 0.001f;

    public SkeletalMeshValidationReport Validate(
        SkeletalMeshData data,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(data);
        if (data.Positions is null || data.Joints is null ||
            data.VertexWeights is null || data.TriangleIndices is null)
            throw new InvalidDataException("Skeletal mesh collections cannot be null.");
        if (data.Positions.Count is < 1 or > MaximumVertices)
            throw new InvalidDataException($"Skeletal mesh vertex count must be between 1 and {MaximumVertices:N0}.");
        if (data.Joints.Count is < 1 or > MaximumJoints)
            throw new InvalidDataException($"Skeleton joint count must be between 1 and {MaximumJoints}.");
        if (data.VertexWeights.Count != data.Positions.Count)
            throw new InvalidDataException("There must be exactly one skin-weight collection per vertex.");
        if (data.TriangleIndices.Count == 0 || data.TriangleIndices.Count > MaximumTriangleIndices ||
            data.TriangleIndices.Count % 3 != 0)
            throw new InvalidDataException("Triangle indices must contain a non-empty multiple of three entries within the safety limit.");

        for (int i = 0; i < data.Positions.Count; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (!IsFinite(data.Positions[i]))
                throw new InvalidDataException($"Vertex {i} contains a non-finite position.");
        }

        ValidateAttributeCount(data.Normals, data.Positions.Count, "normal");
        ValidateAttributeCount(data.Tangents, data.Positions.Count, "tangent");
        ValidateAttributeCount(data.TextureCoordinates, data.Positions.Count, "texture coordinate");
        if (data.Normals is not null)
            for (int i = 0; i < data.Normals.Count; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (!IsFinite(data.Normals[i]) || data.Normals[i].LengthSquared() < 1e-12f)
                    throw new InvalidDataException($"Vertex {i} has an invalid normal.");
            }
        if (data.Tangents is not null)
            for (int i = 0; i < data.Tangents.Count; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                Vector4 tangent = data.Tangents[i];
                if (!float.IsFinite(tangent.X) || !float.IsFinite(tangent.Y) ||
                    !float.IsFinite(tangent.Z) || !float.IsFinite(tangent.W) ||
                    new Vector3(tangent.X, tangent.Y, tangent.Z).LengthSquared() < 1e-12f ||
                    Math.Abs(Math.Abs(tangent.W) - 1f) > 0.001f)
                    throw new InvalidDataException($"Vertex {i} has an invalid tangent or handedness.");
            }
        if (data.TextureCoordinates is not null)
            for (int i = 0; i < data.TextureCoordinates.Count; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (!IsFinite(data.TextureCoordinates[i]))
                    throw new InvalidDataException($"Vertex {i} has a non-finite texture coordinate.");
            }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int rootCount = 0;
        for (int i = 0; i < data.Joints.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SkeletonJoint joint = data.Joints[i]
                ?? throw new InvalidDataException($"Joint {i} is null.");
            if (string.IsNullOrWhiteSpace(joint.Name) || joint.Name.Length > 256 ||
                !names.Add(joint.Name))
                throw new InvalidDataException($"Joint {i} has a missing, oversized, or duplicate name.");
            if (joint.ParentIndex == -1) rootCount++;
            else if (joint.ParentIndex < 0 || joint.ParentIndex >= data.Joints.Count || joint.ParentIndex == i)
                throw new InvalidDataException($"Joint '{joint.Name}' has an invalid parent index.");
            if (!IsFinite(joint.InverseBindMatrix))
                throw new InvalidDataException($"Joint '{joint.Name}' has a non-finite inverse bind matrix.");
        }
        if (rootCount != 1)
            throw new InvalidDataException($"Skeleton must contain exactly one root joint; found {rootCount}.");

        // A parent-chain walk detects cycles without assuming parents precede children.
        var visitState = new byte[data.Joints.Count];
        for (int i = 0; i < data.Joints.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int current = i;
            var chain = new List<int>();
            while (current >= 0 && visitState[current] == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                visitState[current] = 1;
                chain.Add(current);
                current = data.Joints[current].ParentIndex;
            }
            if (current >= 0 && visitState[current] == 1)
                throw new InvalidDataException("Skeleton hierarchy contains a parent cycle.");
            foreach (int visited in chain) visitState[visited] = 2;
        }

        int weightedVertices = 0;
        int maximumInfluences = 0;
        for (int vertex = 0; vertex < data.VertexWeights.Count; vertex++)
        {
            if ((vertex & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<BoneWeight> influences = data.VertexWeights[vertex]
                ?? throw new InvalidDataException($"Vertex {vertex} has a null skin-weight collection.");
            if (influences.Count is < 1 or > MaximumInfluencesPerVertex)
                throw new InvalidDataException($"Vertex {vertex} must have between 1 and {MaximumInfluencesPerVertex} bone influences.");
            float sum = 0;
            var usedJoints = new HashSet<int>();
            foreach (BoneWeight influence in influences)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (influence.JointIndex < 0 || influence.JointIndex >= data.Joints.Count)
                    throw new InvalidDataException($"Vertex {vertex} references an out-of-range joint.");
                if (!float.IsFinite(influence.Weight) || influence.Weight <= 0 || influence.Weight > 1)
                    throw new InvalidDataException($"Vertex {vertex} has a non-finite or out-of-range bone weight.");
                if (!usedJoints.Add(influence.JointIndex))
                    throw new InvalidDataException($"Vertex {vertex} contains duplicate influences for one joint.");
                sum += influence.Weight;
            }
            if (Math.Abs(sum - 1f) > WeightTolerance)
                throw new InvalidDataException($"Vertex {vertex} bone weights sum to {sum:R}; expected 1 within {WeightTolerance}.");
            weightedVertices++;
            maximumInfluences = Math.Max(maximumInfluences, influences.Count);
        }

        for (int i = 0; i < data.TriangleIndices.Count; i++)
        {
            if ((i & 3071) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (data.TriangleIndices[i] < 0 || data.TriangleIndices[i] >= data.Positions.Count)
                throw new InvalidDataException($"Triangle index {i} references a vertex outside the mesh.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var warnings = new List<string>
        {
            "Validated neutral skeleton, skin weights and optional vertex attributes only; proprietary source decoding, bind-pose convention conversion, animation, retargeting and Xbox 360-native vertex/palette packing are not implemented."
        };
        if (data.Joints.Count > 75)
            warnings.Add("The skeleton exceeds a conservative 75-joint palette guideline; target draw partitioning or palette remapping may be required.");
        return new SkeletalMeshValidationReport(
            data.Positions.Count, data.Joints.Count, data.TriangleIndices.Count / 3,
            weightedVertices, maximumInfluences, warnings);
    }

    private static void ValidateAttributeCount<T>(IReadOnlyList<T>? values, int vertexCount, string name)
    {
        if (values is not null && values.Count != vertexCount)
            throw new InvalidDataException($"Optional {name} count must match the skeletal vertex count.");
    }

    private static bool IsFinite(Vector2 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y);

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Matrix4x4 value) =>
        float.IsFinite(value.M11) && float.IsFinite(value.M12) &&
        float.IsFinite(value.M13) && float.IsFinite(value.M14) &&
        float.IsFinite(value.M21) && float.IsFinite(value.M22) &&
        float.IsFinite(value.M23) && float.IsFinite(value.M24) &&
        float.IsFinite(value.M31) && float.IsFinite(value.M32) &&
        float.IsFinite(value.M33) && float.IsFinite(value.M34) &&
        float.IsFinite(value.M41) && float.IsFinite(value.M42) &&
        float.IsFinite(value.M43) && float.IsFinite(value.M44);
}
