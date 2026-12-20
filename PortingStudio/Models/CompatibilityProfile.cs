namespace PortingStudio.Models;

/// <summary>Configurable recommendations, not undocumented console hardware limits.</summary>
public sealed class CompatibilityProfile
{
    public string Id { get; init; } = "xbox360-conservative";
    public string Name { get; init; } = "Xbox 360 — Conservative (Unverified)";
    public string TargetPlatform { get; init; } = "Xbox 360";
    public int RecommendedMaxTextureDimension { get; init; } = 2048;
    public long RecommendedTextureMemoryBudgetBytes { get; init; } = 64L * 1024 * 1024;
    public int RecommendedMaxTrianglesPerModel { get; init; } = 100_000;
    public IReadOnlyList<string> SupportedPreparationOutputs { get; init; } = ["PNG", "BMP", "JPEG", "TIFF", "OBJ (triangulated)"];
    public string BudgetBasis { get; init; } = "Conservative project-planning heuristic only; not an official Xbox 360 hardware limit.";
    public IReadOnlyDictionary<string, string> SeverityRules { get; init; } = new Dictionary<string, string>
    {
        ["InvalidGeometry"] = "Critical", ["MissingDependency"] = "Warning",
        ["TextureDimensionExceeded"] = "Warning", ["UnsupportedFormat"] = "Unknown",
        ["PlatformCompatibility"] = "Unknown"
    };

    public static IReadOnlyList<CompatibilityProfile> BuiltIns =>
    [
        new CompatibilityProfile(),
        new CompatibilityProfile
        {
            Id = "general-inspection", Name = "General structural inspection", TargetPlatform = "Unspecified",
            RecommendedMaxTextureDimension = 4096, RecommendedTextureMemoryBudgetBytes = 256L * 1024 * 1024,
            RecommendedMaxTrianglesPerModel = 500_000,
            BudgetBasis = "General desktop-oriented heuristic; not a platform specification."
        }
    ];
}
