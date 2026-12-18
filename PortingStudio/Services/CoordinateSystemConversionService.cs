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
        _meshValidator.Validate(mesh, cancellationToken);
        if (animation is not null)
            _animationValidator.Validate(animation, mesh.Joints.Count, cancellationToken);

        float scale = checked((float)transform.Scale);
        Matrix4x4 basis = Matrix4x4.CreateScale(
            scale * (transform.FlipX ? -1f : 1f),
            scale * (transform.FlipY ? -1f : 1f),
            scale * (transform.FlipZ ? -1f : 1f));
        if (!Matrix4x4.Invert(basis, out Matrix4x4 inverseBasis))
            throw new InvalidOperationException(
                "The requested coordinate basis is not invertible at 32-bit precision.");

        var positions = new Vector3[mesh.Positions.Count];
        for (int i = 0; i < positions.Length; i++)
        {
            if ((i & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            positions[i] = Vector3.Transform(mesh.Positions[i], basis);
        }

        Vector3[]? normals = null;
        if (mesh.Normals is not null)
        {
            normals = new Vector3[mesh.Normals.Count];
            for (int i = 0; i < normals.Length; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                normals[i] = Vector3.Normalize(Vector3.TransformNormal(mesh.Normals[i], basis));
            }
        }

        Vector4[]? tangents = null;
        if (mesh.Tangents is not null)
        {
            tangents = new Vector4[mesh.Tangents.Count];
            for (int i = 0; i < tangents.Length; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                Vector4 tangent = mesh.Tangents[i];
                Vector3 direction = Vector3.Normalize(Vector3.TransformNormal(
                    new Vector3(tangent.X, tangent.Y, tangent.Z), basis));
                float handedness = transform.ReversesHandedness ? -tangent.W : tangent.W;
                tangents[i] = new Vector4(direction, handedness);
            }
        }

        Vector2[]? textureCoordinates = null;
        if (mesh.TextureCoordinates is not null)
        {
            textureCoordinates = new Vector2[mesh.TextureCoordinates.Count];
            for (int i = 0; i < textureCoordinates.Length; i++)
            {
                if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                textureCoordinates[i] = mesh.TextureCoordinates[i];
            }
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

        var convertedMesh = new SkeletalMeshData(positions, joints, weights, indices,
            normals, tangents, textureCoordinates);
        cancellationToken.ThrowIfCancellationRequested();
        _meshValidator.Validate(convertedMesh, cancellationToken);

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
            _animationValidator.Validate(convertedAnimation, convertedMesh.Joints.Count, cancellationToken);
        }

        var warnings = new List<string>
        {
            "Applied a uniform unit scale and explicit axis reflections to neutral skeletal positions.",
            "Inverse-bind matrices and local animation rotations were converted by basis conjugation; animation translations were converted with the same basis.",
            "Skin weights and joint indices were preserved. No proprietary source convention was inferred."
        };
        if (transform.ReversesHandedness)
            warnings.Add(
                "The coordinate transform reverses handedness, so triangle winding was reversed to preserve front-face orientation.");
        warnings.Add(
            "No proprietary PS4 bind-pose convention, target-game skeleton mapping, animation retargeting, compression, or Xbox 360-native skinning layout was generated.");

        return new CoordinateSystemConversionResult(
            convertedMesh, convertedAnimation, warnings.AsReadOnly());
    }
}
