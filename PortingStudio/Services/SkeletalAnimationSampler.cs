using System.Numerics;

namespace PortingStudio.Services;

/// <summary>One local-space transform for a skeleton joint.</summary>
public sealed record SkeletalLocalTransform(
    Vector3 Translation,
    Quaternion Rotation,
    Vector3 Scale);

/// <summary>A sampled local-space pose in skeleton joint-index order.</summary>
public sealed record SkeletalAnimationPose(
    float SampleTimeSeconds,
    IReadOnlyList<SkeletalLocalTransform> JointTransforms);

public enum SkeletalAnimationSamplingMode
{
    Clamp,
    Loop
}

/// <summary>
/// Samples validated neutral skeletal animation tracks against a caller-supplied
/// bind pose. Translation and scale use linear interpolation; rotations use
/// shortest-path quaternion spherical interpolation. This is an engine-neutral
/// preview/evaluation primitive, not a proprietary game runtime implementation.
/// </summary>
public sealed class SkeletalAnimationSampler
{
    private const int MaximumJoints = 256;
    private const float QuaternionLengthTolerance = 0.01f;

    public SkeletalAnimationPose Sample(
        SkeletalAnimationClip clip,
        IReadOnlyList<SkeletalLocalTransform> bindPose,
        float timeSeconds,
        SkeletalAnimationSamplingMode mode = SkeletalAnimationSamplingMode.Clamp,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(bindPose);
        cancellationToken.ThrowIfCancellationRequested();

        if (bindPose.Count is < 1 or > MaximumJoints)
            throw new InvalidDataException($"Bind pose must contain between 1 and {MaximumJoints} joints.");
        if (!float.IsFinite(timeSeconds))
            throw new InvalidDataException("Animation sample time must be finite.");
        if (mode is not SkeletalAnimationSamplingMode.Clamp and not SkeletalAnimationSamplingMode.Loop)
            throw new ArgumentOutOfRangeException(nameof(mode), "Unsupported animation sampling mode.");

        for (int i = 0; i < bindPose.Count; i++)
        {
            if ((i & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
            SkeletalLocalTransform? transform = bindPose[i];
            if (transform is null || !IsFinite(transform.Translation) ||
                !IsFinite(transform.Rotation) || !IsFinite(transform.Scale) ||
                Math.Abs(transform.Rotation.Length() - 1f) > QuaternionLengthTolerance ||
                Math.Abs(transform.Scale.X) < 1e-6f ||
                Math.Abs(transform.Scale.Y) < 1e-6f ||
                Math.Abs(transform.Scale.Z) < 1e-6f)
                throw new InvalidDataException($"Bind pose joint {i} contains an invalid local transform.");
        }

        _ = new SkeletalAnimationDataValidator().Validate(
            clip, bindPose.Count, cancellationToken);

        float sampleTime = mode == SkeletalAnimationSamplingMode.Clamp
            ? Math.Clamp(timeSeconds, 0f, clip.DurationSeconds)
            : WrapTime(timeSeconds, clip.DurationSeconds);

        var pose = bindPose.ToArray();
        foreach (JointAnimationTrack track in clip.Tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pose[track.JointIndex] = SampleTrack(track.Keyframes, sampleTime);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new SkeletalAnimationPose(sampleTime, Array.AsReadOnly(pose));
    }

    private static SkeletalLocalTransform SampleTrack(
        IReadOnlyList<JointTransformKeyframe> keys,
        float timeSeconds)
    {
        if (timeSeconds <= keys[0].TimeSeconds)
            return FromKey(keys[0]);
        int last = keys.Count - 1;
        if (timeSeconds >= keys[last].TimeSeconds)
            return FromKey(keys[last]);

        int low = 0;
        int high = last;
        while (low + 1 < high)
        {
            int middle = low + ((high - low) / 2);
            if (keys[middle].TimeSeconds <= timeSeconds)
                low = middle;
            else
                high = middle;
        }

        JointTransformKeyframe a = keys[low];
        JointTransformKeyframe b = keys[high];
        float amount = (timeSeconds - a.TimeSeconds) / (b.TimeSeconds - a.TimeSeconds);
        Quaternion rotationA = Quaternion.Normalize(a.Rotation);
        Quaternion rotationB = Quaternion.Normalize(b.Rotation);
        Quaternion rotation = Quaternion.Normalize(Quaternion.Slerp(rotationA, rotationB, amount));

        return new SkeletalLocalTransform(
            Vector3.Lerp(a.Translation, b.Translation, amount),
            rotation,
            Vector3.Lerp(a.Scale, b.Scale, amount));
    }

    private static SkeletalLocalTransform FromKey(JointTransformKeyframe key) =>
        new(key.Translation, Quaternion.Normalize(key.Rotation), key.Scale);

    private static float WrapTime(float timeSeconds, float durationSeconds)
    {
        float wrapped = timeSeconds % durationSeconds;
        if (wrapped < 0)
            wrapped += durationSeconds;
        return wrapped;
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Quaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) && float.IsFinite(value.W);
}
