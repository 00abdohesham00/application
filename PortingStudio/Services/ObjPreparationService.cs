
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Media3D;

namespace PortingStudio.Services;

public sealed record ObjPreparationResult(
    string Source,
    string Output,
    bool Success,
    int TrianglesWritten,
    int InvalidFaces,
    int DependenciesCopied,
    IReadOnlyList<string> Warnings,
    string Message);

/// <summary>
/// Conservatively triangulates OBJ polygon faces and copies
/// their MTL and texture dependencies into a separate output folder.
/// Original project files are never modified.
/// </summary>
public sealed class ObjPreparationService
{
    private const long MaxObjFileSize = 512L * 1024 * 1024;
    private const long MaxDependencyFileSize = 512L * 1024 * 1024;
    private const long MaxMtlFileSize = 16L * 1024 * 1024;
    private const int MaxLineLength = 8 * 1024 * 1024;
    private const int MaxLines = 4_000_000;
    private const int MaxVertices = 2_000_000;
    private const int MaxTextureCoordinates = 2_000_000;
    private const int MaxNormals = 2_000_000;
    private const int MaxFaces = 2_000_000;
    private const int MaxTriangles = 10_000_000;
    private const int MaxFaceVertices = 256;
    private const int MaxMaterialLibraries = 256;
    private const int MaxWarnings = 10_000;
    public Task<ObjPreparationResult> PrepareAsync(
        string objPath,
        string projectRoot,
        string outputRoot,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(
            () => Prepare(objPath, projectRoot, outputRoot, cancellationToken),
            cancellationToken);
    }

    private static ObjPreparationResult Prepare(
        string objPath,
        string projectRoot,
        string outputRoot,
        CancellationToken ct)
    {
        string root = Path.GetFullPath(projectRoot);
        string source = Path.GetFullPath(objPath);
        string output = Path.GetFullPath(outputRoot);

        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException(
                $"Project directory does not exist: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "OBJ preparation project root");

        if (!File.Exists(source))
            throw new FileNotFoundException(
                "OBJ source file was not found.",
                source);

        if (new FileInfo(source).Length > MaxObjFileSize)
            throw new InvalidDataException(
                $"The OBJ exceeds the file-size safety limit of {MaxObjFileSize / (1024 * 1024)} MiB.");

        if (!IsWithin(root, source))
            throw new InvalidOperationException(
                "The OBJ source is outside the selected project directory.");

        FileSystemPathSafety.RejectReparsePoints(source, "OBJ preparation source");

        if (PathsOverlap(root, output))
            throw new InvalidOperationException(
                "Choose an output folder completely separate from the original project directory.");

        FileSystemPathSafety.RejectReparsePoints(output, "OBJ preparation output path");
        Directory.CreateDirectory(output);
        FileSystemPathSafety.RejectReparsePoints(output, "OBJ preparation output directory");

        string relativeObj = Path.GetRelativePath(root, source);
        string targetObj = SafeOutputPath(output, relativeObj);

        if (SamePath(source, targetObj))
            throw new IOException(
                "Output cannot overwrite the original OBJ file.");

        if (File.Exists(targetObj) || Directory.Exists(targetObj))
            throw new IOException(
                $"Prepared OBJ already exists: {targetObj}");

        Directory.CreateDirectory(
            Path.GetDirectoryName(targetObj)!);

        EnsureNoOutputReparsePoints(output, targetObj);

        int vertices = 0;
        int uvs = 0;
        int normals = 0;
        int triangles = 0;
        int invalid = 0;
        int copied = 0;
        int lineNo = 0;
        int faces = 0;

        var positions = new List<Point3D>();
        var validVertices = new HashSet<int>();
        var validUvs = new HashSet<int>();
        var validNormals = new HashSet<int>();

        var warnings = new List<string>();

        var mtlRefs = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        var rewritten = new StringBuilder();

        foreach (string raw in File.ReadLines(source))
        {
            ct.ThrowIfCancellationRequested();

            lineNo++;
            if (lineNo > MaxLines)
                throw new InvalidDataException(
                    $"The OBJ exceeds the line-count safety limit of {MaxLines:N0}.");
            if (raw.Length > MaxLineLength)
                throw new InvalidDataException(
                    $"Line {lineNo} exceeds the {MaxLineLength:N0}-character safety limit.");

            string trimmed = raw.Trim();
            string noComment = trimmed.Split('#')[0].Trim();

            string[] tokens = Regex.Matches(
                    noComment,
                    "\"([^\"]*)\"|(\\S+)")
                .Select(m =>
                    m.Groups[1].Success
                        ? m.Groups[1].Value
                        : m.Groups[2].Value)
                .ToArray();

            if (tokens.Length == 0)
            {
                rewritten.AppendLine(raw);
                continue;
            }

            switch (tokens[0])
            {
                case "v":
                    vertices++;
                    if (vertices > MaxVertices)
                        throw new InvalidDataException($"The OBJ exceeds the vertex safety limit of {MaxVertices:N0}.");

                    if (tokens.Length >= 4 &&
                        Number(tokens[1]) &&
                        Number(tokens[2]) &&
                        Number(tokens[3]))
                    {
                        positions.Add(new Point3D(
                            double.Parse(tokens[1], CultureInfo.InvariantCulture),
                            double.Parse(tokens[2], CultureInfo.InvariantCulture),
                            double.Parse(tokens[3], CultureInfo.InvariantCulture)));
                        validVertices.Add(vertices);
                    }
                    else
                    {
                        positions.Add(new Point3D(double.NaN, double.NaN, double.NaN));
                        AddWarning(warnings,
                            $"Line {lineNo}: invalid vertex declaration. Faces referencing it will be rejected.");
                    }

                    break;

                case "vt":
                    uvs++;
                    if (uvs > MaxTextureCoordinates)
                        throw new InvalidDataException($"The OBJ exceeds the texture-coordinate safety limit of {MaxTextureCoordinates:N0}.");

                    if (tokens.Length >= 3 &&
                        Number(tokens[1]) &&
                        Number(tokens[2]))
                    {
                        validUvs.Add(uvs);
                    }
                    else
                    {
                        AddWarning(warnings, 
                            $"Line {lineNo}: invalid UV declaration. Faces referencing it will be rejected.");
                    }

                    break;

                case "vn":
                    normals++;
                    if (normals > MaxNormals)
                        throw new InvalidDataException($"The OBJ exceeds the normal safety limit of {MaxNormals:N0}.");

                    if (tokens.Length >= 4 &&
                        Number(tokens[1]) &&
                        Number(tokens[2]) &&
                        Number(tokens[3]))
                    {
                        validNormals.Add(normals);
                    }
                    else
                    {
                        AddWarning(warnings, 
                            $"Line {lineNo}: invalid normal declaration. Faces referencing it will be rejected.");
                    }

                    break;

                case "mtllib":
                    if (tokens.Length < 2)
                    {
                        AddWarning(warnings, 
                            $"Line {lineNo}: material library declaration has no filename.");
                    }
                    else
                    {
                        foreach (string reference in tokens.Skip(1))
                        {
                            if (mtlRefs.Count >= MaxMaterialLibraries)
                            {
                                AddWarning(warnings, $"Line {lineNo}: material library safety limit reached.");
                                break;
                            }
                            mtlRefs.Add(reference);
                        }
                    }

                    break;

                case "f":
                    if (++faces > MaxFaces)
                        throw new InvalidDataException($"The OBJ exceeds the face safety limit of {MaxFaces:N0}.");
                    string[] face = tokens.Skip(1).ToArray();

                    var faceCorners = new List<ObjMeshLoader.FaceCorner>(face.Length);
                    var originalCornerTokens = new Dictionary<ObjMeshLoader.FaceCorner, string>();
                    bool validFace = face.Length >= 3 && face.Length <= MaxFaceVertices;

                    if (validFace)
                    {
                        foreach (string cornerToken in face)
                        {
                            if (!ObjMeshLoader.TryParseFaceCorner(
                                    cornerToken, vertices, uvs, normals,
                                    out ObjMeshLoader.FaceCorner parsedCorner) ||
                                !validVertices.Contains(parsedCorner.VertexIndex + 1) ||
                                (parsedCorner.TextureIndex >= 0 && !validUvs.Contains(parsedCorner.TextureIndex + 1)) ||
                                (parsedCorner.NormalIndex >= 0 && !validNormals.Contains(parsedCorner.NormalIndex + 1)))
                            {
                                validFace = false;
                                break;
                            }

                            faceCorners.Add(parsedCorner);
                            originalCornerTokens.TryAdd(parsedCorner, cornerToken);
                        }
                    }

                    List<(ObjMeshLoader.FaceCorner A, ObjMeshLoader.FaceCorner B, ObjMeshLoader.FaceCorner C)> triangulated = new();
                    if (validFace &&
                        !ObjMeshLoader.TryTriangulatePolygon(
                            faceCorners, positions, out triangulated))
                    {
                        validFace = false;
                    }
                    else if (validFace)
                    {
                        if (triangles > MaxTriangles - triangulated.Count)
                            throw new InvalidDataException(
                                $"The OBJ exceeds the preparation generated-triangle safety limit of {MaxTriangles:N0}.");

                        foreach (var triangle in triangulated)
                        {
                            rewritten.Append("f ")
                                .Append(originalCornerTokens[triangle.A]).Append(' ')
                                .Append(originalCornerTokens[triangle.B]).Append(' ')
                                .AppendLine(originalCornerTokens[triangle.C]);
                            triangles++;
                        }
                    }

                    if (!validFace)
                    {
                        invalid++;
                        AddWarning(warnings,
                            $"Line {lineNo}: invalid or non-triangulable face preserved as a comment.");
                        rewritten.AppendLine(
                            $"# PORTING STUDIO: skipped invalid face at source line {lineNo}: {raw}");
                    }

                    continue;
            }

            rewritten.AppendLine(raw);
        }

        // Stage every output before committing anything.
        string stagingRoot = Path.Combine(
            output,
            ".portingstudio-stage-" + Guid.NewGuid().ToString("N"));

        var stagedFiles = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);

        var committedFiles = new List<string>();

        try
        {
            ct.ThrowIfCancellationRequested();

            Directory.CreateDirectory(stagingRoot);

            string stagedObj = SafeOutputPath(
                stagingRoot,
                relativeObj);

            Directory.CreateDirectory(
                Path.GetDirectoryName(stagedObj)!);

            using (var outputStream = new FileStream(
                stagedObj,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None))
            using (var writer = new StreamWriter(
                outputStream,
                new UTF8Encoding(false)))
            {
                WriteStringBuilderWithCancellation(rewritten, writer, ct);
                writer.Flush();
            }

            stagedFiles.Add(targetObj, stagedObj);

            foreach (string mtlRef in mtlRefs)
            {
                ct.ThrowIfCancellationRequested();

                if (!TryResolve(
                        root,
                        Path.GetDirectoryName(source)!,
                        mtlRef,
                        out string mtlSource) ||
                    !File.Exists(mtlSource))
                {
                    AddWarning(warnings, 
                        $"MTL dependency missing or outside project root: {mtlRef}");

                    continue;
                }

                if (new FileInfo(mtlSource).Length > MaxMtlFileSize)
                {
                    AddWarning(warnings, $"MTL dependency exceeds the {MaxMtlFileSize / (1024 * 1024)} MiB safety limit: {mtlRef}");
                    continue;
                }

                string relativeMtl = Path.GetRelativePath(
                    root,
                    mtlSource);

                string targetMtl = SafeOutputPath(
                    output,
                    relativeMtl);

                string stagedMtl = SafeOutputPath(
                    stagingRoot,
                    relativeMtl);

                if (SamePath(targetMtl, targetObj))
                    throw new InvalidOperationException(
                        $"MTL dependency conflicts with the prepared OBJ: {mtlRef}");

                if (!stagedFiles.ContainsKey(targetMtl))
                {
                    Directory.CreateDirectory(
                        Path.GetDirectoryName(stagedMtl)!);

                    CopyFileWithCancellation(mtlSource, stagedMtl, ct);

                    stagedFiles.Add(targetMtl, stagedMtl);
                }

                string mtlText = File.ReadAllText(mtlSource);

                foreach (string textureRef in ExtractMapPaths(mtlText))
                {
                    ct.ThrowIfCancellationRequested();

                    if (!TryResolve(
                            root,
                            Path.GetDirectoryName(mtlSource)!,
                            textureRef,
                            out string textureSource) ||
                        !File.Exists(textureSource))
                    {
                        AddWarning(warnings, 
                            $"Texture dependency missing or outside project root: {textureRef} (MTL: {mtlRef})");

                        continue;
                    }

                    if (new FileInfo(textureSource).Length > MaxDependencyFileSize)
                    {
                        AddWarning(warnings, $"Texture dependency exceeds the {MaxDependencyFileSize / (1024 * 1024)} MiB safety limit: {textureRef}");
                        continue;
                    }

                    string relativeTexture = Path.GetRelativePath(
                        root,
                        textureSource);

                    string targetTexture = SafeOutputPath(
                        output,
                        relativeTexture);

                    string stagedTexture = SafeOutputPath(
                        stagingRoot,
                        relativeTexture);

                    if (SamePath(targetTexture, targetObj))
                        throw new InvalidOperationException(
                            $"Texture dependency conflicts with the prepared OBJ: {textureRef}");

                    if (!stagedFiles.ContainsKey(targetTexture))
                    {
                        Directory.CreateDirectory(
                            Path.GetDirectoryName(stagedTexture)!);

                        CopyFileWithCancellation(textureSource, stagedTexture, ct);

                        stagedFiles.Add(
                            targetTexture,
                            stagedTexture);
                    }
                }
            }

            // Verify all destinations before committing.
            foreach (string destination in stagedFiles.Keys)
            {
                ct.ThrowIfCancellationRequested();

                if (File.Exists(destination) ||
                    Directory.Exists(destination))
                {
                    throw new IOException(
                        $"Preparation stopped because a destination already exists: {destination}");
                }

                EnsureNoOutputReparsePoints(
                    output,
                    destination);
            }

            // Commit staged files. Never overwrite existing files.
            foreach (var entry in stagedFiles)
            {
                ct.ThrowIfCancellationRequested();

                string destination = entry.Key;
                string stagedFile = entry.Value;

                Directory.CreateDirectory(
                    Path.GetDirectoryName(destination)!);

                EnsureNoOutputReparsePoints(
                    output,
                    destination);

                if (File.Exists(destination) ||
                    Directory.Exists(destination))
                {
                    throw new IOException(
                        $"Destination appeared during preparation: {destination}");
                }

                File.Move(stagedFile, destination);

                committedFiles.Add(destination);
            }

            copied = Math.Max(
                0,
                stagedFiles.Count - 1);
        }
        catch
        {
            // Roll back only files committed by this operation.
            foreach (string committed in committedFiles.AsEnumerable().Reverse())
            {
                try
                {
                    if (File.Exists(committed))
                        File.Delete(committed);
                }
                catch
                {
                    // Do not hide the original preparation error.
                }
            }

            throw;
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingRoot))
                    FileSystemPathSafety.DeleteDirectoryTreeWithoutFollowingReparsePoints(
                    stagingRoot, "OBJ preparation staging cleanup");
            }
            catch
            {
                // Preserve the original operation result.
            }
        }

        if (invalid > 0)
        {
            AddWarning(warnings, 
                "Invalid faces were not converted. They are preserved as comments in the output OBJ, not as active geometry.");
        }

        AddWarning(warnings, 
            "Fan triangulation can produce incorrect results for concave, non-planar or self-intersecting polygons. Visually validate prepared models.");

        string message = invalid == 0
            ? "OBJ triangulation and dependency copying completed."
            : "OBJ preparation completed with skipped invalid faces.";

        return new ObjPreparationResult(
            source,
            targetObj,
            true,
            triangles,
            invalid,
            copied,
            warnings,
            message);
    }

    private static bool ValidCorner(
        string corner,
        int vCount,
        int vtCount,
        int vnCount,
        HashSet<int> validV,
        HashSet<int> validVt,
        HashSet<int> validVn)
    {
        string[] parts = corner.Split('/');

        if (parts.Length is < 1 or > 3)
            return false;

        if (!Resolve(parts[0], vCount, validV))
            return false;

        if (parts.Length == 1)
            return true;

        if (parts.Length == 2)
        {
            // v/vt requires a valid texture coordinate.
            return parts[1].Length > 0 &&
                   Resolve(parts[1], vtCount, validVt);
        }

        // v//vn or v/vt/vn
        if (parts[1].Length == 0 && parts[2].Length == 0)
            return false;

        if (parts[1].Length > 0 &&
            !Resolve(parts[1], vtCount, validVt))
        {
            return false;
        }

        if (parts[2].Length > 0 &&
            !Resolve(parts[2], vnCount, validVn))
        {
            return false;
        }

        return true;
    }

    private static bool Resolve(
        string value,
        int count,
        HashSet<int> valid)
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

        int resolved = index > 0
            ? index
            : count + index + 1;

        return resolved >= 1 &&
               resolved <= count &&
               valid.Contains(resolved);
    }

    private static void AddWarning(List<string> warnings, string message)
    {
        if (warnings.Count < MaxWarnings)
            warnings.Add(message);
    }

    private static bool Number(string value)
    {
        return double.TryParse(
                   value,
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out double number) &&
               double.IsFinite(number);
    }

    private static void CopyFileWithCancellation(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        const int bufferSize = 128 * 1024;
        byte[] buffer = new byte[bufferSize];

        using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize, FileOptions.SequentialScan);
        using var destination = new FileStream(
            destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize, FileOptions.SequentialScan);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = source.Read(buffer, 0, buffer.Length);
            if (read == 0)
                break;
            destination.Write(buffer, 0, read);
        }

        cancellationToken.ThrowIfCancellationRequested();
        destination.Flush();
    }

    private static void WriteStringBuilderWithCancellation(
        StringBuilder content,
        StreamWriter writer,
        CancellationToken cancellationToken)
    {
        const int chunkSize = 64 * 1024;
        char[] buffer = new char[chunkSize];

        for (int offset = 0; offset < content.Length; offset += chunkSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(chunkSize, content.Length - offset);
            content.CopyTo(offset, buffer, 0, count);
            writer.Write(buffer, 0, count);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static IEnumerable<string> ExtractMapPaths(string text)
    {
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Split('#')[0].Trim();

            if (line.Length == 0)
                continue;

            MatchCollection matches = Regex.Matches(
                line,
                "\"([^\"]*)\"|(\\S+)");

            if (matches.Count < 2)
                continue;

            string command = matches[0].Groups[2].Value;

            bool isMapDirective =
                command.StartsWith(
                    "map_",
                    StringComparison.OrdinalIgnoreCase) ||
                command.Equals(
                    "bump",
                    StringComparison.OrdinalIgnoreCase) ||
                command.Equals(
                    "disp",
                    StringComparison.OrdinalIgnoreCase) ||
                command.Equals(
                    "decal",
                    StringComparison.OrdinalIgnoreCase) ||
                command.Equals(
                    "refl",
                    StringComparison.OrdinalIgnoreCase) ||
                command.Equals(
                    "norm",
                    StringComparison.OrdinalIgnoreCase);

            if (!isMapDirective)
                continue;

            var tokens = new List<string>();

            for (int i = 1; i < matches.Count; i++)
            {
                Match match = matches[i];

                tokens.Add(
                    match.Groups[1].Success
                        ? match.Groups[1].Value
                        : match.Groups[2].Value);
            }

            int index = 0;

            while (index < tokens.Count &&
                   tokens[index].StartsWith("-", StringComparison.Ordinal))
            {
                string option = tokens[index].ToLowerInvariant();
                index++;

                int fixedArguments = option switch
                {
                    "-mm" => 2,
                    "-turb" => 3,

                    "-bm" or "-boost" or "-texres" or
                    "-clamp" or "-blendu" or "-blendv" or
                    "-cc" or "-imfchan" or "-type" => 1,

                    "-halo" => 0,

                    "-o" or "-s" or "-t" => -1,

                    _ => -2
                };

                if (fixedArguments == -2)
                {
                    // Unknown option syntax: do not guess the filename.
                    index = tokens.Count;
                    break;
                }

                if (fixedArguments == -1)
                {
                    int consumed = 0;

                    while (index < tokens.Count &&
                           consumed < 3 &&
                           double.TryParse(
                               tokens[index],
                               NumberStyles.Float,
                               CultureInfo.InvariantCulture,
                               out double value) &&
                           double.IsFinite(value))
                    {
                        index++;
                        consumed++;
                    }

                    if (consumed == 0)
                    {
                        index = tokens.Count;
                        break;
                    }
                }
                else
                {
                    if (tokens.Count - index < fixedArguments)
                    {
                        index = tokens.Count;
                        break;
                    }

                    index += fixedArguments;
                }
            }

            if (index >= tokens.Count)
                continue;

            string path = string.Join(
                " ",
                tokens.Skip(index)).Trim();

            if (path.Length > 0)
                yield return path;
        }
    }

    private static bool TryResolve(
        string root,
        string baseDir,
        string relative,
        out string full)
    {
        full = string.Empty;

        try
        {
            if (Path.IsPathRooted(relative))
                return false;

            string candidate = Path.GetFullPath(
                Path.Combine(baseDir, relative));

            if (!IsWithin(root, candidate))
                return false;

            if (File.Exists(candidate) &&
                (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            string? directory = Path.GetDirectoryName(candidate);

            while (!string.IsNullOrEmpty(directory) &&
                   IsWithin(root, directory))
            {
                if (Directory.Exists(directory) &&
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }

                if (SamePath(directory, root))
                    break;

                directory = Path.GetDirectoryName(directory);
            }

            full = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string SafeOutputPath(
        string output,
        string relative)
    {
        string path = Path.GetFullPath(
            Path.Combine(output, relative));

        if (!IsWithin(output, path))
        {
            throw new InvalidOperationException(
                "Output dependency path escapes the preparation folder.");
        }

        return path;
    }

    private static bool IsWithin(
        string root,
        string path)
    {
        string fullRoot = Path.GetFullPath(root);
        string fullPath = Path.GetFullPath(path);

        string relative = Path.GetRelativePath(
            fullRoot,
            fullPath);

        return relative == "." ||
               (!Path.IsPathRooted(relative) &&
                relative != ".." &&
                !relative.StartsWith(
                    ".." + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal) &&
                !relative.StartsWith(
                    ".." + Path.AltDirectorySeparatorChar,
                    StringComparison.Ordinal));
    }

    private static bool PathsOverlap(
        string first,
        string second)
    {
        return IsWithin(first, second) ||
               IsWithin(second, first);
    }

    private static void EnsureNoOutputReparsePoints(
        string outputRoot,
        string target)
    {
        string root = Path.GetFullPath(outputRoot);

        string? current = Path.GetDirectoryName(
            Path.GetFullPath(target));

        while (!string.IsNullOrEmpty(current) &&
               IsWithin(root, current))
        {
            if (Directory.Exists(current) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(
                    $"Output path contains a symbolic-link directory: {current}");
            }

            if (SamePath(current, root))
                break;

            current = Path.GetDirectoryName(current);
        }
    }

    private static bool SamePath(string first, string second)
    {
        return string.Equals(
            Path.GetFullPath(first),
            Path.GetFullPath(second),
            StringComparison.OrdinalIgnoreCase);
    }
}