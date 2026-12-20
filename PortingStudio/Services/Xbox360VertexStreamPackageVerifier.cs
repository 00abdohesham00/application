using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record Xbox360VertexStreamPackageVerificationReport(
    string PackageDirectory,
    bool IsValid,
    int FilesVerified,
    int SubmeshesVerified,
    int VerticesVerified,
    int TrianglesVerified,
    IReadOnlyList<string> Issues);

/// <summary>
/// Verifies the application-defined vertex-stream package manifest, payload
/// hashes, byte lengths, declared layouts, finite vertex values and index bounds.
/// It does not certify an Xbox 360 GPU declaration or native resource.
/// </summary>
public sealed class Xbox360VertexStreamPackageVerifier
{
    private const long MaximumManifestBytes = 16L * 1024 * 1024;
    private const int MaximumSubmeshes = 100_000;
    private const long MaximumPayloadBytes = 1024L * 1024 * 1024;
    private const int MaximumIssues = 1_000;
    private const int MaximumInventoryEntries = 200_000;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Verifies package integrity and independently compares every packed
    /// vertex attribute and index against the supplied source PSMB.
    /// </summary>
    public Xbox360VertexStreamPackageVerificationReport VerifyAgainstSource(
        string packageDirectory,
        string sourcePsmbPath,
        CancellationToken cancellationToken = default)
    {
        Xbox360VertexStreamPackageVerificationReport integrity = Verify(packageDirectory, cancellationToken);
        if (!integrity.IsValid)
            return integrity;

        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sourcePsmbPath);
            cancellationToken.ThrowIfCancellationRequested();
            string source = Path.GetFullPath(sourcePsmbPath);
            if (!File.Exists(source))
                throw new FileNotFoundException("The source PSMB file was not found.", source);
            FileSystemPathSafety.RejectReparsePoints(source, "Source PSMB");

            string manifestPath = Path.Combine(integrity.PackageDirectory, Xbox360VertexStreamPackageWriter.ManifestFileName);
            using var manifestStream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            Xbox360VertexStreamManifest? manifest = JsonSerializer.Deserialize<Xbox360VertexStreamManifest>(
                manifestStream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (manifest is null)
                throw new InvalidDataException("Vertex-stream package manifest could not be read.");
            string manifestHash = HashSourceStream(manifestStream, cancellationToken);

            using var sourceStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan);
            if (sourceStream.Length > 512L * 1024 * 1024)
                throw new InvalidDataException("The supplied source PSMB exceeds the supported 512 MiB reader limit.");
            string sourceHash = HashSourceStream(sourceStream, cancellationToken);
            if (!string.Equals(sourceHash, manifest.SourceSha256, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(source), manifest.SourceFileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Source PSMB identity/hash does not match the filename and SHA-256 recorded in the vertex-stream manifest.");

            IndexedMeshBufferDocument sourceDocument = new IndexedMeshBufferReader().Read(source, cancellationToken);
            if (manifest.SourcePsmbVersion != sourceDocument.Version)
                throw new InvalidDataException("The source PSMB version differs from the vertex-stream manifest.");
            Xbox360VertexStreamPackageWriter.ValidatePayloadsAgainstSource(
                integrity.PackageDirectory, sourceDocument, manifest.Submeshes, cancellationToken);

            string confirmedSourceHash = HashSourceStream(sourceStream, cancellationToken);
            if (!string.Equals(confirmedSourceHash, sourceHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Source PSMB changed during source-aware vertex-stream verification.");
            string confirmedManifestHash = HashSourceStream(manifestStream, cancellationToken);
            if (!string.Equals(confirmedManifestHash, manifestHash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Vertex-stream manifest changed during source-aware verification.");

            // Recheck all package files after the source comparison. The source and
            // manifest streams remain open read-only, preventing them from being
            // replaced while the final package inventory and payload hashes are read.
            Xbox360VertexStreamPackageVerificationReport finalIntegrity =
                Verify(integrity.PackageDirectory, cancellationToken);
            if (!finalIntegrity.IsValid)
                throw new InvalidDataException(
                    "Vertex-stream package changed during source-aware verification: " +
                    string.Join("; ", finalIntegrity.Issues.Take(16)));
            return finalIntegrity;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   InvalidDataException or JsonException or OverflowException or
                                   ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return integrity with
            {
                IsValid = false,
                Issues = integrity.Issues.Concat(new[] { $"Source PSMB comparison failed: {ex.Message}" }).ToArray()
            };
        }
    }

    public Xbox360VertexStreamPackageVerificationReport Verify(
        string packageDirectory,
        CancellationToken cancellationToken = default)
    {
        string root;
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
            cancellationToken.ThrowIfCancellationRequested();
            root = Path.GetFullPath(packageDirectory);
            if (!Directory.Exists(root))
                return Invalid(root, "Vertex-stream package directory was not found.");
            FileSystemPathSafety.RejectReparsePoints(root, "Vertex-stream package root");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return Invalid(packageDirectory ?? string.Empty, ex.Message);
        }

        var issues = new List<string>();
        var expectedFiles = new HashSet<string>(PathComparer())
        {
            Xbox360VertexStreamPackageWriter.ManifestFileName
        };
        int filesVerified = 0;
        int submeshesVerified = 0;
        int verticesVerified = 0;
        int trianglesVerified = 0;

        try
        {
            string manifestPath = Path.Combine(root, Xbox360VertexStreamPackageWriter.ManifestFileName);
            if (!File.Exists(manifestPath))
                return Invalid(root, "Vertex-stream package manifest is missing.");

            FileSystemPathSafety.RejectReparsePoints(manifestPath, "Vertex-stream manifest");
            var manifestInfo = new FileInfo(manifestPath);
            if (manifestInfo.Length is <= 0 or > MaximumManifestBytes)
                return Invalid(root, "Vertex-stream manifest size is outside the supported limits.");

            byte[] manifestBytes = new byte[checked((int)manifestInfo.Length)];
            using (var manifestStream = new FileStream(
                manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, FileOptions.SequentialScan))
            {
                manifestStream.ReadExactly(manifestBytes);
                if (manifestStream.ReadByte() != -1)
                    return Invalid(root, "Vertex-stream manifest grew beyond its inspected size.");
            }
            using JsonDocument manifestDocument = JsonDocument.Parse(manifestBytes,
                new JsonDocumentOptions { MaxDepth = 32, CommentHandling = JsonCommentHandling.Disallow });
            ValidateManifestJson(manifestDocument.RootElement);
            Xbox360VertexStreamManifest? manifest =
                JsonSerializer.Deserialize<Xbox360VertexStreamManifest>(manifestBytes, JsonOptions);
            if (manifest is null)
                return Invalid(root, "Vertex-stream manifest is empty or invalid.");

            var manifestSubmeshes = manifest.Submeshes;
            if (manifest.SchemaVersion != 1 ||
                !string.Equals(manifest.PackageKind, "PortingStudio.Xbox360VertexStreamIntermediate", StringComparison.Ordinal))
                AddIssue(issues, "Unsupported vertex-stream package schema or package kind.");
            if (manifest.CreatedUtc == default)
                AddIssue(issues, "Vertex-stream manifest has no valid creation timestamp.");
            if (string.IsNullOrWhiteSpace(manifest.SourceFileName) ||
                manifest.SourceFileName is "." or ".." ||
                manifest.SourceFileName.Contains('/') ||
                manifest.SourceFileName.Contains('\\') ||
                manifest.SourceFileName.Contains(':') ||
                !IsSha256(manifest.SourceSha256))
                AddIssue(issues, "Vertex-stream manifest source identity or SHA-256 is invalid.");
            if (manifest.SourcePsmbVersion is < 1 or > 2)
                AddIssue(issues, "Vertex-stream manifest references an unsupported PSMB version.");
            if (!string.Equals(manifest.IndexFormat, "UInt16", StringComparison.Ordinal) ||
                !string.Equals(manifest.ByteOrder, "LittleEndian", StringComparison.Ordinal))
                AddIssue(issues, "Vertex-stream package index format or byte order is unsupported.");
            if (manifest.Limitations is null || manifest.Limitations.Count is < 1 or > 128 ||
                manifest.Limitations.Any(value =>
                    string.IsNullOrWhiteSpace(value) || value.Length > 4_096 || value.Any(char.IsControl)))
                AddIssue(issues, "Vertex-stream package must state a bounded list of valid limitations.");
            if (manifestSubmeshes is null ||
                manifestSubmeshes.Count is < 1 or > MaximumSubmeshes ||
                manifest.SubmeshCount != manifestSubmeshes.Count)
                AddIssue(issues, "Vertex-stream submesh count is invalid.");
            if (issues.Count > 0)
                return CreateReport(root, false, filesVerified, submeshesVerified,
                    verticesVerified, trianglesVerified, issues);
            if (manifestSubmeshes is null)
                return CreateReport(root, false, filesVerified, submeshesVerified,
                    verticesVerified, trianglesVerified, issues);

            long aggregatePayloadBytes = 0;
            int aggregateVertices = 0;
            int aggregateTriangles = 0;

            for (int i = 0; i < manifestSubmeshes.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Xbox360VertexStreamSubmesh submesh = manifestSubmeshes[i];
                if (submesh is null)
                {
                    AddIssue(issues, $"Submesh record {i} is null.");
                    continue;
                }

                if (submesh.Index != i ||
                    string.IsNullOrWhiteSpace(submesh.MaterialName) ||
                    submesh.MaterialName.Length > 4_096 ||
                    submesh.MaterialName.Any(char.IsControl) ||
                    submesh.VertexCount is < 3 or > ushort.MaxValue ||
                    submesh.IndexCount is < 3 or > 30_000_000 ||
                    submesh.IndexCount % 3 != 0 ||
                    submesh.TriangleCount != submesh.IndexCount / 3)
                {
                    AddIssue(issues, $"Submesh {i} has invalid identity, material metadata or geometry counts.");
                    continue;
                }

                bool hasTangents = submesh.VertexStride == 32;
                if (submesh.VertexStride != 24 && !hasTangents)
                {
                    AddIssue(issues, $"Submesh {i} has an unsupported vertex stride.");
                    continue;
                }

                if (!AttributesMatch(submesh.Attributes, hasTangents))
                {
                    AddIssue(issues, $"Submesh {i} vertex attribute declarations do not match its stride.");
                    continue;
                }

                string expectedVertexPath = $"submeshes/{i:D4}.vertices.bin";
                string expectedIndexPath = $"submeshes/{i:D4}.indices.bin";
                if (submesh.VertexPayload is null || submesh.IndexPayload is null ||
                    !string.Equals(submesh.VertexPayload.RelativePath, expectedVertexPath, StringComparison.Ordinal) ||
                    !string.Equals(submesh.IndexPayload.RelativePath, expectedIndexPath, StringComparison.Ordinal))
                {
                    AddIssue(issues, $"Submesh {i} payload paths are invalid or non-deterministic.");
                    continue;
                }

                long expectedVertexBytes = checked((long)submesh.VertexCount * submesh.VertexStride);
                long expectedIndexBytes = checked((long)submesh.IndexCount * sizeof(ushort));
                if (submesh.VertexPayload.SizeBytes != expectedVertexBytes ||
                    submesh.IndexPayload.SizeBytes != expectedIndexBytes)
                {
                    AddIssue(issues, $"Submesh {i} payload byte lengths do not match its geometry counts.");
                    continue;
                }

                aggregateVertices = checked(aggregateVertices + submesh.VertexCount);
                aggregateTriangles = checked(aggregateTriangles + submesh.TriangleCount);
                if (aggregateVertices > 20_000_000 || aggregateTriangles > 10_000_000)
                {
                    AddIssue(issues, "Vertex-stream geometry exceeds the supported aggregate vertex or triangle limit.");
                    break;
                }

                aggregatePayloadBytes = checked(aggregatePayloadBytes + expectedVertexBytes + expectedIndexBytes);
                if (aggregatePayloadBytes > MaximumPayloadBytes)
                {
                    AddIssue(issues, "Vertex-stream payloads exceed the 1 GiB aggregate verification limit.");
                    break;
                }

                string? vertexPath = ResolvePayload(root, submesh.VertexPayload.RelativePath, issues);
                string? indexPath = ResolvePayload(root, submesh.IndexPayload.RelativePath, issues);
                if (vertexPath is null || indexPath is null)
                    continue;

                if (!IsSha256(submesh.VertexPayload.Sha256) ||
                    !IsSha256(submesh.IndexPayload.Sha256))
                {
                    AddIssue(issues, $"Submesh {i} contains an invalid payload SHA-256 value.");
                    continue;
                }

                if (!VerifyPayload(vertexPath, expectedVertexBytes, submesh.VertexPayload.Sha256,
                        cancellationToken, issues, $"Submesh {i} vertex payload") ||
                    !VerifyPayload(indexPath, expectedIndexBytes, submesh.IndexPayload.Sha256,
                        cancellationToken, issues, $"Submesh {i} index payload"))
                    continue;

                if (!ValidateVertexPayload(vertexPath, submesh.VertexCount, submesh.VertexStride,
                        hasTangents, cancellationToken, issues, i))
                    continue;
                if (!ValidateIndexPayload(indexPath, submesh.VertexCount, submesh.IndexCount,
                        cancellationToken, issues, i))
                    continue;

                // The semantic readers open the payloads separately from the
                // initial digest pass. Confirm the bytes again after read-back.
                if (!VerifyPayload(vertexPath, expectedVertexBytes, submesh.VertexPayload.Sha256,
                        cancellationToken, issues, $"Submesh {i} vertex payload after read-back") ||
                    !VerifyPayload(indexPath, expectedIndexBytes, submesh.IndexPayload.Sha256,
                        cancellationToken, issues, $"Submesh {i} index payload after read-back"))
                    continue;

                expectedFiles.Add(submesh.VertexPayload.RelativePath);
                expectedFiles.Add(submesh.IndexPayload.RelativePath);
                filesVerified += 2;
                submeshesVerified++;
                verticesVerified = checked(verticesVerified + submesh.VertexCount);
                trianglesVerified = checked(trianglesVerified + submesh.TriangleCount);
            }

            if (manifest.VertexCount != aggregateVertices ||
                manifest.TriangleCount != aggregateTriangles)
                AddIssue(issues, "Aggregate vertex or triangle totals do not match the verified submeshes.");

            // The package has one permitted directory ("submeshes"). Audit
            // directories as well as files so empty or deeply nested folders
            // cannot evade the exact package-layout check.
            var pendingDirectories = new Stack<string>();
            pendingDirectories.Push(root);
            int inventoryEntries = 0;
            while (pendingDirectories.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string directory = pendingDirectories.Pop();
                FileSystemPathSafety.RejectReparsePoints(directory, "Vertex-stream package directory");
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++inventoryEntries > MaximumInventoryEntries)
                        throw new InvalidDataException("Vertex-stream package exceeds the 200,000-entry inventory limit.");
                    FileAttributes attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException("Vertex-stream packages cannot contain reparse points.");
                    string relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if (!string.Equals(relative, "submeshes", StringComparison.Ordinal))
                            AddIssue(issues, $"Unexpected directory is present in the vertex-stream package: {relative}");
                        pendingDirectories.Push(entry);
                    }
                    else if (!expectedFiles.Contains(relative))
                    {
                        AddIssue(issues, $"Unexpected file is present in the vertex-stream package: {relative}");
                    }
                }
            }

            return CreateReport(root, issues.Count == 0, filesVerified, submeshesVerified,
                verticesVerified, trianglesVerified, issues);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   InvalidDataException or JsonException or OverflowException or
                                   ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            AddIssue(issues, ex.Message);
            return CreateReport(root, false, filesVerified, submeshesVerified,
                verticesVerified, trianglesVerified, issues);
        }
    }


    private static void ValidateManifestJson(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Vertex-stream manifest root must be a JSON object.");
        ValidateObject(root,
            ["schemaVersion", "createdUtc", "packageKind", "sourceFileName", "sourceSha256",
             "sourcePsmbVersion", "submeshCount", "vertexCount", "triangleCount",
             "indexFormat", "byteOrder", "limitations", "submeshes"],
            "manifest");

        if (root.TryGetProperty("submeshes", out JsonElement submeshes) &&
            submeshes.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement submesh in submeshes.EnumerateArray())
            {
                if (submesh.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Vertex-stream submesh entries must be JSON objects.");
                ValidateObject(submesh,
                    ["index", "materialName", "vertexCount", "indexCount", "triangleCount",
                     "vertexStride", "attributes", "vertexPayload", "indexPayload"],
                    "submesh");
                if (submesh.TryGetProperty("attributes", out JsonElement attributes) &&
                    attributes.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement attribute in attributes.EnumerateArray())
                    {
                        if (attribute.ValueKind != JsonValueKind.Object)
                            throw new InvalidDataException("Vertex-stream attributes must be JSON objects.");
                        ValidateObject(attribute,
                            ["semantic", "format", "offset", "sizeBytes", "normalized"],
                            "attribute");
                    }
                }
                ValidatePayloadObject(submesh, "vertexPayload");
                ValidatePayloadObject(submesh, "indexPayload");
            }
        }
    }

    private static void ValidatePayloadObject(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out JsonElement payload))
            return;
        if (payload.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Vertex-stream payload declarations must be JSON objects.");
        ValidateObject(payload, ["relativePath", "sizeBytes", "sha256"], "payload");
    }

    private static void ValidateObject(
        JsonElement element,
        IReadOnlyCollection<string> allowedProperties,
        string description)
    {
        var allowed = new HashSet<string>(allowedProperties, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                throw new InvalidDataException(
                    "Vertex-stream " + description + " contains a duplicate or case-variant JSON property '" +
                    property.Name + "'.");
            if (!allowed.Contains(property.Name))
                throw new InvalidDataException(
                    "Vertex-stream " + description + " contains an unsupported JSON property '" +
                    property.Name + "'.");
        }
    }

    private static IEnumerable<string> EnumerateFilesWithoutReparsePoints(
        string root,
        CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            FileSystemPathSafety.RejectReparsePoints(directory, "Vertex-stream package directory");

            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Vertex-stream packages cannot contain reparse points.");
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
                else
                    yield return entry;
            }
        }
    }

    private static bool AttributesMatch(
        IReadOnlyList<Xbox360VertexStreamAttribute>? attributes,
        bool hasTangents)
    {
        if (attributes is null)
            return false;
        var expected = new List<Xbox360VertexStreamAttribute>
        {
            new("POSITION", "FLOAT3", 0, 12, false),
            new("NORMAL", "SHORT4N", 12, 8, true)
        };
        if (hasTangents)
            expected.Add(new("TANGENT", "SHORT4N", 20, 8, true));
        expected.Add(new("TEXCOORD0", "FLOAT16_2", hasTangents ? 28 : 20, 4, false));
        return attributes.SequenceEqual(expected);
    }

    private static string? ResolvePayload(string root, string relative, List<string> issues)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
                relative.Contains(':') || relative.Contains('\0') ||
                relative.Contains('\\'))
            {
                AddIssue(issues, "A vertex-stream payload path is rooted or malformed.");
                return null;
            }

            string[] segments = relative.Split('/');
            if (segments.Any(segment => segment.Length == 0 || segment is "." or ".."))
            {
                AddIssue(issues, "A vertex-stream payload path contains an unsafe segment.");
                return null;
            }

            string full = Path.GetFullPath(Path.Combine(root,
                relative.Replace('/', Path.DirectorySeparatorChar)));
            string rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootPrefix, PathComparison()) || !File.Exists(full))
            {
                AddIssue(issues, "A vertex-stream payload is missing or escapes its package directory.");
                return null;
            }
            FileSystemPathSafety.RejectReparsePoints(full, "Vertex-stream payload");
            return full;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            AddIssue(issues, ex.Message);
            return null;
        }
    }

    private static bool VerifyPayload(
        string path,
        long expectedBytes,
        string expectedHash,
        CancellationToken cancellationToken,
        List<string> issues,
        string label)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        if (stream.Length != expectedBytes)
        {
            AddIssue(issues, $"{label} has an unexpected file length.");
            return false;
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }

        string actual = Convert.ToHexString(hash.GetHashAndReset());
        if (!string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            AddIssue(issues, $"{label} SHA-256 does not match the manifest.");
            return false;
        }
        return true;
    }

    private static bool ValidateVertexPayload(
        string path,
        int vertexCount,
        int stride,
        bool hasTangents,
        CancellationToken cancellationToken,
        List<string> issues,
        int submeshIndex)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] buffer = new byte[stride];
        for (int i = 0; i < vertexCount; i++)
        {
            if ((i & 1023) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            stream.ReadExactly(buffer);
            ReadOnlySpan<byte> data = buffer;

            for (int component = 0; component < 3; component++)
            {
                float value = BitConverter.Int32BitsToSingle(
                    BinaryPrimitives.ReadInt32LittleEndian(data.Slice(component * 4, 4)));
                if (!float.IsFinite(value))
                {
                    AddIssue(issues, $"Submesh {submeshIndex} vertex {i} has a non-finite position.");
                    return false;
                }
            }

            double nx = ReadSNorm16(data, 12);
            double ny = ReadSNorm16(data, 14);
            double nz = ReadSNorm16(data, 16);
            if (Math.Abs(Math.Sqrt(nx * nx + ny * ny + nz * nz) - 1.0) > 0.025 ||
                BinaryPrimitives.ReadInt16LittleEndian(data.Slice(18, 2)) != 0)
            {
                AddIssue(issues, $"Submesh {submeshIndex} vertex {i} has an invalid packed normal.");
                return false;
            }

            int uvOffset = 20;
            if (hasTangents)
            {
                double tx = ReadSNorm16(data, 20);
                double ty = ReadSNorm16(data, 22);
                double tz = ReadSNorm16(data, 24);
                double handedness = ReadSNorm16(data, 26);
                double tangentLength = Math.Sqrt(tx * tx + ty * ty + tz * tz);
                double tangentDot = tx * nx + ty * ny + tz * nz;
                if (Math.Abs(tangentLength - 1.0) > 0.025 ||
                    Math.Abs(tangentDot) > 0.025 ||
                    Math.Abs(Math.Abs(handedness) - 1.0) > 0.025)
                {
                    AddIssue(issues, $"Submesh {submeshIndex} vertex {i} has an invalid packed tangent frame.");
                    return false;
                }
                uvOffset = 28;
            }

            Half u = BitConverter.UInt16BitsToHalf(
                BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(uvOffset, 2)));
            Half v = BitConverter.UInt16BitsToHalf(
                BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(uvOffset + 2, 2)));
            if (!Half.IsFinite(u) || !Half.IsFinite(v))
            {
                AddIssue(issues, $"Submesh {submeshIndex} vertex {i} has a non-finite half-float UV.");
                return false;
            }
        }
        if (stream.Position != stream.Length)
        {
            AddIssue(issues, $"Submesh {submeshIndex} vertex payload contains trailing bytes.");
            return false;
        }
        return true;
    }

    private static bool ValidateIndexPayload(
        string path,
        int vertexCount,
        int indexCount,
        CancellationToken cancellationToken,
        List<string> issues,
        int submeshIndex)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> indexBytes = stackalloc byte[sizeof(ushort)];
        for (int i = 0; i < indexCount; i++)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            stream.ReadExactly(indexBytes);
            ushort index = BinaryPrimitives.ReadUInt16LittleEndian(indexBytes);
            if (index >= vertexCount)
            {
                AddIssue(issues, $"Submesh {submeshIndex} index {i} references a vertex outside its vertex stream.");
                return false;
            }
        }
        if (stream.Position != stream.Length)
        {
            AddIssue(issues, $"Submesh {submeshIndex} index payload contains trailing bytes.");
            return false;
        }
        return true;
    }

    private static double ReadSNorm16(ReadOnlySpan<byte> data, int offset) =>
        Math.Max(-1.0, BinaryPrimitives.ReadInt16LittleEndian(data.Slice(offset, 2)) / 32767.0);

    private static string HashSourceStream(Stream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, PathComparison());
    }

    private static StringComparer PathComparer() =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static StringComparison PathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static void AddIssue(List<string> issues, string message)
    {
        if (issues.Count < MaximumIssues)
            issues.Add(message);
    }

    private static Xbox360VertexStreamPackageVerificationReport Invalid(string root, string issue) =>
        new(root, false, 0, 0, 0, 0, [issue]);

    private static Xbox360VertexStreamPackageVerificationReport CreateReport(
        string root,
        bool valid,
        int files,
        int submeshes,
        int vertices,
        int triangles,
        List<string> issues) =>
        new(root, valid, files, submeshes, vertices, triangles, issues.AsReadOnly());
}
