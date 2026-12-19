using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PortingStudio.Services;

public sealed record TtGamesDecodedAssetFinding(
    uint RecordIndex,
    string FileName,
    long Length,
    string Sha256,
    string DetectedFormat,
    string SuggestedExtension,
    string Confidence,
    string Assessment);

public sealed record TtGamesDecodedAssetInventoryReport(
    string SourceDirectory,
    int FilesInspected,
    long BytesInspected,
    int RecognizedFiles,
    int UnknownFiles,
    string ReportPath,
    IReadOnlyList<TtGamesDecodedAssetFinding> Findings,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Identifies common asset/container signatures in already-decoded TT Games DAT
/// records. This is conservative triage only: it never renames or rewrites source
/// files and does not claim that an unknown payload is corrupt.
/// </summary>
public sealed class TtGamesDecodedAssetIdentifier
{
    public const int MaximumFiles = 100_000;
    public const long MaximumAggregateBytes = 2L * 1024 * 1024 * 1024;
    public const int MaximumSignatureBytes = 64 * 1024;
    public const string ReportFileName = "asset-identification.json";

    public TtGamesDecodedAssetInventoryReport Identify(
        string decodedDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(decodedDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        string root = Path.GetFullPath(decodedDirectory);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Decoded-record directory was not found: {root}");
        FileSystemPathSafety.RejectReparsePoints(root, "Decoded-record directory");

        var discoveredFiles = new List<string>();
        foreach (string candidate in Directory.EnumerateFiles(root, "record-*.decoded.bin", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            discoveredFiles.Add(candidate);
            if (discoveredFiles.Count > MaximumFiles)
                throw new InvalidDataException($"Decoded asset identification exceeds {MaximumFiles:N0} files.");
        }
        discoveredFiles.Sort(StringComparer.OrdinalIgnoreCase);
        string[] files = discoveredFiles.ToArray();

        long total = 0;
        var findings = new List<TtGamesDecodedAssetFinding>(files.Length);
        foreach (string path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileSystemPathSafety.RejectReparsePoints(path, "Decoded record");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan);
            long length = stream.Length;
            total = checked(total + length);
            if (length <= 0)
                throw new InvalidDataException($"Decoded record is empty: {Path.GetFileName(path)}");
            if (total > MaximumAggregateBytes)
                throw new InvalidDataException($"Decoded asset identification exceeds the {MaximumAggregateBytes:N0}-byte aggregate limit.");

            byte[] prefix = new byte[checked((int)Math.Min(length, MaximumSignatureBytes))];
            stream.ReadExactly(prefix);
            string hash = ComputeSha256(stream, cancellationToken);
            var detected = Detect(prefix, length);
            uint index = ParseIndex(Path.GetFileName(path));
            findings.Add(new(index, Path.GetFileName(path), length, hash,
                detected.Format, detected.Extension, detected.Confidence, detected.Assessment));
        }

        cancellationToken.ThrowIfCancellationRequested();
        string reportPath = Path.Combine(root, ReportFileName);
        string temporary = Path.Combine(root, $".{ReportFileName}.{Guid.NewGuid():N}.partial");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 32 * 1024, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(output, new
                {
                    schemaVersion = 1,
                    format = "tt-games-decoded-asset-identification",
                    sourceDirectory = Path.GetFileName(root),
                    filesInspected = findings.Count,
                    bytesInspected = total,
                    recognizedFiles = findings.Count(item => item.DetectedFormat != "Unknown"),
                    unknownFiles = findings.Count(item => item.DetectedFormat == "Unknown"),
                    interpretation = "Signature-based format triage only. Original game paths, semantic validity and runtime compatibility are not established.",
                    findings
                }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                output.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, reportPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            throw;
        }

        int recognized = findings.Count(item => item.DetectedFormat != "Unknown");
        return new(root, findings.Count, total, recognized, findings.Count - recognized,
            reportPath, findings.AsReadOnly(), new[]
            {
                "Recognized signatures do not prove that payload contents are complete or valid.",
                "Unknown records remain unchanged; no original filenames or directory structure are inferred.",
                "DDS, GLB, PNG, JPEG, ZIP and other containers require their dedicated validators before conversion."
            });
    }

    private static (string Format, string Extension, string Confidence, string Assessment) Detect(
        ReadOnlySpan<byte> data, long length)
    {
        if (data.Length >= 16 && data.Slice(8, 4).SequenceEqual(".CC4"u8) &&
            data.Slice(12, 4).SequenceEqual("0TAD"u8))
            return ("TT Games CC4 DAT/HDR metadata", ".cc4", "high", "CC4/0TAD metadata signature found; inspect the companion DAT/HDR structure before extraction.");
        if (data.Length >= 20 && data.Slice(4, 4).SequenceEqual(".CC4"u8) &&
            data.IndexOf("HSERHSER"u8) >= 0)
            return ("TT Games NuResource candidate", ".cc4", "high", "CC4 plus paired HSER resource-header signatures found; use a title/resource-specific parser before interpreting payloads.");
        if (data.Length >= 4 && data[..4].SequenceEqual("DDS "u8))
            return ("DirectDraw Surface", ".dds", "high", "DDS signature found; run the DDS structural inspector before texture conversion.");
        if (data.Length >= 8 && data[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return ("PNG image", ".png", "high", "PNG signature found; image decoding and dimensions are not yet validated.");
        if (data.Length >= 3 && data[0] == 0xff && data[1] == 0xd8 && data[2] == 0xff)
            return ("JPEG image", ".jpg", "high", "JPEG signature found; image decoding is not yet validated.");
        if (data.Length >= 12 && data[..4].SequenceEqual("glTF"u8) &&
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)) == 2)
            return ("glTF binary", ".glb", "high", "GLB v2 signature found; declared total length and chunks need GLB importer validation.");
        if (data.Length >= 4 && data[..4].SequenceEqual("PK\u0003\u0004"u8))
            return ("ZIP archive", ".zip", "high", "ZIP local-file header found; archive inventory and extraction safeguards are required.");
        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
            return ("WebP image", ".webp", "high", "RIFF/WEBP signature found; decoding is not provided by this identifier.");
        if (data.Length >= 12 && data[..12].SequenceEqual(new byte[] { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A }))
            return ("KTX2 texture", ".ktx2", "high", "KTX2 signature found; format and level index need a dedicated validator.");
        if (data.Length >= 18 && (data[2] is 2 or 3 or 10 or 11) &&
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(12, 2)) is > 0 and <= 32768 && System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(14, 2)) is > 0 and <= 32768 &&
            data[16] is 8 or 16 or 24 or 32)
            return ("TGA image candidate", ".tga", "medium", "TGA header fields are plausible; TGA has no fixed magic signature, so verify dimensions and pixel layout.");
        if (data.Length >= 4 && data[..4].SequenceEqual("OggS"u8))
            return ("Ogg media container", ".ogg", "high", "Ogg capture pattern found; stream codec and validity are not inspected.");
        if (data.Length >= 4 && data[..4].SequenceEqual("fLaC"u8))
            return ("FLAC audio", ".flac", "high", "FLAC signature found; metadata and frames are not inspected.");
        if (LooksLikeText(data))
        {
            string text = Encoding.UTF8.GetString(data);
            if (text.Contains("\nv ", StringComparison.Ordinal) || text.StartsWith("v ", StringComparison.Ordinal))
                return ("Wavefront OBJ candidate", ".obj", "medium", "Text resembles Wavefront OBJ geometry; full-file syntax and referenced materials need validation.");
            if (text.Contains("newmtl ", StringComparison.Ordinal))
                return ("Wavefront MTL candidate", ".mtl", "medium", "Text resembles Wavefront MTL materials; texture paths and material semantics need validation.");
            if (text.TrimStart().StartsWith("{", StringComparison.Ordinal) &&
                text.Contains("\"asset\"", StringComparison.Ordinal))
                return ("glTF JSON candidate", ".gltf", "medium", "JSON resembles glTF; schema, buffers and external dependencies need validation.");
        }
        return ("Unknown", ".bin", "none", $"No supported signature was recognized in the first {data.Length:N0} bytes of a {length:N0}-byte record.");
    }

    private static string ComputeSha256(FileStream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static bool LooksLikeText(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || data.Contains((byte)0)) return false;
        int printable = 0;
        foreach (byte value in data)
            if (value is 9 or 10 or 13 || value >= 32) printable++;
        return printable * 100L / data.Length >= 90;
    }

    private static uint ParseIndex(string fileName)
    {
        const string prefix = "record-";
        const string suffix = ".decoded.bin";
        if (!fileName.StartsWith(prefix, StringComparison.Ordinal) ||
            !fileName.EndsWith(suffix, StringComparison.Ordinal) ||
            !uint.TryParse(fileName.AsSpan(prefix.Length, fileName.Length - prefix.Length - suffix.Length),
                out uint index))
            throw new InvalidDataException($"Decoded record filename is not in the expected indexed form: {fileName}");
        return index;
    }

}
