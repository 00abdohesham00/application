using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesMeshAfIndexDiagnosticReportSummary(
    string OutputPath,
    int PartCount,
    long IndexValuesAnalyzed,
    int NuRenderMeshHypothesisCount,
    string SourceSha256,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Exports machine-readable, source-fingerprinted index-range diagnostics for
/// DX11/NXG MESH 0xAF part windows and NuRenderMesh width/byte-order hypotheses.
/// It intentionally omits vertex decoding, triangle construction, topology guesses
/// and index-base adjustments.
/// </summary>
public static class TtGamesMeshAfIndexDiagnosticReportExporter
{
    public const int MaximumPartAttempts = 100_000;
    public const long MaximumIndexValues = 5_000_000;
    private const int MaximumSourceBytes = 512 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private sealed record ReportDocument(
        string Schema,
        string SourceFile,
        long SourceBytes,
        string SourceSha256,
        string Scope,
        IReadOnlyList<PartReport> Parts,
        IReadOnlyList<NuRenderMeshBlockReport> NuRenderMeshBlocks,
        IReadOnlyList<string> Warnings);

    private sealed record NuRenderMeshDrawStateReport(
        uint InnerRenderMeshSize,
        uint UnknownWordBeforeIndexBuffers,
        uint IndexBufferOffset,
        uint IndexBufferCount,
        uint IndexBufferBase,
        uint UnknownDrawWord,
        ushort PrimitiveType,
        uint VertexBufferUsedCount,
        uint VertexBufferInstanceBits,
        uint SkinMatrixMapValue,
        IReadOnlyList<float> CentreExtents0,
        IReadOnlyList<float> CentreExtents1,
        uint DefunctOptionFlags,
        long ParsedEndOffset,
        long TrailingBytes);

    private sealed record NuRenderMeshBlockReport(
        long MarkerOffset,
        uint Version,
        uint OuterBlockSize,
        int NonEmptyVertexBufferCount,
        int NonEmptyIndexBufferCount,
        IReadOnlyList<TtGamesNuVertexBufferSummary> VertexBuffers,
        IReadOnlyList<TtGamesNuIndexBufferSummary> IndexBuffers,
        IReadOnlyList<TtGamesNuIndexInterpretation> IndexInterpretations,
        NuRenderMeshDrawStateReport DrawState,
        IReadOnlyList<string> Warnings);

    private sealed record PartReport(
        string Parser,
        long MarkerOffset,
        int PartIndex,
        int IndexListId,
        long IndexListDataOffset,
        long IndexPayloadOffset,
        long IndexListDeclaredByteLength,
        uint FirstIndex,
        uint IndexCount,
        uint FirstVertex,
        uint VertexCount,
        string ByteOrder,
        IReadOnlyList<ushort> SampleValues,
        TtGamesMeshAfIndexValueDiagnosticSummary Diagnostics,
        IReadOnlyList<string> Limitations);

    public static TtGamesMeshAfIndexDiagnosticReportSummary Export(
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
            throw new InvalidDataException("Selected source filename does not match the inventory.");
        if (sourceFullPath.Equals(outputFullPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Index diagnostic report cannot overwrite its source file.");
        if (!Path.GetExtension(sourceFullPath).Equals(".ghg", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetExtension(sourceFullPath).Equals(".gsc", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Index diagnostic report accepts only .GHG or .GSC sources.");
        if (!Path.GetExtension(outputFullPath).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Index diagnostic report destination must be a .json file.");
        if (inventory.SourceBytes is <= 0 or > MaximumSourceBytes ||
            string.IsNullOrWhiteSpace(inventory.SourceSha256) ||
            inventory.SourceSha256.Length != 64 ||
            !inventory.SourceSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Inventory source size or SHA-256 metadata is invalid.");

        FileSystemPathSafety.RejectReparsePoints(sourceFullPath, "TT Games GHG/GSC source");
        string? outputDirectory = Path.GetDirectoryName(outputFullPath);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new InvalidDataException("Index diagnostic report has no parent directory.");
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Index diagnostic output directory");
        Directory.CreateDirectory(outputDirectory);
        FileSystemPathSafety.RejectReparsePoints(outputDirectory, "Index diagnostic output directory");
        FileSystemPathSafety.RejectReparsePoints(outputFullPath, "Index diagnostic output file");

        using var source = new FileStream(
            sourceFullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.RandomAccess);
        VerifySource(source, inventory, cancellationToken);

        var parts = new List<PartReport>();
        var warnings = new List<string>();
        long analyzedValues = 0;
        int attempts = 0;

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
                if (part.IndexCount > MaximumIndexValues - analyzedValues)
                {
                    warnings.Add(
                        $"DX11 MESHAF at 0x{summary.MarkerOffset:X}, part {part.Index}: skipped before decoding because the {MaximumIndexValues:N0}-value report budget would be exceeded.");
                    continue;
                }
                try
                {
                    TtGamesMeshAfPartIndexWindow window =
                        TtGamesMeshAfIndexDecoder.DecodeDx11PartWindow(
                            source, inventory.SourceBytes, summary, part, cancellationToken);
                    TtGamesDx11MeshAfIndexList indexList = summary.IndexLists.Single(
                        item => item.Id == window.IndexListId);
                    AddPart("LegacyDX11MESHAF", summary.MarkerOffset, part.Index,
                        window.IndexListId, indexList.DataOffset, indexList.DataLength,
                        window.FirstIndex, window.IndexCount, part.VertexOffset,
                        part.VertexCount, "little", window.RawIndices, cancellationToken);
                }
                catch (Exception ex) when (
                    ex is InvalidDataException or NotSupportedException or OverflowException or InvalidOperationException)
                {
                    warnings.Add($"DX11 MESHAF at 0x{summary.MarkerOffset:X}, part {part.Index}: {ex.Message}");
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
                if (part.IndexCount > MaximumIndexValues - analyzedValues)
                {
                    warnings.Add(
                        $"NXG MESHAF at 0x{summary.MarkerOffset:X}, part {part.Index}: skipped before decoding because the {MaximumIndexValues:N0}-value report budget would be exceeded.");
                    continue;
                }
                try
                {
                    TtGamesMeshAfPartIndexWindow window =
                        TtGamesMeshAfIndexDecoder.DecodeNxgPartWindow(
                            source, inventory.SourceBytes, summary, part, cancellationToken);
                    TtGamesNxgMeshAfIndexList indexList = summary.IndexLists.Single(
                        item => item.Id == window.IndexListId);
                    AddPart("NXGMESHAF", summary.MarkerOffset, part.Index,
                        window.IndexListId, indexList.DataOffset, indexList.DataLength,
                        window.FirstIndex, window.IndexCount, part.PartVertexOffset,
                        part.VertexCount, "big", window.RawIndices, cancellationToken);
                }
                catch (Exception ex) when (
                    ex is InvalidDataException or NotSupportedException or OverflowException or InvalidOperationException)
                {
                    warnings.Add($"NXG MESHAF at 0x{summary.MarkerOffset:X}, part {part.Index}: {ex.Message}");
                }
            }
        }

        var nuRenderMeshBlocks = new List<NuRenderMeshBlockReport>(
            inventory.NuRenderMeshBlocks.Count);
        foreach (TtGamesNuRenderMeshBlockSummary block in inventory.NuRenderMeshBlocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            nuRenderMeshBlocks.Add(new NuRenderMeshBlockReport(
                block.MarkerOffset,
                block.Version,
                block.OuterBlockSize,
                block.VertexBuffers.Count(buffer => buffer.DeclaredSize != 0 && buffer.VertexCount != 0),
                block.IndexBuffers.Count(buffer => buffer.DeclaredSize != 0 && buffer.IndexCount != 0),
                block.VertexBuffers,
                block.IndexBuffers,
                block.IndexInterpretations,
                new NuRenderMeshDrawStateReport(
                    block.InnerRenderMeshSize,
                    block.UnknownWordBeforeIndexBuffers,
                    block.IndexBufferOffset,
                    block.IndexBufferCount,
                    block.IndexBufferBase,
                    block.UnknownDrawWord,
                    block.PrimitiveType,
                    block.VertexBufferUsedCount,
                    block.VertexBufferInstanceBits,
                    block.SkinMatrixMapValue,
                    block.CentreExtents0,
                    block.CentreExtents1,
                    block.DefunctOptionFlags,
                    block.ParsedEndOffset,
                    block.TrailingBytes),
                block.Warnings));
        }

        int nuRenderMeshHypothesisCount = nuRenderMeshBlocks.Sum(
            block => block.IndexInterpretations.Count);
        if (parts.Count == 0 && nuRenderMeshBlocks.Count == 0)
            throw new InvalidOperationException(
                "No supported MESH 0xAF part windows or parsed NuRenderMesh blocks are available for index diagnostics. " +
                (warnings.Count == 0 ? string.Empty : string.Join(" | ", warnings.Take(8))));

        var document = new ReportDocument(
            "ttgames-mesh-index-diagnostics.v5",
            inventory.SourceFile,
            inventory.SourceBytes,
            inventory.SourceSha256,
            "DX11/NXG MESH 0xAF raw 16-bit values are range diagnostics only; 0xFFFF is a potential restart value, not an established marker. NuRenderMesh width/byte-order results are competing hypotheses only. Neither family establishes topology, restart semantics, draw-range interpretation, or index-base rules.",
            parts.AsReadOnly(),
            nuRenderMeshBlocks.AsReadOnly(),
            warnings.AsReadOnly());

        VerifySource(source, inventory, cancellationToken);
        string temporaryPath = Path.Combine(
            outputDirectory, $".{Path.GetFileName(outputFullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(output, document, JsonOptions);

            VerifySource(source, inventory, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputFullPath, overwrite: true);
            return new TtGamesMeshAfIndexDiagnosticReportSummary(
                outputFullPath, parts.Count, analyzedValues,
                nuRenderMeshHypothesisCount,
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
            attempts++;
            if (attempts > MaximumPartAttempts)
                throw new InvalidDataException(
                    $"Index diagnostic part attempts exceed the {MaximumPartAttempts:N0} limit.");
        }

        void AddPart(
            string parser,
            long markerOffset,
            int partIndex,
            int indexListId,
            long indexListDataOffset,
            long indexListDeclaredByteLength,
            uint firstIndex,
            uint indexCount,
            uint firstVertex,
            uint vertexCount,
            string byteOrder,
            IReadOnlyList<ushort> rawIndices,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (rawIndices.Count != indexCount)
                throw new InvalidDataException("Decoded index window does not match the part's declared index count.");
            if (indexCount > MaximumIndexValues - analyzedValues)
                throw new InvalidDataException(
                    $"Index diagnostic report would exceed the {MaximumIndexValues:N0}-value analysis limit.");

            var candidate = new TtGamesMeshAfPartDataCandidate(
                parser, partIndex, -1, indexListId, firstVertex, vertexCount,
                Array.Empty<System.Numerics.Vector3>(), firstIndex, indexCount,
                rawIndices, byteOrder, "unresolved", "unresolved", "unknown",
                new[]
                {
                    "Vertex payloads are not decoded by this report.",
                    "Primitive topology is unresolved; no triangle-list/strip assumption is applied.",
                    "Index base / base-vertex adjustment is unresolved; raw 16-bit values are preserved.",
                    "0xFFFF is a potential restart value only; restart semantics are not established."
                });
            TtGamesMeshAfIndexValueDiagnosticSummary diagnostics =
                TtGamesMeshAfIndexValueDiagnostics.Analyze(candidate, token);
            parts.Add(new PartReport(
                parser, markerOffset, partIndex, indexListId,
                indexListDataOffset,
                checked(indexListDataOffset + (long)firstIndex * 2),
                indexListDeclaredByteLength,
                firstIndex, indexCount, firstVertex, vertexCount,
                byteOrder, rawIndices.Take(16).ToArray(),
                diagnostics, candidate.Limitations));
            analyzedValues = checked(analyzedValues + indexCount);
        }
    }

    private static void VerifySource(
        Stream source,
        TtGamesGhGChunkInventory inventory,
        CancellationToken cancellationToken)
    {
        if (!source.CanRead || !source.CanSeek)
            throw new NotSupportedException("Index diagnostic export requires a readable, seekable source.");
        if (source.Length != inventory.SourceBytes)
            throw new InvalidDataException("Source file length changed after the inventory was created.");

        source.Position = 0;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }

        if (source.Length != inventory.SourceBytes)
            throw new IOException("Source file length changed while verifying index diagnostic input.");
        string sourceHash = Convert.ToHexString(hash.GetHashAndReset());
        if (!sourceHash.Equals(inventory.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Source file SHA-256 changed after the inventory was created.");
        cancellationToken.ThrowIfCancellationRequested();
        source.Position = 0;
    }
}
