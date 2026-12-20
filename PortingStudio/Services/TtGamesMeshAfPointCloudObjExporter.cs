using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PortingStudio.Services;

public sealed record TtGamesMeshAfPointCloudExportSummary(
    string OutputPath,
    int PartCount,
    long VertexCount,
    string SourceSha256,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Writes a position-only OBJ point cloud from bounded DX11/NXG part-data candidates.
/// It deliberately emits point elements only: no faces, topology, index-base adjustment,
/// material assignment, or coordinate conversion.
/// </summary>
public static class TtGamesMeshAfPointCloudObjExporter
{
    public const long MaximumSourceBytes = 512L * 1024 * 1024;
    public const int MaximumPartAttempts = 100_000;
    public const long MaximumPointCloudVertices = 5_000_000;
    private const int ReadBufferBytes = 128 * 1024;
    private const int PointElementLineSize = 1024;

    public static TtGamesMeshAfPointCloudExportSummary Export(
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
            throw new InvalidDataException(
                "The selected source filename does not match the file used for the inventory.");
        if (sourceFullPath.Equals(outputFullPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The point-cloud OBJ cannot overwrite its source file.");
        if (!Path.GetExtension(sourceFullPath).Equals(".ghg", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(sourceFullPath).Equals(".gsc", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Point-cloud export accepts only .GHG or .GSC source files.");
        if (!Path.GetExtension(outputFullPath).Equals(".obj", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Point-cloud export destination must be a .obj file.");
        if (inventory.SourceBytes is <= 0 or > MaximumSourceBytes ||
            string.IsNullOrWhiteSpace(inventory.SourceSha256))
            throw new InvalidDataException("Inventory source size or SHA-256 metadata is invalid.");

        FileSystemPathSafety.RejectReparsePoints(sourceFullPath, "TT Games GHG/GSC source");
        string? outputDirectory = Path.GetDirectoryName(outputFullPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new InvalidDataException("Point-cloud output has no parent directory.");
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Point-cloud output directory");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Point-cloud output directory");
        FileSystemPathSafety.RejectReparsePoints(outputFullPath, "Point-cloud output file");

        byte[] sourceBytes = ReadAndVerifySource(
            sourceFullPath, inventory, cancellationToken);
        string temporaryPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileName(outputFullPath)}.{Guid.NewGuid():N}.tmp");

        var warnings = new List<string>();
        int partAttempts = 0;
        int exportedParts = 0;
        long exportedVertices = 0;

        try
        {
            using (var output = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                ReadBufferBytes, FileOptions.SequentialScan))
            using (var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.WriteLine("# TT Games MESH 0xAF position-only point cloud");
                writer.WriteLine($"# Source: {inventory.SourceFile}");
                writer.WriteLine($"# Source SHA-256: {inventory.SourceSha256}");
                writer.WriteLine("# Point elements only. No faces, topology, index-base adjustment, or coordinate conversion.");
                writer.WriteLine();

                foreach (TtGamesLegacyDx11MeshAfObservation observation in inventory.LegacyDx11MeshAfBlocks)
                {
                    if (observation.Summary is not { } summary)
                        continue;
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
                            ex is InvalidDataException or NotSupportedException or OverflowException)
                        {
                            warnings.Add(
                                $"DX11 MESHAF at 0x{summary.MarkerOffset:X}, part {part.Index}: {ex.Message}");
                        }
                    }
                }

                foreach (TtGamesNxgMeshAfObservation observation in inventory.NxgMeshAfBlocks)
                {
                    if (observation.Summary is not { } summary)
                        continue;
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
                            ex is InvalidDataException or NotSupportedException or OverflowException)
                        {
                            warnings.Add(
                                $"NXG MESHAF at 0x{summary.MarkerOffset:X}, part {part.Index}: {ex.Message}");
                        }
                    }
                }

                if (exportedParts == 0 || exportedVertices == 0)
                    throw new InvalidOperationException(
                        "No supported position-only part candidates could be exported. " +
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
            return new TtGamesMeshAfPointCloudExportSummary(
                outputFullPath, exportedParts, exportedVertices,
                inventory.SourceSha256, warnings.AsReadOnly());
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
                    $"Point-cloud part attempts exceed the {MaximumPartAttempts:N0} limit.");
        }

        void WriteCandidate(
            StreamWriter writer,
            TtGamesMeshAfPartDataCandidate candidate,
            long markerOffset)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (candidate.Positions.Count != candidate.VertexCount)
                throw new InvalidDataException(
                    $"Part {candidate.PartIndex} position count does not match its declared vertex count.");
            if (candidate.VertexCount == 0)
                return;
            if (candidate.VertexCount > MaximumPointCloudVertices - exportedVertices)
                throw new InvalidDataException(
                    $"Point-cloud vertex count would exceed the {MaximumPointCloudVertices:N0} limit.");

            writer.WriteLine(
                $"o {candidate.Parser}_{markerOffset:X}_part_{candidate.PartIndex:D5}");
            writer.WriteLine(
                $"# PositionList={candidate.PositionListId} FirstVertex={candidate.FirstVertex} VertexCount={candidate.VertexCount}");
            writer.WriteLine(
                $"# IndexList={candidate.IndexListId} FirstIndex={candidate.FirstIndex} IndexCount={candidate.IndexCount}; raw indices are not emitted as faces.");
            writer.WriteLine("# PrimitiveTopology=unresolved IndexBaseConvention=unresolved CoordinateSystem=unknown");
            TtGamesMeshAfIndexValueDiagnosticSummary indexDiagnostics =
                TtGamesMeshAfIndexValueDiagnostics.Analyze(candidate, cancellationToken);
            writer.WriteLine(
                $"# IndexDiagnostics: min={indexDiagnostics.MinimumNonRestartValue?.ToString(CultureInfo.InvariantCulture) ?? "none"} " +
                $"max={indexDiagnostics.MaximumNonRestartValue?.ToString(CultureInfo.InvariantCulture) ?? "none"} " +
                $"potential0xFFFF={indexDiagnostics.PotentialRestartValueCount} " +
                $"partLocalRange={indexDiagnostics.ValuesWithinPartLocalRange}/{indexDiagnostics.IndexCount - indexDiagnostics.PotentialRestartValueCount} " +
                $"sourceVertexWindow={indexDiagnostics.ValuesWithinSourceVertexWindow}/{indexDiagnostics.IndexCount - indexDiagnostics.PotentialRestartValueCount} " +
                $"outsideBoth={indexDiagnostics.ValuesOutsideBothCandidateRanges} " +
                $"countModulo3={indexDiagnostics.IndexCountModuloThree} " +
                $"interpretation={indexDiagnostics.Interpretation}");

            long firstObjVertex = exportedVertices + 1;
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

            for (int start = 0; start < candidate.Positions.Count; start += PointElementLineSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(PointElementLineSize, candidate.Positions.Count - start);
                writer.Write('p');
                for (int index = 0; index < count; index++)
                {
                    writer.Write(' ');
                    writer.Write((firstObjVertex + start + index).ToString(CultureInfo.InvariantCulture));
                }
                writer.WriteLine();
            }

            writer.WriteLine();
            exportedParts++;
            exportedVertices += candidate.VertexCount;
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
            throw new InvalidDataException(
                "Source file length changed after the structure inventory was created.");
        if (source.Length > MaximumSourceBytes)
            throw new InvalidDataException(
                $"Source file exceeds the {MaximumSourceBytes:N0}-byte point-cloud export limit.");

        var bytes = new byte[checked((int)source.Length)];
        int offset = 0;
        while (offset < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = source.Read(bytes, offset, Math.Min(ReadBufferBytes, bytes.Length - offset));
            if (read == 0)
                throw new EndOfStreamException("Source ended while loading point-cloud input.");
            offset += read;
        }

        string actualHash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!actualHash.Equals(inventory.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "Source file SHA-256 changed after the structure inventory was created.");
        return bytes;
    }
}
