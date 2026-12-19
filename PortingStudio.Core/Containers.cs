using System.Security.Cryptography;
using System.Text;

namespace PortingStudio.Core;

/// <param name="Signature">Content-derived type tag (e.g. "dds", "png") or "unknown"; never inferred from the file name.</param>
public sealed record ContainerEntry(string LogicalPath, long Offset, long Length, string Signature, bool IsEncrypted = false);

/// <summary>A read-only source of entries: a loose folder, a DAT/HDR pair, a PKG, etc.</summary>
public interface ISourceContainer
{
    string Id { get; }
    IReadOnlyList<ContainerEntry> Enumerate(CancellationToken ct);
    /// <summary>Opens exactly the entry's bytes, read-only.</summary>
    Stream Open(ContainerEntry entry);
}

public static class Signatures
{
    public static string Identify(ReadOnlySpan<byte> h)
    {
        if (h.Length >= 4 && h[0] == 'D' && h[1] == 'D' && h[2] == 'S' && h[3] == ' ') return "dds";
        if (h.Length >= 8 && h[0] == 0x89 && h[1] == 'P' && h[2] == 'N' && h[3] == 'G') return "png";
        if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return "jpeg";
        if (h.Length >= 4 && h[0] == 'g' && h[1] == 'l' && h[2] == 'T' && h[3] == 'F') return "glb";
        if (h.Length >= 2 && h[0] == 'B' && h[1] == 'M') return "bmp";
        if (h.Length >= 4 && h[0] == 'T' && h[1] == 'X' && h[2] == 'S' && h[3] == 'H') return "tsh";
        if (h.Length >= 4 && h[0] == 'C' && h[1] == 'C' && h[2] == '4') return "cc4";
        if (h.Length >= 2 && h[0] == 'P' && (h[1] == '3' || h[1] == '6')) return "ppm";
        return "unknown";
    }
}

/// <summary>Folder container that refuses symlinks/reparse points and unsafe names.</summary>
public sealed class LooseFolderContainer : ISourceContainer
{
    private readonly string _root;
    private string? _id;
    public LooseFolderContainer(string root)
    {
        _root = Path.GetFullPath(root);
        if (!Directory.Exists(_root)) throw new DirectoryNotFoundException(_root);
        SafeIo.ThrowIfReparseInChain(_root);
    }
    public string Id => _id ??= "folder:" + SafeIo.Sha256Hex(Encoding.UTF8.GetBytes(string.Join("\n", Enumerate(CancellationToken.None).Select(e => e.LogicalPath + "|" + e.Length))))[..16];

    public IReadOnlyList<ContainerEntry> Enumerate(CancellationToken ct)
    {
        var list = new List<ContainerEntry>();
        var stack = new Stack<string>(); stack.Push(_root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            foreach (var d in Directory.EnumerateDirectories(dir)) { if (SafeIo.IsReparsePoint(d)) continue; stack.Push(d); }
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (SafeIo.IsReparsePoint(f)) continue;
                var rel = PathGuard.Normalize(Path.GetRelativePath(_root, f));
                if (!PathGuard.IsSafeRelative(rel, out _)) continue;
                var len = new FileInfo(f).Length;
                var head = new byte[16]; int n;
                using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read)) n = fs.Read(head, 0, head.Length);
                list.Add(new ContainerEntry(rel, 0, len, Signatures.Identify(head.AsSpan(0, n))));
            }
        }
        list.Sort((a, b) => string.CompareOrdinal(a.LogicalPath, b.LogicalPath));
        return list;
    }

    public Stream Open(ContainerEntry entry)
    {
        if (!PathGuard.IsSafeRelative(entry.LogicalPath, out var why)) throw new IOException("Unsafe entry path: " + why);
        var full = Path.GetFullPath(Path.Combine(_root, entry.LogicalPath));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new IOException("Entry escapes container root.");
        SafeIo.ThrowIfReparseInChain(full);
        return new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
    }
}

// ---------------- decoders ----------------

public sealed record DecodeResult(AssetScene? Fragment, IReadOnlyList<AssetWarning> Warnings, IReadOnlyList<LossRecord> Losses,
    IReadOnlyDictionary<string, byte[]> UnknownSections);

public interface IResourceDecoder
{
    string ResourceType { get; }
    DecoderInfo Info { get; }
    DecodeResult Decode(ReadOnlyMemory<byte> data, ContainerEntry entry, CancellationToken ct);
}

public enum SupportLevel { Unsupported, SyntheticOnly, Partial, SampleVerified }

public sealed record SupportReportItem(string Signature, int Count, long Bytes, SupportLevel Level, string Decoder);

/// <summary>Maps resource types to decoders and reports what is and is not supported.</summary>
public sealed class ResourceRegistry
{
    private readonly Dictionary<string, IResourceDecoder> _d = new(StringComparer.OrdinalIgnoreCase);
    public void Register(IResourceDecoder d)
    {
        if (!_d.TryAdd(d.ResourceType, d)) throw new InvalidOperationException("Decoder already registered for " + d.ResourceType);
    }
    public IResourceDecoder? Find(string type) => _d.TryGetValue(type, out var d) ? d : null;

    public IReadOnlyList<SupportReportItem> Report(IEnumerable<ContainerEntry> entries) =>
        entries.GroupBy(e => e.Signature).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var d = Find(g.Key);
            var level = d == null ? SupportLevel.Unsupported : d.Info.Confidence switch
            {
                ConfidenceLevel.Hypothesis => SupportLevel.Partial,
                ConfidenceLevel.SyntheticVerified => SupportLevel.SyntheticOnly,
                _ => SupportLevel.SampleVerified,
            };
            return new SupportReportItem(g.Key, g.Count(), g.Sum(x => x.Length), level, d?.Info.Name ?? "none");
        }).ToList();
}
