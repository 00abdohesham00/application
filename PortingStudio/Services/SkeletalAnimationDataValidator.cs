using System.Numerics;

namespace PortingStudio.Services;

/// <summary>One local-space transform sample for a skeleton joint.</summary>
public sealed record JointTransformKeyframe(
    float TimeSeconds,
    Vector3 Translation,
    Quaternion Rotation,
    Vector3 Scale);

/// <summary>Animation samples for one joint index in a neutral skeleton.</summary>
public sealed record JointAnimationTrack(
    int JointIndex,
    IReadOnlyList<JointTransformKeyframe> Keyframes);

/// <summary>
/// Engine-neutral skeletal animation clip. Times are seconds from clip start;
/// samples are local-space transforms and are not a proprietary file decoder.
/// </summary>
public sealed record SkeletalAnimationClip(
    string Name,
    float DurationSeconds,
    IReadOnlyList<JointAnimationTrack> Tracks);

public sealed record SkeletalAnimationValidationReport(
    string ClipName,
    float DurationSeconds,
    int TrackCount,
    int KeyframeCount,
    IReadOnlyList<string> Warnings);

/// <summary>Validates bounded skeletal animation data before retargeting or export.</summary>
public sealed class SkeletalAnimationDataValidator
{
    private const int MaximumTracks = 256;
    private const int MaximumKeyframes = 1_000_000;
    private const float QuaternionLengthTolerance = 0.01f;

    public SkeletalAnimationValidationReport Validate(
        SkeletalAnimationClip clip,
        int skeletonJointCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clip);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(clip.Name) || clip.Name.Length > 256)
            throw new InvalidDataException("Animation clip name must contain 1–256 characters.");
        if (!float.IsFinite(clip.DurationSeconds) || clip.DurationSeconds <= 0 ||
            clip.DurationSeconds > 86_400)
            throw new InvalidDataException("Animation duration must be finite and between 0 and 86400 seconds.");
        if (skeletonJointCount is < 1 or > 256)
            throw new InvalidDataException("Skeleton joint count must be between 1 and 256.");
        if (clip.Tracks is null || clip.Tracks.Count is < 1 or > MaximumTracks)
            throw new InvalidDataException($"Animation must contain between 1 and {MaximumTracks} tracks.");

        var usedJoints = new HashSet<int>();
        int keyframeCount = 0;
        foreach (JointAnimationTrack track in clip.Tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (track is null)
                throw new InvalidDataException("Animation contains a null joint track.");
            if (track.JointIndex < 0 || track.JointIndex >= skeletonJointCount)
                throw new InvalidDataException($"Animation track references joint {track.JointIndex} outside the skeleton.");
            if (!usedJoints.Add(track.JointIndex))
                throw new InvalidDataException($"Animation contains duplicate tracks for joint {track.JointIndex}.");
            if (track.Keyframes is null || track.Keyframes.Count is < 1 or > MaximumKeyframes)
                throw new InvalidDataException($"Animation track {track.JointIndex} has an invalid keyframe count.");

            float previousTime = -1;
            foreach (JointTransformKeyframe key in track.Keyframes)
            {
                if ((keyframeCount & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                if (key is null)
                    throw new InvalidDataException($"Animation track {track.JointIndex} contains a null keyframe.");
                if (!float.IsFinite(key.TimeSeconds) || key.TimeSeconds < 0 ||
                    key.TimeSeconds > clip.DurationSeconds || key.TimeSeconds <= previousTime)
                    throw new InvalidDataException($"Animation track {track.JointIndex} keyframe times must be strictly increasing and within the clip.");
                if (!IsFinite(key.Translation) || !IsFinite(key.Scale) ||
                    !IsFinite(key.Rotation))
                    throw new InvalidDataException($"Animation track {track.JointIndex} contains a non-finite transform.");
                float rotationLength = key.Rotation.Length();
                if (Math.Abs(rotationLength - 1f) > QuaternionLengthTolerance)
                    throw new InvalidDataException($"Animation track {track.JointIndex} contains a non-normalized rotation quaternion.");
                if (Math.Abs(key.Scale.X) < 1e-6f || Math.Abs(key.Scale.Y) < 1e-6f ||
                    Math.Abs(key.Scale.Z) < 1e-6f)
                    throw new InvalidDataException($"Animation track {track.JointIndex} contains a zero scale component.");
                previousTime = key.TimeSeconds;
                keyframeCount++;
                if (keyframeCount > MaximumKeyframes)
                    throw new InvalidDataException($"Animation exceeds the {MaximumKeyframes:N0} keyframe safety limit.");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new SkeletalAnimationValidationReport(
            clip.Name, clip.DurationSeconds, clip.Tracks.Count, keyframeCount,
            new[]
            {
                "Validated neutral local-space animation only; proprietary PS4 animation decoding, coordinate-system conversion, retargeting, interpolation policy, compression and Xbox 360 animation packing are not implemented."
            });
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Quaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) && float.IsFinite(value.W);
}
