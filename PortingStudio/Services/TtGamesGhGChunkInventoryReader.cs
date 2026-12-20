using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record TtGamesGhGChunkObservation(
    string FourCc, uint Version, long MarkerOffset, string VersionByteOrder,
    bool VersionKnownToCommunityTooling);

public sealed record TtGamesGhGInfoBlock(long MarkerOffset, uint Version, string Author, string Date);
public sealed record TtGamesGhGNameTableBlock(long MarkerOffset, uint Version, string RawText, IReadOnlyList<string> Names);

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
}

/// <summary>
/// Performs a bounded signature/version inventory of TT Games GHG/GSC resources.
/// It does not parse chunk payloads, decode geometry or certify a platform variant.
/// </summary>
public sealed class TtGamesGhGChunkInventoryReader
{
    public const long MaximumFileBytes = 512L * 1024 * 1024;
    public const int MaximumObservationsPerTag = 4096;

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

    public TtGamesGhGChunkInventory Read(
        string filePath, CancellationToken cancellationToken = default)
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

        byte[] bytes;
        using (var stream = new FileStream(
            fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan))
        {
            if (stream.Length is <= 0 or > MaximumFileBytes)
                throw new InvalidDataException("GHG/GSC source must be between 1 byte and 512 MiB.");
            long declaredLength = stream.Length;
            bytes = new byte[checked((int)declaredLength)];
            int offset = 0;
            while (offset < bytes.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read = stream.Read(bytes, offset, Math.Min(128 * 1024, bytes.Length - offset));
                if (read == 0)
                    throw new EndOfStreamException("GHG/GSC source ended before its declared file length.");
                offset = checked(offset + read);
            }
            if (stream.Length != declaredLength || offset != bytes.Length)
                throw new IOException("GHG/GSC source length changed while it was being read.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        ReadOnlySpan<byte> data = bytes;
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
        List<TtGamesGhGInfoBlock> infoBlocks = ReadInfoBlocks(data, markerOffsets["INFO"], metadataWarnings, cancellationToken);
        List<TtGamesGhGNameTableBlock> nameTables = ReadNameTables(data, markerOffsets["NTBL"], metadataWarnings, cancellationToken);
        var nuRenderMeshBlocks = new List<TtGamesNuRenderMeshBlockSummary>();
        var nuRenderMeshReader = new TtGamesNuRenderMeshBlockReader();
        foreach (TtGamesGhGChunkObservation meshChunk in mesh.Where(item => item.Version >= 0xAD))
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

        var warnings = new List<string>
        {
            "This is a marker/version inventory only. It does not validate chunk sizes, pointers, nested records, vertex/index buffers, skeletons or materials.",
            "The reversed FourCC byte markers and big-endian version words are community-derived observations; confirm them against the exact game/platform sample.",
            "A matching marker inside opaque payload bytes may be a false positive; offsets are leads for a full bounded chunk parser, not proof of chunk boundaries.",
            "INFO and NTBL candidates are tentatively parsed only when their documented metadata fields pass bounded length and UTF-8 checks; all other candidate markers remain inventory-only and outer block boundaries are not validated.",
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
        if (mesh.Any(item => item.Version == 0xAF))
            warnings.Add("MESH version 0xAF was reported by community DX11 extraction tooling; its presence alone does not prove a valid DX11 model.");

        return new(
            Path.GetFileName(fullPath), bytes.LongLength,
            Convert.ToHexString(SHA256.HashData(bytes)),
            resourceHeaders.AsReadOnly(), nu20Versions.AsReadOnly(),
            mesh.AsReadOnly(), txgh.AsReadOnly(), ivl5.AsReadOnly(),
            candidateChunks.AsReadOnly(), warnings.AsReadOnly())
        {
            InfoBlocks = infoBlocks.AsReadOnly(),
            NameTables = nameTables.AsReadOnly(),
            NuRenderMeshBlocks = nuRenderMeshBlocks.AsReadOnly()
        };
    }

    private const int MaximumMetadataStringBytes = 4 * 1024 * 1024;
    private const int MaximumNameTableEntries = 100_000;
    private static readonly System.Text.UTF8Encoding StrictUtf8 = new(false, true);

    private static List<TtGamesGhGInfoBlock> ReadInfoBlocks(
        ReadOnlySpan<byte> data, IReadOnlyList<long> offsets,
        List<string> warnings, CancellationToken cancellationToken)
    {
        var blocks = new List<TtGamesGhGInfoBlock>();
        foreach (long offset in offsets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                int cursor = checked((int)offset + 8);
                uint version = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(checked((int)offset + 4), 4));
                string author = ReadLengthPrefixedUtf8(data, ref cursor, "INFO author");
                string date = ReadLengthPrefixedUtf8(data, ref cursor, "INFO date");
                blocks.Add(new TtGamesGhGInfoBlock(offset, version, author, date));
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.DecoderFallbackException or OverflowException or ArgumentOutOfRangeException)
            {
                warnings.Add($"Candidate INFO marker at 0x{offset:X} was not parsed as a valid INFO block: {ex.Message}");
            }
        }
        return blocks;
    }

    private static List<TtGamesGhGNameTableBlock> ReadNameTables(
        ReadOnlySpan<byte> data, IReadOnlyList<long> offsets,
        List<string> warnings, CancellationToken cancellationToken)
    {
        var blocks = new List<TtGamesGhGNameTableBlock>();
        foreach (long offset in offsets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                int cursor = checked((int)offset + 8);
                uint version = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(checked((int)offset + 4), 4));
                string rawText = ReadLengthPrefixedUtf8(data, ref cursor, "NTBL name table");
                string[] names = rawText.Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (names.Length > MaximumNameTableEntries)
                    throw new InvalidDataException($"NTBL contains more than {MaximumNameTableEntries:N0} names.");
                blocks.Add(new TtGamesGhGNameTableBlock(
                    offset, version, rawText, Array.AsReadOnly(names)));
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.DecoderFallbackException or OverflowException or ArgumentOutOfRangeException)
            {
                warnings.Add($"Candidate NTBL marker at 0x{offset:X} was not parsed as a valid name table: {ex.Message}");
            }
        }
        return blocks;
    }

    private static string ReadLengthPrefixedUtf8(
        ReadOnlySpan<byte> data, ref int cursor, string label)
    {
        if (cursor < 0 || cursor > data.Length - 4)
            throw new InvalidDataException($"{label} is missing its 32-bit length.");
        uint length = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(cursor, 4));
        cursor = checked(cursor + 4);
        if (length > MaximumMetadataStringBytes)
            throw new InvalidDataException($"{label} length {length:N0} exceeds the {MaximumMetadataStringBytes:N0}-byte safety limit.");
        if (length > data.Length - cursor)
            throw new InvalidDataException($"{label} declares {length:N0} bytes but only {data.Length - cursor:N0} remain.");
        string value = StrictUtf8.GetString(data.Slice(cursor, checked((int)length)));
        cursor = checked(cursor + (int)length);
        return value;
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

        for (int cursor = 0; cursor <= data.Length - 4; cursor++)
        {
            if ((cursor & 0xFFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (!firstByteLookup.TryGetValue(data[cursor], out var candidates))
                continue;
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
        cancellationToken.ThrowIfCancellationRequested();
        return offsets;
    }
}
