namespace PortingStudio.Services;

/// <summary>
/// Deterministic parent-before-child skeleton ordering and index remapping.
/// This prepares neutral skeleton data for downstream palette/format conversion.
/// </summary>
public sealed record SkeletonHierarchyPlan(
    IReadOnlyList<SkeletonJoint> OrderedJoints,
    IReadOnlyList<int> SourceToTargetJointMap,
    IReadOnlyList<int> TargetToSourceJointMap);

public sealed class SkeletonHierarchyPlanner
{
    private const int MaximumJoints = 256;

    public SkeletonHierarchyPlan CreatePlan(IReadOnlyList<SkeletonJoint> joints)
    {
        ArgumentNullException.ThrowIfNull(joints);
        if (joints.Count is < 1 or > MaximumJoints)
            throw new InvalidDataException($"Skeleton joint count must be between 1 and {MaximumJoints}.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var children = new List<int>[joints.Count];
        int root = -1;
        for (int i = 0; i < joints.Count; i++)
        {
            SkeletonJoint joint = joints[i]
                ?? throw new InvalidDataException($"Joint {i} is null.");
            if (string.IsNullOrWhiteSpace(joint.Name) || joint.Name.Length > 256 ||
                !names.Add(joint.Name))
                throw new InvalidDataException($"Joint {i} has a missing, oversized, or duplicate name.");
            if (joint.ParentIndex == -1)
            {
                if (root >= 0)
                    throw new InvalidDataException("Skeleton must contain exactly one root joint.");
                root = i;
            }
            else if (joint.ParentIndex < 0 || joint.ParentIndex >= joints.Count || joint.ParentIndex == i)
                throw new InvalidDataException($"Joint '{joint.Name}' has an invalid parent index.");
            children[i] = new List<int>();
        }
        if (root < 0)
            throw new InvalidDataException("Skeleton must contain exactly one root joint.");

        for (int i = 0; i < joints.Count; i++)
            if (joints[i].ParentIndex >= 0)
                children[joints[i].ParentIndex].Add(i);

        // Input-index ordering makes sibling order stable across repeated plans.
        var sourceOrder = new List<int>(joints.Count);
        var queue = new Queue<int>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            int current = queue.Dequeue();
            sourceOrder.Add(current);
            foreach (int child in children[current])
                queue.Enqueue(child);
        }
        if (sourceOrder.Count != joints.Count)
            throw new InvalidDataException("Skeleton hierarchy contains a cycle or joints disconnected from its root.");

        var sourceToTarget = Enumerable.Repeat(-1, joints.Count).ToArray();
        var targetToSource = sourceOrder.ToArray();
        for (int targetIndex = 0; targetIndex < targetToSource.Length; targetIndex++)
            sourceToTarget[targetToSource[targetIndex]] = targetIndex;

        var ordered = new SkeletonJoint[joints.Count];
        for (int targetIndex = 0; targetIndex < targetToSource.Length; targetIndex++)
        {
            SkeletonJoint source = joints[targetToSource[targetIndex]];
            int remappedParent = source.ParentIndex < 0
                ? -1
                : sourceToTarget[source.ParentIndex];
            if (source.ParentIndex >= 0 && remappedParent >= targetIndex)
                throw new InvalidDataException("Skeleton planner produced a non-parent-first joint order.");
            ordered[targetIndex] = new SkeletonJoint(source.Name, remappedParent, source.InverseBindMatrix);
        }

        return new SkeletonHierarchyPlan(ordered, sourceToTarget, targetToSource);
    }
}
