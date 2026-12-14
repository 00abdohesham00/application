namespace PortingStudio.Services;

public sealed record SkeletonHierarchyConversionResult(
    SkeletalMeshData Mesh,
    SkeletalAnimationClip? Animation,
    SkeletonHierarchyPlan HierarchyPlan,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Reorders a neutral skeleton into deterministic parent-before-child order and
/// remaps every joint-indexed reference in skin weights and optional animation.
/// Inverse-bind matrices and local-space keyframe values are preserved verbatim;
/// this does not perform coordinate, bind-pose, or animation retarget conversion.
/// </summary>
public sealed class SkeletonHierarchyConversionService
{
    private readonly SkeletalMeshDataValidator _meshValidator = new();
    private readonly SkeletalAnimationDataValidator _animationValidator = new();
    private readonly SkeletonHierarchyPlanner _planner = new();

    public SkeletonHierarchyConversionResult Convert(
        SkeletalMeshData mesh,
        CoordinateSystemDefinition sourceCoordinateSystem,
        CoordinateSystemDefinition targetCoordinateSystem,
        SkeletalAnimationClip? animation = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(sourceCoordinateSystem);
        ArgumentNullException.ThrowIfNull(targetCoordinateSystem);
        _meshValidator.Validate(mesh);
        if (animation is not null)
            _animationValidator.Validate(animation, mesh.Joints.Count);

        var coordinates = new CoordinateSystemConversionService(
            sourceCoordinateSystem, targetCoordinateSystem);
        var convertedMesh = new SkeletalMeshData(
            mesh.Positions.Select(coordinates.ConvertPosition).ToArray(),
            mesh.Joints.Select(joint => joint with
            {
                InverseBindMatrix = coordinates.ConvertTransform(joint.InverseBindMatrix)
            }).ToArray(),
            mesh.VertexWeights.Select(weights => (IReadOnlyList<BoneWeight>)weights.ToArray()).ToArray(),
            mesh.TriangleIndices.ToArray());

        SkeletalAnimationClip? convertedAnimation = animation is null
            ? null
            : animation with
            {
                Tracks = animation.Tracks.Select(track => new JointAnimationTrack(
                    track.JointIndex,
                    track.Keyframes.Select(keyframe => keyframe with
                    {
                        Translation = coordinates.ConvertPosition(keyframe.Translation),
                        Rotation = coordinates.ConvertRotation(keyframe.Rotation),
                        Scale = coordinates.ConvertScale(keyframe.Scale)
                    }).ToArray())).ToArray()
            };

        SkeletonHierarchyConversionResult hierarchy = Convert(
            convertedMesh, convertedAnimation);
        return hierarchy with
        {
            Warnings = hierarchy.Warnings.Concat(new[]
            {
                $"Converted mesh positions, inverse-bind matrices and local animation transforms from '{sourceCoordinateSystem.Name}' to '{targetCoordinateSystem.Name}' using explicit signed-axis and meter-per-unit definitions.",
                "This is coordinate-convention conversion only; it does not retarget different skeletons, decode proprietary source data, or generate Xbox 360-native skinning resources."
            }).ToArray()
        };
    }

    public SkeletonHierarchyConversionResult Convert(
        SkeletalMeshData mesh,
        SkeletalAnimationClip? animation = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        _meshValidator.Validate(mesh);
        if (animation is not null)
            _animationValidator.Validate(animation, mesh.Joints.Count);

        SkeletonHierarchyPlan plan = _planner.CreatePlan(mesh.Joints);
        int[] sourceToTarget = plan.SourceToTargetJointMap.ToArray();

        var remappedWeights = new IReadOnlyList<BoneWeight>[mesh.VertexWeights.Count];
        for (int vertex = 0; vertex < mesh.VertexWeights.Count; vertex++)
        {
            remappedWeights[vertex] = mesh.VertexWeights[vertex]
                .Select(influence => new BoneWeight(
                    sourceToTarget[influence.JointIndex],
                    influence.Weight))
                .OrderByDescending(influence => influence.Weight)
                .ThenBy(influence => influence.JointIndex)
                .ToArray();
        }

        var convertedMesh = new SkeletalMeshData(
            mesh.Positions.ToArray(),
            plan.OrderedJoints.ToArray(),
            remappedWeights,
            mesh.TriangleIndices.ToArray());
        SkeletalAnimationClip? convertedAnimation = null;
        if (animation is not null)
        {
            convertedAnimation = animation with
            {
                Tracks = animation.Tracks
                    .Select(track => new JointAnimationTrack(
                        sourceToTarget[track.JointIndex],
                        track.Keyframes.ToArray()))
                    .OrderBy(track => track.JointIndex)
                    .ToArray()
            };
        }

        SkeletalMeshValidationReport convertedMeshReport = _meshValidator.Validate(convertedMesh);
        if (convertedAnimation is not null)
            _animationValidator.Validate(convertedAnimation, convertedMesh.Joints.Count);

        return new SkeletonHierarchyConversionResult(
            convertedMesh,
            convertedAnimation,
            plan,
            new[]
            {
                "Joint order and all joint-index references were remapped. Inverse-bind matrices and local-space animation values were preserved without coordinate-system conversion or retargeting.",
                "No Xbox 360 vertex declaration, skinning palette, animation compression, or native resource packing was generated."
            });
    }
}
