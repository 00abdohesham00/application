using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.IO.MemoryMappedFiles;

namespace PortingStudio.Services;

public sealed record TtGamesGhGChunkObservation(
    string FourCc, uint Version, long MarkerOffset, string VersionByteOrder,
    bool VersionKnownToCommunityTooling);

public sealed record TtGamesGhGInfoBlock(long MarkerOffset, uint Version, string Author, string Date, string? LegoPartId, byte? LegacyUnknown);
public sealed record TtGamesGhGNameTableBlock(long MarkerOffset, uint Version, uint DataSize, string RawText);

public sealed record TtGamesLegacyDx11MeshAfObservation(
    long MarkerOffset, TtGamesDx11MeshAfSummary? Summary, string? Warning);

public sealed record TtGamesNxgMeshAfObservation(
    long MarkerOffset, TtGamesNxgMeshAfSummary? Summary, string? Warning);

public sealed record TtGamesGhGChunkInventory(
    string SourceFile, long SourceBytes, string SourceSha256,
    IReadOnlyList<long> ResourceHeaderMarkerOffsets,
    IReadOnlyList<uint> Nu20Versions,
    IReadOnlyList<TtGamesGhGChunkObservation> MeshChunks,
    IReadOnlyList<TtGamesGhGChunkObservation> TxghChunks,
    IReadOnlyList<TtGamesGhGChunkObservation> Ivl5Chunks,
    IReadOnlyList<TtGamesGhGChunkObservation> CandidateChunks,
    IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<TtGamesGhGInfoBlock> InfoBlocks { get; init; } = Array.Empty<TtGamesGhGInfoBlock>();
    public IReadOnlyList<TtGamesGhGNameTableBlock> NameTables { get; init; } = Array.Empty<TtGamesGhGNameTableBlock>();
    public IReadOnlyList<TtGamesNuRenderMeshBlockSummary> NuRenderMeshBlocks { get; init; } = Array.Empty<TtGamesNuRenderMeshBlockSummary>();
    public IReadOnlyList<TtGamesLegacyDx11MeshAfObservation> LegacyDx11MeshAfBlocks { get; init; } = Array.Empty<TtGamesLegacyDx11MeshAfObservation>();
    public IReadOnlyList<TtGamesNxgMeshAfObservation> NxgMeshAfBlocks { get; init; } = Array.Empty<TtGamesNxgMeshAfObservation>();
}

/// <summary>
/// Performs a bounded TT Games GHG/GSC marker inventory plus limited INFO/NTBL metadata.
/// Ambiguous MESH 0xAF layouts can be tried through separate opt-in DX11, NXG and NuRenderMesh diagnostics.
/// </summary>
public sealed class TtGamesGhGChunkInventoryReader
{
    public const long MaximumFileBytes = 512L * 1024 * 1024;
    public const int MaximumObservationsPerTag = 4096;
    public const int MaximumLegacyAfParseAttempts = 64;
    public const int MaximumNuRenderMeshParseAttempts = 64;

    private static readonly HashSet<uint> CommunityObservedMeshVersions =
    [
        0x04, 0x05, 0x2E, 0x2F, 0x30, 0xA9, 0xAA, 0xAF, 0xC8
    ];

    // Reversed on-disk spellings from the community-researched GHG/GSC structure.
    // These are candidate markers only: finding one in opaque bytes does not prove a chunk boundary.
    private static readonly (string FourCc, byte[] Marker)[] CandidateChunkMarkers =
    [
        ("INFO", "OFNI"u8.ToArray()), ("NTBL", "LBTN"u8.ToArray()),
        ("BNDS", "SDNB"u8.ToArray()), ("UMTL", "LTMU"u8.ToArray()),
        ("LMDT", "TDML"u8.ToArray()), ("CPUS", "SUPC"u8.ToArray()),
        ("DISP", "PSID"u8.ToArray()), ("TANB", "BNAT"u8.ToArray()),
        ("ALA3", "3ALA"u8.ToArray()), ("PORT", "TROP"u8.ToArray()),
        ("PINS", "SNIP"u8.ToArray()), ("BSCB", "BCSB"u8.ToArray()),
        ("OCCB", "BCCO"u8.ToArray()), ("IVOL", "LOVI"u8.ToArray()),
        ("HGOL", "LOGH"u8.ToArray()), ("META", "ATEM"u8.ToArray()),
        ("WMSH", "HSMW"u8.ToArray())
    ];

    public unsafe TtGamesGhGChunkInventory Read(
        string filePath, CancellationToken cancellationToken = default,
        bool includeLegacyDx11MeshAf = false, bool includeNxgMeshAf = false,
        bool includeNuRenderMeshAf = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(filePath);
        string extension = Path.GetExtension(fullPath);
        if (!extension.Equals(".ghg", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".gsc", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("TT Games chunk inventory accepts only .GHG or .GSC files.");
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("TT Games GHG/GSC source was not found.", fullPath);
        FileSystemPathSafety.RejectReparsePoints(fullPath, "TT Games GHG/GSC source");

        using var stream = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.RandomAccess);
        if (stream.Length is <= 0 or > MaximumFileBytes)
            throw new InvalidDataException("GHG/GSC source must be between 1 byte and 512 MiB.");
        long declaredLength = stream.Length;
        using var mappedFile = MemoryMappedFile.CreateFromFile(
            stream, null, 0, MemoryMappedFileAccess.Read,
            HandleInheritability.None, leaveOpen: true);
        using var view = mappedFile.CreateViewAccessor(
            0, declaredLength, MemoryMappedFileAccess.Read);
        byte* mappedPointer = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref mappedPointer);
        try
        {
            mappedPointer += checked((int)view.PointerOffset);
            cancellationToken.ThrowIfCancellationRequested();
            // The mapped span avoids allocating a managed byte[] up to 512 MiB.
            // No span or pointer escapes this method; the returned inventory owns
            // only validated metadata, offsets, hashes and decoded summaries.
            ReadOnlySpan<byte> data = new(mappedPointer, checked((int)declaredLength));
        var markerDefinitions = new List<(string FourCc, byte[] Marker)>
        {
            ("RESH", "HSER"u8.ToArray()),
            ("NU20", "02UN"u8.ToArray()),
            ("MESH", "HSEM"u8.ToArray()),
            ("TXGH", "HGXT"u8.ToArray()),
            ("IVL5", "5LVI"u8.ToArray())
        };
        markerDefinitions.AddRange(CandidateChunkMarkers);
        Dictionary<string, List<long>> markerOffsets =
            FindAllMarkers(data, markerDefinitions, cancellationToken);
        List<long> resourceHeaders = markerOffsets["RESH"];
        List<long> nu20Offsets = markerOffsets["NU20"];
        if (nu20Offsets.Count == 0)
            throw new InvalidDataException("GHG/GSC inventory did not find the expected 02UN resource marker.");

        var nu20Versions = new List<uint>(nu20Offsets.Count);
        foreach (long markerOffset in nu20Offsets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            nu20Versions.Add(ReadBigEndianVersion(data, markerOffset, "02UN"));
        }

        List<TtGamesGhGChunkObservation> mesh =
            ReadObservations(data, markerOffsets["MESH"], "MESH", cancellationToken);
        List<TtGamesGhGChunkObservation> txgh =
            ReadObservations(data, markerOffsets["TXGH"], "TXGH", cancellationToken);
        List<TtGamesGhGChunkObservation> ivl5 =
            ReadObservations(data, markerOffsets["IVL5"], "IVL5", cancellationToken);
        var candidateChunks = new List<TtGamesGhGChunkObservation>();
        int truncatedCandidateMarkers = 0;
        foreach (var candidate in CandidateChunkMarkers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (long offset in markerOffsets[candidate.FourCc])
            {
                if (offset > data.Length - 8)
                {
                    truncatedCandidateMarkers++;
                    continue;
                }
                candidateChunks.Add(new TtGamesGhGChunkObservation(
                    candidate.FourCc, ReadBigEndianVersion(data, offset, candidate.FourCc),
                    offset, "big-endian", false));
            }
        }
        candidateChunks.Sort((left, right) => left.MarkerOffset.CompareTo(right.MarkerOffset));

        var metadataWarnings = new List<string>();
        int aggregateMetadataStringBytes = 0;
        List<TtGamesGhGInfoBlock> infoBlocks = ReadInfoBlocks(
            data, markerOffsets["INFO"], metadataWarnings, cancellationToken,
            ref aggregateMetadataStringBytes);
        List<TtGamesGhGNameTableBlock> nameTables = ReadNameTables(
            data, markerOffsets["NTBL"], metadataWarnings, cancellationToken,
            ref aggregateMetadataStringBytes);
        var nuRenderMeshBlocks = new List<TtGamesNuRenderMeshBlockSummary>();
        var nuRenderMeshReader = new TtGamesNuRenderMeshBlockReader();
        TtGamesGhGChunkObservation[] nuRenderMeshCandidates = mesh.Where(
                item => item.Version >= 0xAD && (item.Version != 0xAF || includeNuRenderMeshAf))
            .Take(MaximumNuRenderMeshParseAttempts)
            .ToArray();
        foreach (TtGamesGhGChunkObservation meshChunk in nuRenderMeshCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                nuRenderMeshBlocks.Add(nuRenderMeshReader.Read(data, meshChunk.MarkerOffset, cancellationToken));
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or OverflowException)
            {
                metadataWarnings.Add($"Candidate MESH 0x{meshChunk.Version:X} at 0x{meshChunk.MarkerOffset:X} was not parsed as a bounded NuRenderMesh block: {ex.Message}");
            }
        }
        int skippedNuRenderMeshCandidates = mesh.Count(item =>
            item.Version >= 0xAD && (item.Version != 0xAF || includeNuRenderMeshAf)) - nuRenderMeshCandidates.Length;
        if (skippedNuRenderMeshCandidates > 0)
            metadataWarnings.Add(
                $"{skippedNuRenderMeshCandidates:N0} additional NuRenderMesh candidate(s) were not parsed because the {MaximumNuRenderMeshParseAttempts} attempt limit was reached.");

        var legacyDx11MeshAfBlocks = new List<TtGamesLegacyDx11MeshAfObservation>();
        if (includeLegacyDx11MeshAf)
        {
            var legacyReader = new TtGamesDx11MeshAfReader();
            TtGamesGhGChunkObservation[] legacyCandidates =
                mesh.Where(item => item.Version == 0xAF)
                    .Take(MaximumLegacyAfParseAttempts)
                    .ToArray();
            foreach (TtGamesGhGChunkObservation meshChunk in legacyCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    TtGamesDx11MeshAfSummary summary =
                        legacyReader.Read(data, meshChunk.MarkerOffset,
                            cancellationToken: cancellationToken);
                    legacyDx11MeshAfBlocks.Add(
                        new TtGamesLegacyDx11MeshAfObservation(meshChunk.MarkerOffset, summary, null));
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or OverflowException)
                {
                    string warning = $"Candidate MESH 0xAF at 0x{meshChunk.MarkerOffset:X} was not parsed as the experimental legacy part layout: {ex.Message}";
                    metadataWarnings.Add(warning);
                    legacyDx11MeshAfBlocks.Add(
                        new TtGamesLegacyDx11MeshAfObservation(meshChunk.MarkerOffset, null, warning));
                }
            }

            int skippedLegacyCandidates = mesh.Count(item => item.Version == 0xAF) - legacyCandidates.Length;
            if (skippedLegacyCandidates > 0)
                metadataWarnings.Add(
                    $"{skippedLegacyCandidates:N0} additional MESH 0xAF candidate(s) were not passed to the experimental parser because the {MaximumLegacyAfParseAttempts} attempt limit was reached.");
        }

        var nxgMeshAfBlocks = new List<TtGamesNxgMeshAfObservation>();
        if (includeNxgMeshAf)
        {
            var nxgReader = new TtGamesNxgMeshAfReader();
            TtGamesGhGChunkObservation[] nxgCandidates =
                mesh.Where(item => item.Version == 0xAF)
                    .Take(MaximumLegacyAfParseAttempts)
                    .ToArray();
            foreach (TtGamesGhGChunkObservation meshChunk in nxgCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    TtGamesNxgMeshAfSummary summary =
                        nxgReader.Read(data, meshChunk.MarkerOffset,
                            cancellationToken: cancellationToken);
                    nxgMeshAfBlocks.Add(
                        new TtGamesNxgMeshAfObservation(meshChunk.MarkerOffset, summary, null));
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or OverflowException)
                {
                    string warning = $"Candidate MESH 0xAF at 0x{meshChunk.MarkerOffset:X} was not parsed as the experimental NXG part layout: {ex.Message}";
                    metadataWarnings.Add(warning);
                    nxgMeshAfBlocks.Add(
                        new TtGamesNxgMeshAfObservation(meshChunk.MarkerOffset, null, warning));
                }
            }

            int skippedNxgCandidates = mesh.Count(item => item.Version == 0xAF) - nxgCandidates.Length;
            if (skippedNxgCandidates > 0)
                metadataWarnings.Add(
                    $"{skippedNxgCandidates:N0} additional MESH 0xAF candidate(s) were not passed to the experimental NXG parser because the {MaximumLegacyAfParseAttempts} attempt limit was reached.");
        }

        var warnings = new List<string>
        {
            "This is a bounded marker and metadata inventory. It validates candidate INFO/NTBL strings and supported NuRenderMesh-style MESH extents, but does not parse every chunk, pointer, vertex/index value, skeleton or material.",
            "The reversed FourCC byte markers and big-endian version words are community-derived observations; confirm them against the exact game/platform sample.",
            "A matching marker inside opaque payload bytes may be a false positive; offsets are leads for a full bounded chunk parser, not proof of chunk boundaries.",
            "INFO and NTBL candidates are tentatively parsed only when their versioned ASCII strings or bounded name-table regions pass validation; other candidate markers remain inventory-only and their chunk boundaries are not validated.",
            "No GHG/GSC geometry is decoded or converted to NXG, DX11, PSMB or Xbox 360 native resources."
        };
        if (truncatedCandidateMarkers > 0)
            warnings.Add($"{truncatedCandidateMarkers:N0} candidate marker(s) were too close to end-of-file to contain a complete version word and were skipped; candidate matches do not invalidate the resource.");
        warnings.AddRange(metadataWarnings);
        if (resourceHeaders.Count == 0)
            warnings.Add("No reversed RESH marker (HSER) was found; the expected outer resource-header signature was not confirmed.");
        if (mesh.Count == 0)
            warnings.Add("No reversed MESH marker (HSEM) was found; this may be a non-mesh resource or an unsupported layout.");
        if (mesh.Any(item => !item.VersionKnownToCommunityTooling))
            warnings.Add("At least one MESH version is not in the community extraction-tool version list.");
        bool hasAmbiguousAf = mesh.Any(item => item.Version == 0xAF);
        if (hasAmbiguousAf)
            warnings.Add("MESH version 0xAF appears in multiple community-described DX11, NXG and NuRenderMesh layouts; its presence alone does not identify a platform or parser.");
        if (hasAmbiguousAf && !includeLegacyDx11MeshAf && !includeNxgMeshAf && !includeNuRenderMeshAf)
            warnings.Add("No MESH 0xAF layout parser was selected. Ambiguous 0xAF candidates are intentionally left unparsed by default.");

        if (includeLegacyDx11MeshAf)
            warnings.Add("The experimental legacy DX11 MESH 0xAF parser was explicitly enabled. Version 0xAF overlaps with the newer NuRenderMesh-style layout; a successful structural parse is not proof of the correct game/platform variant or decoded geometry.");

        if (includeNxgMeshAf)
            warnings.Add("The experimental NXG MESH 0xAF parser was explicitly enabled. It is a separate target-side layout from the DX11 parser; version 0xAF alone does not identify the platform or prove that the selected parser matches the retail asset.");

        if (includeNuRenderMeshAf)
            warnings.Add("The experimental NuRenderMesh-style MESH 0xAF parser was explicitly enabled. Its layout overlaps in version coverage with legacy DX11 and NXG MESH 0xAF; parser success alone does not identify the platform or certify the interpretation.");

        return new(
            Path.GetFileName(fullPath), declaredLength,
            Convert.ToHexString(SHA256.HashData(data)),
            resourceHeaders.AsReadOnly(), nu20Versions.AsReadOnly(),
            mesh.AsReadOnly(), txgh.AsReadOnly(), ivl5.AsReadOnly(),
            candidateChunks.AsReadOnly(), warnings.AsReadOnly())
        {
            InfoBlocks = infoBlocks.AsReadOnly(),
            NameTables = nameTables.AsReadOnly(),
            NuRenderMeshBlocks = nuRenderMeshBlocks.AsReadOnly(),
            LegacyDx11MeshAfBlocks = legacyDx11MeshAfBlocks.AsReadOnly(),
            NxgMeshAfBlocks = nxgMeshAfBlocks.AsReadOnly()
        };
        }
        finally
        {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    private const int MaximumMetadataStringBytes = 4 * 1024 * 1024;
    public const int MaximumAggregateMetadataStringBytes = 16 * 1024 * 1024;

    private static List<TtGamesGhGInfoBlock> ReadInfoBlocks(
        ReadOnlySpan<byte> data, IReadOnlyList<long> offsets,
        List<string> warnings, CancellationToken cancellationToken,
        ref int aggregateMetadataStringBytes)
    {
        var blocks = new List<TtGamesGhGInfoBlock>();
        foreach (long offset in offsets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                int cursor = checked((int)offset + 8);
                uint version = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(checked((int)offset + 4), 4));
                int prefixBytes = version < 2 ? 4 : 2;
                string author = ReadSizedNullTerminatedAscii(
                    data, ref cursor, prefixBytes, "INFO author",
                    ref aggregateMetadataStringBytes);
                string date = ReadSizedNullTerminatedAscii(
                    data, ref cursor, prefixBytes, "INFO date",
                    ref aggregateMetadataStringBytes);
                string? legoPartId = null;
                byte? legacyUnknown = null;
                if (version > 1)
                    legoPartId = ReadSizedNullTerminatedAscii(
                        data, ref cursor, 2, "INFO LEGO part ID",
                        ref aggregateMetadataStringBytes);
                else
                {
                    if (cursor >= data.Length)
                        throw new InvalidDataException("INFO legacy trailing byte is missing.");
                    legacyUnknown = data[cursor++];
                }
                blocks.Add(new TtGamesGhGInfoBlock(offset, version, author, date, legoPartId, legacyUnknown));
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException or ArgumentOutOfRangeException)
            {
                warnings.Add($"Candidate INFO marker at 0x{offset:X} was not parsed as a valid INFO block: {ex.Message}");
            }
        }
        return blocks;
    }

    private static List<TtGamesGhGNameTableBlock> ReadNameTables(
        ReadOnlySpan<byte> data, IReadOnlyList<long> offsets,
        List<string> warnings, CancellationToken cancellationToken,
        ref int aggregateMetadataStringBytes)
    {
        var blocks = new List<TtGamesGhGNameTableBlock>();
        foreach (long offset in offsets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                int cursor = checked((int)offset + 8);
                uint version = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(checked((int)offset + 4), 4));
                if (cursor > data.Length - 4)
                    throw new InvalidDataException("NTBL name-table byte size is missing.");
                uint size = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(cursor, 4));
                cursor = checked(cursor + 4);
                if (size > MaximumMetadataStringBytes)
                    throw new InvalidDataException($"NTBL name-table size {size:N0} exceeds the {MaximumMetadataStringBytes:N0}-byte per-table safety limit.");
                if (size > MaximumAggregateMetadataStringBytes - aggregateMetadataStringBytes)
                    throw new InvalidDataException(
                        $"NTBL name-table would exceed the {MaximumAggregateMetadataStringBytes:N0}-byte aggregate metadata-string safety limit.");
                if (size > data.Length - cursor)
                    throw new InvalidDataException($"NTBL name table declares {size:N0} bytes but only {data.Length - cursor:N0} remain.");
                ReadOnlySpan<byte> raw = data.Slice(cursor, checked((int)size));
                if (raw.Length > 0 && raw[^1] != 0)
                    throw new InvalidDataException("NTBL name-table byte region does not end with a null terminator.");
                blocks.Add(new TtGamesGhGNameTableBlock(offset, version, size, System.Text.Encoding.ASCII.GetString(raw)));
                aggregateMetadataStringBytes = checked(aggregateMetadataStringBytes + (int)size);
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException or ArgumentOutOfRangeException)
            {
                warnings.Add($"Candidate NTBL marker at 0x{offset:X} was not parsed as a valid name table: {ex.Message}");
            }
        }
        return blocks;
    }

    private static string ReadSizedNullTerminatedAscii(
        ReadOnlySpan<byte> data, ref int cursor, int prefixBytes, string label,
        ref int aggregateMetadataStringBytes)
    {
        if (prefixBytes == 4)
        {
            if (cursor < 0 || cursor > data.Length - 4)
                throw new InvalidDataException($"{label} length prefix is missing.");
        }
        else if (prefixBytes == 2)
        {
            if (cursor < 0 || cursor > data.Length - 2)
                throw new InvalidDataException($"{label} length prefix is missing.");
        }
        else
            throw new ArgumentOutOfRangeException(nameof(prefixBytes));

        uint size = prefixBytes == 4
            ? BinaryPrimitives.ReadUInt32BigEndian(data.Slice(cursor, 4))
            : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(cursor, 2));
        cursor = checked(cursor + prefixBytes);
        if (size is 0 or > MaximumMetadataStringBytes)
            throw new InvalidDataException($"{label} length {size:N0} is outside the supported 1-byte to {MaximumMetadataStringBytes:N0}-byte range.");
        if (size > data.Length - cursor)
            throw new InvalidDataException($"{label} declares {size:N0} bytes but only {data.Length - cursor:N0} remain.");
        if (size > MaximumAggregateMetadataStringBytes - aggregateMetadataStringBytes)
            throw new InvalidDataException(
                $"{label} would exceed the {MaximumAggregateMetadataStringBytes:N0}-byte aggregate metadata-string safety limit.");

        ReadOnlySpan<byte> encoded = data.Slice(cursor, checked((int)size));
        if (encoded[^1] != 0 || encoded[..^1].IndexOf((byte)0) >= 0)
            throw new InvalidDataException($"{label} is not a single size-prefixed null-terminated string.");
        cursor = checked(cursor + (int)size);
        aggregateMetadataStringBytes = checked(aggregateMetadataStringBytes + (int)size);
        return System.Text.Encoding.ASCII.GetString(encoded[..^1]);
    }

    private static List<TtGamesGhGChunkObservation> ReadObservations(
        ReadOnlySpan<byte> data, IReadOnlyList<long> offsets, string fourCc,
        CancellationToken cancellationToken)
    {
        var observations = new List<TtGamesGhGChunkObservation>(offsets.Count);
        foreach (long offset in offsets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint version = ReadBigEndianVersion(data, offset, fourCc);
            observations.Add(new(
                fourCc, version, offset, "big-endian",
                fourCc == "MESH" && CommunityObservedMeshVersions.Contains(version)));
        }
        return observations;
    }

    private static uint ReadBigEndianVersion(
        ReadOnlySpan<byte> data, long markerOffset, string fourCc)
    {
        if (markerOffset < 0 || markerOffset > data.Length - 8)
            throw new InvalidDataException(
                $"GHG/GSC {fourCc} marker at 0x{markerOffset:X} has no complete version word.");
        return BinaryPrimitives.ReadUInt32BigEndian(
            data.Slice(checked((int)markerOffset + 4), 4));
    }

    private static Dictionary<string, List<long>> FindAllMarkers(
        ReadOnlySpan<byte> data,
        IReadOnlyList<(string FourCc, byte[] Marker)> markerDefinitions,
        CancellationToken cancellationToken)
    {
        var offsets = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        var firstByteLookup = new Dictionary<byte, List<(string FourCc, byte[] Marker)>>();
        foreach ((string fourCc, byte[] marker) in markerDefinitions)
        {
            if (marker.Length != 4 || offsets.ContainsKey(fourCc))
                throw new InvalidOperationException("GHG/GSC marker definitions must have unique FourCCs and four-byte signatures.");
            offsets.Add(fourCc, new List<long>());
            if (!firstByteLookup.TryGetValue(marker[0], out var candidates))
            {
                candidates = new List<(string FourCc, byte[] Marker)>();
                firstByteLookup.Add(marker[0], candidates);
            }
            candidates.Add((fourCc, marker));
        }

        SearchValues<byte> firstByteSearch = SearchValues.Create(firstByteLookup.Keys.ToArray());
        int cursor = 0;
        while (cursor <= data.Length - 4)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Search in bounded windows so cancellation remains responsive while
            // IndexOfAny uses the runtime's vectorized byte-search implementation.
            int availableStarts = data.Length - cursor - 3;
            int windowLength = Math.Min(64 * 1024, availableStarts);
            int relativeMatch = data.Slice(cursor, windowLength).IndexOfAny(firstByteSearch);
            if (relativeMatch < 0)
            {
                cursor += windowLength;
                continue;
            }

            cursor += relativeMatch;
            if (firstByteLookup.TryGetValue(data[cursor], out var candidates))
            {
                foreach ((string fourCc, byte[] marker) in candidates)
                {
                    if (!data.Slice(cursor, 4).SequenceEqual(marker))
                        continue;
                    List<long> matches = offsets[fourCc];
                    matches.Add(cursor);
                    if (matches.Count > MaximumObservationsPerTag)
                        throw new InvalidDataException(
                            $"GHG/GSC {fourCc} marker inventory exceeds the {MaximumObservationsPerTag} observation limit.");
                }
            }
            cursor++;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return offsets;
    }
}
