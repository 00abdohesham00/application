using System.Numerics;

namespace PortingStudio.Services;

public enum CoordinateAxisDirection
{
    PositiveX,
    NegativeX,
    PositiveY,
    NegativeY,
    PositiveZ,
    NegativeZ
}

public enum CoordinateHandedness
{
    RightHanded,
    LeftHanded
}

/// <summary>
/// Describes how local X/Y/Z axes map into a canonical orthogonal basis.
/// MetersPerUnit makes source and destination scale explicit.
/// </summary>
public sealed record CoordinateSystemDefinition(
    string Name,
    CoordinateAxisDirection XAxis,
    CoordinateAxisDirection YAxis,
    CoordinateAxisDirection ZAxis,
    double MetersPerUnit,
    CoordinateHandedness Handedness)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 128)
            throw new InvalidDataException("Coordinate-system name must contain 1–128 characters.");
        if (!double.IsFinite(MetersPerUnit) || MetersPerUnit < 1e-9 || MetersPerUnit > 1_000_000)
            throw new InvalidDataException("Coordinate-system units must be finite and between 0 and 1,000,000 meters per unit.");
        if (!Enum.IsDefined(XAxis) || !Enum.IsDefined(YAxis) || !Enum.IsDefined(ZAxis) ||
            !Enum.IsDefined(Handedness))
            throw new InvalidDataException("Coordinate-system axes or handedness contain an unsupported value.");

        Vector3 x = CoordinateSystemConversionService.AxisVector(XAxis);
        Vector3 y = CoordinateSystemConversionService.AxisVector(YAxis);
        Vector3 z = CoordinateSystemConversionService.AxisVector(ZAxis);
        if (Math.Abs(Vector3.Dot(x, y)) > 0.0001f ||
            Math.Abs(Vector3.Dot(x, z)) > 0.0001f ||
            Math.Abs(Vector3.Dot(y, z)) > 0.0001f)
            throw new InvalidDataException("Coordinate-system axes must be mutually perpendicular.");

        float determinant = Vector3.Dot(x, Vector3.Cross(y, z));
        CoordinateHandedness actual = determinant > 0
            ? CoordinateHandedness.RightHanded
            : CoordinateHandedness.LeftHanded;
        if (actual != Handedness)
            throw new InvalidDataException(
                $"Coordinate-system axes are {actual}, but the descriptor declares {Handedness}.");
    }
}

/// <summary>
/// Converts positions, directions, normals, rotations, scales and affine
/// transforms between explicit signed-axis coordinate systems. It does not
/// infer conventions from file extensions or game names.
/// </summary>
public sealed class CoordinateSystemConversionService
{
    private readonly CoordinateSystemDefinition _source;
    private readonly CoordinateSystemDefinition _destination;
    private readonly Matrix4x4 _positionConversion;
    private readonly Matrix4x4 _directionConversion;
    private readonly Matrix4x4 _inverseDirectionConversion;

    public CoordinateSystemConversionService(
        CoordinateSystemDefinition source,
        CoordinateSystemDefinition destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        source.Validate();
        destination.Validate();

        _source = source;
        _destination = destination;
        double unitRatio = source.MetersPerUnit / destination.MetersPerUnit;
        if (!double.IsFinite(unitRatio) || unitRatio < 1e-30 || unitRatio > 1e30)
            throw new InvalidDataException("Coordinate-system unit ratio is outside the safe numeric range.");
        _positionConversion = CreateConversionMatrix(
            source, destination, (float)unitRatio);
        _directionConversion = CreateConversionMatrix(source, destination, 1f);
        if (!Matrix4x4.Invert(_directionConversion, out Matrix4x4 inverseDirectionConversion))
            throw new InvalidDataException("Coordinate-system basis conversion is not invertible.");
        _inverseDirectionConversion = inverseDirectionConversion;
    }

    public CoordinateSystemDefinition Source => _source;
    public CoordinateSystemDefinition Destination => _destination;

    public Vector3 ConvertPosition(Vector3 position)
    {
        EnsureFinite(position, nameof(position));
        Vector3 converted = Vector3.Transform(position, _positionConversion);
        EnsureFinite(converted, "converted position");
        return converted;
    }

    public Vector3 ConvertDirection(Vector3 direction)
    {
        EnsureFinite(direction, nameof(direction));
        Vector3 converted = Vector3.TransformNormal(direction, _directionConversion);
        EnsureFinite(converted, "converted direction");
        return converted;
    }

    public Vector3 ConvertNormal(Vector3 normal)
    {
        EnsureFinite(normal, nameof(normal));
        if (normal.LengthSquared() < 1e-12f)
            throw new ArgumentException("A zero-length normal cannot be converted.", nameof(normal));
        Vector3 converted = ConvertDirection(normal);
        if (!float.IsFinite(converted.LengthSquared()) || converted.LengthSquared() < 1e-12f)
            throw new InvalidDataException("Normal conversion produced a zero-length vector.");
        return Vector3.Normalize(converted);
    }

    public Quaternion ConvertRotation(Quaternion rotation)
    {
        EnsureFinite(rotation, nameof(rotation));
        if (!float.IsFinite(rotation.LengthSquared()) || rotation.LengthSquared() < 1e-12f)
            throw new ArgumentException("A zero-length rotation quaternion cannot be converted.", nameof(rotation));

        Matrix4x4 sourceRotation = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
        Matrix4x4 destinationRotation =
            _inverseDirectionConversion * sourceRotation * _directionConversion;
        Quaternion converted = Quaternion.CreateFromRotationMatrix(destinationRotation);
        if (!IsFinite(converted) || converted.LengthSquared() < 1e-12f)
            throw new InvalidDataException("Rotation conversion produced an invalid quaternion.");
        return Quaternion.Normalize(converted);
    }

    public Vector3 ConvertScale(Vector3 scale)
    {
        EnsureFinite(scale, nameof(scale));
        if (Math.Abs(scale.X) < 1e-8f || Math.Abs(scale.Y) < 1e-8f ||
            Math.Abs(scale.Z) < 1e-8f)
            throw new ArgumentException("Scale components must be non-zero.", nameof(scale));

        Matrix4x4 sourceScale = Matrix4x4.CreateScale(scale);
        Matrix4x4 destinationScale =
            _inverseDirectionConversion * sourceScale * _directionConversion;
        Vector3 converted = new(
            destinationScale.M11,
            destinationScale.M22,
            destinationScale.M33);
        EnsureFinite(converted, "converted scale");
        return converted;
    }

    /// <summary>
    /// Converts a row-vector affine transform by basis conjugation:
    /// destination = inverse(C) * source * C.
    /// Translation therefore receives the unit conversion as well as axis mapping.
    /// </summary>
    public Matrix4x4 ConvertTransform(Matrix4x4 transform)
    {
        if (!IsFinite(transform))
            throw new ArgumentException("Transform matrix must contain only finite values.", nameof(transform));
        if (!Matrix4x4.Invert(_positionConversion, out Matrix4x4 inversePositionConversion))
            throw new InvalidDataException("Position conversion matrix is not invertible.");
        Matrix4x4 converted =
            inversePositionConversion * transform * _positionConversion;
        if (!IsFinite(converted))
            throw new InvalidDataException("Coordinate conversion produced a non-finite transform.");
        return converted;
    }

    private static Matrix4x4 CreateConversionMatrix(
        CoordinateSystemDefinition source,
        CoordinateSystemDefinition destination,
        float scale)
    {
        Vector3 sourceX = AxisVector(source.XAxis);
        Vector3 sourceY = AxisVector(source.YAxis);
        Vector3 sourceZ = AxisVector(source.ZAxis);
        Vector3 destinationX = AxisVector(destination.XAxis);
        Vector3 destinationY = AxisVector(destination.YAxis);
        Vector3 destinationZ = AxisVector(destination.ZAxis);

        return new Matrix4x4(
            Vector3.Dot(sourceX, destinationX) * scale,
            Vector3.Dot(sourceX, destinationY) * scale,
            Vector3.Dot(sourceX, destinationZ) * scale, 0,
            Vector3.Dot(sourceY, destinationX) * scale,
            Vector3.Dot(sourceY, destinationY) * scale,
            Vector3.Dot(sourceY, destinationZ) * scale, 0,
            Vector3.Dot(sourceZ, destinationX) * scale,
            Vector3.Dot(sourceZ, destinationY) * scale,
            Vector3.Dot(sourceZ, destinationZ) * scale, 0,
            0, 0, 0, 1);
    }

    internal static Vector3 AxisVector(CoordinateAxisDirection axis) => axis switch
    {
        CoordinateAxisDirection.PositiveX => Vector3.UnitX,
        CoordinateAxisDirection.NegativeX => -Vector3.UnitX,
        CoordinateAxisDirection.PositiveY => Vector3.UnitY,
        CoordinateAxisDirection.NegativeY => -Vector3.UnitY,
        CoordinateAxisDirection.PositiveZ => Vector3.UnitZ,
        CoordinateAxisDirection.NegativeZ => -Vector3.UnitZ,
        _ => throw new InvalidDataException("Unsupported signed coordinate axis.")
    };

    private static void EnsureFinite(Vector3 value, string parameterName)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
            throw new ArgumentException("Vector must contain only finite components.", parameterName);
    }

    private static void EnsureFinite(Quaternion value, string parameterName)
    {
        if (!IsFinite(value))
            throw new ArgumentException("Quaternion must contain only finite components.", parameterName);
    }

    private static bool IsFinite(Quaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) && float.IsFinite(value.W);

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
