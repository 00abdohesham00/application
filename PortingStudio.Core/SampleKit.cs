using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortingStudio.Core;

public sealed record HeadSliceRequest(string Path, long MaxBytes);

public sealed record SampleKitOptions
{
    public int PerSignatureCount { get; init; } = 5;
    public long MaxTotalBytes { get; init; } = 100L * 1024 * 1024;
    public long MaxEntryBytes { get; init; } = 32L * 1024 * 1024;
    public IReadOnlyList<HeadSliceRequest> HeadSlices { get; init; } = Array.Empty<HeadSliceRequest>();
    public string Label { get; init; } = "kit";
}

public sealed record KitFile(string File, string Kind, string? SourcePath, long SourceOffset, long Length, string Sha256, string? Signature);
public sealed record KitSkip(string SourcePath, string Reason);
public sealed record KitManifest(string Schema, string ToolVersion, string Label, string ContainerId, long TotalBytes, IReadOnlyList<KitFile> Files, IReadOnlyList<KitSkip> Skipped);

/// <summary>Builds a small, hashed, verifiable sample kit from any container (solves the "game too large to upload" problem).</summary>
public static class SampleKitExporter
{
    public const string ManifestName = "kit-manifest.json";
    public const string ReadmeName = "README.txt";

    public static KitManifest Export(ISourceContainer container, string outputDirectory, SampleKitOptions options, CancellationToken ct = default)
    {
        if (options.PerSignatureCount < 1 || options.PerSignatureCount > 1000) throw new ArgumentOutOfRangeException(nameof(options), "PerSignatureCount must be 1..1000.");
        var finalDir = Path.GetFullPath(outputDirectory);
        SafeIo.ThrowIfReparseInChain(finalDir);
        if (Directory.Exists(finalDir) || File.Exists(finalDir)) throw new IOException("Output already exists; refusing to overwrite.");
        var staging = finalDir + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            var files = new List<KitFile>(); var skipped = new List<KitSkip>();
            long total = 0;
            var entries = container.Enumerate(ct);

            foreach (var e in entries.Where(x => x.IsEncrypted)) skipped.Add(new KitSkip(e.LogicalPath, "encrypted entry is listed but never copied"));
            var candidates = entries.Where(x => !x.IsEncrypted).ToList();

            foreach (var group in candidates.GroupBy(x => x.Signature).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                int taken = 0, idx = 0;
                foreach (var e in group.OrderBy(x => x.Length).ThenBy(x => x.LogicalPath, StringComparer.Ordinal))
                {
                    ct.ThrowIfCancellationRequested();
                    if (taken >= options.PerSignatureCount) { skipped.Add(new KitSkip(e.LogicalPath, "per-signature limit reached")); continue; }
                    if (e.Length > options.MaxEntryBytes) { skipped.Add(new KitSkip(e.LogicalPath, $"larger than per-entry cap ({options.MaxEntryBytes} bytes)")); continue; }
                    if (total + e.Length > options.MaxTotalBytes) { skipped.Add(new KitSkip(e.LogicalPath, "total size cap reached")); continue; }
                    var rel = $"records/{PathGuard.ToSafeFileName(group.Key)}/{idx++:D3}_{PathGuard.ToSafeFileName(Path.GetFileName(e.LogicalPath))}.raw";
                    var dest = Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    string sha;
                    using (var src = container.Open(e))
                    using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        CopyExact(src, dst, e.Length, ct);
                    }
                    sha = SafeIo.Sha256HexOfFile(dest, ct);
                    files.Add(new KitFile(rel, "record", e.LogicalPath, e.Offset, e.Length, sha, e.Signature));
                    total += e.Length; taken++;
                }
            }

            foreach (var req in options.HeadSlices)
            {
                ct.ThrowIfCancellationRequested();
                var full = Path.GetFullPath(req.Path);
                SafeIo.ThrowIfReparseInChain(full);
                if (!File.Exists(full)) { skipped.Add(new KitSkip(req.Path, "head-slice source not found")); continue; }
                var len = Math.Min(new FileInfo(full).Length, req.MaxBytes);
                if (total + len > options.MaxTotalBytes) { skipped.Add(new KitSkip(req.Path, "total size cap reached")); continue; }
                var rel = $"containers/{PathGuard.ToSafeFileName(Path.GetFileName(full))}.head.bin";
                var dest = Path.Combine(staging, "containers", Path.GetFileName(rel));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using (var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None)) CopyExact(src, dst, len, ct);
                files.Add(new KitFile(rel, "head-slice", full, 0, len, SafeIo.Sha256HexOfFile(dest, ct), null));
                total += len;
            }

            var manifest = new KitManifest("samplekit.v1", PipelineRunner.ToolVersion, options.Label, container.Id, total, files, skipped);
            File.WriteAllBytes(Path.Combine(staging, ManifestName), JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
            File.WriteAllText(Path.Combine(staging, ReadmeName),
                "Sample kit produced by PortingStudio.Core.\n" +
                "Contains the smallest records per content signature plus optional container head slices, each with SHA-256.\n" +
                "Encrypted entries are never copied. Run SampleKitVerifier to re-check integrity.\n" +
                "Skipped entries and reasons are listed in kit-manifest.json.\n");
            if (Directory.Exists(finalDir)) throw new IOException("Output appeared during export; refusing to overwrite.");
            Directory.Move(staging, finalDir);
            return manifest;
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static void CopyExact(Stream src, Stream dst, long count, CancellationToken ct)
    {
        var buf = new byte[1 << 16]; long left = count;
        while (left > 0)
        {
            ct.ThrowIfCancellationRequested();
            int n = src.Read(buf, 0, (int)Math.Min(buf.Length, left));
            if (n <= 0) throw new IOException("Source ended before the declared length.");
            dst.Write(buf, 0, n); left -= n;
        }
    }
}

public sealed record KitVerification(bool Ok, IReadOnlyList<string> Problems);

public static class SampleKitVerifier
{
    public static KitVerification Verify(string kitDirectory, CancellationToken ct = default)
    {
        var problems = new List<string>();
        var root = Path.GetFullPath(kitDirectory);
        var manPath = Path.Combine(root, SampleKitExporter.ManifestName);
        if (!File.Exists(manPath)) return new KitVerification(false, new[] { "manifest missing" });
        KitManifest? m;
        try
        {
            var bytes = File.ReadAllBytes(manPath);
            if (bytes.Length > 64 * 1024 * 1024) return new KitVerification(false, new[] { "manifest too large" });
            SafeIo.RejectDuplicateJsonProperties(bytes);
            m = JsonSerializer.Deserialize<KitManifest>(bytes, SampleKitExporter.Json);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        { return new KitVerification(false, new[] { "manifest unreadable: " + ex.Message }); }
        if (m is null || m.Schema != "samplekit.v1" || m.Files is null || m.Skipped is null) return new KitVerification(false, new[] { "unsupported or incomplete manifest" });

        var expected = new HashSet<string>(StringComparer.Ordinal) { SampleKitExporter.ManifestName, SampleKitExporter.ReadmeName };
        long sum = 0;
        foreach (var f in m.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (!PathGuard.IsSafeRelative(f.File, out var why)) { problems.Add($"unsafe path '{f.File}': {why}"); continue; }
            if (!expected.Add(f.File)) { problems.Add("duplicate file entry: " + f.File); continue; }
            var full = Path.Combine(root, f.File.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) { problems.Add("missing file: " + f.File); continue; }
            if (SafeIo.IsReparsePoint(full)) { problems.Add("reparse point: " + f.File); continue; }
            var len = new FileInfo(full).Length;
            if (len != f.Length) problems.Add($"length mismatch: {f.File} ({len} vs {f.Length})");
            if (!string.Equals(SafeIo.Sha256HexOfFile(full, ct), f.Sha256, StringComparison.OrdinalIgnoreCase)) problems.Add("hash mismatch: " + f.File);
            sum += f.Length;
        }
        if (sum != m.TotalBytes) problems.Add($"total bytes {sum} != manifest {m.TotalBytes}");
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = PathGuard.Normalize(Path.GetRelativePath(root, path));
            if (!expected.Contains(rel)) problems.Add("unexpected file: " + rel);
        }
        return new KitVerification(problems.Count == 0, problems);
    }
}
