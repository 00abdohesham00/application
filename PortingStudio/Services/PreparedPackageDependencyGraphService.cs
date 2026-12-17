using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageDependencyNode(
    string RelativePath,
    string Kind,
    long SizeBytes);

public sealed record PreparedPackageDependencyEdge(
    string SourcePath,
    string Relationship,
    string Reference,
    string? ResolvedTargetPath,
    bool Resolved);

public sealed record PreparedPackageDependencyGraph(
    string Schema,
    DateTimeOffset GeneratedUtc,
    string PackageRootName,
    bool IsDependencyClosed,
    int UnresolvedReferenceCount,
    IReadOnlyList<PreparedPackageDependencyNode> Nodes,
    IReadOnlyList<PreparedPackageDependencyEdge> Edges,
    IReadOnlyList<string> Warnings,
    string? MaterialShaderPlanRelativePath = null,
    int MaterialsPlanned = 0,
    int MaterialsRequiringManualReview = 0);

public sealed record PreparedPackageDependencyGraphResult(
    string OutputPath,
    int FilesInventoried,
    int ModelsAnalyzed,
    int MaterialLibrariesAnalyzed,
    int EdgesAnalyzed,
    int UnresolvedReferences,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Builds a read-only semantic dependency graph for a prepared OBJ/MTL package.
/// It validates OBJ-to-MTL and MTL-to-texture references against the final package
/// tree; it does not certify target-console compatibility.
/// </summary>
public sealed class PreparedPackageDependencyGraphService
{
    private const int MaximumPackageFiles = 100_000;
    private const int MaximumModels = 256;
    private const int MaximumMaterialLibraries = 256;
    private const long MaximumPackageBytes = 4L * 1024 * 1024 * 1024;
    private const long MaximumObjBytes = 512L * 1024 * 1024;
    private const int MaximumObjLines = 4_000_000;
    private const int MaximumObjLineLength = 8 * 1024 * 1024;
    private const int MaximumReferencesPerObj = 256;
    private const int MaximumWarnings = 10_000;
    private const int MaximumEdges = 1_000_000;

    public PreparedPackageDependencyGraphResult AnalyzeAndWrite(
        string packageRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");

        List<string> files = EnumerateFilesSafely(root, cancellationToken);
        if (files.Count > MaximumPackageFiles)
            throw new InvalidDataException($"Prepared package exceeds the {MaximumPackageFiles:N0}-file dependency-analysis limit.");

        long totalBytes = 0;
        var nodes = new List<PreparedPackageDependencyNode>(files.Count);
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long size = new FileInfo(file).Length;
            totalBytes = checked(totalBytes + size);
            if (totalBytes > MaximumPackageBytes)
                throw new InvalidDataException("Prepared package exceeds the 4 GiB dependency-analysis limit.");
            string relative = ToRelative(root, file);
            string extension = Path.GetExtension(file).ToLowerInvariant();
            nodes.Add(new(relative, extension.Length > 0 ? extension[1..] : "file", size));
        }

        var objFileList = new List<string>();
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetExtension(file).Equals(".obj", StringComparison.OrdinalIgnoreCase))
                objFileList.Add(file);
        }
        objFileList.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(
            ToRelative(root, left), ToRelative(root, right)));
        string[] objFiles = objFileList.ToArray();
        if (objFiles.Length == 0)
            throw new InvalidDataException("Prepared package contains no OBJ models to analyze.");
        if (objFiles.Length > MaximumModels)
            throw new InvalidDataException($"Prepared package contains more than {MaximumModels} OBJ models.");

        var edges = new List<PreparedPackageDependencyEdge>();
        var warnings = new List<string>();
        var materialLibraries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int unresolved = 0;

        foreach (string objPath in objFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relativeObj = ToRelative(root, objPath);
            if (new FileInfo(objPath).Length > MaximumObjBytes)
                throw new InvalidDataException($"OBJ exceeds the 512 MiB dependency-analysis limit: {relativeObj}");

            int lineNumber = 0;
            int references = 0;
            foreach (string raw in File.ReadLines(objPath))
            {
                cancellationToken.ThrowIfCancellationRequested();
                lineNumber++;
                if (lineNumber > MaximumObjLines)
                    throw new InvalidDataException($"OBJ exceeds the {MaximumObjLines:N0}-line dependency-analysis limit: {relativeObj}");
                if (raw.Length > MaximumObjLineLength)
                    throw new InvalidDataException($"OBJ line {lineNumber} exceeds the dependency-analysis line limit: {relativeObj}");

                if (!TryTokenizeObjLine(raw, out string[] tokens))
                {
                    if (ContainsDirective(raw, "mtllib"))
                    {
                        unresolved++;
                        AddWarning(warnings, $"{relativeObj}:{lineNumber}: malformed quoted mtllib reference could not be analyzed.");
                    }
                    continue;
                }
                if (tokens.Length == 0 ||
                    !tokens[0].Equals("mtllib", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (tokens.Length < 2)
                {
                    unresolved++;
                    AddWarning(warnings, $"{relativeObj}:{lineNumber}: mtllib declaration has no library path.");
                    continue;
                }

                foreach (string reference in tokens.Skip(1))
                {
                    if (++references > MaximumReferencesPerObj)
                        throw new InvalidDataException($"OBJ exceeds the {MaximumReferencesPerObj} material-reference limit: {relativeObj}");

                    if (TryResolve(root, Path.GetDirectoryName(objPath)!, reference,
                        out string resolvedPath, out string reason))
                    {
                        string relativeMtl = ToRelative(root, resolvedPath);
                        AddEdge(edges, new(relativeObj, "mtllib", reference, relativeMtl, true));
                        materialLibraries.TryAdd(relativeMtl, resolvedPath);
                    }
                    else
                    {
                        unresolved++;
                        AddEdge(edges, new(relativeObj, "mtllib", reference, null, false));
                        AddWarning(warnings, $"{relativeObj}:{lineNumber}: material library '{reference}' is unresolved: {reason}");
                    }
                }
            }
        }

        if (materialLibraries.Count > MaximumMaterialLibraries)
            throw new InvalidDataException($"Prepared package references more than {MaximumMaterialLibraries} material libraries.");

        var materialInspector = new MtlMaterialConversionService();
        var shaderPlanningMaterials = new List<ConvertedMaterialDescription>();
        foreach (var entry in materialLibraries.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            MaterialConversionResult material = materialInspector.Inspect(entry.Value, root, cancellationToken);
            foreach (string warning in material.Warnings)
                AddWarning(warnings, $"{entry.Key}: {warning}");

            IReadOnlyList<ConvertedMaterialDescription> descriptions =
                material.MaterialDescriptions ?? Array.Empty<ConvertedMaterialDescription>();
            // The dependency graph keeps the exact source MTL reference. The
            // shader plan instead receives package-relative paths for resolved
            // assets, so valid in-package references such as ../Textures/a.png
            // become portable paths without weakening the planner's traversal checks.
            shaderPlanningMaterials.AddRange(descriptions.Select(description =>
                CreateShaderPlanningDescription(root, description)));

            foreach (MaterialTextureReference texture in
                descriptions.SelectMany(description => description.Textures))
            {
                if (texture.Exists && !string.IsNullOrWhiteSpace(texture.ResolvedPath))
                {
                    string relativeTexture = ToRelative(root, texture.ResolvedPath);
                    AddEdge(edges, new(entry.Key, texture.Property, texture.RelativePath, relativeTexture, true));
                }
                else
                {
                    unresolved++;
                    AddEdge(edges, new(entry.Key, texture.Property, texture.RelativePath, null, false));
                    AddWarning(warnings, $"{entry.Key}: texture reference '{texture.RelativePath}' ({texture.Property}) is missing or was rejected.");
                }
            }
        }

        string outputDirectory = Path.Combine(root, "Xbox360-Preparation", "Dependencies");
        string outputPath = Path.Combine(outputDirectory, "dependency-graph.json");
        string shaderPlanPath = Path.Combine(outputDirectory, "material-shader-translation-plan.json");
        if (File.Exists(outputPath) || Directory.Exists(outputPath) ||
            File.Exists(shaderPlanPath) || Directory.Exists(shaderPlanPath))
            throw new IOException("Dependency and material-plan outputs already exist; use a fresh prepared package.");
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Dependency graph output directory");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Dependency graph output directory");

        MaterialShaderTranslationPlanResult shaderPlan =
            new MaterialShaderTranslationPlanner().CreateAndWrite(
                shaderPlanningMaterials, shaderPlanPath, cancellationToken);
        AddWarning(warnings,
            $"Material shader translation plan written to {Path.GetRelativePath(root, shaderPlan.OutputPath).Replace('\\', '/')} for {shaderPlan.Plan.MaterialsPlanned:N0} materials; this is planning metadata, not native shader bytecode.");

        var graph = new PreparedPackageDependencyGraph(
            "PortingStudio.PreparedPackageDependencyGraph.v1",
            DateTimeOffset.UtcNow,
            new DirectoryInfo(root).Name,
            unresolved == 0,
            unresolved,
            nodes,
            edges,
            warnings,
            Path.GetRelativePath(root, shaderPlan.OutputPath).Replace('\\', '/'),
            shaderPlan.Plan.MaterialsPlanned,
            shaderPlan.Plan.MaterialsRequiringManualReview);

        string temporaryPath = outputPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, graph, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, outputPath, overwrite: false);
        }
        catch
        {
            try { if (File.Exists(shaderPlan.OutputPath)) File.Delete(shaderPlan.OutputPath); } catch { }
            throw;
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
        }

        return new(outputPath, nodes.Count, objFiles.Length, materialLibraries.Count,
            edges.Count, unresolved, warnings);
    }

    private static List<string> EnumerateFilesSafely(string root, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"Prepared package contains a symbolic link or reparse point: {entry}");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                    continue;
                }
                if (files.Count >= MaximumPackageFiles)
                    throw new InvalidDataException($"Prepared package exceeds the {MaximumPackageFiles:N0}-file dependency-analysis limit.");
                files.Add(Path.GetFullPath(entry));
            }
        }
        return files.OrderBy(path => ToRelative(root, path), StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool TryResolve(
        string root,
        string baseDirectory,
        string reference,
        out string resolved,
        out string reason)
    {
        resolved = string.Empty;
        reason = "file does not exist";
        if (string.IsNullOrWhiteSpace(reference) || Path.IsPathRooted(reference))
        {
            reason = "empty or absolute paths are not allowed";
            return false;
        }

        try
        {
            string candidate = Path.GetFullPath(Path.Combine(baseDirectory, reference));
            if (!IsWithin(root, candidate))
            {
                reason = "path escapes the prepared package root";
                return false;
            }
            FileSystemPathSafety.RejectReparsePoints(candidate, "Package dependency");
            if (!File.Exists(candidate))
                return false;
            resolved = candidate;
            reason = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static bool TryTokenizeObjLine(string raw, out string[] tokens)
    {
        var values = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        bool hasToken = false;

        for (int i = 0; i < raw.Length; i++)
        {
            char ch = raw[i];
            if (ch == '"' )
            {
                quoted = !quoted;
                hasToken = true;
                continue;
            }
            if (ch == '#' && !quoted)
                break;
            if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (hasToken)
                {
                    values.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }
            if (ch == '\\' && quoted && i + 1 < raw.Length && raw[i + 1] == '"')
            {
                current.Append('"');
                i++;
                hasToken = true;
                continue;
            }
            current.Append(ch);
            hasToken = true;
        }

        if (quoted)
        {
            tokens = Array.Empty<string>();
            return false;
        }
        if (hasToken)
            values.Add(current.ToString());
        tokens = values.ToArray();
        return true;
    }

    private static bool ContainsDirective(string raw, string directive)
    {
        string trimmed = raw.TrimStart();
        return trimmed.StartsWith(directive + " ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith(directive + "\t", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return relative == "." ||
            (!Path.IsPathRooted(relative) &&
             relative != ".." &&
             !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
             !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static string ToRelative(string root, string path)
        => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static ConvertedMaterialDescription CreateShaderPlanningDescription(
        string packageRoot,
        ConvertedMaterialDescription material)
    {
        MaterialTextureReference[] textures = material.Textures.Select((texture, index) =>
        {
            string relativePath;
            string? resolvedPath = null;
            if (texture.Exists && !string.IsNullOrWhiteSpace(texture.ResolvedPath))
            {
                relativePath = ToRelative(packageRoot, texture.ResolvedPath);
                resolvedPath = relativePath;
            }
            else
            {
                string normalized = texture.RelativePath.Replace('\\\\', '/');
                bool safe = !string.IsNullOrWhiteSpace(normalized) &&
                    !normalized.StartsWith('/', StringComparison.Ordinal) &&
                    !normalized.Contains(':') && !normalized.Contains('\\0') &&
                    !normalized.Split('/').Any(part => part is "." or "..");
                relativePath = safe ? normalized : $"__unresolved__/texture_{index:D4}";
            }

            return texture with { RelativePath = relativePath, ResolvedPath = resolvedPath };
        }).ToArray();

        return material with { Textures = textures };
    }

    private static void AddEdge(
        List<PreparedPackageDependencyEdge> edges,
        PreparedPackageDependencyEdge edge)
    {
        if (edges.Count >= MaximumEdges)
            throw new InvalidDataException($"Dependency graph exceeds the {MaximumEdges:N0}-edge safety limit.");
        edges.Add(edge);
    }

    private static void AddWarning(List<string> warnings, string warning)
    {
        if (warnings.Count < MaximumWarnings)
            warnings.Add(warning);
        else if (warnings.Count == MaximumWarnings)
            warnings.Add("Additional dependency-graph warnings were omitted after reaching the safety limit.");
    }
}
