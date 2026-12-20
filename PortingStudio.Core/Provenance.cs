namespace PortingStudio.Core;

/// <summary>How much evidence supports a decoder, layout or limit. Use these exact words everywhere.</summary>
public enum ConfidenceLevel { Hypothesis = 0, SyntheticVerified = 1, SampleVerified = 2, MultiSampleVerified = 3, RuntimeVerified = 4 }

public sealed record SourceRef(string ContainerId, string LogicalPath, long Offset, long Length, string Sha256);

public sealed record DecoderInfo(string Name, string Version, ConfidenceLevel Confidence);

public sealed record ConversionStep(string Operation, IReadOnlyDictionary<string, string> Parameters, string ToolVersion, string? InputSha256, string? OutputSha256);

public sealed record LossRecord(string Attribute, string Reason, string Fallback);

public sealed record AssetWarning(string Code, string Message);

/// <summary>Everything we know about where an asset came from and what was done to it.</summary>
public sealed record Provenance
{
    public SourceRef? Source { get; init; }
    public string? GameProfileId { get; init; }
    public DecoderInfo? Decoder { get; init; }
    public IReadOnlyList<ConversionStep> Steps { get; init; } = Array.Empty<ConversionStep>();
    public IReadOnlyList<AssetWarning> Warnings { get; init; } = Array.Empty<AssetWarning>();
    public IReadOnlyList<LossRecord> Losses { get; init; } = Array.Empty<LossRecord>();
    public bool IsSynthetic { get; init; }

    public static Provenance Synthetic(string note) => new()
    {
        IsSynthetic = true,
        Warnings = new[] { new AssetWarning("PRV-SYNTHETIC", note) },
        Decoder = new DecoderInfo("synthetic-fixture", "1", ConfidenceLevel.SyntheticVerified),
    };
}

public static class AssetIds
{
    /// <summary>Stable id: kind + short content hash of (logical path, source hash).</summary>
    public static string Create(string kind, string logicalPath, string sourceSha256)
    {
        var h = SafeIo.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(kind + "|" + PathGuard.Normalize(logicalPath) + "|" + sourceSha256));
        return kind + ":" + h[..16];
    }
}
