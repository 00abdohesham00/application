using System.Text.Json;

namespace PortingStudio.Services;

public sealed record PreparedPackageVertexStreamBatchVerificationResult(
    bool IsValid,
    int PackagesVerified,
    int FilesVerified,
    IReadOnlyList<string> Issues);

/// <summary>
/// Independently verifies the vertex-stream batch summary against its source PSMB
/// inputs and each per-model vertex-stream package. This checks intermediate
/// consistency only; it is not an Xbox 360 native-resource or hardware validator.
/// </summary>
public sealed class PreparedPackageVertexStreamBatchReportVerifier
{
    private const string ReportName = "vertex-stream-batch-report.json";
    private const string ExpectedSchema = "PortingStudio.PreparedPackageVertexStreamBatch.v1";
    private const long MaximumReportBytes = 16L * 1024 * 1024;
    private const int MaximumPackages = 256;

    public PreparedPackageVertexStreamBatchVerificationResult Verify(
        string packageRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(packageRoot);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Prepared package folder not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Prepared package root");

        string outputRoot = Path.Combine(root, "Xbox360-Preparation", "VertexStreams");
        string reportPath = Path.Combine(outputRoot, ReportName);
        if (!Directory.Exists(outputRoot) || !File.Exists(reportPath))
            return Invalid("Vertex-stream batch report or output directory is missing.");
        FileSystemPathSafety.RejectReparsePoints(outputRoot, "Vertex-stream batch output");
        FileSystemPathSafety.RejectReparsePoints(reportPath, "Vertex-stream batch report");

        PreparedPackageVertexStreamBatchReport? report;
        try
        {
            byte[] bytes;
            using (var stream = new FileStream(reportPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan))
            {
                if (stream.Length is <= 0 or > MaximumReportBytes)
                    return Invalid("Vertex-stream batch report is empty or exceeds the 16 MiB limit.");
                bytes = new byte[checked((int)stream.Length)];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1 || stream.Length != bytes.LongLength)
                    return Invalid("Vertex-stream batch report changed while being read.");
            }
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
            if (document.RootElement.ValueKind != JsonValueKind.Object || HasDuplicateProperties(document.RootElement))
                return Invalid("Vertex-stream batch report must be an object without duplicate property names.");
            report = document.RootElement.Deserialize<PreparedPackageVertexStreamBatchReport>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return Invalid($"Vertex-stream batch report could not be read: {ex.Message}");
        }

        if (report is null || report.Schema != ExpectedSchema || report.Items is null ||
            report.Limitations is null || report.Limitations.Count == 0 ||
            report.GeneratedUtc == default || report.ModelsDiscovered is < 1 or > MaximumPackages ||
            report.ModelsConverted != report.ModelsDiscovered || report.Items.Count != report.ModelsConverted ||
            report.TotalSubmeshes < 1 || report.TotalVertices < 3 || report.TotalTriangles < 1)
            return Invalid("Vertex-stream batch report schema, limitations, timestamp or summary counts are inconsistent.");

        string sourceRoot = Path.Combine(root, "Xbox360-Preparation", "IntermediateMeshes");
        if (!Directory.Exists(sourceRoot))
            return Invalid("The source intermediate-mesh directory is missing.");
        FileSystemPathSafety.RejectReparsePoints(sourceRoot, "Intermediate mesh source directory");

        var issues = new List<string>();
        var seenSources = new HashSet<string>(PathComparer());
        var seenOutputs = new HashSet<string>(PathComparer());
        int submeshes = 0, vertices = 0, triangles = 0, filesVerified = 0, packagesVerified = 0;
        foreach (PreparedPackageVertexStreamItem item in report.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item is null || !TryResolveRelative(sourceRoot, item.SourceRelativePath, out string sourcePath) ||
                !Path.GetExtension(sourcePath).Equals(".psmb", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(sourcePath) || !seenSources.Add(sourcePath))
            {
                AddIssue("A source PSMB path is missing, unsafe, duplicated or has an unsupported extension.");
                continue;
            }

            if (!TryResolveRelative(root, item.OutputRelativePath, out string outputDirectory) ||
                !IsWithin(outputRoot, outputDirectory) || !Directory.Exists(outputDirectory) ||
                !seenOutputs.Add(outputDirectory))
            {
                AddIssue("A vertex-stream output path is missing, unsafe, duplicated or outside the batch output directory.");
                continue;
            }

            try
            {
                FileSystemPathSafety.RejectReparsePoints(sourcePath, "Batch source PSMB");
                FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Vertex-stream package directory");
                Xbox360VertexStreamPackageVerificationReport verification =
                    new Xbox360VertexStreamPackageVerifier().VerifyAgainstSource(
                        outputDirectory, sourcePath, cancellationToken);
                if (!verification.IsValid)
                {
                    AddIssue($"{item.OutputRelativePath}: {string.Join("; ", verification.Issues.Take(16))}");
                    continue;
                }

                string manifestPath = Path.Combine(outputDirectory, Xbox360VertexStreamPackageWriter.ManifestFileName);
                using var manifestStream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                Xbox360VertexStreamManifest? manifest = JsonSerializer.Deserialize<Xbox360VertexStreamManifest>(manifestStream,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (manifest is null || manifest.SubmeshCount != item.Submeshes ||
                    manifest.VertexCount != item.Vertices || manifest.TriangleCount != item.Triangles ||
                    verification.SubmeshesVerified != item.Submeshes ||
                    verification.VerticesVerified != item.Vertices ||
                    verification.TrianglesVerified != item.Triangles ||
                    item.FilesVerified != verification.FilesVerified + 1 ||
                    !Path.GetFileName(sourcePath).Equals(manifest.SourceFileName, StringComparison.OrdinalIgnoreCase) ||
                    !ComputeSha256(sourcePath, cancellationToken).Equals(manifest.SourceSha256, StringComparison.OrdinalIgnoreCase))
                {
                    AddIssue($"{item.OutputRelativePath}: source PSMB identity/hash, geometry totals or verified-file count do not match the batch package manifest.");
                    continue;
                }

                submeshes = checked(submeshes + item.Submeshes);
                vertices = checked(vertices + item.Vertices);
                triangles = checked(triangles + item.Triangles);
                filesVerified = checked(filesVerified + item.FilesVerified);
                packagesVerified++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                JsonException or InvalidOperationException or ArgumentException or OverflowException)
            {
                AddIssue($"{item.OutputRelativePath}: {ex.Message}");
            }
        }

        if (submeshes != report.TotalSubmeshes || vertices != report.TotalVertices ||
            triangles != report.TotalTriangles || packagesVerified != report.ModelsConverted)
            AddIssue("Batch aggregate totals or verified package count do not reconcile with the per-model packages.");

        int discoveredManifests = CountPackageManifests(outputRoot, cancellationToken);
        if (discoveredManifests != report.ModelsConverted)
            AddIssue($"Batch report declares {report.ModelsConverted} packages but {discoveredManifests} package manifests were discovered.");

        return new PreparedPackageVertexStreamBatchVerificationResult(
            issues.Count == 0, packagesVerified, filesVerified, issues);

        void AddIssue(string issue)
        {
            if (issues.Count < 256) issues.Add(issue);
        }
    }

    private static PreparedPackageVertexStreamBatchVerificationResult Invalid(string issue) =>
        new(false, 0, 0, [issue]);

    private static string ComputeSha256(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static int CountPackageManifests(string root, CancellationToken cancellationToken)
    {
        int count = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileSystemPathSafety.RejectReparsePoints(entry, "Vertex-stream batch inventory entry");
                if (Directory.Exists(entry)) pending.Push(entry);
                else if (Path.GetFileName(entry).Equals(
                    Xbox360VertexStreamPackageWriter.ManifestFileName, StringComparison.OrdinalIgnoreCase))
                    count = checked(count + 1);
            }
        }
        return count;
    }

    private static bool TryResolveRelative(string root, string relative, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
            relative.Contains('\\') || relative.Split('/').Any(part => part is "" or "." or ".."))
            return false;
        string candidate = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsWithin(root, candidate)) return false;
        fullPath = candidate;
        return true;
    }

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static StringComparer PathComparer() =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static bool HasDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
                if (!names.Add(property.Name) || HasDuplicateProperties(property.Value)) return true;
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in element.EnumerateArray())
                if (HasDuplicateProperties(child)) return true;
        }
        return false;
    }
}
