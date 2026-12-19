namespace PortingStudio.Core;

public sealed record EvidencedLimit(long Value, string Unit, ConfidenceLevel Confidence, string Evidence);

public sealed record GameProfile(
    string Id, string Title, string Platform, string EngineFamily, string EngineVariant,
    string Endianness, ConfidenceLevel Confidence, IReadOnlyList<string> Notes);

/// <summary>Target constraints. Every limit must carry its evidence; unknowns are absent, never guessed.</summary>
public sealed record TargetProfile(
    string Id, string Platform, string Endianness, IReadOnlyDictionary<string, EvidencedLimit> Limits, IReadOnlyList<string> Notes);

public static class Profiles
{
    public static GameProfile TtGamesCc4Generic { get; } = new(
        "ttgames.cc4.generic", "TT Games (CC4 archive family)", "any", "TT Games", "unspecified", "unknown", ConfidenceLevel.Hypothesis,
        new[] { "Community-derived DAT/HDR layouts (QuickBMS script, NTT-Dat-Exporter). Validate on the exact build before trusting." });

    public static GameProfile Lb3Ps4 { get; } = new(
        "legobatman3.ps4", "LEGO Batman 3: Beyond Gotham", "ps4", "TT Games", "Cinema DX11", "little", ConfidenceLevel.Hypothesis,
        new[] { "Engine variant per public TTModding documentation; not yet confirmed on a real sample." });

    public static GameProfile Lb3X360 { get; } = new(
        "legobatman3.xbox360", "LEGO Batman 3: Beyond Gotham", "xbox360", "TT Games", "Cinema DX9", "big", ConfidenceLevel.Hypothesis,
        new[] { "Engine variant per public TTModding documentation; Xbox 360 retail resources are the reference for native target formats." });

    public static IReadOnlyList<GameProfile> All { get; } = new[] { TtGamesCc4Generic, Lb3Ps4, Lb3X360 };

    public static GameProfile? Find(string id) => All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Generic Xbox 360 hardware facts only. Title-specific limits are intentionally absent until derived from reference assets.</summary>
    public static TargetProfile Xbox360Generic { get; } = new(
        "xbox360.generic", "xbox360", "big",
        new Dictionary<string, EvidencedLimit>
        {
            ["system_memory_bytes"] = new(512L * 1024 * 1024, "bytes", ConfidenceLevel.Hypothesis, "Public console specification (unified memory); not verified by a sample."),
            ["max_texture_dimension"] = new(8192, "texels", ConfidenceLevel.Hypothesis, "Public D3D9-class hardware limit; confirm against the game before enforcing."),
        },
        new[] { "No LEGO Batman 3 specific limits are asserted. Derive them from the Xbox 360 sample kit (task E3)." });

    /// <summary>Plain-language comparison used by readiness reports and the UI.</summary>
    public static IReadOnlyList<string> Compare(GameProfile source, GameProfile target)
    {
        var w = new List<string>();
        if (source.Title == target.Title && source.EngineVariant != target.EngineVariant)
            w.Add($"Same title but different engine variants ({source.EngineVariant} -> {target.EngineVariant}); resources cannot be assumed identical.");
        if (source.Endianness != target.Endianness && source.Endianness != "unknown" && target.Endianness != "unknown")
            w.Add($"Byte order differs ({source.Endianness} -> {target.Endianness}); every multi-byte field needs explicit conversion.");
        if (source.Confidence < ConfidenceLevel.SampleVerified || target.Confidence < ConfidenceLevel.SampleVerified)
            w.Add("At least one profile is not yet sample-verified; treat all mappings as hypotheses.");
        return w;
    }
}
