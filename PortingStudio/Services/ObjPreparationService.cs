
using System.Collections;
using System.Globalization;
using System.Text;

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
    private const long MaximumObjBytes = 256L * 1024 * 1024;
    private const int MaximumLineLength = 1_000_000;
    private const int MaximumMtlInspectionLines = 500_000;
    private const int MaximumLines = 5_000_000;
    private const int MaximumDeclarations = 2_000_000;
    private const int MaximumFaces = 2_000_000;
    private const int MaximumFaceCorners = 256;
    private const int MaximumMaterialLibraries = 4096;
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

        if (!File.Exists(source))
            throw new FileNotFoundException(
                "OBJ source file was not found.",
                source);
        if (!IsWithin(root, source))
            throw new InvalidOperationException(
                "The OBJ source is outside the selected project directory.");

        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(
                "The project root cannot be a symbolic link.");

        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(
                "Symbolic-link OBJ sources are not accepted.");

        if (PathsOverlap(root, output))
            throw new InvalidOperationException(
                "Choose an output folder completely separate from the original project directory.");

        Directory.CreateDirectory(output);

        if ((File.GetAttributes(output) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(
                "Choose a regular output directory, not a symbolic link.");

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
        int facesSeen = 0;
        int vertexColorVertices = 0;

        var validVertices = new HashSet<int>();
        var vertexPositions = new List<(double X, double Y, double Z)>();
        var validUvs = new HashSet<int>();
        var validNormals = new HashSet<int>();

        var warnings = new WarningCollector();

        var mtlRefs = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        var usedMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var definedMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var rewritten = new StringBuilder();

        // Validate and parse through one read-shared handle so a source file cannot
        // grow or be replaced after a separate FileInfo length check.
        using (var sourceStream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var sourceReader = new StreamReader(
            sourceStream, detectEncodingFromByteOrderMarks: true))
        {
            if (sourceStream.Length > MaximumObjBytes)
                throw new InvalidDataException("OBJ file exceeds the 256 MB preparation limit.");

            string? raw;
            while ((raw = sourceReader.ReadLine()) is not null)
            {
                ct.ThrowIfCancellationRequested();

            lineNo++;
            if (lineNo > MaximumLines)
                throw new InvalidDataException("OBJ exceeds the 5,000,000-line preparation limit.");

            if (raw.Length > MaximumLineLength)
                throw new InvalidDataException($"OBJ line {lineNo} exceeds the 1,000,000-character preparation limit.");

            string trimmed = raw.Trim();
            string noComment = StripComment(trimmed).Trim();
            string[] tokens;

            try
            {
                tokens = Tokenize(noComment);
            }
            catch (InvalidDataException ex)
            {
                warnings.Add($"Line {lineNo}: {ex.Message} The line was preserved as a comment.");
                rewritten.AppendLine($"# PORTING STUDIO: skipped malformed quoted line {lineNo}: {raw}");
                continue;
            }

            if (tokens.Length == 0)
            {
                rewritten.AppendLine(raw);
                continue;
            }

            switch (tokens[0])
            {
                case "v":
                    if (vertices >= MaximumDeclarations)
                        throw new InvalidDataException("OBJ exceeds the 2,000,000 vertex-declaration preparation limit.");
                    vertices++;
                    if (tokens.Length >= 7)
                        vertexColorVertices++;

                    if (tokens.Length >= 4 &&
                        tokens.Skip(1).All(Number))
                    {
                        validVertices.Add(vertices);
                        vertexPositions.Add((
                            double.Parse(tokens[1], CultureInfo.InvariantCulture),
                            double.Parse(tokens[2], CultureInfo.InvariantCulture),
                            double.Parse(tokens[3], CultureInfo.InvariantCulture)));
                    }
                    else
                    {
                        vertexPositions.Add((double.NaN, double.NaN, double.NaN));
                        warnings.Add(
                            $"Line {lineNo}: invalid vertex declaration. Faces referencing it will be rejected.");
                    }

                    break;

                case "vt":
                    if (uvs >= MaximumDeclarations)
                        throw new InvalidDataException("OBJ exceeds the 2,000,000 texture-coordinate declaration preparation limit.");
                    uvs++;

                    if (tokens.Length is >= 2 and <= 4 &&
                        tokens.Skip(1).All(Number))
                    {
                        validUvs.Add(uvs);
                    }
                    else
                    {
                        warnings.Add(
                            $"Line {lineNo}: invalid UV declaration. Faces referencing it will be rejected.");
                    }

                    break;

                case "vn":
                    if (normals >= MaximumDeclarations)
                        throw new InvalidDataException("OBJ exceeds the 2,000,000 normal declaration preparation limit.");
                    normals++;

                    if (tokens.Length == 4 &&
                        Number(tokens[1]) &&
                        Number(tokens[2]) &&
                        Number(tokens[3]))
                    {
                        validNormals.Add(normals);
                    }
                    else
                    {
                        warnings.Add(
                            $"Line {lineNo}: invalid normal declaration. Faces referencing it will be rejected.");
                    }

                    break;

                case "usemtl":
                    if (tokens.Length < 2)
                        warnings.Add($"Line {lineNo}: usemtl declaration has no material name.");
                    else
                        usedMaterials.Add(string.Join(" ", tokens.Skip(1)));
                    break;

                case "mtllib":
                    if (tokens.Length < 2)
                    {
                        warnings.Add(
                            $"Line {lineNo}: material library declaration has no filename.");
                    }
                    else
                    {
                        foreach (string reference in tokens.Skip(1))
                        {
                            mtlRefs.Add(reference);
                            if (mtlRefs.Count > MaximumMaterialLibraries)
                                throw new InvalidDataException("OBJ references more than 4,096 material libraries.");
                        }
                    }

                    break;

                case "f":
                    if (++facesSeen > MaximumFaces)
                        throw new InvalidDataException("OBJ exceeds the 2,000,000 face preparation limit.");

                    string[] face = tokens.Skip(1).ToArray();

                    if (face.Length > MaximumFaceCorners)
                    {
                        invalid++;
                        warnings.Add($"Line {lineNo}: face exceeds the 256-corner triangulation safety limit and was skipped.");
                        rewritten.AppendLine($"# PORTING STUDIO: skipped oversized face at source line {lineNo}: {raw}");
                        continue;
                    }

                    if (face.Length < 3 ||
                        face.Any(corner =>
                            !ValidCorner(
                                corner,
                                vertices,
                                uvs,
                                normals,
                                validVertices,
                                validUvs,
                                validNormals)))
                    {
                        invalid++;

                        warnings.Add(
                            $"Line {lineNo}: invalid face preserved as a comment.");

                        rewritten.AppendLine(
                            $"# PORTING STUDIO: skipped invalid face at source line {lineNo}: {raw}");
                    }
                    else
                    {
                        if (TryTriangulateFace(face, vertexPositions, out List<(int A, int B, int C)> triangulated, out bool rejectFace))
                        {
                            foreach (var triangle in triangulated)
                            {
                                rewritten.Append("f ")
                                    .Append(face[triangle.A]).Append(' ')
                                    .Append(face[triangle.B]).Append(' ')
                                    .AppendLine(face[triangle.C]);
                                triangles++;
                            }
                        }
                        else if (rejectFace)
                        {
                            invalid++;
                            warnings.Add($"Line {lineNo}: self-intersecting or degenerate polygon was skipped rather than emitted as invalid triangles.");
                            rewritten.AppendLine($"# PORTING STUDIO: skipped unsafe polygon at source line {lineNo}: {raw}");
                        }
                        else
                        {
                            warnings.Add($"Line {lineNo}: polygon could not be safely ear-clipped (possibly non-planar or degenerate); conservative fan triangulation was used.");
                            for (int i = 1; i < face.Length - 1; i++)
                            {
                                rewritten.Append("f ").Append(face[0]).Append(' ')
                                    .Append(face[i]).Append(' ').AppendLine(face[i + 1]);
                                triangles++;
                            }
                        }
                    }

                    continue;
            }

            rewritten.AppendLine(raw);
            }
        }

        if (vertexColorVertices > 0)
        {
            warnings.Add(
                $"Detected color data on {vertexColorVertices:N0} OBJ vertex/vertices. Vertex RGB/RGBA extensions are retained as source declarations but are not converted into target vertex-color data.");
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
                writer.Write(rewritten.ToString());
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
                    warnings.Add(
                        $"MTL dependency missing or outside project root: {mtlRef}");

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

                string mtlText;
                using (var mtlStream = new FileStream(
                    mtlSource, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (mtlStream.Length > 32L * 1024 * 1024)
                    {
                        warnings.Add($"MTL dependency exceeds the 32 MB material-inspection limit: {mtlRef}");
                        continue;
                    }

                    if (!stagedFiles.ContainsKey(targetMtl))
                    {
                        Directory.CreateDirectory(
                            Path.GetDirectoryName(stagedMtl)!);

                        using (var stagedMtlStream = new FileStream(
                            stagedMtl, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            mtlStream.CopyTo(stagedMtlStream);
                        }

                        stagedFiles.Add(targetMtl, stagedMtl);
                    }

                    mtlStream.Position = 0;
                    using var mtlTextReader = new StreamReader(
                        mtlStream, detectEncodingFromByteOrderMarks: true);
                    mtlText = mtlTextReader.ReadToEnd();
                }
                using (var mtlReader = new StringReader(mtlText))
                {
                    string? mtlLine;
                    int mtlLineNumber = 0;
                    while ((mtlLine = mtlReader.ReadLine()) != null)
                    {
                        mtlLineNumber++;
                        if (mtlLineNumber > MaximumMtlInspectionLines)
                        {
                            warnings.Add($"MTL dependency '{mtlRef}' exceeds the {MaximumMtlInspectionLines:N0}-line inspection limit.");
                            break;
                        }
                        if (mtlLine.Length > MaximumLineLength)
                        {
                            warnings.Add($"MTL dependency '{mtlRef}' line {mtlLineNumber} exceeds the line inspection limit.");
                            continue;
                        }

                        try
                        {
                            string[] mtlTokens = Tokenize(StripComment(mtlLine).Trim());
                            if (mtlTokens.Length >= 2 &&
                                mtlTokens[0].Equals("newmtl", StringComparison.OrdinalIgnoreCase))
                                definedMaterials.Add(string.Join(" ", mtlTokens.Skip(1)));
                        }
                        catch (InvalidDataException ex)
                        {
                            warnings.Add($"MTL dependency '{mtlRef}' line {mtlLineNumber} could not be parsed: {ex.Message}");
                        }
                    }
                }

                foreach (string textureRef in ExtractMapPaths(mtlText, warnings, mtlRef, ct))
                {
                    ct.ThrowIfCancellationRequested();

                    if (!TryResolve(
                            root,
                            Path.GetDirectoryName(mtlSource)!,
                            textureRef,
                            out string textureSource) ||
                        !File.Exists(textureSource))
                    {
                        warnings.Add(
                            $"Texture dependency missing or outside project root: {textureRef} (MTL: {mtlRef})");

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

                        File.Copy(
                            textureSource,
                            stagedTexture,
                            false);

                        stagedFiles.Add(
                            targetTexture,
                            stagedTexture);
                    }
                }
            }

            foreach (string usedMaterial in usedMaterials)
            {
                if (!definedMaterials.Contains(usedMaterial))
                    warnings.Add($"OBJ references material '{usedMaterial}', but no copied MTL library defines that material.");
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
                    Directory.Delete(stagingRoot, true);
            }
            catch
            {
                // Preserve the original operation result.
            }
        }

        if (invalid > 0)
        {
            warnings.Add(
                "Invalid faces were not converted. They are preserved as comments in the output OBJ, not as active geometry.");
        }

        if (warnings.Any(w => w.Contains("conservative fan triangulation", StringComparison.OrdinalIgnoreCase)))
            warnings.Add("At least one polygon used fallback fan triangulation. Inspect those faces in a 3D viewer before downstream conversion.");

        string message = invalid == 0
            ? "OBJ triangulation and dependency copying completed."
            : "OBJ preparation completed with skipped invalid faces.";

        warnings.Complete();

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

    internal static bool TryTriangulateFace(
        string[] corners,
        List<(double X, double Y, double Z)> vertices,
        out List<(int A, int B, int C)> triangles,
        out bool rejectFace)
    {
        triangles = new List<(int A, int B, int C)>();
        rejectFace = false;
        var points3 = new List<(double X, double Y, double Z)>();
        foreach (string corner in corners)
        {
            string indexText = corner.Split('/')[0];
            if (!int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rawIndex) || rawIndex == 0)
                return false;
            int index = rawIndex > 0 ? rawIndex - 1 : vertices.Count + rawIndex;
            if (index < 0 || index >= vertices.Count) return false;
            points3.Add(vertices[index]);
        }

        if (points3.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)))
            return false;

        // Newell normal selects the most stable 2D projection plane. Translate
        // to the first vertex first to reduce cancellation for large world coordinates.
        var origin = points3[0];
        double nx = 0, ny = 0, nz = 0;
        for (int i = 0; i < points3.Count; i++)
        {
            var a = points3[i];
            var b = points3[(i + 1) % points3.Count];
            double ax = a.X - origin.X, ay = a.Y - origin.Y, az = a.Z - origin.Z;
            double bx = b.X - origin.X, by = b.Y - origin.Y, bz = b.Z - origin.Z;
            nx += ay * bz - az * by;
            ny += az * bx - ax * bz;
            nz += ax * by - ay * bx;
        }
        double scale = Math.Max(1e-12, points3.Max(p =>
            Math.Sqrt(Math.Pow(p.X - origin.X, 2) + Math.Pow(p.Y - origin.Y, 2) + Math.Pow(p.Z - origin.Z, 2))));
        double normalLength = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (!double.IsFinite(normalLength) || normalLength < scale * scale * 1e-12) { rejectFace = true; return false; }
        nx /= normalLength; ny /= normalLength; nz /= normalLength;

        if (points3.Any(p => Math.Abs((p.X - origin.X) * nx + (p.Y - origin.Y) * ny + (p.Z - origin.Z) * nz) > scale * 1e-5))
        {
            rejectFace = true;
            return false;
        }

        int dropAxis = Math.Abs(nx) >= Math.Abs(ny) && Math.Abs(nx) >= Math.Abs(nz) ? 0 :
            Math.Abs(ny) >= Math.Abs(nz) ? 1 : 2;
        var projected = points3.Select(p => dropAxis switch
        {
            0 => (X: p.Y - origin.Y, Y: p.Z - origin.Z),
            1 => (X: p.X - origin.X, Y: p.Z - origin.Z),
            _ => (X: p.X - origin.X, Y: p.Y - origin.Y)
        }).ToList();

        double epsilon = scale * scale * 1e-12;
        double linearEpsilon = scale * 1e-12;
        for (int i = 0; i < projected.Count; i++)
        {
            var a = projected[i];
            var b = projected[(i + 1) % projected.Count];
            if (DistanceSquared(a, b) <= linearEpsilon * linearEpsilon) { rejectFace = true; return false; }
            for (int j = i + 1; j < projected.Count; j++)
            {
                int nextI = (i + 1) % projected.Count;
                int nextJ = (j + 1) % projected.Count;
                if (i == j || nextI == j || nextJ == i) continue;
                if (SegmentsIntersect(a, b, projected[j], projected[nextJ], epsilon, linearEpsilon))
                {
                    rejectFace = true;
                    return false;
                }
            }
        }

        double area2 = 0;
        for (int i = 0; i < projected.Count; i++)
        {
            var a = projected[i]; var b = projected[(i + 1) % projected.Count];
            area2 += a.X * b.Y - b.X * a.Y;
        }
        if (Math.Abs(area2) <= epsilon) { rejectFace = true; return false; }
        double orientation = Math.Sign(area2);

        // Drop strictly intermediate collinear corners before clipping. They
        // do not change the polygon boundary and otherwise can block every
        // valid ear because the point-in-triangle test is intentionally inclusive.
        var remaining = Enumerable.Range(0, corners.Length).ToList();
        bool removedCollinear;
        do
        {
            removedCollinear = false;
            if (remaining.Count <= 3)
                break;

            for (int i = 0; i < remaining.Count; i++)
            {
                int previous = remaining[(i - 1 + remaining.Count) % remaining.Count];
                int current = remaining[i];
                int next = remaining[(i + 1) % remaining.Count];
                var a = projected[previous];
                var b = projected[current];
                var c = projected[next];

                double abX = b.X - a.X, abY = b.Y - a.Y;
                double bcX = c.X - b.X, bcY = c.Y - b.Y;
                double cross = abX * bcY - abY * bcX;
                double dot = abX * bcX + abY * bcY;

                if (Math.Abs(cross) <= epsilon && dot >= -linearEpsilon * linearEpsilon)
                {
                    remaining.RemoveAt(i);
                    removedCollinear = true;
                    break;
                }
            }
        }
        while (removedCollinear);

        if (remaining.Count < 3)
        {
            rejectFace = true;
            return false;
        }

        int expectedTriangleCount = remaining.Count - 2;
        int guard = corners.Length * corners.Length;
        while (remaining.Count > 3 && guard-- > 0)
        {
            bool clipped = false;
            for (int i = 0; i < remaining.Count; i++)
            {
                int previous = remaining[(i - 1 + remaining.Count) % remaining.Count];
                int current = remaining[i];
                int next = remaining[(i + 1) % remaining.Count];
                var a = projected[previous]; var b = projected[current]; var d = projected[next];
                double cross = (b.X - a.X) * (d.Y - b.Y) - (b.Y - a.Y) * (d.X - b.X);
                if (cross * orientation <= epsilon) continue;

                bool containsOther = false;
                foreach (int candidate in remaining)
                {
                    if (candidate == previous || candidate == current || candidate == next) continue;
                    if (PointInTriangle(projected[candidate], a, b, d, orientation, epsilon))
                    { containsOther = true; break; }
                }
                if (containsOther) continue;

                triangles.Add((previous, current, next));
                remaining.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped) { triangles.Clear(); rejectFace = true; return false; }
        }

        if (remaining.Count != 3) { triangles.Clear(); rejectFace = true; return false; }
        var finalA = projected[remaining[0]];
        var finalB = projected[remaining[1]];
        var finalC = projected[remaining[2]];
        double finalCross = (finalB.X - finalA.X) * (finalC.Y - finalB.Y) -
            (finalB.Y - finalA.Y) * (finalC.X - finalB.X);
        if (finalCross * orientation <= epsilon) { triangles.Clear(); rejectFace = true; return false; }
        triangles.Add((remaining[0], remaining[1], remaining[2]));
        return triangles.Count == expectedTriangleCount;
    }

    private static double DistanceSquared((double X, double Y) a, (double X, double Y) b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    private static bool SegmentsIntersect(
        (double X, double Y) a, (double X, double Y) b,
        (double X, double Y) c, (double X, double Y) d,
        double epsilon, double linearEpsilon)
    {
        static double Cross((double X, double Y) p, (double X, double Y) q, (double X, double Y) r) =>
            (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
        static bool OnSegment((double X, double Y) p, (double X, double Y) q, (double X, double Y) r, double e) =>
            q.X >= Math.Min(p.X, r.X) - e && q.X <= Math.Max(p.X, r.X) + e &&
            q.Y >= Math.Min(p.Y, r.Y) - e && q.Y <= Math.Max(p.Y, r.Y) + e;

        double abC = Cross(a, b, c), abD = Cross(a, b, d);
        double cdA = Cross(c, d, a), cdB = Cross(c, d, b);
        if (((abC > epsilon && abD < -epsilon) || (abC < -epsilon && abD > epsilon)) &&
            ((cdA > epsilon && cdB < -epsilon) || (cdA < -epsilon && cdB > epsilon)))
            return true;
        return Math.Abs(abC) <= epsilon && OnSegment(a, c, b, linearEpsilon) ||
               Math.Abs(abD) <= epsilon && OnSegment(a, d, b, linearEpsilon) ||
               Math.Abs(cdA) <= epsilon && OnSegment(c, a, d, linearEpsilon) ||
               Math.Abs(cdB) <= epsilon && OnSegment(c, b, d, linearEpsilon);
    }

    private static bool PointInTriangle(
        (double X, double Y) p, (double X, double Y) a,
        (double X, double Y) b, (double X, double Y) c, double orientation, double epsilon)
    {
        double ab = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
        double bc = (c.X - b.X) * (p.Y - b.Y) - (c.Y - b.Y) * (p.X - b.X);
        double ca = (a.X - c.X) * (p.Y - c.Y) - (a.Y - c.Y) * (p.X - c.X);
        return ab * orientation >= -epsilon && bc * orientation >= -epsilon && ca * orientation >= -epsilon;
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

        // v//vn or v/vt/vn; the normal component must be present
        // when the third slash-separated field is supplied.
        if (parts[2].Length == 0)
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

    private static bool Number(string value)
    {
        return double.TryParse(
                   value,
                   NumberStyles.Float,
                   CultureInfo.InvariantCulture,
                   out double number) &&
               double.IsFinite(number);
    }

    private static IEnumerable<string> ExtractMapPaths(
        string text,
        ICollection<string> warnings,
        string mtlReference,
        CancellationToken cancellationToken)
    {
        using var reader = new StringReader(text);
        string? raw;
        while ((raw = reader.ReadLine()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string line = StripComment(raw).Trim();

            if (line.Length == 0)
                continue;

            string[] parsed;
            try
            {
                parsed = Tokenize(line);
            }
            catch (InvalidDataException ex)
            {
                warnings.Add($"MTL dependency '{mtlReference}' contains a malformed quoted map line: {ex.Message}");
                continue;
            }

            if (parsed.Length < 2)
                continue;

            string command = parsed[0];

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

            var tokens = parsed.Skip(1).ToList();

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

    private static string StripComment(string line)
    {
        bool insideQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"' && !IsEscaped(line, i))
                insideQuotes = !insideQuotes;
            else if (line[i] == '#' && !insideQuotes)
                return line[..i];
        }

        return line;
    }

    private static bool IsEscaped(string value, int index)
    {
        int backslashes = 0;
        for (int i = index - 1; i >= 0 && value[i] == '\\'; i--)
            backslashes++;
        return (backslashes & 1) != 0;
    }

    private static string[] Tokenize(string line)
    {
        var tokens = new List<string>();
        var token = new StringBuilder();
        bool inQuotes = false;
        bool tokenStarted = false;

        for (int i = 0; i < line.Length; i++)
        {
            char current = line[i];
            if (current == '"' && !IsEscaped(line, i))
            {
                inQuotes = !inQuotes;
                tokenStarted = true;
                continue;
            }

            if (current == '"' && inQuotes && IsEscaped(line, i))
            {
                token.Length--;
                token.Append('"');
                tokenStarted = true;
                continue;
            }

            if (char.IsWhiteSpace(current) && !inQuotes)
            {
                if (tokenStarted)
                {
                    tokens.Add(token.ToString());
                    token.Clear();
                    tokenStarted = false;
                }
                continue;
            }

            token.Append(current);
            tokenStarted = true;
        }

        if (inQuotes)
            throw new InvalidDataException("An unterminated quoted value was found.");

        if (tokenStarted)
            tokens.Add(token.ToString());

        return tokens.ToArray();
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
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(
            Path.GetFullPath(first),
            Path.GetFullPath(second),
            comparison);
    }

    private sealed class WarningCollector : ICollection<string>, IReadOnlyList<string>
    {
        private const int MaximumStoredWarnings = 10_000;
        private readonly List<string> _items = new();
        private int _omitted;

        public int Count => _items.Count;
        public bool IsReadOnly => false;
        public string this[int index] => _items[index];

        public void Add(string item)
        {
            if (_items.Count < MaximumStoredWarnings - 1)
                _items.Add(item);
            else
                _omitted++;
        }

        public void Complete()
        {
            if (_omitted > 0)
                _items.Add($"Additional warnings omitted: {_omitted:N0} more warning(s) were generated.");
        }

        public void Clear() => _items.Clear();
        public bool Contains(string item) => _items.Contains(item);
        public void CopyTo(string[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);
        public bool Remove(string item) => _items.Remove(item);
        public IEnumerator<string> GetEnumerator() => _items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}