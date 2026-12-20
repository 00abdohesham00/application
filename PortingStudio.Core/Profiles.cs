namespace PortingStudio.Core;

public sealed record EvidencedLimit(long Value, string Unit, ConfidenceLevel Confidence, string Evidence);

public sealed record GameAssetFamilyProfile(
    string AssetKind, string FormatFamily, string Endianness,
    ConfidenceLevel Confidence, string Evidence);

public sealed record GameProfile(
    string Id, string Title, string Platform, string EngineFamily, string EngineVariant,
    string Endianness, ConfidenceLevel Confidence, IReadOnlyList<string> Notes)
{
    public IReadOnlyList<GameAssetFamilyProfile> AssetFamilies { get; init; } =
        Array.Empty<GameAssetFamilyProfile>();
}

/// <summary>Target constraints. Every limit must carry its evidence; unknowns are absent, never guessed.</summary>
public sealed record TargetProfile(
    string Id, string Platform, string Endianness, IReadOnlyDictionary<string, EvidencedLimit> Limits, IReadOnlyList<string> Notes);

public static class Profiles
{
    public static GameProfile TtGamesCc4Generic { get; } = new(
        "ttgames.cc4.generic", "TT Games (CC4 archive family)", "any", "TT Games", "unspecified", "unknown", ConfidenceLevel.Hypothesis,
        new[] { "Community-derived DAT/HDR layouts (QuickBMS script, NTT-Dat-Exporter). Validate on the exact build before trusting." });

    public static GameProfile Lb3Ps4 { get; } = new(
        "legobatman3.ps4", "LEGO Batman 3: Beyond Gotham", "ps4", "TT Games", "Cinema DX11", "unknown", ConfidenceLevel.Hypothesis,
        new[]
        {
            "Engine variant per public TTModding documentation; not yet confirmed on a real sample.",
            "Community tooling reports DX11 GHG/GSC models alongside NXG-family animation assets; validate both independently on the PS4 build."
        })
    {
        AssetFamilies = new[]
        {
            new GameAssetFamilyProfile("model", "DX11 GHG/GSC", "unknown", ConfidenceLevel.Hypothesis,
                "The legacy part-oriented DX11 0xAF extractor uses big-endian structural fields but host-little-endian float scalars and 16-bit indices; its half conversion is delegated to a helper DLL whose byte order is not established from the public source. The newer NuRenderMesh path uses little-endian BinaryReader methods for float/half scalars and leaves index decoding unfinished. These are community-tool behaviors for different layouts; paired PS4 retail sample verification is required."),
            new GameAssetFamilyProfile("animation", "NXG animation", "unknown", ConfidenceLevel.Hypothesis,
                "TTGames Workshop reports Batman 3 mixes DX11 models with NXG animations; animation byte order is not established without a platform sample."),
            new GameAssetFamilyProfile("texture-sheet", "NuTextureSheet v4 / DDS atlas", "mixed", ConfidenceLevel.Hypothesis,
                "Community TSH documentation identifies v4 as introduced with LEGO Batman 3; platform-specific payload equivalence is unverified.")
        }
    };

    public static GameProfile Lb3X360 { get; } = new(
        "legobatman3.xbox360", "LEGO Batman 3: Beyond Gotham", "xbox360", "TT Games", "Cinema DX9", "big", ConfidenceLevel.Hypothesis,
        new[]
        {
            "Engine variant per public TTModding documentation; Xbox 360 retail resources are the reference for native target formats.",
            "The target model family is treated as NXG based on community platform/file-family observations; verify against a retail Xbox 360 sample."
        })
    {
        AssetFamilies = new[]
        {
            new GameAssetFamilyProfile("model", "NXG GHG/GSC", "big", ConfidenceLevel.Hypothesis,
                "The community NXG 0xAF extractor uses big-endian structural fields, vertex float/half scalars and 16-bit indices. It also has per-list vertex offsets and a distinct relative-position layout. These are tool observations, not a retail Xbox 360 format specification; paired sample verification is required."),
            new GameAssetFamilyProfile("animation", "NXG animation", "unknown", ConfidenceLevel.Hypothesis,
                "NXG animation family reported for Batman 3; animation byte order is not established without a retail Xbox 360 sample."),
            new GameAssetFamilyProfile("texture-sheet", "NuTextureSheet v4 / DDS atlas", "mixed", ConfidenceLevel.Hypothesis,
                "Community TSH documentation identifies v4 as introduced with LEGO Batman 3; platform-specific payload equivalence is unverified.")
        }
    };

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
        var sourceAssetFamilies = source.AssetFamilies.ToDictionary(
            family => family.AssetKind, StringComparer.OrdinalIgnoreCase);
        var targetAssetFamilies = target.AssetFamilies.ToDictionary(
            family => family.AssetKind, StringComparer.OrdinalIgnoreCase);
        foreach (GameAssetFamilyProfile sourceFamily in source.AssetFamilies)
        {
            if (!targetAssetFamilies.TryGetValue(sourceFamily.AssetKind, out GameAssetFamilyProfile? targetFamily))
            {
                w.Add($"No target asset-family profile exists for {sourceFamily.AssetKind}; conversion requirements are unknown.");
                continue;
            }
            if (!string.Equals(sourceFamily.FormatFamily, targetFamily.FormatFamily, StringComparison.OrdinalIgnoreCase))
                w.Add($"{sourceFamily.AssetKind} format family differs ({sourceFamily.FormatFamily} -> {targetFamily.FormatFamily}); a format-specific conversion is required.");
            if (sourceFamily.Endianness != targetFamily.Endianness &&
                sourceFamily.Endianness != "unknown" && targetFamily.Endianness != "unknown")
                w.Add($"{sourceFamily.AssetKind} byte order differs ({sourceFamily.Endianness} -> {targetFamily.Endianness}); convert its multi-byte fields explicitly.");
            if (string.Equals(sourceFamily.AssetKind, "model", StringComparison.OrdinalIgnoreCase) &&
                (sourceFamily.Endianness == "mixed" || targetFamily.Endianness == "mixed"))
                w.Add("Model byte order is field-specific in at least one profile; use per-field codecs rather than a blanket byte swap, and verify against paired retail samples.");
        }
        foreach (GameAssetFamilyProfile targetFamily in target.AssetFamilies)
        {
            if (!sourceAssetFamilies.ContainsKey(targetFamily.AssetKind))
                w.Add($"No source asset-family profile exists for target {targetFamily.AssetKind}; source compatibility is unknown.");
        }
        if (source.AssetFamilies.Count == 0 && target.AssetFamilies.Count == 0 &&
            source.Endianness != target.Endianness && source.Endianness != "unknown" && target.Endianness != "unknown")
            w.Add($"Byte order differs ({source.Endianness} -> {target.Endianness}); every multi-byte field needs explicit conversion.");
        if (source.Confidence < ConfidenceLevel.SampleVerified || target.Confidence < ConfidenceLevel.SampleVerified)
            w.Add("At least one profile is not yet sample-verified; treat all mappings as hypotheses.");
        return w;
    }
}
