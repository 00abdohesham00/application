using System.Security.Cryptography;

namespace PortingStudio.Services;

public sealed record Ps4PkgEntryFingerprint(
    uint EntryId,
    string EntryName,
    uint Offset,
    uint Size,
    bool IsEncrypted,
    string RawPayloadSha256);

public sealed record Ps4PkgFingerprintReport(
    int SchemaVersion,
    string SourceFileName,
    long SourceLength,
    string ContentId,
    int EntryCount,
    long BytesHashed,
    int EncryptedEntryCount,
    IReadOnlyList<Ps4PkgEntryFingerprint> Entries,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Computes SHA-256 fingerprints of raw PKG entry payloads. Encrypted payloads
/// are hashed as stored bytes; this service never decrypts, extracts, or alters
/// package content.
/// </summary>
public sealed class Ps4PkgEntryFingerprintService
{
    public const int MaximumEntries = 100_000;
    public const long MaximumAggregateBytes = 2L * 1024 * 1024 * 1024;
    private const int BufferSize = 128 * 1024;

    private readonly Ps4PkgHeaderInspector _inspector;

    public Ps4PkgEntryFingerprintService(Ps4PkgHeaderInspector? inspector = null)
        => _inspector = inspector ?? new Ps4PkgHeaderInspector();

    public Ps4PkgFingerprintReport Fingerprint(
        string pkgPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pkgPath);
        cancellationToken.ThrowIfCancellationRequested();

        string source = Path.GetFullPath(pkgPath);
        if (!File.Exists(source))
            throw new FileNotFoundException("PS4 PKG source file was not found.", source);
        FileSystemPathSafety.RejectReparsePoints(source, "PS4 PKG fingerprint source");

        // Hold a read-only handle while validating and hashing. This prevents a
        // concurrent writer from changing payload bytes during the operation.
        using var stream = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.RandomAccess);
        long sourceLength = stream.Length;

        Ps4PkgHeaderReport header = _inspector.Inspect(source, cancellationToken);
        IReadOnlyList<Ps4PkgEntryReport> entries = _inspector.ReadEntries(source, cancellationToken);
        if (stream.Length != sourceLength || header.ActualPackageSize != sourceLength)
            throw new IOException("The PS4 PKG source length changed during fingerprint validation.");
        if (entries.Count > MaximumEntries)
            throw new InvalidDataException($"PKG entry count exceeds the {MaximumEntries:N0}-entry fingerprint limit.");

        long aggregateBytes = 0;
        foreach (Ps4PkgEntryReport entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            aggregateBytes = checked(aggregateBytes + entry.Size);
            if (aggregateBytes > MaximumAggregateBytes)
                throw new InvalidDataException($"PKG payload bytes exceed the {MaximumAggregateBytes:N0}-byte aggregate fingerprint limit.");
        }

        var fingerprints = new List<Ps4PkgEntryFingerprint>(entries.Count);
        byte[] buffer = new byte[BufferSize];
        foreach (Ps4PkgEntryReport entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.Position = entry.Offset;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long remaining = entry.Size;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int requested = (int)Math.Min(buffer.Length, remaining);
                int read = stream.Read(buffer, 0, requested);
                if (read == 0)
                    throw new EndOfStreamException($"PKG entry 0x{entry.Id:X4} ended before its declared payload size.");
                hash.AppendData(buffer, 0, read);
                remaining -= read;
            }

            fingerprints.Add(new Ps4PkgEntryFingerprint(
                entry.Id, entry.KnownName, entry.Offset, entry.Size, entry.IsEncrypted,
                Convert.ToHexString(hash.GetHashAndReset())));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new Ps4PkgFingerprintReport(
            SchemaVersion: 1,
            SourceFileName: Path.GetFileName(source),
            SourceLength: sourceLength,
            ContentId: header.ContentId,
            EntryCount: fingerprints.Count,
            BytesHashed: aggregateBytes,
            EncryptedEntryCount: fingerprints.Count(entry => entry.IsEncrypted),
            Entries: fingerprints.AsReadOnly(),
            Limitations:
            [
                "SHA-256 values cover raw stored entry payload bytes, not decrypted or decompressed content.",
                "Encrypted entries are fingerprinted without attempting decryption or license bypass.",
                "The report does not establish authenticity, package signature validity, or game/runtime compatibility.",
                "The 2 GiB aggregate read limit bounds work; packages exceeding it are rejected rather than partially fingerprinted."
            ]);
    }
}
