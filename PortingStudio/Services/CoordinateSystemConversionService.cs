using System.Numerics;

namespace PortingStudio.Services;

public sealed record CoordinateSystemConversionResult(
    SkeletalMeshData Mesh,
    SkeletalAnimationClip? Animation,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Converts neutral skeletal positions, inverse-bind matrices and local animation
/// transforms using the same uniform scale and axis-reflection contract used by
/// the PSMB mesh exporter. This is not a proprietary coordinate-system detector
/// or a target-game bind-pose convention converter.
/// </summary>
public sealed class CoordinateSystemConversionService
{
    private readonly SkeletalMeshDataValidator _meshValidator = new();
    private readonly SkeletalAnimationDataValidator _animationValidator = new();

    public CoordinateSystemConversionResult Convert(
        SkeletalMeshData mesh,
        MeshCoordinateTransform transform,
        SkeletalAnimationClip? animation = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(transform);
        cancellationToken.ThrowIfCancellationRequested();

        if (transform.FlipTextureV)
            throw new ArgumentException(
                "Texture-V flipping does not apply to skeletal coordinate conversion.",
                nameof(transform));

        transform.Validate();
        _meshValidator.Validate(mesh);
        if (animation is not null)
            _animationValidator.Validate(animation, mesh.Joints.Count);

        float scale = checked((float)transform.Scale);
        if (!float.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(transform), "Uniform scale must remain finite and positive when represented as a 32-bit float.");

        Matrix4x4 basis = Matrix4x4.CreateScale(
            scale * (transform.FlipX ? -1f : 1f),
            scale * (transform.FlipY ? -1f : 1f),
            scale * (transform.FlipZ ? -1f : 1f));
        if (!Matrix4x4.Invert(basis, out Matrix4x4 inverseBasis) ||
            !IsFinite(inverseBasis) ||
            !IsApproximatelyIdentity(inverseBasis * basis))
            throw new ArgumentOutOfRangeException(
                nameof(transform), "The requested coordinate scale is numerically unstable or not safely invertible.");

        var positions = new Vector3[mesh.Positions.Count];
        for (int i = 0; i < positions.Length; i++)
        {
            if ((i & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            positions[i] = Vector3.Transform(mesh.Positions[i], basis);
        }

        var joints = new SkeletonJoint[mesh.Joints.Count];
        for (int i = 0; i < joints.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SkeletonJoint joint = mesh.Joints[i];
            Matrix4x4 convertedInverseBind =
                inverseBasis * joint.InverseBindMatrix * basis;
            joints[i] = joint with { InverseBindMatrix = convertedInverseBind };
        }

        var weights = new IReadOnlyList<BoneWeight>[mesh.VertexWeights.Count];
        for (int i = 0; i < weights.Length; i++)
        {
            if ((i & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            weights[i] = mesh.VertexWeights[i].ToArray();
        }

        int[] indices = new int[mesh.TriangleIndices.Count];
        for (int i = 0; i < indices.Length; i += 3)
        {
            if ((i & 3071) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            indices[i] = mesh.TriangleIndices[i];
            indices[i + 1] = transform.ReversesHandedness
                ? mesh.TriangleIndices[i + 2]
                : mesh.TriangleIndices[i + 1];
            indices[i + 2] = transform.ReversesHandedness
                ? mesh.TriangleIndices[i + 1]
                : mesh.TriangleIndices[i + 2];
        }

        var convertedMesh = new SkeletalMeshData(positions, joints, weights, indices);
        cancellationToken.ThrowIfCancellationRequested();
        _meshValidator.Validate(convertedMesh);

        SkeletalAnimationClip? convertedAnimation = null;
        if (animation is not null)
        {
            var tracks = new JointAnimationTrack[animation.Tracks.Count];
            for (int trackIndex = 0; trackIndex < tracks.Length; trackIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                JointAnimationTrack track = animation.Tracks[trackIndex];
                var keyframes = new JointTransformKeyframe[track.Keyframes.Count];
                for (int keyIndex = 0; keyIndex < keyframes.Length; keyIndex++)
                {
                    if ((keyIndex & 1023) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    JointTransformKeyframe key = track.Keyframes[keyIndex];
                    Matrix4x4 sourceRotation = Matrix4x4.CreateFromQuaternion(key.Rotation);
                    Matrix4x4 convertedRotation =
                        inverseBasis * sourceRotation * basis;
                    Quaternion rotation = Quaternion.Normalize(
                        Quaternion.CreateFromRotationMatrix(convertedRotation));
                    keyframes[keyIndex] = key with
                    {
                        Translation = Vector3.Transform(key.Translation, basis),
                        Rotation = rotation
                    };
                }

                tracks[trackIndex] = track with { Keyframes = keyframes };
            }

            convertedAnimation = animation with { Tracks = tracks };
            cancellationToken.ThrowIfCancellationRequested();
            _animationValidator.Validate(convertedAnimation, convertedMesh.Joints.Count);
        }

        var warnings = new List<string>
        {
            "Applied a uniform unit scale and explicit axis reflections to neutral skeletal positions.",
            "Inverse-bind matrices and local animation rotations were converted by basis conjugation; animation translations were converted with the same basis.",
            "Skin weights and joint indices were preserved. No proprietary source convention was inferred."
        };
        if (transform.ReversesHandedness)
            warnings.Add("The coordinate transform reverses handedness, so triangle winding was reversed to preserve front-face orientation.");
        warnings.Add("No proprietary PS4 bind-pose convention, target-game skeleton mapping, animation retargeting, compression, or Xbox 360-native skinning layout was generated.");

        return new CoordinateSystemConversionResult(
            convertedMesh, convertedAnimation, warnings.AsReadOnly());
    }

    private static bool IsFinite(Matrix4x4 value) =>
        float.IsFinite(value.M11) && float.IsFinite(value.M12) &&
        float.IsFinite(value.M13) && float.IsFinite(value.M14) &&
        float.IsFinite(value.M21) && float.IsFinite(value.M22) &&
        float.IsFinite(value.M23) && float.IsFinite(value.M24) &&
        float.IsFinite(value.M31) && float.IsFinite(value.M32) &&
        float.IsFinite(value.M33) && float.IsFinite(value.M34) &&
        float.IsFinite(value.M41) && float.IsFinite(value.M42) &&
        float.IsFinite(value.M43) && float.IsFinite(value.M44);

    private static bool IsApproximatelyIdentity(Matrix4x4 value)
    {
        const float tolerance = 0.001f;
        return MathF.Abs(value.M11 - 1f) <= tolerance &&
            MathF.Abs(value.M22 - 1f) <= tolerance &&
            MathF.Abs(value.M33 - 1f) <= tolerance &&
            MathF.Abs(value.M44 - 1f) <= tolerance &&
            MathF.Abs(value.M12) <= tolerance &&
            MathF.Abs(value.M13) <= tolerance &&
            MathF.Abs(value.M14) <= tolerance &&
            MathF.Abs(value.M21) <= tolerance &&
            MathF.Abs(value.M23) <= tolerance &&
            MathF.Abs(value.M24) <= tolerance &&
            MathF.Abs(value.M31) <= tolerance &&
            MathF.Abs(value.M32) <= tolerance &&
            MathF.Abs(value.M34) <= tolerance &&
            MathF.Abs(value.M41) <= tolerance &&
            MathF.Abs(value.M42) <= tolerance &&
            MathF.Abs(value.M43) <= tolerance;
    }
}
