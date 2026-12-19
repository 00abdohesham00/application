using System.Security.Cryptography;
using System.Text.Json;

namespace PortingStudio.Core;

/// <summary>Shared defensive helpers (hashing, path safety, strict JSON checks).</summary>
public static class SafeIo
{
    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static string Sha256Hex(Stream s)
    {
        using var h = SHA256.Create();
        return Convert.ToHexString(h.ComputeHash(s)).ToLowerInvariant();
    }

    public static string Sha256HexOfFile(string path, CancellationToken ct = default)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        using var h = SHA256.Create();
        var buf = new byte[1 << 16];
        int n;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); h.TransformBlock(buf, 0, n, null, 0); }
        h.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(h.Hash!).ToLowerInvariant();
    }

    public static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    /// <summary>Throws if the path or any existing ancestor is a reparse point/symlink.</summary>
    public static void ThrowIfReparseInChain(string path)
    {
        var full = Path.GetFullPath(path);
        string? cur = full;
        while (!string.IsNullOrEmpty(cur))
        {
            if ((Directory.Exists(cur) || File.Exists(cur)) && IsReparsePoint(cur))
                throw new IOException("Reparse point/symbolic link rejected: " + cur);
            cur = Path.GetDirectoryName(cur);
        }
    }

    public static void RejectDuplicateJsonProperties(ReadOnlySpan<byte> utf8Json, int maxDepth = 64)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = maxDepth });
        var stack = new Stack<HashSet<string>?>();
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject: stack.Push(new HashSet<string>(StringComparer.OrdinalIgnoreCase)); break;
                case JsonTokenType.StartArray: stack.Push(null); break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray: stack.Pop(); break;
                case JsonTokenType.PropertyName:
                    var set = stack.Peek();
                    if (set != null && !set.Add(reader.GetString()!))
                        throw new JsonException("Duplicate JSON property: " + reader.GetString());
                    break;
            }
        }
    }
}

/// <summary>Rules for relative paths that originate from untrusted archives or manifests.</summary>
public static class PathGuard
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    { "CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9" };

    public static bool IsSafeRelative(string? path, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(path)) { reason = "empty"; return false; }
        if (path.Length > 1024) { reason = "too long"; return false; }
        if (path.StartsWith('/') || path.StartsWith('\\') || (path.Length > 1 && path[1] == ':')) { reason = "rooted"; return false; }
        if (path.Contains(':')) { reason = "colon/alternate data stream"; return false; }
        foreach (var ch in path) if (ch < 32 || "<>\"|?*".IndexOf(ch) >= 0) { reason = "invalid character"; return false; }
        foreach (var seg in path.Split('/', '\\'))
        {
            if (seg.Length == 0) { reason = "empty segment"; return false; }
            if (seg == "." || seg == "..") { reason = "dot segment"; return false; }
            if (seg.EndsWith('.') || seg.EndsWith(' ')) { reason = "trailing dot/space"; return false; }
            var stem = seg.Contains('.') ? seg[..seg.IndexOf('.')] : seg;
            if (Reserved.Contains(stem)) { reason = "reserved device name"; return false; }
        }
        return true;
    }

    public static string Normalize(string path) => path.Replace('\\', '/');

    /// <summary>Turns an arbitrary logical name into a single safe file-name segment.</summary>
    public static string ToSafeFileName(string name)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in name) sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
        var s = sb.ToString().Trim('.', ' ');
        if (s.Length == 0) s = "unnamed";
        if (s.Length > 80) s = s[..80];
        return IsSafeRelative(s, out _) ? s : "_" + s;
    }
}
