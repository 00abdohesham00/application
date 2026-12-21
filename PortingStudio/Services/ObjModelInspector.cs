
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using PortingStudio.Models;

namespace PortingStudio.Services;

/// <summary>
/// Read-only structural validator for Wavefront OBJ files.
/// Checks geometry, vertex references, texture coordinates,
/// normals, and basic model metadata.
/// Does not verify Xbox 360 runtime compatibility.
/// </summary>
public sealed class ObjModelInspector
{
    private const long MaxFileSizeBytes = 256L * 1024 * 1024;
    private const int MaxLineLength = 1_000_000;
    private const int MaxDeclarations = 5_000_000;
    private const int MaxFaces = 2_000_000;
    private const int MaxFaceVertices = 100_000;
    private const int MaxWarnings = 10_000;
    private const int MaxLines = 5_000_000;

    public ObjInspectionReport Inspect(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(filePath);

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(
                "OBJ model file was not found.",
                fullPath);
        }

        if (!string.Equals(
                Path.GetExtension(fullPath),
                ".obj",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                "The current model inspector supports OBJ files only.");
        }

        if (HasReparsePointInPath(fullPath))
        {
            throw new IOException(
                "Symbolic links and reparse-point paths cannot be inspected.");
        }

        using var sourceStream = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (sourceStream.Length > MaxFileSizeBytes)
        {
            throw new IOException(
                $"OBJ file exceeds the maximum supported size of {MaxFileSizeBytes / (1024 * 1024)} MB.");
        }
        using var reader = new StreamReader(
            sourceStream, detectEncodingFromByteOrderMarks: true);

        var report = new ObjInspectionReport
        {
            FilePath = fullPath
        };

        var validVertices = new HashSet<int>();
        var validUvs = new HashSet<int>();
        var validNormals = new HashSet<int>();

        int vertexDeclarations = 0;
        int uvDeclarations = 0;
        int normalDeclarations = 0;
        int lineNumber = 0;

        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double minZ = double.PositiveInfinity;

        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double maxZ = double.NegativeInfinity;

        string? raw;
        while ((raw = reader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lineNumber++;
            if (lineNumber > MaxLines)
                throw new InvalidDataException("OBJ exceeds the 5,000,000-line inspection limit.");

            if (raw.Length > MaxLineLength)
            {
                AddWarning(
                    $"Line {lineNumber}: Line exceeds the maximum supported length and was skipped.");

                continue;
            }

            string line = raw;

            int comment = line.IndexOf('#');

            if (comment >= 0)
                line = line[..comment];

            string[] parts = line.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 0)
                continue;

            switch (parts[0])
            {
                case "v":
                    InspectVertex(parts, lineNumber);
                    break;

                case "vt":
                    InspectTextureCoordinate(parts, lineNumber);
                    break;

                case "vn":
                    InspectNormal(parts, lineNumber);
                    break;

                case "f":
                    InspectFace(parts, lineNumber);
                    break;

                case "o":
                    report.ObjectDeclarationCount++;
                    break;

                case "g":
                    report.GroupDeclarationCount++;
                    break;

                case "usemtl":
                    report.MaterialAssignmentCount++;
                    break;

                case "mtllib":
                    report.MaterialLibraryReferenceCount++;
                    break;
            }
        }

        report.HasBounds = report.VertexCount > 0;

        report.CanFanTriangulateStructurally =
            report.FaceCount > 0 &&
            report.InvalidFaceCount == 0 &&
            report.InvalidUvReferenceCount == 0 &&
            report.InvalidNormalReferenceCount == 0;

        if (!report.HasBounds)
            AddWarning("No valid vertices were found.");

        if (report.FaceCount == 0)
            AddWarning("No faces were found.");

        if (report.MissingUvReferenceCount > 0)
        {
            AddWarning(
                $"{report.MissingUvReferenceCount} face corner(s) have missing UV references.");
        }

        if (report.InvalidUvReferenceCount > 0)
        {
            AddWarning(
                $"{report.InvalidUvReferenceCount} face corner(s) have invalid UV references.");
        }

        if (report.MissingNormalReferenceCount > 0)
        {
            AddWarning(
                $"{report.MissingNormalReferenceCount} face corner(s) have missing normal references.");
        }

        if (report.InvalidNormalReferenceCount > 0)
        {
            AddWarning(
                $"{report.InvalidNormalReferenceCount} face corner(s) have invalid normal references.");
        }

        report.MinX = report.HasBounds ? minX : 0;
        report.MinY = report.HasBounds ? minY : 0;
        report.MinZ = report.HasBounds ? minZ : 0;

        report.MaxX = report.HasBounds ? maxX : 0;
        report.MaxY = report.HasBounds ? maxY : 0;
        report.MaxZ = report.HasBounds ? maxZ : 0;

        return report;

        void InspectVertex(string[] parts, int currentLine)
        {
            vertexDeclarations++;

            CheckDeclarationLimit(
                vertexDeclarations,
                "vertex");

            if (parts.Length < 4 ||
                parts.Skip(1).Any(value => !Number(value, out _)) ||
                !Number(parts[1], out double x) ||
                !Number(parts[2], out double y) ||
                !Number(parts[3], out double z))
            {
                AddWarning(
                    $"Line {currentLine}: Invalid vertex definition.");

                return;
            }

            validVertices.Add(vertexDeclarations);
            report.VertexCount++;

            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            minZ = Math.Min(minZ, z);

            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
            maxZ = Math.Max(maxZ, z);
        }

        void InspectTextureCoordinate(
            string[] parts,
            int currentLine)
        {
            uvDeclarations++;

            CheckDeclarationLimit(
                uvDeclarations,
                "texture coordinate");

            // OBJ texture coordinates may contain one, two, or three values.
            if (parts.Length < 2 || parts.Length > 4)
            {
                AddWarning(
                    $"Line {currentLine}: Invalid texture coordinate.");

                return;
            }

            for (int i = 1; i < parts.Length; i++)
            {
                if (!Number(parts[i], out _))
                {
                    AddWarning(
                        $"Line {currentLine}: Invalid texture coordinate.");

                    return;
                }
            }

            validUvs.Add(uvDeclarations);
            report.TextureCoordinateCount++;
        }

        void InspectNormal(string[] parts, int currentLine)
        {
            normalDeclarations++;

            CheckDeclarationLimit(
                normalDeclarations,
                "normal");

            if (parts.Length != 4 ||
                !Number(parts[1], out _) ||
                !Number(parts[2], out _) ||
                !Number(parts[3], out _))
            {
                AddWarning(
                    $"Line {currentLine}: Invalid normal definition.");

                return;
            }

            validNormals.Add(normalDeclarations);
            report.NormalCount++;
        }

        void InspectFace(string[] parts, int faceLine)
        {
            report.FaceCount++;

            if (report.FaceCount > MaxFaces)
            {
                throw new IOException(
                    $"OBJ file exceeds the maximum supported face count of {MaxFaces:N0}.");
            }

            int cornerCount = parts.Length - 1;

            report.MaximumPolygonVertices = Math.Max(
                report.MaximumPolygonVertices,
                cornerCount);

            if (cornerCount < 3)
            {
                Invalid(
                    $"Line {faceLine}: Face has fewer than three vertices.");

                return;
            }

            if (cornerCount > MaxFaceVertices)
            {
                Invalid(
                    $"Line {faceLine}: Face exceeds the maximum supported corner count.");

                return;
            }

            bool validVerticesForFace = true;
            bool validTupleStructure = true;

            for (int i = 1; i < parts.Length; i++)
            {
                string[] indices = parts[i].Split('/');

                if (!IsValidCornerShape(indices))
                {
                    validTupleStructure = false;
                    validVerticesForFace = false;
                    continue;
                }

                // Vertex index is always required.
                if (!TryResolve(
                        indices[0],
                        vertexDeclarations,
                        validVertices))
                {
                    validVerticesForFace = false;
                }

                // UV index is optional.
                if (indices.Length == 1 ||
                    indices.Length == 3 &&
                    indices[1].Length == 0)
                {
                    report.MissingUvReferenceCount++;
                }
                else if (indices.Length >= 2 &&
                         indices[1].Length > 0 &&
                         !TryResolve(
                             indices[1],
                             uvDeclarations,
                             validUvs))
                {
                    report.InvalidUvReferenceCount++;
                }

                // Normal index is optional.
                if (indices.Length < 3 ||
                    indices.Length == 3 &&
                    indices[2].Length == 0)
                {
                    report.MissingNormalReferenceCount++;
                }
                else if (!TryResolve(
                             indices[2],
                             normalDeclarations,
                             validNormals))
                {
                    report.InvalidNormalReferenceCount++;
                }
            }

            if (!validVerticesForFace || !validTupleStructure)
            {
                Invalid(
                    $"Line {faceLine}: Face references an invalid vertex index or malformed vertex tuple.");

                return;
            }

            // Missing UVs or normals do not change geometric triangle count.
            report.TriangleCount += cornerCount - 2;
        }

        bool IsValidCornerShape(string[] indices)
        {
            if (indices.Length == 1)
                return indices[0].Length > 0;

            if (indices.Length == 2)
            {
                return indices[0].Length > 0 &&
                       indices[1].Length > 0;
            }

            if (indices.Length == 3)
            {
                // v//vn and v/vt/vn are valid; a trailing empty normal
                // field (v/vt/) is not a complete OBJ corner tuple.
                return indices[0].Length > 0 &&
                       indices[2].Length > 0;
            }

            return false;
        }

        void Invalid(string message)
        {
            report.InvalidFaceCount++;
            AddWarning(message);
        }

        void AddWarning(string message)
        {
            if (report.Warnings.Count < MaxWarnings)
            {
                report.Warnings.Add(message);
            }
        }

        void CheckDeclarationLimit(
            int declarationCount,
            string declarationType)
        {
            if (declarationCount > MaxDeclarations)
            {
                throw new IOException(
                    $"OBJ file exceeds the maximum supported {declarationType} count of {MaxDeclarations:N0}.");
            }
        }
    }

    private static bool TryResolve(
        string value,
        int declarationCount,
        HashSet<int> validDeclarations)
    {
        if (!int.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int index) ||
            index == 0)
        {
            return false;
        }

        // Positive OBJ indices are 1-based.
        // Negative indices are relative to declarations seen so far.
        int resolved = index > 0
            ? index
            : declarationCount + index + 1;

        return resolved >= 1 &&
               resolved <= declarationCount &&
               validDeclarations.Contains(resolved);
    }

    private static bool Number(
        string value,
        out double result)
    {
        return double.TryParse(
                   value,
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out result) &&
               double.IsFinite(result);
    }

    private static bool HasReparsePointInPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(fullPath);

        if (string.IsNullOrEmpty(root))
            return true;

        string current = root;

        if (File.Exists(current) || Directory.Exists(current))
        {
            if (IsReparsePoint(current))
                return true;
        }

        string relative = fullPath[root.Length..];

        string[] segments = relative.Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries);

        foreach (string segment in segments)
        {
            current = Path.Combine(current, segment);

            if (File.Exists(current) || Directory.Exists(current))
            {
                if (IsReparsePoint(current))
                    return true;
            }
        }

        return false;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) &
                    FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }
}
