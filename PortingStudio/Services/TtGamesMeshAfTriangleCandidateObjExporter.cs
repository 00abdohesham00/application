using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PortingStudio.Services;

public sealed record TtGamesMeshAfTriangleCandidateObjExportSummary(
    string OutputPath,
    int CandidatePartCount,
    int InterpretationCount,
    long VertexCount,
    long TriangleCount,
    string SourceSha256,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Exports provisional triangle-list OBJ alternatives from bounded DX11/NXG part
/// candidates. Each viable index-base interpretation becomes a separate OBJ object;
/// no interpretation is selected as the correct retail convention.
/// </summary>
public static class TtGamesMeshAfTriangleCandidateObjExporter
{
    public const long MaximumSourceBytes = 512L * 1024 * 1024;
    public const int MaximumPartAttempts = 100_000;
    public const long MaximumExportedVertices = 5_000_000;
    public const long MaximumExportedTriangles = 5_000_000;
    private const int ReadBufferBytes = 128 * 1024;

    public static TtGamesMeshAfTriangleCandidateObjExportSummary Export(
        string sourcePath,
        TtGamesGhGChunkInventory inventory,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();

        string sourceFullPath = Path.GetFullPath(sourcePath);
        string outputFullPath = Path.GetFullPath(outputPath);
        if (!Path.GetFileName(sourceFullPath).Equals(
                inventory.SourceFile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The selected source filename does not match the inventory.");
        if (sourceFullPath.Equals(outputFullPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Triangle candidate OBJ cannot overwrite its source file.");
        if (!Path.GetExtension(sourceFullPath).Equals(".ghg", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(sourceFullPath).Equals(".gsc", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Triangle candidate export accepts only .GHG or .GSC source files.");
        if (!Path.GetExtension(outputFullPath).Equals(".obj", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Triangle candidate destination must be an .obj file.");
        if (inventory.SourceBytes is <= 0 or > MaximumSourceBytes ||
            string.IsNullOrWhiteSpace(inventory.SourceSha256) ||
            inventory.SourceSha256.Length != 64 ||
            !inventory.SourceSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Inventory source size or SHA-256 metadata is invalid.");

        FileSystemPathSafety.RejectReparsePoints(sourceFullPath, "TT Games GHG/GSC source");
        string? outputDirectory = Path.GetDirectoryName(outputFullPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new InvalidDataException("Triangle candidate output has no parent directory.");
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Triangle candidate output directory");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Triangle candidate output directory");
        FileSystemPathSafety.RejectReparsePoints(outputFullPath, "Triangle candidate output file");

        byte[] sourceBytes = ReadAndVerifySource(sourceFullPath, inventory, cancellationToken);
        string temporaryPath = Path.Combine(
            outputDirectory, $".{Path.GetFileName(outputFullPath)}.{Guid.NewGuid():N}.tmp");

        var warnings = new List<string>();
        int partAttempts = 0;
        int exportedParts = 0;
        int exportedInterpretations = 0;
        long exportedVertices = 0;
        long exportedTriangles = 0;

        try
        {
            using (var output = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                ReadBufferBytes, FileOptions.SequentialScan))
            using (var writer = new StreamWriter(
                output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.WriteLine("# TT Games MESH 0xAF provisional triangle candidates");
                writer.WriteLine($"# Source: {inventory.SourceFile}");
                writer.WriteLine($"# Source SHA-256: {inventory.SourceSha256}");
                writer.WriteLine("# Each OBJ object is one competing index-base hypothesis, not a confirmed source mesh.");
                writer.WriteLine("# Topology is assumed to be triangle-list for preview only; source topology is unresolved.");
                writer.WriteLine("# Positions remain in source coordinates. No transforms, normals, UVs or materials are inferred.");
                writer.WriteLine();

                foreach (TtGamesLegacyDx11MeshAfObservation observation in inventory.LegacyDx11MeshAfBlocks)
                {
                    if (observation.Summary is not { } summary)
                    {
                        if (!string.IsNullOrWhiteSpace(observation.Warning))
                            warnings.Add($"DX11 MESHAF at 0x{observation.MarkerOffset:X}: {observation.Warning}");
                        continue;
                    }

                    foreach (TtGamesDx11MeshAfPart part in summary.Parts)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        CountAttempt();
                        try
                        {
                            TtGamesMeshAfPartDataCandidate candidate =
                                TtGamesMeshAfPartDataCandidateBuilder.BuildDx11(
                                    sourceBytes, summary, part, cancellationToken);
                            WriteCandidate(writer, candidate, summary.MarkerOffset);
                        }
                        catch (Exception ex) when (
                            ex is InvalidDataException or NotSupportedException or OverflowException or InvalidOperationException)
                        {
                            warnings.Add(
                                $"DX11 MESHAF at 0x{summary.MarkerOffset:X}, part {part.Index}: {ex.Message}");
                        }
                    }
                }

                foreach (TtGamesNxgMeshAfObservation observation in inventory.NxgMeshAfBlocks)
                {
                    if (observation.Summary is not { } summary)
                    {
                        if (!string.IsNullOrWhiteSpace(observation.Warning))
                            warnings.Add($"NXG MESHAF at 0x{observation.MarkerOffset:X}: {observation.Warning}");
                        continue;
                    }

                    foreach (TtGamesNxgMeshAfPart part in summary.Parts)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        CountAttempt();
                        try
                        {
                            TtGamesMeshAfPartDataCandidate candidate =
                                TtGamesMeshAfPartDataCandidateBuilder.BuildNxg(
                                    sourceBytes, summary, part, cancellationToken);
                            WriteCandidate(writer, candidate, summary.MarkerOffset);
                        }
                        catch (Exception ex) when (
                            ex is InvalidDataException or NotSupportedException or OverflowException or InvalidOperationException)
                        {
                            warnings.Add(
                                $"NXG MESHAF at 0x{summary.MarkerOffset:X}, part {part.Index}: {ex.Message}");
                        }
                    }
                }

                if (exportedInterpretations == 0 || exportedTriangles == 0)
                    throw new InvalidOperationException(
                        "No supported provisional triangle candidates could be exported. " +
                        (warnings.Count == 0 ? string.Empty : string.Join(" | ", warnings.Take(8))));

                writer.WriteLine();
                writer.WriteLine("# Skipped/unsupported part warnings:");
                foreach (string warning in warnings)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    writer.WriteLine("# " + warning.Replace('\r', ' ').Replace('\n', ' '));
                }
                writer.Flush();
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputFullPath, overwrite: true);
            return new TtGamesMeshAfTriangleCandidateObjExportSummary(
                outputFullPath, exportedParts, exportedInterpretations,
                exportedVertices, exportedTriangles, inventory.SourceSha256,
                warnings.AsReadOnly());
        }
        catch
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }

        void CountAttempt()
        {
            partAttempts++;
            if (partAttempts > MaximumPartAttempts)
                throw new InvalidDataException(
                    $"Triangle candidate part attempts exceed the {MaximumPartAttempts:N0} limit.");
        }

        void WriteCandidate(
            StreamWriter writer,
            TtGamesMeshAfPartDataCandidate candidate,
            long markerOffset)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TtGamesMeshAfTriangleIndexCandidateSummary analysis =
                TtGamesMeshAfTriangleIndexCandidateBuilder.Analyze(candidate, cancellationToken);
            if (analysis.Interpretations.Count == 0)
            {
                warnings.AddRange(analysis.Warnings.Select(
                    warning => $"{candidate.Parser} at 0x{markerOffset:X}, part {candidate.PartIndex}: {warning}"));
                return;
            }

            foreach (TtGamesMeshAfTriangleIndexInterpretation interpretation in analysis.Interpretations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (interpretation.LocalVertexIndices.Count != candidate.IndexCount)
                    throw new InvalidDataException(
                        $"Part {candidate.PartIndex} candidate index count does not match its declared count.");
                if (candidate.Positions.Count != candidate.VertexCount)
                    throw new InvalidDataException(
                        $"Part {candidate.PartIndex} position count does not match its declared vertex count.");
                if (candidate.VertexCount > MaximumExportedVertices - exportedVertices)
                    throw new InvalidDataException(
                        $"Triangle candidate vertices would exceed the {MaximumExportedVertices:N0} export limit.");
                long triangleCount = analysis.TriangleCount;
                if (triangleCount > MaximumExportedTriangles - exportedTriangles)
                    throw new InvalidDataException(
                        $"Triangle candidate faces would exceed the {MaximumExportedTriangles:N0} export limit.");

                long firstObjVertex = checked(exportedVertices + 1);
                string objectName =
                    $"{candidate.Parser}_{markerOffset:X}_part_{candidate.PartIndex:D5}_{interpretation.IndexBaseConvention}";
                writer.WriteLine($"o {objectName}");
                writer.WriteLine($"# PositionList={candidate.PositionListId} FirstVertex={candidate.FirstVertex} VertexCount={candidate.VertexCount}");
                writer.WriteLine($"# IndexList={candidate.IndexListId} FirstIndex={candidate.FirstIndex} IndexCount={candidate.IndexCount}");
                writer.WriteLine($"# TopologyAssumption={analysis.TopologyAssumption}");
                writer.WriteLine($"# IndexBaseHypothesis={interpretation.IndexBaseConvention}");
                writer.WriteLine("# This object is a provisional preview hypothesis, not verified retail geometry.");

                foreach (System.Numerics.Vector3 position in candidate.Positions)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    writer.Write("v ");
                    writer.Write(position.X.ToString("R", CultureInfo.InvariantCulture));
                    writer.Write(' ');
                    writer.Write(position.Y.ToString("R", CultureInfo.InvariantCulture));
                    writer.Write(' ');
                    writer.WriteLine(position.Z.ToString("R", CultureInfo.InvariantCulture));
                }

                IReadOnlyList<int> indices = interpretation.LocalVertexIndices;
                for (int index = 0; index < indices.Count; index += 3)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int a = indices[index];
                    int b = indices[index + 1];
                    int c = indices[index + 2];
                    if ((uint)a >= candidate.VertexCount ||
                        (uint)b >= candidate.VertexCount ||
                        (uint)c >= candidate.VertexCount)
                        throw new InvalidDataException(
                            $"Part {candidate.PartIndex} candidate face references a vertex outside its local position window.");
                    writer.Write("f ");
                    writer.Write((firstObjVertex + a).ToString(CultureInfo.InvariantCulture));
                    writer.Write(' ');
                    writer.Write((firstObjVertex + b).ToString(CultureInfo.InvariantCulture));
                    writer.Write(' ');
                    writer.WriteLine((firstObjVertex + c).ToString(CultureInfo.InvariantCulture));
                }

                writer.WriteLine();
                exportedInterpretations++;
                exportedVertices = checked(exportedVertices + candidate.VertexCount);
                exportedTriangles = checked(exportedTriangles + triangleCount);
            }

            exportedParts++;
        }
    }

    private static byte[] ReadAndVerifySource(
        string sourcePath,
        TtGamesGhGChunkInventory inventory,
        CancellationToken cancellationToken)
    {
        using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            ReadBufferBytes, FileOptions.SequentialScan);
        if (source.Length != inventory.SourceBytes)
            throw new InvalidDataException("Source file length changed after the GHG/GSC inventory was created.");
        if (source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"Source file exceeds the {MaximumSourceBytes:N0}-byte triangle candidate export limit.");

        var bytes = new byte[checked((int)source.Length)];
        int offset = 0;
        while (offset < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = source.Read(bytes, offset, Math.Min(ReadBufferBytes, bytes.Length - offset));
            if (read == 0)
                throw new EndOfStreamException("Source ended while loading triangle candidate input.");
            offset += read;
        }

        string actualHash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!actualHash.Equals(inventory.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Source file SHA-256 changed after the GHG/GSC inventory was created.");
        cancellationToken.ThrowIfCancellationRequested();
        return bytes;
    }
}
