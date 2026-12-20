using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Numerics;
using PortingStudio.Core;

namespace PortingStudio.Services;

public sealed record TtGamesMeshAfAssetSceneImportResult(
    AssetScene Scene,
    int CandidatePartCount,
    int InterpretationCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Converts provisional MESH 0xAF position/index candidates into independent AssetScene
/// meshes. Each competing index-base interpretation remains a separate mesh with
/// Hypothesis provenance; triangle-list topology and coordinate conventions are not
/// promoted to verified facts.
/// </summary>
public static class TtGamesMeshAfAssetSceneAdapter
{
    public const long MaximumSourceBytes = 512L * 1024 * 1024;
    public const int MaximumCandidateParts = 100_000;
    public const long MaximumSceneVertices = 5_000_000;
    public const long MaximumSceneIndices = 15_000_000;

    public static TtGamesMeshAfAssetSceneImportResult Create(
        ReadOnlySpan<byte> source,
        string logicalPath,
        IEnumerable<TtGamesMeshAfPartDataCandidate> candidates,
        string? gameProfileId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalPath);
        ArgumentNullException.ThrowIfNull(candidates);
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length == 0 || source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"MESH source length must be between 1 and {MaximumSourceBytes:N0} bytes.");

        string sourceHash = Convert.ToHexString(SHA256.HashData(source));
        var meshes = new List<MeshAsset>();
        var warnings = new List<string>();
        int candidateParts = 0;
        long totalVertices = 0;
        long totalIndices = 0;

        foreach (TtGamesMeshAfPartDataCandidate candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (candidate is null)
                throw new InvalidDataException("Candidate collection contains a null part.");
            candidateParts++;
            if (candidateParts > MaximumCandidateParts)
                throw new InvalidDataException(
                    $"Candidate part count exceeds the {MaximumCandidateParts:N0} limit.");

            TtGamesMeshAfTriangleIndexCandidateSummary analysis =
                TtGamesMeshAfTriangleIndexCandidateBuilder.Analyze(candidate, cancellationToken);
            foreach (string warning in analysis.Warnings)
                warnings.Add($"{candidate.Parser} part {candidate.PartIndex}: {warning}");
            if (analysis.Interpretations.Count == 0)
                continue;

            foreach (TtGamesMeshAfTriangleIndexInterpretation interpretation in analysis.Interpretations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (candidate.Positions.Count != candidate.VertexCount ||
                    interpretation.LocalVertexIndices.Count != candidate.IndexCount ||
                    candidate.IndexCount > int.MaxValue ||
                    candidate.VertexCount > int.MaxValue)
                    throw new InvalidDataException(
                        $"Part {candidate.PartIndex} candidate counts do not match their decoded payloads.");
                if (candidate.VertexCount > ushort.MaxValue + 1U)
                    throw new NotSupportedException(
                        $"Part {candidate.PartIndex} has more than 65,536 vertices; its 16-bit index mapping cannot be represented safely.");
                if (candidate.VertexCount > MaximumSceneVertices - totalVertices ||
                    candidate.IndexCount > MaximumSceneIndices - totalIndices)
                    throw new InvalidDataException("MESH 0xAF candidates exceed the aggregate AssetScene geometry budget.");

                int vertexCount = checked((int)candidate.VertexCount);
                int indexCount = checked((int)candidate.IndexCount);
                var vertexData = new byte[checked(vertexCount * 12)];
                for (int vertex = 0; vertex < vertexCount; vertex++)
                {
                    if ((vertex & 0xFFF) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    Vector3 position = candidate.Positions[vertex];
                    if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                        throw new InvalidDataException(
                            $"Part {candidate.PartIndex} contains a non-finite position at local vertex {vertex}.");
                    int offset = vertex * 12;
                    BinaryPrimitives.WriteInt32LittleEndian(vertexData.AsSpan(offset, 4), BitConverter.SingleToInt32Bits(position.X));
                    BinaryPrimitives.WriteInt32LittleEndian(vertexData.AsSpan(offset + 4, 4), BitConverter.SingleToInt32Bits(position.Y));
                    BinaryPrimitives.WriteInt32LittleEndian(vertexData.AsSpan(offset + 8, 4), BitConverter.SingleToInt32Bits(position.Z));
                }

                var indexData = new byte[checked(indexCount * 2)];
                for (int index = 0; index < indexCount; index++)
                {
                    if ((index & 0xFFF) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    int localIndex = interpretation.LocalVertexIndices[index];
                    if ((uint)localIndex >= candidate.VertexCount || localIndex > ushort.MaxValue)
                        throw new InvalidDataException(
                            $"Part {candidate.PartIndex} interpretation '{interpretation.IndexBaseConvention}' references invalid local vertex {localIndex}.");
                    BinaryPrimitives.WriteUInt16LittleEndian(indexData.AsSpan(index * 2, 2), checked((ushort)localIndex));
                }

                string suffix = $"{candidate.Parser}-{candidate.PartIndex:D5}-{interpretation.IndexBaseConvention}";
                string meshName = $"{Path.GetFileNameWithoutExtension(logicalPath)} {suffix}";
                string meshId = AssetIds.Create("mesh", logicalPath + "#" + suffix, sourceHash);
                var provenance = new Provenance
                {
                    Source = new SourceRef("ttgames-meshaf:" + sourceHash[..16], logicalPath, 0, source.Length, sourceHash),
                    GameProfileId = gameProfileId,
                    Decoder = new DecoderInfo(nameof(TtGamesMeshAfAssetSceneAdapter), "mesh-af-provisional-1", ConfidenceLevel.Hypothesis),
                    Steps = new[]
                    {
                        new ConversionStep("meshaf-candidate-to-assetscene",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["parser"] = candidate.Parser,
                                ["partIndex"] = candidate.PartIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                ["positionListId"] = candidate.PositionListId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                ["indexListId"] = candidate.IndexListId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                ["indexBaseHypothesis"] = interpretation.IndexBaseConvention,
                                ["topologyAssumption"] = analysis.TopologyAssumption
                            }, "1", sourceHash, null)
                    },
                    Warnings = new[]
                    {
                        new AssetWarning("MESHAF-TOPOLOGY-HYPOTHESIS",
                            "Triangle-list topology is assumed for preview only; the retail source topology is not established."),
                        new AssetWarning("MESHAF-INDEX-BASE-HYPOTHESIS",
                            $"Index-base interpretation '{interpretation.IndexBaseConvention}' is provisional; competing interpretations are retained as separate meshes."),
                        new AssetWarning("MESHAF-COORDINATES-UNKNOWN",
                            "Source coordinates are copied without axis, handedness, scale or transform conversion."),
                        new AssetWarning("MESHAF-NOT-RETAIL-VERIFIED",
                            "This candidate is not validated against retail game geometry and is not an Xbox 360-ready mesh.")
                    },
                    Losses = new[]
                    {
                        new LossRecord("vertex-attributes", "Only the source position/vec3float attribute is decoded.",
                            "Normals, tangents, UVs, colors, skinning and other streams are omitted."),
                        new LossRecord("materials", "MESH 0xAF candidate extraction does not establish material bindings.",
                            "The mesh has no material assignment.")
                    }
                };

                meshes.Add(new MeshAsset(
                    meshId,
                    meshName,
                    provenance,
                    CoordinateSystem.Unknown,
                    new[]
                    {
                        new VertexStream(0, 12, vertexCount,
                            new[] { new VertexElement(VertexSemantic.Position, 0, ElementFormat.Float3, 0) },
                            vertexData)
                    },
                    new IndexBuffer(IndexFormat.UInt16, PrimitiveType.TriangleList, indexCount, indexData),
                    new[] { new SubMesh("candidate", null, 0, indexCount, 0) }));

                totalVertices = checked(totalVertices + vertexCount);
                totalIndices = checked(totalIndices + indexCount);
            }
        }

        if (meshes.Count == 0)
            throw new InvalidOperationException(
                "No supported MESH 0xAF triangle candidate could be represented in AssetScene. " +
                (warnings.Count == 0 ? string.Empty : string.Join(" | ", warnings.Take(8))));

        cancellationToken.ThrowIfCancellationRequested();
        var scene = new AssetScene
        {
            Name = Path.GetFileNameWithoutExtension(logicalPath),
            GameProfileId = gameProfileId,
            Meshes = meshes.AsReadOnly()
        };
        ValidationReport validation = AssetSceneValidator.Validate(scene, cancellationToken);
        if (!validation.IsValid)
            throw new InvalidDataException(
                "Generated provisional MESH 0xAF AssetScene failed structural validation: " +
                string.Join(" | ", validation.Findings.Where(issue => issue.Severity == Severity.Error)
                    .Take(8).Select(issue => issue.RuleId + ": " + issue.Message)));

        return new TtGamesMeshAfAssetSceneImportResult(
            scene, candidateParts, meshes.Count, warnings.AsReadOnly());
    }

    public static TtGamesMeshAfAssetSceneImportResult CreateFromInventory(
        string sourcePath,
        TtGamesGhGChunkInventory inventory,
        string? gameProfileId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(sourcePath);
        if (!Path.GetFileName(fullPath).Equals(inventory.SourceFile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Selected source filename does not match the GHG/GSC inventory.");
        FileSystemPathSafety.RejectReparsePoints(fullPath, "MESH 0xAF AssetScene source");
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        if (stream.Length != inventory.SourceBytes || stream.Length is <= 0 or > MaximumSourceBytes)
            throw new InvalidDataException("Source length changed or exceeds the MESH 0xAF AssetScene limit.");
        byte[] source = new byte[checked((int)stream.Length)];
        int sourceOffset = 0;
        while (sourceOffset < source.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(source, sourceOffset,
                Math.Min(128 * 1024, source.Length - sourceOffset));
            if (read == 0)
                throw new EndOfStreamException("Source ended while reading the MESH 0xAF AssetScene input.");
            sourceOffset += read;
        }
        string actualHash = Convert.ToHexString(SHA256.HashData(source));
        if (!actualHash.Equals(inventory.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Source SHA-256 changed after the GHG/GSC inventory was created.");

        var warnings = new List<string>();
        int attemptedParts = 0;
        IEnumerable<TtGamesMeshAfPartDataCandidate> EnumerateCandidates()
        {
            foreach (TtGamesLegacyDx11MeshAfObservation observation in inventory.LegacyDx11MeshAfBlocks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (observation.Summary is not { } summary)
                {
                    if (!string.IsNullOrWhiteSpace(observation.Warning))
                        warnings.Add("DX11: " + observation.Warning);
                    continue;
                }
                foreach (TtGamesDx11MeshAfPart part in summary.Parts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++attemptedParts > MaximumCandidateParts)
                        throw new InvalidDataException(
                            $"Candidate part attempts exceed the {MaximumCandidateParts:N0} limit.");
                    TtGamesMeshAfPartDataCandidate? candidate = null;
                    try { candidate = TtGamesMeshAfPartDataCandidateBuilder.BuildDx11(source, summary, part, cancellationToken); }
                    catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or OverflowException or InvalidOperationException)
                    { warnings.Add($"DX11 part {part.Index}: {ex.Message}"); }
                    if (candidate is not null)
                        yield return candidate;
                }
            }

            foreach (TtGamesNxgMeshAfObservation observation in inventory.NxgMeshAfBlocks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (observation.Summary is not { } summary)
                {
                    if (!string.IsNullOrWhiteSpace(observation.Warning))
                        warnings.Add("NXG: " + observation.Warning);
                    continue;
                }
                foreach (TtGamesNxgMeshAfPart part in summary.Parts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++attemptedParts > MaximumCandidateParts)
                        throw new InvalidDataException(
                            $"Candidate part attempts exceed the {MaximumCandidateParts:N0} limit.");
                    TtGamesMeshAfPartDataCandidate? candidate = null;
                    try { candidate = TtGamesMeshAfPartDataCandidateBuilder.BuildNxg(source, summary, part, cancellationToken); }
                    catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or OverflowException or InvalidOperationException)
                    { warnings.Add($"NXG part {part.Index}: {ex.Message}"); }
                    if (candidate is not null)
                        yield return candidate;
                }
            }
        }

        TtGamesMeshAfAssetSceneImportResult result =
            Create(source, Path.GetFileName(fullPath), EnumerateCandidates(), gameProfileId, cancellationToken);
        return result with { Warnings = warnings.Concat(result.Warnings).ToArray() };
    }

    public static TtGamesMeshAfAssetSceneImportResult ExportFromInventory(
        string sourcePath,
        TtGamesGhGChunkInventory inventory,
        string outputPath,
        string? gameProfileId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();
        string sourceFullPath = Path.GetFullPath(sourcePath);
        string outputFullPath = Path.GetFullPath(outputPath);
        if (sourceFullPath.Equals(outputFullPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("AssetScene output cannot overwrite its GHG/GSC source.");
        if (!Path.GetExtension(outputFullPath).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("AssetScene output must use the .json extension.");
        string? directory = Path.GetDirectoryName(outputFullPath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidDataException("AssetScene output has no parent directory.");
        FileSystemPathSafety.RejectReparsePoints(directory, "MESH 0xAF AssetScene output directory");
        Directory.CreateDirectory(directory);
        FileSystemPathSafety.RejectReparsePoints(directory, "MESH 0xAF AssetScene output directory");
        FileSystemPathSafety.RejectReparsePoints(outputFullPath, "MESH 0xAF AssetScene output file");

        TtGamesMeshAfAssetSceneImportResult result =
            CreateFromInventory(sourceFullPath, inventory, gameProfileId, cancellationToken);
        byte[] json = AssetSceneJson.Serialize(result.Scene, indented: true);
        if (json.LongLength > AssetSceneJson.DefaultMaxBytes)
            throw new InvalidDataException("Serialized provisional AssetScene exceeds the 256 MiB JSON limit.");
        string temporaryPath = Path.Combine(directory,
            $".{Path.GetFileName(outputFullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 128 * 1024, FileOptions.SequentialScan))
                output.Write(json);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputFullPath, overwrite: true);
            return result;
        }
        catch
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
